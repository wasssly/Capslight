using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Activities.Home;
using Capslight.Activities.Music;
using Capslight.Activities.Notifications;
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
    private const double PullToExpand = 28;     // насколько надо потянуть вниз, чтобы остров раскрылся
    private const double CompactLimit = 40;     // ниже этой высоты вид считается компактным

    private static readonly Size IdleSize = new(118, 34);
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(550);
    private static readonly TimeSpan BubbleLinger = TimeSpan.FromSeconds(2.5);

    private readonly AppSettings _settings;
    private readonly ActivityManager _activities;
    private readonly ShelfService _shelf;
    private readonly Func<Task> _applyModules;
    private readonly DropView _dropView = new();
    private readonly IslandMenuView _menuView = new();
    private readonly IslandSettingsView _settingsView;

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
    private bool _dragMoved;
    private bool _gestureDone;   // жест уже сработал на лету: отпускание кнопки ничего не делает
    private bool _wasDragged;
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
    private long _pressTime;
    private bool _bubbleHover;
    private bool _bubblePressed;
    private bool _hiddenForFullscreen;
    private bool _expandOnNextPrimary;

    private Size _target = IdleSize;
    private FrameworkElement? _lastView;
    private IslandActivity? _lastPrimary;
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

        _settingsView = new IslandSettingsView(settings, ApplySettings, CloseSettings,
            () => _activities.Find<MusicActivity>());
        _views = new ViewSwitcher(Host);
        _bubbleViews = new ViewSwitcher(BubbleBody);
        _views.MarkCalm(_settingsView);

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
            if (_hover && !_expanded && !_menuOpen && _activities.Primary?.ExpandedView != null)
            {
                _expanded = true;
                Refresh();
            }
        };

        _collapseTimer = new DispatcherTimer { Interval = CollapseDelay };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (_hover || _bubbleHover || KeepsOpen)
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
        _expanded = expanded && _activities.Primary?.ExpandedView != null;
        Refresh();
    }

    private void OnExpandRequested(IslandActivity activity)
    {
        if (activity.ExpandedView == null)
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

        var hasExpanded = primary?.ExpandedView != null;
        var prefersExpanded = primary?.PrefersExpanded == true && hasExpanded;

        if (!ReferenceEquals(primary, _lastPrimary) || (prefersExpanded && !_lastPrefersExpanded))
        {
            if (primary != null)
                Mascot.Poke(); // на острове что-то новое: талисман встрепенулся
            _expanded = (prefersExpanded || _expandOnNextPrimary) && hasExpanded;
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

            activity.Presentation = ReferenceEquals(activity, primary)
                ? (showExpanded ? Presentation.Expanded : Presentation.Compact)
                : Presentation.Hidden;
        }

        FrameworkElement? view;
        Size size;

        if (dropping)
        {
            view = _dropView;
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
            size = _menuView.PreferredSize;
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
            secondary.Presentation = bubbleShown ? Presentation.Bubble : Presentation.Hidden;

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

    // Рост с лёгким перелётом, сжатие уверенное; смена строки текста скользит без отскока.
    private void SetShapeTarget(FrameworkElement? view, Size size)
    {
        // Талисман знает, играет ли музыка: под неё уши танцуют, на паузе «спят».
        var music = _activities.Find<MusicActivity>();
        Mascot.Playing = music is { IsActive: true, IsPlaying: true };
        Mascot.Paused = music is { IsActive: true, IsPlaying: false };
        if (music is { IsActive: true })
            Mascot.Accent = music.AccentColor;

        // Новый трек: уши встряхиваются и на миг розовеют.
        var track = music is { IsActive: true } ? music.Title : null;
        if (track != _lastTrack)
        {
            if (_lastTrack != null && track != null)
                Mascot.Shake();

            _lastTrack = track;
        }

        var growing = size.Width * size.Height >= _target.Width * _target.Height;
        var sameView = ReferenceEquals(view, _lastView) && Math.Abs(size.Height - _target.Height) < 0.5;
        _quietMorph = sameView;

        // Настройки: остров доезжает до размера без перелёта. Содержимое страниц лежит в конечном размере, и любой
        // перелёт пружины выглядел как «дыхание»: края острова то заходили на элементы, то отпускали их.
        if (_settingsOpen)
        {
            _w.Tune(340, Spring.DampingFor(340, 1.0));
            _h.Tune(340, Spring.DampingFor(340, 1.0));
        }

        // Ширина откликается чуть быстрее высоты при росте, высота быстрее при сжатии: остров движется «живой каплей».
        else if (sameView)
        {
            _w.Tune(340, Spring.DampingFor(340, 1.0));
            _h.Tune(340, Spring.DampingFor(340, 1.0));
        }
        else if (growing)
        {
            _w.Tune(360, Spring.DampingFor(360, 0.72));
            _h.Tune(300, Spring.DampingFor(300, 0.72));
        }
        else
        {
            _w.Tune(340, Spring.DampingFor(340, 0.9));
            _h.Tune(400, Spring.DampingFor(400, 0.9));
        }

        _lastView = view;
        _target = size;
        _compact = size.Height < CompactLimit;

        // Живой масштаб (наведение, нажатие) только у свёрнутого острова. У раскрытого он без отскока возвращается в 1:
        // иначе остаток наведения (1,07) пружинил бы вокруг единицы и сжимал всё содержимое.
        _scale.Tune(320, _compact ? 20 : Spring.DampingFor(320, 1.0));

        _w.Target = size.Width;
        _h.Target = size.Height;
        _r.Target = Math.Min(size.Height / 2, MaxRadius);
    }

    private void ShowBubble(IslandActivity activity)
    {
        var size = activity.BubbleSize;

        if (!ReferenceEquals(_bubbleActivity, activity) || Math.Abs(Bubble.Width - size.Width) > 0.5)
        {
            _bubbleActivity = activity;
            Bubble.Width = size.Width;
            Bubble.Height = size.Height;
            Bubble.CornerRadius = new CornerRadius(size.Height / 2);

            var inner = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
            _bubbleClip.Rect = new Rect(0, 0, inner.Width, inner.Height);
            _bubbleClip.RadiusX = _bubbleClip.RadiusY = inner.Height / 2;
            _bubbleViews.Show(activity.BubbleView, inner);
        }
    }

    private void SetTargets()
    {
        // Нажатие «сжимает» только свёрнутый остров. В раскрытом каждый клик по строке или стрелке в настройках сжимал
        // и снова разжимал всё содержимое, и страницы «дышали».
        _scale.Target = _pressed && _compact ? 0.93 : _hover && _compact ? 1.07 : 1;
        _bubbleScale.Target = _bubblePressed ? 0.93 : _bubbleHover ? 1.07 : 1;
        _offset.Target = IsHidden ? -(_target.Height + 30) : 0;

        Animate();
    }

    private void Animate()
    {
        if (_animating)
            return;

        _animating = true;
        _lastFrame = _time.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    // Провалы кадров попадают в журнал (не чаще раза в секунду): по ним видно, на каком виде остров зависает и виновата ли
    // сборка мусора. Приём из Lumisense.
    private long _probeLast;
    private long _probeLoggedAt;
    private TimeSpan _probeGc;

    private void ProbeFrame()
    {
        var now = Stopwatch.GetTimestamp();
        var delta = (now - _probeLast) / (double)Stopwatch.Frequency;
        _probeLast = now;

        var gc = GC.GetTotalPauseDuration();
        if (delta is > 0.1 and < 1.0 && Environment.TickCount64 - _probeLoggedAt > 1000)
        {
            _probeLoggedAt = Environment.TickCount64;
            Log.Write($"Остров: кадр занял {delta * 1000:0} мс, из них сборка мусора {(gc - _probeGc).TotalMilliseconds:0} мс");
        }

        _probeGc = gc;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        ProbeFrame();

        // «Снизить движение»: все пружины сразу встают в цель, кадры больше не нужны.
        if (Motion.Reduced)
        {
            _w.Snap(_w.Target);
            _h.Snap(_h.Target);
            _r.Snap(_r.Target);
            _scale.Snap(_scale.Target);
            _dragX.Snap(_dragX.Target);
            _dragY.Snap(_dragY.Target);
            _offset.Snap(_offset.Target);
            _split.Snap(_split.Target);
            _bubbleScale.Snap(_bubbleScale.Target);
            ApplyShape();

            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
            return;
        }

        var now = _time.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05);
        _lastFrame = now;

        if (dt <= 0)
            return;

        var moving = _w.Advance(dt);
        moving |= _h.Advance(dt);
        moving |= _r.Advance(dt);
        moving |= _scale.Advance(dt);
        moving |= _dragX.Advance(dt);
        moving |= _dragY.Advance(dt);
        moving |= _offset.Advance(dt);
        moving |= _split.Advance(dt);
        moving |= _bubbleScale.Advance(dt);

        ApplyShape();

        if (moving)
            return;

        CompositionTarget.Rendering -= OnFrame; // в покое кадры не тратим
        _animating = false;
    }

    private void ApplyShape()
    {
        var w = Math.Max(_w.Value, 24);
        // Пока остров тянут вниз, он вытягивается следом за курсором.
        var h = Math.Max(_h.Value, 24) + Math.Max(0, _dragY.Value);
        var r = Math.Clamp(_r.Value, 0, Math.Min(w, h) / 2);

        // «Желе»: пока остров быстро растёт или сжимается, его форма едва заметно вытягивается вдоль движения
        // и сплющивается поперёк (не больше 2,2 %). Деформируется только фигура и её обрезка, а не масштаб:
        // масштаб на каждом кадре заставлял бы пересчитывать эффекты внутри и мерцал.
        // В настройках «желе» выключено: края острова не должны ходить по содержимому страниц.
        var calm = Motion.Reduced || _settingsOpen || _quietMorph;
        var stretchX = calm ? 0 : Math.Clamp(_w.Velocity / w * 0.005, -0.022, 0.022);
        var stretchY = calm ? 0 : Math.Clamp(_h.Velocity / h * 0.005, -0.022, 0.022);
        w *= 1 + stretchX - stretchY * 0.4;
        h *= 1 + stretchY - stretchX * 0.4;
        r = Math.Min(r, Math.Min(w, h) / 2);

        Pill.Width = w;
        Pill.Height = h;
        Mascot.PlaceOn(w, h);
        ShapeGeometry.Fill(_pillShape, SmoothShape.RoundedRect(0, 0, w, h, r));
        ShapeGeometry.Fill(_clip, SmoothShape.RoundedRect((HostWidth - w) / 2, 0, w, h, r));

        var depth = Math.Clamp((h - 40) / 50, 0, 1);
        _shadowFar.Opacity = _shadowNear.Opacity = depth;
        if (depth > 0.01)
        {
            _shadowFar.Update(w, h, r);
            _shadowNear.Update(w, h, r);
        }

        // Размер из настроек умножается на «живой» масштаб (наведение, нажатие, появление).
        var user = Math.Clamp(_settings.IslandScalePercent, 70, 120) / 100.0;
        var scale = Math.Max(_scale.Value, 0.01) * user;
        IslandScale.ScaleX = IslandScale.ScaleY = scale;
        RootMove.Y = _offset.Value;
        RootMove.X = _dragX.Value;

        // Пузырь спрятан за правым краем острова, потом выходит наружу; содержимое проявляется последним.
        var split = _split.Value;
        Bubble.Visibility = split > 0.01 && !IsHidden ? Visibility.Visible : Visibility.Collapsed;
        var bubbleScale = Math.Max(_bubbleScale.Value, 0.01) * user;
        var bubbleWidth = Bubble.Width * bubbleScale;
        // Левый край пузыря: спрятан за правым краем острова (split = 0) или стоит рядом через зазор (split = 1).
        // Масштаб пузыря считается от его левого края, поэтому левый край от масштаба не зависит.
        var bubbleLeft = w * scale / 2 - bubbleWidth + (BubbleGap * user + bubbleWidth) * split;
        BubbleMove.X = bubbleLeft + Bubble.Width / 2;
        BubbleScale.ScaleX = BubbleScale.ScaleY = bubbleScale;
        BubbleBody.Opacity = Math.Clamp(split * 2 - 1, 0, 1);

        UpdateNeck(w, h, r, scale, user, bubbleScale, bubbleLeft);
    }

    // Мостик между островом и пузырём. Круги берутся по скруглённым торцам двух капсул; пока пузырь вплотную или
    // перекрывает остров, торцы сливаются гладкой «перетяжкой», а к конечному зазору она истончается в ноль без скачка.
    private void UpdateNeck(double w, double h, double r, double scale, double user, double bubbleScale, double bubbleLeft)
    {
        ShapePath? bridge = null;

        if (Bubble.Visibility == Visibility.Visible && !Motion.Reduced && r >= h / 2 - 0.5)
        {
            var r1 = h * scale / 2;
            var r2 = Bubble.Height * bubbleScale / 2;
            var c1x = HostWidth / 2 + w * scale / 2 - r1;
            var c2x = HostWidth / 2 + bubbleLeft + r2;
            var rest = r1 + r2 + BubbleGap * user;          // расстояние между центрами торцов, когда пузырь встал на место
            var full = r1 + r2 - 0.5 * Math.Min(r1, r2);    // перекрытие, при котором мостик в полную силу

            if (c2x > c1x)
            {
                var v = 0.5 * Math.Clamp((rest - (c2x - c1x)) / (rest - full), 0, 1);
                bridge = Metaball.Bridge(c1x, r1, r1, c2x, r2, r2, v);
            }
        }

        ShapeGeometry.Fill(_neck, bridge);
    }

    // С талисманом остров опускается на высоту ушей, иначе они ушли бы за верхний край экрана.
    private static double RootTop(AppSettings settings) =>
        settings.TopMargin + (settings.Mascot is "Cat" or "Fox" or "Bunny" ? MascotEars.Room : 0);

    private void Watch()
    {
        var fullscreen = (_settings.HideWhenFullscreen || _settings.GameMode) && NativeMethods.IsFullscreenAppRunning();
        var hide = _settings.HideWhenFullscreen && fullscreen;
        GameMode.Set(_settings.GameMode && fullscreen);

        if (hide != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = hide;
            SetTargets(); // остров уезжает вверх за край экрана и возвращается
        }

        if (!hide && _hwnd != IntPtr.Zero)
            NativeMethods.KeepTopmost(_hwnd);
    }

    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        _hover = true;
        Mascot.Hover = true;
        _collapseTimer.Stop();
        SetTargets();

        if (_settings.ExpandOnHover && !_expanded && !_menuOpen && _activities.Primary?.ExpandedView != null)
            _hoverTimer.Start();
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _hover = false;
        Mascot.Hover = false;

        // Жест вниз уводит курсор за низ свёрнутого острова (он всего около 34 пикселей высотой). Пока кнопка зажата,
        // мышь захватывается, чтобы отпускание дошло до острова и жест сработал.
        if (_pressed && e.LeftButton == MouseButtonState.Pressed && sender is UIElement dragged)
            dragged.CaptureMouse();
        else
            _pressed = false;

        _hoverTimer.Stop();
        SetTargets();
        ScheduleCollapse(_settingsOpen ? TimeSpan.FromSeconds(1.4) : CollapseDelay);
    }

    private void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _gestureDone = false;
        _pressPoint = e.GetPosition(this);
        _pressTime = Environment.TickCount64;
        Mascot.Pressed = true;

        // Захват с самого нажатия: свёрнутый остров невысокий, курсор быстро уходит за его низ, а жест должен идти дальше.
        if (_compact && _settings.SwipeGestures && !_settingsOpen && !_menuOpen && sender is UIElement island)
            island.CaptureMouse();

        SetTargets();
    }

    // Тянем свёрнутый остров: вниз он вытягивается и раскрывается, как только его потянули достаточно; при музыке вбок он
    // следует за курсором (при отпускании переключит трек). Не потянули достаточно, остров пружинит обратно.
    private void Island_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed || !_compact || _settingsOpen || _menuOpen
            || !_settings.SwipeGestures || _gestureDone)
        {
            return;
        }

        var point = e.GetPosition(this);
        var dx = point.X - _pressPoint.X;
        var dy = point.Y - _pressPoint.Y;
        if (!_dragMoved && Math.Abs(dx) < 6 && Math.Abs(dy) < 6)
            return;

        _dragMoved = true;
        var vertical = Math.Abs(dy) > Math.Abs(dx);
        var canExpand = _activities.Primary?.ExpandedView != null;

        // Резинка: тянуть можно дальше, чем остров поедет. Без раскрытого вида остров лишь слегка тянется и пружинит.
        _dragY.Target = vertical ? Math.Clamp(dy, 0, 90) * (canExpand ? 0.5 : 0.15) : 0;
        _dragX.Target = !vertical && _activities.Primary?.Id == "music" ? Math.Clamp(dx, -90, 90) * 0.45 : 0;

        // Потянули достаточно: остров раскрывается сразу, не дожидаясь, пока отпустят кнопку.
        if (vertical && canExpand && dy >= PullToExpand && !_expanded)
        {
            _gestureDone = true;
            _dragY.Target = 0;
            _expanded = true;
            Mascot.Poke();
            Refresh();
        }

        Animate();
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Состояние читаем до снятия захвата: оно может вызвать MouseLeave, а тот сбрасывает нажатие.
        var wasPressed = _pressed;
        var gestureDone = _gestureDone;
        var release = e.GetPosition(this);

        if (sender is UIElement { IsMouseCaptured: true } captured)
            captured.ReleaseMouseCapture();

        Mascot.Pressed = false;
        _wasDragged = _dragMoved;
        _dragMoved = false;
        _gestureDone = false;
        _dragX.Target = 0;
        _dragY.Target = 0;
        Animate();

        if (!wasPressed)
            return;

        _pressed = false;
        SetTargets();

        if (gestureDone || _dropActive || _settingsOpen)
            return; // в настройках клик по пустому месту ничего не закрывает: назад ведёт стрелка

        if (TrySwipe(release))
            return;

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

    // Быстрое движение: влево и вправо листает трек, вверх по раскрытому острову сворачивает,
    // вниз по свёрнутому раскрывает.
    // Медленное или короткое движение остаётся кликом.
    private bool TrySwipe(Point release)
    {
        if (!_settings.SwipeGestures || _menuOpen)
            return false;

        var dx = release.X - _pressPoint.X;
        var dy = release.Y - _pressPoint.Y;
        var elapsed = Environment.TickCount64 - _pressTime;

        // Быстрый взмах засчитывается всегда, а медленное «протягивание» только если остров тянули (он следовал за курсором).
        if (elapsed > 650 && !_wasDragged)
            return false;

        const double min = 36;

        if (Math.Abs(dx) >= min && Math.Abs(dx) > Math.Abs(dy) * 1.8)
        {
            var turned = _activities.Primary?.HandleSwipe(dx > 0 ? 1 : -1) == true;
            if (turned)
                Mascot.Nudge(dx > 0 ? 1 : -1);

            return turned;
        }

        if (dy <= -min && Math.Abs(dy) > Math.Abs(dx) * 1.8 && _expanded)
        {
            Collapse();
            return true;
        }

        // Движение вниз по свёрнутому острову раскрывает его, как потянуть Dynamic Island.
        if (dy >= min && Math.Abs(dy) > Math.Abs(dx) * 1.8 && !_expanded && _activities.Primary?.ExpandedView != null)
        {
            _expanded = true;
            Mascot.Poke();
            Refresh();
            return true;
        }

        return false;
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
    private bool KeepsOpen => _activities.Primary?.KeepsIslandOpen == true && !_menuOpen && !_settingsOpen;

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
        _expanded = false;
        _menuOpen = false;
        _settingsOpen = false;
        _activities.Pinned = null; // само вызовет пересчёт, если закреплённое занятие было
        Refresh();
    }

    // У пузыря свои наведение и нажатие: указать на один из двух не должно двигать другой.

    private void Bubble_MouseEnter(object sender, MouseEventArgs e)
    {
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
            return;

        // Пузырь открывает своё занятие, а не то, что в острове.
        _expandOnNextPrimary = true;
        _activities.Pinned = secondary;

        // Раскрытый вид может не доставать до курсора: даём время дойти, прежде чем свернуться.
        ScheduleCollapse(BubbleLinger);
    }

    private void OpenMenu()
    {
        var rows = _activities.Activities.SelectMany(a => a.MenuRows).ToList();
        _menuView.Rebuild(rows, () => OpenSettings(), AppRestart.Run, () => Application.Current.Shutdown(), CloseMenu);
        _menuOpen = true;
        Refresh();
    }

    private void CloseMenu()
    {
        if (!_menuOpen)
            return;

        _menuOpen = false;
        Refresh();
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

    private void OpenSettings(string? page = null)
    {
        _menuOpen = false;
        _settingsOpen = true;
        _settingsView.Rebuild();
        Refresh();

        if (page != null)
            _settingsView.OpenPage(page);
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
        _views.Forget(activity.CompactView);
        _views.Forget(activity.ExpandedView);
        _bubbleViews.Forget(activity.BubbleView);
        Refresh();
    }
}
