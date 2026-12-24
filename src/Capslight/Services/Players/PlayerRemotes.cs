using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Позиция и длительность, как их сообщил сам плеер. CanSeek: принимает перемотку;
/// Coarse: время округлено до секунды.
/// </summary>
public sealed record RemoteState(TimeSpan Position, TimeSpan Duration, bool CanSeek = true, bool Coarse = false);

/// <summary>
/// Управление плеером через его собственный интерфейс: точная позиция, длительность, перемотка.
/// Общего способа в Windows нет, поэтому на каждый плеер свой адаптер.
/// </summary>
internal abstract class PlayerRemote
{
    private DateTime _retryAfter = DateTime.MinValue;

    // Интерфейс в плеере, скорее всего, выключен: после неудачи молчим несколько секунд.
    protected virtual bool BacksOffAfterFailure => false;

    public abstract bool Handles(string processName);

    /// <summary>
    /// Подходит ли плеер к идентификатору приложения из медиасессии (Lumisense.exe, org.videolan.vlc):
    /// по умолчанию по любой из частей идентификатора, как по имени процесса.
    /// </summary>
    public virtual bool HandlesAppId(string appId) => ProcessNameCandidates(appId).Any(Handles);

    // В идентификаторе приложения спрятано имя процесса: «Lumisense.exe», «velopack.Lumisense».
    internal static IEnumerable<string> ProcessNameCandidates(string appId)
    {
        var id = appId.Trim();
        yield return Path.GetFileNameWithoutExtension(id);

        foreach (var part in id.Split('.', '!', '\\', '/', '_'))
        {
            if (part.Length > 2 && !part.Equals("exe", StringComparison.OrdinalIgnoreCase))
                yield return part;
        }
    }

    protected abstract RemoteState? ReadCore(int processId, AppSettings settings);

    protected abstract bool SeekCore(int processId, TimeSpan position, AppSettings settings);

    public RemoteState? Read(int processId, AppSettings settings)
    {
        if (DateTime.UtcNow < _retryAfter)
            return null;

        RemoteState? state = null;
        try
        {
            state = ReadCore(processId, settings);
        }
        catch
        {
            // плеер закрылся или не отвечает: считаем, что данных нет
        }

        if (state == null && BacksOffAfterFailure)
            _retryAfter = DateTime.UtcNow.AddSeconds(10);

        return state is { Duration.Ticks: > 0 } ? state : null;
    }

    protected virtual TimeSpan? SeekFromClock(int processId, TimeSpan current, TimeSpan target) => null;

    public TimeSpan? Seek(int processId, TimeSpan current, TimeSpan position, AppSettings settings)
    {
        try
        {
            return SeekCore(processId, position, settings) ? position : SeekFromClock(processId, current, position);
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"{GetType().Name}.Seek");
            return null;
        }
    }

    protected static bool NameIs(string processName, params string[] names) =>
        names.Any(n => string.Equals(processName, n, StringComparison.OrdinalIgnoreCase));
}

internal static class PlayerRemotes
{
    private static readonly PlayerRemote[] All =
    {
        new AimpRemote(), new PotPlayerRemote(), new WinampRemote(), new VlcRemote(),
        new MpcRemote(), new FoobarRemote(), new MpvRemote(), new LumisenseRemote(), new YoutubeMusicRemote()
    };

    public static PlayerRemote? For(string processName) => All.FirstOrDefault(r => r.Handles(processName));

    public static PlayerRemote? ForAppId(string appId) =>
        string.IsNullOrWhiteSpace(appId) ? null : All.FirstOrDefault(r => r.HandlesAppId(appId));

    /// <summary>Запущенный процесс приложения по идентификатору из медиасессии; 0, если не нашли.</summary>
    public static int FindProcessId(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return 0;

        foreach (var name in PlayerRemote.ProcessNameCandidates(appId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var found = System.Diagnostics.Process.GetProcessesByName(name);
                if (found.Length > 0)
                    return found[0].Id;
            }
            catch
            {
                // имя без процесса: пробуем следующее
            }
        }

        return 0;
    }
}

/// <summary>Сообщения окнам чужих программ: с таймаутом, чтобы зависший плеер не подвесил остров.</summary>
internal static class WindowMessages
{
    private const uint AbortIfHung = 0x0002;
    private const uint TimeoutMs = 250;
    public const uint User = 0x0400;

    public static IntPtr Find(string className) => FindWindowW(className, null);

    public static bool TrySend(IntPtr window, uint message, long wParam, long lParam, out long result)
    {
        result = 0;
        if (window == IntPtr.Zero)
            return false;

        if (SendMessageTimeoutW(window, message, new IntPtr(wParam), new IntPtr(lParam), AbortIfHung, TimeoutMs, out var returned) == IntPtr.Zero)
            return false;

        result = returned.ToInt64();
        return true;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);
}

