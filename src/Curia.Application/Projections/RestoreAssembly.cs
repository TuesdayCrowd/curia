using System.Collections.Immutable;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.Application.Projections;

/// <summary>One restored copy as the assembly reads it: its rows (<c>seq &gt; 0</c>, in order) and its stored nodes, or none where the copy holds no node table.</summary>
public sealed record SourceCopy(IReadOnlyList<AppendedEvent> Rows, IReadOnlyList<StoredNodeRow>? Nodes);

public enum AssemblyRefusalKind
{
    /// <summary>Two verified heads of one size with different roots: neither is picked.</summary>
    Fork,

    /// <summary>One event id at two sequence values: the sources do not share a numbering.</summary>
    Lineage,

    /// <summary>No verified head, so nothing is proven.</summary>
    NothingProven,
}

/// <summary>What <see cref="RestoreAssembly.Assemble"/> decided.</summary>
public abstract record AssemblyOutcome;

public sealed record AssemblyRefused(AssemblyRefusalKind Kind, HeadFork? Fork) : AssemblyOutcome;

public sealed record AssemblyAssembled(ProvenLog Log) : AssemblyOutcome;

/// <summary>A position of the repaired log's old numbering: a row proven by a head, a hash with no row, or a block of positions with no rows.</summary>
public abstract record ProvenEntry(long Position)
{
    /// <summary>How many positions the entry covers.</summary>
    public virtual long Length => 1;
}

public sealed record ProvenRow(long Position, AppendedEvent Event) : ProvenEntry(Position);

public sealed record ProvenLostEntry(long Position, ImmutableArray<byte> Hash) : ProvenEntry(Position);

public sealed record ProvenLostBlock(long Position, int Level, ImmutableArray<byte> Hash) : ProvenEntry(Position)
{
    public override long Length => 1L << Level;
}

/// <summary>A row a source holds that no head proves into the log.</summary>
public sealed record SetAsideRow(AppendedEvent Event, SetAsideReason Reason);

/// <summary>
/// What the sources prove, in the old numbering: <see cref="Entries"/> cover positions 0 to <see cref="Size"/> - 1 with no gap in the numbering, every row of them folded to a signed root.
/// <see cref="Tail"/> is every row after that point (authored, not proven). <see cref="ClaimedBeyond"/> are verified head sizes past <see cref="Size"/> that nothing proves.
/// </summary>
public sealed record ProvenLog(
    long Size,
    ImmutableArray<ProvenEntry> Entries,
    ImmutableArray<AppendedEvent> Tail,
    ImmutableArray<SetAsideRow> SetAside,
    ImmutableArray<long> ClaimedBeyond,
    UnresolvedReason? StoppedBecause,
    ImmutableArray<SignedHead> Checkpoints);

/// <summary>
/// Errata G122, R6.78. A pure assembly of the longest log signed heads prove from several copies. Nothing a source says of itself is trusted (its stored leaves, nodes and head placement are hints, never
/// admissions): each row is admitted only as a member of a segment whose leaves, recomputed from the rows, fold with the proven prefix to the root of a head that verified under the announced key.
/// </summary>
public static class RestoreAssembly
{
    public static AssemblyOutcome Assemble(IReadOnlyList<SourceCopy> sources, Func<SignedHead, bool> verifies, IReadOnlyList<SignedHead> retained)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(verifies);
        ArgumentNullException.ThrowIfNull(retained);

