using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Откуда эквалайзер берёт спектр: false, если звука нет или спектр недоступен.</summary>
public interface ISpectrumSource
{
    bool TryReadSpectrum(float[] spectrum);
    event Action? SoundResumed;
}

/// <summary>
/// Эквалайзер из Lumisense: высота полоски считается от её собственного медленного уровня (BandMeter),
/// поэтому она живёт и на тихой, и на громкой музыке.
/// </summary>
public sealed class SpectrumBars : FrameworkElement
{
    private const int OpacitySteps = 64;
    private const double DotPitch = 4.2;
    private const double AttackSeconds = 0.03, ReleaseSeconds = 0.17, LongestStep = 0.05;
    private const double StillBelow = 0.002;
    private const double QuietOpacity = 0.55, LoudnessGain = 0.45;
    private const double UnlitOpacity = 0.16, LitOpacity = 0.72, HeadWhiteness = 0.5;
    private const int MaxBars = 8;
    private const double PeakFall = 0.55;   // доля высоты в секунду

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Color), typeof(SpectrumBars),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => Array.Clear(((SpectrumBars)d)._shades)));

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ISpectrumSource), typeof(SpectrumBars), new PropertyMetadata(null));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(SpectrumBars),
        new PropertyMetadata(false, (d, _) => ((SpectrumBars)d).Start()));

    public static readonly DependencyProperty LookProperty = DependencyProperty.Register(
        nameof(Look), typeof(string), typeof(SpectrumBars),
        new FrameworkPropertyMetadata("Bars", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarCountProperty = DependencyProperty.Register(
        nameof(BarCount), typeof(int), typeof(SpectrumBars),
        new FrameworkPropertyMetadata(5, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, e) => ((SpectrumBars)d).SetBars((int)e.NewValue)));

    public static readonly DependencyProperty BarWidthProperty = DependencyProperty.Register(
        nameof(BarWidth), typeof(double), typeof(SpectrumBars),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private double[] _levels = Array.Empty<double>();
    private double[] _targets = Array.Empty<double>();
    private double[] _peaks = Array.Empty<double>();
    private int[] _bandOfBar = Array.Empty<int>();
    private BandMeter _meter = new(2);
    private int _bars;
    private readonly float[] _spectrum = new float[SpectrumAnalyzer.Bands];
    private readonly Brush?[] _shades = new Brush?[OpacitySteps + 1];
    private readonly Brush?[] _whites = new Brush?[OpacitySteps + 1];
    private long _last;
    private bool _running;

    public SpectrumBars()
    {
        IsHitTestVisible = false;
        SetBars(5);

        Loaded += (_, _) =>
        {
            Theme.Changed += RefreshTheme;
            RefreshTheme();
            if (Active)
                Start();
        };
        Unloaded += (_, _) => { Theme.Changed -= RefreshTheme; Stop(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Start();
            else
                Stop();
        };
    }

    /// <summary>Откуда брать спектр (обычно сам модуль музыки).</summary>
    public ISpectrumSource? Source
    {
        get => (ISpectrumSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Пока true, полоски следуют за звуком, потом опускаются и замирают.</summary>
    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    /// <summary>Вид: Bars, Dots, Floor, Peaks, Wave или Circles (см. <see cref="Looks"/>); неизвестное значение даёт Bars.</summary>
    public string Look
    {
        get => (string)GetValue(LookProperty);
        set => SetValue(LookProperty, value);
    }

    /// <summary>
    /// Все виды эквалайзера по порядку показа в настройках: полоски от середины, столбики из точек, столбики от пола,
    /// столбики с «пиками» (падающими отметками), плавная волна и пульсирующие кружки.
    /// </summary>
    public static readonly string[] Looks = { "Bars", "Dots", "Floor", "Peaks", "Wave", "Circles" };

    /// <summary>Число полосок: 5 в свёрнутом острове, 8 в раскрытом, 4 в пузыре.</summary>
    public int BarCount
    {
        get => (int)GetValue(BarCountProperty);
        set => SetValue(BarCountProperty, value);
    }

    public double BarWidth
    {
        get => (double)GetValue(BarWidthProperty);
        set => SetValue(BarWidthProperty, value);
    }

    public Color Fill
    {
        get => (Color)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private void RefreshTheme()
    {
        Array.Clear(_whites);
        InvalidateVisual();
    }

    internal void ShowPreview(double time)
    {
        for (var i = 0; i < _bars; i++)
        {
            _levels[i] = 0.48 + 0.31 * Math.Sin(time * 4 + i * 1.45) + 0.11 * Math.Cos(time * 7 - i);
            _peaks[i] = Math.Min(1, _levels[i] + 0.18);
        }
        InvalidateVisual();
    }

    private void SetBars(int value)
    {
        value = Math.Clamp(value, 2, MaxBars);
        if (value == _bars)
            return;

        _bars = value;
        _levels = new double[value];
        _targets = new double[value];
        _peaks = new double[value];
        _meter = new BandMeter(value);

        // Полоска низких частот в середине, следующие по очереди справа и слева от неё.
        _bandOfBar = new int[value];
        var center = (value - 1) / 2;
        for (var band = 0; band < value; band++)
            _bandOfBar[center + (band % 2 == 1 ? (band + 1) / 2 : -band / 2)] = band;

        InvalidateVisual();
    }

    private void Start()
    {
        if (_running || !IsLoaded || !IsVisible || !Active)
            return;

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
        var step = Math.Min(Stopwatch.GetElapsedTime(_last, now).TotalSeconds, LongestStep);
        if (step <= 0)
            return;

        _last = now;
        if (!Advance(step))
            Stop();
    }

    private bool Advance(double step)
    {
        var active = Active;

        if (!active || Source?.TryReadSpectrum(_spectrum) != true)
            Array.Clear(_targets);
        else
            FollowSpectrum(step);

        var rise = 1 - Math.Exp(-step / AttackSeconds);
        var fall = 1 - Math.Exp(-step / ReleaseSeconds);
        var moved = false;

        for (var i = 0; i < _bars; i++)
        {
            var next = _levels[i] + (_targets[i] - _levels[i]) * (_targets[i] > _levels[i] ? rise : fall);
            if (Math.Abs(next - _levels[i]) > StillBelow)
                moved = true;

            _levels[i] = next;

            // «Пик» держится на достигнутой высоте и падает медленнее самой полоски.
            var peak = Math.Max(next, _peaks[i] - step * PeakFall);
            if (Math.Abs(peak - _peaks[i]) > StillBelow)
                moved = true;

            _peaks[i] = peak;
        }

        if (moved)
            InvalidateVisual();

        return active || moved;
    }

    private void FollowSpectrum(double step)
    {
        _meter.Measure(_spectrum, step);
        for (var bar = 0; bar < _bars; bar++)
            _targets[bar] = _meter.Heights[_bandOfBar[bar]];
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        var barWidth = BarWidth;
        var gap = (width - _bars * barWidth) / (_bars - 1);

        if (Look == "Wave")
        {
            DrawWave(dc, width, height, barWidth);
            return;
        }

        double x = 0;
        for (var i = 0; i < _bars; i++)
        {
            switch (Look)
            {
                case "Dots":
                    DrawDots(dc, x, height, barWidth, _levels[i]);
                    break;
                case "Floor":
                    DrawFloorBar(dc, x, height, barWidth, _levels[i], peak: -1);
                    break;
                case "Peaks":
                    DrawFloorBar(dc, x, height, barWidth, _levels[i], _peaks[i]);
                    break;
                case "Circles":
                    DrawCircle(dc, x, height, barWidth, gap, _levels[i]);
                    break;
                default:
                    DrawBar(dc, x, height, barWidth, _levels[i]);
                    break;
            }

            x += barWidth + gap;
        }
    }

    // Столбик от нижнего края; при peak >= 0 над ним висит отметка пика.
    private void DrawFloorBar(DrawingContext dc, double x, double height, double barWidth, double level, double peak)
    {
        var barHeight = barWidth + level * (height - barWidth);
        dc.DrawRoundedRectangle(Shade(QuietOpacity + LoudnessGain * level), null,
            new Rect(x, height - barHeight, barWidth, barHeight), barWidth / 2, barWidth / 2);

        if (peak < 0)
            return;

        var peakY = height - (barWidth + peak * (height - barWidth)) - barWidth - 1.5;
        if (peakY >= 0 && peak > level + 0.04)
        {
            dc.DrawRoundedRectangle(Shade(HeadWhiteness + 0.3 * peak, Colors.White), null,
                new Rect(x, peakY, barWidth, Math.Max(2, barWidth * 0.6)), 1, 1);
        }
    }

    // Круг в середине своей клетки: пульсирует от точки до всей высоты и ярче на громком.
    private void DrawCircle(DrawingContext dc, double x, double height, double barWidth, double gap, double level)
    {
        var cell = barWidth + gap;
        var diameter = Math.Min(barWidth * 0.9 + level * (Math.Min(height, cell * 1.35) - barWidth * 0.9), height);
        dc.DrawEllipse(Shade(QuietOpacity + LoudnessGain * level), null,
            new Point(x + barWidth / 2, height / 2), diameter / 2, diameter / 2);
    }

    // Волна: гладкая лента, ширина ленты в каждой точке следует за уровнем своей полоски (Catmull-Rom → Безье).
    private void DrawWave(DrawingContext dc, double width, double height, double barWidth)
    {
        var count = _bars;
        var top = new Point[count + 2];
        var bottom = new Point[count + 2];
        var middle = height / 2;
        var xs = new double[count + 2];
        for (var i = 0; i < count; i++)
            xs[i + 1] = barWidth / 2 + i * (width - barWidth) / Math.Max(count - 1, 1);

        xs[0] = 0;
        xs[count + 1] = width;

        for (var i = 0; i < count + 2; i++)
        {
            var level = i == 0 ? _levels[0] * 0.5 : i == count + 1 ? _levels[count - 1] * 0.5 : _levels[i - 1];
            var half = (1.5 + level * (height - 3)) / 2;
            top[i] = new Point(xs[i], middle - half);
            bottom[i] = new Point(xs[i], middle + half);
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(top[0], true, true);
            AddSpline(context, top, reverse: false);
            context.LineTo(bottom[count + 1], false, false);
            AddSpline(context, bottom, reverse: true);
        }

        geometry.Freeze();

        var average = _levels.Average();
        dc.DrawGeometry(Shade(QuietOpacity + LoudnessGain * average), null, geometry);
    }

    private static void AddSpline(StreamGeometryContext context, Point[] points, bool reverse)
    {
        var n = points.Length;
        for (var step = 0; step < n - 1; step++)
        {
            var i = reverse ? n - 1 - step : step;
            var j = reverse ? i - 1 : i + 1;
            var before = points[Math.Clamp(reverse ? i + 1 : i - 1, 0, n - 1)];
            var after = points[Math.Clamp(reverse ? j - 1 : j + 1, 0, n - 1)];

            var c1 = new Point(points[i].X + (points[j].X - before.X) / 6, points[i].Y + (points[j].Y - before.Y) / 6);
            var c2 = new Point(points[j].X - (after.X - points[i].X) / 6, points[j].Y - (after.Y - points[i].Y) / 6);
            context.BezierTo(c1, c2, points[j], true, true);
        }
    }

    private void DrawBar(DrawingContext dc, double x, double height, double barWidth, double level)
    {
        var barHeight = barWidth + level * (height - barWidth);
        dc.DrawRoundedRectangle(Shade(QuietOpacity + LoudnessGain * level), null,
            new Rect(x, (height - barHeight) / 2, barWidth, barHeight), barWidth / 2, barWidth / 2);
    }

    // Столбик из точек: зажигается снизу вверх, верхняя точка чуть белее; неполная верхняя точка растёт плавно.
    private void DrawDots(DrawingContext dc, double x, double height, double barWidth, double level)
    {
        var fit = height / DotPitch;
        var whole = Math.Floor(fit);
        var part = Math.Clamp((fit - whole - 0.3) / 0.4, 0, 1);
        var rows = Math.Max(whole + part * part * (3 - 2 * part), 1);
        var gap = (height - rows * barWidth) / Math.Max(rows - 1, 1);
        var y = height;
        var lit = 1 + level * (rows - 1);

        for (var r = 0; r < rows; r++)
        {
            var row = Math.Min(rows - r, 1);
            var size = barWidth * row;
            var on = Math.Clamp(lit - r, 0, 1);
            var head = on * (1 - Math.Clamp(lit - r - 1, 0, 1));
            var center = new Point(x + barWidth / 2, y - size / 2);

            dc.DrawEllipse(Shade((UnlitOpacity + (LitOpacity - UnlitOpacity) * on + (1 - LitOpacity) * head) * row),
                null, center, size / 2, size / 2);

            if (head > 0.01)
                dc.DrawEllipse(Shade(HeadWhiteness * head * row, Colors.White), null, center, size / 2, size / 2);

            y -= row * (barWidth + gap);
        }
    }

    // Кисти кэшируются: за кадр рисуется много форм, а кистей всего 64 на цвет.
    private Brush Shade(double opacity, Color? color = null)
    {
        var step = (int)Math.Round(Math.Clamp(opacity, 0, 1) * OpacitySteps);

        if (color is not null)
        {
            if (_whites[step] is { } known)
                return known;

            var ink = Theme.InkRgb;
            var white = new SolidColorBrush(Color.FromArgb((byte)(255 * step / OpacitySteps), ink.R, ink.G, ink.B));
            white.Freeze();
            return _whites[step] = white;
        }

        if (_shades[step] is { } cached)
            return cached;

        var fill = Fill;
        var brush = new SolidColorBrush(Color.FromArgb((byte)(fill.A * step / OpacitySteps), fill.R, fill.G, fill.B));
        brush.Freeze();
        return _shades[step] = brush;
    }
}
