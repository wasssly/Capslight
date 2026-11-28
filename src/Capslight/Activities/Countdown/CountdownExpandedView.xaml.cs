using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Capslight.Activities.Countdown;

public partial class CountdownExpandedView : UserControl
{
    public CountdownExpandedView()
    {
        InitializeComponent();

        // Только числа: единица уже видна в «25:00», а короткие плашки не обрезают подпись.
        Preset5.Content = "5";
        Preset10.Content = "10";
        Preset15.Content = "15";
        Preset25.Content = "25";
        Preset45.Content = "45";

        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is INotifyPropertyChanged old)
                old.PropertyChanged -= OnActivityChanged;

            if (args.NewValue is INotifyPropertyChanged current)
                current.PropertyChanged += OnActivityChanged;

            PaintUnits();
        };
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CountdownActivity.IsMinutesUnit) or nameof(CountdownActivity.IsSecondsUnit))
            PaintUnits();
    }

    private void PaintUnits()
    {
        var seconds = Activity?.IsSecondsUnit == true;
        Paint(UnitMin, !seconds);
        Paint(UnitSec, seconds);
    }

    private static void Paint(Button button, bool selected)
    {
        button.Background = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        button.Foreground = selected ? Brushes.Black : Brushes.White;
    }

    private CountdownActivity? Activity => DataContext as CountdownActivity;

    private void UnitMin_Click(object sender, RoutedEventArgs e) => Activity?.SetUnit(seconds: false);

    private void UnitSec_Click(object sender, RoutedEventArgs e) => Activity?.SetUnit(seconds: true);

    private void Minus_Click(object sender, RoutedEventArgs e) => Activity?.Adjust(-1);

    private void Plus_Click(object sender, RoutedEventArgs e) => Activity?.Adjust(1);

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var minutes))
            Activity?.SetMinutes(minutes);
    }

    private void Start_Click(object sender, RoutedEventArgs e) => Activity?.StartFromSetting();

    private void PlayPause_Click(object sender, RoutedEventArgs e) => Activity?.TogglePause();

    private void Snooze_Click(object sender, RoutedEventArgs e) => Activity?.Snooze(5);

    private void Stop_Click(object sender, RoutedEventArgs e) => Activity?.Cancel();
}
