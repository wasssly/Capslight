using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Следит за папкой «Загрузки» и показывает карточку, когда в ней появился готовый файл.
/// Недокачанные файлы браузеров и торрент-клиентов (.crdownload, .part, .tmp и т. п.) пропускаются:
/// карточка приходит после переименования в итоговое имя, когда размер перестал меняться.
/// </summary>
public sealed class DownloadWatcher : IDisposable
{
    private static readonly HashSet<string> PartialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".partial", ".tmp", ".temp", ".download", ".opdownload", ".!ut", ".bc!", ".aria2", ".filepart"
    };

    private readonly Action<Toast> _post;
    private readonly Func<bool> _enabled;
    private readonly ConcurrentDictionary<string, DateTime> _recent = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;

    public DownloadWatcher(Action<Toast> post, Func<bool> enabled)
    {
        _post = post;
        _enabled = enabled;
    }

    public void Start()
    {
        try
        {
            var folder = DownloadsFolder();
            if (folder == null || !Directory.Exists(folder))
                return;

            _watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size,
                InternalBufferSize = 32 * 1024
            };
            _watcher.Created += (_, e) => Consider(e.FullPath);
            _watcher.Renamed += (_, e) => Consider(e.FullPath);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "DownloadWatcher.Start");
        }
    }

    private void Consider(string path)
    {
        if (!_enabled() || IsPartial(path))
            return;

        // Одно скачивание порождает несколько событий подряд: берём первое.
        var now = DateTime.UtcNow;
        foreach (var old in _recent.Where(p => now - p.Value > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToList())
            _recent.TryRemove(old, out _);

        if (!_recent.TryAdd(path, now))
            return;

        _ = Task.Run(() => WaitAndPostAsync(path));
    }

    private static bool IsPartial(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name) || name.StartsWith('.') || name.StartsWith("~$"))
            return true;

        if (PartialExtensions.Contains(Path.GetExtension(name)))
            return true;

        return Directory.Exists(path);
    }

    private async Task WaitAndPostAsync(string path)
    {
        try
        {
            long lastSize = -1;
            var stableSince = DateTime.UtcNow;

            // Ждём до двух минут, пока файл перестанет расти и освободится.
            for (var i = 0; i < 240; i++)
            {
                await Task.Delay(500);

                if (!File.Exists(path))
                    return; // файл переименовали (там сработает Renamed) или удалили

                long size;
                try
                {
                    size = new FileInfo(path).Length;
                }
                catch (IOException)
                {
                    continue;
                }

                if (size != lastSize)
                {
                    lastSize = size;
                    stableSince = DateTime.UtcNow;
                    continue;
                }

                if (DateTime.UtcNow - stableSince < TimeSpan.FromSeconds(1.5) || !IsUnlocked(path))
                    continue;

                if (_enabled())
                {
                    _post(new Toast(ToastKind.Good, "Download", Path.GetFileName(path), Loc.T("toast.downloadDone"), Launch: path));
                }

                return;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "DownloadWatcher.WaitAndPost");
        }
    }

    private static bool IsUnlocked(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? DownloadsFolder()
    {
        try
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrEmpty(path))
                        return path;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
        }
        catch
        {
            // берём путь по умолчанию
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint flags, IntPtr token, out IntPtr path);

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
    }
}
