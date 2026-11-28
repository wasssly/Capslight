using System.Windows;
using System.Windows.Controls;

namespace Capslight.Activities.TimeTools;

public partial class TimeToolExpandedView : UserControl
{
    public TimeToolExpandedView() => InitializeComponent();

    private TimeToolActivity? Activity => DataContext as TimeToolActivity;

    private void PlayPause_Click(object sender, RoutedEventArgs e) => Activity?.TogglePause();

    private void Skip_Click(object sender, RoutedEventArgs e) => Activity?.Skip();

    private void Reset_Click(object sender, RoutedEventArgs e) => Activity?.Reset();
}
