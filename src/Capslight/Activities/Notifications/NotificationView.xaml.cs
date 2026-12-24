using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight.Activities.Notifications;

public partial class NotificationView : UserControl
{
    public NotificationView() => InitializeComponent();

    internal void Reveal(string icon)
    {
        if (Motion.Reduced)
            return;
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        if (icon == "Headphones" || icon == "BatteryAlert")
        {
            var rotate = new RotateTransform();
            Glyph.RenderTransform = rotate;
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-18, 0, Motion.Ms(390))
                { EasingFunction = ease });
        }
        else
        {
            var lift = new TranslateTransform();
            Glyph.RenderTransform = lift;
            lift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(icon == "BatteryCharging" ? 9 : -4, 0, Motion.Ms(360)) { EasingFunction = ease });
        }
    }
}
