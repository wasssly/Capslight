using System.Windows;
using System.Windows.Controls;
using Capslight.Core;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel
{
    private FrameworkElement BuildAlarms()
    {
        var host = new StackPanel();

        var hour = new TextBlock { Text = $"{_alarmHour:00}", Width = 26, TextAlignment = TextAlignment.Center, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Ink(), VerticalAlignment = VerticalAlignment.Center };
        var minute = new TextBlock { Text = $"{_alarmMinute:00}", Width = 26, TextAlignment = TextAlignment.Center, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Ink(), VerticalAlignment = VerticalAlignment.Center };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Chip("−", null, () => { _alarmHour = (_alarmHour + 23) % 24; hour.Text = $"{_alarmHour:00}"; }));
        row.Children.Add(hour);
        row.Children.Add(Chip("+", null, () => { _alarmHour = (_alarmHour + 1) % 24; hour.Text = $"{_alarmHour:00}"; }));
        row.Children.Add(new TextBlock { Text = ":", Foreground = Dim, FontSize = 15, Margin = new Thickness(6, 0, 6, 2), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Chip("−", null, () => { _alarmMinute = (_alarmMinute + 55) % 60; minute.Text = $"{_alarmMinute:00}"; }));
        row.Children.Add(minute);
        row.Children.Add(Chip("+", null, () => { _alarmMinute = (_alarmMinute + 5) % 60; minute.Text = $"{_alarmMinute:00}"; }));

        var add = Chip(Loc.T("tools.addAlarm"), "Alarm", AddAlarm);
        add.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(add);
        host.Children.Add(row);

        var list = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        string[] alarms;
        lock (_settings.Alarms)
            alarms = _settings.Alarms.ToArray();

        if (alarms.Length == 0)
        {
            list.Children.Add(new TextBlock { Text = Loc.T("tools.noAlarms"), Foreground = Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        }

        foreach (var alarm in alarms)
        {
            var time = alarm;
            var chip = Chip($"{time}  ✕", null, () => RemoveAlarm(time));
            chip.ToolTip = Loc.T("tools.removeAlarm");
            list.Children.Add(chip);
        }

        host.Children.Add(list);
        return host;
    }

    private void AddAlarm()
    {
        var time = $"{_alarmHour:00}:{_alarmMinute:00}";
        lock (_settings.Alarms)
        {
            if (!_settings.Alarms.Contains(time))
            {
                _settings.Alarms.Add(time);
                _settings.Alarms.Sort(StringComparer.Ordinal);
            }
        }

        _settings.Save();
        ShowTab(3);
    }

    private void RemoveAlarm(string time)
    {
        lock (_settings.Alarms)
            _settings.Alarms.Remove(time);

        _settings.Save();
        ShowTab(3);
    }
}
