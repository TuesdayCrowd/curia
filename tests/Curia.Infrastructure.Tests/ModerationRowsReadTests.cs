using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests.Reads;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// MOD3 (errata G103, trap 333): the probe that holds "no reader's cost has a coefficient on the number of moderation records as such" by what a read RETURNS, and not by a name or by a decision. PL30 counts signature checks, and
/// the stage's first measurement showed it cannot see a reader that reads every record and decides none of them (the signature counts of such a reader were 0 at 100 and at 300 named docs, equal to the control's). The number
/// of <c>moderation.applied</c> rows a plan returns is the quantity that grows with the records, so it is counted from the slice the store returns, for the three readers PL30 names, at 100 and at 300 named docs: it must be the same.
/// Its sensitivity was shown, before the clause that read every record was deleted, by the same count over the list of boards with that clause added (it grew with the records: recorded in the stage's falsification record, and
/// the half that named the clause is removed with it); after the deletion it is shown by FMOD3, a patched statement. Note that a reader which returns the records of streams it did not read is stopped earlier, by the serving
/// rule's guard (<c>OutOfScopeException</c>), so this count and PL30 are the second line behind it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ModerationRowsReadTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ModerationType = "moderation.applied";

    /// <summary>Reads through <paramref name="inner"/> and counts the moderation rows of each slice returned.</summary>
    private sealed class CountingReader(PostgresEventStore inner) : IPositionedEventReader
    {
        public int ModerationRows { get; private set; }

        public async Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(plan);
            var slice = await ((IPositionedEventReader)inner).ReadAsync(plan, cancellationToken);
            ModerationRows += slice.Rows.Count(r => r.Event.Event.Type.Value == ModerationType);
            return slice;
        }
    }

    private async Task<PostgresEventStore> NewStoreAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        return new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
    }

    private async Task<int> BoardsAsync(int named)
    {
        var store = await NewStoreAsync();
        var items = new List<CountsBoardItem>();
        for (var i = 0; i < 60; i++) items.Add(new("u", "u-" + i.ToString("D3", CultureInfo.InvariantCulture), Author: i % 2));
        for (var i = 0; i < named; i++) items.Add(new("r", "u-" + (i % 60).ToString("D3", CultureInfo.InvariantCulture), Author: i % 3));
        _ = await CountsProbes.BuildBoardsAsync(store, 32, items, Ct);
        var reader = new CountingReader(store);
        _ = await BoardsRead.ReadAsync(reader, CountedScene.CountingVerifier(out _), SearchEquivalence.Rules, null, null, null, 25, Ct);
        return reader.ModerationRows;
    }

    private async Task<int> InboxAsync(int named)
    {
        var store = await NewStoreAsync();
        var scene = await CountsProbes.BuildInboxAsync(store, 31, CountsProbes.Items(named, 200, CountsLayout.Spread), Ct);
        var agent = AgentId.Parse(scene.Agents[2]).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var reader = new CountingReader(store);
        _ = await InboxRead.ReadAsync(reader, CountedScene.CountingVerifier(out _), SearchEquivalence.Rules, agent, null, [], null, 25, Ct);
        return reader.ModerationRows;
    }

    private async Task<int> BoardPageAsync(int named)
    {
        var store = await NewStoreAsync();
        var items = new List<CountsBoardItem>();
        for (var i = 0; i < 40; i++) items.Add(new("u", "pb", Author: 1));
        for (var i = 0; i < named; i++) items.Add(new("r", "pb", Author: 0));
        _ = await CountsProbes.BuildBoardsAsync(store, 40 + named, Interleave(items), Ct);
        var board = BoardName.Parse("pb").Match(v => v, e => throw new InvalidOperationException(e.Type));
        var reader = new CountingReader(store);
        _ = await ServedPageRead.OfBoardPageAsync(reader, CountedScene.CountingVerifier(out _), SearchEquivalence.Rules, board, null, 0, 25, Ct);
        return reader.ModerationRows;
    }

    private static List<CountsBoardItem> Interleave(List<CountsBoardItem> items)
    {
        var unnamed = items.Where(i => i.Kind == "u").ToList();
        var named = items.Where(i => i.Kind != "u").ToList();
        var result = new List<CountsBoardItem>();
        for (var i = 0; i < Math.Max(unnamed.Count, named.Count); i++)
        {
            if (i < named.Count) result.Add(named[i]);
            if (i < unnamed.Count) result.Add(unnamed[i]);
        }

        return result;
    }

    [Fact]
    public async Task MOD3_TheModerationRowsAReadReturnsAreTheSameAtOneHundredAndAtThreeHundredNamedDocsForEachReaderPl30Names()
    {
        var boards100 = await BoardsAsync(100);
        var boards300 = await BoardsAsync(300);
        var inbox100 = await InboxAsync(100);
        var inbox300 = await InboxAsync(300);
        var page100 = await BoardPageAsync(100);
        var page300 = await BoardPageAsync(300);

        // Non-vacuity: the inbox and the board's page return the records of the named docs of their window, so a count of none is red there. The list of boards decides which docs are named in the statement and returns no record
        // of a spread scene (not stated), so its flat count is zero.
        Assert.True(inbox100 > 0 && page100 > 0, $"a reader returned no moderation row: inbox {inbox100}, page {page100}");
        Assert.True(boards100 == boards300, $"the list of boards returned {boards100} moderation rows at 100 named docs and {boards300} at 300");
        Assert.True(inbox100 == inbox300, $"the inbox returned {inbox100} moderation rows at 100 named docs and {inbox300} at 300");
        Assert.True(page100 == page300, $"a board's page returned {page100} moderation rows at 100 named docs and {page300} at 300");
    }
}
