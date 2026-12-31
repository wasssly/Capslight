using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Capslight.Activities.Countdown;
using Capslight.Activities.Music;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;

namespace Capslight.Activities.Home;

/// <summary>
/// Основа острова: пока больше нечего показывать, это маленькая «таблетка».
/// По клику раскрывается в «главную»: часы, быстрый таймер, заряд и полка для файлов.
/// </summary>
public sealed class HomeActivity : IslandActivity
{
    private readonly ActivityManager _manager;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private string _timeText = string.Empty;
    private string _idleText = string.Empty;
    private string _dateText = string.Empty;
    private bool _hasBattery;
    private string _batteryText = string.Empty;
    private string _batteryIcon = "BatteryFull";

    public HomeActivity(ActivityManager manager, ShelfService shelf, AppSettings settings)
    {
        _manager = manager;
        _settings = settings;
        Shelf = shelf;

        CompactView = new HomeCompactView { DataContext = this };

        shelf.Items.CollectionChanged += OnShelfChanged;
        Loc.Changed += OnLanguageChanged;

        _clock.Tick += (_, _) => Tick();
        Tick();

        IsActive = true; // главная всегда «есть», просто с самым низким приоритетом
    }

    public override string Id => "home";
    public override int Priority => -100;

    public override Size CompactSize => new(118, 34);
    private double ShelfHeight => !ShelfEnabled ? 0 : ShelfIsEmpty ? 52 : 86;
    public override Size ExpandedSize => new(500, 134 + ShelfHeight + (ShowTools ? ToolsPanelView.CurrentHeight + 14 : 0));

    public override FrameworkElement CompactView { get; }
    private HomeView? _expandedView;
    public override bool CanExpand => true;
    internal HomeView PrepareLayout() => _expandedView ??= new HomeView();

    internal HomeView PrepareHeader()
    {
        var view = PrepareLayout();
        view.SetHeader(HeaderStyle);
        return view;
    }

    public override FrameworkElement ExpandedView
    {
        get
        {
            var view = PrepareHeader();
            view.DataContext ??= this;
            return view;
        }
    }

    /// <summary>Панель с вкладками «Быстро», «Система», «Окна», «Будильники» под часами.</summary>
    public FrameworkElement? Tools => ShowTools ? ToolsPanelView : null;

    private ToolsPanel? _tools;
    private ToolsPanel ToolsPanelView
    {
        get
        {
            if (_tools == null)
            {
                _tools = new ToolsPanel(_settings);
                _tools.HeightChanged += InvalidateLayout;
            }
            return _tools;
        }
    }

    public bool ShowTools => _settings.HomeShowTools;

    public ShelfService Shelf { get; }
    public bool ShelfEnabled => _settings.ShelfEnabled;
    public bool HasShelfItems => Shelf.Items.Count > 0;
    public bool ShelfIsEmpty => !HasShelfItems;
    public ObservableCollection<ShelfItem> ShelfItems => Shelf.Items;

    public bool TimerAvailable => _manager.Find<CountdownActivity>() != null;

    public bool ShowDate => _settings.HomeShowDate;
    public bool ShowBattery => HasBattery && _settings.HomeShowBattery;
    public bool ShowTimerChips => TimerAvailable && _settings.HomeShowTimer;

    // Стиль шапки главного экрана: Ribbon, Centered или Minimal. Неизвестное значение (в том числе убранные
    // «Cards» и «Classic» из прошлых сборок) даёт Ribbon.
    public static readonly string[] HeaderStyles = { "Ribbon", "Centered", "Minimal" };

    private string HeaderStyle => Array.IndexOf(HeaderStyles, _settings.HomeStyle) >= 0 ? _settings.HomeStyle : "Ribbon";

    public bool ShowRightColumn => ShowSideCards || MusicActive;
    public string MusicLabel => Loc.T("home.backToMusic");
    public string TimerTitle => Loc.T("home.quickTimer");
    public string FiveMinutes => Loc.T("timer.minutes", 5);
    public string TenMinutes => Loc.T("timer.minutes", 10);
    public string TwentyFiveMinutes => Loc.T("timer.minutes", 25);
    public string CustomTimer => Loc.T("home.customTimer");
    public string ShelfHint => Loc.T("shelf.hint");
    public bool ShowSideCards => ShowBattery || ShowTimerChips;

    /// <summary>Что написано в свёрнутом пустом острове: время, дата, заряд или ничего (по настройке).</summary>
    public string IdleText
    {
        get => _idleText;
        private set => SetField(ref _idleText, value);
    }

    public string TimeText
    {
        get => _timeText;
        private set => SetField(ref _timeText, value);
    }

