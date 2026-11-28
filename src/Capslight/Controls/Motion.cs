using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Capslight.Controls;

/// <summary>Мелкие помощники для анимаций: длительность и размытие, которое само убирается после показа.</summary>
internal static class Motion
{
    public static Duration Ms(double milliseconds) => new(TimeSpan.FromMilliseconds(milliseconds));

    /// <summary>
    /// Плавно меняет радиус размытия элемента. После завершения эффект снимается (keep = false),
    /// чтобы в покое текст рисовался чётко и ничего не считалось зря.
    /// </summary>
    public static void AnimateBlur(
        UIElement element, double from, double to, Duration duration,
        IEasingFunction? ease = null, bool keep = false, TimeSpan? delay = null)
    {
        var blur = new BlurEffect { Radius = from };
        element.Effect = blur;

        var animation = new DoubleAnimation(from, to, duration) { EasingFunction = ease };
        if (delay is { } wait)
            animation.BeginTime = wait;

        animation.Completed += (_, _) =>
        {
            if (!keep && ReferenceEquals(element.Effect, blur))
                element.Effect = null;
        };

        blur.BeginAnimation(BlurEffect.RadiusProperty, animation);
    }
}
