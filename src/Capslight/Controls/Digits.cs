using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Capslight.Controls;

/// <summary>
/// Текст с цифрами, которые «перекатываются» при изменении: старая цифра уезжает и растворяется,
/// новая выезжает из размытия (как numericText у Apple). Для часов и таймера.
/// </summary>
public sealed class Digits : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(Digits),
        new PropertyMetadata(string.Empty, (d, e) => ((Digits)d).Apply(e.NewValue as string ?? string.Empty)));

    private readonly StackPanel _cells = new() { Orientation = Orientation.Horizontal };
    private readonly List<TextBlock?> _glyphs = new();
    private string _shown = string.Empty;
    private bool _rollingDown = true;

    public Digits()
    {
        Focusable = false;
        IsTabStop = false;
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        Content = _cells;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>true — цифры катятся вниз, false — вверх; null — по смыслу (число уменьшилось, значит вниз).</summary>
    public bool? RollDown { get; set; }

    private double Travel => Math.Round(FontSize * 0.5);
    private double BlurRadius => Math.Clamp(FontSize * 0.4, 4, 12);

    private void Apply(string text)
    {
        if (text == _shown)
            return;

        _rollingDown = RollDown ?? Decreased(_shown, text) ?? _rollingDown;
        var animate = IsVisible && _shown.Length > 0;
        _shown = text;
        Render(text, animate);
    }

    private static bool? Decreased(string was, string next)
    {
        var a = new string(was.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        var b = new string(next.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        if (a.Length == 0 && b.Length == 0)
            return null;

        var order = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
        return order == 0 ? null : order > 0;
    }

    private void Render(string text, bool animate)
    {
        // Выравнивание по правому краю: лишние ячейки добавляются и убираются слева.
        while (_glyphs.Count > text.Length)
        {
            _cells.Children.RemoveAt(0);
            _glyphs.RemoveAt(0);
        }

        while (_glyphs.Count < text.Length)
        {
            _cells.Children.Insert(0, new Grid());
            _glyphs.Insert(0, null);
        }

        for (var i = 0; i < text.Length; i++)
        {
            var symbol = text[i].ToString();
            var old = _glyphs[i];
            if (old?.Text == symbol)
                continue;

            var cell = (Grid)_cells.Children[i];
            var glyph = new TextBlock { Text = symbol, RenderTransform = new TranslateTransform() };
            Typography.SetNumeralAlignment(glyph, FontNumeralAlignment.Tabular);
            TextOptions.SetTextHintingMode(glyph, TextHintingMode.Animated); // цифры катятся: без привязки к сетке
            _glyphs[i] = glyph;

            if (!animate)
                cell.Children.Clear();

            cell.Children.Add(glyph);

            if (!animate)
                continue;

            if (old != null)
                AnimateOut(cell, old);

            AnimateIn(glyph);
        }
    }

    private void AnimateOut(Grid cell, TextBlock glyph)
    {
        Motion.AnimateBlur(glyph, 0, BlurRadius, Motion.Ms(220), keep: true);

        ((TranslateTransform)glyph.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(_rollingDown ? Travel : -Travel, Motion.Ms(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            });

        var fade = new DoubleAnimation(0, Motion.Ms(200));
        fade.Completed += (_, _) => cell.Children.Remove(glyph);
        glyph.BeginAnimation(OpacityProperty, fade);
    }

    private void AnimateIn(TextBlock glyph)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        Motion.AnimateBlur(glyph, BlurRadius, 0, Motion.Ms(320), ease);

        ((TranslateTransform)glyph.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(_rollingDown ? -Travel : Travel, 0, Motion.Ms(380)) { EasingFunction = ease });

        glyph.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(260)));
    }
}
