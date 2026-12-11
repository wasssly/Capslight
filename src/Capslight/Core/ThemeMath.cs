namespace Capslight.Core;

/// <summary>Цветовая арифметика без WPF: из обоев или обложки получается цвет тела острова.</summary>
public static class ThemeMath
{
    /// <summary>Результат разбора обоев: цвет тела острова и нужен ли тёмный текст (на светлом теле).</summary>
    public readonly record struct WallpaperLook(byte R, byte G, byte B, bool DarkInk);

    private const int HueBuckets = 36;
    private const double DarkInkLuminance = 0.0116; // относительная яркость #1C1C1E

    /// <summary>
    /// Цвет острова «по обоям». Не среднее арифметическое (оно даёт грязно-серый), а главный цвет обоев:
    /// 1) пиксели считаются по всей картинке, участок вверху по центру, где стоит остров, весит больше;
    /// 2) цветные пиксели (насыщенность от 0,18 и яркость от 0,12) голосуют за свой оттенок в гистограмме из 36 корзин
    ///    с весом, пропорциональным насыщенности и яркости, поэтому большое серое небо не перебивает яркий закат;
    /// 3) побеждает самая весомая корзина вместе с соседями, её средний цвет и есть главный цвет;
    /// 4) если цветных пикселей меньше 12 %, обои считаются нейтральными и остров получает серый оттенок;
    /// 5) светлые обои дают светлое тело острова с тёмным текстом, тёмные тёмное с белым; оттенок и насыщенность
    ///    сохраняются, остров отличается по яркости от обоев под ним, а контраст текста не ниже 4,5 : 1.
    /// </summary>
    public static WallpaperLook AnalyzeWallpaper(byte[] bgra, int width, int height) => Analyze(bgra, width, height, cover: false);

    /// <summary>
    /// Цвет острова «по обложке»: тот же разбор, что у обоев, но вся картинка весит одинаково и нет обоев под островом,
    /// от которых его нужно отделять по яркости.
    /// </summary>
    public static WallpaperLook AnalyzeCover(byte[] bgra, int width, int height) => Analyze(bgra, width, height, cover: true);

    private static WallpaperLook Analyze(byte[] bgra, int width, int height, bool cover)
    {
        var hueWeight = new double[HueBuckets];
        var hueR = new double[HueBuckets];
        var hueG = new double[HueBuckets];
        var hueB = new double[HueBuckets];
        double allWeight = 0, chromaWeight = 0, sumR = 0, sumG = 0, sumB = 0;
        double regionR = 0, regionG = 0, regionB = 0, regionCount = 0;

        for (var y = 0; y < height; y++)
        {
            var fy = (y + 0.5) / height;
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                if (bgra[i + 3] < 128)
                    continue;

                var fx = (x + 0.5) / width;
                double b = bgra[i] / 255.0, g = bgra[i + 1] / 255.0, r = bgra[i + 2] / 255.0;

                // Вся картинка важна, участок у острова важнее.
                var dx = (fx - 0.5) / 0.22;
                var dy = (fy - 0.06) / 0.18;
                var spatial = cover ? 1.0 : 0.55 + 0.45 * Math.Exp(-(dx * dx + dy * dy) / 2);

                allWeight += spatial;
                sumR += r * spatial;
                sumG += g * spatial;
                sumB += b * spatial;

                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var saturation = max <= 0 ? 0 : (max - min) / max;
                if (saturation >= 0.18 && max >= 0.12)
                {
                    var (hue, _, _) = ToHsl(r, g, b);
                    var bucket = Math.Min((int)(hue / 360 * HueBuckets), HueBuckets - 1);
                    var weight = spatial * saturation * (0.4 + 0.6 * max);
                    chromaWeight += spatial;
                    hueWeight[bucket] += weight;
                    hueR[bucket] += r * weight;
                    hueG[bucket] += g * weight;
                    hueB[bucket] += b * weight;
                }

                if (!cover && fy < 0.18 && fx >= 0.30 && fx <= 0.70)
                {
                    regionR += r;
                    regionG += g;
                    regionB += b;
                    regionCount++;
                }
            }
        }

        if (allWeight <= 0)
            return new WallpaperLook(0, 0, 0, false);

        double globalR = sumR / allWeight, globalG = sumG / allWeight, globalB = sumB / allWeight;
        double underR = globalR, underG = globalG, underB = globalB;
        if (regionCount > 0)
        {
            underR = regionR / regionCount;
            underG = regionG / regionCount;
            underB = regionB / regionCount;
        }

        // Главный цвет: самая весомая корзина оттенка вместе с соседними.
        var neutral = chromaWeight / allWeight < 0.12;
        double domHue = 0, domSaturation = 0;
        if (!neutral)
        {
            var best = 0;
            var bestScore = -1.0;
            for (var k = 0; k < HueBuckets; k++)
            {
                var score = hueWeight[k] + 0.5 * (hueWeight[(k + HueBuckets - 1) % HueBuckets] + hueWeight[(k + 1) % HueBuckets]);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = k;
                }
            }

