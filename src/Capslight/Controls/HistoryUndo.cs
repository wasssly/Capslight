using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Controls;

internal sealed class HistoryUndo : Button
{
    private readonly FrameworkElement _label;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Stack<Action> _steps = new();
    private readonly TextBlock _caption = new() { FontSize = 12 };
    private readonly TextBlock _count = new() { FontSize = 11, FontWeight = FontWeights.Bold };
    private readonly ScaleTransform _remaining = new();

    internal HistoryUndo(FrameworkElement label)
    {
        _label = label;
        Style = (Style)Application.Current.FindResource("ChipButton");
        Height = 26;
        Padding = new Thickness(10, 0, 5, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var labelPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labelPanel.Children.Add(_caption);
        var track = new Grid { Height = 2, Margin = new Thickness(0, 2, 0, 0) };
        track.Children.Add(new Border { Background = Theme.Ink(0x33), CornerRadius = new CornerRadius(1) });
        track.Children.Add(new Border
        {
            Background = Theme.Ink(0xCC), CornerRadius = new CornerRadius(1), RenderTransform = _remaining
        });
        labelPanel.Children.Add(track);
        content.Children.Add(labelPanel);
        content.Children.Add(new Border
        {
            Background = Theme.Ink(0x30), CornerRadius = new CornerRadius(9),
            MinWidth = 18, Height = 18, Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(7, 0, 0, 0), Child = _count
        });
        _count.HorizontalAlignment = HorizontalAlignment.Center;
        _count.VerticalAlignment = VerticalAlignment.Center;
        Content = content;
        Visibility = Visibility.Collapsed;
        _timer.Tick += (_, _) => Dismiss();
        IsEnabledChanged += (_, _) => RestartTimer();
        Click += (_, _) =>
        {
            if (!_steps.TryPop(out var restore))
                return;
            restore();
            if (_steps.Count == 0)
                Dismiss();
            else
                RestartTimer();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _steps.Count > 0)
                Dismiss();
        };
    }

    internal void Offer(Action restore)
    {
        if (!_label.IsLoaded)
            return;

        _steps.Push(restore);
        _label.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        RestartTimer();
    }

    internal void UpdateLanguage()
    {
        _caption.Text = Loc.T("tools.undo");
        _count.Text = _steps.Count.ToString(Loc.Culture);
        System.Windows.Automation.AutomationProperties.SetName(this, Loc.T("history.undoCount", _steps.Count));
    }

    private void RestartTimer()
    {
        _timer.Stop();
        _remaining.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        if (_steps.Count == 0)
            return;

        UpdateLanguage();
        if (!IsEnabled)
            return;

        // Индикатор отсчитывает реальное время независимо от скорости анимаций острова.
        var progress = new DoubleAnimationUsingKeyFrames { Duration = _timer.Interval };
        if (Motion.Reduced)
        {
            var seconds = (int)_timer.Interval.TotalSeconds;
            for (var i = 1; i <= seconds; i++)
                progress.KeyFrames.Add(new DiscreteDoubleKeyFrame(1 - (double)i / seconds, TimeSpan.FromSeconds(i)));
        }
        else
            progress.KeyFrames.Add(new LinearDoubleKeyFrame(0, _timer.Interval));

        _remaining.BeginAnimation(ScaleTransform.ScaleXProperty, progress);
        _timer.Start();
    }

    internal void Dismiss()
    {
        _timer.Stop();
        _remaining.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _steps.Clear();
        Visibility = Visibility.Collapsed;
        _label.Visibility = Visibility.Visible;
    }
}
