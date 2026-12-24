using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Где на острове стоит лицо талисмана.</summary>
public enum FaceSlot
{
    /// <summary>Лица нет: на острове что-то показано или он раскрыт.</summary>
    Hidden,

    /// <summary>По центру пустого острова.</summary>
    Center,

    /// <summary>У правого края: слева остаются часы или текст песни.</summary>
    Side
}

/// <summary>Всё, что нужно <see cref="MascotFace"/> для одного кадра: считает это <see cref="MascotEars"/>.</summary>
public readonly record struct FacePose(
    double GazeX, double GazeY, double Blink, double Sleep, double Smile, double Yawn, double Squint,
    double Enjoy, double Surprise, double Nod, double Sway, double Shake, double Whiskers, double Music,
    float[] Bars, double Breath, double Slot, double EchoPhase);

/// <summary>
/// Уши лежат под телом острова, которое закрывает их основания.
/// Общий кадр для ушей и <see cref="MascotFace"/> синхронизирует жесты и реакцию на музыку.
/// </summary>
public sealed partial class MascotEars : FrameworkElement
{
    /// <summary>Персонажи по порядку показа в настройках; None выключает талисман.</summary>
    public static readonly string[] Kinds = { "None", "Cat", "Fox", "Bunny" };

    /// <summary>Сколько места над островом нужно ушам; на столько опускается остров, чтобы уши не уходили за экран.</summary>
    public const double Room = 26;

    /// <summary>По три частотные группы на каждую сторону мордочки.</summary>
    public const int Bars = 6;

    private const double NapIdleSeconds = 25, NapPausedSeconds = 1.4, YawnLead = 1.35, BlinkSeconds = 0.19, GreetSeconds = 0.65;

    private bool _running;
    private Brush? _accentBrush;
    private Color _accentColor;
    private readonly System.Windows.Threading.DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Random _random = new();
    private DateTime _last = DateTime.UtcNow;
    private volatile float _beatTarget;
    // Каждое ухо двигается само, как пружина с лёгким перелётом: цель задаёт настроение, а ухо чуть запаздывает и
    // покачивается после остановки. Из-за этого уши живые, а не «приклеены» к цели.
    private readonly Spring[] _angle =
    {
        new(0, 230, Spring.DampingFor(230, 0.5)), new(0, 230, Spring.DampingFor(230, 0.5))
    };
    private readonly Spring[] _lift =
    {
        new(0, 300, Spring.DampingFor(300, 0.55)), new(0, 300, Spring.DampingFor(300, 0.55))
    };
    private readonly float[] _fold = new float[2];
    private readonly float[] _barTarget = new float[Bars];
    private readonly float[] _barSmooth = new float[Bars];
    private float _beat;
    private double _pillWidth = 200;
    private double _pillHeight = 34;
    private string _kind = "None";
    private FaceSlot _slot = FaceSlot.Hidden;

    // Сглаженные значения 0..1: каждый кадр догоняют цель, поэтому движения плавные, а не рывками.
    private float _sleep;
    private float _perk;
    private float _attention;
    private float _squint;
    private float _excite;
    private float _surprise;
    private float _poke;
    private float _nudge;
    private float _nudgeTarget;
    private float _lean;
    private float _music;
    private float _slotMix;
    private float _breath;
    private float _energy;     // средний уровень спектра
    private float _vibe;       // насколько громко и «заводно» играет музыка
    private double _period = 0.5;
    private double _phase;
    private double _echoPhase;
    private long _lastLevels;
    private float _nodSmooth;

    private Vector _look;
    private Point _lastCursor;
    private bool _hasCursor;
    private bool _wasHover;
    private bool _wasPlaying;
    private bool _wasPaused;

    private double _napAt = NapIdleSeconds;
    private double _blinkAt = 2.5;
    private double _blinkStart = -1;
    private bool _doubleBlink;
    private double _greetAt = -1;
    private double _nextEar = 4, _nextLook = 9, _nextDream = 20, _nextEnjoy = 12;
    private bool _shakeQueued;

    private enum GestureKind { None, Twitch, Look, Yawn, Dream, Enjoy, Shake }

    private GestureKind _gesture;
    private double _gestureStart;
    private int _gestureSide = 1;
    private double _bassAverage;
    private double _sinceKick = 1;
    private bool _armed = true;
    private int _kickSide = -1;
    private float _swayTarget;
    private float _swaySmooth;
    private float _kickStrength;

