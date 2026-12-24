using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Что играет в приложении YouTube Music: название, исполнитель, обложка (адрес), время и пауза.</summary>
public sealed record YoutubeMusicSong(
    string Title, string Artist, string? ImageUrl, TimeSpan Duration, TimeSpan Position, bool IsPaused, string? VideoId = null);

public enum PlayerCommand
{
    PlayPause,
    Next,
    Previous
}

/// <summary>
/// Локальный сервер плагина «API Server (BETA)» приложения th-ch/youtube-music (порт 26538).
/// При обычной авторизации остров сам просит доступ: приложение один раз спросит разрешение.
/// </summary>
internal static class YoutubeMusicApi
{
    private const string ClientId = "Capslight";
    private static readonly HttpClient ImageClient = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly HttpClient AuthClient = new() { Timeout = TimeSpan.FromMinutes(2) };
    private static readonly object Gate = new();

    private static string? _token;
    private static bool _authorizing;
    private static DateTime _nextAuthAttempt = DateTime.MinValue;
    private static bool _coarse = true;

    /// <summary>Приложение отдаёт время целыми секундами (пока ни разу не пришло дробное значение).</summary>
    public static bool IsCoarse => _coarse;

    private static string Root(AppSettings settings) => $"http://127.0.0.1:{settings.YoutubeMusicPort}";

    public static YoutubeMusicSong? Read(AppSettings settings)
    {
        var (status, body) = Request(HttpMethod.Get, "/song", null, settings);
        if (body == null || status is < 200 or >= 300)
            return null;

        if (string.IsNullOrWhiteSpace(body))
            return null; // приложение ответило пустотой (ещё не загрузилось)

        YoutubeMusicSong? song;
        try
        {
            song = Parse(body);
        }
        catch (JsonException ex)
        {
            Log.Write(ex, "YoutubeMusicApi.Read: ответ не разобрать");
            return null;
        }

        if (song != null && Math.Abs(song.Position.TotalSeconds - Math.Round(song.Position.TotalSeconds)) > 0.001)
            _coarse = false;

        return song;
    }

    // Ответ 401 или 403 значит «нужна авторизация»: просим доступ в фоне, запрос повторится при опросе.
    private static (int Status, string? Body) Request(HttpMethod method, string path, string? json, AppSettings settings)
    {
        string? token;
        lock (Gate)
            token = _token ??= string.IsNullOrEmpty(settings.YoutubeMusicToken) ? null : settings.YoutubeMusicToken;

        try
        {
            var result = LocalHttp.Send(method, Root(settings) + "/api/v1" + path, bearer: token, json: json);
            if (result.Status is 401 or 403)
                BeginAuthorize(settings);

            return result;
        }
        catch
        {
            return (0, null); // приложение закрыто или плагин выключен
        }
    }

