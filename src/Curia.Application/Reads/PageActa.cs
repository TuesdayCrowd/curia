using System.Collections.Immutable;
using Curia.Application.Projections;
using Curia.Canon.Acta;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.Application.Reads;

/// <summary>
/// The Acta a response that serves posts asks of the log, built from what one read plan returned (errata G87, fifth part, R6.69 (rev.)): the stored leaf of every row of the log, read index-only in the
/// plan's snapshot, the <c>log.head</c> rows, and the rows' own log indices. It offers what <see cref="IActaView"/> asks and nothing more, and it is the <see cref="ActaLog"/> the whole-log fold would
/// have made for the same snapshot, row for row: the leaves are the fold's leaves, a proof is the fold's proof, and a leaf index is the row's own R6.47 index, never a place in a list that was cut.
/// Where the whole-log fold would fail (a head or key row the operator tool wrote malformed, a leaf that cannot be computed) <see cref="Of"/> returns null and the response carries no proof, as it did.
/// <b>Dropped with the request</b>: it holds a <see cref="MerkleSubtreeCache"/> over its own leaves and is never static (register item 403).
/// </summary>
public sealed class PageActa : IActaView
{
    private readonly ImmutableArray<ImmutableArray<byte>> _leaves;
    private readonly MerkleSubtreeCache _subtrees;
    private readonly IReadOnlyDictionary<string, long> _indexByEventId;

    private PageActa(ImmutableArray<ImmutableArray<byte>> leaves, ImmutableArray<SignedHead> heads, IReadOnlyDictionary<string, long> indexByEventId)
    {
        _leaves = leaves;
        Heads = heads;
        _indexByEventId = indexByEventId;
        _subtrees = new MerkleSubtreeCache(leaves);
    }

    /// <summary>How many leaves were hashed from a row and not read from the column.</summary>
    public int LeavesRecomputed { get; private init; }

    public long TreeSize => _leaves.Length;

    public ImmutableArray<SignedHead> Heads { get; }

    public SignedHead? LatestHead => Heads.IsEmpty ? null : Heads[^1];

    public long? IndexOf(string eventId) => _indexByEventId.TryGetValue(eventId, out var index) ? index : null;

    public InclusionProof? Inclusion(long index, long treeSize)
    {
        if (treeSize < 1 || treeSize > TreeSize || index < 0 || index >= treeSize)
            return null;

        return new InclusionProof(
            index,
            treeSize,
            _leaves[checked((int)index)],
            _subtrees.InclusionPath(checked((int)treeSize), checked((int)index)),
            _subtrees.Root(checked((int)treeSize)));
    }

    /// <summary>
    /// The page's Acta over <paramref name="slice"/>, which the plan made <see cref="ReadPlan.WithLeaves"/> and read the <see cref="ReadClause.Keys"/> and <see cref="ReadClause.Heads"/> of; null where the
    /// whole-log fold would fail. A slice read without them throws <see cref="OutOfScopeException"/>: an Acta over leaves nobody read would be a proof of nothing.
    /// </summary>
    public static PageActa? Of(LogSlice slice)
    {
        ArgumentNullException.ThrowIfNull(slice);

        if (slice.Leaves is not { } leaves) throw new OutOfScopeException("the leaves of the log");
        if (!slice.Scope.CoversHeads) throw new OutOfScopeException("the signed heads");
        if (!slice.Scope.PublishedKeys && !slice.Scope.IsWhole) throw new OutOfScopeException("the published keys");
        if (leaves.Unhashable is not null) return null;

        var heads = ImmutableArray.CreateBuilder<SignedHead>();
        var index = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in slice.Rows)
        {
            index[row.Event.Event.Id.Value] = row.LogIndex;
            switch (row.Event.Event.Type.Value)
            {
                case LogEntries.HeadType:
                    if (!ActaLog.ReadHead(row.LogIndex, row.Event.Event.Payload).TryGetValue(out var head, out _)) return null;
                    heads.Add(head!);
                    break;
                case LogEntries.KeyType:
                    if (!ActaLog.ReadKey(row.LogIndex, row.Event.Event.Payload).IsOk) return null;
                    break;
                case LogEntries.DeclarationKeyType:
                    if (!ActaLog.ReadDeclarationKey(row.LogIndex, row.Event.Event.Payload).IsOk) return null;
                    break;
                case LogEntries.OperatorKeyType:
                    if (!ActaLog.ReadOperatorKey(row.LogIndex, row.Event.Event.Payload).IsOk) return null;
                    break;
                default:
                    break;
            }
        }

        return new PageActa(leaves.Leaves, heads.ToImmutable(), index) { LeavesRecomputed = leaves.Recomputed };
    }
}
