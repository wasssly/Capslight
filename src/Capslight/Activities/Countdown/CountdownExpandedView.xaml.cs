using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Capslight.Core;
using Capslight.Native;

namespace Capslight.Activities.Countdown;

public partial class CountdownExpandedView : UserControl
{
    private CountdownActivity? _activity;
    private bool _keyboard;

    public CountdownExpandedView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loc.Changed += RebuildChips;
    }

    private CountdownActivity? Activity => DataContext as CountdownActivity;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_activity != null)
        {
            _activity.PropertyChanged -= OnActivityChanged;
            _activity.PresetsChanged -= RebuildChips;
        }

        _activity = e.NewValue as CountdownActivity;
        if (_activity != null)
        {
            _activity.PropertyChanged += OnActivityChanged;
            _activity.PresetsChanged += RebuildChips;
        }

        RebuildChips();
    }

    // Плашки пресетов и названий подсвечивают то, что выбрано сейчас.
    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CountdownActivity.SetupSeconds) or nameof(CountdownActivity.SetupName)
            or nameof(CountdownActivity.NameSuggestions))
        {
            RebuildChips();
        }
    }

    private void RebuildChips()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(RebuildChips);
            return;
        }

        SuggestPanel.Children.Clear();
        PresetPanel.Children.Clear();
        if (_activity == null)
            return;

        PresetRow.Height = new GridLength(_activity.PresetRows() * 32 + 6);

        foreach (var name in _activity.NameSuggestions.Take(4))
        {
            var picked = string.Equals(_activity.SetupName, name, StringComparison.OrdinalIgnoreCase);
            var chip = MakeChip(name, picked, () => _activity.PickSuggestion(name));
            chip.Margin = new Thickness(0, 0, 6, 0);
            SuggestPanel.Children.Add(chip);
        }

        foreach (var preset in _activity.Presets.ToList())
        {
            var selected = preset.Seconds == _activity.SetupSeconds
                           && (string.IsNullOrWhiteSpace(preset.Name)
                               || string.Equals(preset.Name.Trim(), _activity.SetupName?.Trim(), StringComparison.OrdinalIgnoreCase));
            var chip = MakeChip(CountdownActivity.PresetLabel(preset), selected, () => _activity.UsePreset(preset));
            chip.Margin = new Thickness(2, 2, 2, 2);
            chip.MouseRightButtonUp += (_, args) =>
            {
                args.Handled = true;
                _activity.RemovePreset(preset);
            };
            PresetPanel.Children.Add(chip);
        }
    }

    private static Button MakeChip(string text, bool selected, Action click)
    {
        var chip = new Button
        {
            Style = Application.Current?.TryFindResource("ChipButton") as Style,
            Content = text,
            Height = 28,
            Background = selected ? Theme.Ink(0xE6) : Theme.Ink(0x1F),
            Foreground = selected ? Theme.InkInverse : Theme.Ink()
        };
        chip.Click += (_, _) => click();
        return chip;
    }

    // ---- Клавиатура: окну нужен фокус только на время ввода ---------------------------------------------

    // Остров не активируется, чтобы не отбирать фокус у других программ. Пока вводится название или время,
    // окно берёт фокус, а после ввода снова становится «неактивируемым».
    private void BeginKeyboard(TextBox box)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            NativeMethods.AllowTyping(source.Handle);
            _keyboard = true;
        }

        box.Focus();
        Keyboard.Focus(box);
    }

    private void EndKeyboard()
    {
        if (!_keyboard)
            return;

        _keyboard = false;
        Keyboard.ClearFocus();
        if (PresentationSource.FromVisual(this) is HwndSource source)
            NativeMethods.MakeNoActivateToolWindow(source.Handle);
    }

    // Название
    private void NameBox_PreviewMouseDown(object sender, MouseButtonEventArgs e) => BeginKeyboard(NameBox);

    private void NameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndKeyboard();

    private void NameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            EndKeyboard();
            Activity?.StartFromSetting();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndKeyboard();
        }
    }

    // Время: клик по цифрам начинает набор, цифры вводятся справа налево (2, 5, 0, 0 дают 25:00).
    private void Digits_Click(object sender, MouseButtonEventArgs e)
    {
        if (Activity == null)
            return;

        BeginKeyboard(TimeBox);
        Activity.BeginTyping();
        e.Handled = true;
    }

    private void TimeBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = true;
        foreach (var ch in e.Text)
            Activity?.TypeDigit(ch);
    }

    private void TimeBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back:
                Activity?.Backspace();
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                EndKeyboard();
                Activity?.StartFromSetting();
                break;
            case Key.Escape:
                e.Handled = true;
                Activity?.EndTyping(false);
                EndKeyboard();
                break;
            case Key.Space:
                e.Handled = true;
                break;
        }
    }

    private void TimeBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Activity?.EndTyping(true);
        EndKeyboard();
    }

    // ---- Выбор времени ------------------------------------------------------------------------------------

    private void Minutes_MouseEnter(object sender, MouseEventArgs e) => Activity?.SetWheelTarget(false);

    private void Seconds_MouseEnter(object sender, MouseEventArgs e) => Activity?.SetWheelTarget(true);

    private void MinutesUp_Click(object sender, RoutedEventArgs e) => Activity?.AdjustMinutes(1);

    private void MinutesDown_Click(object sender, RoutedEventArgs e) => Activity?.AdjustMinutes(-1);

    private void SecondsUp_Click(object sender, RoutedEventArgs e) => Activity?.AdjustSeconds(1);

    private void SecondsDown_Click(object sender, RoutedEventArgs e) => Activity?.AdjustSeconds(-1);

    private void Start_Click(object sender, RoutedEventArgs e) => Activity?.StartFromSetting();

    private void SavePreset_Click(object sender, RoutedEventArgs e) => Activity?.SaveAsPreset();

    private void Back_Click(object sender, RoutedEventArgs e) => Activity?.CancelSetting();

    private void NewTimer_Click(object sender, RoutedEventArgs e) => Activity?.BeginSetting();

    // ---- Действия в строках списка -----------------------------------------------------------------------

    private static CountdownItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as CountdownItem;

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Activity?.TogglePause(item);
    }

    private void AddMinute_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Activity?.AddMinute(item);
    }

    private void Snooze_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Activity?.Snooze(item, 5);
    }

    private void Again_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Activity?.Again(item);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Activity?.Remove(item);
    }
}
