using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Пять строк: текущая посередине крупнее и ярче. При смене строки колода плавно едет вверх за 0,42 с,
/// а строки меняют размер и яркость. Идея и числа из окна острова Lumisense.
/// </summary>
public sealed class LyricsCarousel : Grid
{
    private const int Rows = 5;
    private const double RowHeight = 38;
    private static readonly double[] LineOpacity = { 0.25, 0.5, 1, 0.5, 0.25 };
    private static readonly double[] LineScale = { 0.88, 0.92, 1.08, 0.92, 0.88 };
    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(420);

    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<LyricLine>), typeof(LyricsCarousel),
        new PropertyMetadata(null, (d, _) => ((LyricsCarousel)d).Refill(animate: 0)));

    public static readonly DependencyProperty IndexProperty = DependencyProperty.Register(
        nameof(Index), typeof(int), typeof(LyricsCarousel),
        new PropertyMetadata(-1, (d, e) => ((LyricsCarousel)d).Refill(animate: (int)e.NewValue - (int)e.OldValue)));

    private readonly TextBlock[] _lines = new TextBlock[Rows];
    private readonly TranslateTransform _shift = new();

    public LyricsCarousel()
    {
        Height = Rows * RowHeight;
        ClipToBounds = true;
        IsHitTestVisible = false;

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, RenderTransform = _shift };
        for (var i = 0; i < Rows; i++)
        {
            var line = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Padding = new Thickness(14, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(),
                Opacity = LineOpacity[i]
            };

            ((ScaleTransform)line.RenderTransform).ScaleX = ((ScaleTransform)line.RenderTransform).ScaleY = LineScale[i];
            _lines[i] = line;
            stack.Children.Add(new Grid { Height = RowHeight, Children = { line } });
        }

        Children.Add(stack);
    }

    public IReadOnlyList<LyricLine>? Lines
    {
        get => (IReadOnlyList<LyricLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>Номер текущей строки; -1, пока первая ещё не началась.</summary>
    public int Index
    {
        get => (int)GetValue(IndexProperty);
        set => SetValue(IndexProperty, value);
    }

    private void Refill(int animate)
    {
        var lines = Lines;
        var active = Index;

        for (var i = 0; i < Rows; i++)
        {
            var index = active + i - 2;
            _lines[i].Text = lines != null && index >= 0 && index < lines.Count ? lines[index].Text : string.Empty;
        }

        ResetStyles();

        // Сдвиг на одну-две строки читается как плавная прокрутка; дальние прыжки (перемотка) меняют текст сразу.
        if (animate != 0 && Math.Abs(animate) <= 2 && lines != null && lines.Count > 0)
            AnimateSlide(animate);
    }

    // Строки стоят на месте, меняется только текст: сдвиг возвращает прежнюю картинку и плавно едет к новой.
    private void AnimateSlide(int delta)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(delta * RowHeight, 0, Slide) { EasingFunction = ease });

        for (var i = 0; i < Rows; i++)
        {
            // Строка, ставшая i-й, раньше стояла на месте i + delta.
            var was = i + delta;
            var known = was >= 0 && was < Rows;
            var scale = (ScaleTransform)_lines[i].RenderTransform;
            var fade = new DoubleAnimation(known ? LineOpacity[was] : 0, LineOpacity[i], Slide) { EasingFunction = ease };
            var grow = new DoubleAnimation(known ? LineScale[was] : LineScale[0], LineScale[i], Slide) { EasingFunction = ease };
            _lines[i].BeginAnimation(OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
    }

    private void ResetStyles()
    {
        _shift.BeginAnimation(TranslateTransform.YProperty, null);
        _shift.Y = 0;

        for (var i = 0; i < Rows; i++)
        {
            var scale = (ScaleTransform)_lines[i].RenderTransform;
            _lines[i].BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _lines[i].Opacity = LineOpacity[i];
            scale.ScaleX = scale.ScaleY = LineScale[i];
        }
    }
}
