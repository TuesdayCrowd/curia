using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Reads;

/// <summary>
/// What an Acta route asks of the stored nodes (errata G91, R6.73): the ranks whose rows it needs, the inclusion proofs (index, size), the consistency proofs (from, to) and the leaves it serves. Closed and pure; the route builds
/// it from the heads, the keys and the tree size of the plan's own snapshot, inside the reader's transaction. Every list is bounded by the caller (one item each on every route).
/// </summary>
public sealed record ActaAsk(
    ImmutableArray<long> RowRanks,
    ImmutableArray<(long Index, long Size)> Inclusions,
    ImmutableArray<(long From, long To)> Consistencies,
    ImmutableArray<long> Leaves)
{
    /// <summary>An ask for no node and no row: the heads and the keys are the whole read (<c>head</c>, <c>jwks</c>, and a request that names no leaf).</summary>
    public static ActaAsk None { get; } = new([], [], [], []);
}

/// <summary>What the nodes of one snapshot gave an Acta route, each assembled and checked (errata G91, R6.73): the tree size and the documents the ask named.</summary>
public sealed record ActaRouteResult(
    long TreeSize,
    ImmutableDictionary<(long Index, long Size), InclusionProof> Proofs,
    ImmutableDictionary<(long From, long To), ConsistencyProof> Consistencies,
    ImmutableDictionary<long, ImmutableArray<byte>> Leaves)
{
    /// <summary>A result that served nothing but the tree size.</summary>
    public static ActaRouteResult Of(long treeSize) => new(treeSize, ImmutableDictionary<(long, long), InclusionProof>.Empty, ImmutableDictionary<(long, long), ConsistencyProof>.Empty, ImmutableDictionary<long, ImmutableArray<byte>>.Empty);
}

/// <summary>
/// The heads and the three key lists an Acta route serves, read from the rows of a plan's <see cref="ReadClause.Heads"/> and <see cref="ReadClause.Keys"/> (errata G91, R6.73, R6.74). It is written for the routes and shares
/// no composition with <see cref="ActaLog"/>'s fold, which is their oracle: it uses the same row readers (so the same error, for the first failing row of these kinds in log order) and <see cref="PublishedKeys"/>'s one
/// decision of which entry holds a position, and composes the lists itself. A row of any other kind is not read.
/// </summary>
public sealed class ActaRouteFacts
{
    private ActaRouteFacts(ImmutableArray<SignedHead> heads, ImmutableArray<LogKey> keys, ImmutableArray<DeclarationKey> declarationKeys, ImmutableArray<OperatorKey> operatorKeys)
    {
        Heads = heads;
        Keys = keys;
        DeclarationKeys = declarationKeys;
        OperatorKeys = operatorKeys;
    }

    /// <summary>Every signed head, in log order.</summary>
    public ImmutableArray<SignedHead> Heads { get; }

    /// <summary>The latest head by shape, or null.</summary>
    public SignedHead? LatestHead => Heads.IsEmpty ? null : Heads[^1];

    /// <summary>Every <c>log.key</c> entry that reads as <c>{ kid, jwk, valid_from }</c> and is not of an operator key's class (a repeated <c>kid</c> included), in log order.</summary>
    public ImmutableArray<LogKey> Keys { get; }

    /// <summary>The same for <c>log.declaration-key</c>.</summary>
    public ImmutableArray<DeclarationKey> DeclarationKeys { get; }

    /// <summary>The operator keys that hold a position, as <see cref="PublishedKeys"/> decides.</summary>
    public ImmutableArray<OperatorKey> OperatorKeys { get; }

