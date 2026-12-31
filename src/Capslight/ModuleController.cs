using System.Windows.Threading;
using Capslight.Activities.Brightness;
using Capslight.Activities.Clipboard;
using Capslight.Activities.Countdown;
using Capslight.Activities.Home;
using Capslight.Activities.Music;
using Capslight.Activities.Notifications;
using Capslight.Activities.Recording;
using Capslight.Activities.TimeTools;
using Capslight.Activities.Volume;
using Capslight.Core;
using Capslight.Services;

namespace Capslight;

/// <summary>
/// Приводит набор модулей в соответствие с настройками: включённые создаются и запускаются,
/// выключенные останавливаются и убираются. Поэтому переключатели в настройках действуют сразу.
/// </summary>
internal sealed class ModuleController
{
    private readonly AppSettings _settings;
    private readonly ActivityManager _manager;
    private readonly AudioEndpointService _audio;
    private readonly SpectrumService _spectrum;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ModuleController(
        AppSettings settings, ActivityManager manager, AudioEndpointService audio, SpectrumService spectrum)
    {
        _settings = settings;
        _manager = manager;
        _audio = audio;
        _spectrum = spectrum;
    }

    public async Task ApplyAsync()
    {
        // Быстрые переключения в настройках не должны перекрываться: каждая правка ждёт предыдущую.
        await _gate.WaitAsync();
        try
        {
            // Асинхронные запросы модулей могут выполняться одновременно.
            await Task.WhenAll(
                SyncMediaAndNotificationsAsync(),
                SyncAsync(_settings.TimerEnabled, () => new CountdownActivity(_settings)),
                SyncAsync(_settings.VolumeEnabled, () => new VolumeActivity(_audio)),
                SyncAsync(_settings.BrightnessEnabled, () => new BrightnessActivity()),
                SyncAsync(_settings.RecorderEnabled,
                    () => new RecordingActivity(toast => _manager.Find<NotificationActivity>()?.Post(toast))),
                SyncAsync(_settings.StopwatchEnabled, () => new StopwatchActivity(toast => _manager.Find<NotificationActivity>()?.Post(toast))),
                SyncAsync(_settings.PomodoroEnabled, () => new PomodoroActivity(_settings, toast => _manager.Find<NotificationActivity>()?.Post(toast))),
                SyncAsync(_settings.ClipboardEnabled, () => new ClipboardActivity(_settings, toast => _manager.Find<NotificationActivity>()?.Post(toast))));

            _manager.Find<HomeActivity>()?.RefreshModules();
            _manager.Find<ClipboardActivity>()?.ApplySettings();
            _manager.Find<MusicActivity>()?.RefreshLayout(); // ширина острова могла измениться
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SyncMediaAndNotificationsAsync()
    {
        // При первом создании службы загружаются типы WinRT. Виды WPF остаются в потоке окна.
        var enabled = _settings.MusicEnabled;
        MusicService? service = null;
        if (enabled && _manager.Find<MusicActivity>() == null)
        {
            // Загрузка WinRT из сжатого EXE конкурирует с первой раскладкой WPF.
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            service = await Task.Run(() => new MusicService(_settings));
        }
        // Наблюдатели уведомлений тоже обращаются к WinRT. Не заставляем UI ждать загрузки тех же типов.
        await Task.WhenAll(
            SyncAsync(_settings.NotificationsEnabled, () => new NotificationActivity(_settings, _audio)),
            SyncAsync(enabled, () => new MusicActivity(_settings, _spectrum,
                toast => _manager.Find<NotificationActivity>()?.Post(toast), service)));
    }

    private async Task SyncAsync<T>(bool enabled, Func<T> create) where T : IslandActivity
    {
        var existing = _manager.Find<T>();

        if (enabled && existing == null)
        {
            // Разделяем конструкторы WPF, чтобы ввод и отрисовка не ждали запуска всех модулей.
            await Dispatcher.Yield(DispatcherPriority.Background);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var activity = create();
            _manager.Register(activity);
            var created = timer.ElapsedMilliseconds;

            try
            {
                await activity.StartAsync();
            }
            catch (Exception ex)
            {
                Log.Write(ex, $"Start activity '{activity.Id}'");
            }

            StartupTimer.Mark($"модуль «{activity.Id}»: создание {created} мс, запуск {timer.ElapsedMilliseconds - created} мс");

            _manager.Reevaluate();
        }
        else if (!enabled && existing != null)
        {
            try
            {
                existing.Stop();
            }
            catch (Exception ex)
            {
                Log.Write(ex, $"Stop activity '{existing.Id}'");
            }

            _manager.Unregister(existing);
        }
    }
}
