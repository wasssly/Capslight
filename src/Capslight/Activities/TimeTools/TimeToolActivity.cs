using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Activities.TimeTools;

public enum TimeToolState
{
    Idle,
    Running,
    Paused
}

/// <summary>
/// Общая основа секундомера и помодоро: три вида (свёрнутый, раскрытый, пузырь) одни на двоих,
/// различаются только цвет, подпись и то, как считается время. Пока модуль идёт или стоит на паузе,
/// он «активен» и ниже музыки уходит в пузырь рядом с островом, как обычный таймер.
/// </summary>
public abstract class TimeToolActivity : IslandActivity
{
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private TimeToolState _state = TimeToolState.Idle;
    private string _timeText = "0:00";
    private string _bubbleText = "0:00";
    private string _statusText = string.Empty;
    private double _progress;
    private Brush _accent;
    private Brush _accentSoft;

    protected TimeToolActivity(Action<Toast>? postToast, Brush accent, Brush accentSoft)
    {
        PostToast = postToast;
        _accent = accent;
        _accentSoft = accentSoft;

        CompactView = new TimeToolCompactView { DataContext = this };
        ExpandedView = new TimeToolExpandedView { DataContext = this };
        BubbleView = new TimeToolBubbleView { DataContext = this };

        _tick.Tick += (_, _) => OnTick();
        Loc.Changed += OnLanguageChanged;
    }

    protected Action<Toast>? PostToast { get; }

    public override Size CompactSize => new(132, 34);
    public override Size ExpandedSize => new(CanSkip ? 400 : 360, 96);
    public override Size BubbleSize => new(78, 34);

    public override FrameworkElement CompactView { get; }
    public override FrameworkElement? ExpandedView { get; }
    public override FrameworkElement? BubbleView { get; }

    public TimeToolState State
    {
        get => _state;
        protected set
        {
            if (!SetField(ref _state, value))
                return;

            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(PlayPauseIcon));
            OnPropertyChanged(nameof(DigitsOpacity));
        }
    }

    public bool IsRunning => _state == TimeToolState.Running;
    public string PlayPauseIcon => _state == TimeToolState.Running ? "Pause" : "Play";

    /// <summary>На паузе цифры приглушены.</summary>
    public double DigitsOpacity => _state == TimeToolState.Paused ? 0.5 : 1;

    /// <summary>Кольцо показывает остаток времени и «съедается» (помодоро), а не заполняется (секундомер).</summary>
    public virtual bool RingDrains => false;

    /// <summary>Есть кнопка «пропустить фазу» (только у помодоро).</summary>
    public virtual bool CanSkip => false;

    public string TimeText
    {
        get => _timeText;
        protected set => SetField(ref _timeText, value);
    }

    /// <summary>Короткая запись для пузыря: у секундомера после часа это «1:02».</summary>
    public string BubbleText
    {
        get => _bubbleText;
        protected set => SetField(ref _bubbleText, value);
    }

    public string StatusText
    {
        get => _statusText;
        protected set => SetField(ref _statusText, value);
    }

    public double Progress
    {
        get => _progress;
        protected set => SetField(ref _progress, value);
    }

    public Brush Accent
    {
        get => _accent;
        protected set => SetField(ref _accent, value);
    }

    public Brush AccentSoft
    {
        get => _accentSoft;
        protected set => SetField(ref _accentSoft, value);
    }

    public void Begin()
    {
        OnBegin();
        State = TimeToolState.Running;
        _tick.Start();
        IsActive = true;
        Refresh();
    }

    public void TogglePause()
    {
        if (State == TimeToolState.Running)
        {
            OnPause();
            State = TimeToolState.Paused;
        }
        else if (State == TimeToolState.Paused)
        {
            OnResume();
            State = TimeToolState.Running;
        }

        Refresh();
    }

    public void Reset()
    {
        _tick.Stop();
        OnReset();
        State = TimeToolState.Idle;
        IsActive = false;
    }

    public virtual void Skip() { }

    protected void OnMenuClick()
    {
        if (State == TimeToolState.Idle)
            Begin();
        else
            RequestExpand();
    }

    protected abstract void OnBegin();
    protected abstract void OnPause();
    protected abstract void OnResume();
    protected abstract void OnReset();

    /// <summary>Раз в 200 мс, пока идёт или стоит на паузе.</summary>
    protected abstract void OnTick();

    /// <summary>Пересчитать TimeText, BubbleText, StatusText и Progress.</summary>
    protected abstract void Refresh();

    protected void RunTicks(bool run)
    {
        if (run)
            _tick.Start();
        else
            _tick.Stop();
    }

    private void OnLanguageChanged()
    {
        if (State != TimeToolState.Idle)
            Refresh();
    }

    public override void Stop()
    {
        base.Stop();
        _tick.Stop();
        Loc.Changed -= OnLanguageChanged;
    }

    protected static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    protected static string Clock(TimeSpan time)
    {
        var total = (int)time.TotalSeconds;
        return total >= 3600
            ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}"
            : $"{total / 60}:{total % 60:00}";
    }
}
