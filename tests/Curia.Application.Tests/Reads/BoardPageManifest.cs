using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Domain;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// BP1 (errata G92, R14.20): the classes of <see cref="BoardPageScene"/>, counted from the log's own rows (the payloads and the canonical envelopes, parsed here with <c>System.Text.Json</c>) and never from the generator's own
/// record. A class below its minimum fails the equivalence before it compares anything: a generator that cannot produce a shape cannot fail on it (ruling K); deleting a class from the generator is how this is shown to go red.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class BoardPageManifest
{
    /// <summary>The least count of each class a log must hold.</summary>
    public static IReadOnlyDictionary<string, int> Minimums { get; } = BoardPageScene.Classes.ToDictionary(c => c, c => c == "six-authors" ? 6 : 1, StringComparer.Ordinal);

    private sealed record Row(string Id, string Digest, string Kind, string Author, string Board, string? Prev, string? Parent, long Seq);

    private static List<Row> PostsOf(IReadOnlyList<AppendedEvent> log)
    {
        var rows = new List<Row>();
        foreach (var e in log.Where(e => e.Event.Type.Value == "post.accepted"))
        {
            var payload = (Curia.Canon.Json.JsonValue.Object)e.Event.Payload;
            string Str(string name) => payload.Members.First(m => m.Key == name).Value is Curia.Canon.Json.JsonValue.String v ? v.Value : throw new InvalidOperationException(name);
            using var canonical = JsonDocument.Parse(Str("canonical"));
            var c = canonical.RootElement;
            rows.Add(new Row(Str("post_id"), Str("digest"), c.GetProperty("kind").GetString()!, c.GetProperty("author").GetString()!, Str("board"),
                c.TryGetProperty("prev", out var prev) ? prev.GetString() : null, c.TryGetProperty("parent", out var parent) ? parent.GetString() : null, e.Seq.Value));
        }

        return rows;
    }

    private static readonly string[] Discussion = ["question", "answer", "comment", "revision", "finding"];

    /// <summary>How many of each class the log holds.</summary>
    public static IReadOnlyDictionary<string, int> Count(IReadOnlyList<AppendedEvent> log, int limit = BoardPageScene.Limit)
    {
        ArgumentNullException.ThrowIfNull(log);

        var posts = PostsOf(log);
        List<Row> BoardOf(string board) => [.. posts.Where(p => p.Board == board && Array.IndexOf(Discussion, p.Kind) >= 0).OrderBy(p => p.Seq)];
        int PageOf(List<Row> board, string id) => board.FindIndex(p => p.Id == id) / limit;

        var main = BoardOf("pg-main");
        var named = BoardOf("pg-named");
        var boards = posts.Where(p => Array.IndexOf(Discussion, p.Kind) >= 0).GroupBy(p => p.Board, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var moderation = log.Where(e => e.Event.Type.Value == "moderation.applied").Select(e =>
        {
            var members = ((Curia.Canon.Json.JsonValue.Object)e.Event.Payload).Members;
            string? Of(string name) => members.FirstOrDefault(m => m.Key == name).Value is Curia.Canon.Json.JsonValue.String s ? s.Value : null;
            return (Subject: e.AggregateId.Value, Effect: Of("effect"), Honoured: members.Any(m => m.Key == "statement") && Of("rationale") != "forged by the generator");
        }).ToList();
        bool Withheld(string id) => moderation.Any(m => m.Subject == id && m.Effect == "withhold");
        string? At(int position) => position < named.Count ? named[position].Id : null;
        var acceptances = log.Where(e => e.Event.Type.Value == "answer.accepted").Select(e =>
        {
            var members = ((Curia.Canon.Json.JsonValue.Object)e.Event.Payload).Members;
            return (Root: ((Curia.Canon.Json.JsonValue.String)members.First(m => m.Key == "thread_root").Value).Value, Answer: ((Curia.Canon.Json.JsonValue.String)members.First(m => m.Key == "answer_id").Value).Value);
        }).ToList();
        var revisionTip = main.LastOrDefault(p => p.Kind == "revision");

        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["three-pages-and-a-partial"] = main.Count >= (3 * limit) + 1 ? 1 : 0,
            ["six-authors"] = main.Select(p => p.Author).Distinct(StringComparer.Ordinal).Count(),
            ["exactly-limit"] = boards.GetValueOrDefault("pg-3") == limit ? 1 : 0,
            ["limit-plus-one"] = boards.GetValueOrDefault("pg-4") == limit + 1 ? 1 : 0,
            ["twice-limit"] = boards.GetValueOrDefault("pg-6") == 2 * limit ? 1 : 0,
            ["every-kind"] = Discussion.All(k => main.Any(p => p.Kind == k)) ? 1 : 0,
            ["signals-on-board"] = posts.Any(p => p.Board == "pg-main" && p.Kind == "vote") && posts.Any(p => p.Board == "pg-main" && p.Kind == "verification") ? 1 : 0,
            ["named-withheld"] = At(0) is { } first && Withheld(first) ? 1 : 0,
            ["named-restored"] = moderation.Count(m => m.Effect == "restore" && named.Any(p => p.Id == m.Subject)),
            ["named-ahead"] = moderation.Count(m => m.Effect == "withhold" && main.Any(p => p.Id == m.Subject)),
            ["named-limit-th"] = At(limit - 1) is { } th && Withheld(th) ? 1 : 0,
            ["named-limit-plus-one-th"] = At(limit) is { } next && Withheld(next) ? 1 : 0,
            ["named-twin"] = named.GroupBy(p => p.Digest, StringComparer.Ordinal).Count(g => g.Count() > 1 && g.Any(p => Withheld(p.Id))),
            ["unhonoured-record"] = moderation.Count(m => !m.Honoured && named.Any(p => p.Id == m.Subject)),
            ["revision-chain-across-pages"] = revisionTip is not null && main.Count > 0 && PageOf(main, main[0].Id) == 0 && PageOf(main, revisionTip.Id) >= 3 ? 1 : 0,
            ["accepted-answer-other-page"] = acceptances.Count(a => main.Any(p => p.Id == a.Root) && main.Any(p => p.Id == a.Answer) && PageOf(main, a.Root) != PageOf(main, a.Answer)),
            ["case-boards"] = boards.Keys.Count(b => boards.Keys.Any(o => o != b && string.Equals(o, b, StringComparison.OrdinalIgnoreCase) && b.StartsWith("Pg-", StringComparison.Ordinal))),
            ["nfc-boards"] = boards.GetValueOrDefault("caf\u00e9") >= (2 * limit) + 1 ? 1 : 0,
            ["withheld-author-post"] = At(10) is { } author && Withheld(author) ? 1 : 0,
        };
        return counts;
    }

    /// <summary>The classes below their minimum, by name: empty when the log reaches every class.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<AppendedEvent> log) =>
        [.. Count(log).Where(c => c.Value < Minimums[c.Key]).Select(c => c.Key)];
}
