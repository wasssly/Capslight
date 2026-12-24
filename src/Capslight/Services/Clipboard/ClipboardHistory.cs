using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Capslight.Core;

namespace Capslight.Services;

public enum ClipboardKind
{
    Text = 0,
    Image = 1,
    Files = 2
}

/// <summary>
/// Одна запись истории. Текст: Text. Файлы: Text хранит пути по одному в строке (сами файлы не копируются).
/// Картинка: Png в памяти, а на диск (если срок хранения это допускает) она пишется отдельным файлом ImageName.
/// </summary>
public sealed class ClipboardEntry
{
    public ClipboardKind Kind { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime Utc { get; set; }
    public string? ImageName { get; set; }

    [JsonIgnore]
    public byte[]? Png { get; set; }

    /// <summary>По этому ключу повтор распознаётся и поднимает запись наверх.</summary>
    [JsonIgnore]
    public string Key => Kind switch
    {
        ClipboardKind.Image => "i:" + ImageName,
        ClipboardKind.Files => "f:" + Text,
        _ => "t:" + Text
    };
}

/// <summary>
/// Новые записи сверху, повтор поднимает запись наверх. Срок хранения из настроек: Session (на диск ничего не пишется),
/// Hour, Day, Week или Forever; остальное лежит в %LOCALAPPDATA%\Capslight (clipboard.json и clipboard-images).
/// </summary>
public sealed class ClipboardHistory
{
    public const int MaxItems = 50;
    public const int MaxImages = 10;
    public const int MaxLength = 20000;
    public const int MaxImageBytes = 12 * 1024 * 1024;

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslight");

    private static readonly string FilePath = Path.Combine(Folder, "clipboard.json");
    private static readonly string ImagesFolder = Path.Combine(Folder, "clipboard-images");

    private readonly List<ClipboardEntry> _items = new();

    /// <summary>Записи от новых к старым.</summary>
    public IReadOnlyList<ClipboardEntry> Items => _items;

    public event Action? Changed;

    public static bool Persists(string code) => code != "Session";

    /// <summary>null: записи не устаревают (Forever и Session).</summary>
    public static TimeSpan? Lifetime(string code) => code switch
    {
        "Hour" => TimeSpan.FromHours(1),
        "Day" => TimeSpan.FromDays(1),
        "Week" => TimeSpan.FromDays(7),
        _ => null
    };

    public void Load(string code)
    {
        if (!Persists(code))
            return;

        try
        {
            if (!File.Exists(FilePath))
                return;

            var loaded = JsonSerializer.Deserialize<List<ClipboardEntry>>(File.ReadAllText(FilePath));
            if (loaded == null)
                return;

            _items.Clear();

            foreach (var entry in loaded.OrderByDescending(e => e.Utc).Take(MaxItems))
            {
                if (entry.Kind == ClipboardKind.Image)
                {
                    var file = entry.ImageName == null ? null : Path.Combine(ImagesFolder, Path.GetFileName(entry.ImageName));
                    if (file == null || !File.Exists(file))
                        continue;

                    entry.Png = File.ReadAllBytes(file);
                }
                else if (string.IsNullOrWhiteSpace(entry.Text))
                {
                    continue;
                }

                _items.Add(entry);
            }

            Purge(code);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardHistory.Load");
        }
    }

    public void AddText(string text, string code)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
            return;

        Insert(new ClipboardEntry { Kind = ClipboardKind.Text, Text = text }, code);
    }

    public void AddFiles(IEnumerable<string> paths, string code)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Take(200).ToList();
        if (list.Count == 0)
            return;

        var text = string.Join('\n', list);
        if (text.Length > MaxLength)
            return;

