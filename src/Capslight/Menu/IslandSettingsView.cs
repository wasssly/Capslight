using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Capslight.Controls;
using Capslight.Activities.Music;
using Capslight.Core;
using Capslight.Services.Updates;

namespace Capslight.Menu;

/// <summary>
/// Настройки прямо в острове: карточки с переключателями, шагами и выбором из вариантов.
/// Всё применяется сразу; то, что требует перезапуска, помечает кнопка «Перезапустить» в шапке.
/// </summary>
public sealed partial class IslandSettingsView : UserControl
{
    public static readonly Size ViewSize = new(400, 344);

    private const double HeaderHeight = 56;

    private static readonly Brush CardBrush = Theme.Ink(0x14);
    private static readonly Brush LineBrush = Theme.Ink(0x14);
    private static readonly Brush SectionBrush = Theme.Ink(0x66);
    private static readonly Brush ChipOffBrush = Theme.Ink(0x1F);

    private static readonly string[] LanguageCodes = { "auto", "en", "ru" };
    private static readonly int[] ShelfHours = { 1, 6, 24, 72, 168 };
    private static readonly string[] IdleCodes = { "Time", "Date", "Battery", "None" };
    private static readonly string[] LookCodes = { nameof(IslandLook.Black), nameof(IslandLook.White), nameof(IslandLook.Wallpaper), nameof(IslandLook.Cover) };
    private static readonly string[] ClockCodes = { "Auto", "24", "12" };
    private static readonly string[] ClipboardCodes = { "Session", "Hour", "Day", "Week", "Forever" };

    private readonly AppSettings _settings;
    private readonly Func<MusicActivity?> _getMusic;
    private event Action? ViewportChanged;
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

    // Затухание у краёв: две полоски цвета тела острова поверх страницы. Маска на всей области заставляла WPF
    // рисовать текст через промежуточную картинку, и он становился мутным.
    private const double FadeHeight = 14;
    private readonly Rectangle _fadeTop = CreateFade(top: true);
    private readonly Rectangle _fadeBottom = CreateFade(top: false);

