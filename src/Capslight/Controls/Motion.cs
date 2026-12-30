using System.Windows;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Мелкие помощники для анимаций: длительность и задержка с учётом «Снизить движение». Размытия переходов нет: в прозрачном окне WPF считает его на процессоре, и кадры срывались.</summary>
internal static class Motion
{
    private static AppSettings? _settings;

    internal static readonly string[] Presets = { "Gentle", "Standard", "Quick" };
    internal static bool ExplodeOnClear => _settings?.ExplodeOnClear == true;
    internal static double Speed => _settings?.IslandMotion switch
    {
        "Gentle" => 0.82,
        "Quick" => 1.32,
        _ => 1
    };

    internal static double OpeningDamping => _settings?.IslandMotion switch
    {
        "Gentle" => 1,
        "Quick" => 0.85,
        _ => 0.72
    };

    private static volatile bool _onBattery;
    private static string? _reason;
    private static volatile bool _systemReduced;
    internal static event Action? Changed;

    internal static void Refresh()
    {
        var reason = ReducedReason;
        if (_reason == reason)
            return;
        _reason = reason;
        Changed?.Invoke();
    }

    /// <summary>Подключает настройки: от них зависит режим «Снизить движение» и экономия энергии.</summary>
    public static void Bind(AppSettings settings)
    {
        _settings = settings;
        ReadPower();
        _systemReduced = !SystemParameters.ClientAreaAnimation;
        Log.Write($"Motion: Windows={!_systemReduced}, follow={settings.FollowWindowsAnimations}, reduced={Reduced}");
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, _) => dispatcher.InvokeAsync(() =>
        {
            ReadPower();
            Refresh();
        });
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
                dispatcher.InvokeAsync(() =>
                {
                    _systemReduced = !SystemParameters.ClientAreaAnimation;
                    Refresh();
                });
        };
        Refresh();
    }

    private static void ReadPower() => _onBattery = SystemParameters.PowerLineStatus == PowerLineStatus.Offline;

    /// <summary>
    /// Режим «Снизить движение»: остров меняет состояние сразу, без пружин, размытия и перелётов.
    /// Включается и сам, если стоит «Экономить энергию» и ноутбук работает от батареи.
    /// </summary>
    public static bool Reduced => ReducedReason != null;

    internal static string? ReducedReason => Reason(_settings, _systemReduced, _onBattery, GameMode.Active);

    internal static string? Reason(AppSettings? settings, bool systemReduced, bool onBattery, bool game)
    {
        if (settings?.ReduceMotion == true)
            return "settings.motionOff";
        if (systemReduced && settings?.FollowWindowsAnimations != false)
            return "settings.motionWindows";
        if (settings?.PowerSaving == true && onBattery)
            return "settings.motionBattery";
        return game ? "settings.motionGame" : null;
    }

    /// <summary>Длительность анимации; в режиме «Снизить движение» нулевая, и значение применяется сразу.</summary>
    public static Duration Ms(double milliseconds) =>
        Reduced ? new Duration(TimeSpan.Zero) : new Duration(TimeSpan.FromMilliseconds(milliseconds / Speed));

    /// <summary>Задержка перед анимацией; без движения её нет.</summary>
    public static TimeSpan Delay(double milliseconds) =>
        Reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(milliseconds / Speed);

}
