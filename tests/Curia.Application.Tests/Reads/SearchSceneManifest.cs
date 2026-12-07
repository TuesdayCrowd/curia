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
        ["disputed"] = 3, ["disputed-prefix"] = 1, ["unhonoured-record"] = 2, ["cap-exact"] = 1, ["cap-over"] = 1, ["board-changes"] = 24, ["forged-key"] = 1, ["withheld-signal"] = 1, ["acceptance"] = 1, ["question-revision"] = 1, ["author-changes"] = 6, ["board-of-votes"] = 1, ["answers-one-author"] = 1,
    };

    private sealed record Row(string Id, string Digest, string Kind, string Author, string Board, string? Title, string Body, string[] Tags, string? Prev, bool Annotated, string? Parent);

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
                [.. c.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!)], c.TryGetProperty("prev", out var prev) ? prev.GetString() : null, payload.Members.Any(m => m.Key == "possible_duplicate"), c.TryGetProperty("parent", out var par) ? par.GetString() : null);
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

        // disputed (R6.57): the posts of an agent a declaration names, at or after its from_index and before the declaration; and the agent's posts below from_index, which no declaration disputes. Indexes are the log's own positions.
        var declared = log.Select((e, i) => (e, i)).Where(x => x.e.Event.Type.Value == "agent.key-compromised").Select(x =>
        {
            var members = ((Curia.Canon.Json.JsonValue.Object)x.e.Event.Payload).Members;
            return (Agent: ((Curia.Canon.Json.JsonValue.String)members.First(m => m.Key == "agent_id").Value).Value, From: (long)((Curia.Canon.Json.JsonValue.Number)members.First(m => m.Key == "from_index").Value).Value, At: x.i);
        }).ToArray();
        var postAt = log.Select((e, i) => (e, i)).Where(x => x.e.Event.Type.Value == "post.accepted").Select(x => (Author: x.e.Event.Actor?.Value ?? string.Empty, Index: x.i)).ToArray();

        // unhonoured-record (errata G70): a moderation row that carries no operator-acts statement, or a statement that is not a signed one; every honoured row carries a compact JWS as its authorization.
        bool Honourable(AppendedEvent e)
        {
            var members = ((Curia.Canon.Json.JsonValue.Object)e.Event.Payload).Members;
            return members.Any(m => m.Key == "statement" && m.Value is Curia.Canon.Json.JsonValue.String st && st.Value.Length > 2)
                && members.Any(m => m.Key == "authorization" && m.Value is Curia.Canon.Json.JsonValue.String au && au.Value.Count(c => c == '.') == 2);
        }

        string[] Words(string? text) => string.IsNullOrEmpty(text) ? [] : [.. text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToUpperInvariant())];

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
            ["disputed"] = declared.Sum(d => postAt.Count(p => p.Author == d.Agent && p.Index >= d.From && p.Index < d.At)),
            ["disputed-prefix"] = declared.Sum(d => postAt.Count(p => p.Author == d.Agent && p.Index < d.From)),
            ["unhonoured-record"] = log.Count(e => e.Event.Type.Value == "moderation.applied" && !Honourable(e)),
            ["cap-exact"] = discussion.Count(p => Words(p.Title).Concat(Words(p.Body)).Concat(p.Tags.Select(t => t.ToUpperInvariant())).Distinct(StringComparer.Ordinal).Count() == 4096),
            ["cap-over"] = discussion.Count(p => Words(p.Title).Concat(Words(p.Body)).Concat(p.Tags.Select(t => t.ToUpperInvariant())).Distinct(StringComparer.Ordinal).Count() > 4096),
            ["board-changes"] = discussion.Count(p => p.Board is "shifting" or "emptied" or "emptied-l"),
            ["forged-key"] = discussion.Count(p => p.Tags.Any(t => t.StartsWith('#') && t.Length == 44 && p.Body.Contains("forged key", StringComparison.Ordinal))),
            ["withheld-signal"] = posts.Count(p => p.Kind is "vote" or "verification" && subjects.ContainsKey(p.Id)),
            ["acceptance"] = log.Count(e => e.Event.Type.Value == "answer.accepted"),
            ["question-revision"] = posts.Count(p => p.Kind == "revision" && p.Prev is not null && posts.Any(q => q.Kind == "question" && q.Digest == p.Prev && q.Author == p.Author)),
            ["author-changes"] = discussion.Count(p => p.Board is "authshift" or "authnamed"),
            ["board-of-votes"] = posts.Where(p => p.Kind == "vote").Select(p => p.Board).Distinct(StringComparer.Ordinal).Count(b => !discussion.Any(d => d.Board == b)),
            // answers-one-author (R9.91), from the canonical bytes and the moderation rows: a question whose served answers (those no record names) hold one author five times and at least one other author, and under which a
            // named answer's author has no served answer. A count that read the served list and the author list from one place would restate it; this one reads the posts' own parents and authors.
            ["answers-one-author"] = posts.Where(p => p.Kind == "answer" && p.Parent is not null).GroupBy(p => p.Parent!, StringComparer.Ordinal).Count(g =>
            {
                var served = g.Where(p => !subjects.ContainsKey(p.Id)).ToArray();
                var named = g.Where(p => subjects.TryGetValue(p.Id, out var n) && n % 2 == 1);
                return served.GroupBy(p => p.Author, StringComparer.Ordinal).Any(a => a.Count() >= 5)
                    && served.Select(p => p.Author).Distinct(StringComparer.Ordinal).Count() >= 2
                    && named.Any(p => !served.Any(o => o.Author == p.Author));
            }),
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
