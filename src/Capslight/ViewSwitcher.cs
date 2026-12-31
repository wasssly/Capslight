using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight;

// Конечный размер содержимого не зависит от пружин корпуса, поэтому текст не перепрыгивает между строками.
internal sealed class ViewSwitcher
{
    private readonly Panel _host;
    private readonly HashSet<FrameworkElement> _views = new();
    private readonly HashSet<FrameworkElement> _calm = new();

    public ViewSwitcher(Panel host) => _host = host;

    public FrameworkElement? Current { get; private set; }

    /// <summary>Вид только проявляется и гаснет, без изменения масштаба текста.</summary>
    public void MarkCalm(FrameworkElement view) => _calm.Add(view);

    public void Show(FrameworkElement? next, Size size)
    {
        if (next != null)
        {
            Prepare(next);
            next.Width = size.Width;
            next.Height = size.Height;
        }

        if (Motion.Reduced)
        {
            Current = next;
            foreach (var item in _views)
            {
                var visible = item == next;
                if (!visible && item.Visibility == Visibility.Collapsed)
                    continue;
                if (item.HasAnimatedProperties)
                    item.BeginAnimation(UIElement.OpacityProperty, null);
                item.Opacity = visible ? 1 : 0;
                item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                item.IsHitTestVisible = visible;
                var scale = (ScaleTransform)item.RenderTransform;
                if (scale.HasAnimatedProperties)
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
                scale.ScaleX = scale.ScaleY = 1;
            }
            return;
        }

        if (ReferenceEquals(next, Current))
            return;

        foreach (var view in _views)
        {
            if (view == Current && view.Visibility == Visibility.Visible)
                FadeOut(view);
        }

        Current = next;

        if (next != null)
            FadeIn(next);
    }

    /// <summary>Убрать вид совсем (модуль выключили).</summary>
    public void ForgetContext(object context)
    {
        foreach (var view in _views.Where(v => ReferenceEquals(v.DataContext, context)).ToArray())
            Forget(view);
    }

    public void Forget(FrameworkElement? view)
    {
        if (view == null || !_views.Remove(view))
            return;

        if (ReferenceEquals(Current, view))
            Current = null;

        _calm.Remove(view);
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
        var opacity = fresh ? 0 : view.Opacity;
        view.BeginAnimation(UIElement.OpacityProperty, null);
        view.Opacity = opacity;
        view.Visibility = Visibility.Visible;
        view.IsHitTestVisible = true;

        if (_calm.Contains(view))
        {
            view.Effect = null;
            var still = (ScaleTransform)view.RenderTransform;
            still.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            still.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            still.ScaleX = still.ScaleY = 1;
            view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(180)) { BeginTime = Motion.Delay(fresh ? 60 : 0) });
            return;
        }

        // Новый вид выходит чуть позже и с едва заметным «выскоком», как содержимое острова на iPhone.
        var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var delay = Motion.Delay(fresh ? 85 : 0);

        var grow = new DoubleAnimation(1, Motion.Ms(440)) { BeginTime = delay, EasingFunction = pop };
        if (fresh)
            grow.From = 0.88;

        var scale = (ScaleTransform)view.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);

        view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(240)) { BeginTime = delay });
    }
}