    // Первый раз приложение показывает окно с вопросом, поэтому запрос идёт в фоне и с долгим таймаутом.
    private static void BeginAuthorize(AppSettings settings)
    {
        lock (Gate)
        {
            if (_authorizing || DateTime.UtcNow < _nextAuthAttempt)
                return;

            _authorizing = true;
            _nextAuthAttempt = DateTime.UtcNow.AddMinutes(1);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{Root(settings)}/auth/{ClientId}")
                {
                    Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
                };

                using var response = await AuthClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                    return;

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (document.RootElement.TryGetProperty("accessToken", out var token) && token.ValueKind == JsonValueKind.String)
                {
                    lock (Gate)
                        _token = token.GetString();

                    settings.YoutubeMusicToken = _token ?? string.Empty;
                    settings.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex, "YoutubeMusicApi.Authorize");
            }
            finally
            {
                lock (Gate)
                    _authorizing = false;
            }
        });
    }

    internal static YoutubeMusicSong? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(title.GetString()))
        {
            return null;
        }

        string Text(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

        double Number(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

        var paused = root.TryGetProperty("isPaused", out var p) && p.ValueKind == JsonValueKind.True;
        var image = Text("imageSrc");

        return new YoutubeMusicSong(
            title.GetString()!,
            Text("artist"),
            string.IsNullOrWhiteSpace(image) ? null : image,
            TimeSpan.FromSeconds(Math.Max(0, Number("songDuration"))),
            TimeSpan.FromSeconds(Math.Max(0, Number("elapsedSeconds"))),
            paused,
            string.IsNullOrWhiteSpace(Text("videoId")) ? null : Text("videoId"));
    }

    public static bool Seek(TimeSpan position, AppSettings settings) =>
        Request(HttpMethod.Post, "/seek-to",
            "{\"seconds\":" + Math.Max(0, position.TotalSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}",
            settings).Status is >= 200 and < 300;

    public static bool Control(PlayerCommand command, AppSettings settings) =>
        Request(HttpMethod.Post, command switch
        {
            PlayerCommand.Next => "/next",
            PlayerCommand.Previous => "/previous",
            _ => "/toggle-play"
        }, "{}", settings).Status is >= 200 and < 300;

    /// <summary>
    /// Сервер yt3.googleusercontent.com бывает недоступен: пробуем соседние серверы Google, а если не вышло,
    /// миниатюру видео с i.ytimg.com. Это кадр 16:9, поэтому его обрезаем до квадрата.
    /// </summary>
    public static async Task<ImageSource?> LoadCoverAsync(string url, string? videoId = null)
    {
        if (url.StartsWith("//", StringComparison.Ordinal))
            url = "https:" + url;

        var primary = new List<string>();
        if (url.Contains("maxresdefault", StringComparison.Ordinal))
        {
            primary.Add(url);
            primary.Add(url.Replace("maxresdefault", "hqdefault", StringComparison.Ordinal));
        }
        else
        {
            primary.Add(url);
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && (parsed.Host.EndsWith("googleusercontent.com", StringComparison.OrdinalIgnoreCase)
                || parsed.Host.EndsWith("ggpht.com", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var host in new[] { "yt3.ggpht.com", "lh3.googleusercontent.com", "lh4.googleusercontent.com", "lh5.googleusercontent.com" })
            {
                if (!parsed.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
                    primary.Add(new UriBuilder(parsed) { Host = host }.Uri.ToString());
            }
        }

        using var cancel = new CancellationTokenSource();
        var running = primary.Select(c => DownloadAsync(c, cancel.Token)).ToList();

        // Миниатюра видео скачивается параллельно (чтобы не ждать), но берётся только если настоящей обложки нет.
        var fallback = string.IsNullOrWhiteSpace(videoId)
            ? new List<Task<ImageSource?>>()
            : new[] { "hqdefault", "mqdefault" }
                .Select(n => DownloadAsync($"https://i.ytimg.com/vi/{videoId}/{n}.jpg", cancel.Token))
                .ToList();

        while (running.Count > 0)
        {
            var done = await Task.WhenAny(running);
            running.Remove(done);

            var image = await done;
            if (image != null)
            {
                cancel.Cancel(); // остальные попытки больше не нужны
                return image;
            }
        }

        while (fallback.Count > 0)
        {
            var done = await Task.WhenAny(fallback);
            fallback.Remove(done);

            var image = await done;
            if (image != null)
            {
                Log.Write($"YoutubeMusicApi: настоящая обложка недоступна, взята миниатюра видео ({url})");
                cancel.Cancel();
                return image;
            }
        }

        Log.Write($"YoutubeMusicApi: обложка не скачалась ни с одного адреса ({url})");
        return null;
    }

    private static async Task<ImageSource?> DownloadAsync(string candidate, CancellationToken cancel)
    {
        try
        {
            var bytes = await ImageClient.GetByteArrayAsync(candidate, cancel);
            Log.Write($"YoutubeMusicApi: обложка скачана, {bytes.Length} байт ({candidate})");
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 512;
            image.StreamSource = new System.IO.MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return ToSquare(image);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null; // другая попытка уже скачала обложку
        }
        catch (Exception ex)
        {
            Log.Write(ex, "YoutubeMusicApi.LoadCover " + new Uri(candidate).Host);
            return null;
        }
    }

    // Убираем широкие чёрные полосы (квадратная обложка внутри кадра 16:9) и обрезаем по центру.
    private static ImageSource ToSquare(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = converted.PixelWidth, height = converted.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        bool Dark(int x, int y)
        {
            var i = y * stride + x * 4;
            return pixels[i] <= 24 && pixels[i + 1] <= 24 && pixels[i + 2] <= 24;
        }

        bool RowDark(int y, int from, int to)
        {
            for (var x = from; x < to; x += 2)
            {
                if (!Dark(x, y))
                    return false;
            }

            return true;
        }

        bool ColumnDark(int x, int from, int to)
        {
            for (var y = from; y < to; y += 2)
            {
                if (!Dark(x, y))
                    return false;
            }

            return true;
        }

        int top = 0, bottom = height, left = 0, right = width;
        while (top < height / 2 && RowDark(top, 0, width)) top++;
        while (bottom > height / 2 && RowDark(bottom - 1, 0, width)) bottom--;
        while (left < width / 2 && ColumnDark(left, top, bottom)) left++;
        while (right > width / 2 && ColumnDark(right - 1, top, bottom)) right--;

        // Полосы в несколько пикселей не трогаем: это могла быть тёмная картинка с тёмным краем.
        if (top + (height - bottom) < height * 0.04) { top = 0; bottom = height; }
        if (left + (width - right) < width * 0.04) { left = 0; right = width; }

        int cropWidth = right - left, cropHeight = bottom - top;
        var side = Math.Min(cropWidth, cropHeight);
        if (side < 16)
            return source;

        var x0 = left + (cropWidth - side) / 2;
        var y0 = top + (cropHeight - side) / 2;
        if (side == width && side == height)
            return source;

        var cropped = new CroppedBitmap(source, new System.Windows.Int32Rect(x0, y0, side, side));
        cropped.Freeze();
        return cropped;
    }
}
