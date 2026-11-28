using System.Globalization;
using System.Text.RegularExpressions;

namespace Capslight.Core;

public sealed record LyricLine(TimeSpan Time, string Text);

/// <summary>Разбор синхронного текста песни в формате LRC: «[01:23.45] строка».</summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex TimestampRegex();

    public static IReadOnlyList<LyricLine> Parse(string? lrc)
    {
        var result = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(lrc))
            return result;

        foreach (var rawLine in lrc.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            var matches = TimestampRegex().Matches(line);
            if (matches.Count == 0)
                continue; // теги вида [ar:...] и прочие метаданные пропускаем

            var lastEnd = matches[^1].Index + matches[^1].Length;
            var text = line[lastEnd..].Trim();

            foreach (Match match in matches)
            {
                var minutes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                double fraction = 0;

                if (match.Groups[3].Success)
                {
                    var digits = match.Groups[3].Value;
                    fraction = int.Parse(digits, CultureInfo.InvariantCulture) / Math.Pow(10, digits.Length);
                }

                var time = TimeSpan.FromSeconds(minutes * 60 + seconds + fraction);
                result.Add(new LyricLine(time, text));
            }
        }

        return result.OrderBy(l => l.Time).ToList();
    }

    /// <summary>Индекс последней строки, которая уже началась, или -1, если ещё тишина вступления.</summary>
    public static int FindIndex(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        var lo = 0;
        var hi = lines.Count - 1;
        var found = -1;

        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (lines[mid].Time <= position)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return found;
    }
}
