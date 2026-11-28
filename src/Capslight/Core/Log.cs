using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
namespace Capslight.Core;

/// <summary>
/// Журнал в %LOCALAPPDATA%\Capslight\Logs: на каждый запуск новый файл, хранятся последние 30.
/// Никогда не бросает исключений; одинаковые ошибки пишутся не чаще раза в минуту.
/// </summary>
internal static class Log
{
    private const int KeepFiles = 30;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Last, int Skipped)> Repeats = new();
    private static string? _path;

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslight", "Logs");

    public static string FilePath => _path ?? Path.Combine(Folder, "Capslight.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
                Append(message);
        }
        catch
        {
            // лог не должен ронять приложение
        }
    }

    public static void Write(Exception ex, string context)
    {
        try
        {
            lock (Gate)
            {
                // Ключ без цифр: «таймаут 0,7 с» и «таймаут 0,8 с» считаются одной ошибкой.
                var key = context + "|" + ex.GetType().Name + "|" + Regex.Replace(ex.Message, @"\d+", "N");
                var now = DateTime.UtcNow;

                if (Repeats.TryGetValue(key, out var seen) && now - seen.Last < RepeatWindow)
                {
                    Repeats[key] = (seen.Last, seen.Skipped + 1);
                    return;
                }

                var skipped = Repeats.TryGetValue(key, out var old) ? old.Skipped : 0;
                Repeats[key] = (now, 0);

                var note = skipped > 0 ? $" (такая же ошибка повторялась ещё {skipped} раз за последнюю минуту)" : string.Empty;
                Append($"{context}: {ex}{note}");
            }
        }
        catch
        {
            // лог не должен ронять приложение
        }
    }

    public static void Open()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Write(ex, "Log.Open");
        }
    }

    private static void Append(string message)
    {
        if (_path == null)
            StartFile();

        File.AppendAllText(_path!, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
    }

    private static void StartFile()
    {
        Directory.CreateDirectory(Folder);
        _path = Path.Combine(Folder, $"Capslight-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");

        try
        {
            var old = new DirectoryInfo(Folder).GetFiles("Capslight-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(KeepFiles);

            foreach (var file in old)
            {
                try { file.Delete(); } catch { /* занят или уже удалён */ }
            }
        }
        catch
        {
            // чистка не обязательна
        }
    }
}
