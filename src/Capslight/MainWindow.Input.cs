using System.Windows;
using System.Windows.Input;
using Capslight.Activities.Home;
using Capslight.Activities.Countdown;
using Capslight.Activities.Music;
using Capslight.Activities.Notifications;
using Capslight.Core;

namespace Capslight;

public partial class MainWindow
{
    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        Mascot.Hover = true;
        _collapseTimer.Stop();
        SetTargets();

        if (!_pressed && _settings.ExpandOnHover && !_expanded && !_menuOpen && _activities.Primary?.ExpandedView != null)
            _hoverTimer.Start();
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        Mascot.Hover = false;

        // Жест вниз уводит курсор за низ свёрнутого острова (он всего около 34 пикселей высотой). Пока кнопка зажата,
        // мышь захватывается, чтобы отпускание дошло до острова и жест сработал.
        if (_pressed && (e.LeftButton != MouseButtonState.Pressed || !Island.CaptureMouse()))
            EndPress();

        _hoverTimer.Stop();
        SetTargets();
        ScheduleCollapse(_settingsOpen ? TimeSpan.FromSeconds(1.4) : CollapseDelay);
    }

    private void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _pressPoint = e.GetPosition(this);
        _hoverTimer.Stop();
        _gesture.Begin(Environment.TickCount64);
        Mascot.Pressed = true;

        // Захват с самого нажатия: свёрнутый остров невысокий, курсор быстро уходит за его низ, а жест должен идти дальше.
        if (_compact && _settings.SwipeGestures && !_settingsOpen && !_menuOpen && sender is UIElement island)
            island.CaptureMouse();

        SetTargets();
    }

    private void TrackGesture(MouseEventArgs e)
    {
        if (!_settings.SwipeGestures || _settingsOpen || _menuOpen || _dropActive)
            return;

        var delta = (e.GetPosition(this) - _pressPoint) / UserScale;
        _gesture.Move(delta.X, delta.Y, Environment.TickCount64);
    }

    private void Island_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed)
            return;

        TrackGesture(e);
        if (!_gesture.Dragging || !_compact)
            return;

        if (_gesture.Vertical)
            _dragY.Target = Math.Max(0, _gesture.Pull) * (_activities.Primary?.ExpandedView != null ? 0.92 : 0.22);
        else if (_activities.Primary?.Id == "music")
            _dragX.Target = _gesture.Pull * 0.7;

        Animate();
    }

    private void EndPress()
    {
        _pressed = Mascot.Pressed = false;
        _dragX.Target = _dragY.Target = 0;
        SetTargets();
        if (!_hover)
            ScheduleCollapse(CollapseDelay);
    }

    private void Island_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_pressed && ReferenceEquals(sender, e.OriginalSource))
            EndPress();
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed)
            return;

        TrackGesture(e);
        EndPress();
        if (sender is UIElement { IsMouseCaptured: true } captured)
            captured.ReleaseMouseCapture();

        if (_dropActive || _settingsOpen)
            return;

        // Даже отменённое перетягивание не должно открывать карточку как обычный клик.
        if (_gesture.Dragging)
        {
            if (!_menuOpen && _settings.SwipeGestures)
                FinishSwipe();
            return;
        }

        Mascot.Poke();

        if (_menuOpen)
        {
            CloseMenu();
            return;
        }

        if (!_expanded && _activities.Primary?.HandleClick() == true)
            return;

        if (_activities.Primary?.ExpandedView == null)
            return;

        if (_expanded)
        {
            Collapse();
        }
        else
        {
            _expanded = true;
            Refresh();
        }
    }

    private void FinishSwipe()
    {
        var direction = _gesture.Direction;
        if (direction == 0)
            return;

        if (!_gesture.Vertical)
        {
            if (_activities.Primary?.HandleSwipe(direction) == true)
                Mascot.Nudge(direction);
        }
        else if (direction < 0 && _expanded)
            Collapse();
        else if (direction > 0 && !_expanded && _activities.Primary?.ExpandedView != null)
        {
            _expanded = true;
            Mascot.Poke();
            Refresh();
        }
    }

    private void Island_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Правый щелчок в настройках закрывает их и открывает меню острова, как и в любом другом месте.
        if (_settingsOpen)
        {
            CloseSettings();
            OpenMenu();
            return;
        }

        if (_menuOpen)
            CloseMenu();
        else
            OpenMenu();
    }

    private void Island_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_settingsOpen)
        {
            _settingsView.ScrollBy(e.Delta);
            e.Handled = true;
            return;
        }

        // Сначала главное занятие (например, выбор минут таймера), потом остальные (громкость).
        var primary = _activities.Primary;
        if (primary != null && primary.HandleMouseWheel(e.Delta))
        {
            e.Handled = true;
            return;
        }

        foreach (var activity in _activities.Activities)
        {
            if (ReferenceEquals(activity, primary))
                continue;

            if (activity.HandleMouseWheel(e.Delta))
            {
                e.Handled = true;
                return;
            }
        }
    }

    // Звонок или набор времени держат остров раскрытым, но меню и настройки поверх них должны сворачиваться как обычно.
    private bool KeepsOpen => (_activities.Primary?.KeepsIslandOpen == true ||
        (_expanded && Keyboard.FocusedElement is System.Windows.Controls.TextBox && Island.IsKeyboardFocusWithin))
        && !_menuOpen && !_settingsOpen;

    private void ScheduleCollapse(TimeSpan delay)
    {
        var open = _expanded || _menuOpen || _settingsOpen || _activities.Pinned != null;
        if (!open || KeepsOpen)
            return;

        _collapseTimer.Stop();
        _collapseTimer.Interval = delay;
        _collapseTimer.Start();
    }

    private void Collapse()
    {
        _resumeExpanded = null;
        _expanded = false;
        _menuOpen = false;
        _settingsOpen = false;
        _activities.Pinned = null; // само вызовет пересчёт, если закреплённое занятие было
        Refresh();
    }

    // У пузыря свои наведение и нажатие: указать на один из двух не должно двигать другой.

    private void Bubble_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        _activities.CycleBubble(e.Delta > 0 ? -1 : 1);
    }

    private static string? BubbleHint(IslandActivity? activity) => activity switch
    {
        CountdownActivity timer => string.Join("\n", timer.Timers.Take(4).Select(t => $"{t.Title}  {t.TimeText}")),
        MusicActivity music => $"{music.Title}\n{music.Artist}",
        { Id: "recording" } => Loc.T("record.stopHint"),
        { Id: "stopwatch" } => Loc.T("stopwatch.title"),
        { Id: "pomodoro" } => Loc.T("settings.pomodoro"),
        _ => null
    };

    private void Bubble_MouseEnter(object sender, MouseEventArgs e)
    {
        Bubble.ToolTip = BubbleHint(_activities.Secondary);
        _bubbleHover = true;
        _collapseTimer.Stop();
        SetTargets();
    }

    private void Bubble_MouseLeave(object sender, MouseEventArgs e)
    {
        _bubbleHover = _bubblePressed = false;
        SetTargets();
        ScheduleCollapse(CollapseDelay);
    }

    private void Bubble_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // нажатие остаётся у пузыря и не сжимает остров
        _bubblePressed = true;
        SetTargets();
    }

    private void Bubble_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_bubblePressed)
            return;

        e.Handled = true;
        _bubblePressed = false;
        SetTargets();

        var secondary = _activities.Secondary;
        if (secondary?.ExpandedView == null)
        {
            if (secondary?.Id == "recording")
                secondary.HandleClick();
            return;
        }

        // Пузырь открывает своё занятие, а не то, что в острове.
        _expandOnNextPrimary = true;
        _activities.Pinned = secondary;

        // Раскрытый вид может не доставать до курсора: даём время дойти, прежде чем свернуться.
        ScheduleCollapse(BubbleLinger);
    }

    private bool CanAccept(DragEventArgs e)
        => _settings.ShelfEnabled
           && !HomeView.IsDraggingFromShelf
           && e.Data.GetDataPresent(DataFormats.FileDrop);

    private void Island_DragEnter(object sender, DragEventArgs e)
    {
        e.Handled = true;

        if (!CanAccept(e))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        if (!_dropActive)
        {
            _dropActive = true;
            Mascot.Excited = true;
            Refresh();
        }
    }

    private void Island_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = CanAccept(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Island_DragLeave(object sender, DragEventArgs e)
    {
        if (!_dropActive)
            return;

        // DragLeave приходит и когда меняется содержимое под курсором: настоящий уход определяем по координатам.
        var position = e.GetPosition(Pill);
        if (position.X >= 0 && position.Y >= 0
            && position.X <= Pill.ActualWidth && position.Y <= Pill.ActualHeight)
            return;

        _dropActive = false;
        Mascot.Excited = false;
        Refresh();
    }

    private async void Island_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dropActive = false;
        Mascot.Excited = false;
        Refresh();

        if (!_settings.ShelfEnabled || e.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;

        var added = await _shelf.AddAsync(files);
        if (added > 0)
        {
            _activities.Find<NotificationActivity>()?.Post(
                new Toast(ToastKind.Good, "Download", Loc.T("shelf.added"), added.ToString(), Remember: false));
        }
    }
}
