using System.Text.RegularExpressions;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Вариант текста, найденный в LRCLIB: чей он, какой длины трек и сами строки.</summary>
internal sealed record LyricsCandidate(
    string TrackName, string ArtistName, double Duration, IReadOnlyList<LyricLine> Lines, string Source = "LRCLIB");

/// <summary>
/// Подбор текста к текущему треку (по образцу LyricsMatcher из Lumisense). Название очищается от пометок версии и гостей,
/// исполнители сравниваются по пересечению, длительность отсекает другие версии, а среди нескольких синхронных вариантов
/// выигрывает тот, у которого время первой строки совпадает с большинством. Раньше брался первый ответ,
/// поэтому «Song (feat. X)» не находил «Song», а версия с другим вступлением давала сдвинутый текст.
/// </summary>
internal static partial class LyricsMatcher
{
    private const double MaxDurationDifference = 8;
    private const double ConsensusTolerance = 0.6;
    private const double ConsensusPenalty = 1.5;

    private const string VersionWords =
        "feat|ft|featuring|with|live|remaster|remastered|remix|version|edit|mix|acoustic|deluxe|bonus|mono|stereo|explicit|radio|single|album|original|demo|ost|soundtrack";

    [GeneratedRegex(@"\s*[\(\[\{（【][^\)\]\}）】]*\b(?:" + VersionWords + @")\b[^\)\]\}）】]*[\)\]\}）】]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketedNoise();

    [GeneratedRegex(@"\s+[-–—]\s+[^-–—]*\b(?:remaster|remastered|live|version|edit|mix|remix|mono|stereo|single|radio|acoustic|deluxe)\b.*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffixNoise();

    [GeneratedRegex(@"\s+(?:feat|ft|featuring)\.?\s+.*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingFeaturing();

    [GeneratedRegex(@"\s*(?:;|,|/|\s+feat\.?\s+|\s+ft\.?\s+|\s+featuring\s+)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSplitter();

    [GeneratedRegex(@"\s*[-–—]\s*Topic$", RegexOptions.IgnoreCase)]
    private static partial Regex TopicSuffix();

    // Теги локальных плееров: «01. Название», «03 - Название», «Название.mp3», «Название_без_пробелов».
    [GeneratedRegex(@"^\s*\d{1,3}\s*[._\-–—)]\s+")]
    private static partial Regex LeadingTrackNumber();

    [GeneratedRegex(@"\.(?:mp3|flac|wav|ogg|opus|m4a|aac|wma|ape|alac)$", RegexOptions.IgnoreCase)]
    private static partial Regex AudioExtension();

    // Плеер не знает исполнителя и подставляет заглушку.
    [GeneratedRegex(@"^\s*[<\[(]?\s*(?:unknown(?:\s+artist)?|various(?:\s+artists)?|неизвестн\w*(?:\s+\w+)?|разные)\s*[>\])]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistPlaceholder();

    [GeneratedRegex(@"^(.+?)\s+-\s+(.+)$")]
    private static partial Regex ArtistPrefixedTitle();

    // Сравнительный ключ: только буквы и цифры в нижнем регистре; работает и для кириллицы.
    public static string Key(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static string CleanTitle(string? title)
    {
        var source = title?.Trim() ?? string.Empty;
        if (source.Length == 0)
            return source;

        source = AudioExtension().Replace(LeadingTrackNumber().Replace(source, string.Empty), string.Empty);
        if (source.Contains('_') && !source.Contains(' '))
            source = source.Replace('_', ' ');

        var cleaned = BracketedNoise().Replace(source, string.Empty);
        cleaned = DashSuffixNoise().Replace(cleaned, string.Empty);
        cleaned = TrailingFeaturing().Replace(cleaned, string.Empty).Trim();
        return cleaned.Length == 0 ? source : cleaned;
    }

    // У каналов YouTube Music исполнитель приходит как «Имя - Topic».
    public static string CleanArtist(string? artist)
    {
        var cleaned = TopicSuffix().Replace(artist?.Trim() ?? string.Empty, string.Empty).Trim();
        return ArtistPlaceholder().IsMatch(cleaned) ? string.Empty : cleaned;
    }

    public static IReadOnlyList<string> SplitArtists(string? artist) =>
        string.IsNullOrWhiteSpace(artist)
            ? Array.Empty<string>()
            : ArtistSplitter().Split(CleanArtist(artist)).Select(part => part.Trim()).Where(part => part.Length > 0).ToList();

    /// <summary>Варианты запроса от самого точного к самому мягкому, без повторов: (название, исполнитель).</summary>
    public static IReadOnlyList<(string Title, string Artist)> Variants(string? title, string? artist)
    {
        var rawTitle = title?.Trim() ?? string.Empty;
        var rawArtist = CleanArtist(artist);
        var cleanTitle = CleanTitle(rawTitle);
        var firstArtist = SplitArtists(rawArtist).FirstOrDefault() ?? string.Empty;

        var variants = new List<(string, string)>
        {
            (cleanTitle, rawArtist),
            (cleanTitle, firstArtist),
            (rawTitle, rawArtist)
        };

        // Название вида «Исполнитель - Песня» (теги из имени файла): ищем по части после дефиса.
        var prefixed = ArtistPrefixedTitle().Match(cleanTitle);
        if (prefixed.Success)
            variants.Add((prefixed.Groups[2].Value.Trim(), firstArtist.Length > 0 ? firstArtist : prefixed.Groups[1].Value.Trim()));

        variants.Add((cleanTitle, string.Empty));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return variants
            .Where(variant => !string.IsNullOrWhiteSpace(variant.Item1) && seen.Add(variant.Item1 + "\u0001" + variant.Item2))
            .ToList();
    }

    /// <summary>Лучший уверенный кандидат или null (сомнительный вариант лучше не показывать, чем показать чужой).</summary>
    public static LyricsCandidate? Best(
        IReadOnlyList<LyricsCandidate> candidates, string? title, string? artist, double durationSeconds) =>
        Rank(candidates, title, artist, durationSeconds).FirstOrDefault();

    /// <summary>
    /// Все подходящие кандидаты от лучшего к худшему. Остальные идут вариантами: когда лучший текст отстаёт или относится
    /// к другой версии трека, человек переключается на следующий.
    /// </summary>
    public static IReadOnlyList<LyricsCandidate> Rank(
        IReadOnlyList<LyricsCandidate> candidates, string? title, string? artist, double durationSeconds)
    {
        var wantedTitle = Key(CleanTitle(title));
        if (wantedTitle.Length == 0)
            return Array.Empty<LyricsCandidate>();

        var rawTitle = Key(title);
        var wantedArtists = ArtistKeys(artist);

        // Теги локальных плееров часто склеены в «Исполнитель - Название»: подходит и название целиком,
        // и часть после дефиса (тогда исполнитель берётся из части до дефиса).
        var split = ArtistPrefixedTitle().Match(CleanTitle(title));
        var splitTitle = split.Success ? Key(split.Groups[2].Value) : string.Empty;
        var splitArtists = split.Success ? ArtistKeys(split.Groups[1].Value) : new HashSet<string>();

        var scored = new List<(LyricsCandidate Candidate, double Score)>();
        foreach (var candidate in candidates)
        {
            if (candidate.Lines.Count == 0)
                continue;

            var candidateTitle = Key(CleanTitle(candidate.TrackName));
            var candidateArtists = ArtistKeys(candidate.ArtistName);
            var wholeMatch = candidateTitle == wantedTitle
                             && (wantedArtists.Count == 0 || Overlap(wantedArtists, candidateArtists));
            var splitMatch = splitTitle.Length > 0 && candidateTitle == splitTitle
                             && (wantedArtists.Count == 0 ? splitArtists : wantedArtists) is { Count: > 0 } artistsToMatch
                             && Overlap(artistsToMatch, candidateArtists);
            if (!wholeMatch && !splitMatch)
                continue;

            double score = 0;
            if (durationSeconds > 0 && candidate.Duration > 0)
            {
                var difference = Math.Abs(durationSeconds - candidate.Duration);
                if (difference > MaxDurationDifference)
                    continue;

                // Версия длиннее или короче на пару секунд почти всегда даёт сдвиг строк: чем ближе длина, тем лучше.
                score += Math.Max(0.5, 2.5 - difference * 0.5);
                score += difference <= 1 ? 0.6 : -Math.Min(2.0, (difference - 1) * 0.5);
            }

            // Строки заканчиваются заметно позже трека: это версия другой длины (ремикс, замедленная).
            if (durationSeconds > 0 && candidate.Lines[^1].Time.TotalSeconds > durationSeconds + 3)
                score -= 1.5;

            if (Key(candidate.TrackName) == rawTitle)
                score += 1;

            scored.Add((candidate, score));
        }

        ApplyConsensus(scored);
        return scored.OrderByDescending(item => item.Score).Select(item => item.Candidate).ToList();
    }

    // Правильные синхронные тексты сходятся по времени первой строки, версия с другим вступлением выбивается.
    // Берётся единственная самая большая группа (от двух), остальным оценка снижается.
    private static void ApplyConsensus(List<(LyricsCandidate Candidate, double Score)> scored)
    {
        var firstTimes = scored
            .Select((item, index) => (Index: index, Time: item.Candidate.Lines[0].Time.TotalSeconds))
            .ToList();
        if (firstTimes.Count < 2)
            return;

        var best = new List<int>();
        var tie = false;
        foreach (var (_, centre) in firstTimes)
        {
            var group = firstTimes.Where(item => Math.Abs(item.Time - centre) <= ConsensusTolerance).Select(item => item.Index).ToList();
            if (group.Count > best.Count)
            {
                best = group;
                tie = false;
            }
            else if (group.Count == best.Count && !group.SequenceEqual(best))
            {
                tie = true;
            }
        }

        if (best.Count < 2 || tie)
            return;

        foreach (var (index, _) in firstTimes)
        {
            if (!best.Contains(index))
                scored[index] = (scored[index].Candidate, scored[index].Score - ConsensusPenalty);
        }
    }

    private static HashSet<string> ArtistKeys(string? artist)
    {
        var keys = new HashSet<string>();
        if (Key(CleanArtist(artist)) is { Length: > 0 } full)
            keys.Add(full);

        foreach (var part in SplitArtists(artist))
        {
            if (Key(part) is { Length: > 0 } key)
                keys.Add(key);

            // «A & B» считается двумя исполнителями, чтобы «A» находил «A & B» и наоборот.
            foreach (var sub in part.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Key(sub) is { Length: > 0 } subKey)
                    keys.Add(subKey);
            }
        }

        return keys;
    }

    private static bool Overlap(HashSet<string> wanted, HashSet<string> candidate)
    {
        foreach (var left in wanted)
        {
            foreach (var right in candidate)
            {
                if (left == right)
                    return true;

                // Вложение только для длинных ключей, чтобы «Ed» не совпадал с «Edguy».
                if (left.Length >= 4 && right.Length >= 4 && (left.Contains(right) || right.Contains(left)))
                    return true;
            }
        }

        return false;
    }
}
