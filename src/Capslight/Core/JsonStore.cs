using System.IO;
using System.Text.Json;

namespace Capslight.Core;

internal static class JsonStore
{
    private static readonly object Gate = new();
    private static readonly object QueueLock = new();
    private static Task _pending = Task.CompletedTask;

    public static void Write(string path, string json, bool backup = false)
    {
        lock (Gate)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, json);
                if (backup && File.Exists(path))
                    File.Replace(temp, path, path + ".bak");
                else
                    File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    // В очередь поступают снимки, чтобы старое сохранение не обогнало новое при выходе.
    public static void Enqueue<T>(string path, T snapshot, string context, JsonSerializerOptions? options = null)
    {
        lock (QueueLock)
        {
            _pending = _pending.ContinueWith(_ =>
            {
                try { Write(path, JsonSerializer.Serialize(snapshot, options)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Write(ex, context);
                }
            }, TaskScheduler.Default);
        }
    }

    public static void Flush()
    {
        Task last;
        lock (QueueLock)
            last = _pending;
        last.GetAwaiter().GetResult();
    }
}
