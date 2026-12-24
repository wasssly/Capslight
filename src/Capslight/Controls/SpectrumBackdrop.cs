using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Фон раскрытого плеера. Низкие, средние и высокие частоты управляют разными слоями рисунка.</summary>
public sealed class SpectrumBackdrop : FrameworkElement
{
    public static readonly string[] Looks = { "Cover", "Cosmos", "Duotone" };

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Color), typeof(SpectrumBackdrop),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((SpectrumBackdrop)d).Retint()));

    public static readonly DependencyProperty LookProperty = DependencyProperty.Register(
        nameof(Look), typeof(string), typeof(SpectrumBackdrop),
        new FrameworkPropertyMetadata(Looks[0], FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CoverProperty = DependencyProperty.Register(
        nameof(Cover), typeof(ImageSource), typeof(SpectrumBackdrop),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((SpectrumBackdrop)d).ResetCover()));

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ISpectrumSource), typeof(SpectrumBackdrop),
        new PropertyMetadata(null, (d, _) => ((SpectrumBackdrop)d).BindSource()));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(SpectrumBackdrop),
        new PropertyMetadata(false, (d, _) => ((SpectrumBackdrop)d).Start()));

    public Color Fill
    {
        get => (Color)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public string Look
    {
        get => (string)GetValue(LookProperty);
        set => SetValue(LookProperty, value);
    }

    public ImageSource? Cover
    {
        get => (ImageSource?)GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public ISpectrumSource? Source
    {
        get => (ISpectrumSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    private readonly BandMeter _meter = new(3);
    private readonly double[] _levels = new double[3];
    private readonly float[] _spectrum = new float[SpectrumAnalyzer.Bands];
    private long _last;
    private double _time;
    private bool _running;
    private BitmapSource? _frosted;
    private Brush _wash = Brushes.Transparent;
    private Brush _mist = Brushes.Transparent;
    private Brush _light = Brushes.Transparent;
    private Brush _secondLight = Brushes.Transparent;
    private bool? _lightPalette;

    public SpectrumBackdrop()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Retint();
        Loaded += (_, _) =>
        {
            Motion.Changed += UpdateMotion;
            BindSource();
            Start();
        };
        Unloaded += (_, _) =>
        {
            Motion.Changed -= UpdateMotion;
            if (_bound != null)
                _bound.SoundResumed -= Start;
            _bound = null;
            Stop();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Start();
            else
                Stop();
        };
    }

    private static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static Brush Gradient(Point end, params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = end };
        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop(color, offset));
        brush.Freeze();
        return brush;
    }

    private static Brush Halo(Color c)
    {
        var brush = new RadialGradientBrush(c, Alpha(c, 0));
        brush.GradientStops.Add(new GradientStop(Alpha(c, 92), 0.45));
        brush.Freeze();
        return brush;
    }

    private void Retint()
    {
        var c = Fill;
        var left = Rotate(c, -42);
        var right = Rotate(c, 38);
        _light = Halo(c);
        _mist = Halo(right);
        _wash = Gradient(new Point(0, 1), (Alpha(c, 0), 0), (Alpha(left, 36), 0.56), (Alpha(c, 88), 1));
        _lightPalette = null;
    }

    private DrawingGroup? _previous;
    private static readonly DependencyProperty BlendProperty = DependencyProperty.Register(
        "Blend", typeof(double), typeof(SpectrumBackdrop),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    private void ResetCover()
    {
        // Один снимок рисунка на смену трека, без растровой копии каждого кадра.
        if (IsVisible && !Motion.Reduced && _previous == null && VisualTreeHelper.GetDrawing(this) is { } drawing)
        {
            _previous = drawing;
            var fade = new DoubleAnimation(0, 1, Motion.Ms(AlbumCover.CrossfadeMs)) { FillBehavior = FillBehavior.Stop };
            fade.Completed += (_, _) => _previous = null;
            BeginAnimation(BlendProperty, fade);
        }
        _frosted = null;
        _lightPalette = null;
    }

    private void PreparePalette()
    {
        if (_lightPalette == Theme.IsLight)
            return;

        var second = SecondTone(Fill);
        if (Theme.IsLight)
        {
            var dark = ThemeMath.AccentOnLight(second.R, second.G, second.B);
            second = Color.FromRgb(dark.R, dark.G, dark.B);
        }

        _secondLight = Halo(second);
        _lightPalette = Theme.IsLight;
    }

    private ISpectrumSource? _bound;

    private void BindSource()
    {
        if (_bound != null)
            _bound.SoundResumed -= Start;
        _bound = IsLoaded ? Source : null;
        if (_bound != null)
            _bound.SoundResumed += Start;
    }

    private void UpdateMotion()
    {
        Stop();
        Start();
    }

    private void Start()
    {
        if (_running || !IsLoaded || !IsVisible)
            return;

        if (!Active || Motion.Reduced)
        {
            Array.Clear(_levels);
            InvalidateVisual();
            return;
        }

        _running = true;
        _last = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void Stop()
    {
        if (!_running)
            return;

        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var step = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        if (step < 0.016)
            return;

        _last = now;
        step = Math.Min(step, 0.05);
        var active = Active && !Motion.Reduced;
        var playing = active && Source?.TryReadSpectrum(_spectrum) == true;
        if (playing)
            _meter.Measure(_spectrum, step);

        var wasMoving = false;
        double peak = 0;
        for (var i = 0; i < _levels.Length; i++)
        {
            wasMoving |= _levels[i] > 0;
            var target = playing ? _meter.Heights[i] : 0;
            var rate = target > _levels[i] ? 9 : 2.8;
            _levels[i] += (target - _levels[i]) * (1 - Math.Exp(-step * rate));
            peak = Math.Max(peak, _levels[i]);
        }

        if (peak <= 0.005 || Motion.Reduced)
        {
            Array.Clear(_levels);
            if (!active || !playing || !Array.Exists(_spectrum, static f => f > 0))
                Stop();
            if (!wasMoving)
                return;
        }
        else if (active)
            _time += step * (Math.Min(0.65, peak * 3) + _levels[0] * 0.55);

        InvalidateVisual();
    }

    // У миниатюр общий ритм, поэтому для сравнения фонов не нужен захват звука.
    internal void ShowPreview(double time)
    {
        _time = time;
        _levels[0] = 0.5 + 0.4 * Math.Sin(time * 4);
        _levels[1] = 0.5 + 0.3 * Math.Sin(time * 2.5);
        _levels[2] = 0.5 + 0.4 * Math.Cos(time * 5);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        var still = Motion.Reduced;
        var blend = still ? 1 : (double)GetValue(BlendProperty);
        if (_previous != null && blend < 1)
        {
            dc.PushOpacity(1 - blend);
            dc.DrawDrawing(_previous);
            dc.Pop();
        }
        dc.PushOpacity(blend);
        var t = still ? 0 : _time;
        var bass = still ? 0 : _levels[0];
        var mid = still ? 0 : _levels[1];
        var high = still ? 0 : _levels[2];

        // С текстом песни высота растёт с 184 до 392. Рисунок держится у кнопок и не растягивается за словами.
        dc.PushTransform(new TranslateTransform(0, h - 184));
        dc.PushTransform(new ScaleTransform(w / 400, 1));
        dc.DrawRectangle(_wash, null, new Rect(0, 0, 400, 184));

        switch (Look)
        {
            case "Duotone":
                DrawDuotone(dc, t, bass, mid, high, h);
                break;
            case "Cosmos":
                DrawCosmos(dc, t, mid, high);
                break;
            default:
                DrawCover(dc, t, bass, mid, h);
                break;
        }
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static Geometry Shape(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }

    private void DrawCover(DrawingContext dc, double t, double bass, double mid, double h)
    {
        if (Thumbnail is { } image)
        {
            var size = 462 + 48 * bass;
            dc.PushOpacity(Theme.IsLight ? 0.20 : 0.28);
            dc.DrawImage(image, new Rect(200 - size / 2 + 23 * Math.Sin(t * 0.35), 184 - (size + h) / 2, size, size));
            dc.Pop();
        }

        dc.PushOpacity(0.35 + mid * 0.19);
        dc.DrawEllipse(_mist, null, new Point(320 + 45 * Math.Cos(t * 0.48), 182), 200, 135);
        dc.DrawEllipse(_light, null, new Point(46, 170), 160 + bass * 56, 106);
        dc.Pop();
    }

    // Второй тон берём из маленькой копии обложки один раз при смене картинки или акцента.
    private Color SecondTone(Color accent)
    {
        var tone = Rotate(accent, 84);
        if (Thumbnail is not { } image)
            return tone;

        var bitmap = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        var best = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 128)
                continue;

            int r = pixels[i + 2], g = pixels[i + 1], b = pixels[i];
            var peak = Math.Max(r, Math.Max(g, b));
            var range = peak - Math.Min(r, Math.Min(g, b));
            // Сравниваем оттенки без общей яркости, чтобы тень не стала вторым цветом.
            int dr = r - accent.R, dg = g - accent.G, db = b - accent.B;
            var distance = Math.Max(dr, Math.Max(dg, db)) - Math.Min(dr, Math.Min(dg, db));
            if (range < 36 || distance < 110 || distance * range <= best)
                continue;

            best = distance * range;
            var scale = Math.Max(1, 180.0 / peak);
            tone = Color.FromRgb((byte)(r * scale), (byte)(g * scale), (byte)(b * scale));
        }

        return tone;
    }

    private BitmapSource? Thumbnail
    {
        get
        {
            if (Cover is not BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } source)
                return null;

            return _frosted ??= new TransformedBitmap(source, new ScaleTransform(6.0 / source.PixelWidth, 6.0 / source.PixelHeight));
        }
    }

    private static readonly Lazy<Brush> Grain = new(MakeGrain);

    private static Brush MakeGrain()
    {
        const int size = 96;
        var pixels = new byte[size * size * 4];
        var random = new Random(79);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var value = (byte)(random.Next(2) * 255);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
            pixels[i + 3] = (byte)random.Next(15);
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, size, size)
        };
        brush.Freeze();
        return brush;
    }

    private void DrawDuotone(DrawingContext dc, double t, double bass, double mid, double high, double h)
    {
        PreparePalette();
        var drift = (21 + 24 * bass + 12 * mid) * Math.Sin(t * 0.32) + 16 * (bass - mid);
        var tilt = 12 + 6 * Math.Sin(t * 0.31);

        // Основные пятна остаются по краям, чтобы не терялся контраст кнопок.
        dc.PushOpacity(Theme.IsLight ? 0.38 : 0.45);
        dc.DrawEllipse(_light, null, new Point(35 + drift, 160 - 36 * bass), 217, 153);
        dc.DrawEllipse(_secondLight, null, new Point(365 + drift, 176 - 28 * mid), 210, 146);
        dc.Pop();

        dc.PushTransform(new RotateTransform(-tilt, 200, 145));
        dc.PushOpacity(0.15 + 0.10 * high);
        dc.DrawEllipse(_light, null, new Point(118 + drift * 0.82, 140), 199, 31 + 32 * bass);
        dc.DrawEllipse(_secondLight, null, new Point(282 + drift * 0.82, 178), 187, 28 + 29 * mid);
        dc.Pop();
        dc.Pop();
        dc.DrawRectangle(Grain.Value, null, new Rect(0, 184 - h, 400, h));
    }

    private static readonly Geometry Stars = StarField();
    private static readonly Geometry Spark = Shape("M0 -4 Q0.5 -0.5 3 0 Q0.5 0.5 0 4 Q-0.5 0.5 -3 0 Q-0.5 -0.5 0 -4 Z");

    private static Geometry StarField()
    {
        var random = new Random(17);
        var stars = new GeometryGroup();
        for (var i = 0; i < 78; i++)
        {
            var at = new Point(random.Next(-20, 421), random.Next(115, 196));
            var r = 0.3 + random.NextDouble() * 0.6;
            stars.Children.Add(new EllipseGeometry(at, r, r));
        }
        stars.Freeze();
        return stars;
    }

    private void DrawCosmos(DrawingContext dc, double t, double mid, double high)
    {
        dc.PushTransform(new RotateTransform(-16, 200, 150));
        dc.PushOpacity(0.46 + 0.24 * mid);
        dc.DrawEllipse(_mist, null, new Point(145, 156), 230, 57);
        dc.DrawEllipse(_light, null, new Point(287, 146), 180, 39 + 22 * mid);
        dc.Pop();
        dc.Pop();

        dc.PushTransform(new TranslateTransform(14 * Math.Sin(t * 0.23), 6 * Math.Cos(t * 0.32)));
        dc.DrawGeometry(Theme.Ink(0x66), null, Stars);
        dc.Pop();
        for (var i = 0; i < 8; i++)
        {
            var size = 0.65 + 0.28 * Math.Sin(t * 2 + i * 4) + 0.48 * high;
            dc.PushTransform(new TranslateTransform(23 + i * 49, 152 + 23 * Math.Sin(i * 5.2)));
            dc.PushTransform(new ScaleTransform(size, size));
            dc.DrawGeometry(Theme.Ink(0x99), null, Spark);
            dc.Pop();
            dc.Pop();
        }
    }

    // Поворот оттенка цвета на заданное число градусов.
    private static Color Rotate(Color color, double degrees)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        var hue = delta == 0 ? 0 : max == r ? ((g - b) / delta + 6) % 6 * 60 : max == g ? ((b - r) / delta + 2) * 60 : ((r - g) / delta + 4) * 60;
        var saturation = max == 0 ? 0 : delta / max;
        hue = (hue + degrees + 360) % 360;

        var c = max * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = max - c;
        var (red, green, blue) = (int)(hue / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromRgb((byte)Math.Round((red + m) * 255), (byte)Math.Round((green + m) * 255), (byte)Math.Round((blue + m) * 255));
    }
}
