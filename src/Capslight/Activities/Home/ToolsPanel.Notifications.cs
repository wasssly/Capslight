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
        const int pageSize = 12;
        var limit = pageSize;
        var entries = NotificationHistory.Entries;
        var matches = new List<NotificationEntry>();
        var rows = new Dictionary<NotificationEntry, (Border View, Action<string> Highlight)>();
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
        var top = HistorySearch.TopButton(scroll);
        var undo = new HistoryUndo(count) { Margin = new Thickness(2, 0, 8, 0) };
        var field = new HistorySearch("history.searchHint") { Margin = new Thickness(0, 0, 8, 0) };
        var query = string.Empty;
        var clearing = false;
        Button clear = null!;
        clear = Chip(Loc.T("tools.clear"), null, ClearHistory);

        void ClearHistory()
        {
            clearing = true;
            field.IsEnabled = top.IsEnabled = undo.IsEnabled = false;
            clear.IsEnabled = false;
            scroll.IsHitTestVisible = false;
            undo.Offer(NotificationHistory.ClearWithUndo());
            var first = (int)(scroll.VerticalOffset / HistoryRowHeight);
            var visible = (int)Math.Ceiling(scroll.ViewportHeight / HistoryRowHeight) + 1;
            SnapEffect.Play(scroll, list.Children.Cast<UIElement>().Skip(first).Take(visible).ToList(), () =>
            {
                clearing = false;
                field.IsEnabled = top.IsEnabled = undo.IsEnabled = true;
                clear.IsEnabled = true;
                scroll.IsHitTestVisible = true;
                limit = pageSize;
                scroll.ScrollToTop();
                Refresh();
            });
        }
        clear.Height = 24;
        clear.Margin = new Thickness(0);
        clear.HorizontalAlignment = HorizontalAlignment.Right;

        var header = new DockPanel();
        foreach (var control in new FrameworkElement[] { clear, top, count, undo })
        {
            DockPanel.SetDock(control, control == undo || control == count ? Dock.Left : Dock.Right);
            header.Children.Add(control);
        }
        header.Children.Add(field);
        Grid.SetRow(scroll, 1);
        root.Children.Add(header);
        root.Children.Add(scroll);

        Border RowFor(NotificationEntry entry)
        {
            if (!rows.TryGetValue(entry, out var row))
                rows[entry] = row = HistoryRow(entry, undo);
            row.Highlight(query);
            return row.View;
        }

        void FilterRows()
        {
            // Фильтр сохраняет порядок записей. Оставляем совпавшие строки в дереве WPF.
            var wanted = matches.Take(limit).Select(RowFor).ToArray();
            var keep = wanted.ToHashSet();
            for (var i = list.Children.Count - 1; i >= 0; i--)
                if (list.Children[i] is not Border row || !keep.Contains(row))
                    list.Children.RemoveAt(i);

            for (var i = 0; i < wanted.Length; i++)
                if (wanted[i].Parent == null)
                    list.Children.Insert(i, wanted[i]);
        }

        void AppendRows()
        {
            while (list.Children.Count < Math.Min(limit, matches.Count))
                list.Children.Add(RowFor(matches[list.Children.Count]));
        }

        void Refresh(NotifyCollectionChangedEventArgs? change = null)
        {
            if (change?.Action == NotifyCollectionChangedAction.Reset)
                rows.Clear();
            if (clearing)
                return;

            var removed = -1;
            var inserted = -1;
            if (change?.Action == NotifyCollectionChangedAction.Add && change.NewItems?[0] is NotificationEntry added)
            {
                if (!added.Matches(query))
                    return;
                inserted = change.NewStartingIndex == entries.Count - 1
                    ? matches.Count : entries.Take(change.NewStartingIndex).Count(entry => entry.Matches(query));
                matches.Insert(inserted, added);
            }
            else if (change?.Action == NotifyCollectionChangedAction.Remove && change.OldItems?[0] is NotificationEntry old)
            {
                rows.Remove(old);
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

            if (inserted >= 0 && matches.Count > 1)
            {
                if (inserted < limit)
                {
                    list.Children.Insert(inserted, RowFor(matches[inserted]));
                    if (list.Children.Count > limit)
                        list.Children.RemoveAt(limit);
                    if (scroll.VerticalOffset > inserted * HistoryRowHeight)
                        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + HistoryRowHeight);
                }
            }
            else if (removed >= 0)
            {
                if (removed < list.Children.Count)
                    list.Children.RemoveAt(removed);
            }
            else if (change == null && list.Children.Count > 0)
                FilterRows();
            else
                list.Children.Clear();

            AppendRows();
        }

        field.QueryChanged += text =>
        {
            var next = text.Trim();
            if (query == next)
                return;
            query = next;
            // Первые результаты заполняют окно с запасом до порога подгрузки следующей страницы.
            limit = query.Length == 0 || scroll.ViewportHeight <= 0
                ? pageSize
                : (int)Math.Ceiling(scroll.ViewportHeight / HistoryRowHeight) + 4;
            scroll.ScrollToTop();
            Refresh();

            // После длинной прокрутки оставляем в памяти не больше одной страницы скрытых строк.
            if (rows.Count > list.Children.Count + pageSize)
            {
                foreach (var key in rows.Where(pair => pair.Value.View.Parent == null)
                             .Skip(pageSize).Select(pair => pair.Key).ToArray())
                    rows.Remove(key);
            }
        };
        scroll.ScrollChanged += (_, _) =>
        {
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
            undo.Dismiss();
            entries.CollectionChanged -= Changed;
            field.EndTyping();
        };
        return root;
    }

    // Строка истории: значок или картинка, заголовок, пояснение и время. Клик открывает то, к чему относилось уведомление.
    private static (Border View, Action<string> Highlight) HistoryRow(NotificationEntry entry, HistoryUndo undo)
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

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), IsHitTestVisible = false
        };
        var title = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink(),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        text.Children.Add(title);
        var detail = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Ink(0x99),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0)
        };
        text.Children.Add(detail);

        string? previous = null;
        void Highlight(string query)
        {
            if (previous == query)
                return;
            previous = query;
            HistorySearch.ShowMatches(title, entry.Title ?? string.Empty, query);
            var second = string.IsNullOrWhiteSpace(entry.Detail) ? entry.Source : entry.Detail;
            if (query.Length > 0 && entry.Source?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                && entry.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) != true)
                second = entry.Source;
            detail.Visibility = string.IsNullOrWhiteSpace(second) ? Visibility.Collapsed : Visibility.Visible;
            if (detail.Visibility == Visibility.Visible)
                HistorySearch.ShowMatches(detail, second!, query);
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

        remove.Click += (_, _) => SnapEffect.RemoveRow(row, () =>
        {
            if (NotificationHistory.Remove(entry) is { } restore)
                undo.Offer(restore);
        });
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

        return (row, Highlight);
    }
}
