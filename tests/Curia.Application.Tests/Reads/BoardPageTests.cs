using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>What the whole log's folds say a board's page is, at the instant of the read: the old whole-board fold, kept here as the oracle (errata G92, R14.20), restricted to <c>seq &lt;= bound</c>, cut after a position and at a limit.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class BoardPageReference
{
    private readonly IReadOnlyList<AppendedEvent> _all;
    private readonly IReadOnlyList<PostView> _posts;
    private readonly Func<string, bool> _servable;
    private readonly Func<PostView, string> _describe;

    private BoardPageReference(IReadOnlyList<AppendedEvent> all, IReadOnlyList<PostView> posts, Func<string, bool> servable, Func<PostView, string> describe)
    {
        _all = all;
        _posts = posts;
        _servable = servable;
        _describe = describe;
    }

    public static BoardPageReference Of(IReadOnlyList<AppendedEvent> all)
    {
        var whole = ReadScene.Verifier.OfLog(all);
        var posts = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var standings = whole.Standings();
        var disputed = DisputedPosts.Fold(whole, posts);
        var verification = VerificationProjector.Fold(posts, standings, Servable, disputed);
        var corrections = CorrectionIndex.Fold(posts, Servable);
        var accepted = AcceptedAnswerIndex.Fold(all, posts, Servable);
        var acta = ActaLog.Fold(all).Match<ActaLog?>(a => a, _ => null);
        return new BoardPageReference(all, posts, Servable, p => ServedPageScene.Describe(p, Servable, standings, disputed, verification, corrections, accepted, acta, null));
    }

    /// <summary>The page: the served discussion posts of the board with <c>after &lt; seq &lt;= bound</c>, in order, at most <paramref name="limit"/>, and whether another follows.</summary>
    public (IReadOnlyList<string> Ids, IReadOnlyList<string> Described, bool More) Page(string board, long bound, long after, int limit)
    {
        var seqOf = _all.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType).ToDictionary(e => e.AggregateId.Value, e => e.Seq.Value, StringComparer.Ordinal);
        var candidates = _posts.Where(p => p.Board == board && _servable(p.PostId) && PostKinds.TryParse(p.Kind, out var k) && PostKinds.IsDiscussion(k) && seqOf[p.PostId] > after && seqOf[p.PostId] <= bound).ToArray();
        var page = candidates.Take(limit).ToArray();
        return ([.. page.Select(p => p.PostId)], [.. page.Select(_describe)], candidates.Length > limit);
    }

    /// <summary>Every board name a post of the log is on.</summary>
    public IReadOnlyList<string> Boards => [.. _posts.Select(p => p.Board).Distinct(StringComparer.Ordinal)];

    public int Count(string board) => Page(board, long.MaxValue, 0, int.MaxValue).Ids.Count;
}