/// <summary>Короткие запросы к веб-интерфейсам плееров на этом же компьютере.</summary>
internal static class LocalHttp
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMilliseconds(700) };

    /// <summary>Запрос с кодом ответа; бросает исключение, если плеер недоступен.</summary>
    public static (int Status, string? Body) Send(
        HttpMethod method, string url, string? basicPassword = null, string? bearer = null, string? json = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (basicPassword != null)
            request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + basicPassword)));
        else if (bearer != null)
            request.Headers.Authorization = new("Bearer", bearer);

        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = Client.Send(request);
        var body = response.IsSuccessStatusCode ? response.Content.ReadAsStringAsync().GetAwaiter().GetResult() : null;
        return ((int)response.StatusCode, body);
    }

    public static string? Get(string url, string? basicPassword = null) =>
        Send(HttpMethod.Get, url, basicPassword).Body;

    public static bool PostJson(string url, string json) =>
        Send(HttpMethod.Post, url, json: json).Status is >= 200 and < 300;
}

/// <summary>AIMP: окно AIMP2_RemoteInfo и сообщения WM_AIMP_PROPERTY. Ничего включать не нужно.</summary>
internal sealed class AimpRemote : PlayerRemote
{
    private const string WindowClass = "AIMP2_RemoteInfo";
    private const uint WmAimpProperty = WindowMessages.User + 0x77;
    private const int Get = 0, Set = 1;
    private const int Position = 0x20, Duration = 0x30;

    public override bool Handles(string processName) => NameIs(processName, "AIMP");

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var window = WindowMessages.Find(WindowClass);
        if (!WindowMessages.TrySend(window, WmAimpProperty, Duration | Get, 0, out var duration)
            || !WindowMessages.TrySend(window, WmAimpProperty, Position | Get, 0, out var position))
        {
            return null;
        }

        return new RemoteState(TimeSpan.FromMilliseconds(position), TimeSpan.FromMilliseconds(duration));
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        WindowMessages.TrySend(WindowMessages.Find(WindowClass), WmAimpProperty, Position | Set,
            (long)Math.Max(0, position.TotalMilliseconds), out _);
}

/// <summary>PotPlayer: сообщения WM_USER окну плеера (позиция, длительность, перемотка в миллисекундах).</summary>
internal sealed class PotPlayerRemote : PlayerRemote
{
    private const long GetTotalTime = 0x5002, GetCurrentTime = 0x5004, SetCurrentTime = 0x5005;
    private static readonly string[] Classes = { "PotPlayer64", "PotPlayer" };

    public override bool Handles(string processName) =>
        processName.StartsWith("PotPlayer", StringComparison.OrdinalIgnoreCase);

    private static IntPtr Window() =>
        Classes.Select(WindowMessages.Find).FirstOrDefault(w => w != IntPtr.Zero);

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var window = Window();
        if (!WindowMessages.TrySend(window, WindowMessages.User, GetTotalTime, 0, out var total)
            || !WindowMessages.TrySend(window, WindowMessages.User, GetCurrentTime, 0, out var current))
        {
            return null;
        }

        return new RemoteState(TimeSpan.FromMilliseconds(current), TimeSpan.FromMilliseconds(total));
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        WindowMessages.TrySend(Window(), WindowMessages.User, SetCurrentTime, (long)Math.Max(0, position.TotalMilliseconds), out _);
}

/// <summary>Winamp: IPC_GETOUTPUTTIME и IPC_JUMPTOTIME (окно «Winamp v1.x»). Ничего включать не нужно.</summary>
internal sealed class WinampRemote : PlayerRemote
{
    private const string WindowClass = "Winamp v1.x";
    private const long GetOutputTime = 105, JumpToTime = 106;

    public override bool Handles(string processName) => NameIs(processName, "winamp");

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var window = WindowMessages.Find(WindowClass);

        // Режим 0 даёт позицию в миллисекундах, режим 1 длину трека в секундах; -1, если ничего не играет.
        if (!WindowMessages.TrySend(window, WindowMessages.User, 0, GetOutputTime, out var position)
            || !WindowMessages.TrySend(window, WindowMessages.User, 1, GetOutputTime, out var length)
            || position < 0 || length <= 0)
        {
            return null;
        }

        return new RemoteState(TimeSpan.FromMilliseconds(position), TimeSpan.FromSeconds(length));
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        WindowMessages.TrySend(WindowMessages.Find(WindowClass), WindowMessages.User,
            (long)Math.Max(0, position.TotalMilliseconds), JumpToTime, out var result) && result != -1;
}

/// <summary>VLC: веб-интерфейс, нужен пароль; порт и пароль в settings.json.</summary>
internal sealed class VlcRemote : PlayerRemote
{
    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) => NameIs(processName, "vlc");

    internal static RemoteState? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("length", out var length) || !root.TryGetProperty("time", out var time))
            return null;

        return new RemoteState(TimeSpan.FromSeconds(time.GetDouble()), TimeSpan.FromSeconds(length.GetDouble()));
    }

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        if (string.IsNullOrEmpty(settings.VlcPassword))
            return null;

        var json = LocalHttp.Get($"http://127.0.0.1:{settings.VlcPort}/requests/status.json", settings.VlcPassword);
        return json == null ? null : Parse(json);
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        !string.IsNullOrEmpty(settings.VlcPassword)
        && LocalHttp.Get($"http://127.0.0.1:{settings.VlcPort}/requests/status.json?command=seek&val={(int)position.TotalSeconds}",
            settings.VlcPassword) != null;
}

