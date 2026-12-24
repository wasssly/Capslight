using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

internal sealed class HistorySearch : Border
{
    internal TextBox Input { get; }
    internal Action EndTyping { get; }
    internal Action UpdateLanguage { get; }

    internal static Button TopButton(ScrollViewer scroll)
    {
        var top = new Button
        {
            Style = (Style)Application.Current.FindResource("ChipButton"),
            Width = 0, Height = 26, MinWidth = 0, Padding = new Thickness(0),
            Margin = new Thickness(0), ClipToBounds = true, Opacity = 0,
            Visibility = Visibility.Collapsed, ToolTip = Loc.T("history.top"),
            Content = new IconView { Icon = "ArrowUp", Width = 18, Height = 18 }
        };
        System.Windows.Automation.AutomationProperties.SetName(top, Loc.T("history.top"));
        top.Click += (_, _) => scroll.ScrollToTop();
        var shown = false;
        scroll.ScrollChanged += (_, _) =>
        {
            var show = scroll.VerticalOffset >= scroll.ViewportHeight && scroll.VerticalOffset > 0;
            if (show == shown)
                return;
            shown = show;
            top.IsHitTestVisible = show;
            top.Visibility = Visibility.Visible;
            var duration = Motion.Ms(170);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
            var width = new DoubleAnimation(top.Width, show ? 26 : 0, duration) { EasingFunction = ease };
            if (!show)
                width.Completed += (_, _) =>
                {
                    if (!shown)
                        top.Visibility = Visibility.Collapsed;
                };
            top.BeginAnimation(WidthProperty, width);
            top.BeginAnimation(MarginProperty, new ThicknessAnimation(top.Margin,
                show ? new Thickness(0, 0, 8, 0) : new Thickness(0), duration) { EasingFunction = ease });
            top.BeginAnimation(OpacityProperty, new DoubleAnimation(top.Opacity, show ? 1 : 0, duration));
        };
        return top;
    }

    internal HistorySearch(string hintKey)
    {
        var search = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Theme.Ink(), CaretBrush = Theme.Ink(), FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(25, 0, 25, 0),
            MaxLength = 100
        };
        Input = search;
        EndTyping = IslandTextInput.Bind(search);
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            if (search.Text.Length > 0)
                search.Clear();
            else
                EndTyping();
        };
        var placeholder = new TextBlock
        {
            FontSize = 12, Foreground = Theme.Ink(0x99),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(27, 0, 0, 0), IsHitTestVisible = false
        };
        var reset = new Button
        {
            Style = (Style)Application.Current.FindResource("MiniButton"),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 5, 0),
            Content = new IconView { Icon = "Close", Width = 10, Height = 10 },
            Visibility = Visibility.Collapsed
        };
        UpdateLanguage = () =>
        {
            placeholder.Text = Loc.T("history.search");
            search.ToolTip = Loc.T(hintKey);
            reset.ToolTip = Loc.T("history.clearSearch");
            System.Windows.Automation.AutomationProperties.SetName(search, Loc.T(hintKey));
            System.Windows.Automation.AutomationProperties.SetName(reset, Loc.T("history.clearSearch"));
        };
        UpdateLanguage();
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
        Background = Theme.Ink(0x1F);
        CornerRadius = new CornerRadius(14);
        Height = 28;
        Child = field;
    }

    internal static void ShowMatches(TextBlock target, string text, string query)
    {
        target.Inlines.Clear();
        var index = query.Length == 0 ? -1 : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            target.Text = text;
            return;
        }

        // Иначе WPF может скрыть само совпадение за многоточием.
        var start = index > 18 ? index - 8 : 0;
        if (start > 0 && char.IsLowSurrogate(text[start]))
            start--;
        if (start > 0)
            target.Inlines.Add(new Run("…"));
        var end = Math.Min(text.Length, start + 160);
        if (end < text.Length && char.IsLowSurrogate(text[end]))
            end--;
        while (index >= 0 && index + query.Length <= end)
        {
            if (index > start)
                target.Inlines.Add(new Run(text[start..index]));
            target.Inlines.Add(new Run(text.Substring(index, query.Length))
            {
                Background = Theme.Ink(), Foreground = Theme.InkInverse
            });
            start = index + query.Length;
            index = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        }
        if (start < end)
            target.Inlines.Add(new Run(text[start..end]));
    }
}
