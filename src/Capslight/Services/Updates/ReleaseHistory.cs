using System.IO;
using System.Text.Json;

namespace Capslight.Services.Updates;

internal sealed record ReleaseHistory(string Version, string Date, string Notes, int Count)
{
    private static readonly Lazy<IReadOnlyList<ReleaseHistory>> History = new(Load);
    internal static IReadOnlyList<ReleaseHistory> Entries => History.Value;

    private static IReadOnlyList<ReleaseHistory> Load()
    {
        using var stream = typeof(ReleaseHistory).Assembly.GetManifestResourceStream("Capslight.Changelog");
        if (stream == null)
            return [];

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    internal static IReadOnlyList<ReleaseHistory> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var releases = new List<ReleaseHistory>();
        var sequence = new ReleaseSequence();
        var entries = document.RootElement.EnumerateArray()
            .Select(item => (Item: item, Date: item.TryGetProperty("date", out var date) ? date.GetString() ?? "" : ""))
            .OrderBy(entry => ReleaseSequence.SortDate(entry.Date));

        foreach (var (item, date) in entries)
        {
            var preview = item.TryGetProperty("prerelease", out var flag) && flag.GetBoolean();
            var declared = item.TryGetProperty("version", out var value) ? value.GetString()?.Trim() : null;
            var changes = item.GetProperty("changes");
            var texts = changes.EnumerateArray().Select(change => change.GetProperty("text").GetString() ?? "").ToArray();
            var version = sequence.Next(declared ?? "", preview, texts);
            var lines = changes.EnumerateArray()
                .GroupBy(change => change.GetProperty("type").GetString()?.Trim())
                .SelectMany(group => group.Select(change => "- " + change.GetProperty("text").GetString())
                    .Prepend("### " + group.Key));
            releases.Add(new ReleaseHistory(UpdateService.DisplayVersion(version), date, string.Join("\n", lines), changes.GetArrayLength()));
        }

        releases.Reverse();
        return releases;
    }
}
