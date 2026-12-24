using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel
{
    // Система: шесть карточек 3 на 2. В каждой значок с подписью, крупное значение и полоска заполнения.
    private FrameworkElement BuildSystem()
    {
        var grid = new Grid { Margin = new Thickness(-4, 0, -4, 0) };
        for (var i = 0; i < 3; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition());

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var icons = new[] { "Cpu", "Memory", "Drive", "Network", "Headphones", "Headphones" };
        var cells = new List<Action<string, string, double>>();
        for (var i = 0; i < 6; i++)
        {
            var cell = StatCard(icons[i], out var set);
            cell.Margin = new Thickness(4, 0, 4, i < 3 ? StatGap : 0);
            Grid.SetRow(cell, i / 3);
            Grid.SetColumn(cell, i % 3);
            grid.Children.Add(cell);
            cells.Add(set);
        }

        _tick = () =>
        {
            _stats.Update();
            _ = BluetoothBattery.RefreshAsync();

            cells[0](Loc.T("tools.cpu"), $"{_stats.Cpu:0}%", _stats.Cpu);
            cells[1](Loc.T("tools.ram"), $"{_stats.Memory:0}%", _stats.Memory);
            cells[2]($"{Loc.T("tools.disk")} {_stats.DiskLabel}", $"{_stats.Disk:0}%", _stats.Disk);

            var speed = _stats.NetDownKb >= 1024 ? $"{_stats.NetDownKb / 1024:0.0} {Loc.T("tools.mbs")}" : $"{_stats.NetDownKb:0} {Loc.T("tools.kbs")}";
            cells[3]($"{Loc.T("tools.net")} ↓", speed, Math.Min(100, _stats.NetDownKb / 10240 * 100));

            var devices = BluetoothBattery.Cached;
            for (var i = 0; i < 2; i++)
            {
                if (i < devices.Count)
                    cells[4 + i](Shorten(devices[i].Name), $"{devices[i].Percent}%", devices[i].Percent);
                else
                    cells[4 + i](i == 0 && devices.Count == 0 ? Loc.T("tools.noBt") : string.Empty, string.Empty, 0);
            }
        };

        return grid;
    }

    private static string Shorten(string name) => name.Length <= 16 ? name : name[..15] + "…";

    private static FrameworkElement StatCard(string icon, out Action<string, string, double> set)
    {
        var glyph = new IconView { Icon = icon, Width = 14, Height = 14, Fill = Theme.Ink(0x99), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Theme.Ink(0x99),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        var value = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink(),
            Margin = new Thickness(0, 3, 0, 0),
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
        };

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(glyph);
        head.Children.Add(label);

        var track = new Grid { Height = 4, Margin = new Thickness(0, 6, 0, 0) };
        var fill = new ColumnDefinition { Width = new GridLength(0.01, GridUnitType.Star) };
        var rest = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
        track.ColumnDefinitions.Add(fill);
        track.ColumnDefinitions.Add(rest);
        var back = new Border { CornerRadius = new CornerRadius(2), Background = Theme.Ink(0x33) };
        Grid.SetColumnSpan(back, 2);
        track.Children.Add(back);
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Theme.Ink(0xE6) });

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(head);
        body.Children.Add(value);
        body.Children.Add(track);

        var card = new Border
        {
            Height = StatCardHeight,
            CornerRadius = new CornerRadius(14),
            Background = Theme.Ink(0x14),
            Padding = new Thickness(12, 0, 12, 0),
            Child = body
        };

        set = (title, text, percent) =>
        {
            label.Text = title;
            value.Text = text;
            glyph.Visibility = title.Length == 0 ? Visibility.Hidden : Visibility.Visible;
            track.Visibility = text.Length == 0 ? Visibility.Hidden : Visibility.Visible;
            percent = Math.Clamp(percent, 0, 100);
            fill.Width = new GridLength(Math.Max(percent, 0.01), GridUnitType.Star);
            rest.Width = new GridLength(Math.Max(100 - percent, 0.01), GridUnitType.Star);
        };

        return card;
    }

    // Окна: «Рабочий стол» сверху, ниже вертикальный список (четыре строки видны, остальные прокручиваются колесом).
    // Строка целиком переключает на окно, крестик справа закрывает его (правый клик по строке тоже).
    private FrameworkElement BuildWindows()
    {
        var host = new StackPanel();

        var desktop = Chip(Loc.T("tools.showDesktop"), "Monitor", WindowList.ShowDesktop);
        desktop.HorizontalAlignment = HorizontalAlignment.Right;
        desktop.Height = 28;
        var header = new Grid { Margin = new Thickness(8, 0, 0, 6) };
        var caption = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Dim };
        header.Children.Add(caption);
        header.Children.Add(desktop);
        host.Children.Add(header);

        var list = new StackPanel();
        host.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = WindowRows * WindowRowHeight,
            Content = list
        });

        _tick = () =>
        {
            var windows = WindowList.Enumerate(12);
            var signature = string.Join("|", windows.Select(w => w.Handle + w.Title));
            if (signature == _windowsSignature)
                return;

            _windowsSignature = signature;
            caption.Text = $"{Loc.T("tools.windows")} · {windows.Count}";
            list.Children.Clear();

            if (windows.Count == 0)
            {
                list.Children.Add(new TextBlock
                {
                    Text = Loc.T("tools.noWindows"),
                    Foreground = Dim,
                    FontSize = 12,
                    Margin = new Thickness(2, 8, 0, 0)
                });
                return;
            }

            foreach (var window in windows)
                list.Children.Add(WindowRow(window));
        };

        return host;
    }

    private static FrameworkElement WindowRow(OpenWindow window)
    {
        var row = new Grid { Height = WindowRowHeight, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ToolTip = window.Title + "\n" + Loc.T("tools.windowHint");

        var hover = new Border
        {
            CornerRadius = new CornerRadius(12), Background = Theme.Ink(0x14), Margin = new Thickness(0, 2, 0, 2),
            IsHitTestVisible = false
        };
        Grid.SetColumnSpan(hover, 3);
        row.Children.Add(hover);

        var icon = window.Icon != null
            ? (FrameworkElement)new Image { Source = window.Icon, Width = 24, Height = 24, Margin = new Thickness(10, 0, 10, 0) }
            : new IconView { Icon = "Monitor", Width = 24, Height = 24, Margin = new Thickness(10, 0, 10, 0) };
        row.Children.Add(icon);

        var title = new TextBlock
        {
            Text = window.Title,
            FontSize = 13,
            Foreground = Theme.Ink(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        labels.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(window.ProcessName) &&
            !window.ProcessName.Equals(window.Title, StringComparison.OrdinalIgnoreCase))
            labels.Children.Add(new TextBlock
            {
                Text = window.ProcessName, FontSize = 11, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis
            });
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);

        var close = new Button
        {
            Style = Application.Current?.TryFindResource("RoundButton") as Style,
            Width = 28,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = Loc.T("tools.closeWindow"),
            Content = new IconView { Icon = "Close", Width = 12, Height = 12, Opacity = 0.6 }
        };
        close.Click += (_, e) =>
        {
            WindowList.Close(window.Handle);
            e.Handled = true;
        };
        Grid.SetColumn(close, 2);
        row.Children.Add(close);

        row.MouseEnter += (_, _) => hover.Background = Theme.Ink(0x2A);
        row.MouseLeave += (_, _) => hover.Background = Theme.Ink(0x14);
        row.MouseLeftButtonUp += (_, _) => AppActivator.Bring(window.Handle);
        row.MouseRightButtonUp += (_, e) =>
        {
            WindowList.Close(window.Handle);
            e.Handled = true;
        };
        return row;
    }
}
