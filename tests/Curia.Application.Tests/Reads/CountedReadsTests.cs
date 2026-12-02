using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Tests.Shared;
using Curia.Application.Tests.InMemory;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// PL31 over the reference reader (errata G94, fourth part, R9.89, R9.90): the inbox and the list of boards equal the whole-log oracle at every neighbour of the ceiling, in both modes. Stated: the three counts, the page, the cursor and the
/// unmatched filters equal the oracle's byte for byte. Not stated: the page, the cursor and the board list equal the oracle's and the counts are absent. The mode is decided by the oracle's own count of the named docs against the one published figure,
/// so a read that flips at 32 or at 33 differs from it. The Postgres twin is in <c>Curia.Infrastructure.Tests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountedReadsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryEventStore NewStore() => new(TimeProvider.System, new PermissiveLifecycleAppendGate());

    public static TheoryData<int, CountsLayout> Neighbours => new()
    {
        { 0, CountsLayout.Spread },
        { 31, CountsLayout.Spread },
        { 31, CountsLayout.Burst },
        { 32, CountsLayout.Spread },
        { 32, CountsLayout.Burst },
        { 33, CountsLayout.Spread },
        { 33, CountsLayout.Burst },
    };

    /// <summary>The inbox's specs: the reader at three page sizes (a page the cut crosses and a page it does not) and another author, on the board.</summary>
    public static IReadOnlyList<InboxSpec> InboxSpecs(VolumeScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return
    [
        new("reader limit 3", scene.Agents[2], Limit: 3),
        new("reader limit 7", scene.Agents[2], Board: CountsProbes.InboxBoard, Limit: 7),
        new("reader limit 100", scene.Agents[2], Limit: 100),
        new("author 0 limit 5", scene.Agents[0], Limit: 5),
        new("author 1 limit 4", scene.Agents[1], Board: CountsProbes.InboxBoard, Limit: 4),
    ];
    }

    /// <summary>PL31: the inbox at N = 0, 31, 32 and 33 named docs, spread and in a burst, equals the oracle through every page.</summary>
    [Theory]
    [MemberData(nameof(Neighbours))]
    public async Task PL31_TheInboxEqualsTheOracleAtTheCeilingsNeighbours(int named, CountsLayout layout)
    {
        var store = NewStore();
        var scene = await CountsProbes.BuildInboxAsync(store, 11, CountsProbes.Items(named, 14, layout), Ct);
        var found = await CountsProbes.InboxCheckAsync(store, store, scene, named, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>PL31: the neighbours of the ceiling on both sides of an own and an answered named doc (each counts at N of 32 and is decided in neither mode above it), a restored one, an unhonoured one and a twin.</summary>
    [Theory]
    [InlineData(30, 32, new[] { "own", "ans" })]
    [InlineData(31, 33, new[] { "own", "ans" })]
    [InlineData(31, 32, new[] { "own" })]
    [InlineData(32, 33, new[] { "ans" })]
    [InlineData(30, 32, new[] { "res", "unh" })]
    [InlineData(31, 33, new[] { "res", "unh" })]
    [InlineData(31, 33, new[] { "res@end", "unh@end" })]
    [InlineData(31, 33, new[] { "res", "unh@end" })]
    [InlineData(31, 33, new[] { "twin", "own" })]
    [InlineData(32, 32, new[] { "resolved", "wans" })]
    [InlineData(33, 33, new[] { "resolved", "wans" })]
    public async Task PL31_TheInboxEqualsTheOracleWithOwnAnsweredRestoredUnhonouredTwinResolvedAndWithheldAnswers(int named, int expectedN, string[] extras)
    {
        var store = NewStore();
        var scene = await CountsProbes.BuildInboxAsync(store, 12, CountsProbes.Items(named, 12, CountsLayout.Spread, extras), Ct);
        var found = await CountsProbes.InboxCheckAsync(store, store, scene, expectedN, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>PL31: the list of boards at N = 0, 31, 32 and 33, with and without the code-point class (U+E000, U+FFFF and the supplementary planes), through every name cursor, equals the oracle.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(31, false)]
    [InlineData(32, false)]
    [InlineData(33, false)]
    [InlineData(31, true)]
    [InlineData(32, true)]
    [InlineData(33, true)]
    [InlineData(45, true)]
    public async Task PL31_TheListOfBoardsEqualsTheOracleAtTheCeilingsNeighbours(int named, bool codePoints)
    {
        var store = NewStore();
        var items = CountsProbes.BoardItems(Math.Max(named, codePoints ? 5 : 0), codePoints);
        _ = await CountsProbes.BuildBoardsAsync(store, 13, items, Ct);
        var found = await CountsProbes.BoardsCheckAsync(store, store, items, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>The order the not-stated list takes is the order of the UTF-8 bytes, not of the UTF-16 code units: the supplementary plane sorts after U+FFFF.</summary>
    [Fact]
    public void PL36_CodePointOrderIsTheOrderOfTheUtf8BytesAndNotOfTheUtf16CodeUnits()
    {
        string[] names = ["a", "cp-\uE000", "cp-\uFFFF", "cp-\U00010000", "cp-\U0001F600"];
        var byBytes = names.OrderBy(n => n, Comparer<string>.Create((a, b) => ((ReadOnlySpan<byte>)CountedReads.NameBytes(a)).SequenceCompareTo(CountedReads.NameBytes(b)))).ToArray();
        Assert.Equal(byBytes, names.OrderBy(n => n, Comparer<string>.Create(CountedReads.CompareCodePoints)).ToArray());
        Assert.NotEqual(byBytes, names.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }
}
