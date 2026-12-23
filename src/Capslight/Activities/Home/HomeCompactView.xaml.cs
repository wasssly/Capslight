using System.Windows.Controls;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Activities.Home;

public partial class HomeCompactView : UserControl, IFaceRoom
{
    private bool _room;

    public HomeCompactView() => InitializeComponent();

    /// <summary>Лицо талисмана стоит справа: время плавно уезжает влево.</summary>
    public void SetFaceRoom(bool on)
    {
        if (on == _room)
            return;

        _room = on;
        var slide = new DoubleAnimation(on ? -22 : 0, Motion.Ms(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Shift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, slide);
    }
}
