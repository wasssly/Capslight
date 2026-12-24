using System.Collections.Specialized;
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
    private const double HistoryRowHeight = 46;

    // Уведомления: история того, что показывал остров. Список обновляется, пока вкладка открыта.
    private FrameworkElement BuildNotifications()
    {
        const int pageSize = 30;
        var limit = pageSize;
        var entries = NotificationHistory.Entries;
        var matches = new List<NotificationEntry>();
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var count = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Ink(0x99),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0)
        };
        var list = new StackPanel();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Content = list };
        var top = Chip(string.Empty, null, scroll.ScrollToTop);
        top.Width = top.Height = 26;
        top.Padding = new Thickness(0);
        top.Visibility = Visibility.Hidden;
        top.ToolTip = Loc.T("history.top");
        System.Windows.Automation.AutomationProperties.SetName(top, Loc.T("history.top"));
        top.Content = new IconView
        {
            Icon = "Back", Width = 14, Height = 14,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(90)
        };
        var search = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Theme.Ink(), CaretBrush = Theme.Ink(), FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(25, 0, 25, 0),
            MaxLength = 100, ToolTip = Loc.T("history.searchHint")
        };
        var endTyping = BindTyping(search);
        var field = HistorySearchField(search);
        var query = string.Empty;
        var clearing = false;
        Button clear = null!;
        clear = Chip(Loc.T("tools.clear"), null, ClearHistory);

        void ClearHistory()
        {
            clearing = true;
            field.IsEnabled = top.IsEnabled = false;
            clear.IsEnabled = false;
            scroll.IsHitTestVisible = false;
            NotificationHistory.Clear();
            var first = (int)(scroll.VerticalOffset / HistoryRowHeight);
            var visible = (int)Math.Ceiling(scroll.ViewportHeight / HistoryRowHeight) + 1;
            SnapEffect.Play(scroll, list.Children.Cast<UIElement>().Skip(first).Take(visible).ToList(), () =>
            {
                clearing = false;
                field.IsEnabled = top.IsEnabled = true;
                clear.IsEnabled = true;
                scroll.IsHitTestVisible = true;
                limit = pageSize;
                scroll.ScrollToTop();
                Refresh();
            });
        }
        clear.Height = 24;
        clear.HorizontalAlignment = HorizontalAlignment.Right;

        var header = new DockPanel();
        foreach (var control in new FrameworkElement[] { clear, top, count })
        {
            DockPanel.SetDock(control, Dock.Right);
            header.Children.Add(control);
        }
        header.Children.Add(field);
        Grid.SetRow(scroll, 1);
        root.Children.Add(header);
        root.Children.Add(scroll);

        void AppendRows()
        {
            while (list.Children.Count < Math.Min(limit, matches.Count))
                list.Children.Add(HistoryRow(matches[list.Children.Count]));
        }

        void Refresh(NotifyCollectionChangedEventArgs? change = null)
        {
            if (clearing)
                return;

            var removed = -1;
            if (change?.Action == NotifyCollectionChangedAction.Add && change.NewItems?[0] is NotificationEntry added)
            {
                if (!added.Matches(query))
                    return;
                matches.Insert(0, added);
            }
            else if (change?.Action == NotifyCollectionChangedAction.Remove && change.OldItems?[0] is NotificationEntry old)
            {
                removed = matches.IndexOf(old);
                if (removed < 0)
                    return;
                matches.RemoveAt(removed);
            }
            else
            {
                matches.Clear();
                matches.AddRange(entries.Where(entry => entry.Matches(query)));
            }

            var filtering = query.Length > 0;
            count.Text = filtering ? Loc.T("history.matches", matches.Count)
                : entries.Count == 0 ? string.Empty : Loc.T("history.count", entries.Count);
            clear.Visibility = filtering || entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (matches.Count == 0)
            {
                list.Children.Clear();
                limit = pageSize;
                list.Children.Add(new TextBlock
                {
                    Text = Loc.T(filtering ? "settings.searchNone" : "history.empty"),
                    FontSize = 13,
                    Foreground = Theme.Ink(0x80),
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 60, 0, 0)
                });
                return;
            }

            if (change?.Action == NotifyCollectionChangedAction.Add && matches.Count > 1)
            {
                list.Children.Insert(0, HistoryRow(matches[0]));
                if (list.Children.Count > limit)
                    list.Children.RemoveAt(limit);
                if (scroll.VerticalOffset > 0)
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + HistoryRowHeight);
            }
            else if (removed >= 0)
            {
                if (removed < list.Children.Count)
                    list.Children.RemoveAt(removed);
            }
            else
                list.Children.Clear();

            AppendRows();
        }

        search.TextChanged += (_, _) =>
        {
            var next = search.Text.Trim();
            if (query == next)
                return;
            query = next;
            limit = pageSize;
            scroll.ScrollToTop();
            Refresh();
        };
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            if (search.Text.Length > 0)
                search.Clear();
            else
                endTyping();
        };
        scroll.ScrollChanged += (_, _) =>
        {
            top.Visibility = scroll.VerticalOffset >= scroll.ViewportHeight && scroll.VerticalOffset > 0
                ? Visibility.Visible : Visibility.Hidden;
            if (clearing || limit >= matches.Count || scroll.ScrollableHeight - scroll.VerticalOffset > 3 * HistoryRowHeight)
                return;
            // ScrollToBottom удерживает конец списка и без явной позиции загружает все страницы подряд.
            var offset = scroll.VerticalOffset;
            limit += pageSize;
            AppendRows();
            scroll.ScrollToVerticalOffset(offset);
        };
        Refresh();
        void Changed(object? sender, NotifyCollectionChangedEventArgs e) => Refresh(e);
        entries.CollectionChanged += Changed;
        _leave = () =>
        {
            entries.CollectionChanged -= Changed;
            endTyping();
        };
        return root;
    }

    private static Border HistorySearchField(TextBox search)
    {
        System.Windows.Automation.AutomationProperties.SetName(search, Loc.T("history.searchHint"));
        var placeholder = new TextBlock
        {
            Text = Loc.T("history.search"), FontSize = 12, Foreground = Theme.Ink(0x99),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(27, 0, 0, 0), IsHitTestVisible = false
        };
        var reset = new Button
        {
            Style = (Style)Application.Current.FindResource("MiniButton"),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 5, 0),
            Content = new IconView { Icon = "Close", Width = 10, Height = 10 },
            ToolTip = Loc.T("history.clearSearch"), Visibility = Visibility.Collapsed
        };
        System.Windows.Automation.AutomationProperties.SetName(reset, Loc.T("history.clearSearch"));
        reset.Click += (_, _) => search.Clear();
        search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            reset.Visibility = search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        var field = new Grid();
        field.Children.Add(search);
        field.Children.Add(new IconView
        {
            Icon = "Search", Width = 13, Height = 13, Opacity = 0.65, IsHitTestVisible = false,
            Margin = new Thickness(9, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left
        });
        field.Children.Add(placeholder);
        field.Children.Add(reset);
        return new Border { Background = Theme.Ink(0x1F), CornerRadius = new CornerRadius(14), Height = 28, Child = field };
    }

    // Строка истории: значок или картинка, заголовок, пояснение и время. Клик открывает то, к чему относилось уведомление.
    private static FrameworkElement HistoryRow(NotificationEntry entry)
    {
        var tint = entry.Kind switch
        {
            ToastKind.Good => Color.FromRgb(0x30, 0xD1, 0x58),
            ToastKind.Warning => Color.FromRgb(0xFF, 0xD6, 0x0A),
            ToastKind.Critical => Color.FromRgb(0xFF, 0x45, 0x3A),
            _ => Theme.InkRgb
        };

        FrameworkElement icon;
        if (entry.Cover != null)
        {
            icon = new Image { Source = entry.Cover, Width = 30, Height = 30, Clip = new EllipseGeometry(new Point(15, 15), 15, 15) };
        }
        else
        {
            var disc = new Grid { Width = 30, Height = 30 };
            disc.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x33, tint.R, tint.G, tint.B)) });
            disc.Children.Add(new IconView { Icon = entry.Icon, Width = 16, Height = 16, Fill = new SolidColorBrush(tint) });
            icon = disc;
        }

        icon.VerticalAlignment = VerticalAlignment.Center;

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        text.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink(),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var second = string.IsNullOrWhiteSpace(entry.Detail) ? entry.Source : entry.Detail;
        if (!string.IsNullOrWhiteSpace(second))
        {
            text.Children.Add(new TextBlock
            {
                Text = second,
                FontSize = 12,
                Foreground = Theme.Ink(0x99),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }

        var time = new TextBlock
        {
            Text = NotificationHistory.TimeText(entry.Time),
            FontSize = 11,
            Foreground = Theme.Ink(0x80),
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid { Margin = new Thickness(6, 0, 6, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(time, 2);
        grid.Children.Add(time);
        var remove = new Button
        {
            Style = (Style)Application.Current.FindResource("MiniButton"),
            Content = new IconView { Icon = "Close", Width = 10, Height = 10 },
            ToolTip = Loc.T("history.remove"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetName(remove, Loc.T("history.remove"));
        Grid.SetColumn(remove, 2);
        grid.Children.Add(remove);

        var row = new Border
        {
            Height = HistoryRowHeight,
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            Child = grid,
            ToolTip = string.Join("\n", new[] { entry.Title, entry.Detail, entry.Source, NotificationHistory.TimeText(entry.Time) }
                .Where(line => !string.IsNullOrWhiteSpace(line)))
        };

        remove.Click += (_, _) => SnapEffect.RemoveRow(row, () => NotificationHistory.Remove(entry));
        row.MouseEnter += (_, _) =>
        {
            row.Background = Theme.Ink(0x14);
            time.Visibility = Visibility.Hidden;
            remove.Visibility = Visibility.Visible;
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = Brushes.Transparent;
            time.Visibility = Visibility.Visible;
            remove.Visibility = Visibility.Hidden;
        };
        if (!string.IsNullOrWhiteSpace(entry.Launch))
        {
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) => AppActivator.Launch(entry.Launch);
        }

        return row;
    }
}
