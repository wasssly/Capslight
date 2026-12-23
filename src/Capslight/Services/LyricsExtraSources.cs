using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Дополнительные источники синхронных текстов (по образцу Lumisense): LRCMUX (совместим с LRCLIB), Deezer и Kugou.
/// Нужны для треков, которых нет в LRCLIB, прежде всего русских. Каждый источник отвечает за себя: сбой или медленный
/// ответ превращается в пустой список и не мешает остальным. Только HTTPS. Название и исполнитель трека уходят на
/// сервер источника, поэтому всё выключается одной настройкой.
/// </summary>
internal static class LyricsExtraSources
{
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(7);
    private static readonly HttpClient Http = CreateClient();

    // Deezer: анонимный токен живёт недолго, берём его заново раз в пять минут.
    private static readonly SemaphoreSlim DeezerTokenLock = new(1, 1);
    private static string? _deezerToken;
    private static DateTime _deezerTokenUntil;

    private const string DeezerQuery = "query GetLyrics($trackId: String!) { track(trackId: $trackId) { id lyrics { text "
                                       + "synchronizedWordByWordLines { start end words { start end word } } "
                                       + "synchronizedLines { lrcTimestamp line milliseconds duration } } } }";

    /// <summary>Спросить все дополнительные источники сразу и собрать кандидатов.</summary>
    public static async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        string title, string artist, CancellationToken cancellation)
    {
        var tasks = new[]
        {
            Guard("Deezer", token => DeezerAsync(title, artist, token), cancellation),
            Guard("Kugou", token => KugouAsync(title, artist, token), cancellation),
            Guard("LRCMUX", token => LrcMuxAsync(title, artist, token), cancellation)
        };

        return (await Task.WhenAll(tasks)).SelectMany(list => list).ToList();
    }

    private static async Task<IReadOnlyList<LyricsCandidate>> Guard(
        string name, Func<CancellationToken, Task<IReadOnlyList<LyricsCandidate>>> load, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(SourceTimeout);
        try
        {
            return await load(timeout.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or JsonException
                                       or FormatException or InvalidOperationException)
        {
            Log.Write($"Источник текстов {name} недоступен: {ex.Message}");
            return Array.Empty<LyricsCandidate>();
        }
    }

    // ---- LRCMUX: тот же формат ответа, что у LRCLIB ----
    private static async Task<IReadOnlyList<LyricsCandidate>> LrcMuxAsync(string title, string artist, CancellationToken token)
    {
        var url = "https://lrcmux.dev/api/get?track_name=" + Uri.EscapeDataString(title)
                  + (artist.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(artist) : string.Empty);
        using var response = await Http.GetAsync(url, token);
        if (!response.IsSuccessStatusCode)
            return Array.Empty<LyricsCandidate>();

        return LyricsService.ParseCandidates(await response.Content.ReadAsStringAsync(token), "LRCMUX");
    }

    // ---- Deezer: поиск, затем GraphQL с текстом по строкам ----
    private static async Task<IReadOnlyList<LyricsCandidate>> DeezerAsync(string title, string artist, CancellationToken token)
    {
        var jwt = await DeezerTokenAsync(token);
        if (jwt == null)
            return Array.Empty<LyricsCandidate>();

        var query = artist.Length > 0 ? $"{artist} {title}" : title;
        var search = await Http.GetStringAsync(
            "https://api.deezer.com/2.0/search?limit=5&q=" + Uri.EscapeDataString(query), token);

        var tracks = new List<(long Id, string Title, string Artist, double Duration)>();
        using (var document = JsonDocument.Parse(search))
        {
            if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray().Take(3))
                {
                    if (!item.TryGetProperty("id", out var id) || !id.TryGetInt64(out var trackId))
                        continue;

                    var name = Text(item, "title");
                    var singer = item.TryGetProperty("artist", out var artistNode) ? Text(artistNode, "name") : string.Empty;
                    var seconds = item.TryGetProperty("duration", out var length) && length.TryGetDouble(out var d) ? d : 0;
                    tracks.Add((trackId, name, singer, seconds));
                }
            }
        }

        var loaded = await Task.WhenAll(tracks.Select(track => DeezerLyricsAsync(jwt, track, token)));
        return loaded.OfType<LyricsCandidate>().ToList();
    }

    private static async Task<string?> DeezerTokenAsync(CancellationToken token)
    {
        await DeezerTokenLock.WaitAsync(token);
        try
        {
            if (_deezerToken != null && DateTime.UtcNow < _deezerTokenUntil)
                return _deezerToken;

            var json = await Http.GetStringAsync("https://auth.deezer.com/login/anonymous?jo=p&rto=c", token);
            using var document = JsonDocument.Parse(json);
            var jwt = Text(document.RootElement, "jwt");
            if (jwt.Length == 0)
                return null;

            _deezerToken = jwt;
            _deezerTokenUntil = DateTime.UtcNow.AddMinutes(5);
            return jwt;
        }
        finally
        {
            DeezerTokenLock.Release();
        }
    }

    private static async Task<LyricsCandidate?> DeezerLyricsAsync(
        string jwt, (long Id, string Title, string Artist, double Duration) track, CancellationToken token)
    {
        var body = JsonSerializer.Serialize(new
        {
            operationName = "GetLyrics",
            variables = new { trackId = track.Id.ToString(CultureInfo.InvariantCulture) },
            query = DeezerQuery
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://pipe.deezer.com/api")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + jwt);

        using var response = await Http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
            return null;

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("track", out var node) || node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty("lyrics", out var lyrics) || lyrics.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var timed = new List<(double Seconds, string Text)>();
        if (lyrics.TryGetProperty("synchronizedLines", out var lines) && lines.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in lines.EnumerateArray())
            {
                var text = Text(line, "line");
                if (text.Length > 0 && line.TryGetProperty("milliseconds", out var ms) && ms.TryGetDouble(out var value))
                    timed.Add((value / 1000.0, text));
            }
        }

        if (timed.Count < 2)
            return null;

        return new LyricsCandidate(track.Title, track.Artist, track.Duration, ToLines(timed), "Deezer");
    }

    // ---- Kugou: поиск песни, поиск текста по хешу, загрузка LRC в base64 ----
    private static async Task<IReadOnlyList<LyricsCandidate>> KugouAsync(string title, string artist, CancellationToken token)
    {
        var mainArtist = LyricsMatcher.SplitArtists(artist).FirstOrDefault() ?? string.Empty;
        var songs = await KugouSongsAsync(mainArtist.Length == 0 ? title : $"{mainArtist} {title}", token);
        if (songs.Count == 0 && mainArtist.Length > 0)
            songs = await KugouSongsAsync(title, token);

        var loaded = await Task.WhenAll(songs.Take(3).Select(song => KugouLyricsAsync(song, token)));
        return loaded.OfType<LyricsCandidate>().ToList();
    }

    private static async Task<List<(string Hash, string Title, string Artist, double Duration)>> KugouSongsAsync(
        string keyword, CancellationToken token)
    {
        var json = await Http.GetStringAsync(
            "https://mobilecdn.kugou.com/api/v3/search/song?format=json&page=1&pagesize=10&showtype=1&keyword="
            + Uri.EscapeDataString(keyword), token);

        var songs = new List<(string, string, string, double)>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in info.EnumerateArray())
            {
                var hash = Text(item, "hash");
                var name = Text(item, "songname");
                if (hash.Length == 0 || name.Length == 0)
                    continue;

                var seconds = item.TryGetProperty("duration", out var length) && length.TryGetDouble(out var d) ? d : 0;
                songs.Add((hash, name, Text(item, "singername"), seconds));
            }
        }

        return songs;
    }

    private static async Task<LyricsCandidate?> KugouLyricsAsync(
        (string Hash, string Title, string Artist, double Duration) song, CancellationToken token)
    {
        var keyword = song.Artist.Length == 0 ? song.Title : $"{song.Artist} - {song.Title}";
        var search = await Http.GetStringAsync(
            "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" + Uri.EscapeDataString(keyword)
            + "&hash=" + Uri.EscapeDataString(song.Hash) + "&timelength=" + (long)Math.Round(song.Duration * 1000), token);

        string? id = null, accessKey = null;
        using (var document = JsonDocument.Parse(search))
        {
            if (document.RootElement.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
            {
                foreach (var candidate in candidates.EnumerateArray())
                {
                    id = Text(candidate, "id");
                    accessKey = Text(candidate, "accesskey");
                    if (id.Length > 0 && accessKey.Length > 0)
                        break;

                    id = accessKey = null;
                }
            }
        }

        if (id == null || accessKey == null)
            return null;

        var download = await Http.GetStringAsync(
            "https://lyrics.kugou.com/download?ver=1&client=pc&fmt=lrc&charset=utf8&id=" + Uri.EscapeDataString(id)
            + "&accesskey=" + Uri.EscapeDataString(accessKey), token);

        using var content = JsonDocument.Parse(download);
        var encoded = Text(content.RootElement, "content");
        if (encoded.Length == 0)
            return null;

        var lrc = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)).TrimStart('\uFEFF');
        var lines = LrcParser.Parse(lrc);
        return lines.Count < 2 ? null : new LyricsCandidate(song.Title, song.Artist, song.Duration, lines, "Kugou");
    }

    // ---- общее ----
    private static IReadOnlyList<LyricLine> ToLines(List<(double Seconds, string Text)> timed)
    {
        var builder = new StringBuilder();
        foreach (var (seconds, text) in timed.OrderBy(line => line.Seconds))
        {
            var time = TimeSpan.FromSeconds(seconds);
            builder.Append('[').Append(((int)time.TotalMinutes).ToString("00", CultureInfo.InvariantCulture))
                .Append(':').Append(time.Seconds.ToString("00", CultureInfo.InvariantCulture))
                .Append('.').Append((time.Milliseconds / 10).ToString("00", CultureInfo.InvariantCulture))
                .Append(']').Append(text).Append('\n');
        }

        return LrcParser.Parse(builder.ToString());
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString())?.Trim() ?? string.Empty
            : string.Empty;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Capslight/0.3");
        return client;
    }
}
