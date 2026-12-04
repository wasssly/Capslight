using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;
using Microsoft.Win32;

namespace Capslight.Services;

/// <summary>
/// Цвет острова «по обоям». Берёт текущие обои рабочего стола, усредняет участок вверху по центру (там, где стоит остров)
/// и отдаёт теме тёмный оттенок этого цвета. Обновляется при смене обоев, в том числе в слайд-шоу.
/// </summary>
public static class WallpaperTint
{
    private static AppSettings? _settings;
    private static CancellationTokenSource? _pending;

    public static void Start(AppSettings settings)
    {
        _settings = settings;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.Desktop)
                Refresh();
        };

        Refresh();
    }

    /// <summary>Пересчитать цвет. Ничего не делает, пока выбран не режим «Цвет обоев».</summary>
    public static void Refresh()
    {
        if (_settings?.IslandLook != nameof(IslandLook.Wallpaper))
            return;

        // Windows присылает несколько событий подряд и пишет файл не сразу: ждём секунду и считаем один раз.
        _pending?.Cancel();
        var source = _pending = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1000, source.Token);
                if (Compute() is { } body)
                    await Application.Current.Dispatcher.InvokeAsync(() => Theme.SetWallpaperBody(body));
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

    private static Color? Compute()
    {
        var (r, g, b) = Sample();
        var body = ThemeMath.WallpaperBody(r, g, b);
        return Color.FromRgb(body.R, body.G, body.B);
    }

    private static (double R, double G, double B) Sample()
    {
        var path = FindWallpaper();
        if (path != null)
        {
            try
            {
                using var stream = File.OpenRead(path);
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

                // Остров стоит вверху по центру: берём верхние 18 % и среднюю часть шириной 40 %.
                return ThemeMath.RegionAverage(pixels, width, height, 0.30, 0, 0.70, 0.18);
            }
            catch (Exception ex)
            {
                Log.Write(ex, "WallpaperTint.Sample");
            }
        }

        return SolidBackground();
    }

    // Файл обоев: Windows хранит показанную картинку в TranscodedWallpaper (в слайд-шоу она сменяется сама),
    // запасной вариант путь из реестра.
    private static string? FindWallpaper()
    {
        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (File.Exists(transcoded))
            return transcoded;

        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        var path = key?.GetValue("WallPaper") as string;
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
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
