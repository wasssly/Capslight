using System.Windows;
using System.Windows.Media;

namespace Capslight.Controls;

/// <summary>
/// Полоса воспроизведения: дорожка, заполненная часть и бегунок. Рисуется целиком сама, потому что бегунок
/// крупнее дорожки, а любой дочерний элемент, выходящий за свою ячейку, WPF обрезает по границам ячейки.
/// </summary>
public sealed class SeekBar : FrameworkElement
{
    public const double KnobRadius = 6.5;
    private const double TrackHeight = 7;

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(SeekBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HasKnobProperty = DependencyProperty.Register(
        nameof(HasKnob), typeof(bool), typeof(SeekBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush TrackBrush = MakeBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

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

        var top = (height - TrackHeight) / 2;
        var radius = TrackHeight / 2;
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, top, width, TrackHeight), radius, radius);

        var progress = Math.Clamp(Progress, 0, 1);

        // Без бегунка (трек нельзя перематывать) полоса всё равно показывает, сколько уже сыграно.
        if (!HasKnob)
        {
            if (progress > 0)
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, top, Math.Max(progress * width, TrackHeight), TrackHeight), radius, radius);

            return;
        }

        var knobX = KnobRadius + progress * (width - 2 * KnobRadius);

        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, top, Math.Max(knobX, TrackHeight), TrackHeight), radius, radius);
        dc.DrawEllipse(Brushes.White, null, new Point(knobX, height / 2), KnobRadius, KnobRadius);
    }

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
