using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Живой фон раскрытого плеера (идея из IslandBackdrop в Lumisense): мягкое свечение цвета обложки у нижнего края
/// и гладкая волна спектра. Басы в середине, высокие по краям. Пока звука нет, цикл кадров стоит;
/// при включённом «Снизить движение» рисуется только неподвижное свечение.
/// </summary>
public sealed class SpectrumBackdrop : FrameworkElement
{
    private const int Bands = 16, PatchCount = 4, WaveSamples = 48;
    private const double AttackSeconds = 0.07, ReleaseSeconds = 0.45, LongestStep = 0.05, ShortestStep = 0.016, StillBelow = 0.002;
    private const double GlowBase = 0.16, GlowGain = 0.5, GlowWidth = 0.26, GlowWidthGain = 0.1, GlowHeight = 0.3, GlowHeightGain = 0.4, DriftRange = 0.06;
    private const double WaveBase = 8, WaveReach = 0.42;

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Color), typeof(SpectrumBackdrop),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((SpectrumBackdrop)d).Retint()));

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ISpectrumSource), typeof(SpectrumBackdrop), new PropertyMetadata(null));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(SpectrumBackdrop),
        new PropertyMetadata(false, (d, _) => ((SpectrumBackdrop)d).Start()));

    // Центр, скорость и фаза дрейфа каждого пятна света и номер цвета в палитре.
    private static readonly (double Center, double Speed, double Phase, int Palette)[] Patches =
    {
        (0.40, 0.55, 0.0, 1), (0.63, 0.43, 2.1, 2), (0.15, 0.71, 4.0, 0), (0.86, 0.62, 5.3, 0)
    };

    private static readonly (double Offset, double Alpha)[] Falloff =
    {
        (0, 1), (0.25, 0.7), (0.5, 0.3), (0.75, 0.07), (1, 0)
    };

    private readonly RadialGradientBrush[] _glow = new RadialGradientBrush[PatchCount];
    private readonly BandMeter _meter = new(Bands);
    private readonly double[] _levels = new double[Bands];
    private readonly double[] _targets = new double[Bands];
    private readonly float[] _spectrum = new float[SpectrumAnalyzer.Bands];
    private readonly long _start = Stopwatch.GetTimestamp();
    private Color[] _palette = { Colors.White, Colors.White, Colors.White };
    private Brush _waveFill = Brushes.Transparent;
    private Pen _wavePen = new(Brushes.Transparent, 1);
    private long _last;
    private bool _running;

    public SpectrumBackdrop()
    {
        for (var p = 0; p < PatchCount; p++)
        {
            _glow[p] = new RadialGradientBrush { Opacity = GlowBase };
            foreach (var (offset, _) in Falloff)
                _glow[p].GradientStops.Add(new GradientStop(Colors.White, offset));
        }

        IsHitTestVisible = false;
        Retint();

        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Start();
            else
                Stop();
        };
    }

    /// <summary>Цвет свечения и волны (обычно акцент обложки).</summary>
    public Color Fill
    {
        get => (Color)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>Откуда брать спектр (обычно сам модуль музыки).</summary>
    public ISpectrumSource? Source
    {
        get => (ISpectrumSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Пока true, фон следует за звуком; потом затихает и замирает.</summary>
    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    // Палитра: акцент и два соседних по оттенку цвета.
    private void Retint()
    {
        var accent = Fill;
        _palette = new[] { accent, Rotate(accent, 28), Rotate(accent, -28) };

        for (var p = 0; p < PatchCount; p++)
        {
            var color = _palette[Patches[p].Palette % _palette.Length];
            for (var i = 0; i < Falloff.Length; i++)
                _glow[p].GradientStops[i].Color = Color.FromArgb((byte)(255 * Falloff[i].Alpha), color.R, color.G, color.B);
        }

        var fill = new LinearGradientBrush(
            Color.FromArgb(90, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B), 90);
        fill.Freeze();
        _waveFill = fill;

        var line = new SolidColorBrush(Color.FromArgb(150, accent.R, accent.G, accent.B));
        line.Freeze();
        _wavePen = new Pen(line, 1.4) { LineJoin = PenLineJoin.Round };
        _wavePen.Freeze();

        InvalidateVisual();
    }

    private void Start()
    {
        if (_running || !IsLoaded || !IsVisible || !Active)
            return;

        // Без движения фон не крутится: остаётся спокойное свечение.
        if (Motion.Reduced)
        {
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
        if (step < ShortestStep)
            return;

        _last = now;
        if (!Advance(Math.Min(step, LongestStep)))
            Stop();
    }

    // false, когда звука нет и всё затихло: цикл кадров можно останавливать.
    private bool Advance(double step)
    {
        var active = Active && !Motion.Reduced;
        var playing = active && Source?.TryReadSpectrum(_spectrum) == true;

        if (playing)
        {
            _meter.Measure(_spectrum, step);
            Array.Copy(_meter.Heights, _targets, Bands);
        }
        else
        {
            Array.Clear(_targets);
        }

        var rise = 1 - Math.Exp(-step / AttackSeconds);
        var fall = 1 - Math.Exp(-step / ReleaseSeconds);
        var moved = false;

        for (var i = 0; i < Bands; i++)
        {
            var next = _levels[i] + (_targets[i] - _levels[i]) * (_targets[i] > _levels[i] ? rise : fall);
            if (Math.Abs(next - _levels[i]) > StillBelow)
                moved = true;

            _levels[i] = next;
        }

        // Свечение медленно дрейфует, пока фон активен, даже в тишине.
        if (moved || playing || active)
            InvalidateVisual();

        return active || moved;
    }

    // Уровень 0..1 для доли ширины от середины к краю: середина отвечает за низкие частоты, края за высокие.
    private double At(double share)
    {
        var at = Math.Clamp(share, 0, 1) * (Bands - 1);
        var low = Math.Min((int)at, Bands - 2);
        return _levels[low] + (_levels[low + 1] - _levels[low]) * (at - low);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        var time = Motion.Reduced ? 0 : Stopwatch.GetElapsedTime(_start).TotalSeconds;
        DrawGlow(dc, w, h, time);
        DrawWave(dc, w, h);
    }

    private void DrawGlow(DrawingContext dc, double w, double h, double time)
    {
        for (var p = 0; p < PatchCount; p++)
        {
            int from = p * Bands / PatchCount, to = (p + 1) * Bands / PatchCount;
            double level = 0;
            for (var band = from; band < to; band++)
                level += _levels[band];
            level /= to - from;

            _glow[p].Opacity = GlowBase + GlowGain * level;
            var patch = Patches[p];
            var x = w * (patch.Center + DriftRange * Math.Sin(time * patch.Speed + patch.Phase));
            dc.DrawEllipse(_glow[p], null, new Point(x, h), w * (GlowWidth + GlowWidthGain * level), h * (GlowHeight + GlowHeightGain * level));
        }
    }

    // Гладкая волна спектра вдоль низа: холм посередине (басы), спад к краям.
    private void DrawWave(DrawingContext dc, double w, double h)
    {
        var points = new Point[WaveSamples + 1];
        for (var i = 0; i <= WaveSamples; i++)
        {
            var x = w * i / WaveSamples;
            var share = Math.Abs(x / w - 0.5) * 2;
            points[i] = new Point(x, h - WaveBase - At(share) * h * WaveReach);
        }

        var rest = new Point[WaveSamples];
        Array.Copy(points, 1, rest, 0, WaveSamples);

        var area = new StreamGeometry();
        using (var context = area.Open())
        {
            context.BeginFigure(new Point(0, h), true, true);
            context.LineTo(points[0], false, false);
            context.PolyLineTo(rest, false, true);
            context.LineTo(new Point(w, h), false, false);
        }

        area.Freeze();
        dc.DrawGeometry(_waveFill, null, area);

        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(rest, true, true);
        }

        line.Freeze();
        dc.DrawGeometry(null, _wavePen, line);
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
