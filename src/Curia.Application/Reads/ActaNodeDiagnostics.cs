namespace Curia.Application.Reads;

/// <summary>What the Acta's nodes did that an operator should hear (errata G89, R11.120).</summary>
public enum ActaNodeNoticeKind
{
    /// <summary>A page was served from the leaves because a node was missing, the table did not cover the log or a check failed.</summary>
    FellBack,

    /// <summary>An append wrote no node because the table does not cover the log; the row was appended as it always was.</summary>
    WriteSkipped,

    /// <summary>An append's node rows conflicted with a row the table already held: the append failed.</summary>
    WriteConflict,

    /// <summary>The root the nodes gave for a size a signed head covers is not the head's root.</summary>
    HeadDisagrees,
}

/// <summary>One notice: what happened and, for a fall-back, why. It names a level, an index or a size and never a hash.</summary>
public sealed record ActaNodeNotice(ActaNodeNoticeKind Kind, string Detail);

/// <summary>
/// The counters and the bounded notices of the node path (errata G89): the Forum's composition root gives the <see cref="Sink"/> a logger. A notice of one kind and detail is passed on at most once a minute by the clock
/// port (R11.3); the counters count every one. Holds no row, no hash and no decision: a diagnostic, not a state a request reads.
/// </summary>
public sealed class ActaNodeDiagnostics(TimeProvider clock)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly Dictionary<(ActaNodeNoticeKind, string), DateTimeOffset> _last = [];
    private readonly object _gate = new();
    private long _fellBack;
    private long _writeSkipped;
    private long _writeConflict;
    private long _headDisagrees;

    /// <summary>Where a notice goes once it passes the bound; null drops it (the counters still count).</summary>
    public Action<ActaNodeNotice>? Sink { get; set; }

    /// <summary>
    /// A seam for the probes of an Acta route's snapshot (errata G91, AR2): called with the name of the point the reader has reached (<c>after-positions</c>, <c>after-rows</c>, <c>after-nodes</c>) between two statements of one
    /// plan's transaction. The Forum sets none, a fence says so, and a probe that sets one commits a write from another connection there and asks that the answer still be the snapshot's.
    /// </summary>
    public Func<string, Task>? Between { get; set; }

    public long NodesFellBack => Interlocked.Read(ref _fellBack);

    public long NodeWritesSkipped => Interlocked.Read(ref _writeSkipped);

    public long NodeWriteConflicts => Interlocked.Read(ref _writeConflict);

    public long HeadDisagreements => Interlocked.Read(ref _headDisagrees);

    public void Report(ActaNodeNoticeKind kind, string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        _ = kind switch
        {
            ActaNodeNoticeKind.FellBack => Interlocked.Increment(ref _fellBack),
            ActaNodeNoticeKind.WriteSkipped => Interlocked.Increment(ref _writeSkipped),
            ActaNodeNoticeKind.WriteConflict => Interlocked.Increment(ref _writeConflict),
            ActaNodeNoticeKind.HeadDisagrees => Interlocked.Increment(ref _headDisagrees),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a notice kind"),
        };

        var sink = Sink;
        if (sink is null) return;

        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_last.Count > 256) _last.Clear();
            if (_last.TryGetValue((kind, detail), out var last) && now - last < Window) return;
            _last[(kind, detail)] = now;
        }

        sink(new ActaNodeNotice(kind, detail));
    }
}
