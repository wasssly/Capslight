using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel : UserControl
{
    public const double PanelHeight = 118;

    /// <summary>Вкладка «Уведомления» выше остальных: в ней нужен список, а не пара плиток.</summary>
    public const double NotificationsHeight = 250;

    // Высота вкладки = полоса вкладок с отступом (42) + её содержимое целиком, чтобы ничего не обрезалось.
    private const double TabsBar = 42;
    private const double StatCardHeight = 66;
    private const double StatGap = 8;
    private const int WindowRows = 4;
    private const double WindowRowHeight = 34;
    private const double DesktopRow = 34;
    private const double NotesBody = 154;
    private const double NoteRowHeight = 40;

    public const double SystemHeight = TabsBar + 2 * StatCardHeight + StatGap;
    public const double WindowsHeight = TabsBar + DesktopRow + WindowRows * WindowRowHeight;
    public const double MixerHeight = TabsBar + MixerHeader + MixerRows * MixerRowHeight;

    /// <summary>Высота вкладки «Заметки»: поле ввода и строка с кнопками.</summary>
    public const double NotesHeight = TabsBar + NotesBody;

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
        var names = new[]
        {
            "tools.quick", "tools.system", "tools.windows", "tools.alarms", "tools.notifications", "tools.mixer",
            "tools.notes"
        };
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
                _leave?.Invoke();
                _leave = null;
                _tick = null;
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
