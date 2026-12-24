using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Capslight.Controls;

namespace Capslight.Activities.Clipboard;

internal sealed class ClipboardPreview : TextBlock
{
    public ClipboardPreview()
    {
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is ClipboardRow row)
                HistorySearch.ShowMatches(this, row.Query.Length == 0 ? row.Preview : row.SearchText, row.Query);
        };
    }
}

public partial class ClipboardView : UserControl
{
    private readonly HistorySearch _search = new("clip.searchHint");
    private readonly HistoryUndo _undo;
    private readonly Button _top;

    public ClipboardView()
    {
        InitializeComponent();
        _undo = new HistoryUndo(TitlePanel);
        Header.Children.Add(_undo);
        _top = HistorySearch.TopButton(RowsScroll);
        Grid.SetColumn(_top, 2);
        Header.Children.Add(_top);
        SearchHost.Content = _search;
        _search.Input.TextChanged += (_, _) =>
        {
            RowsScroll.ScrollToTop();
            Activity?.Search(_search.Input.Text);
        };
        MouseEnter += (_, _) => Activity?.NotePointer();
    }

    private ClipboardActivity? Activity => DataContext as ClipboardActivity;

    internal void ResetSearch()
    {
        _undo.Dismiss();
        _search.EndTyping();
        _search.Input.Clear();
        RowsScroll.ScrollToTop();
    }

    internal void DismissUndo() => _undo.Dismiss();

    internal void UpdateSearchLanguage()
    {
        _search.UpdateLanguage();
        _top.ToolTip = Core.Loc.T("history.top");
        System.Windows.Automation.AutomationProperties.SetName(_top, Core.Loc.T("history.top"));
        _undo.UpdateLanguage();
    }

    private void RowsScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange <= 0 || RowsScroll.ScrollableHeight - e.VerticalOffset > e.ViewportHeight / 2)
            return;

        if (Activity?.LoadMore() == true)
            RowsScroll.ScrollToVerticalOffset(e.VerticalOffset);
    }

    private static ClipboardRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as ClipboardRow;

    // Клик по строке копирует запись; события гасим, чтобы остров не принял их за клик по себе.
    private void Row_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Row_MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        // Крестик «убрать» лежит внутри строки: его клик не должен ещё и копировать запись.
        if (e.OriginalSource is DependencyObject source && IsInsideButton(source))
            return;

        if (RowOf(sender) is { } row)
            Activity?.Copy(row);
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        for (var current = element; current != null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is Button)
                return true;
        }

        return false;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Activity is not { } activity || RowOf(sender) is not { } row)
            return;

        var container = RowsList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;
        SnapEffect.RemoveRow(container, () =>
        {
            if (activity.Remove(row) is { } restore)
                _undo.Offer(restore);
        });
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Activity is not { } activity)
            return;

        ClearButton.IsEnabled = false;
        var rows = new List<UIElement>();
        for (var i = 0; i < RowsList.Items.Count; i++)
        {
            if (RowsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row
                && row.TransformToAncestor(RowsScroll).TransformBounds(new Rect(row.RenderSize))
                    .IntersectsWith(new Rect(RowsScroll.RenderSize)))
                rows.Add(row);
        }

        SearchHost.IsEnabled = false;
        _top.IsEnabled = false;
        RowsScroll.IsHitTestVisible = false;
        _undo.IsEnabled = false;
        _undo.Offer(activity.BeginClear());
        SnapEffect.Play(RowsScroll, rows, () =>
        {
            activity.FinishClear();
            _undo.IsEnabled = true;
            SearchHost.IsEnabled = true;
            _top.IsEnabled = true;
            RowsScroll.IsHitTestVisible = true;
            ClearButton.IsEnabled = true;
        });
    }
}
