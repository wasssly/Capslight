using System.Windows;
using System.Windows.Media;

namespace Capslight.Controls;

/// <summary>
/// Круговой индикатор прогресса: серое кольцо и цветная дуга от «12 часов» по часовой стрелке.
/// В режиме Drain дуга показывает остаток времени и «съедается» с головы: её конец остаётся у «12 часов»,
/// а начало идёт по часовой стрелке к нему, как стрелка на циферблате.
/// </summary>
public sealed class RingProgress : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(RingProgress),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(RingProgress),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DrainProperty = DependencyProperty.Register(
        nameof(Drain), typeof(bool), typeof(RingProgress),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public RingProgress() => IsHitTestVisible = false;

    public bool Drain
    {
        get => (bool)GetValue(DrainProperty);
        set => SetValue(DrainProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush Track
    {
        get => (Brush)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => LayoutHelper.Fit(availableSize, 32, 32);

    protected override void OnRender(DrawingContext dc)
    {
        var thickness = Thickness;
        // На полпикселя внутрь: наружный край дуги не должен упираться в границу элемента.
        var radius = (Math.Min(ActualWidth, ActualHeight) - thickness) / 2 - 0.5;
        if (radius <= 0)
            return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(Track, thickness), center, radius, radius);

        var progress = Math.Clamp(Progress, 0, 1);
        if (progress <= 0.001)
            return;

        var pen = new Pen(Stroke, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        if (progress >= 0.999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var angle = progress * 2 * Math.PI;
        var top = new Point(center.X, center.Y - radius);
        var tip = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));

        // Обычный режим: дуга растёт от «12 часов» по часовой. Drain: дуга кончается у «12 часов», а начинается там,
        // где осталась голова, то есть на угле (1 - progress) оборота; уменьшаясь, она уходит по часовой стрелке.
        Point start, end;
        if (Drain)
        {
            var headAngle = (1 - progress) * 2 * Math.PI;
            start = new Point(center.X + radius * Math.Sin(headAngle), center.Y - radius * Math.Cos(headAngle));
            end = top;
        }
        else
        {
            start = top;
            end = tip;
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}
