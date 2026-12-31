using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;
using Capslight.Services;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Capslight.Activities.Music;

/// <summary>
/// Читает трек из системных медиасессий Windows (GSMTC): Spotify, браузер, Яндекс Музыка и любое приложение
/// с медиаклавишами. Следит за ВСЕМИ сессиями, а не только за «текущей»: показывает ту, что играет,
/// а если играют несколько, ту, что начала последней. События приходят из пула потоков.
/// </summary>
public sealed class MusicService : IDisposable
{
    private readonly object _gate = new();
    private readonly AppSettings _settings;
    private readonly List<GlobalSystemMediaTransportControlsSession> _attached = new();
    private readonly Dictionary<string, DateTime> _playingSince = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _active;
    private string? _pinnedId;           // источник, выбранный вручную (Ctrl и колесо)
    private DateTime _pinnedAt;
    private const int PollMs = 500;
    private readonly PlayerClock _clock = new();
    private long _trackEventTicks = DateTime.UtcNow.Ticks;
    private int _polling;
    private int _pollTick;
    private volatile string _rawKey = string.Empty;   // название и исполнитель так, как их дала система: сверка со сменой трека
    private System.Threading.Timer? _poll;
    private MusicInfo? _current;
    private readonly TelegramPlayback _telegram = new();
    private bool _telegramStalled;
    private int _refreshVersion;
    private int _locateVersion;
    private TimeSpan _seekTarget;
    private long _seekTick;
    private bool _seekHold;
    private int _seekRevision;
    private bool _disposed;

    public MusicService(AppSettings settings) => _settings = settings;

    public event Action<MusicInfo?>? Changed;

    public async Task StartAsync()
    {
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        lock (_gate)
        {
            if (_disposed)
                return;
            _manager = manager;
            manager.SessionsChanged += OnSessionsChanged;
            manager.CurrentSessionChanged += OnCurrentSessionChanged;
        }

        SyncSessions();

        // Не все приложения сообщают об изменении позиции.
        lock (_gate)
        {
            if (!_disposed)
                _poll = new System.Threading.Timer(_ => PollActive(), null, PollMs, PollMs);
        }
    }

    public Task PreviousAsync() => TryAsync(s => s.TrySkipPreviousAsync());
    public Task TogglePlayPauseAsync() => TryAsync(s => s.TryTogglePlayPauseAsync());
    public Task NextAsync() => TryAsync(s => s.TrySkipNextAsync());

    /// <summary>
    /// Свой интерфейс плеера (Lumisense) пробуем раньше системного: многие плееры молча игнорируют системную перемотку.
    /// Несколько секунд после неё устаревшие показания плеера отбрасываются.
    /// </summary>
    public async Task SeekAsync(TimeSpan position)
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
            session = _active;

        if (session == null)
            return;

        var revision = Interlocked.Increment(ref _seekRevision);
        _seekTarget = position;
        _seekTick = Environment.TickCount64;
        _seekHold = true;

        var current = _current;
        var remote = PlayerRemotes.ForAppId(Id(session));
        if (remote != null && current is { Duration.Ticks: > 0 })
        {
            var result = await Task.Run(() =>
            {
                if (revision != Volatile.Read(ref _seekRevision) || !IsActive(session))
                    return null;
                var applied = remote.Seek(0, current.PositionNow(), position, _settings);
                if (applied.HasValue && remote is LumisenseRemote && remote.Read(0, _settings) is { } state &&
                    (state.Position - position).Duration() <= TimeSpan.FromSeconds(3.5))
                    return state.Position;
                return applied;
            });
            Log.Write($"Seek: {remote.GetType().Name} -> {position:mm\\:ss}, {(result.HasValue ? "отправлено" : "не удалось")}");
            lock (_publishGate)
            {
                if (revision != _seekRevision || !IsActive(session) || _current is not { } latest ||
                    latest.Source != current.Source || latest.Title != current.Title || latest.Artist != current.Artist)
                    return;

                if (result is { } actual)
                {
                    var now = DateTime.UtcNow;
                    _seekTarget = actual;
                    _seekTick = Environment.TickCount64;
                    _clock.Seeked(actual, now);
                    Publish(latest with { Position = actual, PositionAt = now });
                    return;
                }
                if (remote is LumisenseRemote)
                {
                    _seekHold = false;
                    Publish(latest);
                    return;
                }
            }
        }

