using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight.Activities.Volume;

public partial class VolumeView : UserControl
{
    public VolumeView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || Motion.Reduced)
                return;
            var scale = new ScaleTransform();
            Speaker.RenderTransform = scale;
            var pop = new DoubleAnimation(0.65, 1, Motion.Ms(300)) { EasingFunction = new BackEase() };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        };
    }
}