/// <summary>
/// BP1 to BP8 (errata G92, R9.85, R9.86, R11.113 (rev. 6), R14.20): a board's page, read through the plan, equals the whole log's fold restricted to its bound, page by page, for a generated log whose every class is counted from its
/// own rows (BP1's manifest, shown load-bearing by omission), over a log that moves between pages (BP3), with the boundary off-by-ones named (BP4, BP5), the docs set the listing (BP6) and the read scoped to the page (BP7, BP8).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(InMemoryEventStore Store, BoardPageBuilt Built)> SceneAsync(int seed, string? omit = null)
    {
        var clock = new SteppingClock();
        var store = new InMemoryEventStore(clock, new PermissiveLifecycleAppendGate());
        var search = await SearchScene.BuildAsync(store, seed, burn: null, Ct, namedLarge: 20, twinHeavy: 24).ConfigureAwait(false);
        var built = await BoardPageScene.ExtendAsync(store, search, clock, seed, Ct, omit).ConfigureAwait(false);
        return (store, built);
    }

    internal static async Task<IReadOnlyList<AppendedEvent>> LogAsync(InMemoryEventStore store) =>
        (await store.ReadAllAsync(Ct).ConfigureAwait(false)).Match(v => v, e => throw new InvalidOperationException(e.Type));

    private static BoardName Board(string name) => BoardName.Parse(name).Match(v => v, e => throw new InvalidOperationException(e.Type));

    /// <summary>One page through the plan, and the folds' own description of each post it rendered.</summary>
    internal static async Task<(ServedPageRead Page, IReadOnlyList<string> Ids, IReadOnlyList<string> Described)> ReadPageAsync(IPositionedEventReader reader, string board, long? bound, long after, int limit)
    {
        var page = await ServedPageRead.OfBoardPageAsync(reader, ReadScene.Verifier, SearchEquivalence.Rules, Board(board), bound, after, limit, Ct).ConfigureAwait(false);
        var context = page.Context;
        return (page, [.. page.Rendered.Select(p => p.PostId)], [.. page.Rendered.Select(p => ServedPageScene.Describe(p, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, null))]);
    }

    /// <summary>BP1: every class the generator names is reached, counted from the log.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BP1_TheGeneratedLogReachesEveryClassOfBoardPage(int seed)
    {
        var (store, _) = await SceneAsync(seed);
        Assert.Empty(BoardPageManifest.Missing(await LogAsync(store)));
    }

    /// <summary>BP1 (vacuity): a scene built without a class is below that class's minimum, so the manifest goes red for each (FSS27's form).</summary>
    [Theory]
    [MemberData(nameof(OmittableClasses))]
    public async Task BP1_EachClassIsLoadBearing_ASceneWithoutItIsBelowItsMinimum(string omitted)
    {
        var (store, _) = await SceneAsync(1, omitted);
        Assert.Contains(omitted, BoardPageManifest.Missing(await LogAsync(store)));
    }

    public static TheoryData<string> OmittableClasses() => new(BoardPageScene.Classes.Where(c => c != "signals-on-board" || true));

    /// <summary>BP2 (M1): the pages of every board, at several limits, are the reference listing: ids, order and each post's decided members; the last page alone has no next page; no page but the last is short.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BP2_TheWalkOfEveryBoardEqualsTheWholeLogsFoldAtEveryLimit(int seed)
    {
        var (store, _) = await SceneAsync(seed);
        await BoardPageChecks.WalkEveryBoardAsync(store, () => LogAsync(store), Ct);
    }

    /// <summary>BP3 (M2): the log moves between page 1 and page 2, and the bound and the moderation each do their own job: the bound fixes membership, the log as it stands decides the rest.</summary>
    [Theory]
    [InlineData("append")]
    [InlineData("other-board")]
    [InlineData("withhold-later")]
    [InlineData("withhold-returned")]
    [InlineData("restore-ahead")]
    [InlineData("declare")]
    [InlineData("revision")]
    [InlineData("revision-ahead")]
    [InlineData("accept")]
    public async Task BP3_TheLogMovesBetweenPagesAndEachPageIsTheReferenceAtItsOwnRead(string move)
    {
        var (store, built) = await SceneAsync(1);
        await BoardPageChecks.MoveBetweenPagesAsync(store, () => LogAsync(store), built, move, Ct);
    }

    /// <summary>BP4 (M5, M6): the boundary off-by-ones. A board of exactly the limit has no next page; of limit + 1, one then a page of one; a withheld limit + 1-th gives none; a served named post beyond the unnamed gives one.</summary>
    [Fact]
    public async Task BP4_TheBoundaryOffByOnesOfTheNextPage()
    {
        var (store, _) = await SceneAsync(1);
        var reference = BoardPageReference.Of(await LogAsync(store));

        var exactly = await ReadPageAsync(store, "pg-3", null, 0, BoardPageScene.Limit);
        Assert.False(exactly.Page.More);
        Assert.Equal(BoardPageScene.Limit, exactly.Ids.Count);

        var plusOne = await ReadPageAsync(store, "pg-4", null, 0, BoardPageScene.Limit);
        Assert.True(plusOne.Page.More);
        var rest = await ReadPageAsync(store, "pg-4", plusOne.Page.Slice.HighWater.Value, plusOne.Page.SeqOf(plusOne.Page.Rendered[^1]), BoardPageScene.Limit);
        Assert.Single(rest.Ids);
        Assert.False(rest.Page.More);

        var twice = await ReadPageAsync(store, "pg-6", null, 0, BoardPageScene.Limit);
        var twiceRest = await ReadPageAsync(store, "pg-6", twice.Page.Slice.HighWater.Value, twice.Page.SeqOf(twice.Page.Rendered[^1]), BoardPageScene.Limit);
        Assert.True(twice.Page.More);
        Assert.False(twiceRest.Page.More);

        // pg-named withholds its first, third (the limit-th) and fourth (the limit + 1-th) posts: the first page is topped up from the rest, and More says the board goes on.
        var named = await ReadPageAsync(store, "pg-named", null, 0, BoardPageScene.Limit);
        Assert.Equal(reference.Page("pg-named", long.MaxValue, 0, BoardPageScene.Limit).Ids, named.Ids);
        Assert.Equal(BoardPageScene.Limit, named.Ids.Count);
        Assert.True(named.Page.More);

        // M5: the limit + 1-th doc withheld and nothing beyond it gives no next page. The 12-post board at limit 1 with only the withheld tail would; here: limit equal to the served count.
        var served = reference.Count("pg-named");
        var whole = await ReadPageAsync(store, "pg-named", null, 0, served);
        Assert.False(whole.Page.More);
        Assert.Equal(served, whole.Ids.Count);
        var short1 = await ReadPageAsync(store, "pg-named", null, 0, served - 1);
        Assert.True(short1.Page.More);
    }

    /// <summary>
    /// BP3 (M2 (i), where the bound is the only thing that can keep the post out): the second page of a board of limit + 1 posts is its last, so a post appended after page 1 would be on it if the bound were not the cursor's.
    /// </summary>
    [Fact]
    public async Task BP3_APostAppendedAfterPageOneOfAShortBoardIsNotOnItsLastPage()
    {
        var (store, built) = await SceneAsync(1);
        var first = await ReadPageAsync(store, "pg-4", null, 0, BoardPageScene.Limit);
        var bound = first.Page.Slice.HighWater.Value;
        await built.LateAppendShort();

        var second = await ReadPageAsync(store, "pg-4", bound, first.Page.SeqOf(first.Page.Rendered[^1]), BoardPageScene.Limit);
        Assert.Single(second.Ids);
        Assert.DoesNotContain(built.Roles["late-append-short"].Id, second.Ids);
        Assert.False(second.Page.More);
        Assert.Contains(built.Roles["late-append-short"].Id, (await ReadPageAsync(store, "pg-4", null, 0, 100)).Ids);
    }

    /// <summary>BP5: a board no post bears, and the same name differing only in case or NFC form, are told apart exactly.</summary>
    [Fact]
    public async Task BP5_BoardsThatDifferOnlyInCaseOrNfcFormAreDifferentBoards()
    {
        var (store, _) = await SceneAsync(1);
        var reference = BoardPageReference.Of(await LogAsync(store));
        foreach (var board in new[] { "Pg-Case", "pg-case", "café", "café", "pg-nothing" })
        {
            var read = await ReadPageAsync(store, board, null, 0, 100);
            Assert.Equal(reference.Page(board, long.MaxValue, 0, 100).Ids, read.Ids);
        }

        Assert.NotEmpty((await ReadPageAsync(store, "Pg-Case", null, 0, 100)).Ids);
        Assert.NotEmpty((await ReadPageAsync(store, "pg-case", null, 0, 100)).Ids);
        Assert.Empty((await ReadPageAsync(store, "pg-nothing", null, 0, 100)).Ids);
    }

    /// <summary>BP6 (M7): the docs set of a board is the listing the reference counts, and a vote and a verification on the board are no doc.</summary>
    [Fact]
    public async Task BP6_TheDocsOfABoardAreTheServedListing()
    {
        var (store, _) = await SceneAsync(1);
        var reference = BoardPageReference.Of(await LogAsync(store));
        foreach (var board in reference.Boards.Where(b => BoardName.Parse(b).TryGetValue(out _, out _)))
        {
            var page = await ReadPageAsync(store, board, null, 0, Math.Max(1, reference.Count(board)));
            Assert.Equal(reference.Count(board), page.Ids.Count);
        }
    }

    /// <summary>BP7: the read is scoped to the page. A page of five posts by many authors does not read the stream of an author none of them is.</summary>
    [Fact]
    public async Task BP7_ThePageReadsItsAuthorsAndNotTheBoardsOtherAuthors()
    {
        var (store, built) = await SceneAsync(1);
        var read = await ReadPageAsync(store, "pg-main", null, 0, 1);
        Assert.Single(read.Ids);

        // The first post is a question by A(0): its author's posts are in the read, and the finding's author (A(5)), whose post is on a later page, is not.
        Assert.True(read.Page.Slice.Scope.CoversAggregate(built.Roles["main-q"].Author));
        Assert.False(read.Page.Slice.Scope.CoversAggregate(built.Roles["main-f"].Id));
    }

    /// <summary>BP7: a page after a cursor reads the authors of its own candidates and not the authors of the named posts the cursor is past (a withheld post behind the cursor needs nothing read for it).</summary>
    [Fact]
    public async Task BP7_APageAfterTheCursorDoesNotReadTheAuthorsOfNamedPostsBehindIt()
    {
        var (store, built) = await SceneAsync(1);
        var behind = built.Roles["named-4"];
        var firstPage = await ReadPageAsync(store, "pg-named", null, 0, 1);
        var afterNamed = (await LogAsync(store)).First(e => e.AggregateId.Value == behind.Id && e.Event.Type.Value == PostProjector.PostAcceptedType).Seq.Value;

        var read = await ReadPageAsync(store, "pg-named", firstPage.Page.Slice.HighWater.Value, afterNamed, BoardPageScene.Limit);
        Assert.NotEmpty(read.Ids);
        Assert.False(read.Page.Slice.Scope.CoversAggregate(behind.Author), "the author of a withheld post behind the cursor is read for nothing");
        Assert.False(read.Page.Slice.Scope.CoversAggregate(behind.Id));
    }

    /// <summary>BP8: every post a page renders has a proof, and a post it does not render has none held.</summary>
    [Fact]
    public async Task BP8_TheProofsAreTheRenderedPostsOwn()
    {
        var (store, built) = await SceneAsync(1);
        var read = await ReadPageAsync(store, "pg-main", null, 0, BoardPageScene.Limit);
        Assert.NotNull(read.Page.Acta);
        foreach (var id in read.Ids)
            Assert.NotNull(read.Page.Acta!.IndexOf(id));

        // A post the page did not render has no index and no proof held: the page's Acta is of the posts it renders and of no other.
        Assert.Null(read.Page.Acta!.IndexOf(built.Roles["main-f"].Id));
    }
}

