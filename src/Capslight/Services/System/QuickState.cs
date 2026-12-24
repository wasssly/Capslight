using System.Net.NetworkInformation;
using NAudio.CoreAudioApi;

namespace Capslight.Services;

/// <summary>Состояние для плиток быстрого доступа. Методы дорогие (COM и сеть), поэтому вызываются не из UI-потока.</summary>
public static class QuickState
{
    /// <summary>Выключен ли звук на устройстве по умолчанию; null, если узнать не удалось.</summary>
    public static bool? IsMuted()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return device.AudioEndpointVolume.Mute;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Подключён ли хотя бы один адаптер Wi-Fi.</summary>
    public static bool WifiConnected()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
                adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                && adapter.OperationalStatus == OperationalStatus.Up);
        }
        catch
        {
            return false;
        }
    }
}
