using System.Collections.Immutable;
using Curia.Application.Projections;
using Curia.Canon.Acta;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.Application.Reads;

/// <summary>
/// What a plan's reader did to answer the Acta of a page (errata G89, R6.71), counted by the reader itself and never by a clock: the statements it made and whether it had to fall back to the leaves. An equivalence
/// probe asserts these (<c>NodeStatements &gt; 0</c>, <c>LeafPasses == 0</c>, <c>NodesFellBack == 0</c>) because a build that never reads a node would pass every equivalence probe through its fall-back (the vacuity trap of this stage).
/// </summary>
public sealed class ActaReadReport
{
    /// <summary>Statements that looked up the log index of chosen rows in <c>acta_nodes</c> (the stored positions).</summary>
    public int PositionStatements { get; init; }

    /// <summary>How many <c>seq</c> values the position statements named in all: each chosen row once, and the log's last row once (a row is looked up once per request).</summary>
    public int PositionKeys { get; init; }

    /// <summary>How many rows of the slice were given their log index (a row is looked up once per request, so <see cref="PositionKeys"/> is this, or this and the log's last row).</summary>
    public int RowsRanked { get; init; }

    /// <summary>Statements that read perfect nodes: at most one per read.</summary>
    public int NodeStatements { get; init; }

    /// <summary>Passes over <c>events_seq_leaf_hash</c> (the leaf pass of before G89): one when the read fell back or the table does not cover the log.</summary>
    public int LeafPasses { get; init; }

    /// <summary>1 when the read fell back to the leaves, else 0.</summary>
    public int NodesFellBack { get; init; }

    /// <summary>Why it fell back: <c>not-covered</c>, <c>position-missing</c>, <c>node-missing</c>, <c>check-failed:&lt;which&gt;</c>; null when it did not.</summary>
    public string? FallbackReason { get; init; }

    /// <summary>How many node keys the one node statement named.</summary>
    public int KeysRead { get; init; }

    /// <summary>How many proofs the page was given.</summary>
    public int ProofsServed { get; init; }

    /// <summary>The leaves hashed from a row because the column held none (a row from before db/0007).</summary>
    public int LeavesRecomputed { get; init; }

    /// <summary>The report of a read that was made for no Acta (the plan did not ask).</summary>
    public static ActaReadReport None { get; } = new();
}

/// <summary>The proofs a page serves, assembled and checked from stored nodes in the plan's own snapshot (errata G89, R6.71): the tree size and one <see cref="InclusionProof"/> for each (index, size) the page was asked for.</summary>
public sealed record ActaProofs(long TreeSize, ImmutableDictionary<(long Index, long Size), InclusionProof> Proofs);

/// <summary>The outcome of <see cref="ActaNodeRequest.Assemble"/>: the proofs, or the reason the nodes could not be served. <see cref="Route"/> is what an Acta route's ask (<see cref="ActaNodeRequest.ForAsk"/>) was given.</summary>
public sealed record ActaAssembly(ActaProofs? Proofs, string? FailedBecause, int LeavesRecomputed, ActaRouteResult? Route = null);

/// <summary>A node as one statement returned it: the hash, and for a leaf (level 0) the row's <c>seq</c> and the column <c>events.leaf_hash</c> read beside it.</summary>
public readonly record struct StoredNode(ImmutableArray<byte> Hash, long? Seq, ImmutableArray<byte>? ColumnLeaf);

/// <summary>
/// The pure half of reading the Acta from nodes (errata G89, R6.71): which proofs a page needs, which keys they name, and the assembly and checks of what the store returned. Infrastructure does the statements and
/// calls this; <see cref="WholeLogPlanReader"/> does not (it answers from the oracle). Nothing here touches I/O or holds state past a call.
/// </summary>
public sealed class ActaNodeRequest
{
    private readonly ImmutableDictionary<long, AppendedEvent> _rowByIndex;

    private readonly ImmutableArray<(long From, long To)> _consistencies;
    private readonly ImmutableArray<long> _leaves;
    private readonly bool _route;

    private ActaNodeRequest(long treeSize, ImmutableArray<SignedHead> heads, ImmutableArray<(long Index, long Size)> pairs, ImmutableDictionary<long, AppendedEvent> rowByIndex, IReadOnlyList<(int Level, long Index)> keys,
        ImmutableArray<(long From, long To)> consistencies = default, ImmutableArray<long> leaves = default, bool route = false)
    {
        _consistencies = consistencies.IsDefault ? [] : consistencies;
        _leaves = leaves.IsDefault ? [] : leaves;
        _route = route;
        TreeSize = treeSize;
        Heads = heads;
        Pairs = pairs;
        _rowByIndex = rowByIndex;
        Keys = keys;
    }

    public long TreeSize { get; }

    public ImmutableArray<SignedHead> Heads { get; }

    /// <summary>The (index, size) of each proof the page serves, sorted: the size is the latest head's when it covers the leaf, else the tree's (<c>ActaEndpoints.ProofFor</c>, R6.48).</summary>
    public ImmutableArray<(long Index, long Size)> Pairs { get; }

