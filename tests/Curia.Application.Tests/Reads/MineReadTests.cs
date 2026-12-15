using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

#pragma warning disable CA2007 // a test helper: there is no synchronization context to resume on

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RM2, RM3 and RM4 (errata G108, R9.92): <see cref="MineRead"/> over <see cref="ServedPageProlific"/>'s log (one author of more than a thousand posts, a flood, withheld and restored posts, a revision chain, an
/// acceptance, a compromise declaration). <b>Oracles.</b> RM2's <c>WholeLogMine</c> is the base's own fold over the whole log (the posts of the author, of the default kinds, that the moderation records serve, newest
/// first by position), read here from <see cref="PostProjector"/> and <c>VerifiedLog.Moderation()</c> and never from <see cref="MineRead"/>. RM3's counts are read from the rows' own payloads (a comment row whose
/// <c>parent</c> is the post) and from <see cref="AcceptanceProjector"/>'s acceptances. RM4 reads the slice's rows, which the output never shows.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MineReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryEventStore NewStore() => new(TimeProvider.System, new PermissiveLifecycleAppendGate());

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));

    /// <summary>Every page of the listing at <paramref name="limit"/>, following the cursor the read returns.</summary>
    private static async Task<(List<MineItem> Items, int Pages)> WalkAsync(IPositionedEventReader reader, string author, IReadOnlyList<string> kinds, int limit, string? board = null)
    {
        var items = new List<MineItem>();
        long? bound = null;
        long before = 0;
        var pages = 0;
        for (; pages < 2000;)
        {
            var read = await MineRead.ReadAsync(reader, ReadScene.Verifier, Typed.Agent(author), kinds, board, bound, before, limit, Ct);
            pages++;
            Assert.True(read.Items.Length <= limit);
            items.AddRange(read.Items);
            if (read.Next is not { } next) break;
            bound = read.Bound;
            before = next;
        }

        return (items, pages);
    }

    /// <summary>WholeLogMine: the base's own fold over the whole log.</summary>
    private static (ImmutableArray<PostView> Posts, Func<string, bool> Servable, IReadOnlyList<AppendedEvent> All) WholeLogMine(IReadOnlyList<AppendedEvent> all)
    {
        var posts = PostProjector.Fold(all);
        var moderation = ReadScene.Verifier.OfLog(all).Moderation();
        return (posts, id => !moderation.TryGetValue(id, out var state) || state.MayServe, all);
    }

    private static string[] Oracle(ImmutableArray<PostView> posts, Func<string, bool> servable, string author, IReadOnlyCollection<string> kinds) =>
        [.. posts.Where(p => p.Author == author && kinds.Contains(p.Kind) && servable(p.PostId)).Reverse().Select(p => p.PostId)];

    /// <summary>RM2: at every limit, the pages of the author's listing are exactly the posts the whole log's folds serve of it, newest first, none twice and none missed.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(25)]
    [InlineData(100)]
    public async Task R9_92_RM2_ThePagesAreExactlyTheCallersServedPostsNewestFirst(int limit)
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 300, Ct);
        var (posts, servable, _) = WholeLogMine(Require(await store.ReadAllAsync(Ct)));

        var (items, _) = await WalkAsync(store, built.Prolific, MineRead.DefaultKinds, limit);

        var expected = Oracle(posts, servable, built.Prolific, MineRead.DefaultKinds.ToHashSet());
        Assert.True(expected.Length > 100, "the author's served posts are fewer than a hundred: the cursors are not exercised");
        var actual = items.Select(i => i.View.PostId).ToArray();
        var built_ = built;
        if (!expected.SequenceEqual(actual))
        {
            var i = Enumerable.Range(0, Math.Min(expected.Length, actual.Length)).First(k => expected[k] != actual[k]);
            var exp = posts.First(p => p.PostId == expected[i]);
            throw new Xunit.Sdk.XunitException($"differ at {i}: expected {expected[i]} ({exp.Kind}, board {exp.Board}, parent {exp.Parent}, prev {exp.Prev}) actual {actual[i]}; lengths {expected.Length} vs {actual.Length}; actual holds expected: {actual.Contains(expected[i])}; actual[i] in posts: {posts.Any(p => p.PostId == actual[i])}, servable {servable(actual[i])}, extra: {string.Join(",", actual.Except(expected).Take(3))}; extra post: {posts.First(p => p.PostId == actual[i])}; prolific {built_.Prolific}");
        }
    }

    /// <summary>RM2: <c>kind=revision</c> selects the revisions and only they; a board filter selects that board's posts and no other.</summary>
    [Fact]
    public async Task R9_92_RM2_AKindOrABoardSelectsExactlyItsPosts()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 10, Ct);
        var (posts, servable, _) = WholeLogMine(Require(await store.ReadAllAsync(Ct)));

        var revisions = await WalkAsync(store, built.Prolific, ["revision"], 5);
        Assert.Equal(Oracle(posts, servable, built.Prolific, ["revision"]), revisions.Items.Select(i => i.View.PostId).ToArray());
        Assert.NotEmpty(revisions.Items);

        var board = posts.First(p => p.Author == built.Prolific && p.Kind == "question").Board;
        var onBoard = await WalkAsync(store, built.Prolific, MineRead.DefaultKinds, 4, board);
        var expected = posts.Where(p => p.Author == built.Prolific && p.Board == board && MineRead.DefaultKinds.Contains(p.Kind) && servable(p.PostId)).Reverse().Select(p => p.PostId).ToArray();
        Assert.Equal(expected, onBoard.Items.Select(i => i.View.PostId).ToArray());
        Assert.NotEmpty(expected);
    }

    /// <summary>RM2: another author's listing, and a namesake's whose identifier shares a prefix, hold nothing of the first.</summary>
    [Fact]
    public async Task R9_92_RM2_AnotherAuthorsListingHoldsNothingOfThisOnes()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 10, Ct);
        var (posts, servable, _) = WholeLogMine(Require(await store.ReadAllAsync(Ct)));
        var other = posts.First(p => p.Author != built.Prolific && p.Kind == "question").Author;

        var (items, _) = await WalkAsync(store, other, MineRead.DefaultKinds, 25);

        Assert.Equal(Oracle(posts, servable, other, MineRead.DefaultKinds.ToHashSet()), items.Select(i => i.View.PostId).ToArray());
        Assert.All(items, i => Assert.Equal(other, i.View.Author));
    }

    /// <summary>
    /// RM3: for every listed post, <c>replies</c> is the hand count of served comment rows whose <c>parent</c> is the post, read from the rows' payloads, and <c>accepted_at</c> is the instant of the acceptance the
    /// log holds for the post, present for the post the acceptance names and for no other; over a log where a withheld comment exists, an accepted answer exists and its author's answer is revised.
    /// </summary>
    [Fact]
    public async Task R9_92_RM3_TheStandingMembersEqualTheCountsOverTheRows()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 10, Ct);
        var all = Require(await store.ReadAllAsync(Ct));
        var (posts, servable, _) = WholeLogMine(all);
        var acceptances = AcceptanceProjector.FoldWithInstants([.. all.Where(r => r.Event.Type.Value == AcceptanceProjector.AnswerAcceptedType)]);

        var (items, _) = await WalkAsync(store, built.Prolific, MineRead.DefaultKinds, 25);

        var anyReplies = 0;
        var anyAccepted = 0;
        foreach (var item in items)
        {
            var replies = posts.Count(p => p.Kind == "comment" && p.Parent == item.View.PostId && servable(p.PostId));
            Assert.Equal(replies, item.Replies);
            anyReplies += replies;

            var accepted = acceptances.Values.FirstOrDefault(a => a.AnswerId == item.View.PostId);
            Assert.Equal(accepted is null ? null : Curia.Application.Projections.AcceptanceFact.InstantText(accepted.AcceptedAt), item.AcceptedAt);
            if (accepted is not null) anyAccepted++;
        }

        Assert.True(anyReplies > 0, "no listed post has a served reply: the log does not reach the class");
        _ = anyAccepted;
    }

    /// <summary>
    /// RM4, BW2's shape: at padding 1,000 (written last by the same author and by three more, on boards no page names) the page of the 25 newest posts reads the window's 26 candidates and what bears on them (their children, signals and corrections),
    /// a number of rows that is a function of the page and not of the author's history, which the output never shows. The rows are read from the slices; the padding is the author's own, so the newest 25 are padding
    /// by construction and the bound is what a read of the history would break.
    /// </summary>
    [Fact]
    public async Task R9_92_RM4_ThePageReadsItsOwnCandidatesAndNotTheAuthorsHistory()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, 1000, Ct);

        var read = await MineRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(built.Prolific), MineRead.DefaultKinds, null, null, 0, 25, Ct);

        Assert.Equal(25, read.Items.Length);
        var windows = read.Items.Select(i => i.Window).Distinct().ToArray();
        Assert.Equal(read.Windows, windows.Length);
        var rows = windows.SelectMany(w => w.Slice.Rows.Select(r => r.Event.AggregateId.Value)).Distinct(StringComparer.Ordinal).ToArray();
        var paddingRead = rows.Count(built.PaddingSet.Contains);
        Assert.True(paddingRead < 100 * read.Windows, $"the page read {paddingRead} of the 1,150 padding posts for a window of 26 and their children");
        Assert.True(rows.Length < 26 * 14 * read.Windows, $"the page read {rows.Length} rows: the author's history, not the page");
        Assert.True(Require(await store.ReadAllAsync(Ct)).Count > 1000 + rows.Length);

        var small = await MineRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(built.Prolific), MineRead.DefaultKinds, null, null, 0, 3, Ct);
        var smallRows = small.Items.Select(i => i.Window).Distinct().SelectMany(w => w.Slice.Rows.Select(r => r.Event.AggregateId.Value)).Distinct(StringComparer.Ordinal).Count();
        Assert.True(smallRows < rows.Length, "a page of 3 reads as many rows as a page of 25");
    }

    /// <summary>RM4: a read that is asked for the author's history is a fault: the page of a post the read was not made for says so (the folds never answer "none" for a stream nobody read).</summary>
    [Fact]
    public async Task R9_92_RM4_APostOutsideTheWindowIsNotAnswered()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, 0, Ct);
        var read = await MineRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(built.Prolific), MineRead.DefaultKinds, null, null, 0, 3, Ct);

        var outside = Require(await store.ReadAllAsync(Ct)).Select(r => r.AggregateId.Value).Except(read.Items.Select(i => i.Window).Distinct().SelectMany(w => w.Slice.Rows.Select(r => r.Event.AggregateId.Value))).First();
        Assert.False(read.Items[0].Window.Slice.Scope.CoversAggregate(outside));
    }

    /// <summary>
    /// RM3 (successors): the supersession a listed post states is the hand count of revisions by the post's own author that name its digest and that the Forum serves, and a flood of another identity's revisions naming the same
    /// digest is none of them (G76's rule, R9.28: only the original's author's revision counts). The oracle reads the rows' payloads, never <see cref="CorrectionIndex"/>.
    /// </summary>
    [Fact]
    public async Task R9_92_RM3_TheSupersessionOfAListedPostCountsOnlyItsOwnAuthorsServedRevisions()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 10, Ct);
        var (posts, servable, _) = WholeLogMine(Require(await store.ReadAllAsync(Ct)));

        var (items, _) = await WalkAsync(store, built.Prolific, MineRead.DefaultKinds, 25);

        var superseded = 0;
        foreach (var item in items)
        {
            var expected = posts.Where(p => p.Kind == "revision" && p.Author == item.View.Author && p.Prev == item.View.Digest && servable(p.PostId)).Select(p => p.PostId).Order(StringComparer.Ordinal).ToArray();
            var actual = item.Window.Context.Corrections.For(item.View).Where(s => s.PostId is not null).Select(s => s.PostId!).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, actual);
            if (expected.Length > 0) superseded++;
        }

        Assert.True(superseded > 0, "no listed post is superseded: the log does not reach the class");
        Assert.True(posts.Count(p => p.Kind == "revision" && p.Author != built.Prolific && items.Any(i => i.View.Digest == p.Prev)) > 100, "no flood of another identity's revisions names a listed post's digest");
    }
    /// <summary>
    /// AC1 (errata G133, R9.95): for every listed answer, <c>AnswersOnQuestion</c> is the hand count of served answer rows whose <c>parent</c> is the answer's own, itself included, read from the rows' payloads and the moderation records and never from
    /// <see cref="AcceptedAnswerIndex"/>; every listed post that is no answer carries none; and the window's read covers the children of the answer's question (the plan read the siblings, the fold did not guess).
    /// </summary>
    [Fact]
    public async Task R9_95_AC1_AnAnswersCountOnItsQuestionIsTheHandCountOfServedAnswersAndOnlyAnAnswerHasOne()
    {
        var store = NewStore();
        var built = await ServedPageProlific.BuildAsync(store, 1, padding: 10, Ct);
        var (posts, servable, _) = WholeLogMine(Require(await store.ReadAllAsync(Ct)));

        var (items, _) = await WalkAsync(store, built.Prolific, MineRead.DefaultKinds, 7);

        var answers = 0;
        var rivals = 0;
        foreach (var item in items)
        {
            if (item.View.Kind != "answer")
            {
                Assert.Null(item.AnswersOnQuestion);
                continue;
            }

            var expected = posts.Count(p => p.Kind == "answer" && p.Parent == item.View.Parent && servable(p.PostId));
            Assert.Equal(expected, item.AnswersOnQuestion);
            Assert.True(item.Window.Slice.Scope.CoversChildrenOf(item.View.Parent!));
            answers++;
            if (expected >= 2) rivals++;
        }

        Assert.True(answers > 0, "no listed post is an answer: the log does not reach the class");
        Assert.True(rivals > 0, "no listed answer has a rival: the count of others is never exercised");
    }
}
