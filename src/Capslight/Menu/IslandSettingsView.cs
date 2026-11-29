using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Capslight.Controls;
using Capslight.Activities.Clipboard;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight.Menu;

/// <summary>
/// Настройки прямо в острове: карточки с переключателями, шагами и выбором из вариантов.
/// Всё применяется сразу; то, что требует перезапуска, помечает кнопка «Перезапустить» в шапке.
/// </summary>
public sealed class IslandSettingsView : UserControl
{
    public static readonly Size ViewSize = new(400, 344);

    private const double HeaderHeight = 56;

    private static readonly Brush CardBrush = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush LineBrush = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SectionBrush = Frozen(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
    private static readonly Brush ChipOffBrush = Frozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

    private static readonly string[] LanguageCodes = { "auto", "en", "ru" };
    private static readonly int[] ShelfHours = { 1, 6, 24, 72, 168 };
    private static readonly string[] IdleCodes = { "Time", "Date", "Battery", "None" };
    private static readonly string[] ClockCodes = { "Auto", "24", "12" };
    private static readonly string[] ClipboardCodes = { "Session", "Hour", "Day", "Week", "Forever" };

    private readonly AppSettings _settings;
    private readonly Action _applied;
    private readonly Action _close;

    // Страницы настроек как на телефоне; движение и тайминги взяты из Stack Panel (Kokonut UI, MIT):
    // пружина без отскока 0.42 с на вход и 0.34 с на выход, нижняя страница уезжает на 30%.
    // Свайп вправо срабатывает от 35% ширины или быстрого броска.
    private const double PushSeconds = 0.42;
    private const double PopSeconds = 0.34;
    private const double Parallax = 0.3;
    private const double PopDistance = 0.35;
    private const double PopVelocity = 500;

    private sealed class StackPage
    {
        public StackPage(string id, Func<string> title, Action<StackPanel> fill)
        {
            Id = id;
            Title = title;
            Fill = fill;
            Content.RenderTransform = Move;
            Scroll.Children.Add(Content);
        }

        public string Id { get; }
        public Func<string> Title { get; }
        public Action<StackPanel> Fill { get; }
        public StackPanel Content { get; } = new() { Margin = new Thickness(14, 2, 14, 22) };
        public Canvas Scroll { get; } = new();
        public TranslateTransform Move { get; } = new();
        public double Offset { get; set; }
    }

    private enum TitleMode { Instant, Slide, Fly }

    private sealed record TitleOrigin(Point Position, double Height, double FontSize);

    // Пружина без отскока: 1 - (1 + wt)e^(-wt).
    private sealed class SpringEase : EasingFunctionBase
    {
        protected override double EaseInCore(double t)
        {
            const double w = 2 * Math.PI;
            var end = 1 - (1 + w) * Math.Exp(-w);
            return (1 - (1 + w * t) * Math.Exp(-w * t)) / end;
        }

        protected override Freezable CreateInstanceCore() => new SpringEase();
    }

    private readonly List<StackPage> _stack = new();
    private StackPanel _content = new();
    private TranslateTransform _move = new();
    private readonly Grid _viewport = new() { ClipToBounds = true, SnapsToDevicePixels = false };
    private readonly Grid _underHost = new();
    private readonly Grid _topHost = new();
    private readonly TranslateTransform _underMove = new();
    private readonly TranslateTransform _topMove = new();
    private readonly Rectangle _shade = new() { Fill = Brushes.Black, IsHitTestVisible = false, Opacity = 0 };
    private readonly Grid _titleHost = new() { Margin = new Thickness(58, 0, 0, 0) };
    private TextBlock? _titleText;
    private Grid _root = new();

    private double _offset;
    private double _maskOffset = double.NaN;
    private double _maskScrollable = double.NaN;

    // Движение страницы: одна пружина тянет верхнюю страницу, нижняя считается от неё.
    private readonly Spring _xSpring = new(0);
    private double _x;
    private bool _busy;
    private bool _popping;
    private bool _pushing;
    private bool _animating;
    private double _lastFrame;
    private Action? _animationDone;

    // Свайп вправо по странице.
    private bool _pressTracking;
    private bool _dragging;
    private Point _dragStart;
    private double _dragLastX;
    private double _dragLastTime;
    private double _dragVelocity;

    // Плавная прокрутка: колесо двигает цель, а положение каждый кадр догоняет её.
    private readonly Stopwatch _scrollClock = Stopwatch.StartNew();
    private bool _scrolling;
    private double _scrollTarget;
    private double _lastScrollFrame;

    // Затухание у краёв: только там, где есть куда прокручивать, иначе подпись у края просвечивала.
    private readonly LinearGradientBrush _mask = new()
    {
        MappingMode = BrushMappingMode.Absolute,
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 100)
    };
    private readonly GradientStop _maskTop = new(Colors.Black, 0);
    private readonly GradientStop _maskTopEnd = new(Colors.Black, 0);
    private readonly GradientStop _maskBottomStart = new(Colors.Black, 1);
    private readonly GradientStop _maskBottom = new(Colors.Black, 1);