    /// <summary>The perfect nodes the proofs name, sorted by level then index: the dry run of the recursion that will assemble them.</summary>
    public IReadOnlyList<(int Level, long Index)> Keys { get; }

    /// <summary>
    /// The request for the rows of <paramref name="rows"/> (each with its log index) over a tree of <paramref name="treeSize"/> leaves, to prove the posts <paramref name="renderedEventIds"/>. Null when a <c>log.head</c> row cannot be read
    /// (the whole-log fold would fail and the page carries no proof, as it did): the page then asks for none.
    /// </summary>
    public static ActaNodeRequest? For(IReadOnlyList<PositionedEvent> rows, long treeSize, IReadOnlyList<string> renderedEventIds)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(renderedEventIds);

        var heads = ImmutableArray.CreateBuilder<SignedHead>();
        var indexById = new Dictionary<string, long>(StringComparer.Ordinal);
        var rowByIndex = ImmutableDictionary.CreateBuilder<long, AppendedEvent>();
        foreach (var row in rows)
        {
            indexById[row.Event.Event.Id.Value] = row.LogIndex;
            rowByIndex[row.LogIndex] = row.Event;
            if (row.Event.Event.Type.Value == LogEntries.HeadType)
            {
                if (!ActaLog.ReadHead(row.LogIndex, row.Event.Event.Payload).TryGetValue(out var head, out _)) return null;
                heads.Add(head!);
            }
        }

        var latest = heads.Count == 0 ? null : heads[^1];
        var pairs = new SortedSet<(long Index, long Size)>();
        foreach (var id in renderedEventIds)
        {
            if (!indexById.TryGetValue(id, out var index)) continue;
            var size = latest is not null && index < latest.TreeSize ? latest.TreeSize : treeSize;
            if (size < 1 || size > treeSize || index < 0 || index >= size) continue;
            pairs.Add((index, size));
        }

        var ordered = pairs.ToImmutableArray();
        var keys = MerkleNodeTree.KeysOf(tree =>
        {
            foreach (var (index, size) in ordered)
            {
                _ = tree.Leaf(index);
                _ = tree.InclusionPath(size, index);
                _ = tree.Root(size);
            }
        });

