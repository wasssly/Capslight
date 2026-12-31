using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Countdown;

/// <summary>
/// Таймеры. Можно запустить несколько одновременно, у каждого есть название. Выбор времени: минуты и секунды
/// двумя колонками (колесо, «+» и «−»), свои пресеты и готовые названия. Идущий таймер можно поставить на паузу,
/// прибавить минуту или убрать; после звонка есть «+5 мин», «Ещё раз» и «Закрыть».
/// В компактном виде остров показывает главный таймер (звонящий, иначе ближайший к концу) и число остальных.
/// Пока играет музыка, идущие таймеры отделяются в «пузырь» рядом с островом.
/// </summary>
public sealed class CountdownActivity : IslandActivity
{
    private const int MinSeconds = 5;
    private const int MaxSeconds = 99 * 60 + 59;
    private const int SecondStep = 5;
    private const int MaxTimers = 8;
    private const int MaxPresets = 8;
    private const int MaxVisibleRows = 4;
    private const double RowHeight = 64;
    private static readonly TimeSpan RingInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RingLimit = TimeSpan.FromMinutes(2);

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _ring = new() { Interval = RingInterval };

    private bool _composing;
    private bool _composerSeen;
    private bool _wheelSeconds;
    private int _setupSeconds = 25 * 60;
    private string? _setupName;
    private int _nextId = 1;

    private bool _typing;
    private string _typed = string.Empty;
    private int _beforeTyping;

    private bool _lastPrefersExpanded;
    private Size _lastExpandedSize;

    private string _timeText = "25:00";
    private string _bubbleText = "25:00";
    private double _progress = 1;
    private double _digitsOpacity = 1;
    private string _countBadge = string.Empty;
    private bool _hasMultiple;

