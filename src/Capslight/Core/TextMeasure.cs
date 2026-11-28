using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Capslight.Core;

/// <summary>Ширина текста тем же шрифтом, что в острове: по ней остров подгоняет размер под строку.</summary>
public static class TextMeasure
{
    public static double Width(string? text, double fontSize, bool bold = false)
        => Width(text, fontSize, bold ? FontWeights.Bold : FontWeights.Normal);

    public static double Width(string? text, double fontSize, FontWeight weight)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        var family = Application.Current?.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            Brushes.White,
            PixelsPerDip());

        return formatted.Width;
    }

    // При масштабе 125-150% ширина строки иначе расходится с отрисовкой.
    private static double PixelsPerDip()
    {
        try
        {
            var window = Application.Current?.MainWindow;
            if (window != null)
                return VisualTreeHelper.GetDpi(window).PixelsPerDip;
        }
        catch
        {
            // окно ещё не создано: берём 1.0
        }

        return 1.0;
    }
}