    /// <summary>
    /// The facts of <paramref name="rows"/> (ascending by <c>seq</c>, each with its log index), or the error the whole-log fold gives for the first head or key row that does not read.
    /// </summary>
    public static Result<ActaRouteFacts> Read(IReadOnlyList<PositionedEvent> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var heads = ImmutableArray.CreateBuilder<SignedHead>();
        var keys = ImmutableArray.CreateBuilder<LogKey>();
        var declarations = ImmutableArray.CreateBuilder<DeclarationKey>();
        var keyRows = new List<PositionedEvent>();
        foreach (var row in rows.OrderBy(r => r.LogIndex))
        {
            var payload = row.Event.Event.Payload;
            switch (row.Event.Event.Type.Value)
            {
                case LogEntries.HeadType:
                    if (!ActaLog.ReadHead(row.LogIndex, payload).TryGetValue(out var head, out var headError)) return Result<ActaRouteFacts>.Fail(headError!);
                    heads.Add(head!);
                    break;
                case LogEntries.KeyType:
                    if (!ActaLog.ReadKey(row.LogIndex, payload).TryGetValue(out var key, out var keyError)) return Result<ActaRouteFacts>.Fail(keyError!);
                    keys.Add(key!);
                    keyRows.Add(row);
                    break;
                case LogEntries.DeclarationKeyType:
                    if (!ActaLog.ReadDeclarationKey(row.LogIndex, payload).TryGetValue(out var declaration, out var declarationError)) return Result<ActaRouteFacts>.Fail(declarationError!);
                    declarations.Add(declaration!);
                    keyRows.Add(row);
                    break;
                case LogEntries.OperatorKeyType:
                    if (!ActaLog.ReadOperatorKey(row.LogIndex, payload).IsOk) return Result<ActaRouteFacts>.Fail(ActaErrors.MalformedOperatorKey(row.LogIndex));
                    keyRows.Add(row);
                    break;
                default:
                    break;
            }
        }

        var decided = PublishedKeys.Decide(keyRows);
        var operatorClass = new HashSet<long>(decided.Where(d => d.Standing == PublishedKeys.Standing.OperatorKeyClass).Select(d => d.Index));
        var declarationClass = new HashSet<long>(decided.Where(d => d.Standing == PublishedKeys.Standing.DeclarationKeyClass).Select(d => d.Index));
        var operators = PublishedKeys.From(decided).OperatorKeys;
        return Result<ActaRouteFacts>.Ok(new ActaRouteFacts(
            heads.ToImmutable(),
            [.. keys.Where(k => !operatorClass.Contains(k.LogIndex) && !declarationClass.Contains(k.LogIndex))],
            [.. declarations.Where(k => !operatorClass.Contains(k.LogIndex))],
            operators));
    }

    /// <summary>The size a proof of <paramref name="index"/> is against: the one named, else the latest head's when it covers the leaf, else the tree's (R6.48).</summary>
    public long ProofSize(long index, long? requested, long treeSize) =>
        requested ?? (LatestHead is { } head && index < head.TreeSize ? head.TreeSize : treeSize);

    /// <summary>Whether (<paramref name="index"/>, <paramref name="size"/>) is a leaf of a tree this log has.</summary>
    public static bool ValidProof(long index, long size, long treeSize) => size >= 1 && size <= treeSize && index >= 0 && index < size;

    /// <summary>Whether (<paramref name="from"/>, <paramref name="to"/>) is a pair of sizes this log has.</summary>
    public static bool ValidConsistency(long from, long to, long treeSize) => from >= 1 && from <= to && to <= treeSize;
}

/// <summary>The plans of the Acta's own routes (errata G91, R6.73): the heads, the three published-key types, and what each route asks of the nodes.</summary>
public static class ActaRoutePlans
{
    private static ReadPlan Base() => ReadPlan.Of(ReadClause.Heads(), ReadClause.Keys());

    /// <summary><c>GET /v1/log/head</c>: the heads, the keys and the tree size; no node and no row.</summary>
    public static ReadPlan Head() => Base().WithActaRoute((_, _) => ActaAsk.None);

    /// <summary><c>GET /v1/log/jwks</c>: the heads and keys (the heads decide failure parity, R6.74); no node and no row.</summary>
    public static ReadPlan Jwks() => Base().WithActaRoute((_, _) => ActaAsk.None);

    /// <summary><c>GET /v1/log/proof/{index}</c>: the one proof <c>ProofFor</c> would make, its leaf's row and the nodes it names.</summary>
    public static ReadPlan Proof(long index, long? requestedSize) => Base().WithActaRoute((rows, treeSize) =>
    {
        if (!ActaRouteFacts.Read(rows).TryGetValue(out var facts, out _)) return ActaAsk.None;
        var size = facts!.ProofSize(index, requestedSize, treeSize);
        return ActaRouteFacts.ValidProof(index, size, treeSize) ? new ActaAsk([index], [(index, size)], [], []) : ActaAsk.None;
    });

    /// <summary><c>GET /v1/log/consistency</c>: the one consistency proof and the nodes of its two roots; no row.</summary>
    public static ReadPlan Consistency(long from, long? to) => Base().WithActaRoute((_, treeSize) =>
    {
        var toSize = to ?? treeSize;
        return ActaRouteFacts.ValidConsistency(from, toSize, treeSize) ? new ActaAsk([], [], [(from, toSize)], []) : ActaAsk.None;
    });

    /// <summary><c>GET /v1/log/entries/{index}</c>: the one row of that rank and its level-0 node.</summary>
    public static ReadPlan Entry(long index) => Base().WithActaRoute((_, treeSize) =>
        index >= 0 && index < treeSize ? new ActaAsk([index], [], [], [index]) : ActaAsk.None);
}