    public IslandSettingsView(AppSettings settings, Action applied, Action close)
    {
        _settings = settings;
        _applied = applied;
        _close = close;

        // Страница «Обновления» перерисовывается, пока идёт проверка или загрузка.
        UpdateService.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            if (_stack.Count > 0 && _stack[^1].Id == "updates")
                RefillTop();
        });

        var root = new Grid();
        _root = root;
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // содержимое прокручивается колесом мыши, края плавно гаснут
        _viewport.OpacityMask = _mask;
        _underHost.RenderTransform = _underMove;
        _topHost.RenderTransform = _topMove;
        _viewport.Children.Add(_underHost);
        _viewport.Children.Add(_topHost);

        _mask.GradientStops.Add(_maskTop);
        _mask.GradientStops.Add(_maskTopEnd);
        _mask.GradientStops.Add(_maskBottomStart);
        _mask.GradientStops.Add(_maskBottom);
        _viewport.SizeChanged += (_, e) =>
        {
            foreach (var page in _stack)
                page.Content.Width = ContentWidth(e.NewSize.Width);

            SetX(_x);
            SetOffset(_offset);
        };
        _viewport.LayoutUpdated += (_, _) => KeepInRange();
        _viewport.PreviewMouseLeftButtonDown += Viewport_PreviewMouseDown;
        _viewport.PreviewMouseMove += Viewport_PreviewMouseMove;
        _viewport.PreviewMouseLeftButtonUp += Viewport_PreviewMouseUp;
        _viewport.LostMouseCapture += Viewport_LostMouseCapture;
        Grid.SetRow(_viewport, 1);
        root.Children.Add(_viewport);

        // Шапка добавлена после содержимого: так заголовок, «летящий» из строки, рисуется поверх страницы.
        var header = new Grid { Height = HeaderHeight };

        var back = new Button
        {
            Style = (Style)Application.Current.FindResource("RoundButton"),
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Content = new IconView { Icon = "Back", Width = 18, Height = 18 }
        };
        back.Click += (_, _) =>
        {
            if (_stack.Count > 1)
                Pop();
            else
                _close();
        };
        header.Children.Add(back);
        header.Children.Add(_titleHost);
        root.Children.Add(header);

        Content = root;

        // Язык переключается на лету: страницы пересобираются с новыми подписями, не сбрасывая прокрутку.
        Loc.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            if (_stack.Count == 0)
                return;

            foreach (var page in _stack)
                FillPage(page);

            if (_titleText != null)
                _titleText.Text = _stack[^1].Title();

            UpdateLayout();
            SetOffset(_offset);
        });
    }

    private static double ContentWidth(double viewportWidth) => Math.Max(0, viewportWidth - 28);

    private double Scrollable => Math.Max(0, _content.DesiredSize.Height - _viewport.ActualHeight);

    private void SetOffset(double value)
    {
        _offset = Math.Clamp(value, 0, Scrollable);
        _move.Y = -_offset;
        UpdateMask();
    }

    private void KeepInRange()
    {
        var scrollable = Scrollable;
        if (_offset > scrollable)
            SetOffset(scrollable);
        else if (scrollable != _maskScrollable)
            UpdateMask();
    }

    // В покое текст остаётся чётким только на целых пикселях экрана.
    private double SnapToPixels(double value)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        return Math.Round(value * dpi) / dpi;
    }

    /// <summary>Прокрутка колесом мыши над панелью: плавная, с догоняющим движением.</summary>
    public void ScrollBy(int wheelDelta)
    {
        // Листать можно сразу: и пока страница въезжает, и пока уезжает (тогда листается та, что открывается под ней).
        // Нельзя только, пока страницу тянут рукой.
        if (_dragging)
            return;

        var from = _scrolling ? _scrollTarget : _offset;
        _scrollTarget = Math.Clamp(from - wheelDelta * 0.9, 0, Scrollable);

        if (_scrolling)
            return;

        _scrolling = true;
        _lastScrollFrame = _scrollClock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnScrollFrame;
    }

    private void OnScrollFrame(object? sender, EventArgs e)
    {
        var now = _scrollClock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastScrollFrame, 0.05);
        _lastScrollFrame = now;

        var difference = _scrollTarget - _offset;

        if (Math.Abs(difference) < 0.05)
        {
            SetOffset(SnapToPixels(_scrollTarget));
            StopScrolling();
            return;
        }

        SetOffset(_offset + difference * (1 - Math.Exp(-dt * 12)));
    }

    private void StopScrolling()
    {
        if (!_scrolling)
            return;

        CompositionTarget.Rendering -= OnScrollFrame;
        _scrolling = false;
    }

    private void UpdateMask()
    {
        var height = _viewport.ActualHeight;
        if (height <= 0)
            return;

        var scrollable = Scrollable;
        _maskOffset = _offset;
        _maskScrollable = scrollable;

        const double fade = 14;
        var clear = Color.FromArgb(0, 0, 0, 0);
        var top = Math.Min(fade, _offset);
        var bottom = Math.Min(fade, Math.Max(0, scrollable - _offset));

        _mask.EndPoint = new Point(0, height);
        _maskTop.Color = top > 0.5 ? clear : Colors.Black;
        _maskTop.Offset = 0;
        _maskTopEnd.Offset = top / height;
        _maskBottomStart.Offset = 1 - bottom / height;
        _maskBottom.Color = bottom > 0.5 ? clear : Colors.Black;
        _maskBottom.Offset = 1;
    }

    /// <summary>Собирает настройки заново по текущим значениям; всегда с первой страницы.</summary>
    public void Rebuild()
    {
        StopScrolling();
        StopPageAnimation();

        _busy = false;
        _popping = false;
        _pushing = false;
        _pressTracking = false;
        _dragging = false;
        _stack.Clear();

        var root = CreatePage("root");
        _stack.Add(root);
        FillPage(root);
        AttachLayers();
        Activate(root);
        SetX(0);
        SetTitle(root.Title(), TitleMode.Instant, null, 1);
        UpdateMask();
    }

    private StackPage CreatePage(string id) => id switch
    {
        "island" => new StackPage(id, () => Loc.T("settings.island"), BuildIsland),
        "modules" => new StackPage(id, () => Loc.T("settings.modules"), BuildModules),
        "music" => new StackPage(id, () => Loc.T("settings.musicGroup"), BuildMusic),
        "notifications" => new StackPage(id, () => Loc.T("settings.notifGroup"), BuildNotifications),
        "clipboard" => new StackPage(id, () => Loc.T("settings.clipGroup"), BuildClipboard),
        "shelf" => new StackPage(id, () => Loc.T("settings.shelfGroup"), BuildShelf),
        "pomodoro" => new StackPage(id, () => Loc.T("settings.pomoGroup"), BuildPomodoro),
        "updates" => new StackPage(id, () => Loc.T("settings.updates"), BuildUpdates),
        _ => new StackPage(id, () => Loc.T("settings.title"), BuildRoot)
    };

    private void FillPage(StackPage page)
    {
        page.Content.Children.Clear();
        page.Fill(page.Content);
        page.Content.Width = ContentWidth(_viewport.ActualWidth);
    }

    private void RefillTop()
    {
        if (_stack.Count == 0)
            return;

        var offset = _offset;
        FillPage(_stack[^1]);
        UpdateLayout();
        SetOffset(offset);
    }

    private void AttachLayers()
    {
        _underHost.Children.Clear();
        _topHost.Children.Clear();

        if (_stack.Count > 1)
        {
            _underHost.Children.Add(_stack[^2].Scroll);
            _underHost.Children.Add(_shade);
            _underHost.Visibility = Visibility.Visible;
            _topHost.Background = Brushes.Black; // непрозрачная: нижняя страница сквозь неё не видна
        }
        else
        {
            _underHost.Visibility = Visibility.Collapsed;
            _topHost.Background = null;
        }

        _topHost.Children.Add(_stack[^1].Scroll);
    }

    private void Activate(StackPage page)
    {
        _content = page.Content;
        _move = page.Move;
        _offset = page.Offset;
        _maskOffset = double.NaN;
        _maskScrollable = double.NaN;
    }

    private double ViewportWidth => Math.Max(1, _viewport.ActualWidth);

    private void SetX(double x)
    {
        _x = x;
        var width = ViewportWidth;
        _topMove.X = x;
        _underMove.X = -Parallax * (width - x);
        _shade.Opacity = 0.06 * Math.Clamp(1 - x / width, 0, 1);
    }

    private void Push(string id, FrameworkElement? label)
    {
        if (_busy || _stack.Count == 0)
            return;

        var origin = label == null ? null : CaptureOrigin(label);

        _stack[^1].Offset = _offset;
        StopScrolling();

        var page = CreatePage(id);
        FillPage(page);
        _stack.Add(page);
        AttachLayers();
        Activate(page);
        UpdateLayout(); // размеры новой страницы нужны сразу, иначе до первого кадра ей «некуда» прокручиваться

        _busy = true;
        _pushing = true;
        SetX(ViewportWidth);
        SetTitle(page.Title(), origin != null ? TitleMode.Fly : TitleMode.Slide, origin, 1);
        AnimateX(0, PushSeconds, () =>
        {
            _pushing = false;
            _busy = false;
        });
        UpdateMask();
    }

    private void Pop()
    {
        // Назад можно и пока страница ещё въезжает; нельзя только если она уже уходит.
        if (_popping || _stack.Count < 2)
            return;

        BeginPop(0);
    }

    private void BeginPop(double velocity)
    {
        _busy = true;
        _popping = true;
        _pushing = false;
        StopScrolling();
        SetTitle(_stack[^2].Title(), TitleMode.Slide, null, -1);

        // Страница под уходящей становится текущей сразу, а не после анимации: её можно листать, не дожидаясь.
        // Пересобираем её, пока уходящая ещё закрывает экран: значения справа обновятся.
        var parent = _stack[^2];
        var offset = parent.Offset;
        FillPage(parent);
        Activate(parent);
        UpdateLayout();
        SetOffset(offset);

        AnimateX(ViewportWidth, PopSeconds, () =>
        {
            parent.Offset = _offset;
            _stack.RemoveAt(_stack.Count - 1);
            AttachLayers();
            SetX(0);
            UpdateMask();
            _popping = false;
            _busy = false;
        }, velocity);
    }

    private void AnimateX(double target, double seconds, Action done, double velocity = 0)
    {
        var stiffness = Math.Pow(2 * Math.PI / seconds, 2);
        _xSpring.Tune(stiffness, 2 * Math.Sqrt(stiffness));
        _xSpring.Value = _x;
        _xSpring.Velocity = velocity;
        _xSpring.Target = target;
        _animationDone = done;

        if (_animating)
            return;

        _animating = true;
        _lastFrame = _scrollClock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnPageFrame;
    }

    private void OnPageFrame(object? sender, EventArgs e)
    {
        var now = _scrollClock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05);
        _lastFrame = now;

        var moving = _xSpring.Advance(dt);

        // Хвост пружины не виден глазом: меньше четверти пикселя и почти нет скорости, значит приехали.
        if (moving && Math.Abs(_xSpring.Value - _xSpring.Target) < 0.35 && Math.Abs(_xSpring.Velocity) < 40)
        {
            _xSpring.Snap(_xSpring.Target);
            moving = false;
        }

        SetX(_xSpring.Value);

        // Страница уже почти на месте: следующий щелчок и «Назад» принимаем, не дожидаясь последних пикселей.
        if (_pushing && Math.Abs(_xSpring.Value) < ViewportWidth * 0.08)
        {
            _pushing = false;
            _busy = false;
        }

        if (moving)
            return;

        StopPageAnimation();
        var done = _animationDone;
        _animationDone = null;
        done?.Invoke();
    }

    private void StopPageAnimation()
    {
        if (!_animating)
            return;

        CompositionTarget.Rendering -= OnPageFrame;
        _animating = false;
    }

    private void Viewport_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_stack.Count < 2 || _busy)
            return;

        _pressTracking = true;
        _dragging = false;
        _dragStart = e.GetPosition(_viewport);
        _dragLastX = 0;
        _dragLastTime = _scrollClock.Elapsed.TotalSeconds;
        _dragVelocity = 0;
    }

    private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressTracking || e.LeftButton != MouseButtonState.Pressed)
            return;

        var point = e.GetPosition(_viewport);
        var dx = point.X - _dragStart.X;
        var dy = point.Y - _dragStart.Y;

        if (!_dragging)
        {
            if (dx > 10 && dx > Math.Abs(dy) * 1.5)
            {
                _dragging = true;
                _viewport.CaptureMouse(); // дальше клик по строке под пальцем уже не сработает
            }
            else
            {
                if (Math.Abs(dy) > 10 || dx < -10)
                    _pressTracking = false; // это прокрутка или жест в другую сторону

                return;
            }
        }

        var x = Math.Max(0, dx - 10);
        var now = _scrollClock.Elapsed.TotalSeconds;
        if (now - _dragLastTime > 0.001)
        {
            _dragVelocity = (x - _dragLastX) / (now - _dragLastTime);
            _dragLastX = x;
            _dragLastTime = now;
        }

        SetX(x);
        e.Handled = true;
    }

    private void Viewport_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            _pressTracking = false;
            return;
        }

        FinishDrag();
    }

    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging)
            FinishDrag();
    }

    // Назад, если страницу довели дальше трети ширины или бросили быстро.
    private void FinishDrag()
    {
        _dragging = false;
        _pressTracking = false;
        _viewport.ReleaseMouseCapture();

        if (_x > ViewportWidth * PopDistance || _dragVelocity > PopVelocity)
        {
            BeginPop(Math.Max(0, _dragVelocity));
        }
        else
        {
            _busy = true;
            AnimateX(0, PushSeconds, () => _busy = false);
        }
    }

    private TitleOrigin CaptureOrigin(FrameworkElement label)
    {
        var position = label.TransformToAncestor(_root).Transform(new Point(0, 0));
        return new TitleOrigin(position, label.ActualHeight, ((TextBlock)label).FontSize);
    }

    // Fly: подпись нажатой строки летит вверх и становится заголовком; Slide: заголовок сдвигается и проявляется.
    private void SetTitle(string text, TitleMode mode, TitleOrigin? origin, int direction)
    {
        var previous = _titleText;

        var scale = new ScaleTransform(1, 1);
        var move = new TranslateTransform();
        var next = new TextBlock
        {
            Text = text,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 250,
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = new TransformGroup { Children = { scale, move } },
            Tag = move
        };

        _titleHost.Children.Add(next);
        _titleText = next;

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (previous != null)
        {
            if (mode == TitleMode.Instant)
            {
                _titleHost.Children.Remove(previous);
            }
            else
            {
                var fade = new DoubleAnimation(0, Motion.Ms(180)) { EasingFunction = easeOut };
                fade.Completed += (_, _) => _titleHost.Children.Remove(previous);
                previous.BeginAnimation(OpacityProperty, fade);

                if (previous.Tag is TranslateTransform oldMove)
                {
                    oldMove.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(direction * -40, Motion.Ms(180)) { EasingFunction = easeOut });
                }
            }
        }

        if (mode == TitleMode.Instant)
            return;

        if (mode == TitleMode.Slide || origin == null)
        {
            next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(280)) { EasingFunction = easeOut });
            move.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(direction * 24, 0, Motion.Ms(280)) { EasingFunction = easeOut });
            return;
        }

        // Смещение и масштаб считаем до первого кадра, чтобы заголовок не мелькнул в шапке.
        _root.UpdateLayout();
        var target = next.TransformToAncestor(_root).Transform(new Point(0, 0));
        var dx = origin.Position.X - target.X;
        var dy = origin.Position.Y + origin.Height / 2 - (target.Y + next.ActualHeight / 2);
        var from = origin.FontSize / next.FontSize;

        var duration = Motion.Ms(PushSeconds * 1000);
        var spring = new SpringEase();
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, duration) { EasingFunction = spring });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, duration) { EasingFunction = spring });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, 1, duration) { EasingFunction = spring });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, 1, duration) { EasingFunction = spring });
    }

    private void BuildRoot(StackPanel page)
    {
        var modules = new[]
        {
            _settings.MusicEnabled, _settings.VolumeEnabled, _settings.TimerEnabled, _settings.NotificationsEnabled,
            _settings.ShelfEnabled, _settings.ClipboardEnabled, _settings.StopwatchEnabled, _settings.PomodoroEnabled
        };

        page.Children.Add(Card(
            NavRow(Loc.T("settings.island"), Loc.T("settings.percent", _settings.IslandScalePercent), "island"),
            NavRow(Loc.T("settings.modules"), $"{modules.Count(m => m)}/{modules.Length}", "modules")));

        Gap(page);
        page.Children.Add(Card(
            NavRow(Loc.T("settings.musicGroup"), null, "music"),
            NavRow(Loc.T("settings.notifGroup"), null, "notifications"),
            NavRow(Loc.T("settings.clipGroup"), _settings.ClipboardEnabled ? ClipboardLabel() : null, "clipboard"),
            NavRow(Loc.T("settings.shelfGroup"), ShelfLabel(), "shelf"),
            NavRow(Loc.T("settings.pomoGroup"),
                _settings.PomodoroEnabled ? $"{_settings.PomodoroWorkMinutes}/{_settings.PomodoroShortBreakMinutes}" : null,
                "pomodoro")));

        Gap(page);
        page.Children.Add(Card(
            NavRow(Loc.T("settings.updates"),
                UpdateService.Available is { } found ? found.Version : UpdateService.CurrentVersion, "updates"),
            ActionRow(Loc.T("settings.openLog"), Log.Open)));
    }

    private void BuildUpdates(StackPanel page)
    {
        var available = UpdateService.Available;
        var busy = UpdateService.IsBusy;

        page.Children.Add(Card(
            InfoRow(Loc.T("update.version"), UpdateService.CurrentVersion),
            InfoRow(Loc.T("update.status"), UpdateService.StatusText())));

        Gap(page);
        page.Children.Add(Card(
            ActionRow(Loc.T("update.check"), () =>
            {
                if (!UpdateService.IsBusy)
                    _ = UpdateService.CheckAsync(_settings);
            }),
            available != null && UpdateService.CanInstall
                ? ActionRow(Loc.T("update.install", available.Version), () =>
                {
                    if (!UpdateService.IsBusy)
                        _ = UpdateService.InstallAsync();
                })
                : null,
            available != null && !string.IsNullOrEmpty(available.PageUrl)
                ? ActionRow(Loc.T("update.notes"), () => Launch(available.PageUrl))
                : null,
            available != null
                ? ActionRow(Loc.T("update.skip"), () =>
                {
                    UpdateService.Skip(_settings);
                    RefillTop();
                })
                : null));

        if (available != null && !UpdateService.CanInstall)
        {
            page.Children.Add(new TextBlock
            {
                Text = Loc.T("update.err.notPublished"),
                FontSize = 12,
                Opacity = 0.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 8, 10, 0)
            });
        }

        Gap(page);
        page.Children.Add(Card(
            ToggleRow(Loc.T("update.auto"), _settings.UpdateAutoCheck, v => _settings.UpdateAutoCheck = v),
            ToggleRow(Loc.T("update.beta"), _settings.UpdateIncludePreReleases, v => _settings.UpdateIncludePreReleases = v)));
    }

    // Строка без перехода: название слева, значение справа.
    private static UIElement InfoRow(string title, string value)
    {
        var grid = new Grid { Height = 46, Margin = new Thickness(16, 0, 14, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        });

        var detail = new TextBlock
        {
            Text = value,
            FontSize = 13,
            Opacity = 0.5,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);

        return grid;
    }

    private void BuildIsland(StackPanel page)
    {
        var monitors = MonitorHelper.GetMonitors();

        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.hideFullscreen"), _settings.HideWhenFullscreen,
                v => _settings.HideWhenFullscreen = v),
            ToggleRow(Loc.T("settings.hover"), _settings.ExpandOnHover,
                v => _settings.ExpandOnHover = v),
            ToggleRow(Loc.T("settings.reduceMotion"), _settings.ReduceMotion,
                v => _settings.ReduceMotion = v),
            StepperRow(Loc.T("settings.topMargin"), (int)_settings.TopMargin, 0, 60, 2,
                v => Loc.T("settings.px", v), v => _settings.TopMargin = v),
            StepperRow(Loc.T("settings.size"), _settings.IslandScalePercent, 70, 120, 5,
                v => Loc.T("settings.percent", v), v => _settings.IslandScalePercent = v),
            StepperRow(Loc.T("settings.extraWidth"), _settings.CompactExtraWidth, 0, 60, 10,
                v => Loc.T("settings.px", v), v => _settings.CompactExtraWidth = v),
            SegmentRow(Loc.T("settings.idleDisplay"),
                new[] { Loc.T("settings.idleTime"), Loc.T("settings.idleDate"), Loc.T("settings.idleBattery"), Loc.T("settings.idleNone") },
                Math.Max(0, Array.IndexOf(IdleCodes, _settings.IdleDisplay)),
                i => _settings.IdleDisplay = IdleCodes[i]),
            SegmentRow(Loc.T("settings.clockFormat"),
                new[] { Loc.T("settings.langAuto"), Loc.T("settings.clock24"), Loc.T("settings.clock12") },
                Math.Max(0, Array.IndexOf(ClockCodes, _settings.ClockFormat)),
                i => _settings.ClockFormat = ClockCodes[i]),
            monitors.Count > 1
                ? SegmentRow(Loc.T("settings.monitor"),
                    Enumerable.Range(1, monitors.Count).Select(i => i.ToString()).ToList(),
                    Math.Clamp(_settings.MonitorIndex, 0, monitors.Count - 1),
                    i => _settings.MonitorIndex = i)
                : null,
            SegmentRow(Loc.T("settings.icons"), IconPacks.All,
                Math.Max(0, Array.IndexOf(IconPacks.All, IconPacks.Current)),
                i =>
                {
                    _settings.IconPack = IconPacks.All[i];
                    IconPacks.SetCurrent(IconPacks.All[i]);
                }),
            SegmentRow(Loc.T("settings.language"),
                new[] { Loc.T("settings.langAuto"), "English", "Русский" },
                Math.Max(0, Array.IndexOf(LanguageCodes, (_settings.Language ?? "auto").ToLowerInvariant())),
                i => _settings.Language = LanguageCodes[i])));

        Section(page, Loc.T("settings.homeGroup"));
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.homeDate"), _settings.HomeShowDate, v => _settings.HomeShowDate = v),
            ToggleRow(Loc.T("settings.homeTools"), _settings.HomeShowTools, v => _settings.HomeShowTools = v),
            ToggleRow(Loc.T("settings.homeBattery"), _settings.HomeShowBattery, v => _settings.HomeShowBattery = v),
            ToggleRow(Loc.T("settings.homeTimer"), _settings.HomeShowTimer, v => _settings.HomeShowTimer = v)));
    }

    private void BuildModules(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.music"), _settings.MusicEnabled, v => _settings.MusicEnabled = v),
            ToggleRow(Loc.T("settings.volume"), _settings.VolumeEnabled, v => _settings.VolumeEnabled = v),
            ToggleRow(Loc.T("settings.timer"), _settings.TimerEnabled, v => _settings.TimerEnabled = v),
            ToggleRow(Loc.T("settings.notifGroup"), _settings.NotificationsEnabled, v => _settings.NotificationsEnabled = v),
            ToggleRow(Loc.T("settings.shelf"), _settings.ShelfEnabled, v => _settings.ShelfEnabled = v),
            ToggleRow(Loc.T("settings.clipboard"), _settings.ClipboardEnabled, v => _settings.ClipboardEnabled = v),
            ToggleRow(Loc.T("settings.stopwatch"), _settings.StopwatchEnabled, v => _settings.StopwatchEnabled = v),
            ToggleRow(Loc.T("settings.pomodoro"), _settings.PomodoroEnabled, v => _settings.PomodoroEnabled = v)));
    }

    private void BuildMusic(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.lyrics"), _settings.LyricsEnabled, v => _settings.LyricsEnabled = v),
            ToggleRow(Loc.T("settings.spectrum"), _settings.SpectrumEnabled, v => _settings.SpectrumEnabled = v),
            ToggleRow(Loc.T("settings.musicBackdrop"), _settings.MusicBackdrop, v => _settings.MusicBackdrop = v),
            SegmentRow(Loc.T("settings.spectrumStyle"),
                new[] { Loc.T("settings.styleBars"), Loc.T("settings.styleDots") },
                _settings.SpectrumStyle == "Dots" ? 1 : 0,
                i => _settings.SpectrumStyle = i == 1 ? "Dots" : "Bars"),
            ToggleRow(Loc.T("settings.localPlayers"), _settings.LocalPlayersEnabled, v => _settings.LocalPlayersEnabled = v),
            ToggleRow(Loc.T("settings.remainingTime"), _settings.ShowRemainingTime, v => _settings.ShowRemainingTime = v),
            StepperRow(Loc.T("settings.lyricsOffset"), _settings.LyricsOffsetMs, -3000, 3000, 100,
                v => (v / 1000.0).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + Loc.T("settings.secondsShort"),
                v => _settings.LyricsOffsetMs = v),
            StepperRow(Loc.T("settings.musicHide"), _settings.MusicHideAfterPauseSeconds, 2, 60, 2,
                v => Loc.T("settings.seconds", v), v => _settings.MusicHideAfterPauseSeconds = v),
            ToggleRow(Loc.T("settings.notifyTrack"), _settings.NotifyTrackChange, v => _settings.NotifyTrackChange = v),
            ToggleRow(Loc.T("settings.swipe"), _settings.SwipeGestures, v => _settings.SwipeGestures = v)));
    }

    private void BuildNotifications(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.notifyPower"), _settings.NotifyPower, v => _settings.NotifyPower = v),
            ToggleRow(Loc.T("settings.notifyNetwork"), _settings.NotifyNetwork, v => _settings.NotifyNetwork = v),
            ToggleRow(Loc.T("settings.notifyVpn"), _settings.NotifyVpn, v => _settings.NotifyVpn = v),
            ToggleRow(Loc.T("settings.notifyAudio"), _settings.NotifyAudioDevice, v => _settings.NotifyAudioDevice = v),
            ToggleRow(Loc.T("settings.notifyDownloads"), _settings.NotifyDownloads, v => _settings.NotifyDownloads = v),
            ToggleRow(Loc.T("settings.notifyHotspot"), _settings.NotifyHotspot, v => _settings.NotifyHotspot = v),
            ToggleRow(Loc.T("settings.notifyWindows"), _settings.NotifyWindows, v => _settings.NotifyWindows = v),
            ToggleRow(Loc.T("settings.notifyTelegram"), _settings.NotifyTelegram, v => _settings.NotifyTelegram = v),
            ToggleRow(Loc.T("settings.notifyDiscord"), _settings.NotifyDiscord, v => _settings.NotifyDiscord = v),
            ToggleRow(Loc.T("settings.hideBanners"), _settings.HideWindowsBanners, v =>
            {
                _settings.HideWindowsBanners = v;
                BannerSettings.Apply(v, _settings);
            })));
        AddWindowsNotificationHelp(page);
    }

    private void BuildClipboard(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.clipboard"), _settings.ClipboardEnabled, v => _settings.ClipboardEnabled = v, refresh: true),
            _settings.ClipboardEnabled
                ? SegmentRow(Loc.T("settings.clipRetention"),
                    new[]
                    {
                        Loc.T("settings.clipSession"), Loc.T("settings.clipHour"), Loc.T("settings.clipDay"),
                        Loc.T("settings.clipWeek"), Loc.T("settings.clipForever")
                    },
                    Math.Max(0, Array.IndexOf(ClipboardCodes, _settings.ClipboardRetention)),
                    i => _settings.ClipboardRetention = ClipboardCodes[i])
                : null,
            _settings.ClipboardEnabled
                ? ActionRow(Loc.T("settings.clipClear"), () => ClipboardActivity.Current?.Clear())
                : null));
    }

    private void BuildShelf(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.shelf"), _settings.ShelfEnabled, v => _settings.ShelfEnabled = v),
            SegmentRow(Loc.T("settings.shelfHours"),
                ShelfHours.Select(h => h >= 72 ? Loc.T("settings.days", h / 24) : Loc.T("settings.hours", h)).ToList(),
                NearestShelfIndex(),
                i => _settings.ShelfRetentionHours = ShelfHours[i])));
    }

    private void BuildPomodoro(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.pomodoro"), _settings.PomodoroEnabled, v => _settings.PomodoroEnabled = v, refresh: true),
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoWork"), _settings.PomodoroWorkMinutes, 5, 90, 5,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroWorkMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoShort"), _settings.PomodoroShortBreakMinutes, 1, 30, 1,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroShortBreakMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoLong"), _settings.PomodoroLongBreakMinutes, 5, 60, 5,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroLongBreakMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoRounds"), _settings.PomodoroRounds, 2, 8, 1,
                    v => v.ToString(), v => _settings.PomodoroRounds = v)
                : null,
            _settings.PomodoroEnabled
                ? ToggleRow(Loc.T("settings.pomoAuto"), _settings.PomodoroAutoNext, v => _settings.PomodoroAutoNext = v)
                : null));
    }

    private string ClipboardLabel() => _settings.ClipboardRetention switch
    {
        "Hour" => Loc.T("settings.clipHour"),
        "Day" => Loc.T("settings.clipDay"),
        "Week" => Loc.T("settings.clipWeek"),
        "Forever" => Loc.T("settings.clipForever"),
        _ => Loc.T("settings.clipSession")
    };

    private string? ShelfLabel()
    {
        if (!_settings.ShelfEnabled)
            return null;

        var hours = ShelfHours[NearestShelfIndex()];
        return hours >= 72 ? Loc.T("settings.days", hours / 24) : Loc.T("settings.hours", hours);
    }

    private int NearestShelfIndex()
    {
        var best = 0;
        for (var i = 1; i < ShelfHours.Length; i++)
        {
            if (Math.Abs(ShelfHours[i] - _settings.ShelfRetentionHours)
                < Math.Abs(ShelfHours[best] - _settings.ShelfRetentionHours))
                best = i;
        }

        return best;
    }

    private void Changed(Action apply)
    {
        apply();
        _settings.Save();
        _applied();
    }

    private static void Gap(StackPanel page) => page.Children.Add(new Border { Height = 12 });

    private static void Section(StackPanel page, string title)
    {
        page.Children.Add(new TextBlock
        {
            Text = title.ToUpper(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = SectionBrush,
            Margin = new Thickness(10, 14, 0, 6)
        });
    }

    private static Border Card(params UIElement?[] rows)
    {
        var stack = new StackPanel();
        var first = true;

        foreach (var row in rows)
        {
            if (row == null)
                continue;

            if (!first)
                stack.Children.Add(new Border { Height = 1, Background = LineBrush, Margin = new Thickness(16, 0, 0, 0) });

            stack.Children.Add(row);
            first = false;
        }

        return new Border { CornerRadius = new CornerRadius(14), Background = CardBrush, Child = stack };
    }

    private UIElement ToggleRow(string title, bool value, Action<bool> set, bool refresh = false)
    {
        var grid = new Grid { Height = 46, Margin = new Thickness(16, 0, 14, 0) };
        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 56, 0)
        });

        var toggle = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        toggle.Initialize(value);
        toggle.Toggled += on =>
        {
            Changed(() => set(on));

            // Переключатель, от которого зависят остальные строки страницы: пересобираем её после клика.
            if (refresh)
                Dispatcher.InvokeAsync(RefillTop);
        };
        grid.Children.Add(toggle);

        // Клик по любому месту строки переключает так же, как клик по самому переключателю.
        var row = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            toggle.Flip();
        };
        return row;
    }

    private UIElement NavRow(string title, string? detail, string pageId)
    {
        var grid = new Grid { Height = 46, Margin = new Thickness(16, 0, 12, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        grid.Children.Add(label);

        if (!string.IsNullOrEmpty(detail))
        {
            var value = new TextBlock
            {
                Text = detail,
                FontSize = 13,
                Opacity = 0.5,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 6, 0)
            };
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
        }

        var chevron = new IconView
        {
            Icon = "Forward",
            Width = 12,
            Height = 12,
            Opacity = 0.4,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(chevron);

        var row = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            row.Opacity = 0.65; // нажатие видно сразу
        };
        row.MouseLeave += (_, _) => row.Opacity = 1;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            row.Opacity = 1;
            Push(pageId, label);
        };
        return row;
    }

    private void AddWindowsNotificationHelp(StackPanel page)
    {
        if (!_settings.NotifyWindows && !_settings.NotifyTelegram && !_settings.NotifyDiscord)
            return;

        var status = WindowsNotificationWatcher.Status;
        var key = status switch
        {
            WindowsNotificationStatus.NoIdentity => "notif.win.noIdentity",
            WindowsNotificationStatus.NeedsAccess => "notif.win.needsAccess",
            WindowsNotificationStatus.Active => "notif.win.active",
            WindowsNotificationStatus.Error => "notif.win.error",
            _ => null
        };

        if (key == null)
            return;

        page.Children.Add(new TextBlock
        {
            Text = Loc.T(key),
            FontSize = 12,
            Opacity = 0.55,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 8, 6, 0)
        });

        var installer = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? string.Empty, "Install-NotificationAccess.cmd");

        if (status == WindowsNotificationStatus.NoIdentity && System.IO.File.Exists(installer))
        {
            page.Children.Add(Card(ActionRow(Loc.T("notif.win.setup"), () => Launch(installer))));
        }
        else if (status == WindowsNotificationStatus.NeedsAccess)
        {
            page.Children.Add(Card(ActionRow(Loc.T("notif.win.openSettings"), () => Launch("ms-settings:privacy-notifications"))));
        }
    }

    private static void Launch(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "IslandSettingsView.Launch");
        }
    }

    private UIElement ActionRow(string title, Action action)
    {
        var label = new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 14, 0)
        };

        var row = new Border { Height = 46, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = label };
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
            label.Opacity = 0.5; // коротко «моргает», чтобы было видно, что сработало
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                label.Opacity = 1;
            };
            timer.Start();
        };
        return row;
    }

    private UIElement StepperRow(
        string title, int value, int min, int max, int step, Func<int, string> format, Action<int> set)
    {
        var grid = new Grid { Height = 46, Margin = new Thickness(16, 0, 8, 0) };
        grid.Children.Add(new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });

        var text = new TextBlock
        {
            Text = format(value),
            FontSize = 14,
            Width = 60,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);

        var minus = SmallRound("Remove");
        var plus = SmallRound("Add");

        minus.Click += (_, _) =>
        {
            value = Math.Max(min, value - step);
            text.Text = format(value);
            Changed(() => set(value));
        };
        plus.Click += (_, _) =>
        {
            value = Math.Min(max, value + step);
            text.Text = format(value);
            Changed(() => set(value));
        };

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        controls.Children.Add(minus);
        controls.Children.Add(text);
        controls.Children.Add(plus);
        grid.Children.Add(controls);
        return grid;
    }

    private static Button SmallRound(string icon) => new()
    {
        Style = (Style)Application.Current.FindResource("RoundButton"),
        Width = 32,
        Height = 32,
        Content = new IconView { Icon = icon, Width = 16, Height = 16 }
    };

    private UIElement SegmentRow(
        string title, IReadOnlyList<string> labels, int selected, Action<int> choose)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 12, 14, 6) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 14 });

        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var chips = new List<(Border Chip, TextBlock Label)>();
        var current = selected;

        void Paint()
        {
            for (var i = 0; i < chips.Count; i++)
            {
                var on = i == current;
                chips[i].Chip.Background = on ? Brushes.White : ChipOffBrush;
                chips[i].Label.Foreground = on ? Brushes.Black : Brushes.White;
            }
        }

        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var label = new TextBlock { Text = labels[i], FontSize = 12, FontWeight = FontWeights.SemiBold };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                Child = label
            };

            chip.MouseLeftButtonDown += (_, e) => e.Handled = true;
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (index == current)
                    return;

                current = index;
                Paint();
                Changed(() => choose(index));
            };

            chips.Add((chip, label));
            wrap.Children.Add(chip);
        }

        Paint();
        panel.Children.Add(wrap);
        return panel;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
