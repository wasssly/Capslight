using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Capslight.Controls;

namespace Capslight.Activities.Clipboard;

public partial class ClipboardView : UserControl
{
    public ClipboardView()
    {
        InitializeComponent();
        MouseEnter += (_, _) => Activity?.NotePointer();
    }

    private ClipboardActivity? Activity => DataContext as ClipboardActivity;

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
        SnapEffect.RemoveRow(container, () => activity.Remove(row));
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Activity is not { } activity)
            return;

        ClearButton.IsEnabled = false;
        var rows = new List<UIElement>();
        for (var i = 0; i < RowsList.Items.Count; i++)
        {
            if (RowsList.ItemContainerGenerator.ContainerFromIndex(i) is UIElement row)
                rows.Add(row);
        }

        RowsList.IsHitTestVisible = false;
        activity.BeginClear();
        SnapEffect.Play(RowsList, rows, () =>
        {
            activity.FinishClear();
            RowsList.IsHitTestVisible = true;
            ClearButton.IsEnabled = true;
        });
    }
}
