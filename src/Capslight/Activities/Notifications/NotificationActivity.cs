using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Notifications;

/// <summary>
/// Короткие сообщения в острове: зарядка, сеть, VPN, смена аудиоустройства.
/// Любой модуль может вызвать <see cref="Post(Toast)"/> из любого потока.
/// </summary>
public sealed class NotificationActivity : IslandActivity
{
    private static readonly TimeSpan ShowTime = TimeSpan.FromSeconds(3.2);

    private readonly AppSettings _settings;
    private readonly AudioEndpointService? _audio;

    private PowerWatcher? _power;
    private NetworkWatcher? _network;
    private DownloadWatcher? _downloads;
    private HotspotWatcher? _hotspot;
    private WindowsNotificationWatcher? _windows;
    private ToastBannerWatcher? _banners;
    private NotificationDatabaseWatcher? _database;
    private AlarmService? _alarms;
    private DiscordUnreadWatcher? _discordUnread;

    private string _icon = "Bolt";
    private string _title = string.Empty;
    private string? _detail;
    private Brush _accent = Theme.Ink();
    private Brush _iconBackground = Brushes.Transparent;
    private ImageSource? _cover;
    private Size _size = new(240, 64);
    private string? _source;
    private string? _launch;

    public NotificationActivity(AppSettings settings, AudioEndpointService? audio)
    {
        _settings = settings;
        _audio = audio;
        CompactView = new NotificationView { DataContext = this };
    }

    public override string Id => "notifications";
    public override int Priority => 50;

    public override Size CompactSize => _size;
    public override FrameworkElement CompactView { get; }

    public string Icon
    {
        get => _icon;
        private set => SetField(ref _icon, value);
    }

    /// <summary>Обложка вместо иконки (например, при смене трека).</summary>
    public ImageSource? Cover
    {
        get => _cover;
        private set
        {
            if (SetField(ref _cover, value))
            {
                OnPropertyChanged(nameof(HasCover));
                OnPropertyChanged(nameof(HasIcon));
            }
        }
    }

    public bool HasCover => _cover != null;
    public bool HasIcon => _cover == null;

    public string Title
    {
        get => _title;
        private set => SetField(ref _title, value);
    }

    public string? Detail
    {
        get => _detail;
        private set
        {
            if (SetField(ref _detail, value))
                OnPropertyChanged(nameof(HasDetail));
        }
    }

    public bool HasDetail => !string.IsNullOrEmpty(_detail);

    public Brush Accent
    {
        get => _accent;
        private set => SetField(ref _accent, value);
    }

    public Brush IconBackground
    {
        get => _iconBackground;
        private set => SetField(ref _iconBackground, value);
    }

    private bool _stopped;

    public override Task StartAsync()
    {
        // Наблюдатели (питание, сеть, загрузки, хот-спот, уведомления Windows) не нужны в первые секунды: запускаем их,
        // когда остров уже отрисован и свободен, чтобы они не задерживали появление острова.
        _ = StartWatchersAsync();
        return Task.CompletedTask;
    }

    private async Task StartWatchersAsync()
    {
        // Между запусками даём WPF обработать ввод и отрисовать следующий кадр.
        var networkReady = Task.CompletedTask;
        (string Name, Action Start)[] steps =
        {
            ("будильники", () =>
            {
                _alarms = new AlarmService(_settings, Post);
                _alarms.Start();
            }),
            ("звук", () =>
            {
                if (_audio != null)
                    _audio.DefaultDeviceChanged += OnDefaultDeviceChanged;
            }),
            ("питание", () =>
            {
                _power = new PowerWatcher(toast =>
                {
                    if (_settings.NotifyPower)
                        Post(toast);
                });
                _power.Start();
            }),
            ("сеть", () =>
            {
                _network = new NetworkWatcher(Post, () => _settings.NotifyNetwork, () => _settings.NotifyVpn);
                networkReady = _network.StartAsync();
            }),
            ("загрузки", () =>
            {
                _downloads = new DownloadWatcher(Post, () => _settings.NotifyDownloads);
                _downloads.Start();
            }),
            ("точка доступа", () =>
            {
                _hotspot = new HotspotWatcher(Post, () => _settings.NotifyHotspot);
                _hotspot.Start();
            }),
            ("мессенджеры", () =>
            {
                MessengerToasts.Init(_settings);
            }),
            ("доступ Windows", () =>
            {
                _windows = new WindowsNotificationWatcher(Post, _settings);
                _ = _windows.StartAsync();
            }),
            ("баннеры", () =>
            {
                // Без пакета Windows не отдаёт центр уведомлений: читаем всплывающие баннеры (Telegram, Discord и другие).
                _banners = new ToastBannerWatcher(Post, _settings);
                _banners.Start();
            }),
            ("база", () =>
            {
                // Самый надёжный путь без настройки: база уведомлений Windows, в которую система пишет каждое уведомление.
                _database = new NotificationDatabaseWatcher(Post, _settings, () => WindowsNotificationWatcher.Status != WindowsNotificationStatus.Active);
                _database.Start();
            }),
            ("Discord", () =>
            {
                _discordUnread = new DiscordUnreadWatcher(Post, _settings);
                _discordUnread.Start();
            }),
            ("настройки баннеров", () =>
            {
                BannerSettings.Apply(_settings.HideWindowsBanners, _settings);
            })
        };

        var timings = new List<string>(steps.Length);
        foreach (var (name, start) in steps)
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (_stopped)
                return;

            var begin = Stopwatch.GetTimestamp();
            try
            {
                start();
            }
            catch (Exception ex)
            {
                Log.Write(ex, $"NotificationActivity.StartWatchers ({name})");
            }
            timings.Add($"{name} {Stopwatch.GetElapsedTime(begin).TotalMilliseconds:0.#}");
        }

