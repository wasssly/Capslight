using System.Windows;

namespace Capslight.Controls;

internal static class LayoutHelper
{
    /// <summary>
    /// Контролы, которые рисуют сами, берут ровно отданный размер: если вернуть больше Width/Height,
    /// WPF включает обрезку по раскладке и срезает края иконок и колец.
    /// </summary>
    public static Size Fit(Size available, double intrinsicWidth, double intrinsicHeight)
        => new(
            double.IsInfinity(available.Width) || double.IsNaN(available.Width) ? intrinsicWidth : available.Width,
            double.IsInfinity(available.Height) || double.IsNaN(available.Height) ? intrinsicHeight : available.Height);
}
