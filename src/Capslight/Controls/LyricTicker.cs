using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Capslight.Controls;

/// <summary>
/// Одна строка текста песни. Смена строки: старая уезжает вверх и размывается, новая въезжает снизу.
/// Строка, которая не помещается, медленно прокручивается, пока её поют; края плавно гаснут.
/// </summary>
public sealed class LyricTicker : Canvas
{
    private const double Edge = 8;        // полоса затухания на каждом краю
    private const double Speed = 36;      // пикселей в секунду при прокрутке длинной строки

    private static readonly Brush Dim = MakeBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));

    private readonly TextBlock _a = Create();
    private readonly TextBlock _b = Create();
    private readonly LinearGradientBrush _mask;
    private readonly GradientStop _maskIn;
    private readonly GradientStop _maskOut;
    private TextBlock _current;
    private bool _currentIsTitle;
    private double _boxWidth;

    public LyricTicker()
    {
        _current = _a;
        ClipToBounds = true;
        IsHitTestVisible = false;
        Background = Brushes.Transparent; // чтобы маска применялась ко всей области

        _maskIn = new GradientStop(Colors.Black, 0.06);
        _maskOut = new GradientStop(Colors.Black, 0.94);
        _mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(133, 0)
        };
        _mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        _mask.GradientStops.Add(_maskIn);
        _mask.GradientStops.Add(_maskOut);
        _mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        OpacityMask = _mask;

        Children.Add(_a);
        Children.Add(_b);
        SizeChanged += (_, e) =>
        {
            UpdateMask(e.NewSize.Width);
            Recenter();
        };
    }

    private static TextBlock Create()
    {
        var text = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Opacity = 0,
            Foreground = Brushes.White,
            RenderTransform = new TranslateTransform()
        };

        // Строка движется (въезжает, прокручивается): подгонять её под сетку пикселей нельзя, иначе буквы «прыгают».
        TextOptions.SetTextHintingMode(text, TextHintingMode.Animated);
        return text;
    }

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void UpdateMask(double width)
    {
        width = Math.Max(width, 2 * Edge);
        _mask.EndPoint = new Point(width, 0);
        _maskIn.Offset = Edge / width;
        _maskOut.Offset = 1 - Edge / width;
    }

    // Остров растягивается под текст песни уже после показа строки: берём реальную ширину области.
    private double EffectiveWidth(double boxWidth) => ActualWidth > 1 ? ActualWidth : boxWidth;

    private void Recenter()
    {
        var text = _current;
        if (text.Text.Length == 0 || _boxWidth <= 0)
            return;

        var box = EffectiveWidth(_boxWidth);
        if (_currentIsTitle)
            text.MaxWidth = Math.Max(10, box - 2 * Edge);

        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = text.DesiredSize.Width;

        if (width - (box - 2 * Edge) > 0 && !_currentIsTitle)
            return;

        var move = (TranslateTransform)text.RenderTransform;
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.X = (box - width) / 2;
    }

    /// <summary>Строка, которая сейчас показана (для проверок и повторных вызовов).</summary>
    public string CurrentText => _current.Text;

    public void Show(string text, bool isTitle, double seconds, double boxWidth, bool snap)
    {
        var old = _current;
        _boxWidth = boxWidth;
        if (text == old.Text && isTitle == _currentIsTitle && (text.Length == 0 || isTitle))
        {
            Recenter(); // тот же текст, но область могла стать шире или уже
            return;
        }

        boxWidth = EffectiveWidth(boxWidth);

        var next = ReferenceEquals(old, _a) ? _b : _a;
        _current = next;
        _currentIsTitle = isTitle;

        AnimateOut(old, snap);

        next.Foreground = isTitle ? Dim : Brushes.White;
        next.TextTrimming = isTitle ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        next.MaxWidth = isTitle ? Math.Max(10, boxWidth - 2 * Edge) : double.PositiveInfinity;
        next.Text = text;
        next.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var width = next.DesiredSize.Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        SetTop(next, Math.Round((double.IsNaN(height) ? 34 : height - next.DesiredSize.Height) / 2));

        var overflow = width - (boxWidth - 2 * Edge);
        var move = (TranslateTransform)next.RenderTransform;
        move.X = overflow > 0 ? Edge : (boxWidth - width) / 2;

        // Прокрутка: пауза в начале, потом движение так, чтобы закончить до следующей строки.
        DoubleAnimationUsingKeyFrames? scroll = null;
        if (overflow > 0 && !isTitle)
        {
            var hold = Math.Min(0.6, seconds * 0.2);
            var run = Math.Min(overflow / Speed, Math.Max(seconds - hold - 0.5, 0.6));

            scroll = new DoubleAnimationUsingKeyFrames { Duration = Motion.Ms((hold + run) * 1000) };
            scroll.KeyFrames.Add(new DiscreteDoubleKeyFrame(Edge, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            scroll.KeyFrames.Add(new DiscreteDoubleKeyFrame(Edge, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(hold))));
            scroll.KeyFrames.Add(new EasingDoubleKeyFrame(
                Edge - overflow,
                KeyTime.FromTimeSpan(TimeSpan.FromSeconds(hold + run)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
        }

        move.BeginAnimation(TranslateTransform.XProperty, scroll);

        if (snap)
        {
            move.BeginAnimation(TranslateTransform.YProperty, null);
            move.Y = 0;
            next.Effect = null;
            next.BeginAnimation(OpacityProperty, null);
            next.Opacity = 1;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Motion.AnimateBlur(next, 6, 0, Motion.Ms(300), ease);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, Motion.Ms(380)) { EasingFunction = ease });
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(300)));
    }

    private static void AnimateOut(TextBlock old, bool snap)
    {
        var leave = (TranslateTransform)old.RenderTransform;

        if (snap)
        {
            old.BeginAnimation(OpacityProperty, null);
            old.Opacity = 0;
            old.Effect = null;
            return;
        }

        Motion.AnimateBlur(old, 0, 6, Motion.Ms(220), keep: true);
        leave.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, Motion.Ms(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        });
        old.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Motion.Ms(200)));
    }
}