    public CountdownActivity(AppSettings settings)
    {
        _settings = settings;

        _tick.Tick += (_, _) => Update();
        _ring.Tick += (_, _) => RingTick();
        Timers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTimers));
        Loc.Changed += OnLanguageChanged;
    }

    public override string Id => "countdown";

    /// <summary>Идущие таймеры ниже музыки (она главная, таймер в пузыре); выбор времени и звонок важнее всего.</summary>
    public override int Priority => _composing || AnyRinging ? 60 : -5;

    public override bool PrefersExpanded => _composing || AnyRinging;

    // Набор времени сам остров не держит: ушёл курсор, остров свернулся и набор отменился.
    // Исключение: идёт ввод цифр с клавиатуры, и звонок, который нельзя пропустить.
    public override bool KeepsIslandOpen => AnyRinging || (_composing && IsTyping);

    protected override void OnPresentationChanged()
    {
        if (!_composing)
            return;

        if (Presentation == Presentation.Expanded)
        {
            _composerSeen = true;
            return;
        }

        // Выбор времени показывали, а остров свернули или его занял другой модуль: отменяем набор,
        // чтобы он не висел свёрнутым в компактном виде.
        if (_composerSeen && !IsTyping)
            Application.Current.Dispatcher.BeginInvoke(new Action(CancelSetting));
    }

    public override Size CompactSize => new(132, 34);

    public override Size ExpandedSize => _composing ? new Size(400, ComposerHeight()) : new Size(400, ListHeight());

    public override Size BubbleSize => new(78, 34);

    private CountdownCompactView? _compact;
    private CountdownExpandedView? _expanded;
    private CountdownBubbleView? _bubble;
    public override bool CanExpand => true;
    public override FrameworkElement CompactView => _compact ??= new CountdownCompactView { DataContext = this };
    public override FrameworkElement ExpandedView => _expanded ??= new CountdownExpandedView { DataContext = this };
    public override FrameworkElement BubbleView => _bubble ??= new CountdownBubbleView { DataContext = this };

    public override IEnumerable<MenuRow> MenuRows => new[]
    {
        new MenuRow(Loc.T("timer.title"), MenuValue, OnMenuClick)
    };

    // ---- Список таймеров -------------------------------------------------------------------------------------

    public ObservableCollection<CountdownItem> Timers { get; } = new();

    public bool HasTimers => Timers.Count > 0;

    private bool AnyRinging => Timers.Any(timer => timer.IsRinging);

    // ---- Главный таймер для компактного вида и пузыря ------------------------------------------------------

    public string TimeText
    {
        get => _timeText;
        private set => SetField(ref _timeText, value);
    }

    /// <summary>Время для узкого пузыря: после часа без секунд («1:39»), чтобы поместилось рядом с кольцом.</summary>
    public string BubbleText
    {
        get => _bubbleText;
        private set => SetField(ref _bubbleText, value);
    }

    /// <summary>Оставшаяся доля времени 0..1 (для кольца).</summary>
    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    /// <summary>На паузе цифры тускнеют.</summary>
    public double DigitsOpacity
    {
        get => _digitsOpacity;
        private set => SetField(ref _digitsOpacity, value);
    }

    /// <summary>Число таймеров, когда их больше одного (значок на кольце).</summary>
    public string CountBadge
    {
        get => _countBadge;
        private set => SetField(ref _countBadge, value);
    }

    public bool HasMultiple
    {
        get => _hasMultiple;
        private set => SetField(ref _hasMultiple, value);
    }

    // ---- Окно выбора времени -------------------------------------------------------------------------------

    public bool IsSetting => _composing;
    public bool IsListing => !_composing;

    public string SetupMinutesText => (_setupSeconds / 60).ToString("00", CultureInfo.InvariantCulture);
    public string SetupSecondsText => (_setupSeconds % 60).ToString("00", CultureInfo.InvariantCulture);

    /// <summary>Название нового таймера (то, что набрано в поле; пробелы по краям срезаются при запуске).</summary>
    public string? SetupName
    {
        get => _setupName;
        set
        {
            if (SetField(ref _setupName, value))
                OnPropertyChanged(nameof(NameIsEmpty));
        }
    }

    public bool NameIsEmpty => string.IsNullOrEmpty(_setupName);

    public IReadOnlyList<TimerPreset> Presets => _settings.TimerPresets ??= TimerPreset.Defaults();

    public string[] NameSuggestions => Loc.T("timer.suggest").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string StartLabel => Loc.T("timer.start");
    public string SnoozeLabel => Loc.T("timer.snooze");
    public string AddMinuteLabel => Loc.T("timer.addMinute");
    public string AgainLabel => Loc.T("timer.again");
    public string NamePlaceholder => Loc.T("timer.name");
    public string NewTimerLabel => Loc.T("timer.new");
    public string TimersLabel => Loc.T("timer.timers");
    public string SavePresetLabel => Loc.T("timer.savePreset") + ". " + Loc.T("timer.presetHint");
    public string BackLabel => Loc.T(HasTimers ? "timer.back" : "timer.close");
    public string PauseLabel => Loc.T("timer.pause");
    public string RemoveLabel => Loc.T("timer.remove");

    /// <summary>Свои пресеты изменились: окно выбора времени перерисовывает плашки.</summary>
    public event Action? PresetsChanged;

    /// <summary>Открыть выбор времени. Колесо мыши над островом меняет минуты или секунды (где курсор).</summary>
    public void BeginSetting(int? minutes = null)
    {
        if (minutes is int value)
            _setupSeconds = Math.Clamp(value * 60, MinSeconds, MaxSeconds);

        _setupName = null;
        _composing = true;
        _composerSeen = false;
        IsTyping = false;
        OnPropertyChanged(nameof(SetupName));
        OnPropertyChanged(nameof(NameIsEmpty));
        NotifySetup();
        PresetsChanged?.Invoke();
        RefreshState();
    }

    /// <summary>Вернуться к списку, не запуская таймер (или закрыть остров, если таймеров нет).</summary>
    public void CancelSetting()
    {
        IsTyping = false;
        _composing = false;
        RefreshState();
    }

    /// <summary>Колонка под курсором: колесо крутит либо минуты, либо секунды.</summary>
    public void SetWheelTarget(bool seconds) => _wheelSeconds = seconds;

    public void AdjustMinutes(int delta) => SetSetup(_setupSeconds + delta * 60);

    public void AdjustSeconds(int delta)
    {
        // Секунды идут шагом 5 и переносятся в минуты: 55 + 5 даёт следующую минуту, 0 − 5 прошлую.
        SetSetup(_setupSeconds + delta * SecondStep);
    }

    public void SetSetup(int totalSeconds)
    {
        _typed = string.Empty; // колесо или кнопки начинают набор цифр заново
        _setupSeconds = Math.Clamp(totalSeconds, MinSeconds, MaxSeconds);
        NotifySetup();
    }

    public void UsePreset(TimerPreset preset)
    {
        _setupSeconds = Math.Clamp(preset.Seconds, MinSeconds, MaxSeconds);
        if (!string.IsNullOrWhiteSpace(preset.Name))
            SetupName = preset.Name;

        NotifySetup();
    }

    /// <summary>Готовое название: повторное нажатие снимает его.</summary>
    public void PickSuggestion(string name) =>
        SetupName = string.Equals(_setupName, name, StringComparison.OrdinalIgnoreCase) ? null : name;

    public int SetupSeconds => _setupSeconds;

    public void SaveAsPreset()
    {
        var name = Clean(_setupName);
        var list = _settings.TimerPresets ??= TimerPreset.Defaults();
        if (list.Any(p => p.Seconds == _setupSeconds && string.Equals(Clean(p.Name), name, StringComparison.OrdinalIgnoreCase)))
            return;

        list.Add(new TimerPreset { Name = name, Seconds = _setupSeconds });
        while (list.Count > MaxPresets)
            list.RemoveAt(0);

        PersistPresets();
    }

    public void RemovePreset(TimerPreset preset)
    {
        if ((_settings.TimerPresets ??= TimerPreset.Defaults()).Remove(preset))
            PersistPresets();
    }

    public void StartFromSetting()
    {
        IsTyping = false;
        Start(TimeSpan.FromSeconds(Math.Max(MinSeconds, _setupSeconds)), Clean(_setupName));
        _setupName = null;
        OnPropertyChanged(nameof(SetupName));
        OnPropertyChanged(nameof(NameIsEmpty));
    }

    // ---- Ввод времени цифрами ----------------------------------------------------------------------------

    /// <summary>Идёт набор времени с клавиатуры: цифры подсвечены, внизу подсказка.</summary>
    public bool IsTyping
    {
        get => _typing;
        private set
        {
            if (SetField(ref _typing, value))
                OnPropertyChanged(nameof(TypeHint));
        }
    }

    public string TypeHint => Loc.T(_settings.TimerEntryFromLeft ? "timer.typeHintLeft" : "timer.typeHint");

    /// <summary>Начать набор. По умолчанию цифры вводятся справа налево, как на микроволновке (2, 5, 0, 0 дают 25:00); способ выбирается в настройках.</summary>
    public void BeginTyping()
    {
        if (_typing)
            return;

        _beforeTyping = _setupSeconds;
        _typed = string.Empty;
        IsTyping = true;
        ShowTyped();
    }

    public void TypeDigit(char digit)
    {
        if (!_typing || digit < '0' || digit > '9' || _typed.Length >= 4)
            return;

        _typed += digit;
        ShowTyped();
    }

    public void Backspace()
    {
        if (!_typing || _typed.Length == 0)
            return;

        _typed = _typed[..^1];
        ShowTyped();
    }

    /// <summary>Закончить набор. keep = false возвращает прежнее время (Esc); пустой набор тоже ничего не меняет.</summary>
    public void EndTyping(bool keep)
    {
        if (!_typing)
            return;

        IsTyping = false;
        SetSetup(keep && _typed.Length > 0 ? _setupSeconds : _beforeTyping);
    }

    // Способ набора выбирается в настройках (TimerEntry): справа налево «130» это 01:30, слева направо «130» это 13:00.
    private void ShowTyped()
    {
        _setupSeconds = Math.Clamp(TimerEntry.ToSeconds(_typed, _settings.TimerEntryFromLeft), 0, MaxSeconds);
        NotifySetup();
    }

    /// <summary>Подпись плашки пресета: без названия «25» (минуты), с названием «Чай 4:00».</summary>
    public static string PresetLabel(TimerPreset preset)
    {
        var text = preset.Seconds % 60 == 0 && string.IsNullOrWhiteSpace(preset.Name)
            ? (preset.Seconds / 60).ToString(CultureInfo.InvariantCulture)
            : TimeFormat.Countdown(TimeSpan.FromSeconds(preset.Seconds));

        return string.IsNullOrWhiteSpace(preset.Name) ? text : preset.Name.Trim() + " " + text;
    }

    /// <summary>
    /// Сколько строк займут плашки пресетов. Размер острова считается заранее, поэтому ширину плашки оцениваем с запасом
    /// (лишняя пустая строка лучше, чем обрезанная).
    /// </summary>
    public int PresetRows()
    {
        const double available = 360, gap = 4;
        double used = 0;
        var rows = 1;
        foreach (var preset in Presets)
        {
            var width = 26 + 7.2 * PresetLabel(preset).Length;
            if (used > 0 && used + width > available)
            {
                rows++;
                used = 0;
            }

            used += width + gap;
        }

        return Math.Min(rows, 3);
    }

    public override bool HandleMouseWheel(int delta)
    {
        if (!_composing || Presentation == Presentation.Hidden)
            return false;

        if (_wheelSeconds)
            AdjustSeconds(delta > 0 ? 1 : -1);
        else
            AdjustMinutes(delta > 0 ? 1 : -1);

        return true;
    }

    // ---- Действия над таймерами ----------------------------------------------------------------------------

    /// <summary>Запустить новый таймер. Их может идти несколько; при переполнении уходит самый старый.</summary>
    public void Start(TimeSpan duration, string? name = null)
    {
        while (Timers.Count >= MaxTimers)
            Timers.RemoveAt(0);

        var now = Elapsed;
        var item = new CountdownItem(_nextId++, duration, Clean(name), now);
        Describe(item, now);
        Timers.Add(item);

        _composing = false;
        _tick.Start();
        RefreshPrimary();
        RefreshState();
    }

    public void TogglePause(CountdownItem item)
    {
        var now = Elapsed;
        if (item.IsRunning)
            item.Pause(now);
        else if (item.IsPaused)
            item.Resume(now);

        Describe(item, now);
        EnsureTick();
        RefreshPrimary();
    }

    public void AddMinute(CountdownItem item)
    {
        var now = Elapsed;
        item.AddTime(TimeSpan.FromMinutes(1), now);
        Describe(item, now);
        RefreshPrimary();
    }

    /// <summary>После звонка: «ещё N минут».</summary>
    public void Snooze(CountdownItem item, int minutes) => Restart(item, TimeSpan.FromMinutes(minutes));

    /// <summary>После звонка: тот же таймер с прежней длительностью.</summary>
    public void Again(CountdownItem item) => Restart(item, item.OriginalTotal);

    /// <summary>Убрать все таймеры и закрыть выбор времени (демо-режим, сброс).</summary>
    public void Cancel()
    {
        Timers.Clear();
        _composing = false;
        _tick.Stop();
        _ring.Stop();
        RefreshPrimary();
        RefreshState();
    }

    public void Remove(CountdownItem item)
    {
        Timers.Remove(item);
        if (Timers.Count == 0)
        {
            _tick.Stop();
            _ring.Stop();
        }

        RefreshPrimary();
        RefreshState();
    }

    public override void Stop()
    {
        base.Stop();
        _tick.Stop();
        _ring.Stop();
        Loc.Changed -= OnLanguageChanged;
    }

    // ---- Внутреннее ---------------------------------------------------------------------------------------

    private void Restart(CountdownItem item, TimeSpan duration)
    {
        var now = Elapsed;
        item.Restart(duration, now);
        Describe(item, now);
        EnsureTick();

        if (!AnyRinging)
            _ring.Stop();

        RefreshPrimary();
        RefreshState();
    }

    private void Update()
    {
        var now = Elapsed;
        var finished = false;

        foreach (var item in Timers.ToList())
        {
            if (item.Tick(now))
                finished = true;

            // Звонит уже две минуты, а никто не отреагировал: убираем.
            if (item.IsRinging && now - item.RingStarted > RingLimit)
            {
                Timers.Remove(item);
                continue;
            }

            Describe(item, now);
        }

        if (!Timers.Any(item => item.IsRunning))
            _tick.Stop();

        RefreshPrimary();

        if (finished)
            OnFinished();
        else if (Timers.Count == 0)
            RefreshState();
    }

    private void OnFinished()
    {
        TimerSound.Play(TimerSound.Kind.Finish);
        _ring.Start();
        RefreshState();
        InvalidateLayout(); // остров раскрывается, чтобы показать звонящий таймер
    }

    private void RingTick()
    {
        if (!AnyRinging)
        {
            _ring.Stop();
            return;
        }

        TimerSound.Play(TimerSound.Kind.Finish);
    }

    private void EnsureTick()
    {
        if (Timers.Any(item => item.IsRunning) && !_tick.IsEnabled)
            _tick.Start();
    }

    // Главный таймер: звонящий, иначе ближайший к концу идущий, иначе первый на паузе.
    private CountdownItem? Primary()
    {
        var now = Elapsed;
        return Timers.FirstOrDefault(item => item.IsRinging)
               ?? Timers.Where(item => item.IsRunning).OrderBy(item => item.Remaining(now)).FirstOrDefault()
               ?? Timers.FirstOrDefault();
    }

    private void RefreshPrimary()
    {
        var primary = Primary();
        if (primary == null)
        {
            TimeText = TimeFormat.Countdown(TimeSpan.FromSeconds(_setupSeconds));
            BubbleText = TimeText;
            Progress = 1;
            DigitsOpacity = 1;
            CountBadge = string.Empty;
            HasMultiple = false;
            return;
        }

        TimeText = primary.TimeText;
        Progress = primary.Progress;
        DigitsOpacity = primary.DigitsOpacity;

        var remaining = primary.Remaining(Elapsed);
        BubbleText = remaining.TotalHours < 1 ? primary.TimeText : $"{(int)remaining.TotalHours}:{remaining.Minutes:00}";

        HasMultiple = Timers.Count > 1;
        CountBadge = HasMultiple ? Timers.Count.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    private void RefreshState()
    {
        OnPropertyChanged(nameof(IsSetting));
        OnPropertyChanged(nameof(IsListing));
        OnPropertyChanged(nameof(HasTimers));
        OnPropertyChanged(nameof(BackLabel));

        IsActive = _composing || Timers.Count > 0;
        RequestReevaluate(); // приоритет зависит от состояния

        var prefers = PrefersExpanded;
        var size = ExpandedSize;
        if (prefers != _lastPrefersExpanded || size != _lastExpandedSize)
        {
            _lastPrefersExpanded = prefers;
            _lastExpandedSize = size;
            InvalidateLayout(); // окно заново решит, раскрывать ли остров и какого он размера
        }
    }

    private void NotifySetup()
    {
        OnPropertyChanged(nameof(SetupMinutesText));
        OnPropertyChanged(nameof(SetupSecondsText));
        OnPropertyChanged(nameof(SetupSeconds));
        if (!_composing)
            RefreshPrimary();
    }

    private void PersistPresets()
    {
        _settings.Save();
        PresetsChanged?.Invoke();
        if (_composing)
            RefreshState(); // число строк пресетов могло измениться: остров меняет высоту
    }

    // Окно выбора времени: отступы 20, поле названия, готовые названия, колонки цифр, пресеты и ряд кнопок.
    // Все высоты фиксированы, поэтому содержимое ложится в остров без пустых и без обрезанных мест.
    private double ComposerHeight() => 294 + PresetRows() * 32;

    private double ListHeight()
    {
        var rows = Math.Clamp(Timers.Count, 1, MaxVisibleRows);
        return 14 + 34 + 8 + rows * RowHeight + 14;
    }

    private string? MenuValue()
    {
        if (Timers.Count == 0)
            return null;

        return Timers.Count == 1 ? TimeText : $"{TimeText} ×{Timers.Count}";
    }

    private void OnMenuClick()
    {
        if (Timers.Count == 0)
        {
            BeginSetting();
            return;
        }

        _composing = false;
        RefreshState();
        RequestExpand();
    }

    // Перевод системных часов меняет только подпись времени завершения.
    private static TimeSpan Elapsed => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private void Describe(CountdownItem item, TimeSpan now)
    {
        item.Title = item.Name ?? DescribeDuration(item.OriginalTotal);
        item.Subtitle = item.State switch
        {
            CountdownState.Paused => Loc.T("timer.paused"),
            CountdownState.Ringing => Loc.T("timer.timesUp"),
            _ => Loc.T("timer.endsAt", DateTime.Now.Add(item.Remaining(now)).ToString("t", CultureInfo.CurrentCulture))
        };
    }

    private void OnLanguageChanged()
    {
        var now = Elapsed;
        foreach (var item in Timers)
            Describe(item, now);

        foreach (var name in new[]
                 {
                     nameof(StartLabel), nameof(SnoozeLabel), nameof(AddMinuteLabel), nameof(AgainLabel), nameof(NamePlaceholder),
                     nameof(NewTimerLabel), nameof(TimersLabel), nameof(SavePresetLabel), nameof(BackLabel), nameof(PauseLabel),
                     nameof(RemoveLabel), nameof(NameSuggestions), nameof(TypeHint)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private static string DescribeDuration(TimeSpan time) =>
        time.TotalSeconds >= 60
            ? Loc.T("timer.minutes", (int)Math.Round(time.TotalMinutes))
            : Loc.T("timer.seconds", (int)time.TotalSeconds);

    private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
