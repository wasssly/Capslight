using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Activities.Home;
using Capslight.Activities.Music;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Menu;
using Capslight.Native;
using Capslight.Services;
using Microsoft.Win32;

namespace Capslight;

public partial class MainWindow : Window
{
    private const double HostWidth = 840;       // ширина Root в XAML
    private const double BubbleGap = 7;
    private const double MaxRadius = 40;
    private const double CompactLimit = 40;     // ниже этой высоты вид считается компактным

    private static readonly Size IdleSize = new(118, 34);
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(550);
    private static readonly TimeSpan BubbleLinger = TimeSpan.FromSeconds(2.5);

    private readonly AppSettings _settings;
    private readonly ActivityManager _activities;
    private readonly ShelfService _shelf;
    private readonly Func<Task> _applyModules;
    private DropView? _dropView;
    private IslandMenuView? _menuView;
    private IslandSettingsView? _settingsView;
    private bool _settingsOpened;

    private readonly ViewSwitcher _views;
    private IFaceRoom? _faceRoomView;
    private bool _quietMorph;   // ширина меняется под строку песни: «желе» формы выключено, как у Lumisense
    private string? _lastTrack;
    private readonly ViewSwitcher _bubbleViews;

    // Пружины острова. Размер, скругление, «надувание» от курсора, уход из экрана и выезд пузыря.
    private readonly Spring _w = new(IdleSize.Width);
    private readonly Spring _h = new(IdleSize.Height);
    private readonly Spring _r = new(IdleSize.Height / 2);
    private readonly Spring _scale = new(1);
    private readonly Spring _dragX = new(0);   // остров следует за курсором вбок (музыка)
    private readonly Spring _dragY = new(0);   // и тянется вниз, пока его тянут
    private readonly IslandGesture _gesture = new();
    private readonly Spring _offset = new(0);
    private readonly Spring _split = new(0);        // 0: пузырь спрятан за островом, 1: стоит рядом
    private readonly Spring _bubbleScale = new(1);

    // Форма острова: тело, обрезка содержимого и мостик к пузырю перерисовываются на каждом кадре.
    private readonly StreamGeometry _clip = new();
    private readonly StreamGeometry _pillShape = new();
    private readonly StreamGeometry _neck = new();
    private readonly SoftShadow _shadowFar;
    private readonly SoftShadow _shadowNear;
    private readonly RectangleGeometry _bubbleClip = new();
    private readonly Stopwatch _time = Stopwatch.StartNew();

    private readonly DispatcherTimer _watchTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _collapseTimer;

    private IntPtr _hwnd;
    private double _lastFrame;
    private bool _animating;

    private bool _expanded;
    private bool _menuOpen;
    private bool _settingsOpen;
    private bool _dropActive;
    private bool _hover;
    private bool _pressed;
    private Point _pressPoint;
    private bool _bubbleHover;
    private bool _bubblePressed;
    private bool _hiddenForFullscreen;
    private bool _expandOnNextPrimary;

    private Size _target = IdleSize;
    private FrameworkElement? _lastView;
    private IslandActivity? _lastPrimary;
    private IslandActivity? _resumeExpanded;
    private IslandActivity? _bubbleActivity;
    private bool _lastPrefersExpanded;
    private bool _compact = true;
    private bool _refreshing;
    private bool _refreshAgain;

