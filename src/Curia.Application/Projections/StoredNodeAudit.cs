using System.Collections.Immutable;
using Curia.Canon.Acta;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Projections;

/// <summary>A row of <c>acta_nodes</c> as stored (errata G89): its key, its hash and, for a leaf, the <c>seq</c> of the row it says it is.</summary>
public readonly record struct StoredNodeRow(int Level, long Index, ImmutableArray<byte> Hash, long? Seq);

/// <summary>
/// What <see cref="StoredNodeAudit.Check"/> found. Every list is the first few keys in (level, index) order; the counts are of all of them.
/// <paramref name="Missing"/> is a node the log's tree has and the table lacks (reported, never an integrity finding: the page falls back and <c>backfill-nodes</c> fills it); <paramref name="Differing"/> is a node whose hash,
/// or a level-0 node whose <c>seq</c>, is not the recomputation's (a finding, never repaired); <paramref name="Extra"/> is a node the log's tree does not have (beyond the tree, or of an incomplete subtree).
/// </summary>
public sealed record StoredNodeFindings(
    long Expected,
    long Stored,
    long MissingCount,
    IReadOnlyList<(int Level, long Index)> Missing,
    long DifferingCount,
    IReadOnlyList<(int Level, long Index)> Differing,
    long ExtraCount,
    IReadOnlyList<(int Level, long Index)> Extra)
{
    /// <summary>The findings that make a node untrustworthy: a node that differs, or one the tree does not have.</summary>
    public bool HasFindings => DifferingCount > 0 || ExtraCount > 0;
}

/// <summary>
/// Errata G89, R6.72, R11.120: the control that does not read the table to decide. Every leaf is hashed from its row, the whole expected set is derived by <see cref="MerkleNodes.All"/> (the oracle's own recursion: never
/// <see cref="MerkleNodes.Append"/>, which the append and the backfill use, so the writer and the auditor derive the nodes differently), and the stored rows are compared with it. A node that differs is reported and
/// never healed: a repair that rewrote a node from the rows would be the Forum deciding what the log's tree is, and it holds no UPDATE.
/// </summary>
public static class StoredNodeAudit
{
    private const int Listed = 20;

    public static Result<StoredNodeFindings> Check(IReadOnlyList<AppendedEvent> log, IReadOnlyList<StoredNodeRow> stored)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(stored);

        var leaves = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(log.Count);
        for (var i = 0; i < log.Count; i++)
        {
            if (!LogLeaf.Hash(log[i]).TryGetValue(out var hashed, out var error))
                return Result<StoredNodeFindings>.Fail(ActaErrors.LeafUncomputable(i, error!));
            leaves.Add(hashed);
        }

        var expected = MerkleNodes.All(leaves.MoveToImmutable());
        var expectedByKey = new Dictionary<(int, long), ImmutableArray<byte>>(expected.Length);
        foreach (var node in expected) expectedByKey[(node.Level, node.Index)] = node.Hash;

        var differing = new List<(int, long)>();
        var extra = new List<(int, long)>();
        var seen = new HashSet<(int, long)>();
        long differingCount = 0, extraCount = 0;
        foreach (var row in stored.OrderBy(r => r.Level).ThenBy(r => r.Index))
        {
            var key = (row.Level, row.Index);
            if (!expectedByKey.TryGetValue(key, out var hash))
            {
                extraCount++;
                if (extra.Count < Listed) extra.Add(key);
                continue;
            }

            seen.Add(key);

            // A level-0 node is the leaf of the row of that rank and says which row it is: its hash and its seq are both held to the row.
            var wrongSeq = row.Level == 0 && row.Seq != log[(int)row.Index].Seq.Value;
            if (!row.Hash.AsSpan().SequenceEqual(hash.AsSpan()) || wrongSeq || (row.Level != 0 && row.Seq is not null))
            {
                differingCount++;
                if (differing.Count < Listed) differing.Add(key);
            }
        }

        var missing = expected.Where(n => !seen.Contains((n.Level, n.Index))).ToList();
        return Result<StoredNodeFindings>.Ok(new StoredNodeFindings(
            expected.Length,
            stored.Count,
            missing.Count,
            [.. missing.Take(Listed).Select(n => (n.Level, n.Index))],
            differingCount,
            differing,
            extraCount,
            extra));
    }
}
