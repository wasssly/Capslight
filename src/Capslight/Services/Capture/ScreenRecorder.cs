using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Запись экрана в MP4. Кодирует ffmpeg (gdigrab + x264): он запускается скрытым процессом и останавливается командой «q»,
/// чтобы файл закрылся корректно. Capslight сам видео не кодирует, поэтому ffmpeg.exe должен лежать рядом с Capslight.exe,
/// в папке данных Capslight или быть в PATH.
/// </summary>
public sealed class ScreenRecorder
{
    private const int StopTimeoutMs = 6000;

    public static ScreenRecorder Instance { get; } = new();

    private volatile Process? _process;
    private Task _completion = Task.CompletedTask;
    private volatile bool _stopping;
    private volatile bool _forced;

    /// <summary>Писать ещё и звук системы (loopback). Читается при старте записи.</summary>
    public bool RecordAudio { get; set; } = true;

    public static string VideoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Capslight");

    /// <summary>Запись идёт или остановка ещё заканчивается.</summary>
    public bool IsRecording => _process != null;

    private readonly Stopwatch _elapsed = new();
    public TimeSpan Elapsed => _elapsed.Elapsed;

    /// <summary>Состояние изменилось (true: пошла запись). Вызывается из любого потока.</summary>
    public event Action<bool>? StateChanged;

    /// <summary>Запись закончилась: путь к файлу или null, если файла нет (ffmpeg не смог записать).</summary>
    public event Action<string?, bool, bool>? Finished;

