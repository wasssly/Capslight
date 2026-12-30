using System.Windows;
using System.Windows.Threading;
using Capslight.Activities.Home;
using Capslight.Activities.Notifications;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Demo;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private bool _ownsInstance;
    private ActivityManager? _activities;
    private AudioEndpointService? _audio;
    private SpectrumService? _spectrum;
    private CancellationTokenSource? _demoCancellation;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupTimer.Mark("OnStartup: всё до кода острова (запуск среды, распаковка, WPF)");

        _singleInstance = new Mutex(false, Program.InstanceName);

        try
        {
            // После обновления новый экземпляр ждёт, пока старый закроется и отпустит мьютекс.
            var afterUpdate = e.Args.Contains(UpdateService.AfterUpdateArgument);
            _ownsInstance = _singleInstance.WaitOne(afterUpdate ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            _ownsInstance = true; // прошлый экземпляр упал, не отпустив мьютекс
        }

        if (!_ownsInstance)
        {
            Log.Write("Capslight уже запущен: второй экземпляр закрывается.");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException +=
            (_, args) => { if (args.ExceptionObject is Exception error) Log.Write(error, "Unhandled"); };
        TaskScheduler.UnobservedTaskException +=
            (_, args) => { Log.Write(args.Exception, "UnobservedTask"); args.SetObserved(); };

        try
        {
            await StartCoreAsync(e);
        }
        catch (Exception ex)
        {
            // Без этого ошибка при запуске только пишется в журнал, а остров просто не появляется.
            Log.Write(ex, "Startup");
            MessageBox.Show(
                $"Capslight не запустился / failed to start:\n\n{ex.GetType().Name}: {ex.Message}\n\n{Log.FilePath}",
                "Capslight", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private async Task StartCoreAsync(StartupEventArgs e)
    {
        var settings = AppSettings.Load();
        Motion.Bind(settings);
        Theme.Install(Resources, settings);
        WallpaperTint.Start(settings);
        NotificationHistory.Start(settings);
        TimerSound.Bind(settings);
        Loc.Init(settings.Language);
        IconPacks.Initialize(settings.IconPack);
        StartupTimer.Mark("настройки, язык, иконки");

        var demo = e.Args.Contains("--demo");

        // Общие службы живут всё время: модули включаются и выключаются на лету, а они им нужны.
        // Служба устройств звука запускается после показа окна (она обращается к драйверам и бывает небыстрой).
        _audio = new AudioEndpointService();

        var spectrum = new SpectrumService();
        _spectrum = spectrum;
        _audio.DefaultDeviceChanged += _ => spectrum.Restart(); // захват надо перезапустить на новом устройстве

        var shelf = new ShelfService(settings);

        _activities = new ActivityManager();
        _activities.Register(new HomeActivity(_activities, shelf, settings));

        var modules = new ModuleController(settings, _activities, _audio, spectrum);

        var window = new MainWindow(settings, _activities, shelf, modules.ApplyAsync);
        MainWindow = window;
        StartupTimer.Mark("окно создано");
        window.Show();
        StartupTimer.Mark("окно показано");

        // Даём окну отрисоваться, и только потом берёмся за тяжёлое: остров появляется сразу.
        await Dispatcher.Yield(DispatcherPriority.Background);
        // При выключенном модуле наблюдатели не запустятся и не восстановят баннеры после сбоя.
        if (!settings.NotificationsEnabled)
            BannerSettings.Apply(false, settings);

        _audio.Start();
        StartupTimer.Mark("служба устройств звука");

        await _activities.StartAllAsync();
        await modules.ApplyAsync();
        StartupTimer.Mark("все модули запущены");

        if (!demo)
        {
            // Уборка после прошлого обновления и фоновая проверка новых версий.
            _ = Task.Run(UpdateService.CleanupLeftovers);
            UpdateService.StartBackground(settings, toast => _activities.Find<NotificationActivity>()?.Post(toast));

            // Первый запуск опубликованного exe: предложить ярлыки. После обновления не спрашиваем: это тот же exe.
            if (!e.Args.Contains(UpdateService.AfterUpdateArgument) && UpdateService.CanInstall)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    () => ShortcutService.OfferOnFirstRun(settings, canInstall: true));
            }
        }

        if (demo)
        {
            _demoCancellation = new CancellationTokenSource();
            var runner = new DemoRunner(window, _activities, spectrum);
            _ = runner.RunAsync(_demoCancellation.Token);
        }
    
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _demoCancellation?.Cancel();
        _activities?.StopAll();
        ScreenRecorder.Instance.FinishOnExit();
        NotificationHistory.Flush();
        JsonStore.Flush();
        _spectrum?.Dispose();
        _audio?.Dispose();

        try
        {
            if (_ownsInstance)
                _singleInstance?.ReleaseMutex();
        }
        catch
        {
            // мьютекс мог не принадлежать этому потоку: не критично
        }

        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write(e.Exception, "DispatcherUnhandled");
        e.Handled = true; // остров не должен падать из-за ошибки в одном модуле
    }
}
