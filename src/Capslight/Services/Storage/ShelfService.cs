using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Services;

public sealed class ShelfItem
{
    public ShelfItem(string name, string path, DateTime addedAt)
    {
        Name = name;
        Path = path;
        AddedAt = addedAt;
        Icon = ShellIcon.Get(path);
    }

    public string Name { get; }
    public string Path { get; }
    public DateTime AddedAt { get; }
    public ImageSource? Icon { get; }
}

/// <summary>
/// Полка для файлов: перетащили на остров, файл скопировался в папку приложения,
/// потом перетащили дальше или открыли кликом. Файлы сами удаляются через заданное время.
/// </summary>
public sealed class ShelfService
{
    private readonly AppSettings _settings;
    private readonly string _folder;
    private readonly DispatcherTimer _cleanupTimer = new() { Interval = TimeSpan.FromMinutes(10) };

    public ShelfService(AppSettings settings)
    {
        _settings = settings;
        _folder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslight", "Shelf");

        Directory.CreateDirectory(_folder);
        Load();

        _cleanupTimer.Tick += (_, _) => Cleanup();
        _cleanupTimer.Start();
    }

    public ObservableCollection<ShelfItem> Items { get; } = new();

    private void Load()
    {
        Cleanup();
        Items.Clear();

        try
        {
            foreach (var file in new DirectoryInfo(_folder).GetFiles().OrderByDescending(f => f.CreationTimeUtc))
                Items.Add(new ShelfItem(file.Name, file.FullName, file.CreationTimeUtc));
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ShelfService.Load");
        }
    }

    /// <summary>Копирует файлы на полку (папки пропускаются). Возвращает, сколько файлов добавлено.</summary>
    public async Task<int> AddAsync(IEnumerable<string> paths)
    {
        var added = 0;

        foreach (var source in paths)
        {
            if (!File.Exists(source))
                continue;

            try
            {
                var destination = UniquePath(System.IO.Path.GetFileName(source));
                await Task.Run(() =>
                {
                    File.Copy(source, destination);
                    File.SetCreationTimeUtc(destination, DateTime.UtcNow);
                });

                Items.Insert(0, new ShelfItem(System.IO.Path.GetFileName(destination), destination, DateTime.UtcNow));
                added++;
            }
            catch (Exception ex)
            {
                Log.Write(ex, "ShelfService.AddAsync");
            }
        }

        return added;
    }

    public void Remove(ShelfItem item)
    {
        try
        {
            if (File.Exists(item.Path))
                File.Delete(item.Path);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ShelfService.Remove");
            return;
        }

        Items.Remove(item);
    }

    public void Cleanup()
    {
        var limit = TimeSpan.FromHours(Math.Max(1, _settings.ShelfRetentionHours));

        try
        {
            foreach (var file in new DirectoryInfo(_folder).GetFiles())
            {
                try
                {
                    if (DateTime.UtcNow - file.CreationTimeUtc > limit)
                        file.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Write(ex, "ShelfService.CleanupFile");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ShelfService.Cleanup");
        }

        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!File.Exists(Items[i].Path))
                Items.RemoveAt(i);
        }
    }

    private string UniquePath(string fileName)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var extension = System.IO.Path.GetExtension(fileName);
        var path = System.IO.Path.Combine(_folder, fileName);

        for (var n = 2; File.Exists(path); n++)
            path = System.IO.Path.Combine(_folder, $"{name} ({n}){extension}");

        return path;
    }
}
