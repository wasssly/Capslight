using System.Text.RegularExpressions;

namespace Capslight.Core;

/// <summary>
/// Достаёт исполнителя и название из заголовка окна локального плеера:
/// «Artist - Title [foobar2000]», «Title - VLC media player», «1. Artist - Title - Winamp».
/// Не зависит от WPF, поэтому проверяется отдельно.
/// </summary>
public static class LocalTitleParser
{
    public sealed record Parsed(string Artist, string Title);

    private const string Apps =
        "foobar2000|AIMP|MusicBee|VLC media player|VLC|PotPlayer|MPC-HC|MPC-BE|Winamp|Windows Media Player|mpv|" +
        "Clementine|Strawberry|Dopamine|Audacious|MediaMonkey|JRiver Media Center";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // « - foobar2000», « | VLC media player»
    private static readonly Regex Suffix = new($@"\s*[-–—|]\s*(?:{Apps})\b.*$", Options);

    // « [foobar2000]», « (AIMP)»
    private static readonly Regex Bracket = new($@"\s*[\[\(]\s*(?:{Apps})\b[^\]\)]*[\]\)]\s*$", Options);

    // «foobar2000: Title»
    private static readonly Regex Prefix = new($@"^(?:{Apps})\b\s*[-–—|:]\s*", Options);

    // «1. », «12) » — номер дорожки у Winamp
    private static readonly Regex TrackNumber = new(@"^\d{1,3}[.)]\s+", Options);

    private static readonly Regex OnlyApp = new($@"^(?:{Apps})(?:\s+v?[\d.]+)?$", Options);

    /// <summary>null, если в заголовке нет трека (плеер просто назван по имени приложения).</summary>
    public static Parsed? Parse(string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
            return null;

        var text = windowTitle.Trim();
        text = Bracket.Replace(text, string.Empty);
        text = Suffix.Replace(text, string.Empty);
        text = Prefix.Replace(text, string.Empty);
        text = TrackNumber.Replace(text, string.Empty).Trim();

        if (text.Length == 0 || OnlyApp.IsMatch(text))
            return null;

        var separators = new[] { " - ", " – ", " — " };
        foreach (var separator in separators)
        {
            var index = text.IndexOf(separator, StringComparison.Ordinal);
            if (index <= 0)
                continue;

            var artist = text[..index].Trim();
            var title = text[(index + separator.Length)..].Trim();
            if (artist.Length > 0 && title.Length > 0)
                return new Parsed(artist, title);
        }

        return new Parsed(string.Empty, text);
    }
}
