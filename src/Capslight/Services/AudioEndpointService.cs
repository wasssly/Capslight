using Capslight.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Capslight.Services;

/// <summary>
/// Громкость и смена устройства вывода по умолчанию (Core Audio через NAudio).
/// События приходят из COM-потоков; подписчики сами переходят в UI-поток.
/// </summary>
public sealed class AudioEndpointService : IMMNotificationClient, IDisposable
{
    private readonly object _gate = new();
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private DateTime _ignoreVolumeUntil;
    private bool _started;

    /// <summary>Уровень 0..1 и признак «звук выключен».</summary>
    public event Action<float, bool>? VolumeChanged;

    /// <summary>Имя нового устройства вывода по умолчанию.</summary>
    public event Action<string>? DefaultDeviceChanged;

    public void Start()
    {
        if (_started)
            return;

        _started = true;

        try
        {
            _enumerator = new MMDeviceEnumerator();
            _enumerator.RegisterEndpointNotificationCallback(this);
            Attach();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AudioEndpointService.Start");
        }
    }

    /// <summary>Сдвинуть системную громкость на delta (например, 0.02 = 2%).</summary>
    public void AdjustVolume(float delta)
    {
        try
        {
            lock (_gate)
            {
                var volume = _device?.AudioEndpointVolume;
                if (volume == null)
                    return;

                var next = Math.Clamp(volume.MasterVolumeLevelScalar + delta, 0f, 1f);
                volume.MasterVolumeLevelScalar = next;

                if (volume.Mute && delta > 0)
                    volume.Mute = false;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AudioEndpointService.AdjustVolume");
        }
    }

    private void Attach()
    {
        lock (_gate)
        {
            Detach();

            try
            {
                if (_enumerator == null)
                    return;

                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _device.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;

                // Сразу после подключения устройство шлёт «начальное» событие громкости: не показываем его.
                _ignoreVolumeUntil = DateTime.UtcNow.AddMilliseconds(800);
            }
            catch (Exception ex)
            {
                _device = null; // например, нет ни одного устройства вывода
                Log.Write(ex, "AudioEndpointService.Attach");
            }
        }
    }

    private void Detach()
    {
        if (_device == null)
            return;

        try
        {
            _device.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
            _device.Dispose();
        }
        catch
        {
            // устройство могло уже исчезнуть
        }

        _device = null;
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        if (DateTime.UtcNow < _ignoreVolumeUntil)
            return;

        VolumeChanged?.Invoke(data.MasterVolume, data.Muted);
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow != DataFlow.Render || role != Role.Multimedia)
            return;

        // Из COM-колбэка тяжёлую работу не делаем: уходим в пул потоков.
        Task.Run(() =>
        {
            Attach();

            string? name = null;
            lock (_gate)
            {
                try
                {
                    name = _device?.FriendlyName;
                }
                catch
                {
                    // имя не получили: уведомление просто не покажем
                }
            }

            if (!string.IsNullOrEmpty(name))
                DefaultDeviceChanged?.Invoke(name);
        });
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try
        {
            _enumerator?.UnregisterEndpointNotificationCallback(this);
        }
        catch
        {
            // при выходе не критично
        }

        lock (_gate)
            Detach();

        _enumerator?.Dispose();
        _enumerator = null;
    }
}
