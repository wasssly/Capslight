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

/// <summary>
/// Блокнот острова: список заметок хранится в папке настроек (notes.json) и показывается прямо на острове, на рабочий
/// стол и в другие места ничего не пишется. Пишется целиком через временный файл, при ошибке остаётся прежний.
/// Старый блокнот из одного текста (notes.txt) при первом открытии превращается в первую заметку.
/// </summary>
public static class NotesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(AppSettings.SettingsDirectory, "notes.json");
    private static string LegacyPath => Path.Combine(AppSettings.SettingsDirectory, "notes.txt");

    public static List<Note> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(FilePath)) ?? new List<Note>();

            if (File.Exists(LegacyPath))
            {
                var text = File.ReadAllText(LegacyPath);
                if (text.Trim().Length > 0)
                    return new List<Note> { new() { Text = text, Updated = File.GetLastWriteTimeUtc(LegacyPath) } };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write(ex, "NotesStore.Load");
        }

        return new List<Note>();
    }

    public static void Save(IEnumerable<Note> notes)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);

            // Сначала временный файл, потом замена: обрыв посреди записи не уничтожит заметки.
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(notes.ToList(), JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write(ex, "NotesStore.Save");
        }
    }
}