        Insert(new ClipboardEntry { Kind = ClipboardKind.Files, Text = text }, code);
    }

    public void AddImage(byte[] png, string code)
    {
        if (png.Length == 0 || png.Length > MaxImageBytes)
            return;

        var hash = Convert.ToHexString(SHA1.HashData(png));
        Insert(new ClipboardEntry { Kind = ClipboardKind.Image, ImageName = hash + ".png", Png = png }, code);
    }

    public void MoveToTop(ClipboardEntry entry)
    {
        if (_items.Remove(entry))
        {
            entry.Utc = DateTime.UtcNow;
            _items.Insert(0, entry);
            Changed?.Invoke();
        }
    }

    private void Insert(ClipboardEntry entry, string code)
    {
        entry.Utc = DateTime.UtcNow;

        var key = entry.Key;
        _items.RemoveAll(e => e.Key == key);
        _items.Insert(0, entry);
        Trim();
        Purge(code);
        Changed?.Invoke();
    }

    private void Trim()
    {
        // Картинки тяжёлые: хранится не больше MaxImages последних.
        var images = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Kind == ClipboardKind.Image && ++images > MaxImages)
                _items.RemoveAt(i--);
        }

        if (_items.Count > MaxItems)
            _items.RemoveRange(MaxItems, _items.Count - MaxItems);
    }

    internal Action? Remove(ClipboardEntry entry, string code)
    {
        var index = _items.IndexOf(entry);
        if (index < 0)
            return null;
        var next = _items.ElementAtOrDefault(index + 1);
        _items.RemoveAt(index);
        Changed?.Invoke();
        return () => Restore(entry, next, code);
    }

    private void Restore(ClipboardEntry entry, ClipboardEntry? next, string code)
    {
        // Повторное копирование во время отмены уже создало более свежую запись.
        if (_items.Any(item => item.Key == entry.Key)
            || Lifetime(code) is TimeSpan lifetime && entry.Utc < DateTime.UtcNow - lifetime)
            return;

        var index = next == null ? -1 : _items.IndexOf(next);
        _items.Insert(index < 0 ? _items.Count : index, entry);
        Trim();
        Changed?.Invoke();
    }

    internal void RestoreCleared(IReadOnlyList<ClipboardEntry> removed, string code)
    {
        // Новые копии остаются сверху и имеют приоритет при совпадении ключей.
        var keys = _items.Select(item => item.Key).ToHashSet();
        var cutoff = Lifetime(code) is TimeSpan lifetime ? DateTime.UtcNow - lifetime : DateTime.MinValue;
        foreach (var entry in removed)
            if (entry.Utc >= cutoff && keys.Add(entry.Key))
                _items.Add(entry);

        Trim();
        Changed?.Invoke();
    }

    public void Clear()
    {
        _items.Clear();
        DeleteFromDisk();
        Changed?.Invoke();
    }

    /// <summary>Убирает записи старше срока хранения. true, если что-то убрано.</summary>
    public bool Purge(string code)
    {
        if (Lifetime(code) is not TimeSpan lifetime)
            return false;

        var limit = DateTime.UtcNow - lifetime;
        var removed = _items.RemoveAll(e => e.Utc < limit) > 0;

        if (removed)
            Changed?.Invoke();

        return removed;
    }

    /// <summary>Пишет историю на диск, если срок хранения это допускает; иначе стирает всё с диска.</summary>
    public void Save(string code)
    {
        try
        {
            if (!Persists(code))
            {
                DeleteFromDisk();
                return;
            }

            Directory.CreateDirectory(Folder);

            // Картинки: пишем новые, убираем те, которых в истории больше нет.
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var images = _items.Where(e => e.Kind == ClipboardKind.Image && e.Png != null && e.ImageName != null).ToList();

            if (images.Count > 0)
                Directory.CreateDirectory(ImagesFolder);

            foreach (var entry in images)
            {
                var file = Path.Combine(ImagesFolder, entry.ImageName!);
                keep.Add(Path.GetFileName(file));
                if (!File.Exists(file))
                    File.WriteAllBytes(file, entry.Png!);
            }

            JsonStore.Write(FilePath, JsonSerializer.Serialize(_items));
            if (Directory.Exists(ImagesFolder))
            {
                foreach (var file in Directory.EnumerateFiles(ImagesFolder))
                {
                    if (!keep.Contains(Path.GetFileName(file)))
                        File.Delete(file);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardHistory.Save");
        }
    }

    private static void DeleteFromDisk()
    {
        try
        {
            if (File.Exists(FilePath))
                File.Delete(FilePath);

            if (Directory.Exists(ImagesFolder))
                Directory.Delete(ImagesFolder, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardHistory.DeleteFromDisk");
        }
    }
}
