using System.Collections.Immutable;
using System.Numerics;

namespace Curia.Canon.Acta;

/// <summary>
/// One node of a perfect subtree of the Acta (errata G89): the subtree of <c>2^Level</c> leaves that covers the log indices <c>Index * 2^Level</c> to <c>(Index + 1) * 2^Level - 1</c>. A log index is R6.47's, the rank
/// of a row among the rows of the log and never its <c>seq</c>. Level 0 is a leaf.
/// </summary>
public readonly record struct PerfectNode(int Level, long Index, ImmutableArray<byte> Hash);

/// <summary>
/// The complete subtrees of RFC 9162's tree (§2.1.1), which never change once complete (the hash of a perfect subtree depends only on its leaves), and the two ways this repository derives them:
/// <see cref="Append"/>, the writer's (a binary counter over the stored peaks, O(log n) state and no read of a leaf), and <see cref="All"/>, the auditor's (a top-down recursion over the oracle's own
/// <see cref="MerkleTree.NodeHash"/>, from the leaves alone). No code path calls both: the writer and the auditor must derive the nodes differently (errata G89, AN15). Pure and BCL-only (CS-6).
/// </summary>
public static class MerkleNodes
{
    /// <summary>The deepest level a node can have: a tree of fewer than 2^63 leaves. db/0010's CHECK holds the same bound.</summary>
    public const int MaxLevel = 62;

    /// <summary>
    /// The peaks of a tree of <paramref name="size"/> leaves, as keys, highest level first: <c>(L, (size &gt;&gt; L) - 1)</c> for each set bit L of the size. They are the roots of the maximal perfect subtrees the
    /// tree is made of, and every one of them is a complete subtree, so every one is stored.
    /// </summary>
    public static IReadOnlyList<(int Level, long Index)> PeakKeys(long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        var keys = new List<(int, long)>();
        for (var level = MaxLevel; level >= 0; level--)
            if (((size >> level) & 1) == 1) keys.Add((level, (size >> level) - 1));

        return keys;
    }

    /// <summary>
    /// The nodes of level 1 and up that <paramref name="newLeaves"/> complete when they are appended to a tree of <paramref name="size"/> leaves whose peaks (in the order of <see cref="PeakKeys"/>) hold the hashes
    /// <paramref name="peakHashes"/>. The leaf of log index <c>size + j</c> is <paramref name="newLeaves"/>[j]; the level-0 rows are the caller's. A binary counter: a leaf is a peak of level 0, and two peaks
    /// of one level are one of the level above.
    /// </summary>
    public static ImmutableArray<PerfectNode> Append(long size, IReadOnlyList<ImmutableArray<byte>> peakHashes, IReadOnlyList<ImmutableArray<byte>> newLeaves)
    {
        ArgumentNullException.ThrowIfNull(peakHashes);
        ArgumentNullException.ThrowIfNull(newLeaves);

        var keys = PeakKeys(size);
        if (keys.Count != peakHashes.Count)
            throw new ArgumentException($"A tree of {size} leaves has {keys.Count} peaks, not {peakHashes.Count}.", nameof(peakHashes));

        var stack = new List<PerfectNode>(keys.Count + 1);
        for (var i = 0; i < keys.Count; i++) stack.Add(new PerfectNode(keys[i].Level, keys[i].Index, peakHashes[i]));

        var completed = ImmutableArray.CreateBuilder<PerfectNode>();
        for (var j = 0; j < newLeaves.Count; j++)
        {
            stack.Add(new PerfectNode(0, size + j, newLeaves[j]));
            while (stack.Count >= 2 && stack[^1].Level == stack[^2].Level)
            {
                var right = stack[^1];
                var left = stack[^2];
                stack.RemoveRange(stack.Count - 2, 2);
                var merged = new PerfectNode(left.Level + 1, left.Index / 2, MerkleTree.NodeHash(left.Hash.AsSpan(), right.Hash.AsSpan()));
                completed.Add(merged);
                stack.Add(merged);
            }
        }

        return completed.ToImmutable();
    }

    /// <summary>
    /// Every complete perfect subtree of the tree over <paramref name="leaves"/>, level 0 included, ordered by level and then index: <c>sum over L of floor(n / 2^L)</c> nodes. Derived top-down, by the recursion
    /// of §2.1.1 over <see cref="MerkleTree.NodeHash"/> (a perfect range splits in halves, which is <see cref="MerkleTree.SplitPoint"/> of a power of two), memoized, and never by <see cref="Append"/>.
    /// </summary>
    public static ImmutableArray<PerfectNode> All(ImmutableArray<ImmutableArray<byte>> leaves)
    {
        long n = leaves.Length;
        var memo = new Dictionary<(int, long), ImmutableArray<byte>>();

        ImmutableArray<byte> Hash(int level, long index)
        {
            if (level == 0) return leaves[checked((int)index)];
            if (memo.TryGetValue((level, index), out var known)) return known;
            var hash = MerkleTree.NodeHash(Hash(level - 1, index * 2).AsSpan(), Hash(level - 1, index * 2 + 1).AsSpan());
            memo[(level, index)] = hash;
            return hash;
        }

        var all = ImmutableArray.CreateBuilder<PerfectNode>();
        for (var level = 0; level <= MaxLevel && (n >> level) > 0; level++)
            for (long index = 0; index < (n >> level); index++)
                all.Add(new PerfectNode(level, index, Hash(level, index)));

        return all.ToImmutable();
    }

    /// <summary>The number of complete subtrees of a tree of <paramref name="size"/> leaves: <c>sum over L of floor(size / 2^L)</c>.</summary>
    public static long Count(long size)
    {
        long total = 0;
        for (var level = 0; level <= MaxLevel && (size >> level) > 0; level++) total += size >> level;
        return total;
    }

    /// <summary>The level of a range of <paramref name="length"/> leaves when the length is a power of two; -1 otherwise.</summary>
    internal static int LevelOf(long length) => length > 0 && BitOperations.IsPow2(length) ? BitOperations.Log2((ulong)length) : -1;
}