    public string DateText
    {
        get => _dateText;
        private set => SetField(ref _dateText, value);
    }

    public bool HasBattery
    {
        get => _hasBattery;
        private set
        {
            if (SetField(ref _hasBattery, value))
            {
                OnPropertyChanged(nameof(ShowBattery));
                OnPropertyChanged(nameof(ShowSideCards));
                OnPropertyChanged(nameof(ShowRightColumn));
            }
        }
    }

    public string BatteryText
    {
        get => _batteryText;
        private set => SetField(ref _batteryText, value);
    }

    public string BatteryIcon
    {
        get => _batteryIcon;
        private set => SetField(ref _batteryIcon, value);
    }

    public void StartTimer(int minutes)
        => _manager.Find<CountdownActivity>()?.Start(TimeSpan.FromMinutes(minutes));

    /// <summary>Есть музыка, к которой можно вернуться кнопкой на главной.</summary>
    public bool MusicActive
    {
        get => _musicActive;
        private set
        {
            if (SetField(ref _musicActive, value))
                OnPropertyChanged(nameof(ShowRightColumn));
        }
    }

    private bool _musicActive;

    public override void OnActiveSetChanged(IReadOnlyList<IslandActivity> active) =>
        MusicActive = active.Any(activity => activity.Id == "music");

    /// <summary>Вернуться к плееру (главная закреплена, пока открыта).</summary>
    public void ShowMusic() => RequestShow<MusicActivity>();

    public void OpenTimerSetting()
        => _manager.Find<CountdownActivity>()?.BeginSetting();

    public void OpenItem(ShelfItem item)
    {
        try
        {
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "HomeActivity.OpenItem");
        }
    }

    public void RemoveItem(ShelfItem item) => Shelf.Remove(item);

    /// <summary>Набор модулей или настройки полки изменились: пересчитать, что показывать на главной.</summary>
    public void RefreshModules()
    {
        OnPropertyChanged(nameof(TimerAvailable));
        OnPropertyChanged(nameof(ShelfEnabled));
        OnPropertyChanged(nameof(ShowDate));
        OnPropertyChanged(nameof(ShowTools));
        OnPropertyChanged(nameof(Tools));
        OnPropertyChanged(nameof(ShowBattery));
        OnPropertyChanged(nameof(ShowTimerChips));
        OnPropertyChanged(nameof(ShowSideCards));
        OnPropertyChanged(nameof(ShowRightColumn));
        _expandedView?.SetHeader(HeaderStyle);
        Tick();             // формат часов и то, что показывает пустой остров, могли измениться
        InvalidateLayout(); // от полки зависит высота
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(MusicLabel));
        OnPropertyChanged(nameof(TimerTitle));
        OnPropertyChanged(nameof(FiveMinutes));
        OnPropertyChanged(nameof(TenMinutes));
        OnPropertyChanged(nameof(TwentyFiveMinutes));
        OnPropertyChanged(nameof(CustomTimer));
        OnPropertyChanged(nameof(ShelfHint));
        Tick();
    }

    public override void Stop()
    {
        base.Stop();
        _clock.Stop();
        Loc.Changed -= OnLanguageChanged;
    }

    protected override void OnPresentationChanged()
    {
        // Часы нужны и в пустой «таблетке», и в раскрытом виде; когда остров занят другим, они стоят.
        if (Presentation == Presentation.Hidden)
        {
            _clock.Stop();
            return;
        }

        Tick();
        _clock.Start();
    }

    private void OnShelfChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasShelfItems));
        OnPropertyChanged(nameof(ShelfIsEmpty));
        InvalidateLayout();
    }

    private void Tick()
    {
        var now = DateTime.Now;
        var culture = Loc.Culture;

        if (NativeMethods.TryGetPowerStatus(out var onAc, out var percent) && percent >= 0)
        {
            HasBattery = true;
            BatteryText = $"{percent}%";
            BatteryIcon = onAc ? "BatteryCharging" : "BatteryFull";
        }
        else
        {
            HasBattery = false;
        }

        TimeText = _settings.ClockFormat switch
        {
            "24" => now.ToString("HH:mm", culture),
            "12" => now.ToString("h:mm tt", culture),
            _ => now.ToString("t", culture)
        };

        var date = now.ToString("dddd, d MMMM", culture);
        DateText = date.Length > 0 ? char.ToUpper(date[0], culture) + date[1..] : date;

        IdleText = _settings.IdleDisplay switch
        {
            "Date" => now.ToString("d MMM", culture),
            "Battery" => HasBattery ? BatteryText : TimeText,
            "None" => string.Empty,
            _ => TimeText
        };
    }
}
