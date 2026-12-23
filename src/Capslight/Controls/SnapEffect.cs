using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Capslight.Controls;

/// <summary>
/// «Щелчок Таноса» для очистки списков: строки по очереди рассыпаются, разлетаясь вверх и вправо с размытием,
/// и только потом данные удаляются. При включённом «Снизить движение» данные удаляются сразу.
/// </summary>
public static class SnapEffect
{
    private const double SweepSeconds = 0.30;

    /// <summary>Рассыпать строки и вызвать done, когда последняя исчезла. Пустой список: done сразу.</summary>
    public static void Play(IReadOnlyList<UIElement> items, Action done)
    {
        if (items.Count == 0 || Motion.Reduced)
        {
            done();
            return;
        }

        var random = new Random();
        var finish = 0.0;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];

            // Волна идёт сверху вниз, у каждой строки небольшой случайный разброс, чтобы пыль не двигалась строем.
            var delay = SweepSeconds * i / Math.Max(1, items.Count) + random.NextDouble() * 0.12;
            var length = 0.55 + random.NextDouble() * 0.2;
            finish = Math.Max(finish, delay + length);

            var move = new TranslateTransform();
            var turn = new RotateTransform(0, item.RenderSize.Width * 0.5, item.RenderSize.Height * 0.5);
            var blur = new BlurEffect { Radius = 0 };
            item.RenderTransform = new TransformGroup { Children = { turn, move } };
            item.Effect = blur;

            var begin = TimeSpan.FromSeconds(delay);
            var duration = Motion.Ms(length * 1000);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            Animate(item, UIElement.OpacityProperty, 1, 0, begin, duration, ease);
            Animate(move, TranslateTransform.XProperty, 0, 36 + random.NextDouble() * 34, begin, duration, ease);
            Animate(move, TranslateTransform.YProperty, 0, -(8 + random.NextDouble() * 22), begin, duration, ease);
            Animate(turn, RotateTransform.AngleProperty, 0, (random.NextDouble() - 0.5) * 14, begin, duration, ease);
            Animate(blur, BlurEffect.RadiusProperty, 0, 9, begin, duration, ease);
        }

        // Данные удаляются таймером, а не событием анимации: если вид закроется раньше, список всё равно очистится.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(finish + 0.05) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            done();
        };
        timer.Start();
    }

    private static void Animate(
        IAnimatable target, DependencyProperty property, double from, double to,
        TimeSpan begin, Duration duration, IEasingFunction ease)
    {
        target.BeginAnimation(property, new DoubleAnimation(from, to, duration)
        {
            BeginTime = begin,
            EasingFunction = ease,
            FillBehavior = FillBehavior.HoldEnd
        });
    }
}
