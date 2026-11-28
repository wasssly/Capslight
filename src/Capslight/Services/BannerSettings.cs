using Microsoft.Win32;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Выключает у Telegram и Discord настройку Windows «Показывать баннеры уведомлений», пока их показывает остров.
/// Уведомления остаются в центре уведомлений и в базе. При выходе и выключении настройки баннеры возвращаются.
/// </summary>
internal static class BannerSettings
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private static readonly string[] Apps = { "telegram", "discord" };

    /// <summary>hide: убрать баннеры у приложений, которые показывает остров; иначе вернуть.</summary>
    public static void Apply(bool hide, AppSettings settings)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Root, writable: true);
            if (root == null)
            {
                Log.Write("Баннеры: в реестре нет раздела настроек уведомлений");
                return;
            }

            foreach (var name in root.GetSubKeyNames())
            {
                var lower = name.ToLowerInvariant();
                var app = Apps.FirstOrDefault(lower.Contains)
                    ?? MessengerToasts.KnownHandlers.FirstOrDefault(h => h.Handler.Equals(name, StringComparison.OrdinalIgnoreCase)).Kind;
                if (app == null)
                    continue;

                var wanted = app == "telegram" ? settings.NotifyTelegram : settings.NotifyDiscord;
                using var key = root.OpenSubKey(name, writable: true);
                if (key == null)
                    continue;

                var banner = hide && wanted ? 0 : 1;
                var before = key.GetValue("ShowBanner");
                key.SetValue("ShowBanner", banner, RegistryValueKind.DWord);

                Log.Write($"Баннеры: {name}: ShowBanner {before ?? "(не было)"} → {banner}; значения раздела: {string.Join(", ", key.GetValueNames())}");
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "BannerSettings.Apply");
        }
    }
}
