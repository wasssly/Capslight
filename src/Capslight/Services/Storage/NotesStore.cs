using System.IO;
using System.Text.Json;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Одна заметка блокнота острова.</summary>
public sealed class Note
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = string.Empty;
    public DateTime Updated { get; set; } = DateTime.UtcNow;
}

// Старый блокнот из одного текста (notes.txt) при первом открытии превращается в первую заметку.
public static class NotesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(AppSettings.SettingsDirectory, "notes.json");
    private static string LegacyPath => Path.Combine(AppSettings.SettingsDirectory, "notes.txt");

    private static List<Note>? _cache;

    public static List<Note>? Load() => _cache ??= Load(FilePath, LegacyPath, Log.Write);

    internal static List<Note>? Load(string path, string legacyPath, Action<Exception, string>? report = null)
    {
        try
        {
            if (File.Exists(path))
            {
                var notes = JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(path));
                if (notes == null || notes.Any(n => n?.Text == null))
                    throw new JsonException();
                return notes;
            }

            if (File.Exists(legacyPath))
            {
                var text = File.ReadAllText(legacyPath);
                if (text.Trim().Length > 0)
                    return new List<Note> { new() { Text = text, Updated = File.GetLastWriteTimeUtc(legacyPath) } };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            report?.Invoke(ex, "NotesStore.Load");
            return null;
        }

        return new List<Note>();
    }

    public static void Save(IEnumerable<Note> notes)
    {
        var snapshot = notes.Select(n => new Note { Id = n.Id, Text = n.Text, Updated = n.Updated }).ToList();
        JsonStore.Enqueue(FilePath, snapshot, "NotesStore.Save", JsonOptions);
    }
}
