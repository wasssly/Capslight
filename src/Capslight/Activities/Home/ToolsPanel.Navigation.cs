using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel
{
    private void ShowTab(int index)
    {
        _leave?.Invoke();
        _leave = null;

        _tab = index;
        _tick = null;
        _windowsSignature = null;

        var height = index switch
        {
            0 => QuickHeight,
            1 => SystemHeight,
            2 => WindowsHeight,
            4 => NotificationsHeight,
            5 => MixerHeight,
            6 => NotesHeight,
            _ => PanelHeight
        };
        if (height != CurrentHeight)
        {
            CurrentHeight = height;
            Height = height;
            HeightChanged?.Invoke();
        }

        for (var i = 0; i < _tabs.Count; i++)
            _tabs[i].Foreground = i == index ? Theme.Ink() : Theme.Ink(0xCC);

        MoveThumb(animate: true);

        _page.Children.Clear();
        _page.Children.Add(index switch
        {
            0 => BuildQuick(),
            1 => BuildSystem(),
            2 => BuildWindows(),
            3 => BuildAlarms(),
            4 => BuildNotifications(),
            5 => BuildMixer(),
            _ => BuildNotes()
        });

        _tick?.Invoke();
    }

    private void MoveThumb(bool animate)
    {
        if (_strip.ActualWidth <= 0)
            return;

        _thumb.Width = _strip.ActualWidth / _tabs.Count;
        var x = _thumb.Width * _tab;
        var from = _thumbMove.X;
        _thumbMove.BeginAnimation(TranslateTransform.XProperty, null);
        _thumbMove.X = x;
        if (animate && !Motion.Reduced && Math.Abs(from - x) > 0.1)
            _thumbMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, x, Motion.Ms(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
    }
}