/// <summary>The probes of BP2 and BP3 over any reader of a log built by <see cref="BoardPageScene"/>: the in-memory store here and the database in <c>Curia.Infrastructure.Tests</c> (the equivalence the other class C tests run).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class BoardPageChecks
{
    private static BoardName Board(string name) => BoardName.Parse(name).Match(v => v, e => throw new InvalidOperationException(e.Type));

    private static async Task<(ServedPageRead Page, IReadOnlyList<string> Ids, IReadOnlyList<string> Described)> ReadPageAsync(IPositionedEventReader reader, string board, long? bound, long after, int limit, CancellationToken ct)
    {
        var page = await ServedPageRead.OfBoardPageAsync(reader, ReadScene.Verifier, SearchEquivalence.Rules, Board(board), bound, after, limit, ct).ConfigureAwait(false);
        var context = page.Context;
        return (page, [.. page.Rendered.Select(p => p.PostId)], [.. page.Rendered.Select(p => ServedPageScene.Describe(p, context.Servable, context.Standings, context.Disputed, context.Verification, context.Corrections, context.Accepted, context.Acta, null))]);
    }

    /// <summary>M1: the walk of every board at several limits is the reference listing.</summary>
    public static async Task WalkEveryBoardAsync(IPositionedEventReader reader, Func<Task<IReadOnlyList<AppendedEvent>>> log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var all = await log().ConfigureAwait(false);
        Assert.Empty(BoardPageManifest.Missing(all));
        var reference = BoardPageReference.Of(all);
        var bound = all[^1].Seq.Value;

        foreach (var board in reference.Boards)
        {
            if (!BoardName.Parse(board).TryGetValue(out _, out _)) continue;
            foreach (var limit in new[] { 1, 2, 3, 5, Math.Max(1, reference.Count(board)), 100 }.Where(l => reference.Count(board) <= 24 || l >= 5).Distinct())
            {
                var ids = new List<string>();
                long? readBound = null;
                long after = 0;
                for (var turn = 0; turn < 10_000; turn++)
                {
                    var (page, got, described) = await ReadPageAsync(reader, board, readBound, after, limit, ct).ConfigureAwait(false);
                    readBound ??= page.Slice.HighWater.Value;
                    Assert.Equal(bound, readBound);
                    var want = reference.Page(board, bound, after, limit);
                    Assert.Equal(want.Ids, got);
                    Assert.Equal(want.Described, described);
                    Assert.Equal(want.More, page.More);
                    if (page.More) Assert.Equal(limit, got.Count);
                    ids.AddRange(got);
                    if (!page.More) break;
                    after = page.SeqOf(page.Rendered[^1]);
                }

                Assert.Equal(reference.Count(board), ids.Count);
            }
        }
    }

    private static Task LandAsync(BoardPageBuilt built, string move) => move switch
    {
        "append" => built.LateAppend(),
        "other-board" => built.LateOtherBoard(),
        "withhold-later" => built.LateWithholdLater(),
        "withhold-returned" => built.LateWithholdReturned(),
        "restore-ahead" => built.LateRestoreAhead(),
        "declare" => built.LateDeclare(),
        "revision" => built.LateRevision(),
        "revision-ahead" => built.LateRevisionAhead(),
        "accept" => built.LateAccept(),
        _ => throw new InvalidOperationException(move),
    };

    /// <summary>M2: what lands between page 1 and page 2, each page being the reference computed on the log as it stood at that page's read and restricted to <c>seq &lt;= bound</c>.</summary>
    public static async Task MoveBetweenPagesAsync(IPositionedEventReader reader, Func<Task<IReadOnlyList<AppendedEvent>>> log, BoardPageBuilt built, string move, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(built);
        var first = await ReadPageAsync(reader, "pg-main", null, 0, BoardPageScene.Limit, ct).ConfigureAwait(false);
        var before = await ReadPageAsync(reader, "pg-main", null, 0, 100, ct).ConfigureAwait(false);
        var bound = first.Page.Slice.HighWater.Value;
        var after = first.Page.SeqOf(first.Page.Rendered[^1]);

        var firstReference = BoardPageReference.Of(await log().ConfigureAwait(false)).Page("pg-main", bound, 0, BoardPageScene.Limit);
        Assert.Equal(firstReference.Ids, first.Ids);

        await LandAsync(built, move).ConfigureAwait(false);

        // The log as it stands at this read, restricted to the first page's bound.
        var reference = BoardPageReference.Of(await log().ConfigureAwait(false)).Page("pg-main", bound, after, BoardPageScene.Limit);
        var second = await ReadPageAsync(reader, "pg-main", bound, after, BoardPageScene.Limit, ct).ConfigureAwait(false);
        Assert.Equal(reference.Ids, second.Ids);
        Assert.Equal(reference.Described, second.Described);
        Assert.Equal(reference.More, second.Page.More);

        // A post appended after the first page is no candidate (seq > bound), whatever else moved.
        if (move == "append") Assert.DoesNotContain(built.Roles["late-append"].Id, second.Ids);

        // A withhold of a post on the page being read (page 2; main-c3, on page 3, would leave page 2 as it was) is honoured at this read, and the page is topped up from the next: the cursor does not read the log as of its bound for moderation (the design section 0 of the brief rejects).
        if (move == "withhold-later")
        {
            Assert.Contains(built.Roles["main-c2"].Id, before.Ids);
            Assert.DoesNotContain(built.Roles["main-c2"].Id, second.Ids);
            Assert.Equal(BoardPageScene.Limit, second.Ids.Count);
        }

        // Errata G93: a successor appended after the cursor's bound is the log as it stands, so it is on the continuation page's superseded_by of the post it corrects, when that post is on the page (asserted, and not assumed: the
        // target is a post the page renders), and the page is the whole log's read at the same instant (above), which the successor is read for by the page's own corrections clause and not by its author's posts.
        if (move == "revision-ahead")
        {
            var index = second.Ids.ToList().IndexOf(built.Roles["main-c2"].Id);
            Assert.True(index >= 0, "the corrected post is on the continuation page");
            Assert.Contains(built.Roles["late-revision-ahead"].Digest, second.Described[index], StringComparison.Ordinal);
            Assert.DoesNotContain(built.Roles["late-revision-ahead"].Digest, before.Described[before.Ids.ToList().IndexOf(built.Roles["main-c2"].Id)], StringComparison.Ordinal);
            Assert.DoesNotContain(built.Roles["late-revision-ahead"].Id, second.Ids);
        }

        // A compromise declaration for a later page's author marks that author's post disputed at this read, and the post said otherwise before it.
        if (move == "declare")
        {
            var index = second.Ids.ToList().IndexOf(built.Roles["main-c2"].Id);
            Assert.True(index >= 0, "the later page holds the declared author's post");
            Assert.NotEqual(before.Described[before.Ids.ToList().IndexOf(built.Roles["main-c2"].Id)], second.Described[index]);
        }
    }
}
