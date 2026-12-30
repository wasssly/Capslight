using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Capslight.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Capslight.Services;

internal enum TelegramAudio { Silent, Quiet, Shared, Media }

/// <summary>Приложение, которое сейчас выводит звук: громкость и отключение звука у его сессий вместе.</summary>
public sealed record MixerApp(string ProcessName, string Title, string? ExePath, float Volume, bool Muted, bool Active, float Peak);

/// <summary>
/// Микшер громкости по приложениям (сессии Core Audio устройства вывода по умолчанию, через NAudio).
/// Сессии одного процесса объединяются: у браузеров их по одной на вкладку со звуком.
/// Снимок и ползунки используют одни и те же сессии до следующего опроса.
/// </summary>
public static class AudioMixer
{
    private static readonly Dictionary<string, (string Title, string? Path)> Known = new();

    private static readonly Dictionary<string, List<AudioSessionControl>> Sessions = new(StringComparer.OrdinalIgnoreCase);
    private static MMDevice? _device;

    public static void Release()
    {
        foreach (var group in Sessions.Values)
            foreach (var session in group)
                session.Dispose();
        Sessions.Clear();
        _device?.Dispose();
        _device = null;
    }

    public static IReadOnlyList<MixerApp> Snapshot()
    {
        var groups = new Dictionary<string, (float Volume, bool Muted, bool Active, float Peak, int Pid)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            Release();
            using var enumerator = new MMDeviceEnumerator();
            _device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = _device.AudioSessionManager;
            manager.RefreshSessions();

            var sessions = manager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired)
                {
                    session.Dispose();
                    continue;
                }

                var pid = (int)session.GetProcessID;
                var name = ProcessNameOf(pid);
                if (name == null)
                {
                    session.Dispose();
                    continue;
                }

                if (!Sessions.TryGetValue(name, out var groupSessions))
                    Sessions[name] = groupSessions = new();
                groupSessions.Add(session);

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
            Release();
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

    // У звонка обычно есть вход и выход одного процесса. Второй выход может воспроизводить сообщение.
    internal static TelegramAudio ClassifyTelegramAudio(int[] outputs, IEnumerable<int> inputs)
    {
        if (outputs.Length == 0)
            return TelegramAudio.Silent;
        var calls = inputs.ToHashSet();
        return outputs.Any(pid => !calls.Remove(pid)) ? TelegramAudio.Media : TelegramAudio.Shared;
    }

    private static IEnumerable<(int Pid, float Peak)> TelegramSessions(MMDeviceEnumerator enumerator, DataFlow flow)
    {
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (device)
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.State != AudioSessionState.AudioSessionStateActive)
                        continue;

                    var pid = (int)session.GetProcessID;
                    if (string.Equals(ProcessNameOf(pid), "Telegram", StringComparison.OrdinalIgnoreCase))
                        yield return (pid, flow == DataFlow.Render ? session.AudioMeterInformation.MasterPeakValue : 0);
                }
            }
        }
    }

    internal static TelegramAudio ClassifyTelegramPeaks((int Pid, float Peak)[] outputs, IEnumerable<int> inputs)
    {
        // Telegram может держать открытым поток, заполненный нулями, даже после конца сообщения.
        var audible = outputs.Where(s => s.Peak > 0).Select(s => s.Pid).ToArray();
        if (audible.Length == 0)
            return outputs.Length == 0 ? TelegramAudio.Silent : TelegramAudio.Quiet;

        return ClassifyTelegramAudio(audible, inputs);
    }

    internal static TelegramAudio? ReadTelegramAudio()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var outputs = TelegramSessions(enumerator, DataFlow.Render).ToArray();
            if (outputs.Length == 0)
                return TelegramAudio.Silent;

            return ClassifyTelegramPeaks(outputs, TelegramSessions(enumerator, DataFlow.Capture).Select(s => s.Pid));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            Log.Write(ex, "AudioMixer.ReadTelegramAudio");
            return null;
        }
    }

    // У панели микшера собственный кэш сессий на UI-потоке.
    internal static int? AdjustPlayer(string source, float step)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;
            int? result = null;
            for (var i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired)
                    continue;

                var pid = (int)session.GetProcessID;
                var appId = source.Contains('!') ? AppIdOf(pid) : null;
                if (!MatchesPlayer(source, ProcessNameOf(pid), appId))
                    continue;

                var volume = session.SimpleAudioVolume;
                volume.Volume = Math.Clamp(volume.Volume + step, 0, 1);
                result = (int)Math.Round(volume.Volume * 100);
            }
            return result;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            Log.Write(ex, "AudioMixer.AdjustPlayer");
            return null;
        }
    }

    internal static bool MatchesPlayer(string source, string? process, string? appId)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;

        var id = source.Trim();
        if (id.Contains('!') && !string.IsNullOrEmpty(appId))
            return id.Equals(appId, StringComparison.OrdinalIgnoreCase);

        // Общие части идентификатора вроде App и Music не определяют конкретный процесс.
        if (string.IsNullOrWhiteSpace(process))
            return false;

        var name = Path.GetFileName(id);
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        if (name.StartsWith("velopack.", StringComparison.OrdinalIgnoreCase))
            name = name["velopack.".Length..];

        return name.ToLowerInvariant() switch
        {
            "spotifyab.spotifymusic_zpdnekdrzrea0!spotify" => process.Equals("Spotify", StringComparison.OrdinalIgnoreCase),
            "microsoft.zunemusic_8wekyb3d8bbwe!microsoft.zunemusic" =>
                process.Equals("Microsoft.Media.Player", StringComparison.OrdinalIgnoreCase) ||
                process.Equals("Music.UI", StringComparison.OrdinalIgnoreCase),
            "youtube music" => process.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase) ||
                               process.Equals("youtube-music", StringComparison.OrdinalIgnoreCase),
            _ => !name.Contains('!') && process.Equals(name, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string? AppIdOf(int pid)
    {
        var handle = OpenProcess(0x1000, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            var id = new StringBuilder(256);
            var length = id.Capacity;
            return GetApplicationUserModelId(handle, ref length, id) == 0 ? id.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

    public static void SetVolume(string processName, float volume) =>
        Apply(processName, control => control.Volume = Math.Clamp(volume, 0f, 1f));

    public static void SetMuted(string processName, bool muted) =>
        Apply(processName, control => control.Mute = muted);

    private static void Apply(string processName, Action<SimpleAudioVolume> change)
    {
        try
        {
            if (Sessions.TryGetValue(processName, out var sessions))
                foreach (var session in sessions)
                    change(session.SimpleAudioVolume);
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

        if (Known.Count >= 96)
            Known.Remove(Known.Keys.First());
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