        // Lineage: one event id at two sequence values means the copies do not share one numbering.
        var seqOfEvent = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var source in sources)
            foreach (var row in source.Rows)
            {
                if (seqOfEvent.TryGetValue(row.Event.Id.Value, out var seen) && seen != row.Seq.Value)
                    return new AssemblyRefused(AssemblyRefusalKind.Lineage, null);
                seqOfEvent[row.Event.Id.Value] = row.Seq.Value;
            }

        // Slots: a seq value and the distinct rows (by recomputed leaf) the sources hold at it.
        var bySeq = new SortedDictionary<long, List<(ImmutableArray<byte> Leaf, ImmutableArray<byte>? Stored, AppendedEvent Row)>>();
        var uncomputable = new List<SetAsideRow>();
        var pooled = new List<PooledHead>();
        var number = 0;
        foreach (var source in sources)
        {
            number++;
            for (var i = 0; i < source.Rows.Count; i++)
            {
                var row = source.Rows[i];
                if (!LogLeaf.Hash(row).TryGetValue(out var leaf, out _))
                {
                    uncomputable.Add(new SetAsideRow(row, SetAsideReason.AlteredVariant));
                    continue;
                }

                if (!bySeq.TryGetValue(row.Seq.Value, out var variants)) bySeq[row.Seq.Value] = variants = [];
                if (!variants.Any(v => v.Leaf.AsSpan().SequenceEqual(leaf.AsSpan())))
                    variants.Add((leaf, StoredOf(row), row));

                if (row.Event.Type.Value == LogEntries.HeadType
                    && ActaLog.ReadHeadClaim(i, row.Event.Payload).TryGetValue(out var head, out _) && verifies(head!))
                    pooled.Add(new PooledHead(number, head!));
            }
        }

        foreach (var head in retained) pooled.Add(new PooledHead(0, head));
        if (HeadPool.FindFork(pooled) is { } fork) return new AssemblyRefused(AssemblyRefusalKind.Fork, fork);

        var checkpoints = pooled.GroupBy(p => p.Head.TreeSize).OrderBy(g => g.Key).Where(g => g.Key > 0).Select(g => g.First().Head).ToImmutableArray();
        if (checkpoints.IsEmpty) return new AssemblyRefused(AssemblyRefusalKind.NothingProven, null);

        var slots = bySeq.Values.Select(v => v).ToList();
        var verifiedSizes = checkpoints.Select(c => c.TreeSize).ToHashSet();
        var headSlot = new Dictionary<long, int>();
        for (var s = 0; s < slots.Count; s++)
            foreach (var variant in slots[s])
                if (variant.Row.Event.Type.Value == LogEntries.HeadType
                    && ActaLog.ReadHeadClaim(0, variant.Row.Event.Payload).TryGetValue(out var claim, out _)
                    && verifiedSizes.Contains(claim!.TreeSize) && verifies(claim) && !headSlot.ContainsKey(claim.TreeSize))
                    headSlot[claim.TreeSize] = s;

        var (leafHints, nodeHints) = Hints(sources);
        var frontier = new Frontier();
        long position = 0;
        var cursor = 0;
        var entries = new List<ProvenEntry>();
        var asides = new List<SetAsideRow>(uncomputable);
        UnresolvedReason? stopped = null;
        foreach (var checkpoint in checkpoints)
        {
            if (checkpoint.TreeSize <= position) continue;
            var limit = Math.Max(cursor, headSlot.TryGetValue(checkpoint.TreeSize, out var hs) ? hs : slots.Count);
            var problemSlots = slots.Skip(cursor).Take(limit - cursor)
                .Select(vs => new Slot([.. vs.Select(v => new SlotVariant(v.Leaf, v.Stored))])).ToImmutableArray();
            var problem = new SegmentProblem(frontier.Clone(), position, checkpoint.TreeSize, checkpoint.Root, problemSlots, leafHints, nodeHints);
            var result = SegmentSolver.Solve(problem);
            if (result is SegmentUnresolved unresolved)
            {
                stopped = unresolved.Reason;
                break;
            }

            var proven = (SegmentProven)result;
            foreach (var entry in proven.Entries)
            {
                switch (entry)
                {
                    case SegmentRow row:
                        entries.Add(new ProvenRow(position, slots[cursor + row.Slot][row.Variant].Row));
                        frontier.Push(slots[cursor + row.Slot][row.Variant].Leaf);
                        position++;
                        break;
                    case SegmentLost lost:
                        entries.Add(new ProvenLostEntry(position, lost.Hash));
                        frontier.Push(lost.Hash);
                        position++;
                        break;
                    case SegmentBlock block:
                        entries.Add(new ProvenLostBlock(position, block.Level, block.Hash));
                        frontier.PushSubtree(1L << block.Level, block.Hash);
                        position += 1L << block.Level;
                        break;
                    default:
                        break;
                }
            }

            foreach (var aside in proven.SetAsides)
                asides.Add(new SetAsideRow(slots[cursor + aside.Slot][aside.Variant].Row, aside.Reason));

            cursor += proven.NextSlot;
        }

        var tail = slots.Skip(cursor).Select(vs => vs[0].Row).ToImmutableArray();
        var claimed = checkpoints.Where(c => c.TreeSize > position).Select(c => c.TreeSize).ToImmutableArray();
        var coveredCheckpoints = checkpoints.Where(c => c.TreeSize <= position).ToImmutableArray();
        return new AssemblyAssembled(new ProvenLog(position, [.. entries], tail, [.. asides], claimed, stopped, coveredCheckpoints));
    }

    private static ImmutableArray<byte>? StoredOf(AppendedEvent row)
    {
        const string prefix = "sha256:";
        if (row.StoredLeafHash is not { } text || !text.StartsWith(prefix, StringComparison.Ordinal)) return null;
        try { return [.. Convert.FromHexString(text[prefix.Length..])]; }
        catch (FormatException) { return null; }
    }

    private static (Dictionary<long, ImmutableArray<ImmutableArray<byte>>> Leaf, Dictionary<(int, long), ImmutableArray<ImmutableArray<byte>>> Node) Hints(IReadOnlyList<SourceCopy> sources)
    {
        var leaf = new Dictionary<long, List<ImmutableArray<byte>>>();
        var node = new Dictionary<(int, long), List<ImmutableArray<byte>>>();
        foreach (var source in sources)
        {
            if (source.Nodes is null) continue;
            foreach (var row in source.Nodes)
            {
                var list = row.Level == 0
                    ? (leaf.TryGetValue(row.Index, out var l) ? l : leaf[row.Index] = [])
                    : (node.TryGetValue((row.Level, row.Index), out var m) ? m : node[(row.Level, row.Index)] = []);
                if (!list.Any(h => h.AsSpan().SequenceEqual(row.Hash.AsSpan()))) list.Add(row.Hash);
            }
        }

        return (leaf.ToDictionary(kv => kv.Key, kv => kv.Value.ToImmutableArray()), node.ToDictionary(kv => kv.Key, kv => kv.Value.ToImmutableArray()));
    }
}