    public static string? FindFfmpeg()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(AppSettings.SettingsDirectory, "ffmpeg", "ffmpeg.exe")
        };

        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            if (!string.IsNullOrWhiteSpace(folder))
                candidates.Add(Path.Combine(folder.Trim(), "ffmpeg.exe"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Начать запись. false: ffmpeg не найден или не запустился (причина в журнале).</summary>
    public bool Start(string area = "Default")
    {
        if (IsRecording)
            return true;

        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return false;

        Process? process = null;
        RecordingAudio? audio = null;
        string? wav = null;
        try
        {
            Directory.CreateDirectory(VideoFolder);
            var path = ScreenCapture.NewPath(VideoFolder, ".mp4");
            var region = "";
            if (area == "Cursor")
            {
                var m = ScreenCapture.MonitorUnderCursor();
                region = $"-offset_x {m.X} -offset_y {m.Y} -video_size {m.Width}x{m.Height} ";
            }

            var arguments = "-n -f gdigrab -framerate 30 -draw_mouse 1 " + region + "-i desktop "
                            + "-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2\" "
                            + "-c:v libx264 -preset ultrafast -crf 25 -pix_fmt yuv420p -movflags +faststart "
                            + $"\"{path}\"";
            var start = Stopwatch.GetTimestamp();
            if (RecordAudio)
            {
                wav = Path.ChangeExtension(path, ".wav");
                audio = RecordingAudio.TryStart(wav);
            }

            process = new Process
            {
                StartInfo = new ProcessStartInfo(ffmpeg, arguments)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
                }
            };
            if (!process.Start())
                throw new InvalidOperationException();

            // Захват звука начинается до открытия видеоустройства FFmpeg.
            var offset = Stopwatch.GetElapsedTime(start).TotalSeconds + 0.45;
            _process = process;
            _stopping = false;
            _forced = false;
            _elapsed.Restart();
            _completion = Task.Run(() => FinishAsync(process, path, wav, audio, offset));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write(ex, "ScreenRecorder.Start");
            process?.Dispose();
            _process = null;
            CloseAudio(audio, wav);
            return false;
        }
        StateChanged?.Invoke(IsRecording);
        return true;
    }

    public void Stop()
    {
        var process = _process;
        if (process == null || _stopping)
            return;

        _stopping = true;
        _ = Task.Run(() =>
        {
            try
            {
                process.StandardInput.WriteLine("q");
                process.StandardInput.Flush();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Write(ex, "ScreenRecorder.Stop");
            }

            try
            {
                if (!process.WaitForExit(StopTimeoutMs))
                {
                    _forced = true;
                    process.Kill();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (ReferenceEquals(_process, process))
                    Log.Write(ex, "ScreenRecorder.WaitForExit");
            }
        });
    }

    public void FinishOnExit()
    {
        Stop();
        var pending = _completion;
        // Потоки пула завершаются вместе с WPF. До конца склейки удерживаем процесс без блокировки диспетчера.
        if (!pending.IsCompleted)
            new Thread(() => pending.GetAwaiter().GetResult()) { IsBackground = false }.Start();
    }

    private async Task FinishAsync(Process process, string path, string? wav, RecordingAudio? audio,
        double offset)
    {
        var good = false;
        var sound = wav == null;
        var recoverable = false;
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            _elapsed.Stop();
            good = !_forced && (process.ExitCode == 0 || _stopping) && File.Exists(path) && new FileInfo(path).Length > 1024;
            if (good && audio != null && wav != null)
            {
                audio.Stop();
                try
                {
                    var pair = AudioPair.Read(path, offset);
                    if (pair != null)
                    {
                        JsonStore.Write(path + ".audio.json", JsonSerializer.Serialize(pair));
                        recoverable = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Write(ex, "ScreenRecorder.SaveOffset");
                }
                sound = Mux(process.StartInfo.FileName, path, wav, offset);
                if (sound && recoverable)
                    File.Delete(path + ".audio.json");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write(ex, "ScreenRecorder.Finish");
        }
        finally
        {
            CloseAudio(audio, sound || audio == null || !File.Exists(path) ? wav : null);
            process.Dispose();
            _process = null;
            StateChanged?.Invoke(false);
        }
        Finished?.Invoke(good ? path : null, sound, !sound && recoverable);
    }

    internal sealed record AudioPair(double Offset, long VideoBytes, long VideoTime, long AudioBytes, long AudioTime)
    {
        public long RecoveredBytes { get; init; }
        public long RecoveredTime { get; init; }

        internal bool MatchesOriginals(string video) =>
            this with { RecoveredBytes = 0, RecoveredTime = 0 } == Read(video, Offset);

        public static AudioPair? Read(string video, double offset)
        {
            var mp4 = new FileInfo(video);
            var wav = new FileInfo(Path.ChangeExtension(video, ".wav"));
            if (!mp4.Exists || !wav.Exists || mp4.Length <= 1024 || wav.Length <= 44 ||
                !double.IsFinite(offset) || offset is < 0 or > 300)
                return null;
            return new(offset, mp4.Length, mp4.LastWriteTimeUtc.Ticks, wav.Length, wav.LastWriteTimeUtc.Ticks);
        }
    }

    internal static bool RecoverAudio(string video)
    {
        try
        {
            // Пути берём только из выбора пользователя. Метаданные хранят сдвиг и признаки исходной пары.
            if (!video.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || FindFfmpeg() is not { } ffmpeg)
                return false;
            var pair = ReadPair(video);
            if (pair == null || !pair.MatchesOriginals(video) ||
                !Mux(ffmpeg, video, Path.ChangeExtension(video, ".wav"), pair.Offset, recover: true))
                return false;

            try
            {
                var copy = new FileInfo(Path.ChangeExtension(video, ".recovered.mp4"));
                JsonStore.Write(video + ".audio.json", JsonSerializer.Serialize(pair with
                {
                    RecoveredBytes = copy.Length, RecoveredTime = copy.LastWriteTimeUtc.Ticks
                }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Копия уже готова, но без её метки автоматическая очистка недоступна.
                Log.Write(ex, "ScreenRecorder.MarkRecovery");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Runtime.InteropServices.ExternalException or JsonException)
        {
            Log.Write(ex, "ScreenRecorder.RecoverAudio");
            return false;
        }
    }

    private static AudioPair? ReadPair(string video)
    {
        var metadata = new FileInfo(video + ".audio.json");
        return metadata.Exists && metadata.Length <= 4096
            ? JsonSerializer.Deserialize<AudioPair>(File.ReadAllText(metadata.FullName)) : null;
    }

    internal enum CleanupStatus { Moved, Missing, Failed, Skipped, Cancelled }
    internal sealed record CleanupResult(CleanupStatus Video, CleanupStatus Audio, CleanupStatus Metadata)
    {
        public bool Complete => Metadata == CleanupStatus.Moved;
    }

    internal static CleanupResult? CleanSources(string copy, bool confirmed, Action<string>? recycle = null)
    {
        const string suffix = ".recovered.mp4";
        if (!confirmed || !copy.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var video = copy[..^suffix.Length] + ".mp4";
            var pair = ReadPair(video);
            using var kept = File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (pair == null || pair.RecoveredBytes <= 1024 || kept.Length != pair.RecoveredBytes ||
                File.GetLastWriteTimeUtc(copy).Ticks != pair.RecoveredTime)
                return null;

            recycle ??= MoveToBin;
            var audio = Path.ChangeExtension(video, ".wav");
            if (File.Exists(video) && File.Exists(audio) && !pair.MatchesOriginals(video))
                return null;
            var mp4 = Move(video, pair.VideoBytes, pair.VideoTime);
            var wav = mp4 == CleanupStatus.Cancelled ? CleanupStatus.Skipped :
                Move(audio, pair.AudioBytes, pair.AudioTime);
            // При частичной очистке метки нужны для повторной проверки оставшихся файлов.
            var metadata = Done(mp4) && Done(wav)
                ? Move(video + ".audio.json") : CleanupStatus.Skipped;
            return new(mp4, wav, metadata);

            static bool Done(CleanupStatus status) => status is CleanupStatus.Moved or CleanupStatus.Missing;

            CleanupStatus Move(string path, long? bytes = null, long? time = null)
            {
                try
                {
                    if (bytes.HasValue)
                    {
                        var file = new FileInfo(path);
                        if (file.Length != bytes || file.LastWriteTimeUtc.Ticks != time)
                            return CleanupStatus.Skipped;
                    }
                    else if (ReadPair(video) != pair)
                        return CleanupStatus.Skipped;
                    recycle(path);
                    return CleanupStatus.Moved;
                }
                catch (FileNotFoundException) { return CleanupStatus.Missing; }
                catch (OperationCanceledException) { return CleanupStatus.Cancelled; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                               or System.ComponentModel.Win32Exception)
                {
                    Log.Write(ex, "ScreenRecorder.MoveToBin");
                    return CleanupStatus.Failed;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Log.Write(ex, "ScreenRecorder.CleanSources");
            return null;
        }
    }

    private static void MoveToBin(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
            Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);

    internal static bool CanReplace(bool exited, int exitCode, long bytes) =>
        exited && exitCode == 0 && bytes > 1024;

    private static bool Mux(string ffmpeg, string video, string wav, double offset, bool recover = false)
    {
        var output = Path.ChangeExtension(video, Guid.NewGuid().ToString("N") + ".mux.mp4");
        var delay = offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var arguments = $"-n -i \"{video}\" -itsoffset -{delay} -i \"{wav}\" "
                        + $"-map 0:v -map 1:a -c:v copy -c:a aac -b:a 192k \"{output}\"";
        using var process = Process.Start(new ProcessStartInfo(ffmpeg, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true
        });
        if (process == null)
            return false;

        if (!process.WaitForExit(5 * 60 * 1000))
        {
            process.Kill();
            if (process.WaitForExit(StopTimeoutMs))
                File.Delete(output);
            return false;
        }

        if (!File.Exists(output) || !CanReplace(process.HasExited, process.ExitCode, new FileInfo(output).Length))
        {
            File.Delete(output);
            return false;
        }

        var destination = recover ? Path.ChangeExtension(video, ".recovered.mp4") : video;
        try { File.Move(output, destination, overwrite: !recover); }
        finally { File.Delete(output); }
        return true;
    }

    private static void CloseAudio(RecordingAudio? audio, string? wav)
    {
        try
        {
            audio?.Stop();
            if (wav != null)
                File.Delete(wav);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write(ex, "ScreenRecorder.CloseAudio");
        }
    }
}
