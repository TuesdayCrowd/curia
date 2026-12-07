using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.Domain;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RL1's positive control (errata G87, seventh part, H8(b), vacuity question 2): the classes of the class C list, counted from the log's own rows (the payloads, the canonical envelopes and the instants the store stamped, parsed here with
/// <c>System.Text.Json</c>) and never from the generator's record. A class below its minimum fails the equivalence before it compares anything: a generator that cannot produce a shape cannot fail on it (ruling K). Deleting a class
/// from <see cref="ClassCScene"/> is how this is shown to go red (FRL rows).
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class ClassCManifest
{
    /// <summary>The least count of each class a log must hold, with the generator's defaults.</summary>
    public static IReadOnlyDictionary<string, int> Minimums { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["many-boards"] = 70, ["latest-withheld"] = 1, ["board-all-restored"] = 1, ["clock-regression"] = 1, ["named-twin-board"] = 1, ["single-author-twice"] = 1, ["inbox-own-open"] = 1, ["inbox-own-resolved"] = 1,
        ["inbox-answered-open"] = 1, ["inbox-answered-resolved"] = 1, ["inbox-answered-withheld-question"] = 1, ["inbox-answer-withheld"] = 1, ["inbox-accepted-twice"] = 1, ["inbox-exotic-tags"] = 3, ["inbox-many-open"] = 100,
        ["inbox-twin-questions"] = 1, ["inbox-named-open"] = 30, ["inbox-comment-only"] = 1, ["inbox-revised-answer"] = 1, ["inbox-question-revision"] = 1, ["inbox-unnamed-board"] = 1, ["inbox-disputed"] = 3, ["long-board"] = 2,
    };

    private sealed record Row(long Seq, DateTimeOffset At, string Id, string Digest, string Kind, string Author, string Board, string[] Tags, string? Parent, string? Prev);

    private static string? Member(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value is JsonValue.String s ? s.Value : null;

    private static IEnumerable<Row> PostsOf(IReadOnlyList<AppendedEvent> log)
    {
        foreach (var e in log.Where(e => e.Event.Type.Value == "post.accepted"))
        {
            var payload = (JsonValue.Object)e.Event.Payload;
            using var canonical = JsonDocument.Parse(Member(payload, "canonical")!);
            var c = canonical.RootElement;
            yield return new Row(
                e.Seq.Value, e.ServerTimestamp.Value, Member(payload, "post_id")!, Member(payload, "digest")!, c.GetProperty("kind").GetString()!, c.GetProperty("author").GetString()!, c.GetProperty("board").GetString()!,
                [.. c.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!)], c.TryGetProperty("parent", out var parent) ? parent.GetString() : null, c.TryGetProperty("prev", out var prev) ? prev.GetString() : null);
        }
    }

    /// <summary>How many of each class the log holds, for the inbox reader <paramref name="reader"/>.</summary>
    public static IReadOnlyDictionary<string, int> Count(IReadOnlyList<AppendedEvent> log, string reader)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(reader);

        var posts = PostsOf(log).ToArray();
        var discussion = posts.Where(p => p.Kind is not ("vote" or "verification")).ToArray();
        var byId = posts.ToDictionary(p => p.Id, StringComparer.Ordinal);

        // The last effect each post's moderation records name: withhold or quarantine is "withheld", restore is not.
        var effects = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in log.Where(e => e.Event.Type.Value == "moderation.applied"))
            effects[e.AggregateId.Value] = Member((JsonValue.Object)e.Event.Payload, "effect") ?? string.Empty;
        bool Withheld(string id) => effects.TryGetValue(id, out var effect) && effect is not "restore";
        var restoredOnce = log.Where(e => e.Event.Type.Value == "moderation.applied" && Member((JsonValue.Object)e.Event.Payload, "effect") == "restore").Select(e => e.AggregateId.Value).ToHashSet(StringComparer.Ordinal);

        var acceptances = log.Where(e => e.Event.Type.Value == "answer.accepted")
            .Select(e => Member((JsonValue.Object)e.Event.Payload, "thread_root")).Where(r => r is not null).GroupBy(r => r!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        bool Resolved(string id) => acceptances.ContainsKey(id);

        var questions = discussion.Where(p => p.Kind == "question").ToArray();
        var answersByReader = discussion.Where(p => p.Kind == "answer" && p.Author == reader && p.Parent is not null).ToArray();
        var answered = answersByReader.Select(p => p.Parent!).ToHashSet(StringComparer.Ordinal);

        var byBoard = discussion.GroupBy(p => p.Board, StringComparer.Ordinal).ToArray();

        var servedQuestions = questions.Where(q => !Withheld(q.Id)).ToArray();

        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["many-boards"] = byBoard.Count(g => g.Key.StartsWith("mb-", StringComparison.Ordinal)),
            ["latest-withheld"] = byBoard.Count(g => g.Key == "lw" && g.Count() > 1 && Withheld(g.OrderBy(p => p.Seq).Last().Id)),
            ["board-all-restored"] = byBoard.Count(g => g.Key == "lwr" && g.Count() > 1 && g.All(p => effects.ContainsKey(p.Id)) && g.Any(p => restoredOnce.Contains(p.Id))),
            ["clock-regression"] = byBoard.Count(g => g.Key == "cr" && g.OrderByDescending(p => p.At).First().Id != g.OrderBy(p => p.Seq).Last().Id),
            ["named-twin-board"] = byBoard.Count(g => g.Key == "ntb" && g.GroupBy(p => p.Digest, StringComparer.Ordinal).Any(d => d.Count() >= 2 && d.Any(p => Withheld(p.Id)) && d.Any(p => !Withheld(p.Id))
                && g.Any(other => other.Digest != d.Key && d.Any(p => p.Author == other.Author)))),
            ["single-author-twice"] = byBoard.Count(g => g.Key == "sat" && g.GroupBy(p => p.Author, StringComparer.Ordinal).Any(a => a.Count() >= 2) && g.Select(p => p.Author).Distinct(StringComparer.Ordinal).Count() >= 2),
            ["inbox-own-open"] = servedQuestions.Count(q => q.Board == "ib" && q.Author == reader && !Resolved(q.Id)),
            ["inbox-own-resolved"] = servedQuestions.Count(q => q.Board == "ib" && q.Author == reader && Resolved(q.Id)),
            ["inbox-answered-open"] = servedQuestions.Count(q => q.Board == "ib" && q.Author != reader && q.Tags.Contains("go") && answered.Contains(q.Id) && !Resolved(q.Id)),
            ["inbox-answered-resolved"] = servedQuestions.Count(q => q.Board == "ib" && q.Author != reader && answered.Contains(q.Id) && Resolved(q.Id)),
            ["inbox-answered-withheld-question"] = questions.Count(q => q.Author != reader && answered.Contains(q.Id) && Withheld(q.Id)),
            ["inbox-answer-withheld"] = answersByReader.Count(a => Withheld(a.Id)),
            ["inbox-accepted-twice"] = acceptances.Count(a => a.Value >= 2),
            ["inbox-exotic-tags"] = questions.Count(q => q.Board == "ibtags" && q.Tags.Any(t => t.Any(ch => ch > 127) || t.Any(char.IsUpper))),
            ["inbox-many-open"] = servedQuestions.Where(q => q.Author != reader && !answered.Contains(q.Id) && !Resolved(q.Id)).GroupBy(q => q.Board, StringComparer.Ordinal).Select(g => g.Count()).DefaultIfEmpty(0).Max(),
            ["inbox-twin-questions"] = questions.GroupBy(q => q.Digest, StringComparer.Ordinal).Count(g => g.Count() >= 2 && g.All(q => !Withheld(q.Id))),
            ["inbox-named-open"] = questions.Count(q => effects.ContainsKey(q.Id) && Resolved(q.Id) is false),
            ["inbox-comment-only"] = servedQuestions.Count(q => q.Board == "ib" && q.Author != reader && !answered.Contains(q.Id) && discussion.Any(c => c.Kind == "comment" && c.Author == reader && c.Parent == q.Id)),
            ["inbox-revised-answer"] = discussion.Count(r => r.Board == "ib" && r.Kind == "revision" && r.Author == reader && r.Prev is not null && answersByReader.Any(a => a.Digest == r.Prev)),
            ["inbox-question-revision"] = discussion.Count(r => r.Board == "ib" && r.Kind == "revision" && r.Prev is not null && questions.Any(q => q.Digest == r.Prev && q.Author == r.Author)),
            ["long-board"] = byBoard.Count(g => g.Key.Length >= 3000),
            ["inbox-disputed"] = questions.Count(q => q.Board == "ibdis" && q.Author != reader),
            ["inbox-unnamed-board"] = byBoard.Count(g => g.All(p => (p.Kind == "question" && p.Author != reader && answered.Contains(p.Id)) || (p.Kind == "answer" && p.Author == reader))
                && g.Any(p => p.Kind == "question")),
        };
    }

    /// <summary>The classes whose count is under their minimum, with the counts, or empty.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<AppendedEvent> log, string reader)
    {
        var counts = Count(log, reader);
        return [.. Minimums.Where(m => counts[m.Key] < m.Value).Select(m => $"{m.Key} (need {m.Value}, found {counts[m.Key]})")];
    }
}
