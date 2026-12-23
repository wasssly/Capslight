using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight;

/// <summary>
/// Держит в одной панели все виды острова сразу, каждый в своём конечном размере, а видимым делает один:
/// старый уезжает в размытие и сжимается, новый выезжает из размытия. Саму форму острова рисует рамка с обрезкой,
/// поэтому текст внутри не пересчитывается на каждом кадре анимации размера.
/// </summary>
internal sealed class ViewSwitcher
{
    private readonly Panel _host;
    private readonly HashSet<FrameworkElement> _views = new();
    private readonly HashSet<FrameworkElement> _calm = new();

    public ViewSwitcher(Panel host) => _host = host;

    public FrameworkElement? Current { get; private set; }

    /// <summary>Спокойный вид (настройки): только проявляется и гаснет, без масштаба и размытия.</summary>
    public void MarkCalm(FrameworkElement view) => _calm.Add(view);

    public void Show(FrameworkElement? next, Size size)
    {
        if (next != null)
        {
            Prepare(next);
            next.Width = size.Width;
            next.Height = size.Height;
        }

        if (ReferenceEquals(next, Current))
            return;

        foreach (var view in _views)
        {
            if (!ReferenceEquals(view, next) && view.Visibility == Visibility.Visible)
                FadeOut(view);
        }

        Current = next;

        if (next != null)
            FadeIn(next);
    }

    /// <summary>Убрать вид совсем (модуль выключили).</summary>
    public void Forget(FrameworkElement? view)
    {
        if (view == null || !_views.Remove(view))
            return;

        if (ReferenceEquals(Current, view))
            Current = null;

        _host.Children.Remove(view);
    }

    private void Prepare(FrameworkElement view)
    {
        if (!_views.Add(view))
            return;

        view.HorizontalAlignment = HorizontalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Top;
        view.RenderTransformOrigin = new Point(0.5, 0.5);
        view.RenderTransform = new ScaleTransform(1, 1);
        view.Visibility = Visibility.Collapsed;
        view.Opacity = 0;
        _host.Children.Add(view);
    }

    private void FadeOut(FrameworkElement view)
    {
        view.IsHitTestVisible = false;

        if (_calm.Contains(view))
        {
            FadeOutCalm(view);
            return;
        }

        var shrink = new DoubleAnimation(0.92, Motion.Ms(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        var scale = (ScaleTransform)view.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);

        var fade = new DoubleAnimation(0, Motion.Ms(120));
        fade.Completed += (_, _) =>
        {
            if (ReferenceEquals(Current, view))
                return; // его уже вернули на экран

            view.Visibility = Visibility.Collapsed;
            view.Effect = null;
        };
        view.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void FadeOutCalm(FrameworkElement view)
    {
        var fade = new DoubleAnimation(0, Motion.Ms(120));
        fade.Completed += (_, _) =>
        {
            if (ReferenceEquals(Current, view))
                return;

            view.Visibility = Visibility.Collapsed;
        };
        view.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void FadeIn(FrameworkElement view)
    {
        var fresh = view.Visibility != Visibility.Visible || view.Opacity < 0.05;
        view.Visibility = Visibility.Visible;
        view.IsHitTestVisible = true;

        // Настройки не двигаются и не мылятся: форму показа задаёт сам остров, а страницы лишь проявляются.
        if (_calm.Contains(view))
        {
            view.Effect = null;
            var still = (ScaleTransform)view.RenderTransform;
            still.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            still.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            still.ScaleX = still.ScaleY = 1;
            view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(180)) { BeginTime = Motion.Delay(60) });
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // Новый вид выходит чуть позже и с едва заметным «выскоком», как содержимое острова на iPhone.
        var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var delay = Motion.Delay(85);

        var grow = new DoubleAnimation(1, Motion.Ms(440)) { BeginTime = delay, EasingFunction = pop };
        if (fresh)
            grow.From = 0.88;

        var scale = (ScaleTransform)view.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);

        view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(240)) { BeginTime = delay });
    }
}
