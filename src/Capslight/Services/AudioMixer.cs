using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Capslight.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Capslight.Services;

/// <summary>Приложение, которое сейчас выводит звук: громкость и отключение звука у его сессий вместе.</summary>
public sealed record MixerApp(string ProcessName, string Title, string? ExePath, float Volume, bool Muted, bool Active, float Peak);

/// <summary>
/// Микшер громкости по приложениям (сессии Core Audio устройства вывода по умолчанию, через NAudio).
/// Сессии одного процесса объединяются: у браузеров их по одной на вкладку со звуком.
/// Вызывается из потока интерфейса раз в секунду; каждый вызов открывает устройство заново, поэтому ничего не держит.
/// </summary>
public static class AudioMixer
{
    private static readonly Dictionary<string, (string Title, string? Path)> Known = new();

    public static IReadOnlyList<MixerApp> Snapshot()
    {
        var groups = new Dictionary<string, (float Volume, bool Muted, bool Active, float Peak, int Pid)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = device.AudioSessionManager;
            manager.RefreshSessions();

            var sessions = manager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired)
                    continue;

                var pid = (int)session.GetProcessID;
                var name = ProcessNameOf(pid);
                if (name == null)
                    continue;

                var volume = session.SimpleAudioVolume.Volume;
                var muted = session.SimpleAudioVolume.Mute;
                var active = session.State == AudioSessionState.AudioSessionStateActive;
                var peak = session.AudioMeterInformation.MasterPeakValue;

                groups[name] = groups.TryGetValue(name, out var group)
                    ? (Math.Max(group.Volume, volume), group.Muted && muted, group.Active || active, Math.Max(group.Peak, peak), group.Pid)
                    : (volume, muted, active, peak, pid);
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AudioMixer.Snapshot");
            return Array.Empty<MixerApp>();
        }

        return groups
            .Select(pair =>
            {
                var (title, path) = Describe(pair.Key, pair.Value.Pid);
                return new MixerApp(pair.Key, title, path, pair.Value.Volume, pair.Value.Muted, pair.Value.Active, pair.Value.Peak);
            })
            // Порядок постоянный (по названию): раньше программы сортировались по громкости звука в данный момент
            // и прыгали вверх и вниз.
            .OrderBy(app => app.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void SetVolume(string processName, float volume) =>
        Apply(processName, control => control.Volume = Math.Clamp(volume, 0f, 1f));

    public static void SetMuted(string processName, bool muted) =>
        Apply(processName, control => control.Mute = muted);

    private static void Apply(string processName, Action<SimpleAudioVolume> change)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = device.AudioSessionManager;
            manager.RefreshSessions();

            var sessions = manager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (!session.IsSystemSoundsSession
                    && string.Equals(ProcessNameOf((int)session.GetProcessID), processName, StringComparison.OrdinalIgnoreCase))
                {
                    change(session.SimpleAudioVolume);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AudioMixer.Apply");
        }
    }

    private static string? ProcessNameOf(int pid)
    {
        if (pid <= 0)
            return null;

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null; // процесс уже завершился
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Читаемое имя из свойств exe («Google Chrome», а не «chrome») и путь для значка; запоминается по имени процесса.
    private static (string Title, string? Path) Describe(string processName, int pid)
    {
        if (Known.TryGetValue(processName, out var known))
            return known;

        var path = ExePathOf(pid);
        var title = processName;
        if (path != null)
        {
            try
            {
                var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description))
                    title = description.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // имя процесса остаётся запасным вариантом
            }
        }

        return Known[processName] = (title, path);
    }

    private static string? ExePathOf(int pid)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
