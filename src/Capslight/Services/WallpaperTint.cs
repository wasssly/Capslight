using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;
using Microsoft.Win32;

namespace Capslight.Services;

/// <summary>
/// Цвет острова «по обоям». Берёт текущие обои рабочего стола, усредняет участок вверху по центру (там, где стоит остров)
/// и отдаёт теме тёмный оттенок этого цвета. Смену обоев ловит по трём признакам: событие Windows, изменение файла
/// в папке тем и редкая проверка времени записи файла (запасной вариант для слайд-шоу).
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
        foreach (var path in WallpaperFiles())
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

    // Признак смены обоев: время записи и размер файлов, плюс путь из реестра.
    private static string CurrentSignature()
    {
        try
        {
            return string.Join("|", WallpaperFiles().Select(path =>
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
