using System.Collections.Immutable;
using Curia.Canon.Acta;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.Application.Projections;

/// <summary>What the rows say of one signed head (errata G120, R10.120, R11.147).</summary>
public enum HeadVerdictKind
{
    /// <summary>The head verifies and the root recomputed from the rows over its size is its root.</summary>
    Agrees,

    /// <summary>The head verifies and the log holds fewer rows than its size.</summary>
    FewerRowsThanTheHeadStates,

    /// <summary>The head verifies and the rows' root over its size is not its root.</summary>
    RootDiffers,

    /// <summary>The head does not verify under the key the caller supplied: a head nobody signed, counted and never trusted.</summary>
    NotVerified,

    /// <summary>The row is a <c>log.head</c> whose payload is not a head.</summary>
    Malformed,

    /// <summary>The head verifies, and a row inside its range has a leaf that cannot be computed, so no root over that range exists.</summary>
    LeafUncomputable,
}

/// <summary>A head row and what the rows say of it.</summary>
public sealed record HeadVerdict(long LogIndex, long TreeSize, HeadVerdictKind Kind);

/// <summary>A head that verified, with the verdict the rows gave it.</summary>
public sealed record VerifiedHead(SignedHead Head, HeadVerdictKind Kind);

/// <summary>
/// The largest prefix of the rows that a verified head proves: its size and the leaf hashes recomputed from the rows (never read from a column). Only <see cref="LogHeadAgreement"/> makes one, so a restore
/// tool that takes this type holds a prefix a signed root covers and not a count it was told.
/// </summary>
public sealed record ProvenPrefix
{
    internal ProvenPrefix(long size, ImmutableArray<ImmutableArray<byte>> leaves)
    {
        Size = size;
        Leaves = leaves;
    }

    /// <summary>How many leaves the prefix holds.</summary>
    public long Size { get; }

    /// <summary>The recomputed leaf hash of each row of the prefix, in log order.</summary>
    public ImmutableArray<ImmutableArray<byte>> Leaves { get; }
}

/// <summary>
/// What <see cref="LogHeadAgreement.Check"/> found. <see cref="Tail"/> counts the rows after the latest verified head's own entry: a normal state of a live log and never damage.
/// </summary>
public sealed record LogHeadReport(
    long RowCount,
    ImmutableArray<HeadVerdict> Heads,
    ImmutableArray<VerifiedHead> Verified,
    ProvenPrefix? Proven,
    VerifiedHead? Latest,
    long Tail,
    long StoredLeafMissing,
    long StoredLeafMismatched)
{
    /// <summary>Whether the latest verified head contradicts the rows: fewer rows than it states, or a root that differs.</summary>
    public bool LatestContradicted => Latest is { Kind: HeadVerdictKind.FewerRowsThanTheHeadStates or HeadVerdictKind.RootDiffers };
}

/// <summary>Which heads <see cref="LogHeadAgreement.Check"/> decides.</summary>
public enum HeadScope
{
    /// <summary>Every <c>log.head</c> row: the operator's verb, which is run on purpose and can afford it.</summary>
    Every,

    /// <summary>Heads from the newest back, until one verifies: the Forum's start, which asks only whether the latest verified head holds.</summary>
    LatestVerified,
}

/// <summary>
/// Errata G120, R11.147, R12.23: a pure decision over the rows of a log and a caller-supplied way to verify a head. Each leaf is recomputed from its row and the stored <c>leaf_hash</c> is never an input of a
/// verdict (it is counted, as <see cref="StoredLeafAudit"/> counts it); a head's size is read as a claim (<see cref="ActaLog.ReadHeadClaim"/>) so a head the rows cannot reach is a finding and not a malformed row.
/// No key is held here: a key found in a source is never an argument, the caller names how a head is verified.
/// </summary>
public static class LogHeadAgreement
{
    public static LogHeadReport Check(IReadOnlyList<AppendedEvent> rows, Func<SignedHead, bool> verifies, HeadScope scope = HeadScope.Every)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(verifies);

        var hashed = Hashed.Of(rows);

        var heads = new List<int>();
        for (var i = 0; i < rows.Count; i++)
            if (string.Equals(rows[i].Event.Type.Value, LogEntries.HeadType, StringComparison.Ordinal)) heads.Add(i);

        // Which heads are asked, and of each whether it parses and verifies; the roots are then computed in one pass over the leaves.
        var examined = new List<(int Index, SignedHead? Head, bool Verified)>();
        foreach (var index in scope == HeadScope.Every ? heads : Enumerable.Reverse(heads))
        {
            if (!ActaLog.ReadHeadClaim(index, rows[index].Event.Payload).TryGetValue(out var head, out _))
            {
                examined.Add((index, null, false));
                continue;
            }

            var ok = verifies(head!);
            examined.Add((index, head, ok));
            if (ok && scope == HeadScope.LatestVerified) break;
        }

        var roots = hashed.RootsAt(examined.Where(e => e.Verified).Select(e => e.Head!.TreeSize));
        var verdicts = new List<HeadVerdict>();
        var verified = new List<VerifiedHead>();
        foreach (var (index, head, ok) in examined)
        {
            if (head is null) { verdicts.Add(new HeadVerdict(index, 0, HeadVerdictKind.Malformed)); continue; }
            if (!ok) { verdicts.Add(new HeadVerdict(index, head.TreeSize, HeadVerdictKind.NotVerified)); continue; }

            var kind = hashed.Judge(head, roots);
            verdicts.Add(new HeadVerdict(index, head.TreeSize, kind));
            verified.Add(new VerifiedHead(head, kind));
        }

