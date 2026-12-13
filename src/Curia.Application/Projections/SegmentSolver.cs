using System.Collections.Immutable;

namespace Curia.Application.Projections;

/// <summary>One row a source holds at a slot: the leaf recomputed from the row, and the leaf the store claimed for it where that differs (an altered row keeps the hash it was appended with).</summary>
public sealed record SlotVariant(ImmutableArray<byte> Leaf, ImmutableArray<byte>? StoredLeaf);

/// <summary>A <c>seq</c> value and the distinct rows the sources hold at it.</summary>
public sealed record Slot(ImmutableArray<SlotVariant> Variants);

/// <summary>What a repaired segment holds at a position (errata G122, R6.78).</summary>
public abstract record SegmentEntry;

/// <summary>The row of <see cref="SegmentProblem.Slots"/> at <see cref="Slot"/>, variant <see cref="Variant"/>: proven by the fold.</summary>
public sealed record SegmentRow(int Slot, int Variant) : SegmentEntry;

/// <summary>A position proven by a hash and held by no source (content lost).</summary>
public sealed record SegmentLost(ImmutableArray<byte> Hash) : SegmentEntry;

/// <summary>2^<see cref="Level"/> positions proven by one node hash, all contents lost.</summary>
public sealed record SegmentBlock(int Level, ImmutableArray<byte> Hash) : SegmentEntry;

public enum SetAsideReason
{
    /// <summary>A slot the log does not contain at that position.</summary>
    Extra,

    /// <summary>Another row a source holds at a slot that was proven by a different variant, or whose own leaf the store never agreed with.</summary>
    AlteredVariant,
}

public sealed record SetAside(int Slot, int Variant, SetAsideReason Reason);

/// <summary>Why a segment is not proven (R10.122 words: the closed list).</summary>
public enum UnresolvedReason
{
    /// <summary>No assignment was even complete: the sources hold too few leaves and no stored node proves the missing positions.</summary>
    NoSourceHoldsTheSegment,

    /// <summary>Complete assignments exist and none folds to the signed root.</summary>
    EveryVariantFailsTheHead,

    /// <summary>More than <see cref="SegmentSolver.Cap"/> complete assignments would have to be tried.</summary>
    CapExceeded,

    /// <summary>More than <see cref="SegmentSolver.NodeBudget"/> search nodes would have to be visited: a refusal, never a guess.</summary>
    SearchBudgetExceeded,
}

/// <summary>
/// One stretch of the log between two proven sizes: the frontier of the proven prefix, the signed root at the end, the slots not yet used and the hints (never admissions).
/// <see cref="LeafHints"/> is keyed by absolute position; <see cref="NodeHints"/> by (level, index at that level).
/// </summary>
public sealed record SegmentProblem(
    Frontier Start,
    long From,
    long To,
    ImmutableArray<byte> TargetRoot,
    ImmutableArray<Slot> Slots,
    IReadOnlyDictionary<long, ImmutableArray<ImmutableArray<byte>>> LeafHints,
    IReadOnlyDictionary<(int Level, long Index), ImmutableArray<ImmutableArray<byte>>> NodeHints);

public abstract record SegmentResult;

public sealed record SegmentProven(ImmutableArray<SegmentEntry> Entries, ImmutableArray<SetAside> SetAsides, int NextSlot, long Visited = 0) : SegmentResult;

public sealed record SegmentUnresolved(UnresolvedReason Reason, long Visited = 0) : SegmentResult;

/// <summary>
/// Errata G122, R6.78: the stage's one new algorithm. A depth-first search over the positions of a segment that assigns each a row of the next slot, a placeholder hash from a stored leaf hint, a block
/// from a stored node hint, or skips a slot, and accepts the first complete assignment that folds with the frontier to the signed root. A hint orders alternatives and fills a placeholder and is never an
/// admission. **The work is bounded by three things**: a feasibility prune (a state whose remaining positions exceed the remaining slots plus the positions a hint can fill is never entered), at most
/// <see cref="Cap"/> complete assignments, and at most <see cref="NodeBudget"/> search nodes; passing either is <see cref="UnresolvedReason.CapExceeded"/> or
/// <see cref="UnresolvedReason.SearchBudgetExceeded"/> and the caller refuses. No second solution is searched for: finding one would be a SHA-256 collision.
/// </summary>
public static class SegmentSolver
{
    public const int Cap = 4096;

    public const long NodeBudget = 25_000_000;

    /// <summary>How many times a complete assignment may depart from the first choice at a position: the most anomalies one segment is searched for. A segment needing more is unresolved, never guessed.</summary>
    public const int MaxDiscrepancies = 6;

