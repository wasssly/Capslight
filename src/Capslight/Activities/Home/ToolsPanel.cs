using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

/// <summary>
/// Вкладки «Быстро», «Система», «Окна», «Будильники» и «Уведомления». Собирается кодом, чтобы не плодить разметку;
/// пока панель не видна, её таймер стоит.
/// </summary>
internal sealed class ToolsPanel : UserControl
{
    public const double PanelHeight = 118;

    /// <summary>Вкладка «Уведомления» выше остальных: в ней нужен список, а не пара плиток.</summary>
    public const double NotificationsHeight = 250;

    private readonly AppSettings _settings;
    private readonly SystemStats _stats = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Grid _page = new();
    private readonly List<Button> _tabs = new();

    // Вкладка не уже SegmentMinWidth и шире подписи на SegmentPadding: длинные названия («Уведомления») видны целиком.
    private const double SegmentMinWidth = 72;
    private const double SegmentPadding = 24;
    private const double TabArrowSize = 26;
    private const double TabArrowGap = 6;

    // Ячейка плитки быстрых действий и число плиток на странице: 5 ячеек по 76 пикселей плюс две стрелки по 28 помещаются в панель.
    private const double QuickCell = 76;
    private const int QuickPerPage = 5;

    // Плитки: «залитые» состояния. Плитка белая, когда функция включена, и прозрачная серая, когда нет или состояние неизвестно.
    private static Brush TileIdle => Vertical(Theme.InkColor(0x2A), Theme.InkColor(0x17));
    private static Brush TileActive => Theme.IsLight
        ? Vertical(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x1E), Color.FromArgb(0xFF, 0x3A, 0x3A, 0x3C))
        : Vertical(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0xE4, 0xE4, 0xE9));
    private static Brush TabIdle => Theme.Ink(0x99);

    private readonly Border _thumb = new();
    private readonly TranslateTransform _thumbMove = new();

    // Полоса вкладок листается, если не помещается: стрелки по бокам и колесо мыши.
    private readonly Grid _tabViewport = new() { Height = 30, ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Grid _tabTrack = new() { Height = 30 };
    private readonly TranslateTransform _trackMove = new();
    private readonly Button _tabBack;
    private readonly Button _tabForward;
    private double[] _tabLeft = Array.Empty<double>();
    private double[] _tabWidth = Array.Empty<double>();
    private double _tabOffset;

    private Action<bool, string?>? _setMute;
    private Action<bool, string?>? _setWifi;
    private int _stateTicks;

    private Action? _tick;
    private int _tab;
    private Action? _leave;

    /// <summary>Высота панели для выбранной вкладки; остров подстраивает под неё свою высоту.</summary>
    public double CurrentHeight { get; private set; } = PanelHeight;

    public event Action? HeightChanged;
    private int _alarmHour = 7;
    private int _alarmMinute;
    private string _windowsSignature = string.Empty;

    public ToolsPanel(AppSettings settings)
    {
        _settings = settings;
        Height = CurrentHeight;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Вкладки как сегментный переключатель: общая капсула и «ползунок», который скользит к выбранной вкладке.
        // Так вкладки не путаются с плитками и кнопками действий.
        var names = new[] { "tools.quick", "tools.system", "tools.windows", "tools.alarms", "tools.notifications" };
        _tabViewport.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(15),
            Background = Theme.Ink(0x1A)
        });

        _thumb.Height = 26;
        _thumb.HorizontalAlignment = HorizontalAlignment.Left;
        _thumb.VerticalAlignment = VerticalAlignment.Center;
        _thumb.CornerRadius = new CornerRadius(13);
        _thumb.Background = Theme.Ink(0x40);
        _thumb.RenderTransform = _thumbMove;
        _tabTrack.Children.Add(_thumb);

        var labels = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < names.Length; i++)
        {
            var index = i;
            var tab = Chip(Loc.T(names[i]), null, () => ShowTab(index));
            tab.Tag = names[i];
            tab.Background = Brushes.Transparent;
            tab.Height = 26;
            tab.Margin = new Thickness(0);
            _tabs.Add(tab);
            labels.Children.Add(tab);
        }

        _tabTrack.Children.Add(labels);
        _tabTrack.RenderTransform = _trackMove;

        // Canvas не обрезает полосу по своей ширине: иначе при сдвиге справа оставалась бы пустота. Обрезает Clip полосы.
        var trackHost = new Canvas();
        trackHost.Children.Add(_tabTrack);
        _tabViewport.Children.Add(trackHost);
        _tabViewport.SizeChanged += (_, e) =>
            _tabViewport.Clip = new RectangleGeometry(new Rect(e.NewSize), 15, 15);
        _tabViewport.MouseWheel += (_, e) =>
        {
            ScrollTabs(_tabOffset + (e.Delta < 0 ? 60 : -60));
            e.Handled = true;
        };

        _tabBack = PagerArrow("Back", Loc.T("tools.prev"), TabArrowSize);
        _tabForward = PagerArrow("Forward", Loc.T("tools.next"), TabArrowSize);
        foreach (var arrow in new[] { _tabBack, _tabForward })
            arrow.VerticalAlignment = VerticalAlignment.Center;

        _tabBack.Margin = new Thickness(0, 0, TabArrowGap, 0);
        _tabForward.Margin = new Thickness(TabArrowGap, 0, 0, 0);
        _tabBack.Click += (_, _) => StepTabs(-1);
        _tabForward.Click += (_, _) => StepTabs(1);

        var strip = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.Children.Add(_tabBack);
        Grid.SetColumn(_tabViewport, 1);
        strip.Children.Add(_tabViewport);
        Grid.SetColumn(_tabForward, 2);
        strip.Children.Add(_tabForward);
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
                LayoutTabs(e.NewSize.Width);
        };

        _page.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_page, 1);
        root.Children.Add(strip);
        root.Children.Add(_page);
        Content = root;

        _timer.Tick += (_, _) => _tick?.Invoke();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                ShowTab(_tab);
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };

        Loc.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            foreach (var tab in _tabs)
                tab.Content = Loc.T((string)tab.Tag);

            _tabBack.ToolTip = Loc.T("tools.prev");
            _tabForward.ToolTip = Loc.T("tools.next");
            LayoutTabs(ActualWidth);
            ShowTab(_tab);
        });
    }

    private static Brush Dim => Application.Current?.TryFindResource("Dim") as Brush ?? Brushes.Gray;

    private void ShowTab(int index)
    {
        _leave?.Invoke();
        _leave = null;

        _tab = index;
        _tick = null;
        _windowsSignature = string.Empty;

        var height = index == 4 ? NotificationsHeight : PanelHeight;
        if (height != CurrentHeight)
        {
            CurrentHeight = height;
            Height = height;
            HeightChanged?.Invoke();
        }

        for (var i = 0; i < _tabs.Count; i++)
            _tabs[i].Foreground = i == index ? Theme.Ink() : TabIdle;

        MoveThumb(animate: true);
        RevealTab(index);

        _page.Children.Clear();
        _page.Children.Add(index switch
        {
            0 => BuildQuick(),
            1 => BuildSystem(),
            2 => BuildWindows(),
            3 => BuildAlarms(),
            _ => BuildNotifications()
        });

        _tick?.Invoke();
    }

    // Ширина вкладок по подписям; полоса между стрелками, и если подписи в неё не помещаются, она листается.
    private void LayoutTabs(double available)
    {
        if (available <= 0 || _tabs.Count == 0)
            return;

        _tabLeft = new double[_tabs.Count];
        _tabWidth = new double[_tabs.Count];
        var x = 2.0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var text = _tabs[i].Content as string;
            var textWidth = Math.Ceiling(TextMeasure.Width(text, 12, FontWeights.SemiBold));
            _tabWidth[i] = Math.Max(SegmentMinWidth, textWidth + SegmentPadding);
            _tabLeft[i] = x;
            _tabs[i].Width = _tabWidth[i];
            x += _tabWidth[i];
        }

        var total = x + 2;
        _tabTrack.Width = total;

        _tabViewport.Width = Math.Max(0, Math.Min(total, available - 2 * (TabArrowSize + TabArrowGap)));

        MoveThumb(animate: false);
        ScrollTabs(_tabOffset, animate: false);
        RevealTab(_tab, animate: false);
    }

    private double TabOverflow => double.IsNaN(_tabTrack.Width) || double.IsNaN(_tabViewport.Width)
        ? 0
        : Math.Max(0, _tabTrack.Width - _tabViewport.Width);

    private void MoveThumb(bool animate)
    {
        if (_tab >= _tabLeft.Length)
            return;

        var x = _tabLeft[_tab];
        var width = _tabWidth[_tab];
        if (!animate || Motion.Reduced)
        {
            _thumbMove.BeginAnimation(TranslateTransform.XProperty, null);
            _thumb.BeginAnimation(WidthProperty, null);
            _thumbMove.X = x;
            _thumb.Width = width;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _thumbMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Motion.Ms(260)) { EasingFunction = ease });
        _thumb.BeginAnimation(WidthProperty, new DoubleAnimation(width, Motion.Ms(260)) { EasingFunction = ease });
    }

    private void ScrollTabs(double offset, bool animate = true)
    {
        _tabOffset = Math.Clamp(offset, 0, TabOverflow);
        _tabBack.Opacity = _tabOffset <= 0.5 ? 0.3 : 1;
        _tabForward.Opacity = _tabOffset >= TabOverflow - 0.5 ? 0.3 : 1;

        if (!animate || Motion.Reduced)
        {
            _trackMove.BeginAnimation(TranslateTransform.XProperty, null);
            _trackMove.X = -_tabOffset;
            return;
        }

        _trackMove.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-_tabOffset, Motion.Ms(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // Стрелка показывает следующую вкладку, которая обрезана или не видна, целиком у края полосы.
    private void StepTabs(int direction)
    {
        var view = _tabViewport.Width;
        if (direction > 0)
        {
            for (var i = 0; i < _tabLeft.Length; i++)
            {
                var right = _tabLeft[i] + _tabWidth[i] + 2;
                if (right > _tabOffset + view + 0.5)
                {
                    ScrollTabs(right - view);
                    return;
                }
            }
        }
        else
        {
            for (var i = _tabLeft.Length - 1; i >= 0; i--)
            {
                var left = _tabLeft[i] - 2;
                if (left < _tabOffset - 0.5)
                {
                    ScrollTabs(left);
                    return;
                }
            }
        }
    }

    private void RevealTab(int index, bool animate = true)
    {
        if (index >= _tabLeft.Length)
            return;

        var left = _tabLeft[index] - 2;
        var right = _tabLeft[index] + _tabWidth[index] + 2;
        if (left < _tabOffset)
            ScrollTabs(left, animate);
        else if (right > _tabOffset + _tabViewport.Width)
            ScrollTabs(right - _tabViewport.Width, animate);
    }

    // Уведомления: история того, что показывал остров. Список обновляется, пока вкладка открыта.
    private FrameworkElement BuildNotifications()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var count = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Ink(0x99),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        var clear = Chip(Loc.T("tools.clear"), null, NotificationHistory.Clear);
        clear.Height = 24;
        clear.HorizontalAlignment = HorizontalAlignment.Right;

        var list = new StackPanel();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Content = list };
        Grid.SetRow(scroll, 1);
        root.Children.Add(count);
        root.Children.Add(clear);
        root.Children.Add(scroll);

        void Rebuild()
        {
            list.Children.Clear();
            var entries = NotificationHistory.Entries;
            count.Text = entries.Count == 0 ? string.Empty : Loc.T("history.count", entries.Count);
            clear.Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (entries.Count == 0)
            {
                list.Children.Add(new TextBlock
                {
                    Text = Loc.T("history.empty"),
                    FontSize = 13,
                    Foreground = Theme.Ink(0x80),
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 60, 0, 0)
                });
                return;
            }

            foreach (var entry in entries.Take(60))
                list.Children.Add(HistoryRow(entry));
        }

        Rebuild();
        System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, _) => Rebuild();
        NotificationHistory.Entries.CollectionChanged += changed;
        _leave = () => NotificationHistory.Entries.CollectionChanged -= changed;
        return root;
    }

    // Строка истории: значок или картинка, заголовок, пояснение и время. Клик открывает то, к чему относилось уведомление.
    private static FrameworkElement HistoryRow(NotificationEntry entry)
    {
        var tint = entry.Kind switch
        {
            ToastKind.Good => Color.FromRgb(0x30, 0xD1, 0x58),
            ToastKind.Warning => Color.FromRgb(0xFF, 0xD6, 0x0A),
            ToastKind.Critical => Color.FromRgb(0xFF, 0x45, 0x3A),
            _ => Theme.InkRgb
        };

        FrameworkElement icon;
        if (entry.Cover != null)
        {
            icon = new Image { Source = entry.Cover, Width = 30, Height = 30, Clip = new EllipseGeometry(new Point(15, 15), 15, 15) };
        }
        else
        {
            var disc = new Grid { Width = 30, Height = 30 };
            disc.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x33, tint.R, tint.G, tint.B)) });
            disc.Children.Add(new IconView { Icon = entry.Icon, Width = 16, Height = 16, Fill = new SolidColorBrush(tint) });
            icon = disc;
        }

        icon.VerticalAlignment = VerticalAlignment.Center;

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        text.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink(),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var second = string.IsNullOrWhiteSpace(entry.Detail) ? entry.Source : entry.Detail;
        if (!string.IsNullOrWhiteSpace(second))
        {
            text.Children.Add(new TextBlock
            {
                Text = second,
                FontSize = 12,
                Foreground = Theme.Ink(0x99),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }

        var time = new TextBlock
        {
            Text = NotificationHistory.TimeText(entry.Time),
            FontSize = 11,
            Foreground = Theme.Ink(0x80),
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid { Margin = new Thickness(6, 0, 6, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(time, 2);
        grid.Children.Add(time);

        var row = new Border
        {
            Height = 46,
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            Child = grid,
            ToolTip = string.Join("\n", new[] { entry.Title, entry.Detail, entry.Source, NotificationHistory.TimeText(entry.Time) }
                .Where(line => !string.IsNullOrWhiteSpace(line)))
        };

        row.MouseEnter += (_, _) => row.Background = Theme.Ink(0x14);
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        if (!string.IsNullOrWhiteSpace(entry.Launch))
        {
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) => AppActivator.Launch(entry.Launch);
        }

        return row;
    }

    // Быстро: круглые плитки как в Control Center. Звук и Wi-Fi показывают настоящее состояние (белая плитка = включено),
    // остальные запускают нужное окно Windows и выглядят нейтрально.
    private FrameworkElement BuildQuick()
    {
        var tiles = new List<FrameworkElement>
        {
            Tile(Loc.T("tools.mute"), "VolumeUp", () =>
            {
                WindowList.PressKey(0xAD);
                _ = Task.Delay(250).ContinueWith(_ => RefreshQuickState());
            }, out _setMute),
            Tile(Loc.T("tools.wifi"), "WifiOff", () => AppActivator.Launch("ms-availablenetworks:"), out _setWifi),
            Tile(Loc.T("tools.bluetooth"), "Headphones", () => AppActivator.Launch("ms-settings:bluetooth"), out _),
            Tile(Loc.T("tools.screenshot"), "Monitor", () => AppActivator.Launch("ms-screenclip:"), out _),
            Tile(Loc.T("tools.nightlight"), "Bolt", () => AppActivator.Launch("ms-settings:nightlight"), out _),
            Tile(Loc.T("tools.focus"), "Bell", () => AppActivator.Launch("ms-settings:quiethours"), out _),
            Tile(Loc.T("tools.lock"), "Power", WindowList.Lock, out _),
            Tile(Loc.T("tools.settings"), "Settings", () => AppActivator.Launch("ms-settings:"), out _),
            Tile(Loc.T("tools.taskmgr"), "Cpu", () => AppActivator.Launch("taskmgr.exe"), out _)
        };

        // Состояние читается раз в две секунды, пока видна вкладка (таймер панели стоит, когда она скрыта).
        _stateTicks = 0;
        _tick = () =>
        {
            if (_stateTicks++ % 2 == 0)
                RefreshQuickState();
        };

        return BuildPager(tiles);
    }

    // Плитки листаются: стрелки по бокам, колесо мыши и перетаскивание курсором. На странице QuickPerPage плиток,
    // ячейка QuickCell пикселей, чтобы подпись помещалась целиком. Последняя страница упирается в конец списка, пустых мест нет.
    private static FrameworkElement BuildPager(List<FrameworkElement> tiles)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var tile in tiles)
        {
            tile.Width = QuickCell;
            strip.Children.Add(tile);
        }

        var move = new TranslateTransform();
        strip.RenderTransform = move;

        var viewport = new Grid
        {
            Width = QuickCell * QuickPerPage,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top
        };
        viewport.Children.Add(strip);

        var total = QuickCell * tiles.Count;
        var span = viewport.Width;
        var maxOffset = Math.Max(0, total - span);
        var pages = (int)Math.Ceiling(tiles.Count / (double)QuickPerPage);
        var page = 0;

        var back = PagerArrow("Back", Loc.T("tools.prev"));
        var forward = PagerArrow("Forward", Loc.T("tools.next"));

        double OffsetOf(int p) => -Math.Min(p * span, maxOffset);

        void GoTo(int target, bool animate = true)
        {
            page = Math.Clamp(target, 0, pages - 1);
            back.Opacity = page == 0 ? 0.3 : 1;
            forward.Opacity = page == pages - 1 ? 0.3 : 1;

            var to = OffsetOf(page);
            if (animate)
            {
                move.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(to, Motion.Ms(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.X = to;
            }
        }

        back.Click += (_, _) => GoTo(page - 1);
        forward.Click += (_, _) => GoTo(page + 1);

        viewport.MouseWheel += (_, e) =>
        {
            GoTo(page + (e.Delta < 0 ? 1 : -1));
            e.Handled = true;
        };

        // Перетаскивание: пока курсор ведёт плитки, они едут следом; отпускание дальше 50 пикселей листает страницу.
        // Простой клик по плитке остаётся кликом: захват мыши включается только после сдвига на 8 пикселей.
        Point? down = null;
        double startOffset = 0;
        var dragging = false;

        viewport.PreviewMouseLeftButtonDown += (_, e) =>
        {
            down = e.GetPosition(viewport);
            startOffset = OffsetOf(page);
            dragging = false;
        };

        viewport.PreviewMouseMove += (_, e) =>
        {
            if (down is not { } start || e.LeftButton != MouseButtonState.Pressed)
                return;

            var shift = e.GetPosition(viewport).X - start.X;
            if (!dragging && Math.Abs(shift) > 8)
            {
                dragging = true;
                viewport.CaptureMouse();
            }

            if (dragging)
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.X = Math.Clamp(startOffset + shift, -maxOffset - 40, 40);
            }
        };

        viewport.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (down is null)
                return;

            var wasDragging = dragging;
            down = null;
            dragging = false;
            if (!wasDragging)
                return;

            viewport.ReleaseMouseCapture();
            var shift = move.X - startOffset;
            GoTo(shift < -50 ? page + 1 : shift > 50 ? page - 1 : page);
            e.Handled = true; // отпускание после перетаскивания не считается нажатием на плитку
        };

        GoTo(0, animate: false);

        var layout = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(back);
        Grid.SetColumn(viewport, 1);
        layout.Children.Add(viewport);
        Grid.SetColumn(forward, 2);
        layout.Children.Add(forward);
        return layout;
    }

    // Круглая стрелка листания рядом с плитками: стоит на уровне кружков (52 px), а не подписей.
    private static Button PagerArrow(string icon, string tip, double size = 28)
    {
        var disc = new Grid { Width = size, Height = size };
        disc.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Theme.Ink(0x1F) });
        disc.Children.Add(new IconView { Icon = icon, Width = size / 2, Height = size / 2, Fill = Theme.Ink() });

        return new Button
        {
            Style = Application.Current?.TryFindResource("RoundButton") as Style,
            Content = disc,
            Width = size,
            Height = size,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 0, 0)
        };
    }

    // COM и сеть опрашиваются в пуле потоков, чтобы не задерживать интерфейс; результат применяется в UI-потоке.
    private void RefreshQuickState()
    {
        _ = Task.Run(() => (QuickState.IsMuted(), QuickState.WifiConnected())).ContinueWith(task =>
        {
            if (task.IsFaulted)
                return;

            var (muted, wifi) = task.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (_tab != 0)
                    return;

                _setMute?.Invoke(muted == true, muted == true ? "VolumeOff" : "VolumeUp");
                _setWifi?.Invoke(wifi, wifi ? "Wifi" : "WifiOff");
            });
        });
    }

    // Плитка: круглая кнопка с иконкой и короткая подпись под ней. setState заливает плитку и меняет иконку.
    private static FrameworkElement Tile(string label, string icon, Action click, out Action<bool, string?> setState)
    {
        var glyph = new IconView { Icon = icon, Width = 22, Height = 22, Fill = Theme.Ink() };
        var button = new Button
        {
            Style = Application.Current?.TryFindResource("TileButton") as Style,
            Content = glyph,
            ToolTip = label
        };
        button.Click += (_, _) => click();

        // При смене состояния плитка коротко «подпрыгивает», как отклик на нажатие.
        var scale = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = scale;
        bool? last = null;

        var text = new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            Foreground = TabIdle,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = QuickCell - 2,
            Margin = new Thickness(0, 5, 0, 0)
        };

        setState = (active, iconOverride) =>
        {
            if (last is bool before && before != active)
            {
                var bump = new DoubleAnimation(1.14, 1, Motion.Ms(420))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, bump);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, bump);
            }

            last = active;
            button.Background = active ? TileActive : TileIdle;
            glyph.Fill = active ? Theme.InkInverse : Theme.Ink();
            glyph.Icon = iconOverride ?? icon;
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(button);
        stack.Children.Add(text);
        return stack;
    }

    // Вертикальный градиент сверху вниз.
    private static Brush Vertical(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, 90);
        brush.Freeze();
        return brush;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private FrameworkElement BuildSystem()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cells = new List<Action<string, double>>();
        for (var i = 0; i < 6; i++)
        {
            var cell = Meter(out var set);
            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            grid.Children.Add(cell);
            cells.Add(set);
        }

        _tick = () =>
        {
            _stats.Update();
            _ = BluetoothBattery.RefreshAsync();

            cells[0]($"{Loc.T("tools.cpu")} {_stats.Cpu:0}%", _stats.Cpu);
            cells[1]($"{Loc.T("tools.ram")} {_stats.Memory:0}%", _stats.Memory);
            cells[2]($"{Loc.T("tools.disk")} {_stats.DiskLabel} {_stats.Disk:0}%", _stats.Disk);

            var speed = _stats.NetDownKb >= 1024 ? $"{_stats.NetDownKb / 1024:0.0} {Loc.T("tools.mbs")}" : $"{_stats.NetDownKb:0} {Loc.T("tools.kbs")}";
            cells[3]($"{Loc.T("tools.net")} ↓ {speed}", Math.Min(100, _stats.NetDownKb / 10240 * 100));

            var devices = BluetoothBattery.Cached;
            for (var i = 0; i < 2; i++)
            {
                if (i < devices.Count)
                    cells[4 + i]($"{Shorten(devices[i].Name)} {devices[i].Percent}%", devices[i].Percent);
                else
                    cells[4 + i](i == 0 && devices.Count == 0 ? Loc.T("tools.noBt") : string.Empty, 0);
            }
        };

        return grid;
    }

    private static string Shorten(string name) => name.Length <= 22 ? name : name[..21] + "…";

    private static FrameworkElement Meter(out Action<string, double> set)
    {
        var host = new StackPanel { Margin = new Thickness(0, 0, 14, 5) };
        var label = new TextBlock { FontSize = 11, Foreground = Dim, Height = 15 };

        var track = new Grid { Height = 4, Margin = new Thickness(0, 2, 0, 0) };
        var fill = new ColumnDefinition { Width = new GridLength(0.01, GridUnitType.Star) };
        var rest = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
        track.ColumnDefinitions.Add(fill);
        track.ColumnDefinitions.Add(rest);

        var back = new Border { CornerRadius = new CornerRadius(2), Background = Theme.Ink(0x33) };
        Grid.SetColumnSpan(back, 2);
        track.Children.Add(back);
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Theme.Ink(0xE6) });

        host.Children.Add(label);
        host.Children.Add(track);

        set = (text, percent) =>
        {
            label.Text = text;
            track.Visibility = text.Length == 0 ? Visibility.Hidden : Visibility.Visible;
            percent = Math.Clamp(percent, 0, 100);
            fill.Width = new GridLength(Math.Max(percent, 0.01), GridUnitType.Star);
            rest.Width = new GridLength(Math.Max(100 - percent, 0.01), GridUnitType.Star);
        };

        return host;
    }

    private FrameworkElement BuildWindows()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var desktop = Chip(Loc.T("tools.showDesktop"), "Monitor", WindowList.ShowDesktop);
        desktop.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(desktop);

        var list = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = list
        };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);

        _tick = () =>
        {
            var windows = WindowList.Enumerate(8);
            var signature = string.Join("|", windows.Select(w => w.Handle + w.Title));
            if (signature == _windowsSignature)
                return;

            _windowsSignature = signature;
            list.Children.Clear();

            foreach (var window in windows)
            {
                var item = window;
                var chip = Chip(Trim(item.Title, 18), null, () => AppActivator.Bring(item.Handle));
                chip.Margin = new Thickness(2, 0, 2, 4);
                chip.ToolTip = item.Title + "\n" + Loc.T("tools.windowHint");
                chip.Content = WindowContent(item);
                chip.MouseRightButtonUp += (_, e) =>
                {
                    WindowList.Close(item.Handle);
                    e.Handled = true;
                };

                list.Children.Add(chip);
            }
        };

        return grid;
    }

    private static FrameworkElement WindowContent(OpenWindow window)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (window.Icon != null)
            row.Children.Add(new Image { Source = window.Icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0) });

        row.Children.Add(new TextBlock { Text = Trim(window.Title, 18), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static string Trim(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private FrameworkElement BuildAlarms()
    {
        var host = new StackPanel();

        var hour = new TextBlock { Text = $"{_alarmHour:00}", Width = 26, TextAlignment = TextAlignment.Center, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Ink(), VerticalAlignment = VerticalAlignment.Center };
        var minute = new TextBlock { Text = $"{_alarmMinute:00}", Width = 26, TextAlignment = TextAlignment.Center, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Ink(), VerticalAlignment = VerticalAlignment.Center };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Chip("−", null, () => { _alarmHour = (_alarmHour + 23) % 24; hour.Text = $"{_alarmHour:00}"; }));
        row.Children.Add(hour);
        row.Children.Add(Chip("+", null, () => { _alarmHour = (_alarmHour + 1) % 24; hour.Text = $"{_alarmHour:00}"; }));
        row.Children.Add(new TextBlock { Text = ":", Foreground = Dim, FontSize = 15, Margin = new Thickness(6, 0, 6, 2), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Chip("−", null, () => { _alarmMinute = (_alarmMinute + 55) % 60; minute.Text = $"{_alarmMinute:00}"; }));
        row.Children.Add(minute);
        row.Children.Add(Chip("+", null, () => { _alarmMinute = (_alarmMinute + 5) % 60; minute.Text = $"{_alarmMinute:00}"; }));

        var add = Chip(Loc.T("tools.addAlarm"), "Alarm", AddAlarm);
        add.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(add);
        host.Children.Add(row);

        var list = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        string[] alarms;
        lock (_settings.Alarms)
            alarms = _settings.Alarms.ToArray();

        if (alarms.Length == 0)
        {
            list.Children.Add(new TextBlock { Text = Loc.T("tools.noAlarms"), Foreground = Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        }

        foreach (var alarm in alarms)
        {
            var time = alarm;
            var chip = Chip($"{time}  ✕", null, () => RemoveAlarm(time));
            chip.ToolTip = Loc.T("tools.removeAlarm");
            list.Children.Add(chip);
        }

        host.Children.Add(list);
        return host;
    }

    private void AddAlarm()
    {
        var time = $"{_alarmHour:00}:{_alarmMinute:00}";
        lock (_settings.Alarms)
        {
            if (!_settings.Alarms.Contains(time))
            {
                _settings.Alarms.Add(time);
                _settings.Alarms.Sort(StringComparer.Ordinal);
            }
        }

        _settings.Save();
        ShowTab(3);
    }

    private void RemoveAlarm(string time)
    {
        lock (_settings.Alarms)
            _settings.Alarms.Remove(time);

        _settings.Save();
        ShowTab(3);
    }

    private static Button Chip(string text, string? icon, Action click)
    {
        var button = new Button
        {
            Style = Application.Current?.TryFindResource("ChipButton") as Style,
            Padding = new Thickness(10, 0, 10, 0),
            Focusable = false
        };

        if (icon == null)
        {
            button.Content = text;
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new IconView { Icon = icon, Width = 14, Height = 14 });
            row.Children.Add(new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            button.Content = row;
        }

        button.Click += (_, _) => click();
        return button;
    }
}
