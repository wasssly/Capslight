using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Полоса воспроизведения: дорожка, заполненная часть и бегунок. Рисуется целиком сама, потому что бегунок
/// крупнее дорожки, а любой дочерний элемент, выходящий за свою ячейку, WPF обрезает по границам ячейки.
/// </summary>
public sealed class SeekBar : FrameworkElement
{
    public const double KnobRadius = 6.5;
    private static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        "TrackThickness", typeof(double), typeof(SeekBar),
        new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private double? _preview;
    private double _target = 7;
    private bool _dragging;

    internal void Preview(double? fraction, bool dragging)
    {
        _preview = fraction;
        _dragging = dragging;
        var height = dragging ? 11 : fraction.HasValue ? 9 : 7;
        if (height != _target)
        {
            _target = height;
            BeginAnimation(ThicknessProperty, new DoubleAnimation(_target, Motion.Ms(120)));
        }
        InvalidateVisual();
    }

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(SeekBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HasKnobProperty = DependencyProperty.Register(
        nameof(HasKnob), typeof(bool), typeof(SeekBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush TrackBrush = Theme.Ink(0x40);

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Показывать бегунок (только если трек можно перематывать); без него полоса индикатор.</summary>
    public bool HasKnob
    {
        get => (bool)GetValue(HasKnobProperty);
        set => SetValue(HasKnobProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => LayoutHelper.Fit(availableSize, 100, 22);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 * KnobRadius || height <= 0)
            return;

        // Прозрачная подложка: по ней ловится мышь по всей высоте, а не только по тонкой дорожке.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var trackHeight = (double)GetValue(ThicknessProperty);
        var top = (height - trackHeight) / 2;
        var radius = trackHeight / 2;
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, top, width, trackHeight), radius, radius);

        var progress = _dragging && _preview.HasValue ? _preview.Value : Math.Clamp(Progress, 0, 1);

        // Без бегунка (трек нельзя перематывать) полоса всё равно показывает, сколько уже сыграно.
        if (!HasKnob)
        {
            if (progress > 0)
                dc.DrawRoundedRectangle(Theme.Ink(), null, new Rect(0, top, Math.Max(progress * width, trackHeight), trackHeight), radius, radius);

            return;
        }

        var knobX = KnobRadius + progress * (width - 2 * KnobRadius);

        dc.DrawRoundedRectangle(Theme.Ink(), null, new Rect(0, top, Math.Max(knobX, trackHeight), trackHeight), radius, radius);
        var knob = _dragging ? 8 : KnobRadius;
        dc.DrawEllipse(Theme.Ink(), null, new Point(knobX, height / 2), knob, knob);
        if (!_dragging && _preview is { } preview)
        {
            var x = KnobRadius + preview * (width - 2 * KnobRadius);
            dc.DrawEllipse(Theme.Ink(0x99), null, new Point(x, height / 2), 3, 3);
        }
    }
}
