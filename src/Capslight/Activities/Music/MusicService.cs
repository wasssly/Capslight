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
    private System.Threading.Timer? _poll;
    private MusicInfo? _current;
    private int _refreshVersion;
    private int _locateVersion;
    private TimeSpan _seekTarget;
    private long _seekTick;
    private bool _seekHold;

    public MusicService(AppSettings settings) => _settings = settings;

    public event Action<MusicInfo?>? Changed;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += OnSessionsChanged;
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;

        SyncSessions();

        // Не все приложения сообщают об изменении позиции: раз в секунду сверяемся сами.
        _poll = new System.Threading.Timer(_ => PollActive(), null, 1000, 1000);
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

        _seekTarget = position;
        _seekTick = Environment.TickCount64;
        _seekHold = true;

        var current = _current;
        var remote = PlayerRemotes.ForAppId(Id(session));
        if (remote != null && current is { Duration.Ticks: > 0 })
        {
            var done = await Task.Run(() => remote.Seek(0, position, _settings));
            Log.Write($"Seek: {remote.GetType().Name} -> {position:mm\\:ss}, {(done ? "принято" : "не удалось")}");

            if (done)
            {
                Publish(current with { Position = position, PositionAt = DateTime.UtcNow });
                return;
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

            if (playing.Count > 0)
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
        if (IsActive(sender))
            _ = RefreshAsync();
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
        try
        {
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

        if (duration <= TimeSpan.Zero)
            updated = WithOwnTime(session, updated, current);
        else if (!AcceptAfterSeek(playing, updated.PositionNow(), duration, out var held))
            updated = updated with { Position = held, PositionAt = DateTime.UtcNow };

        if (onlyIfChanged)
        {
            var drift = Math.Abs((updated.PositionNow() - current.PositionNow()).TotalSeconds);
            var same = updated.IsPlaying == current.IsPlaying
                       && updated.Duration == current.Duration
                       && drift < 1.5;

            if (same)
                return;
        }

        Publish(updated);
    }

    private async Task RefreshAsync()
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
            var cover = await LoadCoverAsync(props.Thumbnail, $"{Id(session)} / {props.Artist} - {props.Title}");

            // Пока грузили обложку, мог прийти более свежий запрос или смениться сессия.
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

            if (duration <= TimeSpan.Zero)
                info = WithOwnTime(session, info, null);

            Publish(info);

            // Приложения нередко кладут обложку в сессию с задержкой, у некоторых декодер не справляется сразу.
            if (cover == null)
                _ = RetryCoverAsync(session, info.Title, info.Artist);

            // Ни система, ни интерфейс плеера длительность не дали: ищем аудиофайл, который он играет.
            if (info.Duration <= TimeSpan.Zero)
                StartLocate(session, info);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicService.RefreshAsync");
        }
    }

    // Время не заполнено в сессии (так у Lumisense): берём его у интерфейса плеера, если он есть.
    private MusicInfo WithOwnTime(GlobalSystemMediaTransportControlsSession session, MusicInfo info, MusicInfo? previous)
    {
        var state = PlayerRemotes.ForAppId(Id(session))?.Read(0, _settings);
        if (state != null)
        {
            // Часы правим только при настоящем расхождении: округлённое плеером время дёргает текст песни.
            var position = PositionSync.Start(state.Position, state.Coarse);
            if (!AcceptAfterSeek(info.IsPlaying, position, state.Duration, out var held))
            {
                return info with
                {
                    Duration = state.Duration,
                    Position = held,
                    PositionAt = DateTime.UtcNow,
                    CanSeek = state.CanSeek
                };
            }

            if (previous != null && previous.Title == info.Title && previous.Artist == info.Artist
                && previous.IsPlaying && info.IsPlaying && previous.Duration > TimeSpan.Zero)
            {
                position = PositionSync.Follow(previous.PositionNow(), state.Position, state.Coarse, out _);
            }

            return info with
            {
                Duration = state.Duration,
                Position = position,
                PositionAt = DateTime.UtcNow,
                CanSeek = state.CanSeek
            };
        }

        if (previous != null && previous.Duration > TimeSpan.Zero && previous.Title == info.Title)
        {
            return info with
            {
                Duration = previous.Duration,
                Position = previous.PositionNow(),
                PositionAt = DateTime.UtcNow,
                CanSeek = false
            };
        }

        return info;
    }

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

            Publish(current with { Duration = duration, CanSeek = false });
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
                var cover = await LoadCoverAsync(props.Thumbnail, $"повтор через {delay} мс: {Id(session)} / {artist} - {title}");
                if (cover == null)
                    continue;

                current = _current;
                if (current != null && current.Title == title && current.Artist == artist)
                {
                    Publish(current with { Cover = cover });
                    Log.Write($"Cover: получена с повтора ({delay} мс): {artist} - {title}");
                }

                return;
            }
            catch (Exception ex)
            {
                Log.Write(ex, "MusicService.RetryCover");
            }
        }

        Log.Write($"Cover: так и не удалось получить обложку: {artist} - {title}");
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

            var head = string.Join(" ", bytes.Take(8).Select(b => b.ToString("X2")));
            Log.Write($"Cover: миниатюра получена, {bytes.Length} байт, тип \"{winrtStream.ContentType}\", начало {head} ({context})");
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
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private void Publish(MusicInfo? info)
    {
        _current = info;
        Changed?.Invoke(info);
    }

    public void Dispose()
    {
        _poll?.Dispose();
        _poll = null;

        lock (_gate)
        {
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