internal sealed partial class MpcRemote : PlayerRemote
{
    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) =>
        NameIs(processName, "mpc-hc64", "mpc-hc", "mpc-be64", "mpc-be");

    [GeneratedRegex("id=\"(position|duration)\">(\\d+)<")]
    private static partial Regex VariableRegex();

    internal static RemoteState? Parse(string html)
    {
        long? position = null, duration = null;
        foreach (Match match in VariableRegex().Matches(html))
        {
            if (match.Groups[1].Value == "position")
                position = long.Parse(match.Groups[2].Value);
            else
                duration = long.Parse(match.Groups[2].Value);
        }

        return position is { } p && duration is { } d
            ? new RemoteState(TimeSpan.FromMilliseconds(p), TimeSpan.FromMilliseconds(d))
            : null;
    }

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var html = LocalHttp.Get($"http://127.0.0.1:{settings.MpcPort}/variables.html");
        return html == null ? null : Parse(html);
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        LocalHttp.Get($"http://127.0.0.1:{settings.MpcPort}/command.html?wm_command=-1&position={position:hh\\:mm\\:ss}") != null;
}

/// <summary>foobar2000: HTTP-интерфейс плагина beefweb (порт по умолчанию 8880). Плагин ставится отдельно.</summary>
internal sealed class FoobarRemote : PlayerRemote
{
    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) => NameIs(processName, "foobar2000");

    internal static RemoteState? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("player", out var player)
            || !player.TryGetProperty("activeItem", out var item)
            || !item.TryGetProperty("position", out var position)
            || !item.TryGetProperty("duration", out var duration)
            || position.ValueKind != JsonValueKind.Number
            || duration.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return new RemoteState(TimeSpan.FromSeconds(position.GetDouble()), TimeSpan.FromSeconds(duration.GetDouble()));
    }

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var json = LocalHttp.Get($"http://127.0.0.1:{settings.FoobarPort}/api/player");
        return json == null ? null : Parse(json);
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        LocalHttp.PostJson($"http://127.0.0.1:{settings.FoobarPort}/api/player",
            "{\"position\":" + position.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}");
}

/// <summary>mpv: JSON IPC через именованный канал; запускать с --input-ipc-server=\\.\pipe\mpv.</summary>
internal sealed class MpvRemote : PlayerRemote
{
    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) => NameIs(processName, "mpv");

    // Ответ вида {"data":12.3,"error":"success"}.
    internal static double? ParseNumber(string line)
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        return root.TryGetProperty("error", out var error) && error.GetString() == "success"
               && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Number
            ? data.GetDouble()
            : null;
    }

    private static NamedPipeClientStream Connect(AppSettings settings)
    {
        var pipe = new NamedPipeClientStream(".", settings.MpvPipeName, PipeDirection.InOut);
        pipe.Connect(200);
        return pipe;
    }

    // Среди ответов приходят и события mpv: ждём строку с нашим номером запроса.
    private static string? Ask(StreamReader reader, StreamWriter writer, int id, string command)
    {
        writer.WriteLine("{\"command\":" + command + ",\"request_id\":" + id + "}");
        writer.Flush();

        for (var i = 0; i < 20; i++)
        {
            var line = reader.ReadLine();
            if (line == null)
                return null;

            if (line.Contains("\"request_id\":" + id))
                return line;
        }

        return null;
    }

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        using var pipe = Connect(settings);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe);

        var duration = Ask(reader, writer, 1, "[\"get_property\",\"duration\"]");
        var position = Ask(reader, writer, 2, "[\"get_property\",\"time-pos\"]");
        if (duration == null || position == null)
            return null;

        return ParseNumber(duration) is { } d && ParseNumber(position) is { } p
            ? new RemoteState(TimeSpan.FromSeconds(p), TimeSpan.FromSeconds(d))
            : null;
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings)
    {
        using var pipe = Connect(settings);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe);

        var seconds = position.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return Ask(reader, writer, 3, "[\"set_property\",\"time-pos\"," + seconds + "]") != null;
    }
}

/// <summary>Приложение YouTube Music (th-ch): локальный API, см. YoutubeMusicApi.</summary>
internal sealed class YoutubeMusicRemote : PlayerRemote
{
    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) => NameIs(processName, "YouTube Music", "youtube-music");

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        var song = YoutubeMusicApi.Read(settings);
        return song == null ? null : new RemoteState(song.Position, song.Duration, Coarse: YoutubeMusicApi.IsCoarse);
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings) =>
        YoutubeMusicApi.Seek(position, settings);
}
