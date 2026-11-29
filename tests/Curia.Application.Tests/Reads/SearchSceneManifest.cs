using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Domain;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// SS16 (errata G88, H2(c), R14.16): the classes of the adversarial list, counted from the log's own rows (the payloads and the canonical envelopes, parsed here with <c>System.Text.Json</c>) and never from the generator's own
/// record. A class below its minimum fails the equivalence before it compares anything: a generator that cannot produce a shape cannot fail on it (ruling K). Deleting a class from the generator is how this is shown to go red (FSS27).
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class SearchSceneManifest
{
    /// <summary>The least count of each class a log must hold, with the generator's defaults.</summary>
    public static IReadOnlyDictionary<string, int> Minimums(int namedLarge = 60, int twinHeavy = 450) => new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["ties"] = 300, ["depth"] = 450, ["title-repeat"] = 2, ["twins"] = 1, ["twins-named"] = 2, ["restored"] = 1, ["withheld"] = 1, ["named-large"] = namedLarge, ["revision"] = 1, ["stranger-revision"] = 1,
        ["signals"] = 6, ["annotation"] = 2, ["boards"] = 1, ["case-boards"] = 3, ["prolific-author"] = 300, ["tag-case"] = 1, ["tag-equals-token"] = 1, ["dotless-i"] = 1, ["supplementary-letter"] = 1,
        ["long-term"] = 1, ["twin-heavy"] = (twinHeavy / 12) + 1, ["twin-slack"] = 100,
    };

    private sealed record Row(string Id, string Digest, string Kind, string Author, string Board, string? Title, string Body, string[] Tags, string? Prev, bool Annotated);

    private static IEnumerable<Row> PostsOf(IReadOnlyList<AppendedEvent> log)
    {
        foreach (var e in log.Where(e => e.Event.Type.Value == "post.accepted"))
        {
            var payload = (Curia.Canon.Json.JsonValue.Object)e.Event.Payload;
            string Str(string name) => payload.Members.First(m => m.Key == name).Value is Curia.Canon.Json.JsonValue.String v ? v.Value : throw new InvalidOperationException(name);
            using var canonical = JsonDocument.Parse(Str("canonical"));
            var c = canonical.RootElement;
            yield return new Row(
                Str("post_id"), Str("digest"), c.GetProperty("kind").GetString()!, c.GetProperty("author").GetString()!, c.GetProperty("board").GetString()!,
                c.TryGetProperty("title", out var t) ? t.GetString() : null, c.TryGetProperty("body", out var b) ? b.GetString()! : string.Empty,
                [.. c.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!)], c.TryGetProperty("prev", out var prev) ? prev.GetString() : null, payload.Members.Any(m => m.Key == "possible_duplicate"));
        }
    }

    private static int Occurrences(string? text, string word) =>
        string.IsNullOrEmpty(text) ? 0 : text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Count(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase));

    /// <summary>How many of each class the log holds.</summary>
    public static IReadOnlyDictionary<string, int> Count(IReadOnlyList<AppendedEvent> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        var posts = PostsOf(log).ToArray();
        var discussion = posts.Where(p => p.Kind is not ("vote" or "verification")).ToArray();
        var subjects = log.Where(e => e.Event.Type.Value == "moderation.applied").GroupBy(e => e.AggregateId.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var byDigest = discussion.GroupBy(p => p.Digest, StringComparer.Ordinal).ToArray();
        var byId = posts.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var digestAuthor = posts.GroupBy(p => p.Digest, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Author, StringComparer.Ordinal);

        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ties"] = discussion.Count(p => Occurrences(p.Body, "zeta") == 1 && Occurrences(p.Title, "zeta") == 0 && !p.Tags.Contains("zeta")),
            ["depth"] = discussion.Count(p => Occurrences(p.Body, "zeta") + Occurrences(p.Title, "zeta") > 0 || p.Tags.Contains("zeta")),
            ["title-repeat"] = discussion.Count(p => Occurrences(p.Title, "zeta") >= 1 && (Occurrences(p.Title, "zeta") >= 3 || Occurrences(p.Body, "zeta") >= 2)),
            ["twins"] = byDigest.Count(g => g.Count() == 3),
            ["twins-named"] = byDigest.Count(g => g.Count() is >= 2 and <= 3 && g.Any(p => subjects.ContainsKey(p.Id))),
            ["restored"] = subjects.Count(s => s.Value >= 2),
            ["withheld"] = discussion.Count(p => subjects.ContainsKey(p.Id) && Occurrences(p.Title, "zeta") >= 3),
            ["named-large"] = discussion.Count(p => p.Board == "named" && subjects.ContainsKey(p.Id)),
            ["revision"] = posts.Count(p => p.Prev is not null && digestAuthor.TryGetValue(p.Prev, out var a) && a == p.Author),
            ["stranger-revision"] = posts.Count(p => p.Prev is not null && digestAuthor.TryGetValue(p.Prev, out var a) && a != p.Author),
            ["signals"] = posts.Count(p => p.Kind is "vote" or "verification"),
            ["annotation"] = posts.Count(p => p.Annotated),
            ["boards"] = discussion.Count(p => p.Board == "ops"),
            ["case-boards"] = new[] { discussion.Any(p => p.Board == "Ops"), discussion.Any(p => p.Board == "b "), discussion.Any(p => p.Board.Any(ch => ch > 127)) }.Count(x => x),
            ["prolific-author"] = discussion.Count(p => p.Author.EndsWith("/a7", StringComparison.Ordinal)),
            ["tag-case"] = discussion.Count(p => p.Tags.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Any(g => g.Select(x => x).Distinct(StringComparer.Ordinal).Count() > 1)),
            ["tag-equals-token"] = discussion.Count(p => p.Tags.Any(t => t.Length > 0 && t.All(char.IsAsciiDigit) && Occurrences(p.Body, t) > 0)),
            ["dotless-i"] = discussion.Count(p => p.Body.Contains('\u0131', StringComparison.Ordinal) || p.Body.Contains('\u0130', StringComparison.Ordinal)),
            ["supplementary-letter"] = discussion.Count(p => p.Body.Any(char.IsHighSurrogate)),
            ["long-term"] = discussion.Count(p => p.Body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => System.Text.Encoding.UTF8.GetByteCount(w) > 64)),
            ["twin-heavy"] = byDigest.Select(g => g.Count()).DefaultIfEmpty(0).Max(),
            ["twin-slack"] = byDigest.Count(g => g.Count() == 2 && g.All(p => Occurrences(p.Body, "mildword") == 2)),
        };
    }

    /// <summary>The classes the log lacks (below their minimum), by name.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<AppendedEvent> log, int namedLarge = 60, int twinHeavy = 450)
    {
        var counted = Count(log);
        return [.. Minimums(namedLarge, twinHeavy).Where(m => counted[m.Key] < m.Value).Select(m => $"{m.Key} {counted[m.Key]} < {m.Value}")];
    }
}
