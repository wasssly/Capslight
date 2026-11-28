using System.Media;
using System.Windows;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Activities.Countdown;

/// <summary>
/// Таймер. Выбор минут колесом мыши, кнопками или готовым пресетом (1–99), пауза, звонок до клика.
/// Пока играет музыка, идущий таймер отделяется в «пузырь» рядом с островом.
/// </summary>
public sealed class CountdownActivity : IslandActivity
{
    private enum State { Idle, Setting, Running, Paused, Ringing }

    private const int MinSeconds = 5;
    private const int MaxSeconds = 99 * 60 + 59;
    private const int MinuteStep = 60;
    private const int SecondStep = 5;
    private static readonly TimeSpan RingInterval = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan RingLimit = TimeSpan.FromMinutes(2);

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _ring = new() { Interval = RingInterval };

    private State _state = State.Idle;
    private int _setupSeconds = 25 * 60;   // что выбрано в окне выбора времени
    private bool _editSeconds;             // колесо, «+» и «−» меняют секунды, а не минуты
    private TimeSpan _total;
    private TimeSpan _pausedRemaining;
    private DateTime _endsAt;
    private DateTime _ringStarted;

    private string _timeText = "25:00";
    private double _progress = 1;
    private string _statusText = string.Empty;

    public CountdownActivity()
    {
        CompactView = new CountdownCompactView { DataContext = this };
        ExpandedView = new CountdownExpandedView { DataContext = this };
        BubbleView = new CountdownBubbleView { DataContext = this };

        _tick.Tick += (_, _) => Update();
        _ring.Tick += (_, _) => RingOnce();
        _statusText = Loc.T("timer.title");
        Loc.Changed += OnLanguageChanged;
    }

    public override string Id => "countdown";

    /// <summary>
    /// Идущий таймер ниже музыки (она главная, таймер в пузыре); выбор минут и звонок важнее всего.
    /// </summary>
    public override int Priority => _state is State.Setting or State.Ringing ? 60 : -5;

    public override bool PrefersExpanded => _state is State.Setting or State.Ringing;

    public override Size CompactSize => new(132, 34);
    public override Size ExpandedSize => _state == State.Setting ? new Size(320, 224) : new Size(340, 96);
    public override Size BubbleSize => new(78, 34);

    public override FrameworkElement CompactView { get; }
    public override FrameworkElement? ExpandedView { get; }
    public override FrameworkElement? BubbleView { get; }

    public override IEnumerable<MenuRow> MenuRows => new[]
    {
        new MenuRow(
            Loc.T("timer.title"),
            () => _state is State.Running or State.Paused ? _timeText : null,
            OnMenuClick)
    };

    /// <summary>Время: «25:00» при выборе, остаток при отсчёте. Цифры в видах катятся сами.</summary>
    public string TimeText
    {
        get => _timeText;
        private set
        {
            if (SetField(ref _timeText, value))
                OnPropertyChanged(nameof(BubbleText));
        }
    }

    /// <summary>Время для узкого пузыря: после часа без секунд («1:39»), чтобы поместилось рядом с кольцом.</summary>
    public string BubbleText
    {
        get
        {
            var remaining = _state is State.Running or State.Paused ? Remaining() : TimeSpan.Zero;
            if (remaining.TotalHours < 1)
                return _timeText;

            return $"{(int)remaining.TotalHours}:{remaining.Minutes:00}";
        }
    }

    /// <summary>Оставшаяся доля времени 0..1 (для кольца).</summary>
    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    /// <summary>На паузе цифры тускнеют.</summary>
    public double DigitsOpacity => _state == State.Paused ? 0.5 : 1;

    public bool IsMinutesUnit => !_editSeconds;
    public bool IsSecondsUnit => _editSeconds;
    public string UnitMinLabel => Loc.T("timer.unitMin");
    public string UnitSecLabel => Loc.T("timer.unitSec");

    public bool IsSetting => _state == State.Setting;
    public bool IsNotSetting => _state != State.Setting;
    public bool IsRunningOrPaused => _state is State.Running or State.Paused;
    public bool IsRinging => _state == State.Ringing;
    public string PlayPauseIcon => _state == State.Paused ? "Play" : "Pause";
    public string StartLabel => Loc.T("timer.start");
    public string SnoozeLabel => Loc.T("timer.snooze");

    /// <summary>Открыть выбор времени. Колесо мыши над островом меняет минуты или секунды (что выбрано).</summary>
    public void BeginSetting(int? minutes = null)
    {
        if (minutes is int value)
            _setupSeconds = Math.Clamp(value * 60, MinSeconds, MaxSeconds);

        StopTimers();
        SetState(State.Setting);
        ShowSetup();
        Progress = 1;
        IsActive = true;
    }

    /// <summary>Шаг вверх или вниз: минута или пять секунд, смотря какая единица выбрана.</summary>
    public void Adjust(int delta)
    {
        if (_state != State.Setting)
            return;

        _setupSeconds = Math.Clamp(_setupSeconds + delta * (_editSeconds ? SecondStep : MinuteStep), MinSeconds, MaxSeconds);
        ShowSetup();
    }

