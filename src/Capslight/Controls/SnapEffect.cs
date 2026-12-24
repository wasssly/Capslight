using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Controls;

public static class SnapEffect
{
    private const double SweepSeconds = 0.30;

    internal static void RemoveRow(FrameworkElement? row, Action remove)
    {
        if (Motion.Reduced || row == null || !row.IsVisible || row.ActualHeight <= 0)
        {
            remove();
            return;
        }

        row.IsHitTestVisible = false;
        row.ClipToBounds = true;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        Animate(row, UIElement.OpacityProperty, 1, 0, TimeSpan.Zero, Motion.Ms(115), ease);
        Animate(row, FrameworkElement.HeightProperty, row.ActualHeight, 0, Motion.Delay(40), Motion.Ms(160), ease);
        FinishAfter(Motion.Delay(200), remove);
    }

    public static void Play(FrameworkElement viewport, IReadOnlyList<UIElement> items, Action done)
    {
        if (items.Count == 0 || Motion.Reduced)
        {
            done();
            return;
        }

        if (Motion.ExplodeOnClear && viewport.Parent is Grid host && viewport.IsVisible
            && viewport.ActualWidth >= 1 && viewport.ActualHeight >= 1)
        {
            Explode(host, viewport, done);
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

        FinishAfter(TimeSpan.FromSeconds(finish + 0.05), done);
    }

    private static void Explode(Grid host, FrameworkElement viewport, Action done)
    {
        var layer = new Burst { ClipToBounds = true, IsHitTestVisible = false, Margin = viewport.Margin };
        Grid.SetRow(layer, Grid.GetRow(viewport));
        host.Children.Add(layer);

        var scale = new ScaleTransform(1, 1, viewport.ActualWidth / 2, viewport.ActualHeight / 2);
        viewport.RenderTransform = scale;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        Animate(scale, ScaleTransform.ScaleXProperty, 1, 0.78, TimeSpan.Zero, Motion.Ms(145), ease);
        Animate(scale, ScaleTransform.ScaleYProperty, 1, 0.64, TimeSpan.Zero, Motion.Ms(145), ease);
        Animate(viewport, UIElement.OpacityProperty, 1, 0, Motion.Delay(55), Motion.Ms(90), ease);
        layer.BeginAnimation(Burst.ProgressProperty, new DoubleAnimation(0, 1, Motion.Ms(470))
        {
            BeginTime = Motion.Delay(100)
        });
        FinishAfter(Motion.Delay(580), () =>
        {
            host.Children.Remove(layer);
            viewport.BeginAnimation(UIElement.OpacityProperty, null);
            viewport.ClearValue(UIElement.RenderTransformProperty);
            done();
        });
    }

    private sealed class Burst : FrameworkElement
    {
        internal static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
            "Progress", typeof(double), typeof(Burst), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        private readonly (Vector Direction, double Size, double Life)[] _particles = new (Vector, double, double)[76];

        public Burst()
        {
            var random = Random.Shared;
            for (var i = 0; i < _particles.Length; i++)
            {
                var angle = (i + random.NextDouble()) * Math.Tau / _particles.Length;
                var direction = new Vector(Math.Cos(angle), Math.Sin(angle)) * (0.32 + random.NextDouble() * 0.78);
                _particles[i] = (direction, 0.9 + random.NextDouble() * 2.2, 0.55 + random.NextDouble() * 0.45);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var progress = (double)GetValue(ProgressProperty);
            if (progress <= 0 || progress >= 1)
                return;

            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            var radius = Math.Min(ActualWidth, ActualHeight) * 0.45;
            var ink = Theme.Ink();
            foreach (var (direction, size, life) in _particles)
            {
                var t = progress / life;
                if (t >= 1)
                    continue;

                var distance = 1 - Math.Pow(1 - t, 3);
                var x = center.X * direction.X * distance;
                var y = center.Y * direction.Y * distance + radius * 0.28 * t * t;
                var r = size * (1 - t * t);
                dc.PushOpacity(1 - t * t);
                dc.DrawEllipse(ink, null, new Point(center.X + x, center.Y + y), r, r);
                dc.Pop();
            }
        }
    }

    // Таймер завершит очистку, даже если пользователь уже закрыл список.
    private static void FinishAfter(TimeSpan delay, Action done)
    {
        var timer = new DispatcherTimer { Interval = delay };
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
