using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Синхронный текст песен с lrclib.net. Единственный сетевой запрос приложения:
/// туда уходят название трека, исполнитель и длительность.
/// </summary>
public sealed partial class LyricsService
{
    private static readonly HttpClient Http = CreateClient();

    private readonly Dictionary<string, IReadOnlyList<LyricLine>> _cache = new();

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*(feat|ft\.|with|remaster|version|edit|live|mix|radio)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketNoiseRegex();

    [GeneratedRegex(@"\s+-\s+.*(remaster|version|edit|live|mix|radio).*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashNoiseRegex();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(7) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Capslight/0.3");
        return client;
    }

    /// <summary>Строки с таймкодами. Пустой список, если текста нет или он не синхронный.</summary>
    public async Task<IReadOnlyList<LyricLine>> GetAsync(
        string title, string artist, TimeSpan duration, CancellationToken cancellation)
    {
        var key = $"{artist}|{title}".ToLowerInvariant();
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var hit))
                return hit;
        }

        var cleanTitle = CleanTitle(title);
        var cleanArtist = CleanArtist(artist);
        IReadOnlyList<LyricLine> lines = Array.Empty<LyricLine>();
        var completed = false;

        try
        {
            var url = "https://lrclib.net/api/get"
                      + $"?track_name={Uri.EscapeDataString(cleanTitle)}"
                      + $"&artist_name={Uri.EscapeDataString(cleanArtist)}";

            if (duration > TimeSpan.FromSeconds(5))
                url += $"&duration={(int)Math.Round(duration.TotalSeconds)}";

            using (var response = await Http.GetAsync(url, cancellation))
            {
                completed = response.IsSuccessStatusCode || (int)response.StatusCode == 404;
                if (response.IsSuccessStatusCode)
                    lines = ParseSynced(await response.Content.ReadAsStringAsync(cancellation));
            }

            if (lines.Count == 0)
            {
                var searchUrl = "https://lrclib.net/api/search"
                                + $"?track_name={Uri.EscapeDataString(cleanTitle)}"
                                + $"&artist_name={Uri.EscapeDataString(cleanArtist)}";

                using var response = await Http.GetAsync(searchUrl, cancellation);
                if (response.IsSuccessStatusCode)
                {
                    completed = true;
                    lines = ParseSearch(await response.Content.ReadAsStringAsync(cancellation), duration);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "LyricsService.GetAsync");
        }

        if (completed)
        {
            lock (_cache)
            {
                if (_cache.Count > 64)
                    _cache.Clear();

                _cache[key] = lines;
            }
        }

        return lines;
    }

    private static IReadOnlyList<LyricLine> ParseSynced(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ExtractSynced(document.RootElement);
    }

    private static IReadOnlyList<LyricLine> ParseSearch(string json, TimeSpan duration)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<LyricLine>();

        IReadOnlyList<LyricLine> best = Array.Empty<LyricLine>();
        var bestDelta = double.MaxValue;

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var lines = ExtractSynced(item);
            if (lines.Count == 0)
                continue;

            var delta = 0.0;
            if (duration > TimeSpan.Zero
                && item.TryGetProperty("duration", out var length)
                && length.ValueKind == JsonValueKind.Number)
            {
                delta = Math.Abs(length.GetDouble() - duration.TotalSeconds);
            }

            if (delta < bestDelta)
            {
                best = lines;
                bestDelta = delta;
            }
        }

        // Если длительность сильно расходится, это скорее другая версия трека.
        return duration > TimeSpan.Zero && bestDelta > 8 ? Array.Empty<LyricLine>() : best;
    }

    private static IReadOnlyList<LyricLine> ExtractSynced(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("syncedLyrics", out var synced)
            && synced.ValueKind == JsonValueKind.String)
        {
            return LrcParser.Parse(synced.GetString());
        }

        return Array.Empty<LyricLine>();
    }

    internal static string CleanTitle(string title)
    {
        var value = BracketNoiseRegex().Replace(title, string.Empty);
        value = DashNoiseRegex().Replace(value, string.Empty);
        return value.Trim();
    }

    internal static string CleanArtist(string artist)
    {
        var separators = new[] { ",", " & ", " feat", " ft.", " x " };
        var cut = artist.Length;

        foreach (var separator in separators)
        {
            var index = artist.IndexOf(separator, StringComparison.OrdinalIgnoreCase);
            if (index > 0)
                cut = Math.Min(cut, index);
        }

        return artist[..cut].Trim();
    }
}