    /// <summary>Готовое значение в минутах (плашки 5, 10, 15, 25, 45).</summary>
    public void SetMinutes(int minutes)
    {
        if (_state != State.Setting)
            return;

        _setupSeconds = Math.Clamp(minutes * 60, MinSeconds, MaxSeconds);
        ShowSetup();
    }

    /// <summary>Выбрать, что меняют кнопки и колесо: секунды или минуты.</summary>
    public void SetUnit(bool seconds)
    {
        if (_editSeconds == seconds)
            return;

        _editSeconds = seconds;
        OnPropertyChanged(nameof(IsMinutesUnit));
        OnPropertyChanged(nameof(IsSecondsUnit));
    }

    public void StartFromSetting() => Start(TimeSpan.FromSeconds(_setupSeconds));

    private void ShowSetup() => TimeText = TimeFormat.Countdown(TimeSpan.FromSeconds(_setupSeconds));

    public void Start(TimeSpan duration)
    {
        StopTimers();
        _total = duration;
        _endsAt = DateTime.UtcNow + duration;
        SetState(State.Running);
        _tick.Start();
        Update();
        IsActive = true;
    }

    public void TogglePause()
    {
        if (_state == State.Running)
        {
            _pausedRemaining = Remaining();
            _tick.Stop();
            SetState(State.Paused);
        }
        else if (_state == State.Paused)
        {
            _endsAt = DateTime.UtcNow + _pausedRemaining;
            SetState(State.Running);
            _tick.Start();
            Update();
        }
    }

    /// <summary>После звонка: «ещё N минут».</summary>
    public void Snooze(int minutes) => Start(TimeSpan.FromMinutes(minutes));

    public void Cancel()
    {
        StopTimers();
        SetState(State.Idle);
        IsActive = false;
    }

    public override void Stop()
    {
        base.Stop();
        StopTimers();
        Loc.Changed -= OnLanguageChanged;
    }

    public override bool HandleMouseWheel(int delta)
    {
        if (_state != State.Setting || Presentation == Presentation.Hidden)
            return false;

        Adjust(delta > 0 ? 1 : -1);
        return true;
    }

    private void OnMenuClick()
    {
        if (_state is State.Running or State.Paused or State.Ringing)
            RequestExpand();
        else
            BeginSetting();
    }

    private TimeSpan Remaining() => _state switch
    {
        State.Running => _endsAt - DateTime.UtcNow,
        State.Paused => _pausedRemaining,
        _ => TimeSpan.Zero
    };

    private void Update()
    {
        if (_state is not (State.Running or State.Paused))
            return;

        var remaining = Remaining();
        if (_state == State.Running && remaining <= TimeSpan.Zero)
        {
            Finish();
            return;
        }

        TimeText = TimeFormat.Countdown(remaining);
        Progress = Math.Clamp(remaining.TotalSeconds / Math.Max(1, _total.TotalSeconds), 0, 1);
    }

    private void Finish()
    {
        _tick.Stop();
        TimeText = "00:00";
        Progress = 0;
        _ringStarted = DateTime.UtcNow;
        SetState(State.Ringing);
        RingOnce();
        _ring.Start();
    }

    private void RingOnce()
    {
        if (DateTime.UtcNow - _ringStarted > RingLimit)
        {
            Cancel(); // никто не отреагировал две минуты
            return;
        }

        try
        {
            SystemSounds.Exclamation.Play();
        }
        catch
        {
            // нет звукового устройства: не страшно
        }
    }

    private void StopTimers()
    {
        _tick.Stop();
        _ring.Stop();
    }

    private void SetState(State state)
    {
        var wasPreferring = PrefersExpanded;
        var oldSize = ExpandedSize;
        _state = state;

        RefreshStatus();

        OnPropertyChanged(nameof(DigitsOpacity));
        OnPropertyChanged(nameof(IsSetting));
        OnPropertyChanged(nameof(IsNotSetting));
        OnPropertyChanged(nameof(IsRunningOrPaused));
        OnPropertyChanged(nameof(IsRinging));
        OnPropertyChanged(nameof(PlayPauseIcon));

        RequestReevaluate();   // приоритет зависит от состояния
        if (wasPreferring != PrefersExpanded || state == State.Ringing || oldSize != ExpandedSize)
            InvalidateLayout(); // окно заново решит, раскрывать ли остров и какого он размера
    }

    private void RefreshStatus() => StatusText = _state switch
    {
        State.Setting => Loc.T("timer.set"),
        State.Paused => Loc.T("timer.paused"),
        State.Ringing => Loc.T("timer.timesUp"),
        State.Running => Loc.T("timer.title") + " · " + Describe(_total),
        _ => Loc.T("timer.title")
    };

    private void OnLanguageChanged()
    {
        RefreshStatus();
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(SnoozeLabel));
        OnPropertyChanged(nameof(UnitMinLabel));
        OnPropertyChanged(nameof(UnitSecLabel));
    }

    private static string Describe(TimeSpan time) =>
        time.TotalSeconds >= 60
            ? Loc.T("timer.minutes", (int)Math.Round(time.TotalMinutes))
            : Loc.T("timer.seconds", (int)time.TotalSeconds);
}
