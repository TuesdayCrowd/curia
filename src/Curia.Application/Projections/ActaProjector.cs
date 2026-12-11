using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Canon.Acta;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Projections;

/// <summary>A signed tree head as the log holds it (R6.49), with where in the log it sits.</summary>
/// <param name="LogIndex">The head event's own leaf index. Every head is itself an entry, so a later head commits to every earlier one.</param>
/// <param name="TreeSize">How many leaves the head covers; its own leaf is <see cref="LogIndex"/> = <see cref="TreeSize"/> or later.</param>
/// <param name="Root">The root over the first <see cref="TreeSize"/> leaves, as the signer stated it.</param>
/// <param name="Timestamp">The signer's clock, as it was signed -- carried as the string it was signed as.</param>
/// <param name="Kid">The log key's identifier.</param>
/// <param name="Signature">The detached JWS over <see cref="Document"/>'s canonical form.</param>
/// <param name="Document">The signed object exactly as stored, so a verifier canonicalizes what was signed and not a re-rendering.</param>
public sealed record SignedHead(
    long LogIndex,
    long TreeSize,
    ImmutableArray<byte> Root,
    string Timestamp,
    string Kid,
    string Signature,
    JsonValue.Object Document);

/// <summary>
/// What a response that serves a post asks of the Acta (R6.18): the leaf index of an event, the tree size, the signed heads, and an inclusion proof. The whole-log <see cref="ActaLog"/> is one
/// and the page's (<c>PageActa</c>, built from the leaves of a read plan: errata G87, fifth part) is the other, so a route says what it needs and not which fold made it.
/// </summary>
public interface IActaView
{
    /// <summary>The leaf count of the tree (the log's length).</summary>
    long TreeSize { get; }

    /// <summary>Every signed head in the log, in log order.</summary>
    ImmutableArray<SignedHead> Heads { get; }

    /// <summary>The latest signed head, or null before the operator has signed one.</summary>
    SignedHead? LatestHead { get; }

    /// <summary>The leaf index of the event with this event id, or null when the view holds none.</summary>
    long? IndexOf(string eventId);

    /// <summary>The audit path for leaf <paramref name="index"/> in the tree of the first <paramref name="treeSize"/> leaves; null when it is no leaf of that tree.</summary>
    InclusionProof? Inclusion(long index, long treeSize);
}

/// <summary>A log signing key as published to the log (R6.50). Never retired here: R12.16's history is append-only.</summary>
public sealed record LogKey(long LogIndex, string Kid, JsonValue.Object Jwk, string ValidFrom);

/// <summary>
/// A declaration key as published to the log (errata G67, R6.62): the key that signs compromise declarations and never a head.
/// </summary>
public sealed record DeclarationKey(long LogIndex, string Kid, JsonValue.Object Jwk, string ValidFrom);

/// <summary>
/// An operator key as published to the log (errata G70, R6.66): the key that signs the operator's out-of-band acts and never a head or a declaration. Every entry that holds a position is listed;
/// "the" operator key is the first, and deciding that is the fold's.
/// </summary>
public sealed record OperatorKey(long LogIndex, string Kid, JsonValue.Object Jwk, string ValidFrom);

/// <summary>An audit path and everything a verifier needs to check it (R6.48).</summary>
public sealed record InclusionProof(
    long LogIndex,
    long TreeSize,
    ImmutableArray<byte> LeafHash,
    ImmutableArray<ImmutableArray<byte>> AuditPath,
    ImmutableArray<byte> Root);

/// <summary>A consistency proof between two sizes and the two roots it connects (R6.23).</summary>
public sealed record ConsistencyProof(
    long FromSize,
    long ToSize,
    ImmutableArray<byte> FromRoot,
    ImmutableArray<byte> ToRoot,
    ImmutableArray<ImmutableArray<byte>> Path);

