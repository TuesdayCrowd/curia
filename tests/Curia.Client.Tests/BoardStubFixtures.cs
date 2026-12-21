using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>The board layout's threads for errata G149's probes: real signed posts (<see cref="BoardProbeFixture"/>), a hostile author drawn from a verified signature (that fixture's own contract), failed posts by a changed signed title.</summary>
internal static class BoardStubFixtures
{
    internal static readonly string[] Authors = ["ascii1024", "cjk341", "astral256", "marks"];

    internal static readonly ScreenSize[] Sizes = [new(80, 24), new(72, 24), new(100, 30), new(130, 40), new(60, 30)];

    internal const string QuestionId = "01J0CARD000000000000000001";
    internal const string AnswerId = "01J0CARD000000000000000002";
    internal const string CommentId = "01J0CARD000000000000000003";

    internal static string AuthorOf(string name) => name switch
    {
        "ascii1024" => "urn:curia:agent:" + new string('a', 1008),
        "cjk341" => string.Concat(Enumerable.Range(0, 341).Select(i => char.ConvertFromUtf32(0x4e00 + i))),
        "astral256" => string.Concat(Enumerable.Range(0, 256).Select(i => char.ConvertFromUtf32(0x10400 + i))),
        "marks" => "x" + new string((char)0x0301, 500),
        _ => "urn:curia:agent:honest",
    };

    private static Func<Provenance, Provenance> By(string author) => p => p with { Author = author, OwnerVerified = false };

    /// <summary>One card of a thread: the passage and the title its card wears.</summary>
    internal sealed record Card(Passage Passage, string Title);

    /// <summary>A card of kind <paramref name="role"/> (<c>Q</c> root question, <c>A</c> answer to the root, <c>C</c> comment on the answer, <c>c</c> comment on the root) by <paramref name="author"/>; <paramref name="failed"/> changes its signed title after signing.</summary>
    internal static Card Make(BoardProbeFixture fx, char role, string author, bool failed = false, string? id = null, string? parentId = null)
    {
        var (defaultId, kind, parent, title, ts) = role switch
        {
            'Q' => (QuestionId, "question", (string?)null, "Question", "2026-12-10T12:00:00Z"),
            'A' => (AnswerId, "answer", QuestionId, "Answer", "2026-12-10T13:00:00Z"),
            'C' => (CommentId, "comment", AnswerId, "Comment", "2026-12-10T14:00:00Z"),
            _ => (CommentId, "comment", QuestionId, "Comment", "2026-12-10T14:00:00Z"),
        };
        var text = "Card " + role;
        var passage = fx.Post(id ?? defaultId, kind, failed ? "FAILEDTITLE" : text, "A body of the " + text + ".", parent: parentId ?? parent, serverTs: ts, provenance: By(AuthorOf(author)));
        if (failed) passage = BoardProbeFixture.Tampered(passage, "FAILEDTITLE");
        return new Card(passage, title);
    }

    /// <summary>The plan's board mixes: the roles and authors of each thread, hostile writer <paramref name="h"/> (an <c>AuthorOf</c> name).</summary>
    internal static Card[] Thread(BoardProbeFixture fx, string mix, string h) => mix switch
    {
        "M8" => [Make(fx, 'Q', "honest"), Make(fx, 'A', "honest"), Make(fx, 'C', "honest")],
        "B1" => [Make(fx, 'Q', "honest"), Make(fx, 'A', h), Make(fx, 'C', "honest")],
        "B2" => [Make(fx, 'Q', "honest"), Make(fx, 'A', h), Make(fx, 'C', "honest", failed: true)],
        "B5" => [Make(fx, 'Q', h)],
        "B6" => [Make(fx, 'Q', h), Make(fx, 'A', "honest", failed: true), Make(fx, 'C', "honest", failed: true)],
        "B7" => [Make(fx, 'Q', "honest"), Make(fx, 'c', h)],
        "B8" => [Make(fx, 'Q', "honest"), Make(fx, 'A', h)],
        "B9" => [Make(fx, 'Q', "honest"), Make(fx, 'A', "honest"), Make(fx, 'C', h)],
        "B10" => [Make(fx, 'Q', "honest"), Make(fx, 'A', h), Make(fx, 'C', h, failed: true)],
        "BH" => [Make(fx, 'Q', h), Make(fx, 'A', h), Make(fx, 'C', h)],
        _ => throw new ArgumentOutOfRangeException(nameof(mix)),
    };

    internal sealed record State(string Kind, string[] Cards, int? Figure, List<string>[] Rows);

    private static readonly Regex NeedsRows = new(@"needs 60x(\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>The thread on show at <paramref name="size"/>: a decline naming its rows, or each card's state: <c>stub</c> (a row says <c>not drawn:</c>), <c>drawn</c> (content under its gutter) or <c>whole</c> (a card without content, as it is).</summary>
    internal static async Task<State> StateAsync(BoardProbeFixture fx, Card[] cards, ScreenSize size)
    {
        var passages = cards.Select(c => c.Passage).ToArray();
        var app = await BoardProbeFixture.ThreadAppAsync([passages[0]], passages, size, TestContext.Current.CancellationToken);
        var grid = app.Grid(size);
        var text = BoardProbeFixture.Text(grid);
        if (text.Contains(BoardLayoutWording.WindowTooSmall, StringComparison.Ordinal))
        {
            var match = NeedsRows.Match(text);
            return new State("decline", [.. cards.Select(_ => "declined")], match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null, []);
        }

        var states = new string[cards.Length];
        var shown = new List<string>[cards.Length];
        for (var k = 0; k < cards.Length; k++)
        {
            if (k > 0) app.Interpret(new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false), size);
            var rows = BoardProbeFixture.Rows(app.Grid(size)).ToList();
            states[k] = CardState(rows, cards[k].Title);
            shown[k] = CardRows(rows, cards[k].Title);
        }

        return new State("draw", states, null, shown);
    }

    /// <summary>The rows of the card wearing <paramref name="title"/> on a screen: from its top edge to its bottom edge, or the end of the screen.</summary>
    internal static List<string> CardRows(List<string> rows, string title)
    {
        var top = rows.FindIndex(r => r.Contains("╭─ " + title + " ", StringComparison.Ordinal));
        if (top < 0) return [];
        var bottom = rows.FindIndex(top, r => r.Contains('╰', StringComparison.Ordinal));
        return rows.GetRange(top, (bottom < 0 ? rows.Count : bottom + 1) - top);
    }

    internal static string CardState(List<string> rows, string title)
    {
        var card = CardRows(rows, title);
        if (card.Count == 0) return "absent";
        if (card.Any(r => r.Contains("not drawn:", StringComparison.Ordinal))) return "stub";
        return card.Any(r => BoardProbeFixture.Gutter.IsMatch(r)) ? "drawn" : "whole";
    }
}
