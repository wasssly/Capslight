using Capslight.Core;

namespace Capslight.Activities.Countdown;

public enum CountdownState
{
    Running,
    Paused,
    Ringing
}

/// <summary>
/// Один таймер из списка: имя, длительность, состояние и остаток. Вся арифметика времени здесь и принимает «сейчас»
/// параметром, поэтому её можно проверять без часов и без интерфейса. Владелец (CountdownActivity) вызывает Tick.
/// </summary>
public sealed class CountdownItem : ObservableObject
{
    private string? _name;
    private CountdownState _state = CountdownState.Running;
    private string _timeText = "00:00";
    private double _progress = 1;
    private string _subtitle = string.Empty;
    private string _title = string.Empty;

    public CountdownItem(int id, TimeSpan duration, string? name, DateTime now)
    {
        Id = id;
        _name = Clean(name);
        Total = OriginalTotal = duration;
        EndsAt = now + duration;
        Refresh(now);
    }

    public int Id { get; }

    /// <summary>Длительность, от которой считается кольцо: растёт при «+1 мин», сбрасывается при «+5 мин» после звонка.</summary>
    public TimeSpan Total { get; private set; }

    /// <summary>Исходная длительность: по ней работает «Ещё раз».</summary>
    public TimeSpan OriginalTotal { get; }

    public DateTime EndsAt { get; private set; }
    public TimeSpan PausedRemaining { get; private set; }
    public DateTime RingStarted { get; private set; }

    public string? Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, Clean(value)))
                OnPropertyChanged(nameof(HasName));
        }
    }

    public bool HasName => _name != null;

    public CountdownState State
    {
        get => _state;
        private set
        {
            if (!SetField(ref _state, value))
                return;

            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsPaused));
            OnPropertyChanged(nameof(IsRinging));
            OnPropertyChanged(nameof(IsRunningOrPaused));
            OnPropertyChanged(nameof(PlayPauseIcon));
            OnPropertyChanged(nameof(DigitsOpacity));
        }
    }

    public bool IsRunning => _state == CountdownState.Running;
    public bool IsPaused => _state == CountdownState.Paused;
    public bool IsRinging => _state == CountdownState.Ringing;
    public bool IsRunningOrPaused => _state != CountdownState.Ringing;
    public string PlayPauseIcon => _state == CountdownState.Paused ? "Play" : "Pause";

    /// <summary>На паузе цифры тускнеют.</summary>
    public double DigitsOpacity => _state == CountdownState.Paused ? 0.5 : 1;

    public string TimeText
    {
        get => _timeText;
        private set => SetField(ref _timeText, value);
    }

    /// <summary>Оставшаяся доля 0..1 для кольца.</summary>
    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    /// <summary>Первая строка карточки: название или длительность («25 мин»). Текст задаёт владелец (он знает язык).</summary>
    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    /// <summary>Вторая строка карточки: «до 14:32», «Пауза» или «Время вышло». Текст задаёт владелец (он знает язык).</summary>
    public string Subtitle
    {
        get => _subtitle;
        set => SetField(ref _subtitle, value);
    }

    public TimeSpan Remaining(DateTime now) => _state switch
    {
        CountdownState.Running => Max0(EndsAt - now),
        CountdownState.Paused => Max0(PausedRemaining),
        _ => TimeSpan.Zero
    };

    /// <summary>Обновляет цифры и кольцо. true, когда таймер только что дошёл до нуля и начал звонить.</summary>
    public bool Tick(DateTime now)
    {
        if (_state != CountdownState.Running)
            return false;

        if (EndsAt - now <= TimeSpan.Zero)
        {
            RingStarted = now;
            State = CountdownState.Ringing;
            Refresh(now);
            return true;
        }

        Refresh(now);
        return false;
    }

    public void Pause(DateTime now)
    {
        if (_state != CountdownState.Running)
            return;

        PausedRemaining = Remaining(now);
        State = CountdownState.Paused;
        Refresh(now);
    }

    public void Resume(DateTime now)
    {
        if (_state != CountdownState.Paused)
            return;

        EndsAt = now + PausedRemaining;
        State = CountdownState.Running;
        Refresh(now);
    }

    /// <summary>«+1 мин» на ходу или на паузе: и остаток, и «полный круг» растут, поэтому кольцо не прыгает.</summary>
    public void AddTime(TimeSpan extra, DateTime now)
    {
        if (_state == CountdownState.Ringing)
            return;

        if (_state == CountdownState.Running)
            EndsAt += extra;
        else
            PausedRemaining += extra;

        Total += extra;
        Refresh(now);
    }

    /// <summary>Запустить заново на duration. «Ещё N минут» после звонка и «Ещё раз» это оно же.</summary>
    public void Restart(TimeSpan duration, DateTime now)
    {
        Total = duration;
        EndsAt = now + duration;
        State = CountdownState.Running;
        Refresh(now);
    }

    public void Again(DateTime now) => Restart(OriginalTotal, now);

    private void Refresh(DateTime now)
    {
        var remaining = Remaining(now);
        TimeText = TimeFormat.Countdown(remaining);
        Progress = Math.Clamp(remaining.TotalSeconds / Math.Max(1, Total.TotalSeconds), 0, 1);
    }

    private static TimeSpan Max0(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