/// <summary>
/// The Acta (<see cref="ActaLog"/>): the whole event log as a Merkle tree, folded per request like every other projection.
///
/// <para><b>Stored leaves (R6.69).</b> <see cref="Fold"/> takes each leaf hash from the row's <c>leaf_hash</c> when it has one, so the per-request cost is the read of 32 bytes and N interior-node
/// hashes, and not the canonicalization and hashing of every post's bytes; a row without one is hashed and counted (<see cref="LeavesRecomputed"/>). <see cref="FoldRecomputed"/> hashes every
/// leaf and is what the operator signs from. The two roots agree on an honest log, and <see cref="StoredLeafAudit"/> says where they do not.</para>
///
/// <para><b>Cost, stated (Stage 4's success criterion).</b> Append costs nothing here -- there is
/// no separate log to write, because the event append <i>is</i> the log append (R6.46) -- and so
/// it does not grow with log length. What grows is this fold: O(n) hashes per request that needs
/// the tree, on top of the O(n) read every projection already performs. The bound is the same one
/// every read path has: the whole log fits one read
/// (<see cref="Ports.EventReaderExtensions.ReadAllAsync"/>). When it no longer does, the fix is not a larger page -- a tree over a truncated leaf list yields
/// wrong roots with no error. Each proof is O(log n) after the first, because this log owns one
/// <see cref="MerkleSubtreeCache"/> for its own leaves (register item 403) and a request drops it with the log.</para>
///
/// <para><b>Order is commit order.</b> Leaf <i>i</i> is the <i>i</i>th event in ascending
/// <c>seq</c>, and R6.47 makes the store serialize appends so that order is also the order in
/// which events became visible; otherwise a tree folded during a race could change under a head
/// that had already been signed.</para>
/// </summary>
public sealed class ActaLog : IActaView
{
    private ActaLog(
        IReadOnlyList<AppendedEvent> events,
        ImmutableArray<ImmutableArray<byte>> leaves,
        ImmutableArray<SignedHead> heads,
        ImmutableArray<LogKey> keys,
        ImmutableArray<DeclarationKey> declarationKeys,
        ImmutableArray<OperatorKey> operatorKeys,
        ImmutableDictionary<string, long> indexByEventId,
        int leavesRecomputed)
    {
        LeavesRecomputed = leavesRecomputed;
        Events = events;
        Leaves = leaves;
        Heads = heads;
        Keys = keys;
        DeclarationKeys = declarationKeys;
        OperatorKeys = operatorKeys;
        IndexByEventId = indexByEventId;
        _subtrees = new MerkleSubtreeCache(leaves);
        Root = _subtrees.Root(leaves.Length);
    }

    // Register item 403: the subtree hashes of this log's leaves, made once and dropped with the log (one request's fold); never static.
    private readonly MerkleSubtreeCache _subtrees;

    /// <summary>
    /// R6.69: how many of this fold's leaves were hashed from their rows and not read from the column: every leaf of <see cref="FoldRecomputed"/>, and under <see cref="Fold"/> the rows that carry
    /// no stored leaf (a row from before db/0007) or one that is not the wire form. Zero is the cost the stored leaf buys; a positive count under <see cref="Fold"/> is the backfill's work to do.
    /// </summary>
    public int LeavesRecomputed { get; }

    /// <summary>Node hashes this log's cache has computed so far: the cost the complexity probes read.</summary>
    internal int SubtreeHashesComputed => _subtrees.NodeHashes;

    public IReadOnlyList<AppendedEvent> Events { get; }

    /// <summary>Leaf hashes in leaf order; index <i>i</i> is R6.47's <c>log_index</c> <i>i</i>.</summary>
    public ImmutableArray<ImmutableArray<byte>> Leaves { get; }

    public long TreeSize => Leaves.Length;

    /// <summary>The root over every leaf -- the head a signer would sign now.</summary>
    public ImmutableArray<byte> Root { get; }

    /// <summary>Every signed head in the log, in log order.</summary>
    public ImmutableArray<SignedHead> Heads { get; }

    /// <summary>The latest signed head, or <see langword="null"/> before the operator has signed one.</summary>
    public SignedHead? LatestHead => Heads.IsEmpty ? null : Heads[^1];

    /// <summary>Every log key ever published, in log order (R12.16: the full history, forever).</summary>
    public ImmutableArray<LogKey> Keys { get; }

