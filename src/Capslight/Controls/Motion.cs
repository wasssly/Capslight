using System.Windows;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Мелкие помощники для анимаций: длительность и задержка с учётом «Снизить движение». Размытия переходов нет: в прозрачном окне WPF считает его на процессоре, и кадры срывались.</summary>
internal static class Motion
{
    private static AppSettings? _settings;

    private static volatile bool _onBattery;

    /// <summary>Подключает настройки: от них зависит режим «Снизить движение» и экономия энергии.</summary>
    public static void Bind(AppSettings settings)
    {
        _settings = settings;
        ReadPower();
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, _) => ReadPower();
    }

    private static void ReadPower() => _onBattery = SystemParameters.PowerLineStatus == PowerLineStatus.Offline;

    /// <summary>
    /// Режим «Снизить движение»: остров меняет состояние сразу, без пружин, размытия и перелётов.
    /// Включается и сам, если стоит «Экономить энергию» и ноутбук работает от батареи.
    /// </summary>
    public static bool Reduced => _settings?.ReduceMotion == true || (_settings?.PowerSaving == true && _onBattery)
                                 || GameMode.Active;

    /// <summary>Длительность анимации; в режиме «Снизить движение» нулевая, и значение применяется сразу.</summary>
    public static Duration Ms(double milliseconds) =>
        Reduced ? new Duration(TimeSpan.Zero) : new Duration(TimeSpan.FromMilliseconds(milliseconds));

    /// <summary>Задержка перед анимацией; без движения её нет.</summary>
    public static TimeSpan Delay(double milliseconds) =>
        Reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(milliseconds);

}
