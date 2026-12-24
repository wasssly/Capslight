using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel : UserControl
{
    public const double PanelHeight = TabsBar + 76;

    /// <summary>Вкладка «Уведомления» выше остальных: в ней нужен список, а не пара плиток.</summary>
    public const double NotificationsHeight = TabsBar + 208;

    private const double TabsBar = 62;
    private const double StatCardHeight = 66;
    private const double StatGap = 8;
    private const int WindowRows = 4;
    private const double WindowRowHeight = 46;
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

    private const int QuickColumns = 3, QuickRows = 2;
    private const int QuickPerPage = QuickColumns * QuickRows;
    private const double QuickCell = 149, QuickRow = 50;
    private const double QuickWidth = QuickCell * QuickColumns;
    private const double IndicatorHeight = 24;
    private const double QuickHeight = TabsBar + QuickRows * QuickRow + IndicatorHeight;

    // Плитки: «залитые» состояния. Плитка белая, когда функция включена, и прозрачная серая, когда нет или состояние неизвестно.
    private static Brush TileIdle => Vertical(Theme.InkColor(0x2A), Theme.InkColor(0x17));
    private static Brush TileActive => Theme.IsLight
        ? Vertical(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x1E), Color.FromArgb(0xFF, 0x3A, 0x3A, 0x3C))
        : Vertical(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0xE4, 0xE4, 0xE9));
    private static Brush TabIdle => Theme.Ink(0x99);

    private readonly Border _thumb = new();
    private readonly TranslateTransform _thumbMove = new();

    private readonly UniformGrid _strip = new() { Rows = 1, Margin = new Thickness(3) };

    private Action<bool, string?>? _setMute;
    private Action<bool, string?>? _setWifi;
    private int _stateTicks;

    private Action? _tick;
    private int _tab;
    private Action? _leave;

    /// <summary>Высота панели для выбранной вкладки; остров подстраивает под неё свою высоту.</summary>
    public double CurrentHeight { get; private set; } = QuickHeight;

    public event Action? HeightChanged;
    private int _alarmHour = 7;
    private int _alarmMinute;
    private string? _windowsSignature;

    public ToolsPanel(AppSettings settings)
    {
        _settings = settings;
        Height = CurrentHeight;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var strip = new Grid { Height = TabsBar - 12 };
        strip.Children.Add(new Border { CornerRadius = new CornerRadius(17), Background = Theme.Ink(0x14) });
        _thumb.HorizontalAlignment = HorizontalAlignment.Left;
        _thumb.Margin = new Thickness(3);
        _thumb.CornerRadius = new CornerRadius(14);
        _thumb.Background = Theme.Ink(0x2A);
        _thumb.RenderTransform = _thumbMove;
        strip.Children.Add(_thumb);
        strip.Children.Add(_strip);

        var tabs = new (string Name, string Icon, string? Short)[]
        {
            ("tools.quick", "Bolt", null), ("tools.system", "Cpu", null), ("tools.windows", "Monitor", null),
            ("tools.alarms", "Alarm", "tools.alarmTab"), ("tools.notifications", "Bell", "tools.alertsTab"),
            ("tools.mixer", "Sliders", null), ("tools.notes", "Clipboard", null)
        };
        var labels = new TextBlock[tabs.Length];
        for (var i = 0; i < tabs.Length; i++)
        {
            var index = i;
            var tab = Chip(string.Empty, null, () => { if (_tab != index) ShowTab(index); });
            tab.Focusable = true;
            tab.Background = Brushes.Transparent;
            tab.Height = 44;
            tab.Margin = tab.Padding = new Thickness(0);
            var icon = new IconView { Icon = tabs[i].Icon, Width = 18, Height = 18 };
            icon.SetBinding(IconView.FillProperty, new Binding("Foreground") { Source = tab });
            labels[i] = new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            tab.Content = new StackPanel { Children = { icon, labels[i] } };
            _tabs.Add(tab);
            _strip.Children.Add(tab);
        }

        void UpdateLabels()
        {
            for (var i = 0; i < tabs.Length; i++)
            {
                var tab = _tabs[i];
                var name = Loc.T(tabs[i].Name);
                tab.ToolTip = name;
                System.Windows.Automation.AutomationProperties.SetName(tab, name);
                labels[i].Text = Loc.T(tabs[i].Short ?? tabs[i].Name);
            }
        }

        UpdateLabels();
        _strip.SizeChanged += (_, _) => MoveThumb(false);
        _strip.MouseWheel += (_, e) =>
        {
            var next = Math.Clamp(_tab - Math.Sign(e.Delta), 0, _tabs.Count - 1);
            if (next != _tab)
                ShowTab(next);
            e.Handled = true;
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
            UpdateLabels();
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

    private static Action BindTyping(TextBox box)
    {
        var typing = false;
        // Остров не активируется, чтобы не отбирать фокус у других программ: на время ввода окно берёт его себе.
        void EndTyping()
        {
            if (!typing)
                return;

            typing = false;
            Keyboard.ClearFocus();
            if (PresentationSource.FromVisual(box) is HwndSource source)
                NativeMethods.MakeNoActivateToolWindow(source.Handle);
        }

        box.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!typing && PresentationSource.FromVisual(box) is HwndSource source)
            {
                NativeMethods.AllowTyping(source.Handle);
                typing = true;
            }

            box.Focus();
            Keyboard.Focus(box);
        };
        box.LostKeyboardFocus += (_, _) => EndTyping();
        return EndTyping;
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
