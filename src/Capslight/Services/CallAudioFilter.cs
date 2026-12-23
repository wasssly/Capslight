using System.Diagnostics;
using Capslight.Core;
using NAudio.CoreAudioApi;

namespace Capslight.Services;

/// <summary>
/// Доля «музыки» в общем звуке системы. Спектр снимается с общего выхода (loopback), поэтому голоса из звонка
/// в Discord или Teams двигали полоски так же, как музыка. Фильтр сравнивает пиковую громкость приложений для звонков
/// с общей и отдаёт долю остального звука (0..1): без звонка это 1, при одном звонке без музыки 0.
/// </summary>
public sealed class CallAudioFilter : IDisposable
{
    // Имена процессов приложений, чей звук не должен двигать спектр.
    private static readonly HashSet<string> CallApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord", "discordptb", "discordcanary", "teams", "ms-teams", "msteams", "zoom", "skype", "lync",
        "slack", "webex", "ciscocollabhost", "viber", "whatsapp", "mumble", "ts3client_win64", "teamspeak"
    };

    private const int PollMs = 120;
    private const int RefreshDeviceEvery = 12;

    private readonly Dictionary<int, bool> _isCallApp = new();
    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private int _polls;
    private volatile float _share = 1f;

    /// <summary>Доля звука без приложений для звонков: на неё умножается спектр.</summary>
    public float Share => _share;

    public void Start()
    {
        lock (_gate)
            _timer ??= new System.Threading.Timer(_ => Poll(), null, PollMs, PollMs);
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            ReleaseDevice();
        }

        _share = 1f;
    }

    public void Dispose() => Stop();

    private void Poll()
    {
        if (!Monitor.TryEnter(_gate))
            return; // предыдущий опрос ещё идёт

        try
        {
            if (_timer == null)
                return;

            // Устройство вывода по умолчанию могло смениться: раз в пару секунд берём его заново.
            if (_device == null || ++_polls % RefreshDeviceEvery == 0)
            {
                ReleaseDevice();
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }

            var total = _device.AudioMeterInformation.MasterPeakValue;
            var manager = _device.AudioSessionManager;
            manager.RefreshSessions();

            var calls = 0f;
            var sessions = manager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (IsCallApp((int)session.GetProcessID))
                    calls += session.AudioMeterInformation.MasterPeakValue;
            }

            var target = total > 0.002f ? Math.Clamp(1f - calls / total, 0f, 1f) : 1f;
            _share += (target - _share) * 0.5f;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "CallAudioFilter.Poll");
            ReleaseDevice();
            _share = 1f; // не получилось измерить: показываем всё как раньше
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private bool IsCallApp(int processId)
    {
        if (processId <= 0)
            return false;

        if (_isCallApp.TryGetValue(processId, out var known))
            return known;

        var result = false;
        try
        {
            using var process = Process.GetProcessById(processId);
            result = CallApps.Contains(process.ProcessName);
        }
        catch (ArgumentException)
        {
            // процесс уже завершился
        }
        catch (InvalidOperationException)
        {
        }

        if (_isCallApp.Count > 256)
            _isCallApp.Clear();

        _isCallApp[processId] = result;
        return result;
    }

    private void ReleaseDevice()
    {
        _device?.Dispose();
        _device = null;
        _enumerator?.Dispose();
        _enumerator = null;
    }
}
