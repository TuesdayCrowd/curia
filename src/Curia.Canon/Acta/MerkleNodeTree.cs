using System.Collections.Immutable;

namespace Curia.Canon.Acta;

/// <summary>A node a <see cref="MerkleNodeTree"/> needed and its lookup did not hold: never guessed, never <c>null</c> (errata G89).</summary>
public sealed class MerkleNodeUnavailableException : InvalidOperationException
{
    public MerkleNodeUnavailableException()
        : base("A perfect node the recursion needs is not held.")
    {
    }

    public MerkleNodeUnavailableException(string message)
        : base(message)
    {
    }

    public MerkleNodeUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public MerkleNodeUnavailableException(int level, long index)
        : base($"The perfect node at level {level}, index {index} is not held.")
    {
        Level = level;
        Index = index;
    }

    public int Level { get; }

    public long Index { get; }
}

/// <summary>
/// A root, an audit path or a consistency path of RFC 9162's tree, assembled from the stored hashes of perfect subtrees (<see cref="MerkleNodes"/>) and nothing else: O(log n) lookups and hashes.
/// The recursion is <see cref="MerkleSubtreeCache"/>'s own (the split from <see cref="MerkleTree.SplitPoint"/>, the path order, the node hash), which <see cref="MerkleTree"/> stays the oracle of.
///
/// <para><b>Why a range that is a power of two is a stored node.</b> Every range <c>[s, s + n)</c> the recursion visits has <c>s</c> a multiple of the largest power of two not above <c>n</c>: it holds for
/// the root range (<c>s = 0</c>); the left child has size <c>k</c>, the largest power of two below <c>n</c>, which divides that power; the right child starts at <c>s + k</c> and has size at most <c>k</c>.
/// So a range of a power-of-two size starts at a multiple of its size, and is the subtree <c>(level, s / n)</c>, which is complete because the range lies inside the tree. Held by a property test.</para>
///
/// <para><b>The key set a request needs</b> is the one the recursion asks for: <see cref="KeysOf"/> runs the same recursion with a lookup that records the keys, so the set fetched and the set used cannot differ.</para>
/// </summary>
public sealed class MerkleNodeTree(Func<int, long, ImmutableArray<byte>?> lookup)
{
    private static readonly ImmutableArray<byte> Placeholder = [.. new byte[MerkleTree.HashLength]];
    private int _nodeHashes;

    /// <summary>How many interior hashes this instance computed: the cost, for the complexity probes.</summary>
    public int NodeHashes => _nodeHashes;

    /// <summary>The keys the recursion run by <paramref name="use"/> asks for, in order of level and index.</summary>
    public static IReadOnlyList<(int Level, long Index)> KeysOf(Action<MerkleNodeTree> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        var keys = new SortedSet<(int Level, long Index)>();
        use(new MerkleNodeTree((level, index) =>
        {
            keys.Add((level, index));
            return Placeholder;
        }));

        return [.. keys];
    }

    /// <summary>MTH of the first <paramref name="size"/> leaves.</summary>
    public ImmutableArray<byte> Root(long size) => size == 0 ? MerkleTree.EmptyRoot() : Hash(0, size);

    /// <summary>The hash of the leaf at <paramref name="index"/>.</summary>
    public ImmutableArray<byte> Leaf(long index) => Hash(index, index + 1);

    /// <summary>PATH(m, D[size]) (§2.1.3.1).</summary>
    public ImmutableArray<ImmutableArray<byte>> InclusionPath(long size, long index)
    {
        if (index < 0 || index >= size) throw new ArgumentOutOfRangeException(nameof(index), index, "Not a leaf of this tree");
        var path = ImmutableArray.CreateBuilder<ImmutableArray<byte>>();
        Path(0, size, index, path);
        return path.ToImmutable();
    }

    /// <summary>PROOF(m, D[n]) (§2.1.4.1) from the first <paramref name="fromSize"/> leaves to the first <paramref name="toSize"/>.</summary>
    public ImmutableArray<ImmutableArray<byte>> ConsistencyPath(long fromSize, long toSize)
    {
        if (fromSize < 1 || fromSize > toSize) throw new ArgumentOutOfRangeException(nameof(fromSize), fromSize, "A consistency proof runs from a size in 1..n");
        if (fromSize == toSize) return [];
        var path = ImmutableArray.CreateBuilder<ImmutableArray<byte>>();
        SubProof(0, toSize, fromSize, startFromComplete: true, path);
        return path.ToImmutable();
    }

    private ImmutableArray<byte> Hash(long start, long end)
    {
        var n = end - start;
        var level = MerkleNodes.LevelOf(n);
        if (level >= 0)
        {
            // Left alignment (the remarks above): a range of 2^level leaves starts at a multiple of 2^level. A range that does not is a bug of this recursion and never a node to look up.
            if ((start & (n - 1)) != 0) throw new InvalidOperationException($"The range [{start}, {end}) is a power of two and is not aligned.");
            return lookup(level, start >> level) ?? throw new MerkleNodeUnavailableException(level, start >> level);
        }

        var k = Split(n);
        var hash = MerkleTree.NodeHash(Hash(start, start + k).AsSpan(), Hash(start + k, end).AsSpan());
        Interlocked.Increment(ref _nodeHashes);
        return hash;
    }

    private static long Split(long n) => MerkleTree.SplitPoint(checked((int)n));

    private void Path(long start, long end, long m, ImmutableArray<ImmutableArray<byte>>.Builder path)
    {
        var n = end - start;
        if (n == 1) return;
        var k = Split(n);
        if (m < start + k)
        {
            Path(start, start + k, m, path);
            path.Add(Hash(start + k, end));
        }
        else
        {
            Path(start + k, end, m, path);
            path.Add(Hash(start, start + k));
        }
    }

    private void SubProof(long start, long end, long m, bool startFromComplete, ImmutableArray<ImmutableArray<byte>>.Builder path)
    {
        // m is the count of leaves of the first tree that lie in [start, end), counted from start.
        var n = end - start;
        if (m == n)
        {
            if (!startFromComplete) path.Add(Hash(start, end));
            return;
        }

        var k = Split(n);
        if (m <= k)
        {
            SubProof(start, start + k, m, startFromComplete, path);
            path.Add(Hash(start + k, end));
        }
        else
        {
            SubProof(start + k, end, m - k, startFromComplete: false, path);
            path.Add(Hash(start, start + k));
        }
    }
}
