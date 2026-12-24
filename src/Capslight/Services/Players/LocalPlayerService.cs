using System.Diagnostics;
using System.Windows;
using Capslight.Activities.Music;
using Capslight.Core;
using NAudio.CoreAudioApi;

namespace Capslight.Services;

/// <summary>
/// Локальные плееры без медиасессии (foobar2000, AIMP, VLC): играющий плеер определяется по звуковым сессиям,
/// название берётся из заголовка окна. Время идёт по часам с момента, когда трек заметили.
/// </summary>
public sealed class LocalPlayerService : IDisposable
{
    private const float AudiblePeak = 0.0015f;
    private const int SilentPollsBeforePause = 2;
    private const double PollSeconds = 1.5;

    private readonly AppSettings _settings;
    private readonly System.Threading.Timer _timer;

    private readonly object _gate = new();

    private MusicInfo? _last;
    private int _lastProcessId;
    private PlayerRemote? _lastRemote;
    private bool _youtubeMusicActive;
    private bool _coverLoading;
    private int _coverAttempts;
    private DateTime _coverRetryAt = DateTime.MinValue;
    private int _silentPolls;
    private int _locateVersion;

    public LocalPlayerService(AppSettings settings)
    {
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Новое состояние локального плеера или null, если его больше нет. Приходит в UI-потоке.</summary>
    public event Action<MusicInfo?>? Changed;

    public void Start() => _timer.Change(1200, 1500);

    private void Poll()
    {
        try
        {
            lock (_gate)
                PollCore();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LocalPlayerService.Poll");
        }
    }

    // Чуть дольше, чем остров держит музыку после паузы.
    private int SilentPollsBeforeForget =>
        (int)Math.Ceiling(Math.Max(2, _settings.MusicHideAfterPauseSeconds) / PollSeconds) + 2;

    // Если API YouTube Music отвечает, трек берётся оттуда, а определение по звуку и окну не нужно.
    private bool TryYoutubeMusic()
    {
        if (!_settings.YoutubeMusicApiEnabled)
            return false;

        YoutubeMusicSong? song = null;
        if (Process.GetProcessesByName("YouTube Music").Length > 0)
            song = YoutubeMusicApi.Read(_settings);

        if (song == null)
        {
            if (_youtubeMusicActive)
            {
                _youtubeMusicActive = false;
                Forget(); // приложение закрыли или выключили API: убираем трек сразу
            }

            return false;
        }

        _silentPolls = 0;
        var playing = !song.IsPaused;
        var coarse = YoutubeMusicApi.IsCoarse;
        var sameTrack = _youtubeMusicActive && _last != null && _last.Title == song.Title && _last.Artist == song.Artist;
        _youtubeMusicActive = true;
        _lastRemote = PlayerRemotes.For("YouTube Music");
        _lastProcessId = 0;

        var now = DateTime.UtcNow;
        var info = new MusicInfo(song.Title, song.Artist, playing, sameTrack ? _last!.Cover : null,
            song.Duration, PositionSync.Start(song.Position, coarse), now, 1.0,
            IsLocal: true, CanSeek: song.Duration > TimeSpan.Zero, Source: "YouTube Music");

        if (!sameTrack)
        {
            _coverAttempts = 0;
            Publish(info);
        }
        else
        {
            // Время плеера округлено до секунды: часы острова правим только при настоящем расхождении.
            var position = PositionSync.Follow(_last!.PositionNow(), song.Position, coarse, out var corrected);
            if (!playing || _last.IsPlaying != playing)
                position = PositionSync.Start(song.Position, coarse);

            if (corrected || _last.IsPlaying != playing || Math.Abs((_last.Duration - song.Duration).TotalSeconds) > 1.0)
                Publish(info with { Position = position });
        }

        // Обложка: адрес мог появиться не сразу, а загрузка могла не получиться, так что пробуем несколько раз.
        var current = _last;
        if (song.ImageUrl != null && current is { Cover: null } && !_coverLoading
            && _coverAttempts < 4 && now >= _coverRetryAt)
        {
            StartCover(song.ImageUrl, song.VideoId, current);
        }

        return true;
    }

    private async void StartCover(string url, string? videoId, MusicInfo track)
    {
        _coverLoading = true;
        _coverAttempts++;

        try
        {
            var cover = await YoutubeMusicApi.LoadCoverAsync(url, videoId);
            if (cover == null)
            {
                Log.Write($"LocalPlayerService: обложка не загрузилась (попытка {_coverAttempts} из 4)");
                _coverRetryAt = DateTime.UtcNow.AddSeconds(5);
                return;
            }

            lock (_gate)
            {
                if (_last != null && _last.Title == track.Title && _last.Artist == track.Artist)
                    Publish(_last with { Cover = cover });
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LocalPlayerService.StartCover");
        }
        finally
        {
            _coverLoading = false;
        }
    }

    /// <summary>Переключение и пауза через интерфейс плеера; false, если его нет (остаются медиаклавиши).</summary>
    public bool TryControl(PlayerCommand command)
    {
        bool viaApi;
        lock (_gate)
            viaApi = _youtubeMusicActive;

        return viaApi && YoutubeMusicApi.Control(command, _settings);
    }

    private void PollCore()
    {
        if (!_settings.LocalPlayersEnabled)
        {
            Forget();
            return;
        }

        if (TryYoutubeMusic())
            return;

        var found = FindPlayingPlayer(out var foundProcessId, out var foundProcessName);
        if (found != null)
        {
            _silentPolls = 0;

            // Если у плеера есть свой интерфейс (AIMP, PotPlayer, VLC и др.), позицию и длительность отдаёт он сам,
            // и ему можно сказать «перемотай»: данные точные.
            _lastRemote = PlayerRemotes.For(foundProcessName);
            _lastProcessId = foundProcessId;
            var remote = _lastRemote?.Read(foundProcessId, _settings);
            if (remote != null)
            {
                found = found with
                {
                    Duration = remote.Duration,
                    Position = PositionSync.Start(remote.Position, remote.Coarse),
                    PositionAt = DateTime.UtcNow,
                    CanSeek = remote.CanSeek
                };
            }

            var trackKnown = _last != null && _last.Title == found.Title && _last.Artist == found.Artist;

            if (remote != null && trackKnown && _last!.IsPlaying)
            {
                // Тот же трек идёт: часы острова правим, только если они разошлись с плеером (перемотали, подвисло),
                // иначе текст песни дёргается от каждого округлённого значения.
                var position = PositionSync.Follow(_last.PositionNow(), remote.Position, remote.Coarse, out var corrected);
                if (corrected || Math.Abs((_last.Duration - remote.Duration).TotalSeconds) > 1.0)
                    Publish(found with { Position = position, PositionAt = DateTime.UtcNow });

                return;
            }

            if (_last == null || _last.Title != found.Title || _last.Artist != found.Artist || !_last.IsPlaying)
            {
                var sameTrack = trackKnown;

                // Тот же трек после паузы: время продолжает идти с того места, где остановилось,
                // а длительность, уже прочитанная из файла, не теряется.
                if (sameTrack && remote == null)
                    found = found with { Position = _last!.Position, PositionAt = DateTime.UtcNow, Duration = _last.Duration,
                        CanSeek = _last.CanSeek && _lastRemote is LumisenseRemote };

                Publish(found);

                if (!sameTrack && found.Duration <= TimeSpan.Zero)
                    StartLocate(found, foundProcessId);
            }

            return;
        }

        if (_last == null)
            return;

        _silentPolls++;

        if (_silentPolls == SilentPollsBeforePause && _last.IsPlaying)
            Publish(_last with { IsPlaying = false, Position = _last.PositionNow(), PositionAt = DateTime.UtcNow });
        else if (_silentPolls >= SilentPollsBeforeForget)
            Forget();
    }

    private MusicInfo? FindPlayingPlayer(out int bestProcessId, out string bestProcessName)
    {
        bestProcessId = 0;
        bestProcessName = string.Empty;
        var names = new HashSet<string>(_settings.LocalPlayerProcesses, StringComparer.OrdinalIgnoreCase);
        MusicInfo? best = null;
        var bestPeak = AudiblePeak;

        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = device.AudioSessionManager.Sessions;

        for (var i = 0; i < sessions.Count; i++)
        {
            try
            {
                var session = sessions[i];
                var processId = (int)session.GetProcessID;
                if (processId <= 0)
                    continue;

                using var process = Process.GetProcessById(processId);
                if (!names.Contains(process.ProcessName))
                    continue;

                var peak = session.AudioMeterInformation.MasterPeakValue;
                if (peak <= bestPeak)
                    continue;

                var parsed = LocalTitleParser.Parse(process.MainWindowTitle);
                if (parsed == null)
                    continue;

                bestPeak = peak;
                bestProcessId = processId;
                bestProcessName = process.ProcessName;
                best = new MusicInfo(
                    parsed.Title,
                    parsed.Artist.Length > 0 ? parsed.Artist : process.ProcessName,
                    IsPlaying: true,
                    Cover: null,
                    Duration: TimeSpan.Zero,
                    Position: TimeSpan.Zero,
                    PositionAt: DateTime.UtcNow,
                    Rate: 1.0,
                    IsLocal: true,
                    Source: process.ProcessName);
            }
            catch
            {
                // сессия закрылась, пока мы её смотрели, или процесс недоступен: пропускаем
            }
        }

        return best;
    }

    private async void StartLocate(MusicInfo track, int processId)
    {
        var version = Interlocked.Increment(ref _locateVersion);

        try
        {
            var duration = await LocalAudioLocator.FindDurationAsync(processId, track.Title, track.Artist, _settings,
                () => version == Volatile.Read(ref _locateVersion));

            if (duration <= TimeSpan.Zero)
                return;

            lock (_gate)
            {
                if (version != _locateVersion || _last == null || _last.Title != track.Title || _last.Artist != track.Artist)
                    return;

                Publish(_last with { Duration = duration, CanSeek = _last.CanSeek || _lastRemote is LumisenseRemote });
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LocalPlayerService.StartLocate");
        }
    }

    /// <summary>
    /// Перематывает локальный плеер на указанное место через его собственный интерфейс (см. PlayerRemotes);
    /// у плееров без такого интерфейса перемотки нет. true, если плеер принял команду.
    /// </summary>
    public bool Seek(TimeSpan position)
    {
        PlayerRemote? remote;
        MusicInfo? track;
        int processId;
        lock (_gate)
        {
            track = _last;
            remote = _last is { IsLocal: true, CanSeek: true } ? _lastRemote : null;
            processId = _lastProcessId;
        }

        if (remote == null || track == null || remote.Seek(processId, track.PositionNow(), position, _settings) is not { } applied)
            return false;

        lock (_gate)
        {
            if (_last != null && processId == _lastProcessId && _last.Title == track.Title && _last.Artist == track.Artist)
                Publish(_last with { Position = applied, PositionAt = DateTime.UtcNow });
        }

        return true;
    }

    private void Publish(MusicInfo? info)
    {
        _last = info;
        Application.Current?.Dispatcher.InvokeAsync(() => Changed?.Invoke(info));
    }

    private void Forget()
    {
        _silentPolls = 0;
        if (_last == null)
            return;

        Publish(null);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _locateVersion);
        _timer.Dispose();
    }
}