        var ok = false;
        try
        {
            ok = await session.TryChangePlaybackPositionAsync(position.Ticks);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.Seek");
        }

        Log.Write($"Seek: системная перемотка -> {position:mm\\:ss}, {(ok ? "принято" : "плеер отказал")}");
    }

    private bool InSeekHold(bool playing, out TimeSpan expected)
    {
        expected = _seekTarget;
        if (!_seekHold)
            return false;

        var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - _seekTick);
        if (elapsed > TimeSpan.FromSeconds(3))
        {
            _seekHold = false;
            return false;
        }

        if (playing)
            expected = _seekTarget + elapsed;

        return true;
    }

    // Старое значение значит, что плеер ещё не применил перемотку.
    private bool AcceptAfterSeek(bool playing, TimeSpan reported, TimeSpan duration, out TimeSpan expected)
    {
        if (!InSeekHold(playing, out expected))
            return true;

        if ((reported - expected).Duration() <= TimeSpan.FromSeconds(1.6))
        {
            _seekHold = false;
            return true;
        }

        return false; // старое значение: плеер ещё не применил перемотку
    }

    private async Task TryAsync(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> action)
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
            session = _active;

        if (session == null)
            return;

        try
        {
            await action(session);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.TryAsync");
        }
    }

    private void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
        => SyncSessions();

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
        => Reselect();

    private void SyncSessions()
    {
        var manager = _manager;
        if (manager == null)
            return;

        lock (_gate)
        {
            if (_disposed)
                return;
            var live = manager.GetSessions();
            var liveIds = new HashSet<string>(live.Select(Id));

            foreach (var gone in _attached.Where(s => !liveIds.Contains(Id(s))).ToList())
                Detach(gone);

            foreach (var session in live)
            {
                if (_attached.All(s => Id(s) != Id(session)))
                    Attach(session);
            }
        }

        Reselect();
    }

    private void Attach(GlobalSystemMediaTransportControlsSession session)
    {
        _attached.Add(session);
        session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;

        if (ReadPlayback(session).Playing)
            _playingSince[Id(session)] = DateTime.UtcNow;
    }

    private void Detach(GlobalSystemMediaTransportControlsSession session)
    {
        session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;

        _attached.Remove(session);
        _playingSince.Remove(Id(session));

        if (_active != null && Id(_active) == Id(session))
            _active = null;
    }

    // Играющая сессия важнее остановленной; из играющих берётся начавшая последней.
    private void Reselect()
    {
        var changed = false;

        lock (_gate)
        {
            GlobalSystemMediaTransportControlsSession? best = null;

            var playing = _attached
                .Where(s => ReadPlayback(s).Playing)
                .OrderByDescending(s => _playingSince.TryGetValue(Id(s), out var since) ? since : DateTime.MinValue)
                .ToList();

            // Выбранный вручную источник держится, пока другое приложение не начнёт играть уже после выбора.
            if (_pinnedId != null)
            {
                var pinned = _attached.FirstOrDefault(s => Id(s) == _pinnedId);
                var newer = playing.Any(s => Id(s) != _pinnedId
                                             && _playingSince.TryGetValue(Id(s), out var since) && since > _pinnedAt);
                if (pinned == null || newer)
                    _pinnedId = null;
                else
                    best = pinned;
            }

            if (best != null)
            {
                // источник выбран вручную: автоматический подбор ниже его не меняет
            }
            else if (playing.Count > 0)
            {
                best = playing[0];
            }
            else if (_active != null && _attached.Any(s => Id(s) == Id(_active)))
            {
                best = _attached.First(s => Id(s) == Id(_active));
            }
            else
            {
                try
                {
                    var current = _manager?.GetCurrentSession();
                    best = current != null
                        ? _attached.FirstOrDefault(s => Id(s) == Id(current)) ?? _attached.FirstOrDefault()
                        : _attached.FirstOrDefault();
                }
                catch
                {
                    best = _attached.FirstOrDefault();
                }
            }

            var previousId = _active == null ? null : Id(_active);
            var nextId = best == null ? null : Id(best);

            if (previousId != nextId)
            {
                _active = best;
                changed = true;
            }
        }

        if (changed)
            _ = RefreshAsync();
    }

    /// <summary>Сколько источников музыки сейчас видно системе (плееры и вкладки с медиа).</summary>
    public int SourceCount
    {
        get
        {
            lock (_gate)
                return _attached.Count;
        }
    }

    /// <summary>
    /// Переключиться на следующий (direction больше 0) или предыдущий источник. Выбор держится, пока другое приложение
    /// не начнёт играть. Возвращает читаемое имя выбранного источника или null, если источник один.
    /// </summary>
    public string? CycleSource(int direction)
    {
        string? name;
        lock (_gate)
        {
            if (_attached.Count < 2)
                return null;

            var ordered = _attached.OrderBy(Id, StringComparer.OrdinalIgnoreCase).ToList();
            var index = _active == null ? -1 : ordered.FindIndex(s => Id(s) == Id(_active));
            var next = ordered[((index + (direction >= 0 ? 1 : -1)) % ordered.Count + ordered.Count) % ordered.Count];

            _pinnedId = Id(next);
            _pinnedAt = DateTime.UtcNow;
            name = SourceName(_pinnedId);
        }

        Reselect();
        return name;
    }

    // «Spotify.exe» даёт «Spotify», «Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic» даёт «ZuneMusic».
    public static string SourceName(string appId)
    {
        var name = appId;
        var bang = name.LastIndexOf('!');
        if (bang >= 0)
            name = name[(bang + 1)..];

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        else if (name.Contains('.'))
            name = name[(name.LastIndexOf('.') + 1)..];

        return name.Length == 0 ? appId : name;
    }

    private bool IsActive(GlobalSystemMediaTransportControlsSession session)
    {
        lock (_gate)
            return _active != null && Id(_active) == Id(session);
    }

    private static string Id(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.SourceAppUserModelId ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        // Момент сообщения о треке запоминаем сразу: публикуется трек позже, после загрузки обложки, а часы идут с него.
        Interlocked.Exchange(ref _trackEventTicks, DateTime.UtcNow.Ticks);

        // Сообщение пришло от источника, который ещё не выбран (плеер только что начал играть): выбираем заново.
        if (IsActive(sender))
            _ = RefreshAsync();
        else
            Reselect();
    }

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        var playing = ReadPlayback(sender).Playing;

        lock (_gate)
        {
            var id = Id(sender);
            if (playing && !_playingSince.ContainsKey(id))
                _playingSince[id] = DateTime.UtcNow; // начала играть только что
            else if (!playing)
                _playingSince.Remove(id);
        }

        Reselect();

        if (IsActive(sender))
            UpdateLiveState(sender, onlyIfChanged: false);
    }

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (IsActive(sender))
            UpdateLiveState(sender, onlyIfChanged: false);
    }

    private void PollActive()
    {
        // Чтение у плеера (UI Automation) бывает медленным: опросы не должны накладываться друг на друга.
        if (Interlocked.Exchange(ref _polling, 1) == 1)
            return;

        try
        {
            // Подстраховка: если система не прислала сообщение о смене трека, раз в две секунды сверяем название сами.
            if (++_pollTick % 4 == 0)
                _ = CheckTitleAsync();

            GlobalSystemMediaTransportControlsSession? session;
            lock (_gate)
                session = _active;

            if (session != null)
                UpdateLiveState(session, onlyIfChanged: true);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.PollActive");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    // Публикуем при опросе, только если показание заметно разошлось с тем, что вид считает сам.
    private void UpdateLiveState(GlobalSystemMediaTransportControlsSession session, bool onlyIfChanged)
    {
        var current = _current;
        if (current == null)
            return;

        var (playing, rate) = ReadPlayback(session);
        var (duration, position, positionAt) = ReadTimeline(session);

        var updated = current with
        {
            IsPlaying = playing,
            Rate = rate,
            Duration = duration,
            Position = position,
            PositionAt = positionAt,
            CanSeek = duration > TimeSpan.Zero
        };

        var stalled = onlyIfChanged &&
            _telegram.IsStalled(updated, Environment.TickCount64, AudioMixer.ReadTelegramAudio,
                Math.Clamp(_settings.MusicHideAfterPauseSeconds, 2, 120));

        // Время от самого плеера (Lumisense и другие) уже сглажено PositionSync: его расхождения можно показывать
        // быстрее, иначе текст песни отставал бы почти на полторы секунды.
        var ownTime = duration <= TimeSpan.Zero;

        if (ownTime)
            updated = WithOwnTime(session, updated, current);
        else if (!AcceptAfterSeek(playing, updated.PositionNow(), duration, out var held))
            updated = updated with { Position = held, PositionAt = DateTime.UtcNow };

        var same = false;
        if (onlyIfChanged)
        {
            var drift = Math.Abs((updated.PositionNow() - current.PositionNow()).TotalSeconds);
            same = updated.IsPlaying == current.IsPlaying
                   && updated.Duration == current.Duration
                   && updated.CanSeek == current.CanSeek
                   && drift < (ownTime ? 0.35 : 1.5);
        }

        // Чтение окна плеера занимает время: за это время мог прийти следующий трек (или обложка). Публикуем только если
        // трек всё ещё тот же, и накладываем на самое свежее состояние лишь то, что здесь вычислено. Иначе поздняя
        // публикация затирала бы новый трек старым, и остров оставался на прежнем треке при быстром переключении.
        lock (_publishGate)
        {
            var latest = _current;
            if (latest == null || latest.Title != current.Title || latest.Artist != current.Artist ||
                latest.Source != current.Source || !IsActive(session))
                return;

            if (onlyIfChanged)
            {
                if ((same && stalled == _telegramStalled) || latest.IsPlaying != current.IsPlaying)
                    return;
                _telegramStalled = stalled;
            }

            Publish(latest with
            {
                IsPlaying = updated.IsPlaying,
                Rate = updated.Rate,
                Duration = updated.Duration,
                Position = updated.Position,
                PositionAt = updated.PositionAt,
                CanSeek = updated.CanSeek
            });
        }
    }

    private async Task RefreshAsync(int attempt = 0)
    {
        var version = Interlocked.Increment(ref _refreshVersion);

        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
            session = _active;

        if (session == null)
        {
            Publish(null);
            return;
        }

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();

            // Обложку ждём недолго: название и исполнитель показываются сразу, а обложка (если она есть) подтянется после.
            // Раньше остров ждал обложку и чтение окна плеера, и новый трек появлялся с задержкой.
            var label = Id(session);
            var coverTask = LoadCoverAsync(props.Thumbnail, label);
            var first = await Task.WhenAny(coverTask, Task.Delay(120));
            var cover = first == coverTask ? await coverTask : null;

            // Пока ждали, мог прийти более свежий запрос или смениться сессия.
            if (version != Volatile.Read(ref _refreshVersion) || !IsActive(session))
                return;

            var (playing, rate) = ReadPlayback(session);
            var (duration, position, positionAt) = ReadTimeline(session);

            var info = new MusicInfo(
                props.Title ?? string.Empty,
                props.Artist ?? string.Empty,
                playing,
                cover,
                duration,
                position,
                positionAt,
                rate,
                CanSeek: duration > TimeSpan.Zero,
                Source: Id(session));

            // Окно плеера здесь не читаем: это UI Automation и может занять время. Позицию пока ведут часы острова
            // (новый трек начинается с нуля в момент сообщения о нём), а точное показание подтянется следом.
            if (duration <= TimeSpan.Zero)
                info = WithOwnTime(session, info, null, read: false);

            _rawKey = (props.Title ?? string.Empty) + "\u001f" + (props.Artist ?? string.Empty);
            Publish(info);

            if (cover == null)
                _ = RetryCoverAsync(session, info.Title, info.Artist);

            if (info.Duration <= TimeSpan.Zero)
            {
                StartLocate(session, info);

                // Показание окна плеера (Lumisense): длительность и сверка позиции, уже после показа трека.
                _ = Task.Run(() => UpdateLiveState(session, onlyIfChanged: false));
            }

            // Система иногда отдаёт устаревшие свойства сразу после события: проверяем ещё раз чуть позже.
            _ = VerifyAsync(session, version, info.Title, info.Artist);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.RefreshAsync");

            // Сразу после смены трека чтение свойств у плеера бывает неудачным: повторяем, а не остаёмся на прежнем треке.
            if (attempt < 3)
            {
                await Task.Delay(300 * (attempt + 1));
                if (version == Volatile.Read(ref _refreshVersion))
                    _ = RefreshAsync(attempt + 1);
            }
        }
    }

    private async Task CheckTitleAsync()
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
            session = _active;

        if (session == null || _current == null)
            return;

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if ((props.Title ?? string.Empty) + "\u001f" + (props.Artist ?? string.Empty) != _rawKey)
                _ = RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.CheckTitle");
        }
    }

    private async Task VerifyAsync(GlobalSystemMediaTransportControlsSession session, int version, string title, string artist)
    {
        foreach (var delay in new[] { 350, 900 })
        {
            await Task.Delay(delay);
            if (version != Volatile.Read(ref _refreshVersion) || !IsActive(session))
                return; // уже пришёл более свежий запрос

            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                if ((props.Title ?? string.Empty) + "\u001f" + (props.Artist ?? string.Empty) != _rawKey)
                {
                    _ = RefreshAsync();
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex, "MusicService.Verify");
                return;
            }
        }
    }

    // Время не заполнено в сессии (так у Lumisense): позицию ведут часы острова, а показания окна плеера принимаются,
    // только пока они живые (см. PlayerClock): у скрытого окна они стоят на месте и сбивали бы текст песни.
    private MusicInfo WithOwnTime(GlobalSystemMediaTransportControlsSession session, MusicInfo info, MusicInfo? previous, bool read = true)
    {
        var started = DateTime.UtcNow;
        var remote = PlayerRemotes.ForAppId(Id(session));
        var state = read ? remote?.Read(0, _settings) : null;
        var now = DateTime.UtcNow;

        // Чтение окна занимает время: показание снято примерно посередине обращения, а не в его конце.
        var readAt = started + (now - started) / 2;

        // Сразу после перемотки с острова плеер ещё может показывать старое: такое показание не берём.
        if (state != null && !AcceptAfterSeek(info.IsPlaying, state.Position, state.Duration, out var held))
        {
            _clock.Seeked(held, now);
            state = null;
        }

        var key = info.Title + "\u001f" + info.Artist;
        var result = _clock.Resolve(key, info.IsPlaying, info.Rate, state, readAt, now,
            new DateTime(Interlocked.Read(ref _trackEventTicks), DateTimeKind.Utc),
            previous != null && previous.Title == info.Title && previous.Artist == info.Artist ? previous.Duration : TimeSpan.Zero);

        return info with
        {
            Duration = result.Duration,
            Position = result.Position,
            PositionAt = now,
            CanSeek = state?.CanSeek ?? (CanSeekFromClock(remote, result.Duration) || (_seekHold && previous?.CanSeek == true))
        };
    }

    internal static bool CanSeekFromClock(PlayerRemote? remote, TimeSpan duration) =>
        duration > TimeSpan.Zero && remote is LumisenseRemote;

    private async void StartLocate(GlobalSystemMediaTransportControlsSession session, MusicInfo track)
    {
        var processId = PlayerRemotes.FindProcessId(Id(session));
        if (processId == 0)
            return;

        var version = Interlocked.Increment(ref _locateVersion);

        try
        {
            var duration = await LocalAudioLocator.FindDurationAsync(processId, track.Title, track.Artist, _settings,
                () => version == Volatile.Read(ref _locateVersion));

            var current = _current;
            if (duration <= TimeSpan.Zero || version != Volatile.Read(ref _locateVersion)
                || current == null || current.Title != track.Title || current.Artist != track.Artist)
            {
                return;
            }

            var canSeek = current.CanSeek || CanSeekFromClock(PlayerRemotes.ForAppId(current.Source), duration);
            Publish(current with { Duration = duration, CanSeek = canSeek });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.StartLocate");
        }
    }

    private static (bool Playing, double Rate) ReadPlayback(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            var playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var rate = info?.PlaybackRate ?? 1.0;
            return (playing, rate > 0 ? rate : 1.0);
        }
        catch
        {
            return (false, 1.0);
        }
    }

    private static (TimeSpan Duration, TimeSpan Position, DateTime PositionAt) ReadTimeline(
        GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline == null)
                return (TimeSpan.Zero, TimeSpan.Zero, DateTime.UtcNow);

            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position - timeline.StartTime;
            var updated = timeline.LastUpdatedTime.UtcDateTime;

            // Некоторые приложения не заполняют время обновления.
            if (updated.Year < 2000 || updated > DateTime.UtcNow.AddMinutes(1))
                updated = DateTime.UtcNow;

            return (
                duration > TimeSpan.Zero ? duration : TimeSpan.Zero,
                position > TimeSpan.Zero ? position : TimeSpan.Zero,
                updated);
        }
        catch
        {
            return (TimeSpan.Zero, TimeSpan.Zero, DateTime.UtcNow);
        }
    }

    private static readonly int[] CoverRetryDelaysMs = { 800, 2000, 4500, 9000 };

    // Приложения кладут обложку в сессию с задержкой.
    private async Task RetryCoverAsync(GlobalSystemMediaTransportControlsSession session, string title, string artist)
    {
        foreach (var delay in CoverRetryDelaysMs)
        {
            await Task.Delay(delay);

            var current = _current;
            if (current == null || current.Title != title || current.Artist != artist || !IsActive(session))
                return; // трек сменился или сессия закрылась

            if (current.Cover != null)
                return; // обложка уже появилась другим путём

            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                var cover = await LoadCoverAsync(props.Thumbnail, $"повтор через {delay} мс: {Id(session)}");
                if (cover == null)
                    continue;

                current = _current;
                if (current != null && current.Title == title && current.Artist == artist)
                {
                    Publish(current with { Cover = cover });
                    Log.Write($"Cover: получена с повтора ({delay} мс)");
                }

                return;
            }
            catch (Exception ex)
            {
                Log.Write(ex, "MusicService.RetryCover");
            }
        }

        Log.Write("Cover: так и не удалось получить обложку");
    }

    // Если WPF не разбирает формат, картинка перекодируется декодером Windows; каждый шаг пишется в журнал.
    private static async Task<ImageSource?> LoadCoverAsync(IRandomAccessStreamReference? thumbnail, string context)
    {
        if (thumbnail == null)
        {
            Log.Write($"Cover: у сессии нет миниатюры ({context})");
            return null;
        }

        byte[] bytes;
        try
        {
            using var winrtStream = await thumbnail.OpenReadAsync();
            using var stream = winrtStream.AsStreamForRead();

            var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            bytes = buffer.ToArray();

            Log.Write($"Cover: миниатюра получена, {bytes.Length} байт, тип \"{winrtStream.ContentType}\" ({context})");
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"Cover: не удалось прочитать миниатюру ({context})");
            return null;
        }

        if (bytes.Length == 0)
        {
            Log.Write($"Cover: миниатюра пустая ({context})");
            return null;
        }

        var image = Decode(bytes, out var error);
        if (image != null)
            return image;

        Log.Write($"Cover: WPF не смог разобрать картинку ({error}); пробуем декодер Windows ({context})");

        try
        {
            using var input = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);

            using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();

            output.Seek(0);
            var png = new MemoryStream();
            await output.AsStreamForRead().CopyToAsync(png);

            image = Decode(png.ToArray(), out error);
            if (image != null)
            {
                Log.Write($"Cover: картинка разобрана через декодер Windows ({context})");
                return image;
            }

            Log.Write($"Cover: после перекодирования тоже не разобралась ({error}) ({context})");
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"Cover: декодер Windows не справился ({context})");
        }

        return null;
    }

    private static BitmapImage? Decode(byte[] bytes, out string error)
    {
        error = string.Empty;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze(); // можно передавать между потоками
            return image;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return null;
        }
    }

    private readonly object _publishGate = new();

    private void Publish(MusicInfo? info)
    {
        lock (_publishGate)
        {
            if (info == null || _current == null || _current.Source != info.Source ||
                _current.Title != info.Title || _current.Artist != info.Artist)
            {
                Interlocked.Increment(ref _seekRevision);
                _seekHold = false;
                _telegramStalled = false;
            }
            else if (!info.IsPlaying)
                _telegramStalled = false;

            // Сохраняем исходный снимок для сравнения со следующим опросом и повторной загрузки обложки.
            _current = info;
            Changed?.Invoke(_telegramStalled && info != null ? info with { IsPlaying = false } : info);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _poll?.Dispose();
            _poll = null;
            foreach (var session in _attached.ToList())
                Detach(session);
        }

        if (_manager != null)
        {
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager = null;
        }
    }
}