    public MainWindow(AppSettings settings, ActivityManager activities, ShelfService shelf, Func<Task> applyModules)
    {
        InitializeComponent();
        UiStallProbe.Install(Dispatcher);

        // Тело острова задаётся из кода: общая кисть темы плавно меняет цвет (белый, обои).
        Pill.Fill = Theme.Body;
        Neck.Fill = Theme.Body;
        Bubble.Background = Theme.Body;

        _shadowFar = new SoftShadow(ShadowFar, spread: 54, depth: 22, maxAlpha: 0.40, layers: 14);
        _shadowNear = new SoftShadow(ShadowNear, spread: 14, depth: 5, maxAlpha: 0.45, layers: 6);

        _settings = settings;
        _activities = activities;
        _shelf = shelf;
        _applyModules = applyModules;

        _views = new ViewSwitcher(Host);
        _bubbleViews = new ViewSwitcher(BubbleBody);

        Root.Margin = new Thickness(0, RootTop(settings), 0, 0);
        Host.Clip = _clip;
        Pill.Data = _pillShape;
        Neck.Data = _neck;
        BubbleBody.Clip = _bubbleClip;
        Island.AllowDrop = true; // принимает ли остров файлы, решает настройка полки

        _scale.Tune(320, 20);
        _dragX.Tune(320, 24);
        _dragY.Tune(320, 22);
        _offset.Tune(260, 26);
        _r.Tune(300, 30);
        _split.Tune(260, 22);
        _bubbleScale.Tune(320, 20);

        _activities.StateChanged += Refresh;
        _activities.LayoutInvalidated += Refresh;
        _activities.ExpandRequested += OnExpandRequested;
        _activities.ActivityRemoved += OnActivityRemoved;

        // Раз в полсекунды: прячем остров при полноэкранном приложении и держим его поверх всех.
        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _watchTimer.Tick += (_, _) => Watch();
        _watchTimer.Start();

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hover && !_pressed && !_expanded && !_menuOpen && _activities.Primary?.CanExpand == true)
            {
                _expanded = true;
                Refresh();
            }
        };

        _collapseTimer = new DispatcherTimer { Interval = CollapseDelay };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (_pressed || _hover || _bubbleHover || KeepsOpen)
                return;

            Collapse();
        };

        Loaded += (_, _) => Intro();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.MakeNoActivateToolWindow(_hwnd);

        PositionWindow();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        AppActivator.InternalLaunch += OnInternalLaunch;
        // Уши стоят ровно на верхнем крае острова: отступ равен их высоте, а не числу из разметки (оно отвязывало уши при смене Room).
        Mascot.Margin = new Thickness(0, -MascotEars.Room, 0, 0);
        Face.Owner = Mascot;
        Mascot.Face = Face;
        Mascot.Kind = _settings.Mascot;
        SpectrumService.Beat += Mascot.Beat;
        SpectrumService.Eyes += Mascot.Levels;
        SyncTray();
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _activities.StateChanged -= Refresh;
        _activities.LayoutInvalidated -= Refresh;
        _activities.ExpandRequested -= OnExpandRequested;
        _activities.ActivityRemoved -= OnActivityRemoved;
        _watchTimer.Stop();
        _hoverTimer.Stop();
        _collapseTimer.Stop();
        CompositionTarget.Rendering -= OnFrame;
        AppActivator.InternalLaunch -= OnInternalLaunch;
        SpectrumService.Beat -= Mascot.Beat;
        SpectrumService.Eyes -= Mascot.Levels;
        _tray?.Dispose();
        _tray = null;
        base.OnClosed(e);
    }

    public void SetExpanded(bool expanded)
    {
        _resumeExpanded = null;
        _expanded = expanded && _activities.Primary?.CanExpand == true;
        Refresh();
    }

    private void OnExpandRequested(IslandActivity activity)
    {
        if (!activity.CanExpand)
            return;

        _menuOpen = false;

        if (ReferenceEquals(activity, _activities.Primary))
        {
            _expanded = true;
            Refresh();
            return;
        }

        _expandOnNextPrimary = true;
        _activities.Pinned = activity;
        ScheduleCollapse(BubbleLinger);
    }

    public void SetSettingsOpen(bool open)
    {
        if (open)
            OpenSettings();
        else
            CloseSettings();
    }

    public void SetMenuOpen(bool open)
    {
        if (open)
            OpenMenu();
        else
            CloseMenu();
    }

    private void PositionWindow()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        var monitors = MonitorHelper.GetMonitors();
        if (monitors.Count == 0)
            return;

        var index = Math.Clamp(_settings.MonitorIndex, 0, monitors.Count - 1);
        MonitorHelper.PlaceTopCenter(_hwnd, monitors[index]);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.InvokeAsync(PositionWindow); // событие приходит не из UI-потока

    // Размер окна в пикселях зависит от масштаба экрана, поэтому его нужно центрировать заново.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        PositionWindow();
        Animate();
    }

    private void Intro()
    {
        PositionWindow();
        _scale.Value = 0.3;
        _offset.Value = -50;
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(260)));
        Refresh();
    }

    private void Refresh()
    {
        // Активности могут сами просить пересчёт, пока мы выставляем им Presentation.
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            var guard = 0;
            do
            {
                _refreshAgain = false;
                RefreshCore();
            }
            while (_refreshAgain && ++guard < 4);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshCore()
    {
        var primary = _activities.Primary;
        var secondary = _activities.Secondary;

        if (_lastPrimary != primary && _pressed)
        {
            EndPress();
            if (Island.IsMouseCaptured)
                Island.ReleaseMouseCapture();
        }

        var hasExpanded = primary?.CanExpand == true;
        var prefersExpanded = primary?.PrefersExpanded == true && hasExpanded;

        if (!ReferenceEquals(primary, _lastPrimary) || (prefersExpanded && !_lastPrefersExpanded))
        {
            if (primary is { Id: "countdown", PrefersExpanded: true, KeepsIslandOpen: true })
                Mascot.Shake();
            else if (primary != null)
                Mascot.Poke();
            var transient = primary?.Id is "notifications" or "volume" or "brightness";
            if (transient && _expanded && _lastPrimary?.IsActive == true)
                _resumeExpanded = _lastPrimary;
            var resume = primary != null && primary == _resumeExpanded && primary.IsActive;
            _expanded = (prefersExpanded || _expandOnNextPrimary || resume) && hasExpanded;
            if (!transient)
                _resumeExpanded = null;
            if (resume && !_hover && !_menuOpen && !_settingsOpen)
                ScheduleCollapse(BubbleLinger);
            _expandOnNextPrimary = false;
            _hoverTimer.Stop();
        }

        _lastPrimary = primary;
        _lastPrefersExpanded = prefersExpanded;

        if (!hasExpanded)
            _expanded = false;

        var dropping = _dropActive && _settings.ShelfEnabled;
        var settings = _settingsOpen && !dropping;
        var menu = _menuOpen && !dropping && !settings;
        var showExpanded = _expanded && !dropping && !menu && !settings && hasExpanded;

        // Сначала сообщаем главному занятию, как оно показано: от этого зависит его размер.
        foreach (var activity in _activities.Activities)
        {
            if (ReferenceEquals(activity, secondary))
                continue;

            var covered = activity is MusicActivity or HomeActivity && (IsHidden || settings || menu || dropping);
            activity.Presentation = !covered && ReferenceEquals(activity, primary)
                ? (showExpanded ? Presentation.Expanded : Presentation.Compact)
                : Presentation.Hidden;
        }

        FrameworkElement? view;
        Size size;

        if (dropping)
        {
            view = _dropView ??= new DropView();
            size = _dropView.PreferredSize;
        }
        else if (settings)
        {
            view = _settingsView;
            size = IslandSettingsView.ViewSize;
        }
        else if (menu)
        {
            view = _menuView;
            size = _menuView!.PreferredSize;
        }
        else if (primary == null)
        {
            view = null;
            size = IdleSize;
        }
        else if (showExpanded)
        {
            view = primary.ExpandedView;
            size = primary.ExpandedSize;
        }
        else
        {
            view = primary.CompactView;
            size = primary.CompactSize;
        }

        // Ширину свёрнутого острова можно увеличить в настройках (на раскрытые виды это не влияет).
        if (size.Height < CompactLimit)
            size = new Size(size.Width + Math.Clamp(_settings.CompactExtraWidth, 0, 60), size.Height);

        if (view is MusicExpandedView player && view != _views.Current && !view.IsVisible)
            player.RevealControls();
        if (view is HomeView && view != _views.Current)
        {
            // Остаточный масштаб наведения размывает текст до остановки пружины.
            _scale.Snap(1);
            _views.MarkCalm(view);
        }
        _views.Show(view, size);
        SetShapeTarget(view, size);

        // Лицо талисмана лежит на теле острова: по центру пустого острова, у правого края рядом с часами или текстом песни.
        var faceSlot = FaceSlot.Hidden;
        if (Mascot.Kind != "None" && !dropping && !settings && !menu && !showExpanded && size.Height < CompactLimit)
        {
            if (primary == null)
                faceSlot = FaceSlot.Center;
            else if (primary is HomeActivity or MusicActivity)
                faceSlot = FaceSlot.Side;
        }

        Mascot.Slot = faceSlot;
        Face.Show(faceSlot != FaceSlot.Hidden);

        var roomView = faceSlot == FaceSlot.Side ? primary?.CompactView as IFaceRoom : null;
        if (!ReferenceEquals(roomView, _faceRoomView))
        {
            _faceRoomView?.SetFaceRoom(false);
            _faceRoomView = roomView;
        }

        roomView?.SetFaceRoom(true);

        // Пузырь есть только рядом с компактным островом.
        var bubbleShown = secondary?.BubbleView != null && !dropping && !menu && !settings && !showExpanded && size.Height < CompactLimit;
        if (secondary != null)
            secondary.Presentation = bubbleShown && !IsHidden ? Presentation.Bubble : Presentation.Hidden;

        if (bubbleShown)
        {
            ShowBubble(secondary!);
            _split.Target = 1;
        }
        else
        {
            _split.Target = 0;
        }

        SetTargets();
    }

    private void Watch()
    {
        var fullscreen = (_settings.HideWhenFullscreen || _settings.GameMode) && NativeMethods.IsFullscreenAppRunning();
        var hide = _settings.HideWhenFullscreen && fullscreen;
        GameMode.Set(_settings.GameMode && fullscreen);
        Motion.Refresh();

        if (hide != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = hide;
            Refresh();
        }

        if (!hide && _hwnd != IntPtr.Zero)
            NativeMethods.KeepTopmost(_hwnd);
    }

    private void OpenMenu()
    {
        var rows = _activities.Activities.SelectMany(a => a.MenuRows).ToList();
        if (_menuView == null)
        {
            _menuView = new IslandMenuView();
            _views.MarkCalm(_menuView);
        }
        _menuView.Rebuild(rows, () => OpenSettings(), AppRestart.Run, () => Application.Current.Shutdown(), CloseMenu);
        _menuOpen = true;
        _scale.Snap(1);
        Refresh();
    }

    private void CloseMenu()
    {
        if (!_menuOpen)
            return;

        _menuOpen = false;
        Refresh();
    }

    // WPF требует поток окна. Разносим подготовку по разным свободным тактам после анимации запуска.
    internal void PreparePanels()
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1.5) };
        var home = _activities.Find<HomeActivity>();
        var steps = new Queue<(string Name, Action Run)>();
        if (home != null)
        {
            steps.Enqueue(("главная", () => home.PrepareLayout()));
            steps.Enqueue(("инструменты", () => _ = home.Tools));
            steps.Enqueue(("стиль главной", () => home.PrepareHeader()));
            steps.Enqueue(("данные главной", () => _ = home.ExpandedView));
            steps.Enqueue(("шапка главной", () => home.PrepareLayout().ApplyHeaderTemplate()));
            steps.Enqueue(("часы", () => home.PrepareLayout().MeasureClock(home.ExpandedSize)));
            steps.Enqueue(("разметка главной", () => home.ExpandedView.Measure(home.ExpandedSize)));
        }

        steps.Enqueue(("настройки", () =>
        {
            var view = SettingsView();
            foreach (var step in view.PrepareRoot())
                steps.Enqueue(step);
            steps.Enqueue(("разметка настроек", () => view.Measure(IslandSettingsView.ViewSize)));
            steps.Enqueue(("буфер обмена", () => _ = _activities.Find<Activities.Clipboard.ClipboardActivity>()?.ExpandedView));
        }));

        var started = Stopwatch.StartNew();
        var longest = TimeSpan.Zero;
        var slowest = string.Empty;
        var timings = new List<string>();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsLoaded || _settingsOpened || started.Elapsed > TimeSpan.FromSeconds(30))
                return;

            // Пустая очередь не гарантирует, что предыдущая отрисовка уложилась в кадр.
            if (UiStallProbe.RecentlyStalled || _pressed || _dropActive || _hover || _expanded || _menuOpen || _settingsOpen)
            {
                timer.Interval = TimeSpan.FromMilliseconds(500);
                timer.Start();
                return;
            }

            try
            {
                var begin = Stopwatch.GetTimestamp();
                var step = steps.Dequeue();
                step.Run();
                var elapsed = Stopwatch.GetElapsedTime(begin);
                timings.Add($"{step.Name} {elapsed.TotalMilliseconds:0.#}");
                if (elapsed > longest)
                {
                    longest = elapsed;
                    slowest = step.Name;
                }

                if (steps.Count == 0)
                {
                    Log.Write($"Этапы панелей (мс): {string.Join("; ", timings)}");
                    Log.Write($"Подготовка панелей: самый долгий этап «{slowest}» {longest.TotalMilliseconds:0} мс");
                    return;
                }

                timer.Interval = TimeSpan.FromMilliseconds(elapsed.TotalMilliseconds > 40 ? 800 : 120);
                timer.Start();
            }
            catch (Exception ex)
            {
                Log.Write(ex, "MainWindow.PreparePanels");
            }
        };
        timer.Start();
    }

    private IslandSettingsView SettingsView()
    {
        if (_settingsView != null)
            return _settingsView;

        _settingsView = new IslandSettingsView(_settings, ApplySettings, CloseSettings,
            () => _activities.Find<MusicActivity>());
        _views.MarkCalm(_settingsView);
        return _settingsView;
    }

    private void OpenSettings(string? page = null)
    {
        _menuOpen = false;
        _settingsOpen = true;
        var view = SettingsView();
        _settingsOpened = true;
        view.OpenRoot();
        Refresh();

        if (page != null)
            view.OpenPage(page);
    }

    // Записи с адресом «capslight:…» (например, уведомление об обновлении) ведут внутрь программы.
    private void OnInternalLaunch(string path)
    {
        switch (path)
        {
            case "settings/updates":
                Dispatcher.BeginInvoke(() =>
                {
                    SetHiddenByUser(false);
                    OpenSettings("updates");
                });
                break;
            case "screenshot":
                Dispatcher.BeginInvoke(TakeScreenshot);
                break;
            case "record":
                Dispatcher.BeginInvoke(ToggleRecording);
                break;
        }
    }

    private void CloseSettings()
    {
        if (!_settingsOpen)
            return;

        _settingsOpen = false;
        Refresh();
    }

    private void ApplySettings()
    {
        Motion.Refresh();
        Loc.Init(_settings.Language);            // язык: подписанные виды обновят тексты сами
        PositionWindow();
        Root.Margin = new Thickness(0, RootTop(_settings), 0, 0);
        Mascot.Kind = _settings.Mascot;
        Watch();
        SyncTray();
        _activities.Find<HomeActivity>()?.RefreshModules();
        _ = ApplyModulesAsync();
        Refresh(); // размер и ширина острова из настроек применяются сразу
    }

    private async Task ApplyModulesAsync()
    {
        try
        {
            await _applyModules();               // включает и выключает модули
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MainWindow.ApplyModules");
        }
    }

    private void OnActivityRemoved(IslandActivity activity)
    {
        // Чтение свойств создало бы даже ни разу не показанные виды.
        if (activity is MusicActivity or Activities.Countdown.CountdownActivity or Activities.Clipboard.ClipboardActivity)
        {
            _views.ForgetContext(activity);
            _bubbleViews.ForgetContext(activity);
            Refresh();
            return;
        }

        _views.Forget(activity.CompactView);
        _views.Forget(activity.ExpandedView);
        _bubbleViews.Forget(activity.BubbleView);
        Refresh();
    }
}
