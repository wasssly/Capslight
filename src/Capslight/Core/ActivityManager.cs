namespace Capslight.Core;

/// <summary>Выбирает, что показывать в острове, а что выносить в «пузырь».</summary>
public sealed class ActivityManager
{
    private readonly List<IslandActivity> _activities = new();

    public IReadOnlyList<IslandActivity> Activities => _activities;

    /// <summary>Главное занятие: показано в самом острове.</summary>
    public IslandActivity? Primary { get; private set; }

    /// <summary>Второе по важности занятие с пузырём: показано маленьким кругом рядом.</summary>
    public IslandActivity? Secondary { get; private set; }

    private IslandActivity? _pinned;

    /// <summary>
    /// Занятие, которое пользователь открыл кликом по его пузырю: остаётся главным, пока его не «открепят».
    /// </summary>
    public IslandActivity? Pinned
    {
        get => _pinned;
        set
        {
            if (ReferenceEquals(_pinned, value))
                return;

            _pinned = value;
            Reevaluate();
        }
    }

    /// <summary>Сменилось главное занятие или пузырь (UI-поток).</summary>
    public event Action? StateChanged;

    /// <summary>Занятие на экране то же, но его размер или содержимое изменились.</summary>
    public event Action? LayoutInvalidated;

    /// <summary>Какое-то занятие просит раскрыть его.</summary>
    public event Action<IslandActivity>? ExpandRequested;

    /// <summary>Модуль выключили: окну пора убрать его виды.</summary>
    public event Action<IslandActivity>? ActivityRemoved;

    public T? Find<T>() where T : IslandActivity => _activities.OfType<T>().FirstOrDefault();

    public void Register(IslandActivity activity)
    {
        _activities.Add(activity);
        activity.ActiveChanged += Reevaluate;
        activity.ExpandRequested += () =>
        {
            if (_activities.Contains(activity))
                ExpandRequested?.Invoke(activity);
        };
        activity.ShowRequested += type =>
        {
            var target = _activities.FirstOrDefault(other => other.GetType() == type);
            if (target != null)
                ExpandRequested?.Invoke(target);
        };
        activity.LayoutChanged += () =>
        {
            if (ReferenceEquals(Primary, activity) || ReferenceEquals(Secondary, activity))
                LayoutInvalidated?.Invoke();
        };
    }

    /// <summary>Убирает модуль (его уже остановили). Если он был на экране, остров переключится на другой.</summary>
    public void Unregister(IslandActivity activity)
    {
        if (!_activities.Remove(activity))
            return;

        if (ReferenceEquals(_pinned, activity))
            _pinned = null;

        ActivityRemoved?.Invoke(activity);
        Reevaluate();
    }

    public async Task StartAllAsync()
    {
        foreach (var activity in _activities)
        {
            try
            {
                await activity.StartAsync();
            }
            catch (Exception ex)
            {
                Log.Write(ex, $"Start activity '{activity.Id}'");
            }
        }

        Reevaluate();
    }

    public void StopAll()
    {
        foreach (var activity in _activities)
        {
            try
            {
                activity.Stop();
            }
            catch (Exception ex)
            {
                Log.Write(ex, $"Stop activity '{activity.Id}'");
            }
        }
    }

    /// <summary>Пересчитать, что главное, а что в пузыре (после включения или выключения модуля).</summary>
    public void Reevaluate()
    {
        var active = _activities
            .Where(a => a.IsActive)
            .OrderByDescending(a => a.Priority)
            .ToList();

        if (_pinned != null && !_pinned.IsActive)
            _pinned = null; // закреплённое занятие закончилось

        foreach (var activity in _activities)
            activity.OnActiveSetChanged(active);

        var primary = _pinned ?? active.FirstOrDefault();
        var secondary = active.FirstOrDefault(a => !ReferenceEquals(a, primary) && a.BubbleView != null);

        if (ReferenceEquals(primary, Primary) && ReferenceEquals(secondary, Secondary))
            return;

        Primary = primary;
        Secondary = secondary;
        StateChanged?.Invoke();
    }
}