    /// <summary>How many slots ahead a row that matches a hint is looked for when the next slot's row matches none.</summary>
    private const int LaterWindow = 16;

    public static SegmentResult Solve(SegmentProblem problem) => Solve(problem, NodeBudget);

    internal static SegmentResult Solve(SegmentProblem problem, long nodeBudget)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var n = checked((int)(problem.To - problem.From));
        var slots = problem.Slots;
        var fillable = FillablePositions(problem, n);
        var suffix = new int[n + 1];
        for (var q = n - 1; q >= 0; q--) suffix[q] = suffix[q + 1] + (fillable[q] ? 1 : 0);

        bool Feasible(int rel, int slot) => n - rel <= (slots.Length - slot) + suffix[rel];

        long nodes = 1;
        var attempts = 0;
        if (!Feasible(0, 0)) return new SegmentUnresolved(UnresolvedReason.NoSourceHoldsTheSegment);
        if (n == 0) return new SegmentProven([], [], 0);

        List<Move> FeasibleMoves(int rel, int slot) => [.. Moves(problem, n, rel, slot).Where(m => Feasible(m.NewRel, m.NewSlot))];

        // Limited-discrepancy search: pass L visits only the complete assignments that depart from each position's first choice at most L times (the first choice is the row the hints agree with, or the placeholder
        // a hint names where no row matches). A forged hint is one departure and the true one is another, so a forged hint tried first cannot exhaust the search before the true one is reached.
        for (var limit = 0; limit <= MaxDiscrepancies; limit++)
        {
            var entries = new List<SegmentEntry>();
            var asides = new List<SetAside>();
            var frames = new Stack<Frame>();
            var departureRefused = false;
            frames.Push(new Frame(FeasibleMoves(0, 0), 0, 0, 0, limit));
            while (frames.Count > 0)
            {
                var frame = frames.Peek();
                entries.RemoveRange(frame.EntriesLength, entries.Count - frame.EntriesLength);
                asides.RemoveRange(frame.AsidesLength, asides.Count - frame.AsidesLength);
                if (frame.Next >= frame.Moves.Count)
                {
                    frames.Pop();
                    continue;
                }

                var index = frame.Next++;
                var cost = index > 0 ? 1 : 0;
                if (cost > frame.Remaining)
                {
                    departureRefused = true;
                    continue;
                }

                var move = frame.Moves[index];
                if (++nodes > nodeBudget) return new SegmentUnresolved(UnresolvedReason.SearchBudgetExceeded, nodes);

                if (move.Entry is not null) entries.Add(move.Entry);
                asides.AddRange(move.Asides);
                var remaining = frame.Remaining - cost;
                if (move.NewRel == n)
                {
                    // An assignment with fewer departures than this pass allows was tried by an earlier pass.
                    if (limit > 0 && remaining > 0) continue;
                    if (++attempts > Cap) return new SegmentUnresolved(UnresolvedReason.CapExceeded, nodes);
                    if (Folds(problem, entries).AsSpan().SequenceEqual(problem.TargetRoot.AsSpan()))
                        return new SegmentProven([.. entries], [.. asides], move.NewSlot, nodes);
                    continue;
                }

                frames.Push(new Frame(FeasibleMoves(move.NewRel, move.NewSlot), 0, entries.Count, asides.Count, remaining));
            }

            if (!departureRefused) break;
        }

