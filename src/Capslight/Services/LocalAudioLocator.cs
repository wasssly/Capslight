using System.IO;
using System.Text.RegularExpressions;
using Capslight.Core;
using NAudio.Wave;
using Windows.Storage;

namespace Capslight.Services;

/// <summary>
/// Находит аудиофайл, который играет локальный плеер, и читает из него длительность.
/// Сначала смотрит, какие аудиофайлы держит открытыми процесс плеера; если не вышло (плеер запущен с повышенными
/// правами или не держит файл), ищет файл по названию в папках с музыкой.
/// </summary>
public static partial class LocalAudioLocator
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma", ".ogg", ".opus", ".ape", ".wv", ".mka",
        ".aiff", ".aif", ".alac", ".mp2", ".mpc", ".dsf", ".dff", ".oga"
    };

    private static readonly Dictionary<string, string?> LibraryCache = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonLetterRegex();

    private static string Normalize(string value) => NonLetterRegex().Replace(value.ToLowerInvariant(), string.Empty);

    /// <summary>
    /// Ищет файл играющего трека и возвращает его длительность. Плеер открывает файл не сразу после смены трека,
    /// поэтому несколько попыток с паузами; stillCurrent сообщает, что трек уже сменился и искать не нужно.
    /// </summary>
    public static async Task<TimeSpan> FindDurationAsync(
        int processId, string title, string artist, AppSettings settings, Func<bool> stillCurrent)
    {
        foreach (var delay in new[] { 700, 2500, 6000, 15000 })
        {
            await Task.Delay(delay);
            if (!stillCurrent())
                return TimeSpan.Zero;

            var path = await FindFileAsync(processId, title, artist, settings);
            if (path != null)
                return await ReadDurationAsync(path);
        }

        return TimeSpan.Zero;
    }

    /// <summary>Путь к файлу играющего трека или null, если найти не удалось.</summary>
    public static async Task<string?> FindFileAsync(int processId, string title, string artist, AppSettings settings)
    {
        var fromHandles = await RunWithTimeout(
            () => Pick(OpenFileFinder.FindOpenFiles(processId, AudioExtensions), title, artist), TimeSpan.FromSeconds(4));

        if (fromHandles != null)
            return fromHandles;

        return await RunWithTimeout(() => SearchLibrary(title, artist, settings), TimeSpan.FromSeconds(25));
    }

    // Плеер мог заранее открыть следующий трек: берём файл, в имени которого есть название.
    private static string? Pick(IReadOnlyList<string> candidates, string title, string artist)
    {
        if (candidates.Count == 0)
            return null;

        var wantTitle = Normalize(title);
        var wantArtist = Normalize(artist);

        var scored = candidates
            .Select(path =>
            {
                var name = Normalize(Path.GetFileNameWithoutExtension(path));
                var score = (wantTitle.Length > 0 && name.Contains(wantTitle) ? 2 : 0)
                            + (wantArtist.Length > 0 && name.Contains(wantArtist) ? 1 : 0);
                return (path, score);
            })
            .OrderByDescending(x => x.score)
            .ToList();

        if (scored[0].score >= 2)
            return scored[0].path;

        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static string? SearchLibrary(string title, string artist, AppSettings settings)
    {
        var key = $"{artist}|{title}";
        lock (LibraryCache)
        {
            if (LibraryCache.TryGetValue(key, out var cached))
                return cached;
        }

        var wantTitle = Normalize(title);
        if (wantTitle.Length < 3)
            return null;

        var wantArtist = Normalize(artist);
        var folders = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };
        folders.AddRange(settings.LocalMusicFolders);

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        string? found = null;
        var looked = 0;

        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)))
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", options))
            {
                if (++looked > 300_000)
                    break;

                if (!AudioExtensions.Contains(Path.GetExtension(path)))
                    continue;

                var name = Normalize(Path.GetFileNameWithoutExtension(path));
                if (!name.Contains(wantTitle))
                    continue;

                // Исполнитель может быть в имени файла или в имени папки.
                if (wantArtist.Length == 0 || name.Contains(wantArtist) || Normalize(path).Contains(wantArtist))
                {
                    found = path;
                    break;
                }
            }

            if (found != null)
                break;
        }

        lock (LibraryCache)
        {
            if (LibraryCache.Count > 200)
                LibraryCache.Clear();

            LibraryCache[key] = found;
        }

        return found;
    }

    /// <summary>Длительность аудиофайла: сначала свойства файла в Windows, потом Media Foundation.</summary>
    public static async Task<TimeSpan> ReadDurationAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var properties = await file.Properties.GetMusicPropertiesAsync();
            if (properties.Duration > TimeSpan.FromSeconds(1))
                return properties.Duration;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LocalAudioLocator.ReadDuration(properties)");
        }

        try
        {
            return await Task.Run(() =>
            {
                using var reader = new MediaFoundationReader(path);
                return reader.TotalTime;
            });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LocalAudioLocator.ReadDuration(MediaFoundation)");
            return TimeSpan.Zero;
        }
    }

    private static async Task<string?> RunWithTimeout(Func<string?> work, TimeSpan timeout)
    {
        var task = Task.Run(work);
        var finished = await Task.WhenAny(task, Task.Delay(timeout));
        return finished == task ? await task : null; // зависшую работу бросаем: она закончится сама
    }
}