    public MascotEars()
    {
        IsHitTestVisible = false;
        _rest.Tick += (_, _) => Step();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) =>
        {
            Motion.Changed += UpdateTimer;
            UpdateTimer();
        };
        Unloaded += (_, _) =>
        {
            Motion.Changed -= UpdateTimer;
            _rest.Stop();
            CompositionTarget.Rendering -= OnRendering;
            _running = false;
        };
    }

    /// <summary>Лицо, которое рисуется на теле острова; состояние его движений считает этот же талисман.</summary>
    public MascotFace? Face { get; set; }

    /// <summary>Играет музыка: талисман танцует.</summary>
    public bool Playing { get; set; }

    /// <summary>Музыка на паузе, но остров её ещё показывает: талисман зевает и засыпает.</summary>
    public bool Paused { get; set; }

    /// <summary>Курсор над островом: талисман здоровается и настораживается.</summary>
    public bool Hover { get; set; }

    /// <summary>Остров нажат или его тянут: уши прижимаются, глаза щурятся.</summary>
    public bool Pressed { get; set; }

    /// <summary>Над островом держат файлы: талисман радуется.</summary>
    public bool Excited { get; set; }

    /// <summary>Цвет обложки для подсветки ушей.</summary>
    public Color Accent { get; set; } = Color.FromRgb(105, 166, 242);

    /// <summary>Где на острове стоит лицо.</summary>
    public FaceSlot Slot
    {
        get => _slot;
        set => _slot = value;
    }

    /// <summary>Кадр лица для <see cref="MascotFace"/>.</summary>
    public FacePose Pose { get; private set; }

    /// <summary>Короткий испуг или интерес: новое событие на острове, щелчок.</summary>
    public void Poke()
    {
        _poke = 1;
        Wake();
    }

    /// <summary>Кивок в сторону (листание трека): -1 влево, 1 вправо.</summary>
    public void Nudge(int direction)
    {
        _nudgeTarget = Math.Clamp(direction, -1, 1);
        _shakeQueued = true;
        Wake();
    }

    /// <summary>Новый трек: уши встряхиваются и розовеют.</summary>
    public void Shake() => _shakeQueued = true;

    public string Kind
    {
        get => _kind;
        set
        {
            var normalized = Array.IndexOf(Kinds, value) >= 0 ? value : "None";
            if (normalized == _kind)
                return;

            _kind = normalized;
            Visibility = normalized == "None" ? Visibility.Collapsed : Visibility.Visible;
            if (Face != null)
                Face.Kind = normalized;

            UpdateTimer();
            InvalidateVisual();
        }
    }

    /// <summary>Размер тела острова: уши стоят у его плеч, а лицо лежит на нём.</summary>
    public void PlaceOn(double pillWidth, double pillHeight)
    {
        if (Math.Abs(pillWidth - _pillWidth) < 0.5 && Math.Abs(pillHeight - _pillHeight) < 0.5)
            return;

        _pillWidth = pillWidth;
        _pillHeight = pillHeight;
        if (Face != null)
        {
            Face.Width = pillWidth;
            Face.Height = Math.Min(pillHeight, 34);
        }

        InvalidateVisual();
    }

    /// <summary>Уровень баса 0..1 из спектра; вызывается из потока звука.</summary>
    public void Beat(float level) => _beatTarget = Math.Clamp(level, 0f, 1f);

    /// <summary>Уровни шести частотных групп 0..1 (от басов к верхам); вызывается из потока звука.</summary>
    public void Levels(float[] bands)
    {
        for (var i = 0; i < Bars && i < bands.Length; i++)
            _barTarget[i] = Math.Clamp(bands[i], 0f, 1f);

        Volatile.Write(ref _lastLevels, Environment.TickCount64);
    }

    private void UpdateTimer()
    {
        var active = IsLoaded && IsVisible && _kind != "None";
        _rest.IsEnabled = active && Motion.Reduced;
        var run = active && !Motion.Reduced;
        if (run == _running)
            return;

        _running = run;
        if (run)
        {
            _last = DateTime.UtcNow;
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private void OnRendering(object? sender, EventArgs e) => Step();

    private static void Approach(ref float value, float target, double rate, double dt) =>
        value += (target - value) * (float)(1 - Math.Exp(-rate * dt));

    private double Now => (DateTime.UtcNow - _start).TotalSeconds;

    // Что-то случилось: просыпаемся и откладываем сон.
    private void Wake()
    {
        var now = Now;
        _napAt = now + (Paused ? 12 : NapIdleSeconds);
        if (_gesture is GestureKind.Yawn or GestureKind.Dream)
            _gesture = GestureKind.None;
    }

    private void Step()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _last).TotalSeconds, 0.001, 0.1);
        _last = now;
        var seconds = Now;

        TrackMood(seconds);

        var spectrum = 0f;
        for (var i = 0; i < Bars; i++)
            spectrum += _barSmooth[i];

        Approach(ref _energy, Playing ? spectrum / Bars : 0f, 5, dt);
        Approach(ref _vibe, Playing ? Math.Clamp((_energy - 0.1f) * 4f, 0f, 1f) : 0f, 3, dt);

        // При тишине WASAPI может перестать присылать кадры без завершающего нулевого уровня.
        var live = Playing && Environment.TickCount64 - Volatile.Read(ref _lastLevels) < 250;
        var target = live ? _beatTarget : 0f;
        Approach(ref _beat, target, target > _beat ? 40 : 9, dt);
        for (var i = 0; i < Bars; i++)
        {
            var barTarget = live ? _barTarget[i] : 0f;
            Approach(ref _barSmooth[i], barTarget, barTarget > _barSmooth[i] ? 38 : 10, dt);
        }

        var asleep = !Playing && seconds >= _napAt;
        var rate = asleep ? (_kind == "Cat" ? 1.65 : 2.4) : (_kind == "Cat" ? 3.1 : 5.2);
        Approach(ref _sleep, asleep ? 1f : 0f, rate, Motion.Reduced ? 0.5 : dt);
        Approach(ref _perk, Hover ? 1f : 0f, 12, dt);
        Approach(ref _squint, Pressed ? 1f : 0f, 22, dt);
        Approach(ref _excite, Excited ? 1f : 0f, 9, dt);
        Approach(ref _music, Playing || Paused ? 1f : 0f, 6, dt);
        Approach(ref _slotMix, _slot == FaceSlot.Side ? 1f : 0f, 9, dt);
        _poke *= (float)Math.Exp(-dt * 3.2);
        _surprise *= (float)Math.Exp(-dt * 2.4);
        Approach(ref _nudge, _nudgeTarget, 16, dt);
        _nudgeTarget *= (float)Math.Exp(-dt * 7);
        _breath = asleep && _sleep > 0.9f ? (float)Math.Sin(seconds * Math.PI * 2 / 3.7) : 0;

        TrackCursor(seconds, dt, asleep);
        var rhythm = Rhythm(seconds, dt);
        // Сброс фазы кивка на ударе не должен возвращать расходящиеся дуги к мордочке.
        if (Playing && !Motion.Reduced)
            _echoPhase = (_echoPhase + dt / _period) % 1;

        var gesture = RunGestures(seconds, asleep);

        var blink = BlinkAt(seconds);
        var greet = _greetAt >= 0 && seconds - _greetAt < GreetSeconds ? Math.Sin(Math.PI * (seconds - _greetAt) / GreetSeconds) : 0;

        // Радость: от жеста, от файла над островом и при приветствии на наведении.
        var enjoy = Math.Max(gesture.Enjoy, _excite);
        var playingNow = Playing && !asleep ? 1.0 : 0.0;

        Pose = new FacePose(
            GazeX: _look.X + gesture.Look + _nudge * 0.6,
            GazeY: _look.Y,
            Blink: blink,
            Sleep: _sleep * _sleep * (3 - 2 * _sleep),
            Smile: Math.Max(greet, _poke * 0.3),
            Yawn: gesture.Yawn,
            Squint: Math.Max(Math.Max(_squint, gesture.Squint), 0.38f * _vibe * (1 - _sleep)),
            Enjoy: enjoy,
            Surprise: Math.Max(_surprise, _poke),
            Nod: playingNow * rhythm.Nod * (_kind == "Cat" ? 0.65 : 1),
            Sway: playingNow * rhythm.Sway + (_kind == "Fox" && !Motion.Reduced ? _look.X * 0.35 * (1 - _sleep) : 0),
            Shake: gesture.Shake,
            Whiskers: gesture.Whiskers,
            Music: _music * (1 - _sleep),
            Bars: _barSmooth,
            Breath: _breath,
            Slot: _slotMix,
            EchoPhase: _echoPhase);

        _earFrame = gesture;
        UpdateEars(dt, seconds, gesture);
        InvalidateVisual();
        if (Face is { Opacity: > 0.01 })
            Face.InvalidateVisual();
    }

    private (double Ear, double Whiskers, double Look, double Yawn, double Squint, double Enjoy, double Shake, double Tint) _earFrame;

    // Смена настроения: при паузе зевок и сон, при музыке бодрость, в покое отсчёт до сна.
    private void TrackMood(double seconds)
    {
        if (Hover && !_wasHover)
        {
            _greetAt = seconds;
            Wake();
        }

        if (Pressed || Excited)
            Wake();

        _wasHover = Hover;

        if (Playing != _wasPlaying || Paused != _wasPaused)
        {
            _wasPlaying = Playing;
            _wasPaused = Paused;
            _gesture = GestureKind.None;
            _napAt = Paused ? seconds + NapPausedSeconds : Playing ? double.PositiveInfinity : seconds + NapIdleSeconds;
            _nextEar = seconds + 3 + _random.NextDouble() * 4;
            _nextLook = seconds + 7 + _random.NextDouble() * 5;
            _nextDream = _napAt + 6 + _random.NextDouble() * 8;
            _nextEnjoy = seconds + 9 + _random.NextDouble() * 7;
        }
    }

    // Курсор берётся прямо из системы, поэтому талисман видит его везде на экране, а не только над островом.
    private void TrackCursor(double seconds, double dt, bool asleep)
    {
        var lookTarget = new Vector(0, 0);
        var attention = 0f;
        var lean = 0f;

        if (!asleep && TryCursor(out var cursor))
        {
            var centre = ActualWidth / 2;
            var eyeY = Room + Math.Min(_pillHeight, 34) / 2;
            var dx = cursor.X - centre;
            var dy = cursor.Y - eyeY;
            var length = Math.Sqrt(dx * dx + dy * dy);

            var moved = _hasCursor ? (cursor - _lastCursor).Length : 0;
            var speed = moved / dt;
            _lastCursor = cursor;
            _hasCursor = true;

            // Рядом с островом уши настораживаются; резкий пролёт курсора пугает; пока мышь двигают рядом, не спит.
            var near = Math.Clamp(1 - (length - 70) / 380, 0, 1);
            attention = (float)near;
            if (moved > 3 && length < 260)
                _napAt = Math.Max(_napAt, seconds + (Paused ? 6 : NapIdleSeconds));

            if (speed > 1500 && near > 0.35 && _surprise < 0.3f)
                _surprise = 0.8f;

            lean = (float)Math.Clamp(dx / 300, -1, 1);

            if (length > 1)
            {
                var strength = Math.Min(1, length / 110);
                lookTarget = new Vector(dx / length * strength, dy / length * strength);
            }
        }

        if (Playing && !Hover && !Pressed)
            lookTarget += new Vector(Math.Sin(seconds * 1.4) * 0.12, Math.Sin(seconds * 0.9) * 0.06);

        _look += (lookTarget - _look) * (1 - Math.Exp(-14 * dt));
        _look = new Vector(Math.Clamp(_look.X, -1, 1), Math.Clamp(_look.Y, -1, 1));

        Approach(ref _attention, Hover ? 1f : attention, 6, dt);
        Approach(ref _lean, lean, 7, dt);
    }

    private bool TryCursor(out Point point)
    {
        point = default;
        if (PresentationSource.FromVisual(this) == null || !GetCursorPos(out var screen))
            return false;

        try
        {
            point = PointFromScreen(new Point(screen.X, screen.Y));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Удар баса: сравниваем быстрый уровень с медленной средней. Долгая нота бьёт один раз, а не всё время.
    // Талисман запоминает темп по промежуткам между ударами и качается в этот темп и между ударами, а не только на них:
    // поэтому движение плавное, без пауз, когда удар пропущен или музыка тихая.
    private (double Nod, double Sway) Rhythm(double seconds, double dt)
    {
        var low = _beat;
        _sinceKick += dt;
        var rise = low - _bassAverage;
        _bassAverage += rise * (1 - Math.Exp(-dt / 0.22));
        if (rise < 0.04)
            _armed = true;

        if (_armed && _sinceKick >= 0.24 && low > 0.36 && rise > 0.12)
        {
            if (_sinceKick is > 0.28 and < 1.2)
                _period += (_sinceKick - _period) * 0.35;

            _armed = false;
            _sinceKick = 0;
            _kickStrength = (float)Math.Clamp((low - 0.4) * 2.5, 0.3, 1);
            _kickSide = -_kickSide;
            _phase = 0;
        }

        _kickStrength *= (float)Math.Exp(-dt * 1.4);
        _phase += dt / Math.Clamp(_period, 0.3, 1.1);
        if (_phase >= 1)
        {
            _phase -= 1;
            _kickSide = -_kickSide; // без ударов качаемся в тот же темп, наклон чередуется
        }

        // Голова опускается на долю и поднимается к следующей; сила растёт с громкостью и силой удара.
        var amount = 0.3 + 0.7 * Math.Max(_vibe, _kickStrength);
        var bounce = 0.5 + 0.5 * Math.Cos(2 * Math.PI * _phase);
        Approach(ref _nodSmooth, (float)(bounce * amount), 22, dt);

        _swayTarget = _kickSide * (0.4f + 0.5f * _vibe);
        Approach(ref _swaySmooth, _swayTarget, 7, dt);
        return (_nodSmooth, _swaySmooth);
    }

    // Цели ушей по настроению: поворот к курсору, внимание, музыка, зевок, сон. Сами значения ведут пружины.
    private void UpdateEars(double dt, double seconds, (double Ear, double Whiskers, double Look, double Yawn, double Squint, double Enjoy, double Shake, double Tint) frame)
    {
        var style = Design;
        var pose = Pose;
        var calm = Motion.Reduced ? 0 : 1;

        double Level(int from) => (_barSmooth[from] + _barSmooth[from + 1] + _barSmooth[from + 2]) / 3;

        for (var i = 0; i < 2; i++)
        {
            var side = i == 0 ? -1 : 1;

            // Ухо складывается, когда «его» половина спектра тихая, на паузе, при зевке и от щелчка жеста.
            var sway = _kind switch
            {
                "Bunny" => Math.Sin(seconds * (i == 0 ? 1.8 : 2.35) + side) * 3.1,
                "Fox" => Math.Sin(seconds * 1.6 + side) + _look.X * side * 4,
                _ => Math.Sin(seconds * 0.88 + side) * 0.85
            };
            sway *= calm * (1 - _sleep);
            var flick = Math.Max(0, side * frame.Ear);
            var band = Level(i * 3);
            var fold = (_kind == "Bunny" ? 0.62 : 0.48) * _sleep + 0.1 * pose.Smile + 0.5 * frame.Yawn + 0.3 * (Playing ? 1 - Math.Min(1, band * 2.2) : 0) + 0.38 * flick;
            fold = Math.Min(0.86, fold);
            _fold[i] += ((float)fold - _fold[i]) * (float)(1 - Math.Exp(-10 * dt));

            // Уши поворачиваются к курсору, встают при внимании, прижимаются при нажатии.
            // Высота и наклон ушей не зависят от того, далеко курсор или близко: раньше они «росли» при приближении курсора.
            // Курсор лишь слегка поворачивает уши в свою сторону; остальное события (удар, испуг, нажатие).
            var angle = (style.Tilt + sway - _beat * 8 + _fold[i] * 16 - _surprise * 8 + _squint * 12) * side
                        + _lean * 4 + _nudge * 10 + pose.Sway * 3;
            // Подъём (плюс вверх): на ударе, при внимании, испуге и кивке уши поднимаются, на паузе и при нажатии опускаются.
            // Раньше знак был обратным: на ударах и при наведении уши уходили внутрь острова.
            var lift = _beat * 2.6 + _poke * 3 + _surprise * 2.2 + pose.Nod * 2
                       - _sleep * 2.5 - _squint * 1.8;

            _angle[i].Target = angle;
            _lift[i].Target = Math.Clamp(lift, -3.5, 4.5);
            _angle[i].Advance(dt);
            _lift[i].Advance(dt);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
}
