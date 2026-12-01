using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;

namespace Curia.Api.Tests;

/// <summary>The reads a submission makes, by the plan that makes them (errata G87, sixth part): named by what their first stage asks, never by their position in the request.</summary>
internal enum PlanKind
{
    /// <summary>Any other plan: the access token's key status, the author key's resolution, the agent's own rows.</summary>
    Other,

    /// <summary>A revision's early read of the digest alone (P0).</summary>
    Twin,

    /// <summary>The read the checks and the append's guard are decided on (P2, and P2' under a revision's gate): the digest, the author's stream and the clauses of the kind.</summary>
    Submit,

    /// <summary>The near-duplicate check's read after the embedding wait (P3a): the neighbours' digests, and for a question the moderation records.</summary>
    Duplicate,
}

internal static class PlanKinds
{
    /// <summary>The kind of <paramref name="plan"/>, read from the clauses of its first stage (which depend on nothing read).</summary>
    internal static PlanKind Of(ReadPlan plan)
    {
        var clauses = plan.Stages[0]([]);

        // Errata G94 (B5.1, B5.2): an agent's own read (its posture) now carries the digest clause of the submission, so that "already recorded" and "revises its own post" are answered by key. It is the author's read and
        // not the checks' (SubmitRead's) or the near-duplicate check's, and it is told by the ledger clause only that read has.
        if (clauses.Any(c => c.AsPayload() is { Member: ReadClause.PayloadMember.Ledger })) return PlanKind.Other;

        var digest = clauses.Any(c => c.Match(_ => false, () => false, _ => false, _ => false, (member, _) => member == ReadClause.PayloadMember.Digest, _ => false, () => false, _ => false, _ => false, () => false, _ => false, _ => false, () => false, (_, _, _) => false, _ => false));
        if (!digest) return PlanKind.Other;

        var keys = clauses.Any(c => c.Match(_ => false, () => true, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, _ => false, _ => false, () => false, (_, _, _) => false, _ => false));
        var aggregates = clauses.Any(c => c.Match(_ => true, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, _ => false, () => false, _ => false, _ => false, () => false, (_, _, _) => false, _ => false));
        return !keys ? PlanKind.Twin : aggregates ? PlanKind.Submit : PlanKind.Duplicate;
    }
}

/// <summary>
/// Runs a hook once, at the <paramref name="nth"/> plan of kind <paramref name="at"/> that a <c>POST /v1/posts</c> request reads: before it is read (<paramref name="after"/> false), or just after (true). The moment between two reads of a
/// submission made deterministic (R14.15, TWB1's shape). <see cref="Fired"/> says whether it ran, and a test that asserts it never reads a hook that did not fire as a pass (trap 309).
/// </summary>
internal sealed class HookAtPlanReader(IEventReader inner, IHttpContextAccessor requests, PlanKind at, int nth, bool after, Func<Task> hook) : IEventReader
{
    private int _seen;
    private int _fired;

    /// <summary>True once the hook has run.</summary>
    internal bool Fired => Volatile.Read(ref _fired) == 1;

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) =>
        inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);

    public async Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
    {
        var mine = requests.HttpContext is { Request.Path.Value: "/v1/posts" } && PlanKinds.Of(plan) == at && Interlocked.Increment(ref _seen) == nth;
        if (mine && !after && Interlocked.Exchange(ref _fired, 1) == 0)
            await hook().ConfigureAwait(false);

        var slice = await inner.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        if (mine && after && Interlocked.Exchange(ref _fired, 1) == 0)
            await hook().ConfigureAwait(false);

        return slice;
    }
}

/// <summary>Counts the plans of each kind a <c>POST /v1/posts</c> request reads (RS17: a lost race decides again, and the second attempt reads a plan of its own).</summary>
internal sealed class PlanCountingReader(IEventReader inner, IHttpContextAccessor requests) : IEventReader
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<PlanKind, int> _seen = new();

    /// <summary>How many plans of <paramref name="kind"/> a submission has read since the last <see cref="Reset"/>.</summary>
    internal int Count(PlanKind kind) => _seen.GetValueOrDefault(kind);

    internal void Reset() => _seen.Clear();

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) =>
        inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);

    public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
    {
        if (requests.HttpContext is { Request.Path.Value: "/v1/posts" })
            _seen.AddOrUpdate(PlanKinds.Of(plan), 1, (_, n) => n + 1);

        return inner.ReadAsync(plan, cancellationToken);
    }
}

/// <summary>Rebuilds a hooked plan as the plan it replaces: the Acta it asked for (errata G89) stays asked for, so a probe's wrapper changes what a stage does and nothing the reader is asked to answer.</summary>
internal static class PlanHooks
{
    internal static ReadPlan Rewrapped(ReadPlan original, ReadPlan wrapped)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(wrapped);

        return original.WantsActa ? wrapped.WithActa(original.ActaRendered!) : wrapped;
    }
}
