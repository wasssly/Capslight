using System.Diagnostics;
using System.IO;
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

    private Process? _process;
    private string? _path;
    private bool _stopping;
    private RecordingAudio? _audio;
    private string? _audioPath;
    private double _audioOffset;

    /// <summary>Писать ещё и звук системы (loopback). Читается при старте записи.</summary>
    public bool RecordAudio { get; set; } = true;

    public static string VideoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Capslight");

    /// <summary>Запись идёт или остановка ещё заканчивается.</summary>
    public bool IsRecording => _process != null;

    public DateTime StartedAt { get; private set; }

    /// <summary>Состояние изменилось (true: пошла запись). Вызывается из любого потока.</summary>
    public event Action<bool>? StateChanged;

    /// <summary>Запись закончилась: путь к файлу или null, если файла нет (ffmpeg не смог записать).</summary>
    public event Action<string?>? Finished;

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
    public bool Start()
    {
        if (IsRecording)
            return true;

        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return false;

        try
        {
            Directory.CreateDirectory(VideoFolder);
            _path = Path.Combine(VideoFolder, $"Capslight {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4");

            // Чётные размеры нужны кодеку yuv420p; pad дописывает недостающий пиксель.
            var arguments = "-y -f gdigrab -framerate 30 -draw_mouse 1 -i desktop "
                            + "-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2\" "
                            + "-c:v libx264 -preset ultrafast -crf 25 -pix_fmt yuv420p -movflags +faststart "
                            + $"\"{_path}\"";

            var process = new Process
            {
                StartInfo = new ProcessStartInfo(ffmpeg, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                },
                EnableRaisingEvents = true
            };

            // Вывод ffmpeg никому не нужен, но его нужно вычитывать: иначе заполненный буфер остановит запись.
            process.ErrorDataReceived += (_, _) => { };
            process.OutputDataReceived += (_, _) => { };
            process.Exited += (_, _) => OnExited(process);

            // Звук начинается раньше картинки: ffmpeg запускается и открывает экран не мгновенно. Разницу
            // (оценка 0,45 с) учтёт склейка, сдвинув звук.
            var audioStart = DateTime.UtcNow;
            if (RecordAudio)
            {
                _audioPath = Path.ChangeExtension(_path, ".wav");
                _audio = RecordingAudio.TryStart(_audioPath);
            }

            process.Start();
            _audioOffset = _audio == null ? 0 : (DateTime.UtcNow - audioStart).TotalSeconds + 0.45;
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();

            _process = process;
            _stopping = false;
            StartedAt = DateTime.Now;
            StateChanged?.Invoke(true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            Log.Write(ex, "ScreenRecorder.Start");
            _process = null;
            return false;
        }
    }

    /// <summary>Остановить запись: ffmpeg дописывает файл и закрывается сам, дольше шести секунд ждать не будем.</summary>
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
                if (!process.WaitForExit(StopTimeoutMs))
                    process.Kill();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Write(ex, "ScreenRecorder.Stop");
            }
        });
    }

    /// <summary>Остановить и дождаться конца (при выходе из программы), иначе ffmpeg остался бы писать в фоне.</summary>
    public void StopAndWait()
    {
        var process = _process;
        if (process == null)
            return;

        _stopping = true;
        try
        {
            process.StandardInput.WriteLine("q");
            process.StandardInput.Flush();
            if (!process.WaitForExit(StopTimeoutMs / 2))
                process.Kill();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Write(ex, "ScreenRecorder.StopAndWait");
        }

        // При выходе звук не склеивается: временный файл звука закрывается и удаляется.
        var audio = _audio;
        _audio = null;
        CleanupAudio(audio, _audioPath);
    }

    private void OnExited(Process process)
    {
        var path = _path;
        var good = false;
        try
        {
            // Файл есть и не пустой: запись удалась (ffmpeg возвращает ненулевой код и после «q» на некоторых сборках).
            good = path != null && File.Exists(path) && new FileInfo(path).Length > 1024;
        }
        catch (IOException ex)
        {
            Log.Write(ex, "ScreenRecorder.OnExited");
        }

        var ffmpeg = process.StartInfo.FileName;
        var audio = _audio;
        var audioPath = _audioPath;
        var offset = _audioOffset;
        _audio = null;
        _process = null;
        process.Dispose();
        StateChanged?.Invoke(false);

        // Склейка может занять несколько секунд на длинной записи: не держим поток события процесса.
        _ = Task.Run(() =>
        {
            if (good && audio != null && audioPath != null && path != null)
                Mux(ffmpeg, path, audioPath, offset, audio);
            else
                CleanupAudio(audio, audioPath);

            Finished?.Invoke(good ? path : null);
        });
    }

    // Видео копируется как есть, звук кодируется в AAC. Если склейка не удалась, остаётся запись без звука.
    private static void Mux(string ffmpeg, string video, string wav, double offset, RecordingAudio audio)
    {
        try
        {
            audio.Stop();
            var output = Path.ChangeExtension(video, ".mux.mp4");
            var arguments = $"-y -i \"{video}\" -itsoffset {offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} "
                            + $"-i \"{wav}\" -map 0:v -map 1:a -c:v copy -c:a aac -b:a 192k -shortest \"{output}\"";

            using var process = Process.Start(new ProcessStartInfo(ffmpeg, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            });

            if (process == null)
                return;

            process.ErrorDataReceived += (_, _) => { };
            process.OutputDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            process.WaitForExit(5 * 60 * 1000);

            if (File.Exists(output) && new FileInfo(output).Length > 1024)
                File.Move(output, video, overwrite: true);
            else if (File.Exists(output))
                File.Delete(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            Log.Write(ex, "ScreenRecorder.Mux");
        }
        finally
        {
            CleanupAudio(null, wav);
        }
    }

    private static void CleanupAudio(RecordingAudio? audio, string? wav)
    {
        audio?.Stop();
        try
        {
            if (wav != null && File.Exists(wav))
                File.Delete(wav);
        }
        catch (IOException ex)
        {
            Log.Write(ex, "ScreenRecorder.CleanupAudio");
        }
    }
}