    private static Rectangle CreateFade(bool top)
    {
        var mask = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        mask.GradientStops.Add(new GradientStop(Colors.Black, top ? 0 : 1));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), top ? 1 : 0));
        mask.Freeze();

        return new Rectangle
        {
            Height = FadeHeight,
            VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Fill = Theme.Body,
            OpacityMask = mask,
            IsHitTestVisible = false,
            Opacity = 0
        };
    }

    public IslandSettingsView(AppSettings settings, Action applied, Action close, Func<MusicActivity?> getMusic)
    {
        _settings = settings;
        _getMusic = getMusic;
        _applied = applied;
        _close = close;
        InitializeSearch();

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
        _underHost.RenderTransform = _underMove;
        _topHost.RenderTransform = _topMove;
        _viewport.Children.Add(_underHost);
        _viewport.Children.Add(_topHost);
        _viewport.Children.Add(_fadeTop);
        _viewport.Children.Add(_fadeBottom);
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
            Focusable = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Content = new IconView { Icon = "Back", Width = 18, Height = 18 }
        };
        System.Windows.Automation.AutomationProperties.SetName(back, Loc.T("tools.noteBack"));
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
        ViewportChanged?.Invoke();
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

        _fadeTop.Opacity = Math.Clamp(_offset / FadeHeight, 0, 1);
        _fadeBottom.Opacity = Math.Clamp((scrollable - _offset) / FadeHeight, 0, 1);
    }

    /// <summary>Собирает настройки заново по текущим значениям; всегда с первой страницы.</summary>
    public void Rebuild()
    {
        var root = CreatePage("root");
        FillPage(root);
        ShowRoot(root);
    }

    private void ShowRoot(StackPage root)
    {
        StopScrolling();
        StopPageAnimation();

        _busy = false;
        _popping = false;
        _pushing = false;
        _pressTracking = false;
        _dragging = false;
        _stack.Clear();

        _stack.Add(root);
        AttachLayers();
        Activate(root);
        SetX(0);
        SetTitle(root.Title(), TitleMode.Instant, null, 1);
        UpdateMask();
    }

    private StackPage CreatePage(string id) => id switch
    {
        "look" => new StackPage(id, () => Loc.T("settings.look"), BuildLook),
        "behavior" => new StackPage(id, () => Loc.T("settings.behavior"), BuildBehavior),
        "home" => new StackPage(id, () => Loc.T("settings.homeGroup"), BuildHome),
        "music" => new StackPage(id, () => Loc.T("settings.sound"), BuildMusic),
        "indicators" => new StackPage(id, () => Loc.T("settings.indicators"), BuildIndicators),
        "capture" => new StackPage(id, () => Loc.T("settings.capture"), BuildCapture),
        "general" => new StackPage(id, () => Loc.T("settings.general"), BuildGeneral),
        "notifications" => new StackPage(id, () => Loc.T("settings.notifGroup"), BuildNotifications),
        "timers" => new StackPage(id, () => Loc.T("settings.timers"), BuildTimers),
        "clipboard" => new StackPage(id, () => Loc.T("settings.clipGroup"), BuildClipboard),
        "shelf" => new StackPage(id, () => Loc.T("settings.shelfGroup"), BuildShelf),
        "history" => new StackPage(id, () => Loc.T("update.history"), BuildHistory),
        _ when id.StartsWith("release/") && int.TryParse(id.AsSpan(8), out var index)
            && index >= 0 && index < ReleaseHistory.Entries.Count => ReleasePage(id, ReleaseHistory.Entries[index]),
        "currentNotes" => new StackPage(id, () => Loc.T("update.currentNotes"),
            page => BuildNotes(page, CurrentVersionText(), UpdateService.CurrentNotes)),
        "availableNotes" => new StackPage(id, () => Loc.T("update.notes"), page =>
        {
            if (UpdateService.Available is { } release)
                BuildNotes(page, UpdateService.DisplayVersion(release), release.Notes);
        }),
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
            _topHost.Background = Theme.Body; // непрозрачная: нижняя страница сквозь неё не видна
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
        KeyboardNavigation.SetTabNavigation(_underHost, KeyboardNavigationMode.None);
        KeyboardNavigation.SetTabNavigation(_content, KeyboardNavigationMode.Cycle);
        _move = page.Move;
        _offset = page.Offset;
        _maskOffset = double.NaN;
        _maskScrollable = double.NaN;
        ViewportChanged?.Invoke();
    }

    private double ViewportWidth => Math.Max(1, _viewport.ActualWidth);

    private void SetX(double x)
    {
        _x = x;
        var width = ViewportWidth;
        _topMove.X = x;
        ViewportChanged?.Invoke();
        _underMove.X = -Parallax * (width - x);
        _shade.Opacity = 0.06 * Math.Clamp(1 - x / width, 0, 1);
    }

    /// <summary>Открыть страницу настроек сразу (например, «updates» по клику на уведомление об обновлении).</summary>
    public void OpenPage(string id) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => Push(id, null));

    private void RevealSetting(string title)
    {
        static TextBlock? Find(DependencyObject node, string title)
        {
            if (node is TextBlock block && block.Text == title)
                return block;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (Find(VisualTreeHelper.GetChild(node, i), title) is { } found)
                    return found;
            return null;
        }

        if (Find(_content, title) is not { } target)
            return;
        var y = target.TransformToAncestor(_content).Transform(new Point()).Y;
        SetOffset(SnapToPixels(y - _viewport.ActualHeight * 0.32));
        var highlight = new SolidColorBrush(Theme.InkColor(0x42));
        target.HorizontalAlignment = HorizontalAlignment.Left;
        target.Background = highlight;
        var fade = new DoubleAnimation(1, 0, Motion.Ms(550)) { BeginTime = TimeSpan.FromMilliseconds(850) };
        fade.Completed += (_, _) =>
        {
            target.ClearValue(TextBlock.BackgroundProperty);
            target.ClearValue(HorizontalAlignmentProperty);
        };
        highlight.BeginAnimation(Brush.OpacityProperty, fade);
    }

    private void Push(string id, FrameworkElement? label, string? searchTitle = null)
    {
        var keyboard = _typing && Keyboard.FocusedElement is Button && Mouse.LeftButton != MouseButtonState.Pressed;
        if (!keyboard)
            EndTyping();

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
            if (keyboard)
                _content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            if (searchTitle != null)
                RevealSetting(searchTitle);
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
        if (Motion.Reduced)
        {
            StopPageAnimation();
            SetX(target);
            done();
            return;
        }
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
        if (Motion.Reduced)
            mode = TitleMode.Instant;
        if (mode == TitleMode.Instant)
        {
            _titleHost.Children.Clear();
            _titleText = null;
        }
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

        if (mode == TitleMode.Instant)
            return;

        if (previous != null)
        {
            var fade = new DoubleAnimation(0, Motion.Ms(180)) { EasingFunction = easeOut };
            fade.Completed += (_, _) => _titleHost.Children.Remove(previous);
            previous.BeginAnimation(OpacityProperty, fade);

            if (previous.Tag is TranslateTransform oldMove)
                oldMove.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(direction * -40, Motion.Ms(180)) { EasingFunction = easeOut });
        }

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
}
