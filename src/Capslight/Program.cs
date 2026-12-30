using Capslight.Services;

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
            App.Main();
    }
}
