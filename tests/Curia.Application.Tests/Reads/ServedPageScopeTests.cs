using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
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

#pragma warning disable CA2007 // a test helper: there is no synchronization context to resume on

namespace Curia.Application.Tests.Reads;

/// <summary>
/// BW5 (errata G93, the new RB2): a page asked what it was not read for fails, and never answers "none". The old design gave the successors and the correction chains by accident (every post of the author was read), so
/// a route that forgot to ask for them would have said "no successors" and "not revised" with nothing to show the page was short. Here a plan has one kind of clause taken out, and the page's folds are asked what that clause
/// reads: each throws <see cref="OutOfScopeException"/>. The unfiltered plan answers (the positive control), so the throw is the clause and nothing else.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedPageScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));

    /// <summary>A reader that runs the plan with the clauses <paramref name="drop"/> names (by stage and clause) left out.</summary>
    private sealed class WithoutClauses(IPositionedEventReader inner, Func<int, ReadClause, bool> drop) : IPositionedEventReader
    {
        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            var stages = plan.Stages.Select((stage, i) => (Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>>)(rows => [.. stage(rows).Where(c => !drop(i, c))])).ToArray();
            var rewritten = ReadPlan.Staged(stages);
            return inner.ReadAsync(plan.WantsActa ? rewritten.WithActa(plan.ActaRendered!) : rewritten, cancellationToken);
        }
    }

    private static bool IsCorrectionsOf(ReadClause c) => c.Match(_ => false, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, _ => true, _ => false, () => false, (_, _, _) => false, _ => false);

    private static bool IsChainOf(ReadClause c) => c.Match(_ => false, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, _ => false, _ => true, () => false, (_, _, _) => false, _ => false);

    private static string DescribeAll(ServedPageRead page, string root)
    {
        var c = page.Context;
        return string.Join("\n", page.Rendered.Select(p => ServedPageScene.Describe(p, c.Servable, c.Standings, c.Disputed, c.Verification, c.Corrections, c.Accepted, null, string.IsNullOrEmpty(root) ? null : Typed.Post(root))));
    }

    [Fact]
    public async Task BW5_APageAskedForTheCorrectionsOrTheChainItWasNotReadForThrows()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await ServedPageProlific.BuildAsync(store, 1, 0, Ct);
        var verifier = ReadScene.Verifier;
        var pq = Typed.Post(built["pq"].Id);
        var pa1 = Typed.Post(built["pa1"].Id);
        var chain = Typed.Post(built["chain12"].Id);

        // Positive controls: the whole plan answers, for the post of a question with a fork and an accepted revision, an answer revised before it was posted, and the tip of a chain twelve deep.
        Assert.False(string.IsNullOrEmpty(DescribeAll(await ServedPageRead.OfPostAsync(store, verifier, pq, withActa: false, Ct), string.Empty)));
        Assert.False(string.IsNullOrEmpty(DescribeAll(await ServedPageRead.OfPostAsync(store, verifier, pa1, withActa: false, Ct), string.Empty)));
        Assert.False(string.IsNullOrEmpty(DescribeAll(await ServedPageRead.OfPostAsync(store, verifier, chain, withActa: false, Ct), string.Empty)));

        // The corrections of the seeds are not read: superseded_by is not decided, and the page says so and does not say "none".
        var noCorrections = new WithoutClauses(store, (stage, c) => stage == 1 && IsCorrectionsOf(c));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfPostAsync(noCorrections, verifier, pq, withActa: false, Ct).GetAwaiter().GetResult(), string.Empty));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfThreadAsync(noCorrections, verifier, pq, Ct).GetAwaiter().GetResult(), pq.Value));

        // The corrections of the question an answer is attached to are not read: whether the question was revised before the answer is not decided.
        var noParentCorrections = new WithoutClauses(store, (stage, c) => stage == 1 && c.Match(_ => false, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, ids => ids.Contains(built["pq"].Id, StringComparer.Ordinal), _ => false, () => false, (_, _, _) => false, _ => false));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfPostAsync(noParentCorrections, verifier, pa1, withActa: false, Ct).GetAwaiter().GetResult(), string.Empty));

        // The chain is not read: revises, the accepted flag and a revision's place in a thread are not decided.
        var noChain = new WithoutClauses(store, (_, c) => IsChainOf(c));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfPostAsync(noChain, verifier, chain, withActa: false, Ct).GetAwaiter().GetResult(), string.Empty));

        // A revision whose own parent is another question (RB19's Rv, a correction of an answer of the first question): the thread of that other question holds it, and not what it corrects.
        var secondQuestion = built.Scene.Posts.First(p => p.Id == built.Scene.Closure.Rv).Parent!;
        Assert.False(string.IsNullOrEmpty(DescribeAll(await ServedPageRead.OfThreadAsync(store, verifier, Typed.Post(secondQuestion), Ct), secondQuestion)));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfThreadAsync(noChain, verifier, Typed.Post(secondQuestion), Ct).GetAwaiter().GetResult(), secondQuestion));

        // The accepted answer's corrections are not read (stage 3): the question says nothing of the revisions of the answer it names.
        var noAcceptedCorrections = new WithoutClauses(store, (stage, c) => stage == 2 && IsCorrectionsOf(c));
        Assert.Throws<OutOfScopeException>(() => DescribeAll(ServedPageRead.OfPostAsync(noAcceptedCorrections, verifier, pq, withActa: false, Ct).GetAwaiter().GetResult(), string.Empty));
    }
}
