using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Capslight.Core;

/// <summary>Достаёт из обложки акцентный цвет и цвет тела острова для режима «Обложка».</summary>
public static class ColorExtractor
{
    /// <summary>Цвет тела острова по обложке (главный оттенок, как у обоев) или null, если картинку не прочитать.</summary>
    public static ThemeMath.WallpaperLook? IslandLook(BitmapSource source)
    {
        try
        {
            // Для главного оттенка хватает 48 пикселей по большей стороне.
            var scale = Math.Min(1, 48.0 / Math.Max(source.PixelWidth, source.PixelHeight));
            BitmapSource small = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
            var converted = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);

            var width = converted.PixelWidth;
            var height = converted.PixelHeight;
            var pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);
            return ThemeMath.AnalyzeCover(pixels, width, height);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ColorExtractor.IslandLook");
            return null;
        }
    }

    /// <summary>Акцентный цвет (непрозрачный): средний цвет с упором на насыщенные пиксели.</summary>
    public static Color Extract(BitmapSource source)
    {
        try
        {
            var scale = 16.0 / Math.Max(source.PixelWidth, source.PixelHeight);
            var small = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var converted = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);

            var width = converted.PixelWidth;
            var height = converted.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[height * stride];
            converted.CopyPixels(pixels, stride, 0);

            double r = 0, g = 0, b = 0, total = 0;

            for (var i = 0; i + 3 < pixels.Length; i += 4)
            {
                double pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                var max = Math.Max(pr, Math.Max(pg, pb));
                var min = Math.Min(pr, Math.Min(pg, pb));

                if (max < 40)
                    continue; // почти чёрное острову и так не интересно

                var saturation = (max - min) / max;
                var weight = saturation * saturation * (0.3 + max / 255.0) + 0.001;

                r += pr * weight;
                g += pg * weight;
                b += pb * weight;
                total += weight;
            }

            if (total <= 0)
                return Colors.Transparent;

            r /= total;
            g /= total;
            b /= total;

            // Слишком тёмный акцент на чёрном фоне не виден: подтягиваем яркость.
            var peak = Math.Max(r, Math.Max(g, b));
            if (peak < 190 && peak > 0)
            {
                var k = 190 / peak;
                r = Math.Min(255, r * k);
                g = Math.Min(255, g * k);
                b = Math.Min(255, b * k);
            }

            return Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ColorExtractor.Extract");
            return Colors.Transparent;
        }
    }
}
