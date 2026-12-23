using System.Windows;
using System.Windows.Threading;

namespace Capslight.Core;

/// <summary>Как занятие показано прямо сейчас.</summary>
public enum Presentation
{
    Hidden,
    Bubble,
    Compact,
    Expanded
}

/// <summary>
/// Одно «занятие» острова. Остров показывает активное с наибольшим приоритетом, а следующее
/// за ним (если есть BubbleView) выносит в «пузырь». IsActive менять только в UI-потоке.
/// </summary>
public abstract class IslandActivity : ObservableObject
{
    private bool _isActive;
    private Presentation _presentation = Presentation.Hidden;
    private DispatcherTimer? _pulseTimer;

    public abstract string Id { get; }

    /// <summary>Чем больше, тем важнее: уведомления 50, громкость 40, таймер 30, музыка 0, главная -100.</summary>
    public virtual int Priority => 0;

    public bool IsActive
    {
        get => _isActive;
        protected set
        {
            if (SetField(ref _isActive, value))
                ActiveChanged?.Invoke();
        }
    }

    /// <summary>Как занятие показано сейчас; выставляет окно, модуль реагирует в OnPresentationChanged.</summary>
    public Presentation Presentation
    {
        get => _presentation;
        internal set
        {
            if (_presentation == value)
                return;

            _presentation = value;
            OnPresentationChanged();
        }
    }

    public event Action? ActiveChanged;

    /// <summary>Размер или содержимое вида изменились, пока занятие уже на экране.</summary>
    public event Action? LayoutChanged;

    /// <summary>Модуль просит раскрыть его (например, строка «Таймер» в меню, когда таймер уже идёт).</summary>
    public event Action? ExpandRequested;

    /// <summary>Размер острова в свёрнутом виде (в DIP).</summary>
    public abstract Size CompactSize { get; }

    public virtual Size ExpandedSize => CompactSize;

    public abstract FrameworkElement CompactView { get; }

    /// <summary>null, если раскрытого вида нет (клик по острову ничего не делает).</summary>
    public virtual FrameworkElement? ExpandedView => null;

    /// <summary>Раскрывать остров сразу, как только занятие стало главным (например, выбор минут таймера).</summary>
    public virtual bool PrefersExpanded => false;

    /// <summary>Маленький круглый «пузырь» рядом с островом, когда занятие не главное.</summary>
    public virtual FrameworkElement? BubbleView => null;

    public virtual Size BubbleSize => new(78, 34);

    /// <summary>Строки, которые модуль добавляет в меню острова (правый клик).</summary>
    public virtual IEnumerable<MenuRow> MenuRows => Enumerable.Empty<MenuRow>();

    /// <summary>Клик по свёрнутому острову без раскрытого вида; true, если модуль его обработал.</summary>
    public virtual bool HandleClick() => false;

    /// <summary>Колесо мыши над островом. true, если модуль обработал событие.</summary>
    public virtual bool HandleMouseWheel(int delta) => false;

    /// <summary>Горизонтальный свайп по острову: -1 влево, 1 вправо. true, если модуль обработал жест.</summary>
    public virtual bool HandleSwipe(int direction) => false;

    public virtual Task StartAsync() => Task.CompletedTask;

    public virtual void Stop() => _pulseTimer?.Stop();

    /// <summary>
    /// Не сворачивать остров сам, когда курсор ушёл: идёт звонок или человек набирает время. По умолчанию совпадает
    /// с <see cref="PrefersExpanded"/>, но модуль может требовать раскрытия, не удерживая остров открытым.
    /// </summary>
    public virtual bool KeepsIslandOpen => PrefersExpanded;

    protected virtual void OnPresentationChanged() { }

    /// <summary>
    /// Менеджер пересчитал, какие занятия сейчас активны. Нужно тем, кто подстраивается под соседей
    /// (главная показывает кнопку «Музыка», только пока музыка есть). Вызывается в потоке интерфейса.
    /// </summary>
    public virtual void OnActiveSetChanged(IReadOnlyList<IslandActivity> active) { }

    protected void InvalidateLayout() => LayoutChanged?.Invoke();

    protected void RequestExpand() => ExpandRequested?.Invoke();

    /// <summary>Просит остров показать другое занятие (например, музыка просит главную). Раскрывает его закреплённым.</summary>
    public event Action<Type>? ShowRequested;

    protected void RequestShow<T>() where T : IslandActivity => ShowRequested?.Invoke(typeof(T));

    /// <summary>Приоритет изменился без смены <see cref="IsActive"/>: просим менеджер пересчитать порядок.</summary>
    protected void RequestReevaluate() => ActiveChanged?.Invoke();

    /// <summary>Скрыть занятие, показанное через <see cref="Pulse"/>, не дожидаясь конца показа.</summary>
    protected void EndPulse()
    {
        _pulseTimer?.Stop();
        IsActive = false;
    }

    /// <summary>Показать занятие на время и само скрыть. Повторный вызов продлевает показ.</summary>
    protected void Pulse(TimeSpan duration)
    {
        if (_pulseTimer == null)
        {
            _pulseTimer = new DispatcherTimer();
            _pulseTimer.Tick += (_, _) =>
            {
                _pulseTimer!.Stop();
                IsActive = false;
            };
        }

        _pulseTimer.Stop();
        _pulseTimer.Interval = duration;
        IsActive = true;
        _pulseTimer.Start();
    }
}
