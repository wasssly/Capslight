using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Мелкие помощники для анимаций: длительность и размытие, которое само убирается после показа.</summary>
internal static class Motion
{
    private static AppSettings? _settings;

    /// <summary>Подключает настройки: от них зависит режим «Снизить движение».</summary>
    public static void Bind(AppSettings settings) => _settings = settings;

    /// <summary>Режим «Снизить движение»: остров меняет состояние сразу, без пружин, размытия и перелётов.</summary>
    public static bool Reduced => _settings?.ReduceMotion == true;

    /// <summary>Длительность анимации; в режиме «Снизить движение» нулевая, и значение применяется сразу.</summary>
    public static Duration Ms(double milliseconds) =>
        Reduced ? new Duration(TimeSpan.Zero) : new Duration(TimeSpan.FromMilliseconds(milliseconds));

    /// <summary>Задержка перед анимацией; без движения её нет.</summary>
    public static TimeSpan Delay(double milliseconds) =>
        Reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>
    /// Плавно меняет радиус размытия элемента. После завершения эффект снимается (keep = false),
    /// чтобы в покое текст рисовался чётко и ничего не считалось зря.
    /// </summary>
    public static void AnimateBlur(
        UIElement element, double from, double to, Duration duration,
        IEasingFunction? ease = null, bool keep = false, TimeSpan? delay = null)
    {
        if (Reduced)
        {
            element.Effect = null;
            return;
        }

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
