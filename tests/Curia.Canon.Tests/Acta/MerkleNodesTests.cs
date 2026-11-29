using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Acta;
using CsCheck;
using Xunit;

namespace Curia.Canon.Tests.Acta;

/// <summary>
/// Errata G89, R6.70 to R6.71: the stored subtrees of the Acta and the tree assembled from them. AN1 holds the node tree to <see cref="MerkleTree"/>, the oracle, at the adversarial sizes of H2(b); AN2's Canon half holds
/// the writer's derivation (<see cref="MerkleNodes.Append"/>, a binary counter) to the auditor's (<see cref="MerkleNodes.All"/>, the oracle's own recursion), which no code path calls together (AN15).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MerkleNodesTests
{
    private static ImmutableArray<ImmutableArray<byte>> Leaves(int count) =>
        [.. Enumerable.Range(0, count).Select(i => MerkleTree.LeafHash(Encoding.UTF8.GetBytes("node-leaf-" + i)))];

    /// <summary>H2(b): 0 to 9, every 2^k - 1, 2^k and 2^k + 1 for k = 2 to 12, 3 * 2^k + 1, and 25,001.</summary>
    public static IEnumerable<int> Sizes()
    {
        var sizes = new SortedSet<int>(Enumerable.Range(0, 10)) { 25_001 };
        for (var k = 2; k <= 12; k++)
        {
            sizes.Add((1 << k) - 1);
            sizes.Add(1 << k);
            sizes.Add((1 << k) + 1);
            sizes.Add((3 << k) + 1);
        }

        return sizes;
    }

    private static MerkleNodeTree TreeOver(ImmutableArray<ImmutableArray<byte>> leaves, out HashSet<(int, long)> asked)
    {
        var all = MerkleNodes.All(leaves).ToDictionary(n => (n.Level, n.Index), n => n.Hash);
        var seen = new HashSet<(int, long)>();
        asked = seen;
        return new MerkleNodeTree((level, index) =>
        {
            seen.Add((level, index));
            return all.TryGetValue((level, index), out var hash) ? hash : null;
        });
    }

    private static bool Same(ImmutableArray<byte> a, ImmutableArray<byte> b) => a.AsSpan().SequenceEqual(b.AsSpan());

    private static bool Same(ImmutableArray<ImmutableArray<byte>> a, ImmutableArray<ImmutableArray<byte>> b) => a.Length == b.Length && a.Zip(b).All(p => Same(p.First, p.Second));

    private static IEnumerable<int> IndexesToCheck(int n)
    {
        if (n <= 130) return Enumerable.Range(0, n);
        var picks = new SortedSet<int> { 0, n - 1 };
        for (var p = 1; p < n; p *= 2)
        {
            picks.Add(p);
            if (p - 1 < n) picks.Add(p - 1);
            if (p + 1 < n) picks.Add(p + 1);
        }

        var random = new Lcg(n);
        for (var i = 0; i < 64; i++) picks.Add(random.Next(n));
        return picks.Where(i => i < n);
    }

    private static IEnumerable<int> FromSizesToCheck(int n)
    {
        if (n <= 70) return Enumerable.Range(1, n);
        var picks = new SortedSet<int> { 1, n - 1, n };
        for (var p = 1; p < n; p *= 2)
        {
            picks.Add(p);
            if (p + 1 < n) picks.Add(p + 1);
            if (p - 1 >= 1) picks.Add(p - 1);
        }

        var random = new Lcg(n + 1);
        for (var i = 0; i < 40; i++) picks.Add(random.Next(1, n + 1));
        return picks.Where(i => i >= 1 && i <= n);
    }

    [Fact]
    public void AN1_TheNodeTreeEqualsTheOracleAtEveryAdversarialSize()
    {
        var checks = 0;
        foreach (var n in Sizes())
        {
            var leaves = Leaves(n);
            var tree = TreeOver(leaves, out _);

            Assert.True(Same(MerkleTree.Root(leaves), tree.Root(n)), $"root differs at size {n}");
            checks++;

            foreach (var index in IndexesToCheck(n))
            {
                Assert.True(Same(MerkleTree.InclusionPath(leaves, index), tree.InclusionPath(n, index)), $"inclusion path differs at size {n}, index {index}");
                Assert.True(Same(leaves[index], tree.Leaf(index)), $"leaf differs at size {n}, index {index}");
                checks++;
            }

            foreach (var from in FromSizesToCheck(n))
            {
                Assert.True(Same(MerkleTree.ConsistencyPath(leaves, from), tree.ConsistencyPath(from, n)), $"consistency path differs at size {n}, from {from}");
                checks++;
            }
        }

        // The positive control: the walk is not vacuous.
        Assert.True(checks > 3000, $"only {checks} checks ran");
    }

    [Fact]
    public void AN1_APrefixOfALargerTreeIsServedByTheSameStoredNodes()
    {
        // The whole point of storing complete subtrees: the tree of the first m leaves of a log of n is read from the nodes of the log of n.
        var leaves = Leaves(300);
        var tree = TreeOver(leaves, out _);
        for (var m = 1; m <= 300; m++)
        {
            var prefix = leaves[..m];
            Assert.True(Same(MerkleTree.Root(prefix), tree.Root(m)), $"root differs at prefix {m}");
            Assert.True(Same(MerkleTree.InclusionPath(prefix, m - 1), tree.InclusionPath(m, m - 1)), $"path of the last leaf differs at prefix {m}");
        }
    }

    [Fact]
    public void AN1_TheKeysAFetchNamesAreTheKeysTheRecursionAsks()
    {
        foreach (var n in new[] { 1, 2, 3, 5, 8, 13, 100, 1024, 1025, 4097 })
        {
            var leaves = Leaves(n);
            var index = n / 3;
            var from = Math.Max(1, n / 2);
            var named = MerkleNodeTree.KeysOf(t =>
            {
                _ = t.Root(n);
                _ = t.Leaf(index);
                _ = t.InclusionPath(n, index);
                if (from < n) _ = t.ConsistencyPath(from, n);
            });

            var tree = TreeOver(leaves, out var asked);
            _ = tree.Root(n);
            _ = tree.Leaf(index);
            _ = tree.InclusionPath(n, index);
            if (from < n) _ = tree.ConsistencyPath(from, n);

            Assert.True(named.Select(k => (k.Level, k.Index)).ToHashSet().SetEquals(asked), $"the dry run and the real run name different keys at size {n}");
        }
    }

    [Fact]
    public void AN1_EveryNodeAKeyRecursionAsksIsComplete_AndALeftRangeIsAligned()
    {
        // Left alignment (the comment of MerkleNodeTree): every range of power-of-two size the recursion visits starts at a multiple of its size, and so is the subtree (level, start / size), complete
        // because the range lies inside the tree. A misaligned range makes the recursion throw (MerkleNodeTree.Hash checks it), so a pass here is the property over every size and every operation.
        foreach (var n in Enumerable.Range(1, 260).Concat([1023, 1024, 1025, 4095, 4096, 4097]))
        {
            var keys = MerkleNodeTree.KeysOf(t =>
            {
                _ = t.Root(n);
                for (var i = 0; i < n; i += Math.Max(1, n / 17)) _ = t.InclusionPath(n, i);
                for (var m = 1; m < n; m += Math.Max(1, n / 13)) _ = t.ConsistencyPath(m, n);
            });

            Assert.NotEmpty(keys);
            foreach (var (level, index) in keys)
                Assert.True((index + 1) * (1L << level) <= n, $"the key ({level}, {index}) is not a complete subtree of a tree of {n}");
        }
    }

    [Fact]
    public void AN1_APropertyOverRandomSizesUpTo70000()
    {
        Gen.Int[1, 70_000].Sample(n =>
        {
            var leaves = Leaves(n);
            var tree = TreeOver(leaves, out _);
            Assert.True(Same(MerkleTree.Root(leaves), tree.Root(n)), $"root differs at size {n}");
            var random = new Lcg(n);
            for (var i = 0; i < 6; i++)
            {
                var index = random.Next(n);
                Assert.True(Same(MerkleTree.InclusionPath(leaves, index), tree.InclusionPath(n, index)), $"path differs at size {n}, index {index}");
                var from = random.Next(1, n + 1);
                Assert.True(Same(MerkleTree.ConsistencyPath(leaves, from), tree.ConsistencyPath(from, n)), $"consistency differs at size {n}, from {from}");
            }
        }, iter: 25);
    }

    [Fact]
    public void AN1_AMissingNodeIsNeverGuessedAndNeverNull()
    {
        var leaves = Leaves(10);
        var held = MerkleNodes.All(leaves).Where(n => n is not { Level: 1, Index: 3 }).ToDictionary(n => (n.Level, n.Index), n => n.Hash);
        var tree = new MerkleNodeTree((level, index) => held.TryGetValue((level, index), out var hash) ? hash : null);

        // The node (1, 3) covers leaves 6 and 7; the path of leaf 4 in a tree of 10 needs it as the sibling of its pair.
        var thrown = Assert.Throws<MerkleNodeUnavailableException>(() => tree.InclusionPath(10, 4));
        Assert.Equal(1, thrown.Level);
        Assert.Equal(3, thrown.Index);
        Assert.NotEmpty(tree.Root(10)); // the root of ten reads (3, 0) and (1, 4) and never the missing node
    }

    [Fact]
    public void AN2_TheWritersNodesEqualTheAuditorsAtEverySizeInEveryBatching()
    {
        foreach (var batch in new[] { 1, 2, 3, 5, 8 })
        {
            foreach (var n in new[] { 0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 32, 33, 64, 65, 100, 129, 300 })
            {
                var leaves = Leaves(n);
                var stored = new Dictionary<(int, long), ImmutableArray<byte>>();
                long size = 0;
                while (size < n)
                {
                    var take = (int)Math.Min(batch, n - size);
                    var peaks = MerkleNodes.PeakKeys(size).Select(k => stored[(k.Level, k.Index)]).ToArray();
                    var chunk = leaves.Skip((int)size).Take(take).ToArray();
                    for (var j = 0; j < take; j++) stored[(0, size + j)] = chunk[j];
                    foreach (var node in MerkleNodes.Append(size, peaks, chunk)) stored[(node.Level, node.Index)] = node.Hash;
                    size += take;
                }

                var expected = MerkleNodes.All(leaves);
                Assert.Equal(MerkleNodes.Count(n), expected.Length);
                Assert.Equal(expected.Length, stored.Count);
                foreach (var node in expected)
                    Assert.True(stored.TryGetValue((node.Level, node.Index), out var held) && Same(held, node.Hash), $"batch {batch}, size {n}: node ({node.Level}, {node.Index}) differs");
            }
        }
    }

    [Fact]
    public void AN2_TheStoredSetIsExactlyTheCompleteSubtrees()
    {
        foreach (var n in Sizes().Where(n => n <= 5000))
        {
            var all = MerkleNodes.All(Leaves(n));
            Assert.Equal(MerkleNodes.Count(n), all.Length);
            Assert.All(all, node => Assert.True((node.Index + 1) * (1L << node.Level) <= n, $"({node.Level}, {node.Index}) is not complete at {n}"));
            Assert.Equal(all.Length, all.Select(node => (node.Level, node.Index)).Distinct().Count());
        }
    }

    [Fact]
    public void AN2_ACountOfZeroIsEmptyAndTheCountFormulaIsTheSumOfFloors()
    {
        Assert.Empty(MerkleNodes.All([]));
        Assert.Equal(0, MerkleNodes.Count(0));
        Assert.Equal(1, MerkleNodes.Count(1));
        Assert.Equal(3, MerkleNodes.Count(2));
        Assert.Equal(4, MerkleNodes.Count(3));
        Assert.Equal(7, MerkleNodes.Count(4));
        Assert.Equal(25_001 + 12_500 + 6_250 + 3_125 + 1_562 + 781 + 390 + 195 + 97 + 48 + 24 + 12 + 6 + 3 + 1, MerkleNodes.Count(25_001));
    }

    [Fact]
    public void AN2_APeakSetOfTheWrongSizeIsRefused()
    {
        _ = Assert.Throws<ArgumentException>(() => MerkleNodes.Append(5, [Leaves(1)[0]], Leaves(1)));
    }

    /// <summary>A seeded sequence, so a failing size is reproducible (the analyzer refuses System.Random).</summary>
    private sealed class Lcg(int seed)
    {
        private ulong _state = (ulong)seed * 6364136223846793005UL + 1442695040888963407UL;

        public int Next(int max) => Next(0, max);

        public int Next(int min, int max)
        {
            _state = (_state * 6364136223846793005UL) + 1442695040888963407UL;
            return min + (int)((_state >> 33) % (ulong)(max - min));
        }
    }
}
