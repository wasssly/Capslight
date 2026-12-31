using Capslight.Core;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight;

internal static class Program
{
    internal const string InstanceName = "Capslight.SingleInstance";
    internal const string WatchBanners = "--watch-banners";

    [STAThread]
    public static void Main(string[] args)
    {
        // Наблюдателю не нужны окно, ресурсы WPF и службы острова.
        if (args is [WatchBanners])
            BannerSettings.Watch();
        else
            RunIsland(args);
    }

    private static void RunIsland(string[] args)
    {
        StartupTimer.Mark("вход в Main: запуск среды и распаковка");
        using var instance = new Mutex(false, InstanceName);
        try
        {
            var timeout = args.Contains(UpdateService.AfterUpdateArgument) ? TimeSpan.FromSeconds(10) : TimeSpan.Zero;
            if (!instance.WaitOne(timeout))
            {
                Log.Write("Capslight уже запущен: второй экземпляр закрывается.");
                return;
            }
        }
        catch (AbandonedMutexException)
        {
            // После сбоя предыдущего процесса мьютекс уже принадлежит нам.
        }

        try
        {
            // Загрузка может обновить старый файл настроек. Начинаем только после захвата мьютекса.
            RunWindow(Task.Run(AppSettings.Load));
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }

    // Не загружаем типы WPF до запуска фонового чтения настроек.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void RunWindow(Task<AppSettings> settings)
    {
        var app = new App { InitialSettings = settings };
        app.InitializeComponent();
        app.Run();
    }
}
