using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RL1, RL2, RL12 (errata G87, seventh part, R9.83, R9.84, R11.122): the list of boards and the inbox the read plan gives equal the whole-log answer, for a generated log whose every class is counted from its own rows (RL1's manifest, and
/// the vacuity control FRL's deleting rows); a question about a row the plan was not made for fails and is never an answer of none (RL2); and a plan read as of a bound is the log as of it (RL12). The Postgres reader's twin is in
/// <c>Curia.Infrastructure.Tests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ClassCEquivalenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The scene: a search scene's log and the class C classes after it, in a store whose clock the scene moves.</summary>
    internal static async Task<(InMemoryEventStore Store, ClassCBuilt Built, SearchSceneBuilt Search)> SceneAsync(int seed, string? omit = null)
    {
        var clock = new SteppingClock();
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var search = await SearchScene.BuildAsync(store, seed, burn: null, Ct, namedLarge: 20, twinHeavy: 24).ConfigureAwait(false);
        var built = await ClassCScene.ExtendAsync(store, search, clock, seed, burn: null, Ct, omit).ConfigureAwait(false);
        return (store, built, search);
    }

    private static readonly string[] FixedBoards = ["alpha", "beta", "ops", "Ops", "b ", "Ünï", "votesonly", "named", "forged", "lw", "lwr", "cr", "sat", "ntb", "mb-000", "mb-069", "ib", "ibmany", "nosuch", "alpha ", "ALPHA"];

    /// <summary>The boards requests of the list: every cursor bound the log offers, and each board filter the log's boards offer at a few bounds.</summary>
    public static IReadOnlyList<BoardsSpec> BoardSpecsOf(IReadOnlyList<AppendedEvent> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        var specs = ClassCEquivalence.BoundsOf(all).Select(b => new BoardsSpec("bound-" + ClassCEquivalence.BoundText(b), b, null)).ToList();
        var longBoards = all.Where(e => e.Event.Type.Value == "post.accepted").Select(e => ((Curia.Canon.Json.JsonValue.String)((Curia.Canon.Json.JsonValue.Object)e.Event.Payload).Members.First(m => m.Key == "board").Value).Value).Where(b => b.Length >= 3000).Distinct(StringComparer.Ordinal).ToArray();
        var boards = longBoards.Concat(FixedBoards).ToArray();
        var bounds = new long?[] { null, all[all.Count / 2].Seq.Value, all[^1].Seq.Value - 3 };
        foreach (var board in boards)
            foreach (var bound in bounds)
                specs.Add(new BoardsSpec($"board-{board}-{ClassCEquivalence.BoundText(bound)}", bound, board));

        return specs;
    }

    /// <summary>The inbox requests: the class C reader through every board, tag set and limit that reaches a class, every other agent and a stranger through the two common boards, and the requests that let the log move between two pages.</summary>
    public static IReadOnlyList<InboxSpec> InboxSpecsOf(ClassCBuilt c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var specs = new List<InboxSpec>();
        var boards = new string?[] { null, "ib", "ibtags", "ibmany", "ibnamed", "ibtwin", "ibalone", "alpha", "beta", "nosuch" };
        var tagSets = new IReadOnlyList<string>?[] { null, ["rust"], ["RUST", "go"], ["İ"], ["ϴ"], ["K"], ["\U00010400"], ["seventh"], ["nosuch"], [new string('t', 120)], ["rust", "nosuch"] };
        foreach (var board in boards)
            foreach (var tags in tagSets)
                specs.Add(new InboxSpec($"reader-{board ?? "all"}-{(tags is null ? "notags" : string.Join('+', tags.Select(t => t.Length > 6 ? "long" : t)))}", c.Reader, board, tags, 25));

        foreach (var limit in new[] { 1, 3, 100 })
            foreach (var board in new string?[] { null, "ibmany", "ib", "ibnamed" })
                specs.Add(new InboxSpec($"reader-{board ?? "all"}-limit{limit}", c.Reader, board, null, limit));

        foreach (var (agent, i) in c.Agents.Select((a, i) => (a, i)))
            foreach (var board in new string?[] { null, "ib", "alpha" })
                specs.Add(new InboxSpec($"agent{i}-{board ?? "all"}", agent, board, null, 7));

        foreach (var role in new[] { "long-3000", "long-cap" })
            specs.Add(new InboxSpec("reader-" + role, c.Reader, c.Roles[role].Board, null, 25));

        specs.Add(new InboxSpec("stranger", "https://agents.example/stranger", null, null, 25));
        specs.Add(new InboxSpec("between-late-question", c.Reader, "ibmany", null, 25, c.Late));
        specs.Add(new InboxSpec("between-late-acceptance", c.Agents[5], "ib", null, 2, c.LateAccept));
        specs.Add(new InboxSpec("between-withhold-all", c.Reader, null, null, 3, c.LateWithholdAll));
        specs.Add(new InboxSpec("between-declaration", c.Agents[0], "ibdis", null, 1, c.LateDeclare));
        return specs;
    }

    private static async Task<IReadOnlyList<AppendedEvent>> AllOf(IEventStore store) => Require(await store.ReadAllAsync(Ct).ConfigureAwait(false));

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    /// <summary>RL1 (the manifest): every class of the list is in the generated log, counted from its own rows.</summary>
    [Fact]
    public async Task RL1_EveryClassOfTheListIsInTheGeneratedLog()
    {
        var (store, built, _) = await SceneAsync(1);
        Assert.Empty(ClassCManifest.Missing(await AllOf(store), built.Reader));
    }

    /// <summary>RL1 / FRL (vacuity control): a class deleted from the generator turns the manifest red, one class at a time.</summary>
    [Theory]
    [InlineData("many-boards")]
    [InlineData("latest-withheld")]
    [InlineData("board-all-restored")]
    [InlineData("clock-regression")]
    [InlineData("named-twin-board")]
    [InlineData("single-author-twice")]
    [InlineData("inbox-own-open")]
    [InlineData("inbox-own-resolved")]
    [InlineData("inbox-answered-open")]
    [InlineData("inbox-answered-resolved")]
    [InlineData("inbox-answered-withheld-question")]
    [InlineData("inbox-answer-withheld")]
    [InlineData("inbox-accepted-twice")]
    [InlineData("inbox-exotic-tags")]
    [InlineData("inbox-many-open")]
    [InlineData("inbox-twin-questions")]
    [InlineData("inbox-named-open")]
    [InlineData("inbox-comment-only")]
    [InlineData("inbox-revised-answer")]
    [InlineData("inbox-question-revision")]
    [InlineData("inbox-unnamed-board")]
    [InlineData("inbox-disputed")]
    [InlineData("long-board")]
    public async Task RL1_ADeletedClassTurnsTheManifestRed(string omitted)
    {
        var (store, built, _) = await SceneAsync(1, omitted);
        var all = await AllOf(store);
        var missing = ClassCManifest.Missing(all, built.Reader);
        Assert.True(missing.Any(m => m.StartsWith(omitted + " ", StringComparison.Ordinal)), $"deleting {omitted} left its count at {ClassCManifest.Count(all, built.Reader)[omitted]}, over its minimum {ClassCManifest.Minimums[omitted]}");
    }

    /// <summary>RL1: the list of boards of the plan, over the reference reader, equals the base's for every cursor bound and board.</summary>
    [Fact]
    public async Task RL1_TheListOfBoardsOfThePlanEqualsTheWholeLogListAtEveryBound()
    {
        var (store, built, _) = await SceneAsync(1);
        var all = await AllOf(store);
        Assert.Empty(ClassCManifest.Missing(all, built.Reader));

        var tally = new ClassCTally();
        var differences = await ClassCEquivalence.BoardDifferencesAsync(store, store, BoardSpecsOf(all), Ct, "reference ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Reads > 100 && tally.Boards > 2000 && tally.Bounded > 60, $"the run compared too little: {tally.Reads} reads, {tally.Boards} board rows, {tally.Bounded} below the newest bound");
    }

    /// <summary>RL1: the inbox of the plan, over the reference reader, equals the base's for every reader, board, tag set and limit, through every page, and across a question, an acceptance, a withhold and a declaration that land between two pages.</summary>
    [Fact]
    public async Task RL1_TheInboxOfThePlanEqualsTheWholeLogInboxThroughEveryPage()
    {
        var (store, built, _) = await SceneAsync(1);
        Assert.Empty(ClassCManifest.Missing(await AllOf(store), built.Reader));

        var tally = new ClassCTally();
        var specs = InboxSpecsOf(built);
        var differences = await ClassCEquivalence.InboxDifferencesAsync(store, store, specs, Ct, "reference ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Pages > 250 && tally.Hits > 600 && tally.Cursors > 25 && tally.Unmatched > 5 && tally.Counted > 2000, $"the run compared too little: {tally.Pages} pages, {tally.Hits} hits, {tally.Cursors} cursors, {tally.Unmatched} unmatched, {tally.Counted} counted");
        Assert.True(tally.Disputed > 0, "no page held a disputed post");

        // The hooks that move the log between two pages ran (a hook that did not run leaves a pass that tested nothing).
        var after = await AllOf(store);
        Assert.True(after.Count(e => e.Event.Type.Value == "log.declaration-key") >= 2, "the late declaration did not land");
        Assert.True(after.Count(e => e.Event.Type.Value == "agent.key-compromised") >= 2, "the late declaration did not land");
        Assert.True(after.Count(e => e.Event.Type.Value == "answer.accepted") >= 3, "the late acceptance did not land");
    }

    /// <summary>
    /// RL12: a plan read as of a bound sees the log as of it (the docs, the moderation, the keys, the high-water mark), and says where the log really ends. A withhold, a restoration and an acceptance after the bound are not in it.
    /// </summary>
    [Fact]
    public async Task RL12_APlanReadAsOfABoundSeesTheLogAsOfItAndSaysWhereTheLogEnds()
    {
        var (store, _, _) = await SceneAsync(2);
        var all = await AllOf(store);
        var mid = all[all.Count / 3].Seq.Value;
        var read = await BoardsRead.ReadAsync(store, ReadScene.Verifier, SearchEquivalence.Rules, mid, null, null, 100, Ct);
        Assert.Equal(mid, read.HighWater);
        Assert.Equal(all[^1].Seq.Value, read.Slice.Newest.Value);
        Assert.All(read.Slice.Rows, r => Assert.True(r.Event.Seq.Value <= mid));

        var now = await BoardsRead.ReadAsync(store, ReadScene.Verifier, SearchEquivalence.Rules, null, null, null, 100, Ct);
        Assert.Equal(now.HighWater, now.Slice.Newest.Value);
        Assert.NotEqual(now.Rows, read.Rows);
    }

    /// <summary>RL2: a decision about a row the plan was not made for fails: a hit the page was not read for, and a docs clause the read did not run.</summary>
    [Fact]
    public async Task RL2_AQuestionAboutARowThePlanWasNotMadeForFailsAndIsNeverNone()
    {
        var (store, built, _) = await SceneAsync(3);
        var agent = Require(AgentId.Parse(built.Reader));
        var read = await InboxRead.ReadAsync(store, ReadScene.Verifier, SearchEquivalence.Rules, agent, "ib", [], null, 3, Ct);
        Assert.NotEmpty(read.Hits);

        Assert.Throws<OutOfScopeException>(() => read.ViewOf("01NOSUCHPOST0000000000000A"));
        Assert.Throws<OutOfScopeException>(() => read.ViewOf(built.Roles["ib-twin"].Id));   // a post of the board the page was not cut to
        Assert.Throws<OutOfScopeException>(() => read.Slice.DocsOf(ReadClause.BoardTally(SearchEquivalence.Rules, null)));
        Assert.Throws<OutOfScopeException>(() => SearchRead.BoardBearsServed(read.Slice, "a board no clause of this read asked for", read.Servable));
    }

    /// <summary>The reference semantics of the aggregates answers over an empty log as the whole-log fold does: no board and no question.</summary>
    [Fact]
    public async Task RL1_AnEmptyLogListsNoBoardAndNoQuestion()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var boards = await BoardsRead.ReadAsync(store, ReadScene.Verifier, SearchEquivalence.Rules, null, null, null, 100, Ct);
        Assert.Empty(boards.Rows);
        Assert.Equal(0, boards.HighWater);

        var inbox = await InboxRead.ReadAsync(store, ReadScene.Verifier, SearchEquivalence.Rules, Require(AgentId.Parse("https://agents.example/nobody")), null, [], null, 25, Ct);
        Assert.Empty(inbox.Hits);
        Assert.Equal(0, inbox.Matching);
        Assert.Null(inbox.Next);
    }
}
