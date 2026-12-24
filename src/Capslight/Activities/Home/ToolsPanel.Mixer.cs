using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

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
            {
                if (AppIcons.Count >= 96)
                    AppIcons.Remove(AppIcons.Keys.First());
                AppIcons[app.ExePath] = icon = ShellIcon.Get(app.ExePath);
            }

            return icon;
        }
    }
}
