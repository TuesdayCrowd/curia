using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Reads;

namespace Curia.Application.Tests.Reads;

/// <summary>One post of a boards scene: <c>Kind</c> is <c>u</c> (unnamed), <c>n</c> (withheld: named, not served) or <c>r</c> (withheld and restored: named, served).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record CountsBoardItem(string Kind, string Board, int Author = 0);

/// <summary>How a scene places its named docs among the unnamed ones: interleaved (spread over the seqs) or contiguous at the head (a burst).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public enum CountsLayout
{
    /// <summary>One unnamed doc after each named one (the named docs are spread over the seqs).</summary>
    Spread,

    /// <summary>Every named doc first, then every unnamed one (a contiguous run under a page's window).</summary>
    Burst,
}

/// <summary>
/// The scenes of errata G94, fourth part (PL30, PL31): an inbox board or a list of boards whose named docs number what the test says, so that the mode (stated or not) and every neighbour of the ceiling is made on purpose. An item of an inbox scene is
/// <c>u</c> (an unnamed question), <c>n</c> (a question withheld by a record: named), <c>own</c> (withheld, the reader's), <c>ans</c> (withheld, the reader answered it), <c>res</c> (withheld and restored: named, served), <c>unh</c> (a record that
/// is no honoured act: named, served), <c>twin</c> (a question that is the twin of the last <c>n</c>), <c>resolved</c> (withheld and resolved: no question of the inbox's set) and <c>wans</c> (a withheld answer: no question). The reader is the third agent.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class CountsProbes
{
    /// <summary>The board of the inbox scenes.</summary>
    public const string InboxBoard = "ib";

    /// <summary>The items of <paramref name="named"/> <c>n</c> docs and <paramref name="unnamed"/> <c>u</c> docs, placed as <paramref name="layout"/> says, with <paramref name="extras"/> among the named ones.</summary>
    public static IReadOnlyList<string> Items(int named, int unnamed, CountsLayout layout, params string[] extras)
    {
        // An extra is placed second in the run (inside the first page's window, between unnamed docs), or last with an "@end" suffix (after the last unnamed doc of a short page).
        var heads = Enumerable.Repeat("n", named).ToList();
        heads.InsertRange(Math.Min(1, heads.Count), extras.Where(e => !e.EndsWith("@end", StringComparison.Ordinal)));
        heads.AddRange(extras.Where(e => e.EndsWith("@end", StringComparison.Ordinal)).Select(e => e[..^4]));
        var tails = Enumerable.Repeat("u", unnamed).ToList();
        if (layout == CountsLayout.Burst) return [.. heads, .. tails];

        var items = new List<string>();
        for (var i = 0; i < Math.Max(heads.Count, tails.Count); i++)
        {
            if (i < heads.Count) items.Add(heads[i]);
            if (i < tails.Count) items.Add(tails[i]);
        }

        return items;
    }

    /// <summary>Builds the inbox scene's posts in order; returns the scene (the reader is <c>Agents[2]</c>).</summary>
    public static async Task<VolumeScene> BuildInboxAsync(IEventStore store, int seed, IReadOnlyList<string> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(items);

        var scene = await VolumeScene.CreateAsync(store, seed, ct).ConfigureAwait(false);
        SubmitSceneMade? lastNamed = null;
        var i = 0;
        string Text(string what) => what + " " + (++i).ToString(CultureInfo.InvariantCulture);

        async Task Withhold(SubmitSceneMade post)
        {
            if (!await scene.ModerateAsync(post.Id, withhold: true).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the scene");
        }

        foreach (var item in items)
        {
            switch (item)
            {
                case "u":
                    _ = await scene.PostAsync(InboxBoard, Text("plain question"), Text("plain body"), author: 1).ConfigureAwait(false);
                    break;
                case "n":
                    lastNamed = await scene.PostAsync(InboxBoard, Text("withheld question"), Text("withheld body"), author: 0).ConfigureAwait(false);
                    await Withhold(lastNamed).ConfigureAwait(false);
                    break;
                case "own":
                    await Withhold(await scene.PostAsync(InboxBoard, Text("own question"), Text("own body"), author: 2).ConfigureAwait(false)).ConfigureAwait(false);
                    break;
                case "ans":
                    var asked = await scene.PostAsync(InboxBoard, Text("answered question"), Text("answered body"), author: 0).ConfigureAwait(false);
                    await Withhold(asked).ConfigureAwait(false);
                    _ = await scene.PostAsync(InboxBoard, "an answer", Text("an answer body"), author: 2, kind: "answer", parent: asked.Id).ConfigureAwait(false);
                    break;
                case "res":
                    var restored = await scene.PostAsync(InboxBoard, Text("restored question"), Text("restored body"), author: 1).ConfigureAwait(false);
                    await Withhold(restored).ConfigureAwait(false);
                    if (!await scene.ModerateAsync(restored.Id, withhold: false).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a restore");
                    break;
                case "unh":
                    await scene.AppendUnhonouredRecordAsync((await scene.PostAsync(InboxBoard, Text("unhonoured question"), Text("unhonoured body"), author: 1).ConfigureAwait(false)).Id).ConfigureAwait(false);
                    break;
                case "twin":
                    _ = await scene.PostAsync(InboxBoard, "twin", "twin", author: 0, canonicalOf: (lastNamed ?? throw new InvalidOperationException("a twin needs a named doc before it")).Digest).ConfigureAwait(false);
                    break;
                case "resolved":
                    var done = await scene.PostAsync(InboxBoard, Text("resolved question"), Text("resolved body"), author: 0).ConfigureAwait(false);
                    await Withhold(done).ConfigureAwait(false);
                    var solution = await scene.PostAsync(InboxBoard, "a solution", Text("a solution body"), author: 1, kind: "answer", parent: done.Id).ConfigureAwait(false);
                    await scene.AcceptAsync(done.Id, solution.Id, scene.Agents[0]).ConfigureAwait(false);
                    break;
                case "wans":
                    var host = scene.Made.LastOrDefault(m => m.Kind == "question") ?? await scene.PostAsync(InboxBoard, "host", "host", author: 1).ConfigureAwait(false);
                    await Withhold(await scene.PostAsync(InboxBoard, "an answer", Text("withheld answer body"), author: 0, kind: "answer", parent: host.Id).ConfigureAwait(false)).ConfigureAwait(false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(items), item, "not an item of the inbox scene");
            }
        }

        return scene;
    }

    /// <summary>Builds the boards scene's posts in order; returns the scene.</summary>
    public static async Task<VolumeScene> BuildBoardsAsync(IEventStore store, int seed, IReadOnlyList<CountsBoardItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(items);

        var scene = await VolumeScene.CreateAsync(store, seed, ct).ConfigureAwait(false);
        var i = 0;
        foreach (var item in items)
        {
            i++;
            var post = await scene.PostAsync(item.Board, "title " + i.ToString(CultureInfo.InvariantCulture), "body " + i.ToString(CultureInfo.InvariantCulture), author: item.Author).ConfigureAwait(false);
            if (item.Kind == "u") continue;
            if (!await scene.ModerateAsync(post.Id, withhold: true).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the scene");
            if (item.Kind == "r" && !await scene.ModerateAsync(post.Id, withhold: false).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a restore");
        }

        return scene;
    }

    /// <summary>The names of the code-point class (R9.90, F5): the three sort differently by UTF-16 code unit and by code point.</summary>
    public static readonly string[] CodePointNames = ["cp-\uE000", "cp-\uFFFF", "cp-\U00010000", "cp-\U0001F600", "cp-z"];

    /// <summary>The inbox of <paramref name="scene"/> through every spec of PL31 over <paramref name="reader"/>: what differs from the oracle, and whether the mode the read took is the one the oracle's count of <paramref name="expectedN"/> named docs gives. Empty means equal.</summary>
    public static async Task<IReadOnlyList<string>> InboxCheckAsync(IPositionedEventReader reader, IEventReader whole, VolumeScene scene, int expectedN, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var found = new List<string>();
        var all = (await whole.ReadAllAsync(ct).ConfigureAwait(false)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var n = ClassCEquivalence.NamedQuestionDocs(all, null, []);
        if (n != expectedN) found.Add($"the scene holds {n} named question docs, expected {expectedN}");

        var tally = new ClassCTally();
        found.AddRange(await ClassCEquivalence.InboxDifferencesAsync(reader, whole, CountedReadsTests.InboxSpecs(scene), ct, "counts ", tally).ConfigureAwait(false));
        if (tally.Pages == 0) found.Add("the run compared no page");
        if (expectedN > CountedReads.NamedDocCountCeiling && tally.NotStated == 0) found.Add("the mode was stated above the ceiling");
        if (expectedN <= CountedReads.NamedDocCountCeiling && tally.NotStated != 0) found.Add("the mode was not stated at or below the ceiling");
        return found;
    }

    /// <summary>The posts of PL31's boards scene: four boards with an unnamed doc, <paramref name="named"/> named docs among boards with an unnamed doc, wholly-named boards with a served doc and wholly-named boards with none, and, with <paramref name="codePoints"/>, the code-point class.</summary>
    public static IReadOnlyList<CountsBoardItem> BoardItems(int named, bool codePoints)
    {
        var items = new List<CountsBoardItem>();
        var fixedNamed = 0;
        foreach (var name in CodePointNames)
        {
            // A wholly-named board with a served doc (restored): it is listed with no counts in the not-stated mode, and its doc is decided in the window.
            if (!codePoints) continue;
            items.Add(new("r", name));
            fixedNamed++;
        }

        for (var i = 0; i < 4; i++) items.Add(new("u", "b-" + i, Author: i % 2));
        for (var i = 0; i < named - fixedNamed; i++)
        {
            // Named docs on boards that also have an unnamed doc (b-0 to b-3), on wholly-named boards with a served doc (w-*) and on wholly-named boards with none (x-*).
            items.Add(new(i % 3 == 0 ? "n" : "r", i % 5 == 0 ? "b-" + (i % 4) : i % 5 == 1 ? "w-" + (i % 6) : i % 5 == 2 ? "x-" + (i % 4) : "w-" + (i % 3), Author: i % 3));
        }

        for (var i = 0; i < 6; i++) items.Add(new("u", "t-" + i, Author: 1));
        return items;
    }

    /// <summary>The list of boards of PL31 over <paramref name="reader"/>, through every name cursor: what differs from the oracle, and whether the mode is the oracle's. Empty means equal.</summary>
    public static async Task<IReadOnlyList<string>> BoardsCheckAsync(IPositionedEventReader reader, IEventReader whole, IReadOnlyList<CountsBoardItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var all = (await whole.ReadAllAsync(ct).ConfigureAwait(false)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var expected = ClassCEquivalence.NamedDiscussionDocs(all, all[^1].Seq.Value, null);

        var names = items.Select(i => i.Board).Distinct(StringComparer.Ordinal).OrderBy(b => b, Comparer<string>.Create(CountedReads.CompareCodePoints)).ToList();
        var specs = new List<BoardsSpec> { new("first page", null, null, Limit: 3), new("limit 100", null, null, Limit: 100), new("one board", null, names[0], Limit: 3) };
        specs.AddRange(names.Select(n => new BoardsSpec("after " + n, null, null, NameAfter: n, Limit: 3)));
        specs.Add(new("after nothing", null, null, NameAfter: "\U0010FFFF", Limit: 3));

        var tally = new ClassCTally();
        var found = new List<string>(await ClassCEquivalence.BoardDifferencesAsync(reader, whole, specs, ct, "counts ", tally).ConfigureAwait(false));
        if (expected > CountedReads.NamedDocCountCeiling && tally.NotStated == 0) found.Add("the mode was stated above the ceiling");
        if (expected <= CountedReads.NamedDocCountCeiling && tally.NotStated != 0) found.Add("the mode was not stated at or below the ceiling");
        return found;
    }
}