        return new ActaNodeRequest(treeSize, heads.ToImmutable(), ordered, rowByIndex.ToImmutable(), keys);
    }

    /// <summary>
    /// The request for what an Acta route asked (errata G91, R6.73): <paramref name="rows"/> are the heads, the keys and the rows of the ranks asked, each with its log index. The ask is filtered to what this log has (a pair
    /// that is no leaf of a tree this log has names no key). Null when a <c>log.head</c> row cannot be read: the route fails with the fold's own error before it serves a node. An Acta route's assembly also recomputes each
    /// leaf it serves from the row (check (e)) and verifies each consistency proof (check (f)); a page's does neither.
    /// </summary>
    public static ActaNodeRequest? ForAsk(IReadOnlyList<PositionedEvent> rows, long treeSize, ActaAsk ask)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(ask);

        var heads = ImmutableArray.CreateBuilder<SignedHead>();
        var rowByIndex = ImmutableDictionary.CreateBuilder<long, AppendedEvent>();
        foreach (var row in rows)
        {
            rowByIndex[row.LogIndex] = row.Event;
            if (row.Event.Event.Type.Value == LogEntries.HeadType)
            {
                if (!ActaLog.ReadHead(row.LogIndex, row.Event.Event.Payload).TryGetValue(out var head, out _)) return null;
                heads.Add(head!);
            }
        }

        var pairs = ask.Inclusions.Where(p => p.Size >= 1 && p.Size <= treeSize && p.Index >= 0 && p.Index < p.Size).Distinct().Order().ToImmutableArray();
        var consistencies = ask.Consistencies.Where(c => c.From >= 1 && c.From <= c.To && c.To <= treeSize).Distinct().Order().ToImmutableArray();
        var leaves = ask.Leaves.Where(i => i >= 0 && i < treeSize).Distinct().Order().ToImmutableArray();
        var keys = MerkleNodeTree.KeysOf(tree =>
        {
            foreach (var (index, size) in pairs)
            {
                _ = tree.Leaf(index);
                _ = tree.InclusionPath(size, index);
                _ = tree.Root(size);
            }

            foreach (var (from, to) in consistencies)
            {
                _ = tree.Root(from);
                _ = tree.Root(to);
                _ = tree.ConsistencyPath(from, to);
            }

            foreach (var index in leaves) _ = tree.Leaf(index);
        });

        return new ActaNodeRequest(treeSize, heads.ToImmutable(), pairs, rowByIndex.ToImmutable(), keys, consistencies, leaves, route: true);
    }

    /// <summary>
    /// Assembles each proof from <paramref name="fetched"/> and checks it (R6.71): the level-0 node is the row's (its <c>seq</c>, and its leaf equals the column read beside it, or the row's own hash where the column is absent); the
    /// path verifies against the root computed from the same nodes; and where a signed head has the proof's size, the root is the head's. A key the statement did not return, or any failed check, is a reason and no proofs: the caller
    /// serves the leaves (the fall-back). A node is never guessed.
    /// </summary>
    public ActaAssembly Assemble(IReadOnlyDictionary<(int Level, long Index), StoredNode> fetched)
    {
        ArgumentNullException.ThrowIfNull(fetched);

        var recomputed = 0;
        MerkleNodeTree tree = new((level, index) => fetched.TryGetValue((level, index), out var node) ? node.Hash : null);
        var proofs = ImmutableDictionary.CreateBuilder<(long, long), InclusionProof>();
        var served = ImmutableDictionary.CreateBuilder<(long, long), ConsistencyProof>();
        var servedLeaves = ImmutableDictionary.CreateBuilder<long, ImmutableArray<byte>>();
        var checkedLeaves = new HashSet<long>();

        // The leaf checks (d), (c) and, for an Acta route, (e): the node of this rank is this row's, equals the column read beside it (or the row's own hash where there is none), and equals the leaf the served row hashes to.
        string? CheckLeaf(long index)
        {
            if (!checkedLeaves.Add(index)) return null;
            if (!_rowByIndex.TryGetValue(index, out var row)) return "position-missing";
            if (!fetched.TryGetValue((0, index), out var leafNode)) return "node-missing";

            // (d) the node of this rank is this row's: the rank-to-row map says so.
            if (leafNode.Seq != row.Seq.Value) return "check-failed:position";

            // (c) the leaf equals the column of the row read beside it; a row with none (before db/0007) is hashed from itself, and counted.
            ImmutableArray<byte>? hashed = null;
            ImmutableArray<byte> expected;
            if (leafNode.ColumnLeaf is { } column) expected = column;
            else
            {
                if (!LogLeaf.Hash(row).TryGetValue(out var h, out _)) return "check-failed:leaf-unhashable";
                hashed = h;
                expected = h;
                recomputed++;
            }

            if (!expected.AsSpan().SequenceEqual(leafNode.Hash.AsSpan())) return "check-failed:leaf";

            // (e) an Acta route serves the row and its leaf together and the row costs nothing to hash: the leaf is recomputed from the row served, whatever the column says.
            if (_route)
            {
                if (hashed is null)
                {
                    if (!LogLeaf.Hash(row).TryGetValue(out var again, out _)) return "check-failed:leaf-unhashable";
                    hashed = again;
                }

                if (!hashed.Value.AsSpan().SequenceEqual(leafNode.Hash.AsSpan())) return "check-failed:leaf-recomputed";
            }

            return null;
        }

        try
        {
            foreach (var (index, size) in Pairs)
            {
                if (CheckLeaf(index) is { } leafFailure) return new ActaAssembly(null, leafFailure, recomputed);

                var path = tree.InclusionPath(size, index);
                var root = tree.Root(size);
                var leaf = tree.Leaf(index);

                // (a) the proof is verified before it is served.
                if (!MerkleTree.VerifyInclusion(leaf.AsSpan(), index, size, path, root.AsSpan())) return new ActaAssembly(null, "check-failed:proof", recomputed);

                // (b) where a signed head has this size, the root the nodes give is the head's.
                foreach (var head in Heads)
                    if (head.TreeSize == size && !head.Root.AsSpan().SequenceEqual(root.AsSpan())) return new ActaAssembly(null, "check-failed:head-root", recomputed);

                proofs[(index, size)] = new InclusionProof(index, size, leaf, path, root);
            }

            foreach (var (from, to) in _consistencies)
            {
                var fromRoot = tree.Root(from);
                var toRoot = tree.Root(to);
                var path = tree.ConsistencyPath(from, to);

                // (f) the consistency proof is verified before it is served, and each root is a signed head's where a head has that size.
                if (!MerkleTree.VerifyConsistency(from, to, fromRoot.AsSpan(), toRoot.AsSpan(), path)) return new ActaAssembly(null, "check-failed:consistency", recomputed);
                foreach (var head in Heads)
                {
                    if (head.TreeSize == from && !head.Root.AsSpan().SequenceEqual(fromRoot.AsSpan())) return new ActaAssembly(null, "check-failed:head-root", recomputed);
                    if (head.TreeSize == to && !head.Root.AsSpan().SequenceEqual(toRoot.AsSpan())) return new ActaAssembly(null, "check-failed:head-root", recomputed);
                }

                served[(from, to)] = new ConsistencyProof(from, to, fromRoot, toRoot, path);
            }

            foreach (var index in _leaves)
            {
                if (CheckLeaf(index) is { } leafFailure) return new ActaAssembly(null, leafFailure, recomputed);
                servedLeaves[index] = tree.Leaf(index);
            }
        }
        catch (MerkleNodeUnavailableException)
        {
            return new ActaAssembly(null, "node-missing", recomputed);
        }

        if (_route)
            return new ActaAssembly(null, null, recomputed, new ActaRouteResult(TreeSize, proofs.ToImmutable(), served.ToImmutable(), servedLeaves.ToImmutable()));

        return new ActaAssembly(new ActaProofs(TreeSize, proofs.ToImmutable()), null, recomputed);
    }
}
