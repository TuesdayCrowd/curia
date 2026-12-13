using System.Collections.Immutable;
using Curia.Canon.Acta;

namespace Curia.Application.Projections;

/// <summary>
/// The frontier of an Acta tree: a stack of perfect subtrees (RFC 9162 section 2.1.1), folded from the right to a root at any size. One definition, used by
/// <see cref="LogHeadAgreement"/> and by the restore assembly (errata G122), so the fold a head is checked with and the fold a repaired segment is proven with are not two spellings.
/// A subtree pushed by <see cref="PushSubtree"/> must be aligned (its size a power of two and its start a multiple of it), which every caller guarantees by construction.
/// </summary>
public sealed class Frontier
{
    private readonly List<(long Count, ImmutableArray<byte> Hash)> _stack;

    public Frontier() => _stack = [];

    private Frontier(List<(long Count, ImmutableArray<byte> Hash)> stack) => _stack = stack;

    /// <summary>How many leaves the stack holds.</summary>
    public long Size => _stack.Sum(s => s.Count);

    public Frontier Clone() => new([.. _stack]);

    /// <summary>Adds one leaf.</summary>
    public void Push(ImmutableArray<byte> leaf) => PushSubtree(1, leaf);

    /// <summary>Adds a perfect subtree of <paramref name="count"/> leaves whose root is <paramref name="hash"/>.</summary>
    public void PushSubtree(long count, ImmutableArray<byte> hash)
    {
        _stack.Add((count, hash));
        while (_stack.Count >= 2 && _stack[^1].Count == _stack[^2].Count)
        {
            var right = _stack[^1];
            var left = _stack[^2];
            _stack.RemoveRange(_stack.Count - 2, 2);
            _stack.Add((left.Count * 2, MerkleTree.NodeHash(left.Hash.AsSpan(), right.Hash.AsSpan())));
        }
    }

    /// <summary>The tree head over the leaves pushed so far.</summary>
    public ImmutableArray<byte> Root()
    {
        if (_stack.Count == 0) return MerkleTree.EmptyRoot();
        var accumulated = _stack[^1].Hash;
        for (var i = _stack.Count - 2; i >= 0; i--) accumulated = MerkleTree.NodeHash(_stack[i].Hash.AsSpan(), accumulated.AsSpan());
        return accumulated;
    }
}
