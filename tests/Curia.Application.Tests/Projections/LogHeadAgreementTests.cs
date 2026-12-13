using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Acta;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// LHA1 to LHA9 (errata G120, R11.147, R12.23): the pure prover. Each fixture is a log written out as entries; its expected roots come from <see cref="RfcRootOracle"/>, never from the prover. A head's signature is
/// a stand-in: the prover is handed how to verify (<c>kid</c> is "ok" or not), which is the seam the Forum and the verb each fill with their own key.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class LogHeadAgreementTests
{
    private const string Time = "2026-11-11T09:00:00.000000Z";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Entry(string aggregate, string eventId, string type, string payload) =>
        $"{{\"actor_id\":\"operator:ops\",\"aggregate_id\":\"{aggregate}\",\"event_id\":\"{eventId}\",\"event_type\":\"{type}\",\"payload\":{payload},\"server_ts\":\"{Time}\"}}";

    private static bool Verifies(SignedHead head) => head.Kid == "ok";

    /// <summary>A log of plain rows and heads, in order, with the oracle's leaves kept as it is built: <c>(size, flip, kid)</c> is a head over the first <c>size</c> leaves, its root's first byte flipped when asked.</summary>
    internal sealed class Fixture
    {
        private readonly List<LogBuilder.Entry> _entries = [];
        private readonly List<byte[]> _leaves = [];

        internal IReadOnlyList<byte[]> Leaves => _leaves;

        internal Fixture Plain(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var n = _entries.Count;
                _entries.Add(new LogBuilder.Entry($"a{n}", "test.note", new JsonValue.Object([new("n", new JsonValue.Number(n))])));
                _leaves.Add(RfcRootOracle.LeafHash(Entry($"a{n}", $"e{n}", "test.note", $"{{\"n\":{n.ToString(CultureInfo.InvariantCulture)}}}")));
            }

            return this;
        }

        internal Fixture Head(long size, bool flip = false, string kid = "ok", string? rootOverride = null)
        {
            var n = _entries.Count;
            var root = rootOverride ?? RfcRootOracle.Hex(Flip(RfcRootOracle.Root(_leaves, 0, (int)Math.Min(size, _leaves.Count)), flip));
            // A head whose size is past the rows still needs a root: the oracle's root of what exists is as good a claim as any.
            const string stamp = "2026-11-11T09:30:00.000000Z";
            _entries.Add(new LogBuilder.Entry(LogEntries.HeadsAggregate, LogEntries.HeadType, new JsonValue.Object(
            [
                new(LogEntries.HeadMember, new JsonValue.Object([new(LogEntries.RootHashMember, new JsonValue.String("sha256:" + root)), new(LogEntries.TimestampMember, new JsonValue.String(stamp)), new(LogEntries.TreeSizeMember, new JsonValue.Number(size))])),
                new(LogEntries.KidMember, new JsonValue.String(kid)),
                new(LogEntries.SignatureMember, new JsonValue.String("s")),
            ])));
            var json = "{\"head\":{\"root_hash\":\"sha256:" + root + "\",\"timestamp\":\"" + stamp + "\",\"tree_size\":" + size.ToString(CultureInfo.InvariantCulture) + "},\"kid\":\"" + kid + "\",\"signature\":\"s\"}";
            _leaves.Add(RfcRootOracle.LeafHash(Entry(LogEntries.HeadsAggregate, $"e{n}", LogEntries.HeadType, json)));
            return this;
        }

        internal Fixture Raw(LogBuilder.Entry entry, string text)
        {
            var n = _entries.Count;
            _entries.Add(entry);
            _leaves.Add(RfcRootOracle.LeafHash(Entry(entry.Aggregate, $"e{n}", entry.Type, text)));
            return this;
        }

        internal IReadOnlyList<AppendedEvent> Rows() => LogBuilder.LogOf([.. _entries]);

        private static byte[] Flip(byte[] root, bool flip)
        {
            if (!flip) return root;
            var copy = (byte[])root.Clone();
            copy[0] ^= 0x01;
            return copy;
        }
    }

    /// <summary>LHA1. For a head at every position over every log length 0 to 14: the largest size the rows prove is the oracle's, a flipped root is "the rows' root is not the head's", and a size past the rows is "fewer rows".</summary>
    [Fact]
    public void LHA1_TheLargestSizeTheRowsProveIsTheOraclesAtEveryPosition()
    {
        for (var rows = 0; rows <= 14; rows++)
        {
            for (var size = 0; size <= rows; size++)
            {
                var report = LogHeadAgreement.Check(new Fixture().Plain(rows).Head(size).Rows(), Verifies);
                Assert.True(report.Proven?.Size == size && report.Latest is { Kind: HeadVerdictKind.Agrees }, $"rows {rows} size {size}: proven {report.Proven?.Size}, latest {report.Latest?.Kind}");

                var flipped = LogHeadAgreement.Check(new Fixture().Plain(rows).Head(size, flip: true).Rows(), Verifies);
                Assert.True(flipped.Proven is null && flipped.Latest is { Kind: HeadVerdictKind.RootDiffers } && flipped.LatestContradicted, $"rows {rows} size {size} flipped: {flipped.Latest?.Kind}");
            }

            var past = LogHeadAgreement.Check(new Fixture().Plain(rows).Head(rows + 5).Rows(), Verifies);
            Assert.True(past.Latest is { Kind: HeadVerdictKind.FewerRowsThanTheHeadStates } && past.LatestContradicted, $"rows {rows} past: {past.Latest?.Kind}");
        }
    }

    /// <summary>LHA1b. An earlier head that agrees and a later head that does not: the proven size is the earlier one's and the interval's ends are the two heads.</summary>
    [Fact]
    public void LHA1b_AnEarlierAgreeingHeadIsTheProvenSizeAndALaterOneThatDiffersIsTheDamage()
    {
        var report = LogHeadAgreement.Check(new Fixture().Plain(5).Head(5).Plain(4).Head(9, flip: true).Rows(), Verifies);
        Assert.Equal(5, report.Proven?.Size);
        Assert.Equal([HeadVerdictKind.Agrees, HeadVerdictKind.RootDiffers], report.Heads.Select(h => h.Kind));
        Assert.True(report.LatestContradicted);
    }

    /// <summary>LHA2 (trap 337's own probe). Every stored leaf wrong or absent changes no verdict, and is counted.</summary>
    [Fact]
    public void LHA2_TheStoredLeafColumnIsNeverAnInputOfAVerdict()
    {
        var rows = new Fixture().Plain(6).Head(6).Plain(2).Head(8, flip: true).Rows();
        var clean = LogHeadAgreement.Check(rows, Verifies);
        foreach (var stored in new string?[] { null, "sha256:" + new string('0', 64) })
        {
            var tampered = LogHeadRows.WithStoredLeaf(rows, stored);
            var report = LogHeadAgreement.Check(tampered, Verifies);
            Assert.Equal(clean.Heads, report.Heads);
            Assert.Equal(clean.Proven?.Size, report.Proven?.Size);
            Assert.Equal(stored is null ? tampered.Length : 0, report.StoredLeafMissing);
            Assert.Equal(stored is null ? 0 : tampered.Length, report.StoredLeafMismatched);
        }
    }

    /// <summary>LHA3. A row whose leaf cannot be computed makes every head at or beyond it unproven and throws nothing.</summary>
    [Fact]
    public void LHA3_ARowWhoseLeafCannotBeComputedLeavesTheHeadsBeyondItUnprovenAndThrowsNothing()
    {
        // The store refuses such a payload at append (it computes the leaf), so the row is written as a database owner could leave it: the row is swapped after the fixture is read back.
        var rows = LogHeadRows.WithPayload(new Fixture().Plain(3).Head(3).Plain(1).Head(5).Rows(), 4, new JsonValue.Object([new("n", new JsonValue.String("\uD800"))]));
        var report = LogHeadAgreement.Check(rows, Verifies);
        Assert.Equal([HeadVerdictKind.Agrees, HeadVerdictKind.LeafUncomputable], report.Heads.Select(h => h.Kind));
        Assert.Equal(3, report.Proven?.Size);
    }

    /// <summary>LHA4. A head whose size is past its own log index is a claim and a finding, not a malformed row.</summary>
    [Fact]
    public void LHA4_AHeadClaimingMoreThanItsOwnIndexParsesAsAClaim()
    {
        var report = LogHeadAgreement.Check(new Fixture().Plain(2).Head(40).Rows(), Verifies);
        var head = Assert.Single(report.Heads);
        Assert.Equal((HeadVerdictKind.FewerRowsThanTheHeadStates, 40L), (head.Kind, head.TreeSize));
    }

    /// <summary>LHA5. The caller's verifier is asked of every head, and a head it refuses is counted and never used.</summary>
    [Fact]
    public void LHA5_AHeadTheCallerRefusesIsCountedAndNeverUsed()
    {
        var asked = new List<string>();
        var rows = new Fixture().Plain(4).Head(4, kid: "other").Plain(1).Head(5).Rows();
        var report = LogHeadAgreement.Check(rows, h => { asked.Add(h.Kid); return Verifies(h); });
        Assert.Equal(["other", "ok"], asked);
        Assert.Equal([HeadVerdictKind.NotVerified, HeadVerdictKind.Agrees], report.Heads.Select(h => h.Kind));
        Assert.Equal(5, report.Proven?.Size);
        Assert.Single(report.Verified);
    }

    /// <summary>LHA5b. Scope: the Forum's start asks the newest head first and stops at the first that verifies.</summary>
    [Fact]
    public void LHA5b_TheStartsScopeAsksNewestFirstAndStopsAtTheFirstVerified()
    {
        var asked = new List<long>();
        var rows = new Fixture().Plain(2).Head(2).Plain(1).Head(3).Plain(1).Head(4, kid: "other").Rows();
        var report = LogHeadAgreement.Check(rows, h => { asked.Add(h.TreeSize); return Verifies(h); }, HeadScope.LatestVerified);
        Assert.Equal([4L, 3L], asked);
        Assert.Equal(3, report.Latest?.Head.TreeSize);
    }

    /// <summary>LHA6. No heads: nothing to check, nothing contradicted, nothing proven.</summary>
    [Fact]
    public void LHA6_ALogWithNoHeadHasNothingToCheck()
    {
        var report = LogHeadAgreement.Check(new Fixture().Plain(5).Rows(), Verifies);
        Assert.True(report.Latest is null && report.Proven is null && !report.LatestContradicted && report.Tail == 0);
    }

    /// <summary>LHA7. Two verified heads of one size with different roots are a fork; equal roots and different sizes are not.</summary>
    [Fact]
    public void LHA7_TwoVerifiedHeadsOfOneSizeWithDifferentRootsAreAFork()
    {
        var a = LogHeadAgreement.Check(new Fixture().Plain(4).Head(4).Rows(), Verifies).Verified.Single().Head;
        var b = LogHeadAgreement.Check(new Fixture().Plain(4).Head(4, flip: true).Rows(), Verifies).Verified.Single().Head;
        var c = LogHeadAgreement.Check(new Fixture().Plain(5).Head(5).Rows(), Verifies).Verified.Single().Head;

        var fork = HeadPool.FindFork([new PooledHead(1, a), new PooledHead(2, b)]);
        Assert.NotNull(fork);
        Assert.Equal((4L, 4L, 1, 2), (fork.A.Head.TreeSize, fork.B.Head.TreeSize, fork.A.Source, fork.B.Source));
        Assert.Null(HeadPool.FindFork([new PooledHead(1, a), new PooledHead(2, a)]));
        Assert.Null(HeadPool.FindFork([new PooledHead(1, a), new PooledHead(2, c)]));
    }

    /// <summary>LHA8. The tail is the rows after the latest verified head's own entry, and never below 0.</summary>
    [Fact]
    public void LHA8_TheTailIsTheRowsAfterTheLatestVerifiedHeadAndNeverNegative()
    {
        var report = LogHeadAgreement.Check(new Fixture().Plain(4).Head(4).Plain(3).Rows(), Verifies);
        Assert.Equal(3, report.Tail);
        Assert.Equal(0, LogHeadAgreement.Check(new Fixture().Plain(4).Head(4).Rows(), Verifies).Tail);
    }

    /// <summary>LHA9. Only the prover makes a proven prefix: no public constructor, so a caller cannot state one.</summary>
    [Fact]
    public void LHA9_AProvenPrefixHasNoPublicConstructor()
    {
        Assert.Empty(typeof(ProvenPrefix).GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        var proven = LogHeadAgreement.Check(new Fixture().Plain(3).Head(3).Rows(), Verifies).Proven;
        Assert.Equal(3, proven?.Leaves.Length);
    }
}
