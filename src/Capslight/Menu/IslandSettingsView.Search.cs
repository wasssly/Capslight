using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Native;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    private bool _typing;

    // Закрытые настройки не должны оставлять окно активируемым.
    private void InitializeSearch()
    {
        Unloaded += (_, _) => EndTyping();
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false && !_busy)
                EndTyping();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.OriginalSource is TextBox)
                return;
            e.Handled = true;
            if (_stack.Count > 1)
                Pop();
            else
                EndTyping();
        };
        GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is not Button button || !_content.IsAncestorOf(button) ||
                Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) || Mouse.LeftButton == MouseButtonState.Pressed)
                return;
            var top = button.TransformToAncestor(_content).Transform(new Point()).Y;
            if (top < _offset || top + button.ActualHeight > _offset + _viewport.ActualHeight)
                SetOffset(SnapToPixels(top - _viewport.ActualHeight / 3));
        };
    }

    // Поиск по настройкам: пока в поле есть текст, вместо разделов корня показывается список найденного,
    // строка списка открывает страницу, где настройка лежит.
    private UIElement SearchBox(StackPanel sections, StackPanel results)
    {
        var placeholder = new TextBlock
        {
            Text = Loc.T("settings.search"),
            FontSize = 14,
            Foreground = Theme.Ink(0x80),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(36, 0, 12, 0)
        };

        var icon = new IconView
        {
            Icon = "Search",
            Width = 16,
            Height = 16,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            IsHitTestVisible = false
        };

        var grid = new Grid { Background = Brushes.Transparent, Cursor = Cursors.IBeam, Focusable = true };
        System.Windows.Automation.AutomationProperties.SetName(grid, placeholder.Text);
        grid.Children.Add(placeholder);
        grid.Children.Add(icon);

        // Создаём редактор только при первом щелчке или переходе с клавиатуры.
        void StartSearch()
        {
            if (!grid.Focusable)
                return;

            var box = CreateSearchEditor(placeholder, sections, results);
            grid.Children.Insert(0, box);
            grid.Focusable = false;
            BeginTyping(box);
        }

        grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!grid.Focusable)
                return;
            e.Handled = true;
            StartSearch();
        };
        grid.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus == grid)
                StartSearch();
        };

        return new Border
        {
            Height = 38,
            CornerRadius = new CornerRadius(12),
            Background = Theme.Ink(0x1F),
            Margin = new Thickness(0, 4, 0, 0),
            Child = grid
        };
    }

    private TextBox CreateSearchEditor(TextBlock placeholder, StackPanel sections, StackPanel results)
    {
        var box = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.Ink(),
            CaretBrush = Theme.Ink(),
            FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(36, 0, 12, 0),
            MaxLength = 40
        };

        System.Windows.Automation.AutomationProperties.SetName(box, placeholder.Text);
        box.TextChanged += (_, _) =>
        {
            placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowResults(box.Text, sections, results);
        };

        // Остров не активируется, чтобы не отбирать фокус у других программ: на время ввода окно берёт его себе.
        box.PreviewMouseLeftButtonDown += (_, _) => BeginTyping(box);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(box.Text))
            {
                e.Handled = box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                return;
            }
            if (e.Key is Key.Escape or Key.Enter)
            {
                e.Handled = true;
                if (e.Key == Key.Escape)
                    box.Clear();

                EndTyping();
            }
        };

        return box;
    }

    private void ShowResults(string query, StackPanel sections, StackPanel results)
    {
        results.Children.Clear();
        var searching = query.Trim().Length > 0;
        sections.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        results.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;

        if (searching)
        {
            var hits = SettingsIndex.Search(query);
            if (hits.Count == 0)
            {
                results.Children.Add(new TextBlock
                {
                    Text = Loc.T("settings.searchNone"),
                    FontSize = 13,
                    Foreground = Theme.Ink(0x80),
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 40, 0, 0)
                });
            }
            else
            {
                Section(results, Loc.T("settings.searchFound"));
                results.Children.Add(Card(hits.Select(hit => NavRow(hit.Title, null, hit.PageId, hit.Path, fromSearch: true)).ToArray()));
            }
        }

        UpdateLayout();
        SetOffset(0);
    }

    private void BeginTyping(TextBox box)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            NativeMethods.AllowTyping(source.Handle);
            _typing = true;
        }

        box.Focus();
        Keyboard.Focus(box);
    }

    private void EndTyping()
    {
        if (!_typing)
            return;

        _typing = false;
        Keyboard.ClearFocus();
        if (PresentationSource.FromVisual(this) is HwndSource source)
            NativeMethods.MakeNoActivateToolWindow(source.Handle);
    }
}