        Log.Write($"Наблюдатели: время запуска в UI (мс) — {string.Join("; ", timings)}");
        await networkReady;
        if (!_stopped)
            StartupTimer.Mark("наблюдатели уведомлений запущены");
    }

    private void OnDefaultDeviceChanged(string name)
    {
        if (_settings.NotifyAudioDevice)
            Post(new Toast(ToastKind.Neutral, "Headphones", name, Loc.T("toast.audioOutput"), Launch: "ms-settings:sound"));
    }

    public override void Stop()
    {
        base.Stop();
        _stopped = true;

        if (_audio != null)
            _audio.DefaultDeviceChanged -= OnDefaultDeviceChanged;

        _power?.Stop();
        _network?.Dispose();
        _downloads?.Dispose();
        _hotspot?.Dispose();
        _windows?.Dispose();
        _banners?.Dispose();
        _database?.Dispose();
        _alarms?.Dispose();
        _discordUnread?.Dispose();
        BannerSettings.Apply(false, _settings); // при выходе баннеры Windows возвращаются
    }

    public override bool HandleClick()
    {
        var source = _source;
        var launch = _launch;
        if (string.IsNullOrEmpty(source) && string.IsNullOrEmpty(launch))
            return false;

        _ = Task.Run(() => AppActivator.Open(source, launch));
        return true;
    }

    public void Post(Toast toast)
    {
        if (toast.Source != null)
            _banners?.Hint(); // если баннер найти не удастся, в журнале останется список окон оболочки

        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(() => Post(toast));
            return;
        }

        NotificationHistory.Add(toast);

        // Игровой режим: запись осталась в истории, на экране игры ничего не всплывает.
        if (GameMode.Active)
            return;

        var (accent, background) = Colors(toast.Kind);

        Icon = toast.Icon;
        Cover = toast.Cover;
        Title = toast.Title;
        Detail = toast.Detail;
        _source = toast.Source;
        _launch = toast.Launch;
        Accent = accent;
        IconBackground = background;
        if (toast.Cover == null)
            ((NotificationView)CompactView).Reveal(toast.Icon);

        // иконка 40 + отступы 12 и 12 слева, текст, 20 справа
        var text = Math.Max(TextMeasure.Width(toast.Title, 14, FontWeights.SemiBold), TextMeasure.Width(toast.Detail, 12)) + 4;
        _size = new Size(Math.Clamp(64 + text + 20, 210, 380), string.IsNullOrEmpty(toast.Detail) ? 52 : 64);

        Pulse(toast.Seconds > 0 ? TimeSpan.FromSeconds(toast.Seconds) : ShowTime);
        InvalidateLayout(); // если уведомление уже на экране, подгоняем размер под новый текст
    }

    private static (Brush Accent, Brush Background) Colors(ToastKind kind)
    {
        var accent = kind switch
        {
            ToastKind.Good => Color.FromRgb(0x30, 0xD1, 0x58),
            ToastKind.Warning => Color.FromRgb(0xFF, 0xD6, 0x0A),
            ToastKind.Critical => Color.FromRgb(0xFF, 0x45, 0x3A),
            _ => Theme.InkColor()
        };

        var background = kind == ToastKind.Neutral
            ? Theme.InkColor(0x26)
            : Color.FromArgb(0x33, accent.R, accent.G, accent.B);

        var accentBrush = new SolidColorBrush(accent);
        var backgroundBrush = new SolidColorBrush(background);
        accentBrush.Freeze();
        backgroundBrush.Freeze();
        return (accentBrush, backgroundBrush);
    }
}
