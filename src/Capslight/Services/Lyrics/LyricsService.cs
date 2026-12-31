using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Один вариант текста: откуда он и строки с таймкодами.</summary>
public sealed record LyricsVariant(string Source, IReadOnlyList<LyricLine> Lines);

/// <summary>
/// Поиск синхронных текстов передаёт LRCLIB название трека, исполнителя и длительность.
/// При включённых дополнительных источниках название и исполнитель передаются и им.
/// </summary>
public sealed partial class LyricsService
{
    private static readonly HttpClient Http = CreateClient();

    // «Автор : Имя», «作曲 : Имя», «Synced by …»: служебные строки, которыми часть баз начинает и заканчивает текст.
    [GeneratedRegex(
        @"^\s*(?:作词|作詞|作曲|词|詞|曲|编曲|編曲|制作人|製作人|混音|母带|母帶|演唱|歌手|原唱|"
        + @"lyrics?(?:\s+by)?|words?(?:\s+by)?|music(?:\s+by)?|composer|composed\s+by|lyricist|written\s+by|"
        + @"arrange(?:r|d)?(?:\s+by)?|producer|produced\s+by|mix(?:ed)?\s+by|master(?:ed)?(?:\s+by)?)\s*[:：]"
        + @"|^\s*(?:(?:lyrics?|lrc|subtitles?)\s+)?(?:sync(?:ed|hronized)?|timed|timing|transcribed|translated|aligned)\s+by\b"
        + @"|^\s*(?:синхронизирован\w*|тайминг|субтитры|перевод\s+песни)\s*(?:[:：\-–—]|от\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex CreditLineRegex();

    // «[Chorus]», «[Куплет 1]», «(Intro)»: пометки частей песни, не слова.
    [GeneratedRegex(
        @"^\s*[\[\(【（]\s*(?:intro|outro|verse|pre[\s-]?chorus|chorus|hook|refrain|bridge|interlude|instrumental|solo|break|"
        + @"куплет|припев|проигрыш|бридж|интро|аутро|вступление|переход|инструментал|соло)"
        + @"(?:[\s\-–]*\d+)?[^\]\)】）]*[\]\)】）]\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex SectionMarkerRegex();

    private readonly Dictionary<string, IReadOnlyList<LyricsVariant>> _cache = new();

    /// <summary>Разрешены ли дополнительные источники (Deezer, Kugou, LRCMUX); читается при каждом поиске.</summary>
    public Func<bool> UseExtraSources { get; set; } = () => false;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(7) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Capslight/0.3");
        return client;
    }

    /// <summary>
    /// Тексты с таймкодами, лучший первым; остальные это варианты для переключения. Пустой список, если текста нет
    /// или он не синхронный. LRCLIB спрашивается первым, дополнительные источники только если там ничего не нашлось.
    /// </summary>
    public async Task<IReadOnlyList<LyricsVariant>> GetAsync(
        string title, string artist, TimeSpan duration, CancellationToken cancellation)
    {
        // Длительность входит в ключ: у одного названия бывают версии разной длины, и текст одной не подходит другой.
        var extra = UseExtraSources();
        var key = $"{LyricsMatcher.CleanArtist(artist)}|{title}|{(int)(duration.TotalSeconds / 3)}|{extra}".ToLowerInvariant();
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var hit))
                return hit;
        }

        var candidates = new List<LyricsCandidate>();
        var completed = false;
        var seconds = duration > TimeSpan.FromSeconds(5) ? duration.TotalSeconds : 0;
        IReadOnlyList<LyricsCandidate> ranked = Array.Empty<LyricsCandidate>();

        try
        {
            var variants = LyricsMatcher.Variants(title, artist);

            // Точный запрос: LRCLIB сам сверяет название, исполнителя и длительность (до двух секунд).
            if (variants.Count > 0 && variants[0].Artist.Length > 0 && seconds > 0)
            {
                var (exactTitle, exactArtist) = variants[0];
                var url = "https://lrclib.net/api/get"
                          + $"?track_name={Uri.EscapeDataString(exactTitle)}"
                          + $"&artist_name={Uri.EscapeDataString(exactArtist)}"
                          + $"&duration={(int)Math.Round(seconds)}";

                using var response = await Http.GetAsync(url, cancellation);
                completed = response.IsSuccessStatusCode || (int)response.StatusCode == 404;
                if (response.IsSuccessStatusCode)
                    candidates.AddRange(ParseCandidates(await response.Content.ReadAsStringAsync(cancellation)));
            }

            ranked = LyricsMatcher.Rank(candidates, title, artist, seconds);

            // Поиск по нескольким вариантам названия: от точного к мягкому, пока не найдётся уверенное совпадение.
            foreach (var (searchTitle, searchArtist) in variants.Take(3))
            {
                if (ranked.Count > 0)
                    break;

                var url = "https://lrclib.net/api/search"
                          + $"?track_name={Uri.EscapeDataString(searchTitle)}"
                          + (searchArtist.Length > 0 ? $"&artist_name={Uri.EscapeDataString(searchArtist)}" : string.Empty);

                using var response = await Http.GetAsync(url, cancellation);
                if (!response.IsSuccessStatusCode)
                    continue;

                completed = true;
                candidates.AddRange(ParseCandidates(await response.Content.ReadAsStringAsync(cancellation)));
                ranked = LyricsMatcher.Rank(candidates, title, artist, seconds);
            }

            // В LRCLIB пусто (типично для русских треков): спрашиваем дополнительные источники, если они разрешены.
            if (ranked.Count == 0 && extra && variants.Count > 0)
            {
                var (extraTitle, extraArtist) = variants[0];
                candidates.AddRange(await LyricsExtraSources.SearchAsync(extraTitle, extraArtist, cancellation));
                ranked = LyricsMatcher.Rank(candidates, title, artist, seconds);
                completed = true;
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

        var result = ToVariants(ranked);
        if (completed)
        {
            lock (_cache)
            {
                if (_cache.Count > 64)
                    _cache.Clear();

                _cache[key] = result;
            }
        }

        return result;
    }

    /// <summary>
    /// Ещё варианты из дополнительных источников, которых нет среди уже найденных. Вызывается, когда человек листает
    /// варианты текста и дошёл до конца списка, так что лишних запросов не делается.
    /// </summary>
    public async Task<IReadOnlyList<LyricsVariant>> GetExtraVariantsAsync(
        string title, string artist, TimeSpan duration, IReadOnlyList<LyricsVariant> known, CancellationToken cancellation)
    {
        var variants = LyricsMatcher.Variants(title, artist);
        if (variants.Count == 0)
            return Array.Empty<LyricsVariant>();

        var seconds = duration > TimeSpan.FromSeconds(5) ? duration.TotalSeconds : 0;
        var (extraTitle, extraArtist) = variants[0];
        var found = await LyricsExtraSources.SearchAsync(extraTitle, extraArtist, cancellation);
        var ranked = LyricsMatcher.Rank(found, title, artist, seconds);

        // Тот же текст из другого источника не вариант: сравниваем по времени первой и последней строки.
        bool Same(LyricsVariant other, LyricsCandidate candidate) =>
            other.Lines.Count == candidate.Lines.Count
            && Math.Abs((other.Lines[0].Time - candidate.Lines[0].Time).TotalSeconds) < 0.3
            && Math.Abs((other.Lines[^1].Time - candidate.Lines[^1].Time).TotalSeconds) < 0.3;

        return ToVariants(ranked.Where(candidate => !known.Any(other => Same(other, candidate))).ToList());
    }

    private static IReadOnlyList<LyricsVariant> ToVariants(IReadOnlyList<LyricsCandidate> ranked) =>
        ranked
            .Select(candidate => new LyricsVariant(candidate.Source, RemoveServiceLines(candidate.Lines)))
            .Where(variant => variant.Lines.Count > 0)
            .ToList();

    // Ответ get это один объект, ответ search это массив.
    internal static IReadOnlyList<LyricsCandidate> ParseCandidates(string json, string source = "LRCLIB")
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : new List<JsonElement> { root };

        var result = new List<LyricsCandidate>();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("syncedLyrics", out var synced) || synced.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var lines = LrcParser.Parse(synced.GetString());
            if (lines.Count == 0)
                continue;

            result.Add(new LyricsCandidate(
                Text(item, "trackName"),
                Text(item, "artistName"),
                item.TryGetProperty("duration", out var length) && length.ValueKind == JsonValueKind.Number ? length.GetDouble() : 0,
                lines,
                source));
        }

        return result;
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    // Служебные строки в начале и в конце сбивали бы «первая строка» и показывали авторов вместо слов.
    private static IReadOnlyList<LyricLine> RemoveServiceLines(IReadOnlyList<LyricLine> lines) =>
        lines.Count == 0
            ? lines
            : lines.Where(line => !CreditLineRegex().IsMatch(line.Text) && !SectionMarkerRegex().IsMatch(line.Text)).ToList();
}
