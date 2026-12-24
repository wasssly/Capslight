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

// Вкладки «Микшер» и «Заметки» панели главной.
internal sealed partial class ToolsPanel
{
    private const int MixerRows = 3;
    private const double MixerRowHeight = 48;
    private const double MixerHeader = 34;      // переключатель вида и отступ под ним
    private const double MixerColumn = 72;      // ширина столбца в вертикальном виде
    private static readonly Dictionary<string, ImageSource?> AppIcons = new();

    // Громкость по приложениям: значок (клик отключает звук), название, ползунок и процент. Колесо над ползунком
    // меняет громкость на 5 %. Порядок приложений постоянный (по названию), набор обновляется раз в секунду.
    // Два вида: список строк и вертикальные ползунки, как в системном микшере.
    private FrameworkElement BuildMixer()
    {
        var root = new StackPanel();

        // Переменные, которыми пользуются локальные функции, объявлены до кнопок: кнопки вызывают их при нажатии.
        Button list = null!;
        Button vertical = null!;
        var rows = new List<MixerRow>();
        var signature = string.Empty;
        var showVertical = _settings.MixerVertical;

        list = Chip(Loc.T("tools.mixerList"), null, () => SetMixerView(false));
        vertical = Chip(Loc.T("tools.mixerVertical"), null, () => SetMixerView(true));
        foreach (var chip in new[] { list, vertical })
        {
            chip.Height = 24;
            chip.Margin = new Thickness(0);
            chip.Padding = new Thickness(12, 0, 12, 0);
        }

        var switcher = new Border
        {
            CornerRadius = new CornerRadius(13),
            Background = Theme.Ink(0x1A),
            Padding = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, MixerHeader - 28),
            Height = 28,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { list, vertical } }
        };
        root.Children.Add(switcher);

        var empty = new TextBlock
        {
            Text = Loc.T("tools.mixerEmpty"),
            Foreground = Dim,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var stack = new StackPanel();
        var columns = new StackPanel { Orientation = Orientation.Horizontal };
        var listScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = MixerRows * MixerRowHeight,
            Content = stack
        };
        var columnScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Height = MixerRows * MixerRowHeight,
            Content = columns
        };

        // Колесо над списком листает его, над столбцами листает вбок: ползунки сами забирают колесо себе.
        columnScroll.PreviewMouseWheel += (_, e) =>
        {
            if (e.Handled)
                return;

            columnScroll.ScrollToHorizontalOffset(columnScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        };

        var body = new Grid { Height = MixerRows * MixerRowHeight };
        body.Children.Add(listScroll);
        body.Children.Add(columnScroll);
        body.Children.Add(empty);
        root.Children.Add(body);

        void SetMixerView(bool value)
        {
            if (value == showVertical)
                return;

            showVertical = value;
            _settings.MixerVertical = value;
            _settings.Save();
            signature = string.Empty; // строки собираются заново в другом виде
            _tick?.Invoke();
            Mark();
        }

        void Mark()
        {
            list.Background = showVertical ? Brushes.Transparent : Theme.Ink(0x40);
            vertical.Background = showVertical ? Theme.Ink(0x40) : Brushes.Transparent;
            list.Foreground = showVertical ? TabIdle : Theme.Ink();
            vertical.Foreground = showVertical ? Theme.Ink() : TabIdle;
        }

        Mark();

        _leave = AudioMixer.Release;
        _tick = () =>
        {
            var apps = AudioMixer.Snapshot();
            empty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            listScroll.Visibility = showVertical || apps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            columnScroll.Visibility = showVertical && apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var next = string.Join("|", apps.Select(app => app.ProcessName)) + (showVertical ? "#v" : "#l");
            if (next != signature)
            {
                signature = next;
                stack.Children.Clear();
                columns.Children.Clear();
                rows.Clear();

                foreach (var app in apps)
                {
                    var row = new MixerRow(app, showVertical);
                    rows.Add(row);
                    (showVertical ? (Panel)columns : stack).Children.Add(row.Root);
                }
            }
            else
            {
                for (var i = 0; i < rows.Count; i++)
                    rows[i].Refresh(apps[i]);
            }
        };

        return root;
    }

    private sealed class MixerRow
    {
        private readonly string _process;
        private readonly Image _icon;
        private readonly TextBlock _percent;
        private readonly ColumnDefinition _fill = new() { Width = new GridLength(0.01, GridUnitType.Star) };
        private readonly ColumnDefinition _rest = new() { Width = new GridLength(100, GridUnitType.Star) };
        private readonly RowDefinition _fillRow = new() { Height = new GridLength(0.01, GridUnitType.Star) };
        private readonly RowDefinition _restRow = new() { Height = new GridLength(100, GridUnitType.Star) };
        private readonly bool _vertical;
        private readonly Border _bar;
        private double _volume;
        private bool _muted;
        private bool _dragging;
        private long _lastWrite;

        public FrameworkElement Root { get; }

        public MixerRow(MixerApp app, bool vertical)
        {
            _process = app.ProcessName;
            _vertical = vertical;

            _icon = new Image { Width = 26, Height = 26, Cursor = Cursors.Hand, ToolTip = app.Title, Source = IconFor(app) };
            _icon.MouseLeftButtonUp += (_, _) =>
            {
                _muted = !_muted;
                AudioMixer.SetMuted(_process, _muted);
                Apply();
            };

            var name = new TextBlock
            {
                Text = app.Title,
                FontSize = 12.5,
                Foreground = Theme.Ink(),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var track = new Grid();
            Border back;
            if (_vertical)
            {
                // Вертикальный ползунок: пустая часть сверху, заполненная снизу.
                track.Width = 8;
                track.RowDefinitions.Add(_restRow);
                track.RowDefinitions.Add(_fillRow);
                back = new Border { CornerRadius = new CornerRadius(4), Background = Theme.Ink(0x33) };
                Grid.SetRowSpan(back, 2);
                track.Children.Add(back);
                _bar = new Border { CornerRadius = new CornerRadius(4), Background = Theme.Ink(0xE6) };
                Grid.SetRow(_bar, 1);
                track.Children.Add(_bar);
            }
            else
            {
                track.Height = 8;
                track.ColumnDefinitions.Add(_fill);
                track.ColumnDefinitions.Add(_rest);
                back = new Border { CornerRadius = new CornerRadius(4), Background = Theme.Ink(0x33) };
                Grid.SetColumnSpan(back, 2);
                track.Children.Add(back);
                _bar = new Border { CornerRadius = new CornerRadius(4), Background = Theme.Ink(0xE6) };
                track.Children.Add(_bar);
            }

            // Область нажатия заметно шире самой полоски: попасть мышью в 8 пикселей неудобно.
            var hit = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            if (_vertical)
            {
                hit.Width = 28;
                hit.Height = 66;
            }
            else
            {
                hit.Height = 20;
            }

            hit.Children.Add(track);
            hit.MouseLeftButtonDown += (_, e) =>
            {
                _dragging = hit.CaptureMouse();
                SetFrom(hit, e);
                e.Handled = true;
            };
            hit.MouseMove += (_, e) =>
            {
                if (_dragging && e.LeftButton == MouseButtonState.Pressed)
                    SetFrom(hit, e);
            };
            hit.LostMouseCapture += (_, _) =>
            {
                if (_dragging)
                    AudioMixer.SetVolume(_process, (float)_volume);
                _dragging = false;
            };
            hit.MouseLeftButtonUp += (_, _) => hit.ReleaseMouseCapture();
            hit.MouseWheel += (_, e) =>
            {
                Set(_volume + (e.Delta > 0 ? 0.05 : -0.05));
                e.Handled = true;
            };

            _percent = new TextBlock
            {
                FontSize = 12,
                Foreground = Dim,
                VerticalAlignment = VerticalAlignment.Center
            };

            FrameworkElement grid;
            if (_vertical)
            {
                // Столбец: процент, вертикальный ползунок, значок (клик отключает звук) и название под ним.
                _percent.TextAlignment = TextAlignment.Center;
                _percent.Margin = new Thickness(0, 0, 0, 4);
                _icon.Width = _icon.Height = 24;
                _icon.Margin = new Thickness(0, 6, 0, 3);
                _icon.HorizontalAlignment = HorizontalAlignment.Center;
                name.FontSize = 11;
                name.Foreground = Dim;
                name.TextAlignment = TextAlignment.Center;
                name.Margin = new Thickness(4, 0, 4, 0);

                var column = new StackPanel { Width = MixerColumn };
                column.Children.Add(_percent);
                column.Children.Add(hit);
                column.Children.Add(_icon);
                column.Children.Add(name);
                grid = column;
            }
            else
            {
                _percent.Width = 40;
                _percent.TextAlignment = TextAlignment.Right;

                // Название над ползунком: оно занимает всю ширину и не обрезается соседними колонками.
                var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
                middle.Children.Add(name);
                middle.Children.Add(hit);

                var row = new Grid { Height = MixerRowHeight };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(_icon);
                Grid.SetColumn(middle, 1);
                row.Children.Add(middle);
                Grid.SetColumn(_percent, 2);
                row.Children.Add(_percent);
                grid = row;
            }

            Root = grid;
            _volume = app.Volume;
            _muted = app.Muted;
            Apply();
        }

        // Значения от системы не затирают ползунок, пока его тянут.
        public void Refresh(MixerApp app)
        {
            if (_dragging)
                return;

            _volume = app.Volume;
            _muted = app.Muted;
            Apply();
        }

        private void SetFrom(FrameworkElement hit, MouseEventArgs e)
        {
            var position = e.GetPosition(hit);
            Set(_vertical
                ? 1 - position.Y / Math.Max(1, hit.ActualHeight)
                : position.X / Math.Max(1, hit.ActualWidth));
        }

        private void Set(double volume)
        {
            _volume = Math.Clamp(volume, 0, 1);
            if (_muted && _volume > 0)
            {
                _muted = false;
                AudioMixer.SetMuted(_process, false);
            }

            var now = Environment.TickCount64;
            if (!_dragging || now - _lastWrite >= 25)
            {
                AudioMixer.SetVolume(_process, (float)_volume);
                _lastWrite = now;
            }
            Apply();
        }

        private void Apply()
        {
            var percent = Math.Clamp(_volume * 100, 0, 100);
            _fill.Width = new GridLength(Math.Max(percent, 0.01), GridUnitType.Star);
            _rest.Width = new GridLength(Math.Max(100 - percent, 0.01), GridUnitType.Star);
            _fillRow.Height = new GridLength(Math.Max(percent, 0.01), GridUnitType.Star);
            _restRow.Height = new GridLength(Math.Max(100 - percent, 0.01), GridUnitType.Star);
            _percent.Text = _muted ? "×" : $"{percent:0}%";
            _icon.Opacity = _muted ? 0.35 : 1;
            _bar.Opacity = _muted ? 0.35 : 1;
        }

        private static ImageSource? IconFor(MixerApp app)
        {
            if (app.ExePath == null)
                return null;

            if (!AppIcons.TryGetValue(app.ExePath, out var icon))
                AppIcons[app.ExePath] = icon = ShellIcon.Get(app.ExePath);

            return icon;
        }
    }

    // Блокнот: список заметок прямо на острове. Нажатие открывает заметку для правки, всё сохраняется само через
    // полсекунды после ввода и при уходе со вкладки; пустые заметки не остаются.
    private FrameworkElement BuildNotes()
    {
        var notes = NotesStore.Load();
        Note? current = null;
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
        listHeader.Children.Add(count);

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
            if (note == null)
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
                    notes.Remove(n);
                    NotesStore.Save(notes);
                    RebuildList();
                }));
        }

        void OpenEditor(Note note)
        {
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
            if (note != null && notes.Remove(note))
                NotesStore.Save(notes);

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
                notes.Remove(note);

            NotesStore.Save(notes);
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