        return new SegmentUnresolved(attempts == 0 ? UnresolvedReason.NoSourceHoldsTheSegment : UnresolvedReason.EveryVariantFailsTheHead, nodes);
    }

    private sealed class Frame(List<Move> moves, int next, int entriesLength, int asidesLength, int remaining)
    {
        internal int Remaining { get; } = remaining;

        internal List<Move> Moves { get; } = moves;

        internal int Next { get; set; } = next;

        internal int EntriesLength { get; } = entriesLength;

        internal int AsidesLength { get; } = asidesLength;
    }

    private readonly record struct Move(SegmentEntry? Entry, int NewRel, int NewSlot, SetAside[] Asides);

    private static bool[] FillablePositions(SegmentProblem problem, int n)
    {
        var fillable = new bool[n];
        foreach (var position in problem.LeafHints.Keys)
            if (position >= problem.From && position < problem.To) fillable[position - problem.From] = true;

        foreach (var (level, index) in problem.NodeHints.Keys)
        {
            if (level < 1 || level > 40) continue;
            var start = index << level;
            var length = 1L << level;
            if (start < problem.From || start + length > problem.To) continue;
            for (var i = start; i < start + length; i++) fillable[i - problem.From] = true;
        }

        return fillable;
    }

    private static bool Same(ImmutableArray<byte> a, ImmutableArray<byte> b) => a.AsSpan().SequenceEqual(b.AsSpan());

    private static List<Move> Moves(SegmentProblem problem, int n, int rel, int slot)
    {
        var moves = new List<Move>();
        var takes = new List<Move>();
        var placeholders = new List<Move>();
        var position = problem.From + rel;
        problem.LeafHints.TryGetValue(position, out var hints);
        hints = hints.IsDefault ? [] : hints;
        var hasSlot = slot < problem.Slots.Length;
        var someVariantMatchesAHint = false;

        if (hasSlot)
        {
            var variants = problem.Slots[slot].Variants;
            var order = Enumerable.Range(0, variants.Length)
                .OrderBy(v => hints.Any(h => Same(h, variants[v].Leaf)) ? 0 : 1)
                .ToList();
            someVariantMatchesAHint = order.Count > 0 && hints.Any(h => Same(h, variants[order[0]].Leaf));
            foreach (var v in order)
            {
                var others = Enumerable.Range(0, variants.Length).Where(o => o != v).Select(o => new SetAside(slot, o, SetAsideReason.AlteredVariant)).ToArray();
                takes.Add(new Move(new SegmentRow(slot, v), rel + 1, slot + 1, others));
            }
        }

        foreach (var hint in hints)
        {
            if (hasSlot && problem.Slots[slot].Variants.Any(v => Same(v.Leaf, hint))) continue;
            placeholders.Add(new Move(new SegmentLost(hint), rel + 1, slot, []));
        }

        if (hasSlot)
        {
            var variants = problem.Slots[slot].Variants;
            for (var v = 0; v < variants.Length; v++)
            {
                if (variants[v].StoredLeaf is not { } stored || Same(stored, variants[v].Leaf)) continue;
                if (hints.Any(h => Same(h, stored))) continue;
                var aside = new[] { new SetAside(slot, v, SetAsideReason.AlteredVariant) };
                placeholders.Add(new Move(new SegmentLost(stored), rel + 1, slot + 1, aside));
            }
        }

        var skip = hasSlot
            ? new Move(null, rel, slot + 1, [.. Enumerable.Range(0, problem.Slots[slot].Variants.Length).Select(o => new SetAside(slot, o, SetAsideReason.Extra))])
            : (Move?)null;

        var blocks = new List<Move>();
        for (var level = 40; level >= 1; level--)
        {
            var size = 1L << level;
            if (position % size != 0 || rel + size > n) continue;
            if (!problem.NodeHints.TryGetValue((level, position >> level), out var nodes)) continue;
            foreach (var hash in nodes) blocks.Add(new Move(new SegmentBlock(level, hash), rel + (int)size, slot, []));
        }

        // The first choice at a position (a departure from it costs one, see Solve). A row that matches a hint is taken. Where a hint exists and the slot's row matches none, the row is either not the one that belongs here
        // and a later slot's row is (an extra or an altered row stands in the way: skip it), or no row holds it (a placeholder): a hint is never an admission, so each stays an alternative.
        var laterRowMatches = hasSlot && hints.Length > 0 && !someVariantMatchesAHint
            && Enumerable.Range(slot + 1, Math.Min(LaterWindow, problem.Slots.Length - slot - 1)).Any(t => problem.Slots[t].Variants.Any(v => hints.Any(h => Same(h, v.Leaf))));
        if (laterRowMatches && skip is { } skipFirst) moves.Add(skipFirst);
        if (hints.Length > 0 && !someVariantMatchesAHint) { moves.AddRange(placeholders); moves.AddRange(takes); }
        else { moves.AddRange(takes); moves.AddRange(placeholders); }
        moves.AddRange(blocks);
        if (!laterRowMatches && skip is { } skipLast) moves.Add(skipLast);

        return moves;
    }

    private static ImmutableArray<byte> Folds(SegmentProblem problem, List<SegmentEntry> entries)
    {
        var frontier = problem.Start.Clone();
        foreach (var entry in entries)
        {
            switch (entry)
            {
                case SegmentRow row: frontier.Push(problem.Slots[row.Slot].Variants[row.Variant].Leaf); break;
                case SegmentLost lost: frontier.Push(lost.Hash); break;
                case SegmentBlock block: frontier.PushSubtree(1L << block.Level, block.Hash); break;
                default: break;
            }
        }

        return frontier.Root();
    }
}