        verdicts.Sort((a, b) => a.LogIndex.CompareTo(b.LogIndex));
        verified.Sort((a, b) => a.Head.LogIndex.CompareTo(b.Head.LogIndex));

        ProvenPrefix? proven = null;
        var agreeing = verified.Where(v => v.Kind == HeadVerdictKind.Agrees).Select(v => v.Head.TreeSize).DefaultIfEmpty(-1).Max();
        if (agreeing >= 0)
            proven = new ProvenPrefix(agreeing, [.. hashed.Leaves.Take((int)agreeing)]);

        VerifiedHead? latest = verified.Count == 0 ? null : verified[^1];
        var tail = latest is null ? 0 : Math.Max(0, rows.Count - (latest.Head.LogIndex + 1));

        return new LogHeadReport(rows.Count, [.. verdicts], [.. verified], proven, latest, tail, hashed.Missing, hashed.Mismatched);
    }

    /// <summary>
    /// What the rows say of heads the caller has already verified and that are not rows of this log: a retained head kept off the host. <c>Agrees</c>, <c>RootDiffers</c>, or <c>FewerRowsThanTheHeadStates</c> where
    /// the head is larger than the rows (a head claimed by a retained copy only).
    /// </summary>
    public static ImmutableArray<HeadVerdictKind> Judge(IReadOnlyList<AppendedEvent> rows, IReadOnlyList<SignedHead> verifiedHeads)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(verifiedHeads);
        var hashed = Hashed.Of(rows);
        var roots = hashed.RootsAt(verifiedHeads.Select(h => h.TreeSize));
        return [.. verifiedHeads.Select(h => hashed.Judge(h, roots))];
    }

    /// <summary>A head's claim as a retained file states it (the body of <c>GET /v1/log/head</c>, which has the stored payload's members), or null when it is not a head. Its <see cref="SignedHead.LogIndex"/> is 0: it is no row.</summary>
    public static SignedHead? ReadRetained(Canon.Json.JsonValue body) =>
        ActaLog.ReadHeadClaim(0, body).TryGetValue(out var head, out _) ? head : null;

    private sealed class Hashed
    {
        private readonly int _rows;

        private Hashed(int rows, ImmutableArray<ImmutableArray<byte>> leaves, long missing, long mismatched)
        {
            _rows = rows;
            Leaves = leaves;
            Missing = missing;
            Mismatched = mismatched;
        }

        /// <summary>The leaves of the rows up to the first whose leaf cannot be computed.</summary>
        internal ImmutableArray<ImmutableArray<byte>> Leaves { get; }

        internal long Missing { get; }

        internal long Mismatched { get; }

        internal static Hashed Of(IReadOnlyList<AppendedEvent> rows)
        {
            var leaves = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(rows.Count);
            var firstUncomputable = -1;
            long missing = 0, mismatched = 0;
            for (var i = 0; i < rows.Count; i++)
            {
                if (!LogLeaf.Hash(rows[i]).TryGetValue(out var leaf, out _))
                {
                    if (firstUncomputable < 0) firstUncomputable = i;
                    continue;
                }

                if (firstUncomputable < 0) leaves.Add(leaf);
                if (rows[i].StoredLeafHash is null) missing++;
                else if (!string.Equals(rows[i].StoredLeafHash, LogEntries.Prefixed(leaf), StringComparison.Ordinal)) mismatched++;
            }

            return new Hashed(rows.Count, leaves.ToImmutable(), missing, mismatched);
        }

        /// <summary>
        /// The root over each wanted size that the leaves reach, in one pass: a stack of perfect subtrees, folded from the right at every wanted size (RFC 9162 section 2.1.1's tree head of a prefix). Nothing is kept past the call.
        /// </summary>
        internal Dictionary<long, ImmutableArray<byte>> RootsAt(IEnumerable<long> sizes)
        {
            var wanted = sizes.Where(s => s >= 0 && s <= Leaves.Length).Distinct().Order().ToList();
            var roots = new Dictionary<long, ImmutableArray<byte>>();
            var stack = new List<(int Count, ImmutableArray<byte> Hash)>();
            var next = 0;
            for (var count = 0; ; count++)
            {
                while (next < wanted.Count && wanted[next] == count)
                {
                    if (stack.Count == 0)
                    {
                        roots[count] = MerkleTree.EmptyRoot();
                    }
                    else
                    {
                        var accumulated = stack[^1].Hash;
                        for (var i = stack.Count - 2; i >= 0; i--) accumulated = MerkleTree.NodeHash(stack[i].Hash.AsSpan(), accumulated.AsSpan());
                        roots[count] = accumulated;
                    }

                    next++;
                }

                if (next >= wanted.Count) break;

                stack.Add((1, Leaves[count]));
                while (stack.Count >= 2 && stack[^1].Count == stack[^2].Count)
                {
                    var right = stack[^1];
                    var left = stack[^2];
                    stack.RemoveRange(stack.Count - 2, 2);
                    stack.Add((left.Count * 2, MerkleTree.NodeHash(left.Hash.AsSpan(), right.Hash.AsSpan())));
                }
            }

            return roots;
        }

        internal HeadVerdictKind Judge(SignedHead head, Dictionary<long, ImmutableArray<byte>> roots)
        {
            if (head.TreeSize > _rows) return HeadVerdictKind.FewerRowsThanTheHeadStates;
            if (head.TreeSize > Leaves.Length) return HeadVerdictKind.LeafUncomputable;
            return roots[head.TreeSize].AsSpan().SequenceEqual(head.Root.AsSpan()) ? HeadVerdictKind.Agrees : HeadVerdictKind.RootDiffers;
        }
    }
}
