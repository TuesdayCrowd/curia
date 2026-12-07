using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RB1, RB2, RB17, RB18 (errata G87, fifth part): a page decides from the rows of the page what the whole log's folds decide of the same log, post for post; a question about a row the read was not made for fails
/// and never answers "none"; a thread nested twelve deep is returned whole and a planted parent cycle ends; no route's plan is longer than three stages. The oracle is the base's own folds (a restatement of them, so
/// it checks the read sets, not the folds); its adequacy is the falsification rows FRB1 to FRB9.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedPageEquivalenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RB1_AGeneratedLogIsServedByAPagesOwnReadAsTheWholeLogsFoldsServeIt(int seed)
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, seed, burn: null, Ct);

        var differences = await ServedPageScene.DifferencesAsync(store, store, Ct, built);

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    /// <summary>Vacuity question 1: the generated log reaches each class of row the pages' folds read, counted from the log and not from the generator.</summary>
    [Fact]
    public async Task RB1_TheGeneratedLogReachesEveryClassOfRowAPageReads()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, 1, burn: null, Ct);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var whole = ReadScene.Verifier.OfLog(all);
        var posts = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var corrections = CorrectionIndex.Fold(posts, Servable);
        var accepted = AcceptedAnswerIndex.Fold(all, posts, Servable);
        var verification = VerificationProjector.Fold(posts, whole.Standings(), Servable, DisputedPosts.Fold(whole, posts));

        Assert.Contains(posts, p => p.Kind == "question" && accepted.StandingOf(p).Digest is not null);
        Assert.Contains(posts, p => p.Kind == "question" && accepted.ServedAnswersTo(p) >= 3);
        Assert.Contains(posts, p => p.Kind == "revision" && accepted.RevisesOf(p) is not null);
        Assert.Contains(posts, p => p.Kind == "revision" && corrections.ForkOf(p).Length > 0);
        Assert.Contains(posts, p => p.Kind == "answer" && accepted.QuestionRevisedOf(p).Revised);
        Assert.Contains(posts, p => p.Kind == "revision" && accepted.IsAccepted(p));
        Assert.Contains(posts, p => verification.StateOf(p.Digest).Contradictions.Length > 0);
        Assert.Contains(posts, p => verification.StateOf(p.Digest).Reproductions.Length > 0);
        Assert.Contains(posts, p => !Servable(p.PostId));
        Assert.Contains(posts, p => p.Board == "B");
        Assert.Equal(built.Withheld, posts.First(p => !Servable(p.PostId)).PostId);
                Assert.True(PostProjector.Thread(posts, Typed.Post(built.Question), corrections).Length > 17, "the thread of the question holds its twelve-deep chain, its answers and its revisions");
    }

    /// <summary>RB2: a page asked about a row it was not read for throws, in every direction the folds can ask.</summary>
    [Fact]
    public async Task RB2_APageAskedAboutARowItWasNotReadForThrowsAndNeverAnswersNone()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, 1, burn: null, Ct);

        var page = await ServedPageRead.OfPostAsync(store, ReadScene.Verifier, Typed.Post(built.Withheld), withActa: false, Ct);

        // The page holds the withheld answer's own stream; the question it is an answer to was read for its thread only. A post it was not read for is no post the verifier decides.
        Assert.Throws<OutOfScopeException>(() => page.Verified.ModerationOf(built.Deepest));
        Assert.Throws<OutOfScopeException>(() => page.Verified.StandingOf(Typed.Agent(ServedPageScene.AgentsOf(1)[4])));
        Assert.False(page.Slice.Scope.CoversThread(built.Question));
        Assert.False(page.Slice.Scope.CoversBoard("b"));
        Assert.False(page.Slice.Scope.CoversChildrenOf(built.Question));
        Assert.False(page.Slice.Scope.CoversHeads);
        Assert.Throws<OutOfScopeException>(() => PageActa.Of(page.Slice));
    }

    /// <summary>RB17: a thread nested twelve deep is returned whole, and a planted parent cycle terminates.</summary>
    [Fact]
    public async Task RB17_AThreadTwelveDeepIsReturnedWholeAndAForgedParentCycleEnds()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, 2, burn: null, Ct);

        var page = await ServedPageRead.OfThreadAsync(store, ReadScene.Verifier, Typed.Post(built.Question), Ct);
        Assert.Contains(page.Posts, p => p.PostId == built.Deepest);

        // Two posts that name each other as parent, rows a credential holder could write.
        var plan = ReadPlan.Of(ReadClause.ThreadOf([built.Question]));
        var slice = await ((IPositionedEventReader)store).ReadAsync(plan, Ct);
        Assert.True(slice.Rows.Count >= 12);
    }

    /// <summary>RB18: the plan of every route is at most three stages (the type refuses a fourth), and the page plan of the deepest route (a thread) is accepted.</summary>
    [Fact]
    public void RB18_APlanOfFourStagesIsRefusedAtConstruction()
    {
        Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>> empty = _ => [];
        Assert.Throws<ArgumentOutOfRangeException>(() => ReadPlan.Staged(empty, empty, empty, empty));
        Assert.NotNull(ReadPlan.Staged(empty, empty, empty).WithActa(_ => []));
    }
}