    /// <summary>Every declaration key published to the log, in log order (errata G67, R6.62). A reader holds a declaration to the first.</summary>
    public ImmutableArray<DeclarationKey> DeclarationKeys { get; }

    /// <summary>
    /// Every operator key published to the log that holds a position, in log order (errata G70, R6.66): <see cref="PublishedKeys.OfLog"/>'s own list, so that what the Forum serves and what a
    /// verifier reads are one decision (Amendment 2 ruling 40). <see cref="Keys"/> and <see cref="DeclarationKeys"/> leave out an entry of an operator key's class.
    /// </summary>
    public ImmutableArray<OperatorKey> OperatorKeys { get; }

    /// <summary>
    /// The latest head for which <paramref name="signedByTheSigner"/> holds, or <see langword="null"/> when none does (errata G67, R6.63; Amendment 3 ruling 34). <see cref="LatestHead"/>
    /// is the latest by shape, which a holder of the Forum's database credential can write; the signer's growth test and its stop start from the latest head it can verify as its own
    /// (the <b>anchor</b>) and read no other, so the caller names how a head is verified and this fold does not decide it.
    /// </summary>
    public SignedHead? LatestHeadWhere(Func<SignedHead, bool> signedByTheSigner)
    {
        ArgumentNullException.ThrowIfNull(signedByTheSigner);

        for (var i = Heads.Length - 1; i >= 0; i--)
            if (signedByTheSigner(Heads[i]))
                return Heads[i];

        return null;
    }

