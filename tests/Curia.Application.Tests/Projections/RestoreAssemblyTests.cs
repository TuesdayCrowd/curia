using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// RAS1 to RAS7 (errata G122, R6.78; the pure half of RST4 to RST7): the assembly over rows written out as entries. The expected answer is always the construction's (which row was altered, which was
/// removed) and every root the oracle's. A head is "verified" when its kid is "ok", the seam the verb fills with the announced key.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RestoreAssemblyTests
{
    private static bool Verifies(SignedHead head) => head.Kid == "ok";

    private static LogHeadAgreementTests.Fixture Twenty() => new LogHeadAgreementTests.Fixture().Plain(10).Head(10).Plain(10).Head(20);

    private static AppendedEvent[] Altered(IReadOnlyList<AppendedEvent> rows, int index) =>
        LogHeadRows.WithPayload(rows, index, new JsonValue.Object([new("n", new JsonValue.Number(9999))]));

    private static ProvenLog Assembled(IReadOnlyList<SourceCopy> sources) => Assert.IsType<AssemblyAssembled>(RestoreAssembly.Assemble(sources, Verifies, [])).Log;

    private static IReadOnlyList<StoredNodeRow> LevelZero(LogHeadAgreementTests.Fixture fixture, params int[] only) =>
        [.. fixture.Leaves.Select((leaf, i) => new StoredNodeRow(0, i, [.. leaf], i + 1)).Where(r => only.Length == 0 || only.Contains((int)r.Index))];

    /// <summary>The owner's case: the latest copy has one altered row; an older, shorter copy is intact. The assembly reaches the latest head with the original row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RAS1_TheLatestCopyWithOneAlteredRowAndAnOlderIntactCopyAssembleToTheLatestHead(bool reversed)
    {
        var rows = Twenty().Rows();
        var latest = new SourceCopy(Altered(rows, 5), null);
        var older = new SourceCopy([.. rows.Take(11)], null);
        var log = Assembled(reversed ? [older, latest] : [latest, older]);

        Assert.Equal(20, log.Size);
        Assert.All(log.Entries, e => Assert.IsType<ProvenRow>(e));
        Assert.Same(rows[5], ((ProvenRow)log.Entries[5]).Event);
        Assert.Contains(log.SetAside, a => a.Reason == SetAsideReason.AlteredVariant);
        Assert.Null(log.StoppedBecause);
    }

    [Fact]
    public void RAS2_PiecesFromTwoCopiesProveWhatNeitherDoesAlone()
    {
        var fixture = Twenty();
        var rows = fixture.Rows();
        var a = new SourceCopy(Altered(rows, 3), null);
        var b = new SourceCopy([.. rows.Where((_, i) => i != 15)], LevelZero(fixture, 15));
        var log = Assembled([a, b]);

        Assert.Equal(20, log.Size);
        Assert.Same(rows[3], ((ProvenRow)log.Entries[3]).Event);
        Assert.Same(rows[15], ((ProvenRow)log.Entries[15]).Event);
        Assert.Null(log.StoppedBecause);
    }

    [Fact]
    public void RAS3_ALostRowWithItsLevelZeroHintKeepsItsPositionAndTheRowsAfterIt()
    {
        var fixture = Twenty();
        var rows = fixture.Rows();
        var log = Assembled([new SourceCopy([.. rows.Where((_, i) => i != 12)], LevelZero(fixture))]);

        Assert.Equal(20, log.Size);
        Assert.Single(log.Entries.OfType<ProvenLostEntry>());
        Assert.Equal(19, log.Entries.OfType<ProvenRow>().Count());
        Assert.Same(rows[13], ((ProvenRow)log.Entries.Single(e => e.Position == 13)).Event);
    }

    [Fact]
    public void RAS4_ALostRowWithNoHintStopsTheAssemblyAtTheLastProvenHeadAndNamesTheClaim()
    {
        var rows = Twenty().Rows();
        var log = Assembled([new SourceCopy([.. rows.Where((_, i) => i != 15)], null)]);

        Assert.Equal(10, log.Size);
        Assert.True(log.StoppedBecause is UnresolvedReason.NoSourceHoldsTheSegment or UnresolvedReason.EveryVariantFailsTheHead, log.StoppedBecause.ToString());
        Assert.Equal([20], log.ClaimedBeyond);
        Assert.Equal(rows.Count - 1 - 10, log.Tail.Length);
    }

    [Fact]
    public void RAS5_ForkedHeadsLineageConflictsAndNothingProvenAreRefusedAndPickNothing()
    {
        var a = new LogHeadAgreementTests.Fixture().Plain(10).Head(10).Rows();
        var b = new LogHeadAgreementTests.Fixture().Plain(10).Head(10, flip: true).Rows();
        var fork = Assert.IsType<AssemblyRefused>(RestoreAssembly.Assemble([new SourceCopy(a, null), new SourceCopy(b, null)], Verifies, []));
        Assert.Equal(AssemblyRefusalKind.Fork, fork.Kind);

        var shifted = a.ToArray();
        shifted[3] = LogHeadRows.AtTheSeqOf(a[3], a[4]);
        var lineage = Assert.IsType<AssemblyRefused>(RestoreAssembly.Assemble([new SourceCopy(a, null), new SourceCopy(shifted, null)], Verifies, []));
        Assert.Equal(AssemblyRefusalKind.Lineage, lineage.Kind);

        var unverified = new LogHeadAgreementTests.Fixture().Plain(10).Head(10, kid: "stranger").Rows();
        Assert.Equal(AssemblyRefusalKind.NothingProven, Assert.IsType<AssemblyRefused>(RestoreAssembly.Assemble([new SourceCopy(unverified, null)], Verifies, [])).Kind);
    }

    [Fact]
    public void RAS6_RowsAfterTheLastProvenHeadAreTheTailAndAreNeverEntries()
    {
        var rows = new LogHeadAgreementTests.Fixture().Plain(10).Head(10).Plain(3).Rows();
        var log = Assembled([new SourceCopy(rows, null)]);

        Assert.Equal(10, log.Size);
        Assert.Equal(10, log.Entries.Length);
        Assert.Equal(4, log.Tail.Length);
    }

    [Fact]
    public void RAS7_AHintNeverMakesARowAndAForgedNodeOccupiesOnlyAlternatives()
    {
        var fixture = Twenty();
        var rows = fixture.Rows();
        var forged = new StoredNodeRow(0, 12, [.. new byte[32]], 13);
        var onlyForged = RestoreAssembly.Assemble([new SourceCopy([.. rows.Where((_, i) => i != 12)], [forged])], Verifies, []);
        Assert.Null(Assert.IsType<AssemblyAssembled>(onlyForged).Log.Entries.OfType<ProvenLostEntry>().FirstOrDefault(l => l.Position == 12 && l.Hash.AsSpan().SequenceEqual(new byte[32])));
        Assert.True(Assert.IsType<AssemblyAssembled>(onlyForged).Log.Size < 20);

        var withTruth = RestoreAssembly.Assemble(
            [new SourceCopy([.. rows.Where((_, i) => i != 12)], [forged]), new SourceCopy([.. rows.Where((_, i) => i != 12)], LevelZero(fixture, 12))], Verifies, []);
        Assert.Equal(20, Assert.IsType<AssemblyAssembled>(withTruth).Log.Size);
    }
}
