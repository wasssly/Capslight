using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Activities.Clipboard;
using Capslight.Activities.Music;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    private void Changed(Action apply)
    {
        apply();
        _settings.Save();
        _applied();
    }

    private static void Gap(StackPanel page) => page.Children.Add(new Border { Height = 12 });

    private static void Section(StackPanel page, string title)
    {
        page.Children.Add(new TextBlock
        {
            Text = title.ToUpper(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = SectionBrush,
            Margin = new Thickness(10, 14, 0, 6)
        });
    }

    private static Border Card(params UIElement?[] rows)
    {
        var stack = new StackPanel();
        var first = true;

        foreach (var row in rows)
        {
            if (row == null)
                continue;

            if (!first)
                stack.Children.Add(new Border { Height = 1, Background = LineBrush, Margin = new Thickness(16, 0, 0, 0) });

            stack.Children.Add(row);
            first = false;
        }

        return new Border { CornerRadius = new CornerRadius(14), Background = CardBrush, Child = stack };
    }

    private UIElement ToggleRow(string title, bool value, Action<bool> set, bool refresh = false)
    {
        // Длинное название переносится на вторую строку, а не обрезается; строка при этом растёт по высоте.
        var grid = new Grid { MinHeight = 46, Margin = new Thickness(16, 0, 14, 0) };
        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 56, 8)
        });

        var toggle = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        toggle.Initialize(value);
        toggle.Toggled += on =>
        {
            Changed(() => set(on));

            // Переключатель, от которого зависят остальные строки страницы: пересобираем её после клика.
            if (refresh)
                Dispatcher.InvokeAsync(RefillTop);
        };
        grid.Children.Add(toggle);

        // Клик по любому месту строки переключает так же, как клик по самому переключателю.
        var row = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            toggle.Flip();
        };
        return row;
    }

    // Строка-переход на страницу. hint: пояснение мелким шрифтом под названием, чтобы было видно, что внутри.
    private UIElement NavRow(string title, string? detail, string pageId, string? hint = null)
    {
        var grid = new Grid { Height = hint == null ? 46 : 54, Margin = new Thickness(16, 0, 12, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (hint == null)
        {
            grid.Children.Add(label);
        }
        else
        {
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(label);
            titles.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 11.5,
                Opacity = 0.5,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            grid.Children.Add(titles);
        }

        if (!string.IsNullOrEmpty(detail))
        {
            var value = new TextBlock
            {
                Text = detail,
                FontSize = 13,
                Opacity = 0.5,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 6, 0)
            };
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
        }

        var chevron = new IconView
        {
            Icon = "Forward",
            Width = 12,
            Height = 12,
            Opacity = 0.4,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(chevron);

        var row = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            row.Opacity = 0.65; // нажатие видно сразу
        };
        row.MouseLeave += (_, _) => row.Opacity = 1;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            row.Opacity = 1;
            Push(pageId, label);
        };
        return row;
    }

    private void AddWindowsNotificationHelp(StackPanel page)
    {
        if (!_settings.NotifyWindows && !_settings.NotifyTelegram && !_settings.NotifyDiscord)
            return;

        var status = WindowsNotificationWatcher.Status;
        var key = status switch
        {
            WindowsNotificationStatus.NoIdentity => "notif.win.noIdentity",
            WindowsNotificationStatus.NeedsAccess => "notif.win.needsAccess",
            WindowsNotificationStatus.Active => "notif.win.active",
            WindowsNotificationStatus.Error => "notif.win.error",
            _ => null
        };

        if (key == null)
            return;

        page.Children.Add(new TextBlock
        {
            Text = Loc.T(key),
            FontSize = 12,
            Opacity = 0.55,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 8, 6, 0)
        });

        var installer = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? string.Empty, "Install-NotificationAccess.cmd");

        if (status == WindowsNotificationStatus.NoIdentity && System.IO.File.Exists(installer))
        {
            page.Children.Add(Card(ActionRow(Loc.T("notif.win.setup"), () => Launch(installer))));
        }
        else if (status == WindowsNotificationStatus.NeedsAccess)
        {
            page.Children.Add(Card(ActionRow(Loc.T("notif.win.openSettings"), () => Launch("ms-settings:privacy-notifications"))));
        }
    }

    private static void Launch(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "IslandSettingsView.Launch");
        }
    }

    private UIElement ActionRow(string title, Action action)
    {
        var label = new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16, 8, 14, 8)
        };

        var row = new Border { MinHeight = 46, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = label };
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
            label.Opacity = 0.5; // коротко «моргает», чтобы было видно, что сработало
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                label.Opacity = 1;
            };
            timer.Start();
        };
        return row;
    }

    private UIElement StepperRow(
        string title, int value, int min, int max, int step, Func<int, string> format, Action<int> set)
    {
        // Название в своей колонке и переносится, поэтому не налезает на кнопки «−» и «+» (раньше длинное название
        // шло под значением).
        var grid = new Grid { MinHeight = 46, Margin = new Thickness(16, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 10, 8)
        });

        var text = new TextBlock
        {
            Text = format(value),
            FontSize = 14,
            Width = 60,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);

        var minus = SmallRound("Remove");
        var plus = SmallRound("Add");

        minus.Click += (_, _) =>
        {
            value = Math.Max(min, value - step);
            text.Text = format(value);
            Changed(() => set(value));
        };
        plus.Click += (_, _) =>
        {
            value = Math.Min(max, value + step);
            text.Text = format(value);
            Changed(() => set(value));
        };

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        controls.Children.Add(minus);
        controls.Children.Add(text);
        controls.Children.Add(plus);
        Grid.SetColumn(controls, 1);
        grid.Children.Add(controls);
        return grid;
    }

    private static Button SmallRound(string icon) => new()
    {
        Style = (Style)Application.Current.FindResource("RoundButton"),
        Width = 32,
        Height = 32,
        Content = new IconView { Icon = icon, Width = 16, Height = 16 }
    };

    private UIElement SegmentRow(
        string title, IReadOnlyList<string> labels, int selected, Action<int> choose)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 12, 14, 6) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });

        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var chips = new List<(Border Chip, TextBlock Label)>();
        var current = selected;

        void Paint()
        {
            for (var i = 0; i < chips.Count; i++)
            {
                var on = i == current;
                chips[i].Chip.Background = on ? Theme.Ink() : ChipOffBrush;
                chips[i].Label.Foreground = on ? Theme.InkInverse : Theme.Ink();
            }
        }

        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var label = new TextBlock { Text = labels[i], FontSize = 12, FontWeight = FontWeights.SemiBold };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                Child = label
            };

            chip.MouseLeftButtonDown += (_, e) => e.Handled = true;
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (index == current)
                    return;

                current = index;
                Paint();
                Changed(() => choose(index));
            };

            chips.Add((chip, label));
            wrap.Children.Add(chip);
        }

        Paint();
        panel.Children.Add(wrap);
        return panel;
    }

    private UIElement BackdropRow()
    {
        var panel = new StackPanel { Margin = new Thickness(16, 12, 14, 10) };
        panel.Children.Add(new TextBlock { Text = Loc.T("settings.backdropStyle"), FontSize = 14 });
        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 5, -3, 0) };
        panel.Children.Add(grid);

        var cover = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Rgb24, null,
            new byte[] { 255, 133, 95, 96, 62, 189, 71, 94, 215, 30, 42, 94 }, 6);
        cover.Freeze();
        var previews = new List<SpectrumBackdrop>();
        var current = SpectrumBackdrop.Looks.Contains(_settings.MusicBackdropStyle)
            ? _settings.MusicBackdropStyle : SpectrumBackdrop.Looks[0];

        void Paint()
        {
            foreach (Button button in grid.Children)
            {
                var selected = (string)button.Tag == current;
                button.Background = selected ? Theme.Ink() : ChipOffBrush;
                button.Foreground = selected ? Theme.InkInverse : Theme.Ink();
            }
        }

        foreach (var look in SpectrumBackdrop.Looks)
        {
            var preview = new SpectrumBackdrop { Look = look };
            previews.Add(preview);
            var frame = new Grid
            {
                Width = 400, Height = 184, Background = Theme.Body,
                Clip = new RectangleGeometry(new Rect(0, 0, 400, 184), 42, 42)
            };
            frame.Children.Add(preview);
            var tile = new StackPanel();
            tile.Children.Add(new Viewbox { Child = frame });
            var title = Loc.T("settings.bd" + look);
            tile.Children.Add(new TextBlock { Text = title, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 2) });
            var button = new Button
            {
                Style = (Style)Application.Current.FindResource("ChipButton"),
                Height = double.NaN, Padding = new Thickness(3), Margin = new Thickness(3),
                Tag = look, Content = tile
            };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) =>
            {
                if (current == look)
                    return;
                current = look;
                Paint();
                Changed(() => _settings.MusicBackdropStyle = look);
            };
            grid.Children.Add(button);
        }
        Paint();

        MusicActivity? music = null;
        void UpdatePalette()
        {
            var art = music is { IsActive: true, Cover: BitmapSource bitmap } ? bitmap : null;
            var accent = art == null ? Color.FromRgb(113, 142, 255) : music!.AccentColor;
            foreach (var preview in previews)
            {
                preview.Cover = art ?? cover;
                preview.Fill = accent;
            }
        }

        void MusicChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MusicActivity.Cover) or nameof(MusicActivity.AccentColor) or nameof(MusicActivity.IsActive))
                UpdatePalette();
        }

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            if (Motion.Reduced)
                return;
            var time = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            foreach (var preview in previews)
                preview.ShowPreview(time);
        };
        // Прокрутка меняет RenderTransform, при этом WPF оставляет IsVisible включённым за пределами окна.
        void UpdateVisibility()
        {
            var visible = grid.IsLoaded && grid.IsVisible && _content.IsAncestorOf(grid) && _viewport.IsAncestorOf(grid);
            if (visible)
            {
                var bounds = grid.TransformToAncestor(_viewport).TransformBounds(new Rect(grid.RenderSize));
                visible = bounds.Bottom > 0 && bounds.Top < _viewport.ActualHeight &&
                          bounds.Right > 0 && bounds.Left < _viewport.ActualWidth;
            }
            timer.IsEnabled = visible;
        }

        grid.Loaded += (_, _) =>
        {
            music = _getMusic();
            if (music != null)
                music.PropertyChanged += MusicChanged;
            UpdatePalette();
            ViewportChanged += UpdateVisibility;
            UpdateVisibility();
        };
        grid.SizeChanged += (_, _) => UpdateVisibility();
        grid.IsVisibleChanged += (_, _) => UpdateVisibility();
        grid.Unloaded += (_, _) =>
        {
            timer.Stop();
            ViewportChanged -= UpdateVisibility;
            if (music != null)
                music.PropertyChanged -= MusicChanged;
            music = null;
        };
        return panel;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