    /// <summary>
    /// Errata G67, R6.63: whether an entry other than <c>log.head</c> and <c>log.key</c> follows <paramref name="anchor"/> (any entry, with none). The test is over the log's own
    /// order and measured from the anchor's signed <c>tree_size</c>, never from its log index: a head covers the first <c>tree_size</c> leaves and is itself appended at an index no
    /// lower than that, so the entries it did not cover are those at an index at or past its <c>tree_size</c>, including any between the two numbers. An empty log is not grown.
    /// A head is a leaf, so a signer that counted its own output would find every log grown (register trap 232).
    /// </summary>
    public bool GrownPast(SignedHead? anchor)
    {
        for (var i = anchor?.TreeSize ?? 0; i < Events.Count; i++)
        {
            var type = Events[(int)i].Event.Type.Value;
            if (!string.Equals(type, LogEntries.HeadType, StringComparison.Ordinal)
                && !string.Equals(type, LogEntries.KeyType, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The lifecycle rows <paramref name="anchor"/> does not cover, by the one predicate (<see cref="LifecycleRows"/>), at or past its signed <c>tree_size</c> or all of them with no
    /// anchor: what the signer's stop looks at (Amendment 3 ruling 34).
    /// </summary>
    public ImmutableArray<LifecycleRow> LifecycleRowsPast(SignedHead? anchor)
    {
        var from = anchor?.TreeSize ?? 0;
        return [.. LifecycleRows.Find(Events).Where(r => r.LogIndex >= from)];
    }

    /// <summary>The leaf index of the event with a given <c>event_id</c>, for R6.18's per-item <c>log_index</c>.</summary>
    public ImmutableDictionary<string, long> IndexByEventId { get; }

    public long? IndexOf(string eventId) => IndexByEventId.TryGetValue(eventId, out var i) ? i : null;

    /// <summary>The root over the first <paramref name="treeSize"/> leaves.</summary>
    public ImmutableArray<byte> RootAt(long treeSize) =>
        treeSize == TreeSize ? Root : MerkleTree.Root(Leaves[..checked((int)treeSize)]);

    /// <summary>
    /// The audit path for leaf <paramref name="index"/> in the tree of the first
    /// <paramref name="treeSize"/> leaves. <see langword="null"/> when the index is not a leaf of
    /// that tree or the size exceeds the log.
    /// </summary>
    public InclusionProof? Inclusion(long index, long treeSize)
    {
        if (treeSize < 1 || treeSize > TreeSize || index < 0 || index >= treeSize)
            return null;

        return new InclusionProof(
            index,
            treeSize,
            Leaves[checked((int)index)],
            _subtrees.InclusionPath(checked((int)treeSize), checked((int)index)),
            _subtrees.Root(checked((int)treeSize)));
    }

    /// <summary>
    /// The consistency proof from the first <paramref name="fromSize"/> leaves to the first
    /// <paramref name="toSize"/>. <see langword="null"/> unless <c>1 ≤ from ≤ to ≤ tree size</c>.
    /// </summary>
    public ConsistencyProof? Consistency(long fromSize, long toSize)
    {
        if (fromSize < 1 || fromSize > toSize || toSize > TreeSize)
            return null;

        var to = Leaves[..checked((int)toSize)];
        return new ConsistencyProof(
            fromSize,
            toSize,
            MerkleTree.Root(to[..checked((int)fromSize)]),
            MerkleTree.Root(to),
            MerkleTree.ConsistencyPath(to, checked((int)fromSize)));
    }

    /// <summary>
    /// Folds the log. Fails, rather than skipping, on an entry whose leaf cannot be computed or a
    /// head or key entry the operator tool wrote malformed: an Acta with a hole in it would serve
    /// proofs that verify against a tree nobody else can rebuild.
    /// </summary>
    public static Result<ActaLog> Fold(IReadOnlyList<AppendedEvent> log) => FoldWith(log, trustStoredLeaves: true);

    /// <summary>
    /// <see cref="Fold"/> with every leaf hashed from its row and the stored leaf ignored (R6.69). This is the oracle: the operator's signer builds the root it signs from it, and
    /// <see cref="StoredLeafAudit"/> compares the column with it. A fold that took the column and called itself the check would be the column checking itself.
    /// </summary>
    public static Result<ActaLog> FoldRecomputed(IReadOnlyList<AppendedEvent> log) => FoldWith(log, trustStoredLeaves: false);

    private static Result<ActaLog> FoldWith(IReadOnlyList<AppendedEvent> log, bool trustStoredLeaves)
    {
        ArgumentNullException.ThrowIfNull(log);
        var recomputed = 0;

        var leaves = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(log.Count);
        var heads = ImmutableArray.CreateBuilder<SignedHead>();
        var keys = ImmutableArray.CreateBuilder<LogKey>();
        var declarationKeys = ImmutableArray.CreateBuilder<DeclarationKey>();
        var index = ImmutableDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);

        for (var i = 0; i < log.Count; i++)
        {
            var appended = log[i];
            if (trustStoredLeaves && LogEntries.Unprefixed(appended.StoredLeafHash) is { } stored)
            {
                leaves.Add(stored);
            }
            else
            {
                if (!LogLeaf.Hash(appended).TryGetValue(out var leaf, out var leafError))
                    return Result<ActaLog>.Fail(ActaErrors.LeafUncomputable(i, leafError!));

                leaves.Add(leaf);
                recomputed++;
            }

            index[appended.Event.Id.Value] = i;

            switch (appended.Event.Type.Value)
            {
                case LogEntries.HeadType:
                    if (!ReadHead(i, appended.Event.Payload).TryGetValue(out var head, out var headError))
                        return Result<ActaLog>.Fail(headError!);
                    heads.Add(head!);
                    break;

                case LogEntries.KeyType:
                    if (!ReadKey(i, appended.Event.Payload).TryGetValue(out var key, out var keyError))
                        return Result<ActaLog>.Fail(keyError!);
                    keys.Add(key!);
                    break;

                case LogEntries.DeclarationKeyType:
                    if (!ReadDeclarationKey(i, appended.Event.Payload).TryGetValue(out var declarationKey, out var declarationKeyError))
                        return Result<ActaLog>.Fail(declarationKeyError!);
                    declarationKeys.Add(declarationKey!);
                    break;

                case LogEntries.OperatorKeyType:
                    if (!ReadOperatorKey(i, appended.Event.Payload).IsOk)
                        return Result<ActaLog>.Fail(ActaErrors.MalformedOperatorKey(i));
                    break;

                default:
                    break;
            }
        }

        // R6.66, ruling 40: one function decides which key entries hold a position (the verifier's), and an entry of an operator key's class is no log key and no declaration key.
        var decided = PublishedKeys.Decide(log);

        return Result<ActaLog>.Ok(new ActaLog(
            log,
            leaves.ToImmutable(),
            heads.ToImmutable(),
            PublishedKeys.ListedLogKeys(keys, decided, k => k.LogIndex),
            PublishedKeys.ListedDeclarationKeys(declarationKeys, decided, k => k.LogIndex),
            PublishedKeys.From(decided).OperatorKeys,
            index.ToImmutable(),
            recomputed));
    }

    /// <summary>
    /// A head's claim as its row states it (errata G120, R11.147): the same members <see cref="ReadHead"/> reads, with no test that the size is within the head's own log index. A truncation that removes early
    /// rows and keeps a later head row is a head whose size the rows cannot reach, which is evidence for the restore check and not a malformed row.
    /// </summary>
    internal static Result<SignedHead> ReadHeadClaim(long logIndex, JsonValue payload)
    {
        if (payload is not JsonValue.Object o
            || Member(o, LogEntries.HeadMember) is not JsonValue.Object head
            || Member(o, LogEntries.KidMember) is not JsonValue.String kid
            || Member(o, LogEntries.SignatureMember) is not JsonValue.String signature
            || Member(head, LogEntries.RootHashMember) is not JsonValue.String rootText
            || Member(head, LogEntries.TimestampMember) is not JsonValue.String timestamp
            || Member(head, LogEntries.TreeSizeMember) is not JsonValue.Number size
            || LogEntries.Unprefixed(rootText.Value) is not { } root
            || size.Value < 0 || Math.Floor(size.Value) != size.Value)
            return Result<SignedHead>.Fail(ActaErrors.MalformedHead(logIndex));

        return Result<SignedHead>.Ok(new SignedHead(logIndex, (long)size.Value, root, timestamp.Value, kid.Value, signature.Value, head));
    }

    internal static Result<SignedHead> ReadHead(long logIndex, JsonValue payload)
    {
        var claim = ReadHeadClaim(logIndex, payload);
        if (!claim.TryGetValue(out var head, out _))
            return claim;

        return head!.TreeSize > logIndex ? Result<SignedHead>.Fail(ActaErrors.MalformedHead(logIndex)) : claim;
    }

    internal static Result<LogKey> ReadKey(long logIndex, JsonValue payload)
    {
        if (payload is not JsonValue.Object o
            || Member(o, LogEntries.KidMember) is not JsonValue.String kid
            || Member(o, LogEntries.JwkMember) is not JsonValue.Object jwk
            || Member(o, LogEntries.ValidFromMember) is not JsonValue.String validFrom)
            return Result<LogKey>.Fail(ActaErrors.MalformedKey(logIndex));

        return Result<LogKey>.Ok(new LogKey(logIndex, kid.Value, jwk, validFrom.Value));
    }

    internal static Result<DeclarationKey> ReadDeclarationKey(long logIndex, JsonValue payload)
    {
        if (payload is not JsonValue.Object o
            || Member(o, LogEntries.KidMember) is not JsonValue.String kid
            || Member(o, LogEntries.JwkMember) is not JsonValue.Object jwk
            || Member(o, LogEntries.ValidFromMember) is not JsonValue.String validFrom)
            return Result<DeclarationKey>.Fail(ActaErrors.MalformedDeclarationKey(logIndex));

        return Result<DeclarationKey>.Ok(new DeclarationKey(logIndex, kid.Value, jwk, validFrom.Value));
    }

    internal static Result<OperatorKey> ReadOperatorKey(long logIndex, JsonValue payload)
    {
        if (payload is not JsonValue.Object o
            || Member(o, LogEntries.KidMember) is not JsonValue.String kid
            || Member(o, LogEntries.JwkMember) is not JsonValue.Object jwk
            || Member(o, LogEntries.ValidFromMember) is not JsonValue.String validFrom)
            return Result<OperatorKey>.Fail(ActaErrors.MalformedOperatorKey(logIndex));

        return Result<OperatorKey>.Ok(new OperatorKey(logIndex, kid.Value, jwk, validFrom.Value));
    }

    private static JsonValue? Member(JsonValue.Object o, string name)
    {
        foreach (var m in o.Members)
            if (string.Equals(m.Key, name, StringComparison.Ordinal))
                return m.Value;
        return null;
    }
}

/// <summary>R6.69: what <see cref="StoredLeafAudit.Check"/> found. Both lists are leaf indexes, in log order.</summary>
/// <param name="Mismatched">Rows whose stored leaf is present and is not the leaf recomputed from the row (or is not the wire form). A finding, never repaired.</param>
/// <param name="Missing">Rows with no stored leaf: appended before db/0007 and not yet backfilled. Served by recomputation; not an integrity finding.</param>
public sealed record StoredLeafFindings(IReadOnlyList<long> Mismatched, IReadOnlyList<long> Missing);

/// <summary>
/// R6.69: the control that does not read the column to decide. Every leaf is hashed from its row and compared with the one the row stores. A stored leaf the Forum trusts for a proof is
/// new trust in the database; this is how the trust is checked, by <c>curia-operator sign-head</c> (which refuses on a mismatch) and <c>lifecycle-audit</c> (which reports).
/// A mismatch is reported and never healed: a repair that rewrote the column from the rows would be the Forum deciding what the log's leaf is, and it holds no UPDATE.
/// </summary>
public static class StoredLeafAudit
{
    public static Result<StoredLeafFindings> Check(IReadOnlyList<AppendedEvent> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        var mismatched = new List<long>();
        var missing = new List<long>();
        for (var i = 0; i < log.Count; i++)
        {
            var row = log[i];
            if (!LogLeaf.Hash(row).TryGetValue(out var recomputed, out var error))
                return Result<StoredLeafFindings>.Fail(ActaErrors.LeafUncomputable(i, error!));

            if (row.StoredLeafHash is null)
                missing.Add(i);
            else if (!string.Equals(row.StoredLeafHash, LogEntries.Prefixed(recomputed), StringComparison.Ordinal))
                mismatched.Add(i);
        }

        return Result<StoredLeafFindings>.Ok(new StoredLeafFindings(mismatched, missing));
    }
}

/// <summary>RFC 9457 problem-type slugs the Acta emits.</summary>
public static class ActaErrors
{
    public static Error LeafUncomputable(long logIndex, Error cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return new(
            "curia/acta/leaf-uncomputable",
            "An event in the log has no canonical form and so no leaf",
            $"log_index={logIndex} cause={cause.Type}");
    }

    public static Error MalformedHead(long logIndex) => new(
        "curia/acta/malformed-head",
        "A log.head entry does not carry { head: { root_hash, timestamp, tree_size }, kid, signature } with a size the log had reached",
        $"log_index={logIndex}");

    public static Error MalformedDeclarationKey(long logIndex) => new(
        "curia/acta/malformed-declaration-key",
        "A log.declaration-key entry does not carry { kid, jwk, valid_from }",
        $"log_index={logIndex}");

    public static Error MalformedOperatorKey(long logIndex) => new(
        "curia/acta/malformed-operator-key",
        "A log.operator-key entry does not carry { kid, jwk, valid_from }",
        $"log_index={logIndex}");

    public static Error MalformedKey(long logIndex) => new(
        "curia/acta/malformed-key",
        "A log.key entry does not carry { kid, jwk, valid_from }",
        $"log_index={logIndex}");

    public static Error NoHead(long treeSize) => new(
        "curia/log/no-head",
        "No signed tree head has been published yet",
        $"current_tree_size={treeSize}");

    public static Error NotALeaf(long index, long treeSize) => new(
        "curia/log/not-a-leaf",
        "The index is not a leaf of a tree of that size",
        $"log_index={index} tree_size={treeSize}");

    public static Error BadSizes(long from, long to, long treeSize) => new(
        "curia/log/bad-sizes",
        "A consistency proof needs 1 <= from <= to <= the log's size",
        $"from={from} to={to} tree_size={treeSize}");
}
