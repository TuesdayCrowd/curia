using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Retrieval;

namespace Curia.Application.Tests.Reads;

/// <summary>What one request cost in signatures and in rows (PL22's tuple): the primitive calls the verifier made and the event rows the plan returned.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record VolumeCost(int Signatures, int Rows);

/// <summary>The three readers' costs at one number of records.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record VolumeCosts(VolumeCost Search, VolumeCost SearchClean, VolumeCost Inbox, VolumeCost Duplicate, VolumeCost DuplicateBoard);

/// <summary>
/// PL22 to PL27 over any reader (amendment 3): the scene whose candidates are withheld, restored, unhonoured and twinned on purpose, the cost of a request in signatures and rows, and the page-level comparison of each reader with the
/// whole-log oracle (the base's own code over the whole log). The tuple probe is the one that carries information: a decision-equality probe cannot see a read that is silently slow, and a probe whose moderated posts are never candidates is vacuous.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class VolumeProbes
{
    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>
    /// The scene: on the board <c>vb</c>, a withheld question (the top hit of "zebra quartz"), a served one, a withheld and restored one, one under an unhonoured record, a withheld post with an unmoderated twin, an answer to the served
    /// question; on the board <c>wb</c> one question, withheld (a board whose every discussion post is moderated); on <c>xb</c> two questions, one withheld and one served.
    /// </summary>
    public static async Task<VolumeScene> BuildAsync(IEventStore store, int seed, CancellationToken ct)
    {
        var scene = await VolumeScene.CreateAsync(store, seed, ct).ConfigureAwait(false);
        var withheld = await scene.PostAsync("vb", "zebra quartz gazette", "zebra quartz gazette body", author: 0).ConfigureAwait(false);
        var served = await scene.PostAsync("vb", "zebra quartz harbor", "zebra quartz harbor body", author: 0).ConfigureAwait(false);
        var restored = await scene.PostAsync("vb", "zebra opal", "zebra opal body", author: 1).ConfigureAwait(false);
        var unhonoured = await scene.PostAsync("vb", "zebra quartz unhonoured", "zebra unhonoured body", author: 1).ConfigureAwait(false);
        var first = await scene.PostAsync("vb", "zebra twin", "zebra twin body", author: 0).ConfigureAwait(false);
        _ = await scene.PostAsync("vb", "zebra twin", "zebra twin body", author: 0, canonicalOf: first.Digest).ConfigureAwait(false);
        _ = await scene.PostAsync("vb", "an answer", "zebra answer", author: 1, kind: "answer", parent: served.Id).ConfigureAwait(false);
        var wholly = await scene.PostAsync("wb", "zebra wholly moderated", "zebra wholly body", author: 0).ConfigureAwait(false);
        var solo = await scene.PostAsync("zb", "zebra solo", "zebra solo body", author: 3).ConfigureAwait(false);
        var mixedA = await scene.PostAsync("xb", "zebra mixed one", "zebra mixed one body", author: 0).ConfigureAwait(false);
        _ = await scene.PostAsync("xb", "zebra mixed two", "zebra mixed two body", author: 0).ConfigureAwait(false);

        foreach (var id in new[] { withheld.Id, restored.Id, first.Id, wholly.Id, solo.Id, mixedA.Id })
            if (!await scene.ModerateAsync(id, withhold: true).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the scene");

        if (!await scene.ModerateAsync(restored.Id, withhold: false).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a restore");
        await scene.AppendUnhonouredRecordAsync(unhonoured.Id).ConfigureAwait(false);
        return scene;
    }

    /// <summary>
    /// The twin storm (C5, the incomplete case): twelve digests stored forty times each outrank everything (480 unnamed rows, fewer than 200 distinct digests among the first 400, so the exact second statement runs), 190 single posts
    /// follow, and between the twins and the singles rank three named posts that moderation serves (withheld then restored) and one it does not (withheld). The 200th distinct digest ranks after the 400th row, so a named side cut at the
    /// 400th row loses the served three that the oracle's page holds. Returns the specs to run over it.
    /// </summary>
    public static async Task<IReadOnlyList<SearchSpec>> BuildStormAsync(VolumeScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);

        for (var d = 0; d < 12; d++)
        {
            var first = await scene.PostAsync("sb", "qzx qzx qzx qzx", "storm twin " + d, author: 0).ConfigureAwait(false);
            for (var t = 1; t < 40; t++) _ = await scene.PostAsync("sb", "qzx qzx qzx qzx", "storm twin " + d, author: 0, canonicalOf: first.Digest).ConfigureAwait(false);
        }

        for (var i = 0; i < 190; i++) _ = await scene.PostAsync("sb", "qzx qzx single " + i.ToString(CultureInfo.InvariantCulture), "storm single " + i.ToString(CultureInfo.InvariantCulture), author: 0).ConfigureAwait(false);

        var served = new List<SubmitSceneMade>();
        for (var i = 0; i < 3; i++) served.Add(await scene.PostAsync("sb", "qzx qzx qzx named " + i.ToString(CultureInfo.InvariantCulture), "storm named " + i.ToString(CultureInfo.InvariantCulture), author: 1).ConfigureAwait(false));
        var gone = await scene.PostAsync("sb", "qzx qzx qzx named gone", "storm named gone", author: 1).ConfigureAwait(false);
        foreach (var post in served)
            if (!await scene.ModerateAsync(post.Id, withhold: true).ConfigureAwait(false) || !await scene.ModerateAsync(post.Id, withhold: false).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the storm");
        if (!await scene.ModerateAsync(gone.Id, withhold: true).ConfigureAwait(false)) throw new InvalidOperationException("the writer refused a record of the storm");
        return [new SearchSpec("storm", "qzx", Limit: 100), new SearchSpec("storm on sb", "qzx", Board: "sb", Limit: 25)];
    }

    /// <summary>The searches the equivalence runs over the scene, by name.</summary>
    public static IReadOnlyList<SearchSpec> SearchSpecs(VolumeScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return
    [
        new("zebra", "zebra"),
        new("zebra quartz", "zebra quartz"),
        new("zebra on vb", "zebra", Board: "vb"),
        new("zebra on wb", "zebra", Board: "wb"),
        new("zebra on xb", "zebra", Board: "xb"),
        new("listing on wb", null, Board: "wb"),
        new("zebra by author 0", "zebra", Author: scene.Agents[0]),
        new("zebra by author 1", "zebra", Author: scene.Agents[1]),
        new("zebra by author 3 (every post withheld)", "zebra", Author: scene.Agents[3]),
        new("listing by author 3", null, Author: scene.Agents[3]),
        new("a board nobody posted to", "zebra", Board: "nowhere"),
        new("limit 2", "zebra", Limit: 2),
    ];
    }

    /// <summary>Every difference between the oracle and <paramref name="reader"/> for the scene's searches, inboxes and near-duplicate checks. Empty means the three readers are equal to the whole log at the page.</summary>
    public static async Task<IReadOnlyList<string>> DifferencesAsync(IPositionedEventReader reader, IEventReader whole, VolumeScene scene, int seed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scene);

        var found = new List<string>();
        found.AddRange(await SearchEquivalence.DifferencesAsync(reader, whole, SearchSpecs(scene), ct, "volume ").ConfigureAwait(false));
        found.AddRange(await ClassCEquivalence.InboxDifferencesAsync(reader, whole,
        [
            new("inbox reader", scene.Agents[2]),
            new("inbox author 0", scene.Agents[0]),
            new("inbox vb", scene.Agents[2], Board: "vb"),
            new("inbox wb", scene.Agents[2], Board: "wb"),
            new("inbox xb", scene.Agents[2], Board: "xb"),
            new("inbox nowhere", scene.Agents[2], Board: "nowhere"),
            new("inbox limit 1", scene.Agents[2], Limit: 1),
        ], ct, "volume ").ConfigureAwait(false));
        found.AddRange(await SubmitEquivalence.DuplicateDifferencesAsync(reader, whole, [.. scene.Made.Where(m => m.Kind is "question")], seed, ct).ConfigureAwait(false));
        return found;
    }

    /// <summary>
    /// PL26 and PL25's two probes over any reader: the streams of a board's discussion posts are read only when every one of them is moderated (<c>BoardDiscussionStreams</c>), and the existence probe returns its named docs only when
    /// no unnamed doc matches. Returns a description of every way either failed; empty means both hold.
    /// </summary>
    public static async Task<IReadOnlyList<string>> GuardsAsync(IPositionedEventReader reader, VolumeScene scene, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(scene);

        var found = new List<string>();
        var rules = SearchEquivalence.Rules;

        // A board with an unmoderated discussion post reads no stream; a board whose every post is moderated reads each stream (the post's own row and its record).
        var mixed = await reader.ReadAsync(ReadPlan.Of(ReadClause.BoardDiscussionStreams("vb")), ct).ConfigureAwait(false);
        if (mixed.Rows.Count != 0) found.Add($"a board with an unmoderated post read {mixed.Rows.Count} stream row(s)");

        var wholly = await reader.ReadAsync(ReadPlan.Of(ReadClause.BoardDiscussionStreams("wb")), ct).ConfigureAwait(false);
        var whollyPost = scene.Made.First(m => m.Board == "wb");
        if (!wholly.Rows.Any(r => r.Event.AggregateId.Value == whollyPost.Id && r.Event.Event.Type.Value == "moderation.applied")) found.Add("a wholly moderated board read no record of its post");
        if (!wholly.Scope.CoversAggregate(whollyPost.Id)) found.Add("the stream of a wholly moderated board's post is not in the slice's scope");

        var nowhere = await reader.ReadAsync(ReadPlan.Of(ReadClause.BoardDiscussionStreams("nowhere")), ct).ConfigureAwait(false);
        if (nowhere.Rows.Count != 0) found.Add("a board with no post read a stream");

        // The existence probe: an author with an unnamed post returns no named doc (one unnamed doc is proof enough); an author whose every post is named returns them and no unnamed doc.
        async Task<DocsResult> Probe(string author)
        {
            var clause = ReadClause.IndexedDocs(new DocsRequest(new DocFilter(null, [], [], author), null, Ranked: false, Digests: null, Bound: null, PlainLimit: 1, rules));
            return (await reader.ReadAsync(ReadPlan.Of(clause), ct).ConfigureAwait(false)).Docs.Values.Single();
        }

        var withUnnamed = await Probe(scene.Agents[0]).ConfigureAwait(false);
        if (withUnnamed.Unnamed.IsEmpty) found.Add("the author with an unmoderated post has no unnamed doc");
        if (!withUnnamed.Named.IsEmpty) found.Add($"the existence probe returned {withUnnamed.Named.Length} named doc(s) beside an unnamed one");

        var onlyNamed = await Probe(scene.Agents[3]).ConfigureAwait(false);
        if (!onlyNamed.Unnamed.IsEmpty) found.Add("the author whose every post is withheld has an unnamed doc");
        if (onlyNamed.Named.IsEmpty) found.Add("the existence probe returned no named doc for an author whose every post is named");
        return found;
    }

    private static PostEnvelope EnvelopeOf(SubmitSceneMade post, string board) =>
        Require(PostEnvelope.Read((JsonValue.Object)Require(JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(post.Canonical.Replace($"\"board\":\"{post.Board}\"", $"\"board\":\"{board}\"", StringComparison.Ordinal))))));

    /// <summary>The cost of each reader at the log as it stands, with a withheld post among its candidates (and, for the clean search, none).</summary>
    public static async Task<VolumeCosts> CostsAsync(IPositionedEventReader reader, IEventReader whole, VolumeScene scene, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scene);

        async Task<VolumeCost> SearchAsync(string text, string? board)
        {
            var verifier = CountedScene.CountingVerifier(out var calls);
            var spec = new SearchSpec("cost", text, Board: board, Limit: 10);
            var search = SearchEquivalence.SearcherOf(spec);
            var prepared = Require(await search.PrepareAsync(RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), ct).ConfigureAwait(false));
            var read = await SearchRead.ReadAsync(reader, verifier, search, SearchEquivalence.Rules, prepared, board, null, ct).ConfigureAwait(false);
            _ = Require(HybridSearch.Search(read, prepared));
            return new VolumeCost(calls(), read.Slice.Rows.Count);
        }

        var searched = await SearchAsync("zebra quartz", null).ConfigureAwait(false);
        var clean = await SearchAsync("harbor", null).ConfigureAwait(false);

        var inboxVerifier = CountedScene.CountingVerifier(out var inboxCalls);
        var inbox = await InboxRead.ReadAsync(reader, inboxVerifier, SearchEquivalence.Rules, Require(AgentId.Parse(scene.Agents[2])), null, [], null, 25, ct).ConfigureAwait(false);

        async Task<VolumeCost> DuplicateAsync(SubmitSceneMade post, string board)
        {
            var verifier = CountedScene.CountingVerifier(out var calls);
            // The vector index is made once, before the records no request names are added: a post that is a neighbour is a candidate and is decided (at most a constant of them), which this probe is not about.
            var embedder = new HashedNGramEmbedder();
            var index = scene.VectorIndex ??= new InMemoryVectorIndex();
            if (scene.VectorIndexed is false)
            {
                Require(await new EmbeddingIndexer(embedder, index).ReconcileAsync(whole, ct).ConfigureAwait(false));
                scene.VectorIndexed = true;
            }

            var check = new DuplicateCheck(embedder, index, RetrievalRows.Hashed.Thresholds);
            var envelope = EnvelopeOf(post, board);
            var prepared = Require(await check.PrepareAsync(envelope, ct).ConfigureAwait(false));
            var read = await DuplicateRead.ReadAsync(reader, verifier, prepared, boardNewAsked: true, ct).ConfigureAwait(false);
            _ = read.BoardNew;
            return new VolumeCost(calls(), read.Slice.Rows.Count);
        }

        var withheld = scene.Made.First(m => m.Board == "vb" && m.Canonical.Contains("gazette", StringComparison.Ordinal));
        var wholly = scene.Made.First(m => m.Board == "wb");
        return new VolumeCosts(
            searched,
            clean,
            new VolumeCost(inboxCalls(), inbox.Slice.Rows.Count),
            await DuplicateAsync(withheld, "vb").ConfigureAwait(false),
            await DuplicateAsync(wholly, "wb").ConfigureAwait(false));
    }

    /// <summary>Equal costs, field by field, with the name of the first that moved.</summary>
    public static string? FirstDifference(VolumeCosts a, VolumeCosts b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        foreach (var (name, x, y) in new[] { ("search", a.Search, b.Search), ("clean search", a.SearchClean, b.SearchClean), ("inbox", a.Inbox, b.Inbox), ("duplicate", a.Duplicate, b.Duplicate), ("duplicate on a wholly moderated board", a.DuplicateBoard, b.DuplicateBoard) })
            if (x != y) return string.Create(CultureInfo.InvariantCulture, $"{name}: {x} against {y}");

        return null;
    }
}
