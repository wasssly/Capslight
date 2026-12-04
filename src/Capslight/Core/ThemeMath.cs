namespace Capslight.Core;

/// <summary>Цветовая арифметика без WPF: из среднего цвета обоев получается цвет тела острова.</summary>
public static class ThemeMath
{
    /// <summary>
    /// Цвет острова «по обоям»: оттенок обоев, но тёмный, чтобы белый текст оставался читаемым. Чем светлее обои под
    /// островом, тем чуть светлее остров, чтобы он не сливался с ними. Серые обои дают серый остров, а не цветной.
    /// </summary>
    public static (byte R, byte G, byte B) WallpaperBody(double r, double g, double b)
    {
        var (hue, saturation, lightness) = ToHsl(r / 255, g / 255, b / 255);
        var bodySaturation = Math.Clamp(saturation, 0, 0.65) * 0.9;
        var bodyLightness = Math.Clamp(0.13 + 0.12 * lightness, 0.13, 0.25);
        return FromHsl(hue, bodySaturation, bodyLightness);
    }

    /// <summary>
    /// Средний цвет прямоугольника картинки BGRA (границы долями 0..1). Насыщенные яркие пиксели весят больше, чтобы
    /// серый фон не перебивал цветной рисунок обоев.
    /// </summary>
    public static (double R, double G, double B) RegionAverage(
        byte[] bgra, int width, int height, double left, double top, double right, double bottom)
    {
        var x0 = Math.Clamp((int)(left * width), 0, Math.Max(0, width - 1));
        var x1 = Math.Clamp((int)Math.Ceiling(right * width), x0 + 1, width);
        var y0 = Math.Clamp((int)(top * height), 0, Math.Max(0, height - 1));
        var y1 = Math.Clamp((int)Math.Ceiling(bottom * height), y0 + 1, height);

        double sumR = 0, sumG = 0, sumB = 0, sumWeight = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y * width + x) * 4;
                double b = bgra[i] / 255.0, g = bgra[i + 1] / 255.0, r = bgra[i + 2] / 255.0;
                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var saturation = max <= 0 ? 0 : (max - min) / max;
                var weight = 0.05 + saturation * max;
                sumR += r * weight;
                sumG += g * weight;
                sumB += b * weight;
                sumWeight += weight;
            }
        }

        return sumWeight <= 0 ? (0, 0, 0) : (sumR / sumWeight * 255, sumG / sumWeight * 255, sumB / sumWeight * 255);
    }

    public static (double H, double S, double L) ToHsl(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var lightness = (max + min) / 2;
        var delta = max - min;
        if (delta < 1e-9)
            return (0, 0, lightness);

        var saturation = delta / (1 - Math.Abs(2 * lightness - 1));
        double hue;
        if (max == r)
            hue = ((g - b) / delta % 6 + 6) % 6;
        else if (max == g)
            hue = (b - r) / delta + 2;
        else
            hue = (r - g) / delta + 4;

        return (hue * 60, Math.Clamp(saturation, 0, 1), lightness);
    }

    public static (byte R, byte G, byte B) FromHsl(double hue, double saturation, double lightness)
    {
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = lightness - chroma / 2;
        var (r, g, b) = ((int)(hue / 60) % 6) switch
        {
            0 => (chroma, x, 0.0),
            1 => (x, chroma, 0.0),
            2 => (0.0, chroma, x),
            3 => (0.0, x, chroma),
            4 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x)
        };

        return (ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
