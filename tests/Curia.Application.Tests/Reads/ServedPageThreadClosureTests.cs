using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// RB19 (errata G87, fifth part, the thread closure; non-property (k) closed): a thread is the fixpoint of what <see cref="PostProjector.Thread"/> places by, <c>parent</c> and, for a correction, its chain's root,
/// read in stage 1 in one statement, so the plan stays three stages at any depth. The shapes are S1 (a comment under a correction whose own parent is outside the thread), S2 (a comment under that), S3 (the alternation of a
/// correction and a comment, repeated) and S5 (a revision by another author, which is no correction and so no member). The probes: the page's thread equals the reference's (RB19a, and RB1 over every root of every kind),
/// the generated log holds the shapes, counted from the log (RB19c: vacuity), the plan is three stages at depth six and twenty (RB19d), and a post a response can serve that the folds cannot decide from fails the read, while
/// one stage 3 alone named is context and does not (RB19e).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedPageThreadClosureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records the plans a read asked for and answers them over the store, optionally with the plan rewritten first.</summary>
    private sealed class SpyReader(InMemoryEventStore inner, Func<ReadPlan, ReadPlan>? rewrite = null) : IPositionedEventReader
    {
        public List<ReadPlan> Plans { get; } = [];

        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            Plans.Add(plan);
            return ((IPositionedEventReader)inner).ReadAsync(rewrite is null ? plan : rewrite(plan), cancellationToken);
        }
    }

    private static async Task<(InMemoryEventStore Store, ServedSceneBuilt Built)> SceneAsync(int seed, int depth = ServedPageScene.AlternationDepth)
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageScene.BuildAsync(store, seed, burn: null, Ct, depth).ConfigureAwait(false);
        return (store, built);
    }

    private static string[] ThreadIds(ServedPageRead page, string root) =>
        [.. PostProjector.Thread(page.Context.Posts, Typed.Post(root), page.Context.Corrections).Select(p => p.PostId)];

    /// <summary>RB19a: the page of the question holds S1, S2, S3 and holds back S5, and so do the pages rooted at the correction and at a correction in the alternation.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RB19a_ThePageOfAThreadHoldsEveryShapeOfTheClosureAndNoNonMember(int seed)
    {
        var (store, built) = await SceneAsync(seed);
        var closure = built.Closure;

        var page = await ServedPageRead.OfThreadAsync(store, ReadScene.Verifier, Typed.Post(built.Question), Ct);
        var thread = ThreadIds(page, built.Question);
        foreach (var member in closure.Members) Assert.Contains(member, thread);
        foreach (var other in closure.NonMembers)
        {
            Assert.DoesNotContain(other, thread);
            Assert.DoesNotContain(page.Slice.Rows, r => r.Event.Event.Id.Value == other);
        }

        // The same closure from a correction as the root (its own parent is nobody's concern) and from the first correction of the alternation.
        foreach (var root in new[] { closure.Rv, closure.Alternation[0] })
        {
            var rooted = await ServedPageRead.OfThreadAsync(store, ReadScene.Verifier, Typed.Post(root), Ct);
            var below = ThreadIds(rooted, root);
            Assert.Contains(closure.Alternation[^1], below);
            Assert.Contains(root == closure.Rv ? closure.D2 : closure.Alternation[^1], below);
        }
    }

    /// <summary>
    /// RB19c (vacuity, question 1): the reference <see cref="PostProjector.Thread"/> over the generated log holds C, D, the comment under the last correction and every alternation, counted from the log, and holds none of S5's posts;
    /// and those posts are no descendant by <c>parent</c> alone, so a read of <c>parent</c> alone cannot reach them (a generator that cannot produce the shape is the defect this closes).
    /// </summary>
    [Fact]
    public async Task RB19c_TheGeneratedLogHoldsTheShapesTheReferenceThreadPlacesAndAParentOnlyReadCannotReach()
    {
        var (store, built) = await SceneAsync(1);
        var closure = built.Closure;
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var whole = ReadScene.Verifier.OfLog(all);
        var posts = PostProjector.Fold(all);
        var moderation = whole.Moderation();
        bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
        var corrections = CorrectionIndex.Fold(posts, Servable);
        var reference = PostProjector.Thread(posts, Typed.Post(built.Question), corrections).Select(p => p.PostId).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(closure.C, reference);
        Assert.Contains(closure.D, reference);
        Assert.Contains(closure.D2, reference);
        Assert.Equal(2 * ServedPageScene.AlternationDepth, closure.Alternation.Count);
        foreach (var id in closure.Alternation) Assert.Contains(id, reference);
        foreach (var other in closure.NonMembers) Assert.DoesNotContain(other, reference);

        // The descendants of the question by `parent` alone: none of the shapes is among them (the correction's own parent is the other question).
        var children = posts.Where(p => p.Parent is not null).GroupBy(p => p.Parent!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(p => p.PostId).ToArray(), StringComparer.Ordinal);
        var byParent = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([built.Question]);
        while (queue.Count > 0)
            if (children.TryGetValue(queue.Dequeue(), out var kids))
                foreach (var kid in kids)
                    if (byParent.Add(kid)) queue.Enqueue(kid);

        Assert.DoesNotContain(closure.C, byParent);
        Assert.DoesNotContain(closure.D, byParent);
        Assert.DoesNotContain(closure.Alternation[^1], byParent);

        // Each correction of the alternation, and Rv, names a parent outside the thread: nothing that reads parent finds them from the question.
        foreach (var id in closure.Alternation.Where((_, i) => i % 2 == 0).Append(closure.Rv))
            Assert.DoesNotContain(posts.First(p => p.PostId == id).Parent!, reference);
    }

    /// <summary>
    /// RB19d (RB18's neighbour): the thread of the alternation at depth six and at depth twenty is read by one plan of exactly three stages, and returns every member: the stage count is a constant of the plan, never of the data.
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(20)]
    public async Task RB19d_TheThreadAtAnyAlternationDepthIsReadByAPlanOfThreeStagesAndReturnsEveryMember(int depth)
    {
        var (store, built) = await SceneAsync(3, depth);
        var spy = new SpyReader(store);

        var page = await ServedPageRead.OfThreadAsync(spy, ReadScene.Verifier, Typed.Post(built.Question), Ct);

        var plan = Assert.Single(spy.Plans);
        Assert.Equal(3, plan.Stages.Count);
        Assert.Equal(2 * depth, built.Closure.Alternation.Count);
        var thread = ThreadIds(page, built.Question);
        foreach (var member in built.Closure.Members) Assert.Contains(member, thread);
    }

    /// <summary>
    /// RB19e (change C): a post the response can serve that the folds cannot decide from fails the read (<see cref="OutOfScopeException"/>) and is never dropped from the answer; a post only stage 3 named
    /// (the question an answer's chain root was attached to) is context and is dropped without a throw.
    /// </summary>
    [Fact]
    public async Task RB19e_AServablePostTheFoldsCannotDecideFromFailsTheReadAndAContextOnlyPostDoesNot()
    {
        var (store, built) = await SceneAsync(1);

        // A plan that omits the authors' lifecycle and every post's own stream of stage 3: the posts the first two stages held are no longer covered.
        var spy = new SpyReader(store, plan => ReadPlan.Staged(plan.Stages[0], plan.Stages[1], rows => [.. plan.Stages[2](rows).Where(c => !c.Match(_ => true, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, _ => false, _ => false, () => false, (_, _, _) => false, _ => false))]).WithActa(plan.ActaRendered!));
        var broken = await ServedPageRead.OfThreadAsync(spy, ReadScene.Verifier, Typed.Post(built.Question), Ct);
        Assert.Throws<OutOfScopeException>(() => broken.Context);

        // The page of a revision of an answer: stage 2 finds the answer, and stage 3 alone names the question it is attached to. That question is read, is not served, and nothing throws.
        var page = await ServedPageRead.OfPostAsync(store, ReadScene.Verifier, Typed.Post(built.AcceptedRevision), withActa: false, Ct);
        Assert.Contains(page.Posts, p => p.PostId == built.Question);
        Assert.DoesNotContain(page.Context.Posts, p => p.PostId == built.Question);
        Assert.Contains(page.Context.Posts, p => p.PostId == built.AcceptedRevision);
    }
}
