using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

public partial class HomeView : UserControl
{
    /// <summary>true, пока файл с полки перетаскивают наружу (чтобы остров не принял его обратно).</summary>
    public static bool IsDraggingFromShelf { get; private set; }

    private Point _dragStart;
    private ShelfItem? _dragItem;
    private bool _dragStarted;

    public HomeView()
    {
        InitializeComponent();
        ApplyTexts();
        Loc.Changed += ApplyTexts;
    }

    private void ApplyTexts()
    {
        var five = Loc.T("timer.minutes", 5);
        var ten = Loc.T("timer.minutes", 10);
        var twentyFive = Loc.T("timer.minutes", 25);
        var custom = Loc.T("home.customTimer");

        // Кнопки быстрого таймера есть в каждом виде шапки, подписи у них общие.
        foreach (var (a, b, c, d) in new[]
                 {
                     (RibbonChip5, RibbonChip10, RibbonChip25, RibbonChipCustom),
                     (CenterChip5, CenterChip10, CenterChip25, CenterChipCustom)
                 })
        {
            a.Content = five;
            b.Content = ten;
            c.Content = twentyFive;
            d.ToolTip = custom;
        }

        TimerTitle.Text = Loc.T("home.quickTimer");
        MinimalTimer.ToolTip = custom;
        ShelfHint.Text = Loc.T("shelf.hint");
    }

    private HomeActivity? Activity => DataContext as HomeActivity;

    private static ShelfItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ShelfItem;

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var minutes))
            Activity?.StartTimer(minutes);
    }

    private void Music_Click(object sender, RoutedEventArgs e) => Activity?.ShowMusic();

    private void ChipCustom_Click(object sender, RoutedEventArgs e) => Activity?.OpenTimerSetting();

    private void Item_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragItem = ItemOf(sender);
        _dragStart = e.GetPosition(this);
        _dragStarted = false;
    }

    private void Item_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _dragStarted)
            return;

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragStarted = true;
        var data = new DataObject(DataFormats.FileDrop, new[] { _dragItem.Path });

        IsDraggingFromShelf = true;
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "HomeView.DragOut");
        }
        finally
        {
            IsDraggingFromShelf = false;
            _dragItem = null;
        }
    }

    private void Item_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemOf(sender);

        if (!_dragStarted && item != null && ReferenceEquals(item, _dragItem))
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                Activity?.RemoveItem(item);
            else
                Activity?.OpenItem(item);
        }

        _dragItem = null;
        _dragStarted = false;
        e.Handled = true;
    }

    private void ItemRemove_Click(object sender, RoutedEventArgs e)
    {
        var item = ItemOf(sender);
        if (item != null)
            Activity?.RemoveItem(item);

        e.Handled = true;
    }
}
