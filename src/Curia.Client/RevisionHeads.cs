using System.Collections.Immutable;
using Curia.Domain.Serving;

namespace Curia.Client;

/// <summary>What the walk settled for one inbox row (errata G138, R10.126 (rev.), R10.131).</summary>
public enum RevisionState
{
    /// <summary>The Forum lists no revision of the question: unrevised. No label, no count. (A question whose every branch ends at a revision the Forum lists and does not serve is <see cref="NotServed"/>, errata G142.)</summary>
    None = 0,

    /// <summary>At least one branch's head is named. Labelled and counted.</summary>
    Named,

    /// <summary>A check that was not run (a read failed, a bound was reached, a list not stated, a cycle). Says so, names nothing, is not counted.</summary>
    NotChecked,

    /// <summary>
    /// Errata G142 (R10.135, R11.163): the Forum lists a revision and every branch of the chain ends at a revision it does not serve (listed by digest alone, or answered <c>404</c>), so no head can be named. The row says so, names nothing and
    /// is counted in a number of its own, never in the revised count.
    /// </summary>
    NotServed,
}

/// <summary>
/// One row's resolved chain: the heads, in the order the Forum lists the first hops, or nothing. <see cref="FirstHopSuperseded"/> (errata G141, R10.134) is true only in <see cref="RevisionState.Named"/>, when the walk read a first-hop
/// revision, the Forum served it, and its own list names at least one successor: a property of the walk, never a comparison of ids with the heads (a first hop that answers <c>404</c> or is listed by digest alone is not known to be superseded).
/// <see cref="UnservedBranches"/> (errata G142, R11.163) is the number of branches that ended at a revision the Forum does not serve, set only in <see cref="RevisionState.Named"/>; the two members are independent, and a state other than
/// <see cref="RevisionState.Named"/> carries neither.
/// </summary>
public sealed record RowRevision(RevisionState State, ImmutableArray<string> HeadIds, bool FirstHopSuperseded = false, int UnservedBranches = 0)
{
    /// <summary>The row has no label and no count.</summary>
    public static RowRevision None { get; } = new(RevisionState.None, []);

    /// <summary>The row says NOT CHECKED, names no revision and is not counted.</summary>
    public static RowRevision NotChecked { get; } = new(RevisionState.NotChecked, []);

    /// <summary>The row says that the newest revision is not served, names no revision and is counted in its own number (errata G142).</summary>
    public static RowRevision NotServed { get; } = new(RevisionState.NotServed, []);
}

/// <summary>
/// Errata G138, R11.159: the head of each branch of the chain behind each labelled inbox row, by the client's walk of <c>GET /v1/posts/{id}</c>, one read a hop, anonymous, with the marking the caller already uses.
/// It is the Forum's word as of the walk and verifies nothing (non-property (d)): reading the revision named checks its signature. A row whose first hop lists no served successor causes no read.
///
/// <para>A branch ends in one of three ways: a head (a served post that lists none), nothing (a successor the Forum lists by digest alone, or answers <c>404</c>: a revision it does not serve) or
/// not checked (any other failure, a bound reached, a list not stated, a revisit). A row is not checked if any of its branches is: a fork whose sibling could not be read must not name only the one that could.</para>
/// </summary>
public static class RevisionHeads
{
    /// <summary>R11.159's bound on a branch: at most this many hops are read after the question (the number <see cref="QuestionChain.WalkBound"/> already is for <c>curia read</c>).</summary>
    public const int HopBound = QuestionChain.WalkBound;

    /// <summary>R11.159's bound on a page: at most this many posts are read for all its rows.</summary>
    public const int PageBound = 100;

    /// <summary>R11.159's bound on concurrency: at most this many reads in flight.</summary>
    public const int InFlightBound = 4;

    private enum Ending
    {
        Head,
        Unserved,
        NotChecked,
    }

    private readonly record struct Branch(Ending Ending, string? HeadId);

    /// <summary>What one row's walk saw beyond its branches: whether a first-hop revision was read, served and itself lists a successor.</summary>
    private sealed class RowTrace
    {
        internal bool FirstHopSuperseded { get; set; }
    }

    private sealed class Page(ForumClient client, MarkingMode marking) : IDisposable
    {
        private readonly SemaphoreSlim _inFlight = new(InFlightBound);
        private int _reads;

        public void Dispose() => _inFlight.Dispose();

        internal async Task<RowRevision> ResolveAsync(ProvenancePost row, CancellationToken ct)
        {
            var first = row.Provenance.SupersededBy;

            // Absent (default) and empty are different things on a hop, and the same here: the row's own list is the inbox's, and both mean no walk.
            if (first.IsDefaultOrEmpty) return RowRevision.None;

            var branches = new List<Branch>();
            var trace = new RowTrace();
            foreach (var successor in first)
            {
                if (successor.PostId is not { } id) branches.Add(new Branch(Ending.Unserved, null));
                else branches.AddRange(await WalkAsync(id, 1, new HashSet<string>(StringComparer.Ordinal) { row.PostId }, trace, ct).ConfigureAwait(false));
            }

            if (branches.Any(b => b.Ending is Ending.NotChecked)) return RowRevision.NotChecked;
            var heads = branches.Where(b => b.Ending is Ending.Head).Select(b => b.HeadId!).ToImmutableArray();
            return heads.IsEmpty ? RowRevision.NotServed : new RowRevision(RevisionState.Named, heads, trace.FirstHopSuperseded, branches.Count(b => b.Ending is Ending.Unserved));
        }

        private async Task<IEnumerable<Branch>> WalkAsync(string id, int hop, HashSet<string> path, RowTrace trace, CancellationToken ct)
        {
            if (hop > HopBound || !path.Add(id)) return [new Branch(Ending.NotChecked, null)];
            if (Interlocked.Increment(ref _reads) > PageBound) return [new Branch(Ending.NotChecked, null)];

            ForumResult<ProvenancePost> read;
            await _inFlight.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                read = await client.GetPostAsync(id, marking, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return [new Branch(Ending.NotChecked, null)];
            }
            finally
            {
                _inFlight.Release();
            }

            if (!read.TryGetValue(out var post, out var refusal))
                return [new Branch(refusal!.Kind is RefusalKind.NotFound && refusal.Status == 404 ? Ending.Unserved : Ending.NotChecked, null)];

            var list = post!.Provenance.SupersededBy;
            if (list.IsDefault) return [new Branch(Ending.NotChecked, null)];
            if (list.IsEmpty) return [new Branch(Ending.Head, id)];

            // Errata G141: the first hop was read, the Forum served it and its own list names a successor. Only ever set to true.
            if (hop == 1) trace.FirstHopSuperseded = true;

            var branches = new List<Branch>();
            foreach (var successor in list)
            {
                if (successor.PostId is not { } next) branches.Add(new Branch(Ending.Unserved, null));
                else branches.AddRange(await WalkAsync(next, hop + 1, [.. path], trace, ct).ConfigureAwait(false));
            }

            return branches;
        }
    }

    /// <summary>Resolves each row of <paramref name="rows"/>, in order, at most <see cref="InFlightBound"/> reads at once.</summary>
    public static async Task<ImmutableArray<RowRevision>> ResolveAsync(ForumClient client, ImmutableArray<ProvenancePost> rows, MarkingMode marking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (rows.IsDefaultOrEmpty) return [];

        using var page = new Page(client, marking);
        var resolved = await Task.WhenAll(rows.Select(row => page.ResolveAsync(row, ct))).ConfigureAwait(false);
        return [.. resolved];
    }
}