            double wr = 0, wg = 0, wb = 0, ww = 0;
            for (var d = -1; d <= 1; d++)
            {
                var k = (best + d + HueBuckets) % HueBuckets;
                wr += hueR[k];
                wg += hueG[k];
                wb += hueB[k];
                ww += hueWeight[k];
            }

            (domHue, domSaturation, _) = ToHsl(wr / ww, wg / ww, wb / ww);
        }

        // Светлые обои (вокруг острова и в целом) дают светлое тело с тёмным текстом.
        var brightness = 0.5 * Luma(underR, underG, underB) + 0.5 * Luma(globalR, globalG, globalB);
        var lightBody = brightness >= 0.60;

        double lightness, saturationBody;
        if (lightBody)
        {
            var t = Math.Clamp((brightness - 0.60) / 0.40, 0, 1);
            lightness = neutral ? 0.93 : 0.84 + 0.08 * t;
            saturationBody = neutral ? 0 : Math.Clamp(domSaturation * 0.9, 0.25, 0.85);
        }
        else
        {
            var t = Math.Clamp(brightness / 0.60, 0, 1);
            lightness = neutral ? 0.10 + 0.12 * t : 0.20 + 0.14 * t;
            saturationBody = neutral ? 0 : Math.Clamp(domSaturation * 1.1, 0.30, 0.90);
        }

        // Остров должен отличаться по яркости от обоев под ним: сдвигаем светлоту от яркости обоев, пока разница не станет
        // заметной (на очень тёмных обоях хватает малой разницы). Если в одну сторону не вышло, пробуем в другую.
        var wallpaperLuminance = RelativeLuminance(underR, underG, underB);
        var required = cover ? 0 : wallpaperLuminance < 0.10 ? 0.025 : 0.07;
        double Separation(double l)
        {
            var (r0, g0, b0) = FromHsl(domHue, saturationBody, l);
            return Math.Abs(RelativeLuminance(r0 / 255.0, g0 / 255.0, b0 / 255.0) - wallpaperLuminance);
        }

        if (Separation(lightness) < required)
        {
            var (r1, g1, b1) = FromHsl(domHue, saturationBody, lightness);
            var first = RelativeLuminance(r1 / 255.0, g1 / 255.0, b1 / 255.0) >= wallpaperLuminance ? 1 : -1;
            foreach (var direction in new[] { first, -first })
            {
                var trial = lightness;
                for (var step = 0; step < 12 && Separation(trial) < required; step++)
                {
                    var next = trial + direction * 0.03;
                    if (next < 0.06 || next > 0.97)
                        break;

                    trial = next;
                }

                if (Separation(trial) >= required)
                {
                    lightness = trial;
                    break;
                }
            }
        }

        // Текст: белый или тёмный, что контрастнее; контраст не ниже 4,5 : 1.
        var (br, bg, bb) = FromHsl(domHue, saturationBody, lightness);
        var bodyLuminance = RelativeLuminance(br / 255.0, bg / 255.0, bb / 255.0);
        var darkInk = Contrast(DarkInkLuminance, bodyLuminance) > Contrast(1.0, bodyLuminance);
        for (var step = 0; step < 30; step++)
        {
            var contrast = darkInk ? Contrast(DarkInkLuminance, bodyLuminance) : Contrast(1.0, bodyLuminance);
            if (contrast >= 4.5)
                break;

            lightness = Math.Clamp(lightness + (darkInk ? 0.02 : -0.02), 0.04, 0.97);
            (br, bg, bb) = FromHsl(domHue, saturationBody, lightness);
            bodyLuminance = RelativeLuminance(br / 255.0, bg / 255.0, bb / 255.0);
        }

        return new WallpaperLook(br, bg, bb, darkInk);
    }

    /// <summary>Относительная яркость цвета по WCAG (каналы 0..1).</summary>
    public static double RelativeLuminance(double r, double g, double b)
    {
        static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>Контраст двух относительных яркостей (от 1 до 21).</summary>
    public static double Contrast(double a, double b)
    {
        var (high, low) = a >= b ? (a, b) : (b, a);
        return (high + 0.05) / (low + 0.05);
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    /// <summary>
    /// Акцент обложки для светлого острова: яркий акцент (он подтянут под чёрный фон) на белом не виден,
    /// поэтому светлота ограничивается сверху, а оттенок остаётся. Почти серый акцент становится тёмно-серым.
    /// </summary>
    public static (byte R, byte G, byte B) AccentOnLight(byte r, byte g, byte b)
    {
        var (hue, saturation, lightness) = ToHsl(r / 255.0, g / 255.0, b / 255.0);
        var limited = Math.Min(lightness, 0.40);
        return FromHsl(hue, saturation, limited);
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
