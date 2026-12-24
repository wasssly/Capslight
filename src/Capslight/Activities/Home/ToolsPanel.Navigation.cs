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
        _windowsSignature = string.Empty;

        var height = index switch
        {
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
            _tabs[i].Foreground = i == index ? Theme.Ink() : TabIdle;

        MoveThumb(animate: true);
        RevealTab(index);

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

    // Ширина вкладок по подписям; полоса между стрелками, и если подписи в неё не помещаются, она листается.
    private void LayoutTabs(double available)
    {
        if (available <= 0 || _tabs.Count == 0)
            return;

        _tabLeft = new double[_tabs.Count];
        _tabWidth = new double[_tabs.Count];
        var x = 2.0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var text = _tabs[i].Content as string;
            var textWidth = Math.Ceiling(TextMeasure.Width(text, 12, FontWeights.SemiBold));
            _tabWidth[i] = Math.Max(SegmentMinWidth, textWidth + SegmentPadding);
            _tabLeft[i] = x;
            _tabs[i].Width = _tabWidth[i];
            x += _tabWidth[i];
        }

        var total = x + 2;
        _tabTrack.Width = total;

        _tabViewport.Width = Math.Max(0, Math.Min(total, available - 2 * (TabArrowSize + TabArrowGap)));

        MoveThumb(animate: false);
        ScrollTabs(_tabOffset, animate: false);
        RevealTab(_tab, animate: false);
    }

    private double TabOverflow => double.IsNaN(_tabTrack.Width) || double.IsNaN(_tabViewport.Width)
        ? 0
        : Math.Max(0, _tabTrack.Width - _tabViewport.Width);

    private void MoveThumb(bool animate)
    {
        if (_tab >= _tabLeft.Length)
            return;

        var x = _tabLeft[_tab];
        var width = _tabWidth[_tab];
        if (!animate || Motion.Reduced)
        {
            _thumbMove.BeginAnimation(TranslateTransform.XProperty, null);
            _thumb.BeginAnimation(WidthProperty, null);
            _thumbMove.X = x;
            _thumb.Width = width;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _thumbMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Motion.Ms(260)) { EasingFunction = ease });
        _thumb.BeginAnimation(WidthProperty, new DoubleAnimation(width, Motion.Ms(260)) { EasingFunction = ease });
    }

    private void ScrollTabs(double offset, bool animate = true)
    {
        _tabOffset = Math.Clamp(offset, 0, TabOverflow);
        _tabBack.Opacity = _tabOffset <= 0.5 ? 0.3 : 1;
        _tabForward.Opacity = _tabOffset >= TabOverflow - 0.5 ? 0.3 : 1;

        if (!animate || Motion.Reduced)
        {
            _trackMove.BeginAnimation(TranslateTransform.XProperty, null);
            _trackMove.X = -_tabOffset;
            return;
        }

        _trackMove.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-_tabOffset, Motion.Ms(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // Стрелка показывает следующую вкладку, которая обрезана или не видна, целиком у края полосы.
    private void StepTabs(int direction)
    {
        var view = _tabViewport.Width;
        if (direction > 0)
        {
            for (var i = 0; i < _tabLeft.Length; i++)
            {
                var right = _tabLeft[i] + _tabWidth[i] + 2;
                if (right > _tabOffset + view + 0.5)
                {
                    ScrollTabs(right - view);
                    return;
                }
            }
        }
        else
        {
            for (var i = _tabLeft.Length - 1; i >= 0; i--)
            {
                var left = _tabLeft[i] - 2;
                if (left < _tabOffset - 0.5)
                {
                    ScrollTabs(left);
                    return;
                }
            }
        }
    }

    private void RevealTab(int index, bool animate = true)
    {
        if (index >= _tabLeft.Length)
            return;

        var left = _tabLeft[index] - 2;
        var right = _tabLeft[index] + _tabWidth[index] + 2;
        if (left < _tabOffset)
            ScrollTabs(left, animate);
        else if (right > _tabOffset + _tabViewport.Width)
            ScrollTabs(right - _tabViewport.Width, animate);
    }
}
