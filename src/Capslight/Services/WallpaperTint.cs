using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;
using Microsoft.Win32;

namespace Capslight.Services;

/// <summary>
/// Цвет острова «по обоям». Берёт текущие обои рабочего стола (или превью обоев Wallpaper Engine и Lively Wallpaper,
/// пока они запущены) и отдаёт теме их главный цвет. Смену обоев ловит по трём признакам: событие Windows, изменение файла в папке тем
/// и редкая проверка времени записи файлов (запасной вариант для слайд-шоу и Wallpaper Engine).
/// </summary>
public static class WallpaperTint
{
    private static readonly string ThemesFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes");

    private static AppSettings? _settings;
    private static CancellationTokenSource? _pending;
    private static FileSystemWatcher? _watcher;
    private static Timer? _poll;
    private static string _signature = "";
    private static string? _engineConfig;
    private static string? _engineError;

    public static void Start(AppSettings settings)
    {
        _settings = settings;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.Desktop)
                Refresh();
        };

        try
        {
            if (Directory.Exists(ThemesFolder))
            {
                _watcher = new FileSystemWatcher(ThemesFolder) { IncludeSubdirectories = true, EnableRaisingEvents = true };
                _watcher.Changed += (_, _) => Refresh();
                _watcher.Created += (_, _) => Refresh();
                _watcher.Renamed += (_, _) => Refresh();
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WallpaperTint.Watcher");
        }

        // Страховка: если ни одно событие не пришло, смену обоев всё равно заметим за несколько секунд.
        _poll = new Timer(_ =>
        {
            if (IsWallpaperMode && CurrentSignature() != _signature)
                Refresh();
        }, null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4));

        Refresh();
    }

    private static bool IsWallpaperMode => _settings?.IslandLook == nameof(IslandLook.Wallpaper);

    /// <summary>
    /// Пересчитать цвет. Ничего не делает, пока выбран не режим «Цвет обоев». С immediate цвет считается сразу
    /// (при выборе режима в настройках), иначе после короткой паузы: Windows присылает несколько событий подряд.
    /// </summary>
    public static void Refresh(bool immediate = false)
    {
        if (!IsWallpaperMode)
            return;

        _pending?.Cancel();
        var source = _pending = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                    await Task.Delay(250, source.Token);

                // Windows пишет файл обоев не мгновенно: после события пробуем несколько раз и применяем каждый новый цвет.
                ThemeMath.WallpaperLook? last = null;
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    source.Token.ThrowIfCancellationRequested();
                    var signature = CurrentSignature();
                    if (Compute() is { } look && look != last)
                    {
                        last = look;
                        _signature = signature;
                        await Application.Current.Dispatcher.InvokeAsync(
                            () => Theme.SetWallpaper(Color.FromRgb(look.R, look.G, look.B), look.DarkInk));
                    }

                    await Task.Delay(attempt == 0 ? 600 : 1200, source.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // пришло новое событие
            }
            catch (Exception ex)
            {
                Log.Write(ex, "WallpaperTint");
            }
        });
    }

    private static ThemeMath.WallpaperLook? Compute() => Sample();

    private static ThemeMath.WallpaperLook? Sample()
    {
        foreach (var path in AnimatedWallpaperFiles().Concat(WallpaperFiles()))
        {
            // Файл может быть занят в момент записи: читаем с общим доступом и пробуем ещё раз.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];

                    // Для среднего цвета хватает 96 пикселей по ширине.
                    BitmapSource source = frame;
                    if (frame.PixelWidth > 96)
                    {
                        var scale = 96.0 / frame.PixelWidth;
                        source = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                    }

                    var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                    var width = converted.PixelWidth;
                    var height = converted.PixelHeight;
                    var pixels = new byte[width * height * 4];
                    converted.CopyPixels(pixels, width * 4, 0);

                    // Главный цвет всей картинки; участок вверху по центру, где стоит остров, учитывается с большим весом.
                    return ThemeMath.AnalyzeWallpaper(pixels, width, height);
                }
                catch (IOException)
                {
                    Thread.Sleep(150);
                }
                catch (Exception ex)
                {
                    Log.Write(ex, "WallpaperTint.Sample");
                    break;
                }
            }
        }

        if (!IsSolidColorWallpaper())
            return null;

        // Сплошной цвет вместо картинки: разбираем его как картинку из одного пикселя.
        var (r, g, b) = SolidBackground();
        return ThemeMath.AnalyzeWallpaper(new[] { (byte)b, (byte)g, (byte)r, (byte)255 }, 1, 1);
    }

    // Файл обоев: Windows хранит показанную картинку в TranscodedWallpaper (в слайд-шоу она сменяется сама),
    // запасной вариант путь из реестра.
    private static IEnumerable<string> WallpaperFiles()
    {
        var transcoded = Path.Combine(ThemesFolder, "TranscodedWallpaper");
        if (File.Exists(transcoded))
            yield return transcoded;

        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        var path = key?.GetValue("WallPaper") as string;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            yield return path;
    }

    // Wallpaper Engine и Lively рисуют обои поверх рабочего стола и не трогают обои Windows. Пока программа запущена,
    // берём превью выбранных в ней обоев; если превью не нашлось, остаются обои Windows.
    private static IEnumerable<string> AnimatedWallpaperFiles()
    {
        string? preview = null;
        try
        {
            if (WallpaperEngineConfig() is { } config)
                preview = WallpaperEnginePreview(config);

            preview ??= LivelyPreview();
        }
        catch (Exception ex)
        {
            // Проверка идёт каждые несколько секунд: одну и ту же ошибку пишем в журнал один раз.
            if (ex.Message != _engineError)
                Log.Write(ex, "WallpaperTint.WallpaperEngine");

            _engineError = ex.Message;
        }

        if (preview != null)
            yield return preview;
    }

    // Lively хранит выбранные обои в WallpaperLayout.json (по записи на монитор, в поле LivelyInfoPath путь к папке
    // обоев или к её LivelyInfo.json). Папка данных зависит от установки: из Microsoft Store она в пакете приложения.
    private static string? LivelyPreview()
    {
        var processes = Process.GetProcessesByName("Lively");
        try
        {
            if (processes.Length == 0)
                return null;

            foreach (var layout in LivelyLayoutFiles().Where(File.Exists))
            {
                using var stream = new FileStream(layout, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = JsonDocument.Parse(stream);

                foreach (var path in LivelyInfoPaths(document.RootElement))
                {
                    var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder) && LivelyThumbnail(folder) is { } thumbnail)
                        return thumbnail;
                }
            }

            return null;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private static IEnumerable<string> LivelyLayoutFiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Lively Wallpaper", "WallpaperLayout.json");

        var packages = Path.Combine(local, "Packages");
        if (!Directory.Exists(packages))
            yield break;

        foreach (var package in Directory.EnumerateDirectories(packages, "*LivelyWallpaper*"))
            yield return Path.Combine(package, "LocalCache", "Local", "Lively Wallpaper", "WallpaperLayout.json");
    }

    private static IEnumerable<string> LivelyInfoPaths(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var path in LivelyInfoPaths(item))
                        yield return path;
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("LivelyInfoPath") && property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        yield return property.Value.GetString()!;
                    }
                    else
                    {
                        foreach (var path in LivelyInfoPaths(property.Value))
                            yield return path;
                    }
                }

                break;
        }
    }

    // Превью обоев Lively: файл из LivelyInfo.json (Preview, затем Thumbnail) или картинка thumbnail/preview в папке.
    private static string? LivelyThumbnail(string folder)
    {
        var info = Path.Combine(folder, "LivelyInfo.json");
        if (File.Exists(info))
        {
            using var stream = new FileStream(info, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            foreach (var key in new[] { "Preview", "Thumbnail" })
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty(key, out var name)
                    && name.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(name.GetString())
                    && Path.Combine(folder, name.GetString()!) is var candidate
                    && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return new[] { "thumbnail.jpg", "thumbnail.png", "preview.gif", "preview.jpg", "preview.png" }
            .Select(name => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    // config.json лежит рядом с wallpaper32.exe или wallpaper64.exe; путь берём у запущенного процесса и запоминаем.
    private static string? WallpaperEngineConfig()
    {
        var processes = Process.GetProcessesByName("wallpaper64").Concat(Process.GetProcessesByName("wallpaper32")).ToList();
        try
        {
            if (processes.Count == 0)
                return null;

            if (_engineConfig != null && File.Exists(_engineConfig))
                return _engineConfig;

            foreach (var process in processes)
            {
                string? exe;
                try
                {
                    exe = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Процесс запущен от администратора или уже завершился: путь недоступен.
                    continue;
                }

                var config = exe == null ? null : Path.Combine(Path.GetDirectoryName(exe)!, "config.json");
                if (config != null && File.Exists(config))
                    return _engineConfig = config;
            }

            return null;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    // В config.json выбранные обои лежат в selectedwallpapers (по одной записи на монитор), поле file указывает
    // на файл обоев внутри папки проекта; рядом project.json с именем превью.
    private static string? WallpaperEnginePreview(string configPath)
    {
        using var stream = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(stream);

        foreach (var file in SelectedWallpaperFiles(document.RootElement))
        {
            var folder = Path.GetDirectoryName(file.Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                continue;

            if (ProjectPreview(folder) is { } preview)
                return preview;
        }

        return null;
    }

    private static IEnumerable<string> SelectedWallpaperFiles(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            yield break;

        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals("selectedwallpapers") && property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var monitor in property.Value.EnumerateObject())
                {
                    if (monitor.Value.ValueKind == JsonValueKind.Object
                        && monitor.Value.TryGetProperty("file", out var file)
                        && file.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(file.GetString()))
                    {
                        yield return file.GetString()!;
                    }
                }
            }
            else
            {
                foreach (var nested in SelectedWallpaperFiles(property.Value))
                    yield return nested;
            }
        }
    }

    private static string? ProjectPreview(string folder)
    {
        var project = Path.Combine(folder, "project.json");
        if (File.Exists(project))
        {
            using var stream = new FileStream(project, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("preview", out var name)
                && name.ValueKind == JsonValueKind.String
                && Path.Combine(folder, name.GetString()!) is var named
                && File.Exists(named))
            {
                return named;
            }
        }

        return new[] { "preview.jpg", "preview.png", "preview.gif" }
            .Select(name => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    // Признак смены обоев: время записи и размер файлов, плюс путь из реестра и превью Wallpaper Engine.
    private static string CurrentSignature()
    {
        try
        {
            return string.Join("|", AnimatedWallpaperFiles().Concat(WallpaperFiles()).Select(path =>
            {
                var info = new FileInfo(path);
                return $"{path}:{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            }));
        }
        catch
        {
            return "";
        }
    }

    private static bool IsSolidColorWallpaper()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        return string.IsNullOrWhiteSpace(key?.GetValue("WallPaper") as string);
    }

    // Обои «сплошной цвет»: цвет лежит в реестре строкой «R G B».
    private static (double R, double G, double B) SolidBackground()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
        var parts = (key?.GetValue("Background") as string)?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: 3 }
               && byte.TryParse(parts[0], out var r) && byte.TryParse(parts[1], out var g) && byte.TryParse(parts[2], out var b)
            ? (r, g, b)
            : (0, 0, 0);
    }
}
