using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// RSV1 to RSV10 (errata G122, R6.78): the segment solver over generated segments. Every expected answer comes from the construction (which row was removed, which was added) and every root from
/// <see cref="RfcRootOracle"/>, never from the solver or from <see cref="Frontier"/>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SegmentSolverTests
{
    private static ImmutableArray<byte> Leaf(int i) => [.. RfcRootOracle.LeafHash($"row{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}")];

    private static ImmutableArray<byte> Other(int i) => [.. RfcRootOracle.LeafHash($"other{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}")];

    private static byte[][] Truth(int n) => [.. Enumerable.Range(0, n).Select(i => Leaf(i).ToArray())];

    private static ImmutableArray<byte> RootOf(int n) => [.. RfcRootOracle.Root(Truth(n), 0, n)];

    private static Slot One(ImmutableArray<byte> leaf, ImmutableArray<byte>? stored = null) => new([new SlotVariant(leaf, stored)]);

    private static readonly Dictionary<long, ImmutableArray<ImmutableArray<byte>>> NoLeafHints = [];

    private static readonly Dictionary<(int, long), ImmutableArray<ImmutableArray<byte>>> NoNodeHints = [];

    private static SegmentProblem Problem(int n, IEnumerable<Slot> slots, IReadOnlyDictionary<long, ImmutableArray<ImmutableArray<byte>>>? leafHints = null, IReadOnlyDictionary<(int, long), ImmutableArray<ImmutableArray<byte>>>? nodeHints = null) =>
        new(new Frontier(), 0, n, RootOf(n), [.. slots], leafHints ?? NoLeafHints, nodeHints ?? NoNodeHints);

    private static IEnumerable<Slot> Truthful(int n, int except = -1) => Enumerable.Range(0, n).Where(i => i != except).Select(i => One(Leaf(i)));

    private static void AssertLost(SegmentEntry entry, ImmutableArray<byte> hash) =>
        Assert.Equal(Convert.ToHexString(hash.AsSpan()), Convert.ToHexString(Assert.IsType<SegmentLost>(entry).Hash.AsSpan()));

    private static Dictionary<long, ImmutableArray<ImmutableArray<byte>>> Hint(long position, ImmutableArray<byte> hash) => new() { [position] = [hash] };

    [Fact]
    public void RSV1_ASegmentWithNoAnomalyIsProvenByTheFirstAssignment()
    {
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(40, Truthful(40))));
        Assert.Equal(Enumerable.Range(0, 40).Select(i => (SegmentEntry)new SegmentRow(i, 0)), result.Entries);
        Assert.Equal(40, result.NextSlot);
        Assert.Empty(result.SetAsides);
    }

    [Fact]
    public void RSV2_OneExtraRowIsSetAsideAndTheRestIsProven()
    {
        var slots = Truthful(40).ToList();
        slots.Insert(10, One(Other(1)));
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(40, slots)));
        Assert.Equal(new SetAside(10, 0, SetAsideReason.Extra), Assert.Single(result.SetAsides));
        Assert.Equal(41, result.NextSlot);
        Assert.DoesNotContain(result.Entries.OfType<SegmentRow>(), r => r.Slot == 10);
    }

    [Fact]
    public void RSV3_AnAlteredRowIsReplacedByTheOriginalFromAnotherSourceAndIsOtherwiseUnresolved()
    {
        var withBoth = Truthful(30).ToList();
        withBoth[7] = new Slot([new SlotVariant(Other(7), null), new SlotVariant(Leaf(7), null)]);
        var proven = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(30, withBoth)));
        Assert.Equal(new SegmentRow(7, 1), proven.Entries[7]);
        Assert.Contains(proven.SetAsides, a => a is { Slot: 7, Variant: 0, Reason: SetAsideReason.AlteredVariant });

        var onlyAltered = Truthful(30).ToList();
        onlyAltered[7] = One(Other(7));
        Assert.Equal(UnresolvedReason.EveryVariantFailsTheHead, Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(30, onlyAltered))).Reason);
    }

    [Fact]
    public void RSV3b_TheHashAnAlteredRowWasAppendedWithProvesItsPositionAndTheRowIsSetAside()
    {
        var slots = Truthful(30).ToList();
        slots[7] = One(Other(7), stored: Leaf(7));
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(30, slots)));
        AssertLost(result.Entries[7], Leaf(7));
        Assert.Contains(result.SetAsides, a => a is { Slot: 7, Reason: SetAsideReason.AlteredVariant });
    }

    [Fact]
    public void RSV4_ALostRowWithItsLevelZeroHintKeepsItsPositionAndCarriesNoContent()
    {
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(30, Truthful(30, except: 12), Hint(12, Leaf(12)))));
        AssertLost(result.Entries[12], Leaf(12));
        Assert.Equal(29, result.Entries.OfType<SegmentRow>().Count());
    }

    [Fact]
    public void RSV5_AlignedRowsLostTogetherAreProvenByOneNodeHashAndTheContentsStayLost()
    {
        var hash = ImmutableArray.Create(RfcRootOracle.Root(Truth(16), 8, 12));
        var slots = Enumerable.Range(0, 16).Where(i => i is < 8 or >= 12).Select(i => One(Leaf(i)));
        var nodes = new Dictionary<(int, long), ImmutableArray<ImmutableArray<byte>>> { [(2, 2)] = [hash] };
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(16, slots, nodeHints: nodes)));
        Assert.Contains(result.Entries, e => e is SegmentBlock { Level: 2 });
        Assert.Equal(12, result.Entries.OfType<SegmentRow>().Count());
    }

    [Fact]
    public void RSV6_AForgedHintCannotMakeALogAndOccupiesOnlyAlternatives()
    {
        var forged = Hint(12, Other(12));
        Assert.Equal(UnresolvedReason.EveryVariantFailsTheHead, Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(30, Truthful(30, except: 12), forged))).Reason);

        var both = new Dictionary<long, ImmutableArray<ImmutableArray<byte>>> { [12] = [Other(12), Leaf(12)] };
        var found = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(30, Truthful(30, except: 12), both)));
        AssertLost(found.Entries[12], Leaf(12));
    }

    /// <summary>
    /// RSV6b (the live run's finding, LRR5): a forged hint tried before the true one, in a segment as long as a real one, must not hide the true one. Every position has a hint (as a whole node table gives), the lost row's position
    /// holds the forged hash first and the true hash second, and the search finds the true one with few attempts instead of exhausting its bound inside the forged branch.
    /// </summary>
    [Fact]
    public void RSV6b_AForgedHintTriedFirstInALongSegmentDoesNotHideTheTrueOne()
    {
        const int n = 300;
        var hints = Enumerable.Range(0, n).ToDictionary(i => (long)i, i => ImmutableArray.Create(Leaf(i)));
        hints[120] = [Other(120), Leaf(120)];
        var result = SegmentSolver.Solve(Problem(n, Truthful(n, except: 120), hints));

        var proven = Assert.IsType<SegmentProven>(result);
        AssertLost(proven.Entries[120], Leaf(120));
    }

    /// <summary>
    /// RSV11 (the budget measurement's finding): with a hint at every position, as a whole stored node table gives, an extra row or an altered row must be set aside and every genuine row taken. A search that put a
    /// placeholder wherever the next slot's row did not match would "prove" the segment from hashes alone and discard rows it holds.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RSV11_WithAHintAtEveryPositionAnExtraOrAlteredRowIsSetAsideAndNoGenuineRowIsDemotedToAHash(bool altered)
    {
        const int n = 60;
        var hints = Enumerable.Range(0, n).ToDictionary(i => (long)i, i => ImmutableArray.Create(Leaf(i)));
        var slots = Truthful(n).ToList();
        if (altered) slots[5] = One(Other(5)); else slots.Insert(5, One(Other(5)));
        var kept = altered ? n - 1 : n;

        var proven = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(n, slots, hints)));

        Assert.Equal(kept, proven.Entries.OfType<SegmentRow>().Count());
        Assert.Equal(altered ? 1 : 0, proven.Entries.OfType<SegmentLost>().Count());
        Assert.Single(proven.SetAsides, a => a.Slot == 5);
    }

    [Fact]
    public void RSV7_ALostRowWithNoHintAnywhereIsUnresolvedAndNamesTheMissingLeaves()
    {
        Assert.Equal(UnresolvedReason.NoSourceHoldsTheSegment, Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(30, Truthful(30, except: 12)))).Reason);
    }

    [Fact]
    public void RSV8_TwoSourcesEachHoldingHalfOfTheDamageProveWhatNeitherDoesAlone()
    {
        // An altered row at 5 (the original is held by the other source's variant) and a hole at 20 (its hint is in a node table).
        var slots = Truthful(30, except: 20).ToList();
        slots[5] = new Slot([new SlotVariant(Other(5), null), new SlotVariant(Leaf(5), null)]);
        var result = Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(30, slots, Hint(20, Leaf(20)))));
        Assert.Equal(new SegmentRow(5, 1), result.Entries[5]);
        AssertLost(result.Entries[20], Leaf(20));
    }

    [Fact]
    public void RSV9_TheCapIsFourThousandAndNinetySixAttemptsAndIsNotRaisedByASecondCall()
    {
        Assert.Equal(4096, SegmentSolver.Cap);
        var edge = Truthful(4095).ToList();
        edge.Insert(0, One(Other(1)));
        var atTheEdge = SegmentSolver.Solve(Problem(4095, edge));
        Assert.True(atTheEdge is SegmentProven, atTheEdge.ToString());

        var past = Truthful(4096).ToList();
        past.Insert(0, One(Other(1)));
        Assert.Equal(UnresolvedReason.CapExceeded, Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(4096, past))).Reason);
        Assert.Equal(UnresolvedReason.CapExceeded, Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(4096, past))).Reason);
    }

    [Fact]
    public void RSV9b_TheNodeBudgetIsAConstantAndItsExhaustionIsAnUnresolvedAndNeverAGuess()
    {
        Assert.Equal(25_000_000, SegmentSolver.NodeBudget);
        var slots = Truthful(300).ToList();
        slots.Insert(150, One(Other(1)));
        var result = SegmentSolver.Solve(Problem(300, slots), nodeBudget: 100);
        Assert.Equal(UnresolvedReason.SearchBudgetExceeded, Assert.IsType<SegmentUnresolved>(result).Reason);
        Assert.IsType<SegmentProven>(SegmentSolver.Solve(Problem(300, slots)));
    }

    [Fact(Timeout = 300_000)] // the timeout is a hang guard only; the assertion is the visited-node count, which no machine speed changes
    public void RSV9c_ASearchWithSeveralExtrasEndsInTheCapOrTheBudgetInBoundedWorkAndNeverGuesses()
    {
        // Three extra rows inside a segment of 300: with no prune this visits millions of nodes with few complete assignments.
        var slots = Truthful(300).ToList();
        slots.InsertRange(100, [One(Other(1)), One(Other(2)), One(Other(3))]);
        var result = SegmentSolver.Solve(Problem(300, slots));
        Assert.True(result is SegmentProven or SegmentUnresolved { Reason: UnresolvedReason.CapExceeded or UnresolvedReason.SearchBudgetExceeded }, result.ToString());
        var visited = result switch { SegmentProven p => p.Visited, SegmentUnresolved u => u.Visited, _ => throw new InvalidOperationException(result.ToString()) };
        // The count is deterministic (165,338 when written, ending in CapExceeded). The bound is 1/25 of NodeBudget: a lost cap reaches the budget, not this. The feasibility prune does not change this case's count (165,338 with it removed), so this test does not guard the prune.
        Assert.InRange(visited, 1, 1_000_000);
    }

    [Fact]
    public void RSV9d_AMissingRowIsRefusedAtOnceByTheFeasibilityPruneNotFoundByExhaustion()
    {
        // 40 positions, 39 slots, no hints: no assignment can ever be complete. The prune refuses before the first node; without it the search walks take/skip choices until the budget (a small one here) and answers SearchBudgetExceeded.
        var result = Assert.IsType<SegmentUnresolved>(SegmentSolver.Solve(Problem(40, Truthful(40, except: 20)), nodeBudget: 10_000));
        Assert.Equal(UnresolvedReason.NoSourceHoldsTheSegment, result.Reason);
        Assert.Equal(0, result.Visited);
    }

    [Fact]
    public void RSV10_TheFrontierEqualsTheOraclesRootAtEverySizeAndLogHeadAgreementUsesIt()
    {
        var truth = Truth(70);
        var stack = new Frontier();
        Assert.Equal(RfcRootOracle.Root([], 0, 0), stack.Root().ToArray());
        for (var n = 1; n <= 70; n++)
        {
            stack.Push([.. truth[n - 1]]);
            Assert.Equal(RfcRootOracle.Hex(RfcRootOracle.Root(truth, 0, n)), RfcRootOracle.Hex(stack.Root().ToArray()));
        }

        // A subtree pushed whole equals its leaves pushed one by one.
        var whole = new Frontier();
        whole.PushSubtree(8, [.. RfcRootOracle.Root(truth, 0, 8)]);
        for (var i = 8; i < 11; i++) whole.Push([.. truth[i]]);
        Assert.Equal(RfcRootOracle.Hex(RfcRootOracle.Root(truth, 0, 11)), RfcRootOracle.Hex(whole.Root().ToArray()));
    }
}
