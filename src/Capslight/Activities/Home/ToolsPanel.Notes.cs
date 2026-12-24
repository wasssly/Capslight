using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel
{
    // Блокнот: список заметок прямо на острове. Нажатие открывает заметку для правки, всё сохраняется само через
    // полсекунды после ввода и при уходе со вкладки; пустые заметки не остаются.
    private FrameworkElement BuildNotes()
    {
        var notes = NotesStore.Load();
        if (notes == null)
            return new TextBlock { Text = Loc.T("tools.notesError"), Foreground = Dim, TextWrapping = TextWrapping.Wrap };
        Note? current = null;
        Note? removed = null;
        var undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        Button undo = null!;
        var loading = false;

        // Переменные, которыми пользуются локальные функции, объявлены заранее: кнопки вызывают их при нажатии.
        TextBlock count = null!;
        StackPanel rows = null!;
        DispatcherTimer save = null!;
        var typing = false;

        var host = new Grid { Height = NotesBody };
        var listView = new Grid();
        var editView = new Grid { Visibility = Visibility.Collapsed };
        host.Children.Add(listView);
        host.Children.Add(editView);

        // ---- Редактор одной заметки ----
        var box = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.Ink(),
            CaretBrush = Theme.Ink(),
            FontSize = 13,
            Padding = new Thickness(12, 10, 12, 10)
        };

        var hint = new TextBlock
        {
            Text = Loc.T("tools.notesHint"),
            Foreground = Theme.Ink(0x80),
            FontSize = 13,
            IsHitTestVisible = false,
            Margin = new Thickness(14, 8, 14, 0)
        };

        var field = new Grid();
        field.Children.Add(box);
        field.Children.Add(hint);
        var frame = new Border { CornerRadius = new CornerRadius(12), Background = Theme.Ink(0x1F), Child = field };
        Grid.SetRow(frame, 1);

        var counter = new TextBlock { FontSize = 11, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var back = Chip(Loc.T("tools.noteBack"), "Back", () => CloseEditor());
        var copy = Chip(Loc.T("tools.notesCopy"), "Copy", () =>
        {
            if (box.Text.Length == 0)
                return;

            // Полное имя: рядом есть пространство имён Capslight.Activities.Clipboard.
            try
            {
                System.Windows.Clipboard.SetText(box.Text);
            }
            catch (System.Runtime.InteropServices.ExternalException ex)
            {
                Log.Write(ex, "ToolsPanel.NotesCopy"); // буфер занят другой программой
            }
        });
        var delete = Chip(Loc.T("tools.noteDelete"), "Trash", () => DeleteCurrent());
        foreach (var chip in new[] { back, copy, delete })
            chip.Height = 24;

        copy.Margin = new Thickness(0, 0, 6, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(copy);
        actions.Children.Add(delete);
        DockPanel.SetDock(actions, Dock.Right);
        DockPanel.SetDock(back, Dock.Left);

        var editHeader = new DockPanel { Height = 24, Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        editHeader.Children.Add(actions);
        editHeader.Children.Add(back);
        editHeader.Children.Add(counter);

        editView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        editView.Children.Add(editHeader);
        editView.Children.Add(frame);

        // ---- Список заметок ----
        count = new TextBlock { FontSize = 12, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
        var add = Chip(Loc.T("tools.noteNew"), null, () => OpenEditor(new Note()));
        add.Height = 24;
        DockPanel.SetDock(add, Dock.Right);
        var listHeader = new DockPanel { Height = 24, Margin = new Thickness(0, 0, 0, 6) };
        listHeader.Children.Add(add);
        undo = Chip(Loc.T("tools.undo"), null, () =>
        {
            if (removed == null)
                return;
            notes.Add(removed);
            NotesStore.Save(notes);
            HideUndo();
            RebuildList();
        });
        undo.Height = 24;
        undo.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(undo, Dock.Left);
        listHeader.Children.Add(undo);
        listHeader.Children.Add(count);
        undoTimer.Tick += (_, _) => HideUndo();

        void HideUndo()
        {
            undoTimer.Stop();
            removed = null;
            undo.Visibility = Visibility.Collapsed;
            count.Visibility = Visibility.Visible;
        }

        void RemoveNote(Note note)
        {
            if (!notes.Remove(note))
                return;
            NotesStore.Save(notes);
            removed = note;
            count.Visibility = Visibility.Collapsed;
            undo.Visibility = Visibility.Visible;
            undoTimer.Stop();
            undoTimer.Start();
        }

        rows = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rows
        };
        Grid.SetRow(scroll, 1);
        listView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listView.Children.Add(listHeader);
        listView.Children.Add(scroll);

        // ---- Сохранение ----
        save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };

        void Persist()
        {
            save.Stop();
            var note = current;
            if (note == null || note.Text == box.Text)
                return;

            note.Text = box.Text;
            note.Updated = DateTime.UtcNow;
            if (note.Text.Trim().Length > 0 && !notes.Contains(note))
                notes.Add(note);

            NotesStore.Save(notes);
        }

        save.Tick += (_, _) => Persist();

        void UpdateEditor()
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            counter.Text = box.Text.Length == 0 ? string.Empty : Loc.T("tools.chars", box.Text.Length);
        }

        box.TextChanged += (_, _) =>
        {
            UpdateEditor();
            if (loading)
                return;

            save.Stop();
            save.Start();
        };

        // Остров не активируется, чтобы не отбирать фокус у других программ: на время ввода окно берёт его себе.
        void EndTyping()
        {
            if (!typing)
                return;

            typing = false;
            Keyboard.ClearFocus();
            if (PresentationSource.FromVisual(this) is HwndSource source)
                NativeMethods.MakeNoActivateToolWindow(source.Handle);
        }

        box.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!typing && PresentationSource.FromVisual(this) is HwndSource source)
            {
                NativeMethods.AllowTyping(source.Handle);
                typing = true;
            }

            box.Focus();
            Keyboard.Focus(box);
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            EndTyping();
            if (save.IsEnabled)
                Persist();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                EndTyping();
            }
        };

        // ---- Переходы ----
        void RebuildList()
        {
            rows.Children.Clear();
            count.Text = notes.Count == 0 ? Loc.T("tools.notesNone") : Loc.T("tools.notesCount", notes.Count);

            foreach (var note in notes.OrderByDescending(n => n.Updated))
                rows.Children.Add(NoteRow(note, n => OpenEditor(n), n =>
                {
                    RemoveNote(n);
                    RebuildList();
                }));
        }

        void OpenEditor(Note note)
        {
            HideUndo();
            current = note;
            loading = true;
            box.Text = note.Text;
            box.CaretIndex = box.Text.Length;
            loading = false;
            UpdateEditor();
            listView.Visibility = Visibility.Collapsed;
            editView.Visibility = Visibility.Visible;
        }

        void CloseEditor()
        {
            Persist();
            var note = current;
            if (note != null && note.Text.Trim().Length == 0 && notes.Remove(note))
                NotesStore.Save(notes);

            current = null;
            EndTyping();
            RebuildList();
            editView.Visibility = Visibility.Collapsed;
            listView.Visibility = Visibility.Visible;
        }

        void DeleteCurrent()
        {
            save.Stop();
            var note = current;
            if (note != null)
            {
                note.Text = box.Text;
                if (!notes.Contains(note) && note.Text.Trim().Length > 0)
                    notes.Add(note);
                RemoveNote(note);
            }

            current = null;
            EndTyping();
            RebuildList();
            editView.Visibility = Visibility.Collapsed;
            listView.Visibility = Visibility.Visible;
        }

        // Уход с вкладки (или закрытие главной) не должен терять последние буквы и оставлять окно активируемым.
        _leave = () =>
        {
            Persist();
            var note = current;
            if (note != null && note.Text.Trim().Length == 0)
            {
                if (notes.Remove(note))
                    NotesStore.Save(notes);
            }
            HideUndo();
            EndTyping();
        };

        RebuildList();
        return host;
    }

    private static FrameworkElement NoteRow(Note note, Action<Note> open, Action<Note> remove)
    {
        var row = new Grid { Height = NoteRowHeight, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hover = new Border { CornerRadius = new CornerRadius(10), Background = Theme.Ink(0x14), Opacity = 0, IsHitTestVisible = false };
        Grid.SetColumnSpan(hover, 2);
        row.Children.Add(hover);
        row.MouseEnter += (_, _) => hover.Opacity = 1;
        row.MouseLeave += (_, _) => hover.Opacity = 0;

        var lines = note.Text.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var title = new TextBlock
        {
            Text = lines.Length > 0 ? lines[0] : Loc.T("tools.noteEmpty"),
            FontSize = 13,
            Foreground = Theme.Ink(),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var sub = new TextBlock
        {
            Text = lines.Length > 1 ? lines[1] : note.Updated.ToLocalTime().ToString("d MMM, HH:mm"),
            FontSize = 11,
            Foreground = Dim,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        text.Children.Add(title);
        text.Children.Add(sub);
        row.Children.Add(text);

        var trash = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand,
            ToolTip = Loc.T("tools.noteDelete"),
            Child = new IconView { Icon = "Trash", Width = 14, Height = 14, Fill = Theme.Ink(0x99), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        Grid.SetColumn(trash, 1);
        trash.MouseEnter += (_, _) => trash.Background = Theme.Ink(0x24);
        trash.MouseLeave += (_, _) => trash.Background = Brushes.Transparent;
        trash.MouseLeftButtonDown += (_, e) => e.Handled = true;
        trash.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            remove(note);
        };
        row.Children.Add(trash);

        // Нажатие на строку не должно доходить до острова: иначе он свернулся бы.
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            open(note);
        };

        return row;
    }
}
