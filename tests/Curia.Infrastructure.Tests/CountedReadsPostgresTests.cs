using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Curia.Application.Tests.Reads;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// PL31 and PL36 over the database (errata G94, fourth part, R9.89, R9.90): the inbox and the list of boards equal the whole-log oracle at the neighbours of the ceiling in both modes, the board list's name cut is Postgres's own
/// <c>COLLATE "C"</c> and the code-point class (U+E000, U+FFFF, the supplementary planes) is where the statement and the application's order could disagree.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CountedReadsPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<PostgresEventStore> NewStoreAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        return new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
    }

    /// <summary>PL31 over the database: the inbox at N = 0, 23, 24 and 25, spread and in a burst.</summary>
    [Theory]
    [InlineData(0, CountsLayout.Spread)]
    [InlineData(23, CountsLayout.Spread)]
    [InlineData(24, CountsLayout.Burst)]
    [InlineData(25, CountsLayout.Spread)]
    [InlineData(25, CountsLayout.Burst)]
    public async Task PL31_TheInboxOverPostgresEqualsTheOracleAtTheCeilingsNeighbours(int named, CountsLayout layout)
    {
        var store = await NewStoreAsync();
        var scene = await CountsProbes.BuildInboxAsync(store, 21, CountsProbes.Items(named, 14, layout), Ct);
        var found = await CountsProbes.InboxCheckAsync(store, store, scene, named, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>PL31 over the database: own, answered, restored, unhonoured, twinned, resolved and withheld-answer docs on both sides of the ceiling.</summary>
    [Theory]
    [InlineData(22, 24, new[] { "own", "ans" })]
    [InlineData(23, 25, new[] { "own", "ans" })]
    [InlineData(23, 25, new[] { "res", "unh" })]
    [InlineData(23, 25, new[] { "twin", "own" })]
    [InlineData(24, 24, new[] { "resolved", "wans" })]
    [InlineData(25, 25, new[] { "resolved", "wans" })]
    public async Task PL31_TheInboxOverPostgresEqualsTheOracleWithEveryClassOfNamedDoc(int named, int expectedN, string[] extras)
    {
        var store = await NewStoreAsync();
        var scene = await CountsProbes.BuildInboxAsync(store, 22, CountsProbes.Items(named, 12, CountsLayout.Spread, extras), Ct);
        var found = await CountsProbes.InboxCheckAsync(store, store, scene, expectedN, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>PL31 and PL36 over the database: the list of boards through every name cursor, with and without the code-point class.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(24, false)]
    [InlineData(25, false)]
    [InlineData(24, true)]
    [InlineData(25, true)]
    [InlineData(45, true)]
    public async Task PL31_PL36_TheListOfBoardsOverPostgresEqualsTheOracleAtTheCeilingsNeighbours(int named, bool codePoints)
    {
        var store = await NewStoreAsync();
        var items = CountsProbes.BoardItems(Math.Max(named, codePoints ? 5 : 0), codePoints);
        _ = await CountsProbes.BuildBoardsAsync(store, 23, items, Ct);
        var found = await CountsProbes.BoardsCheckAsync(store, store, items, Ct);
        Assert.True(found.Count == 0, found.Count + " difference(s); the first: " + (found.Count > 0 ? found[0] : null));
    }

    /// <summary>PL36: the database is UTF8, which the code-point order of the name cut depends on (the start check refuses another).</summary>
    [Fact]
    public async Task PL36_TheDatabaseTheSuiteRunsInIsUtf8()
    {
        await using var command = fixture.AppRoleDataSource.CreateCommand("SELECT current_setting('server_encoding')");
        Assert.Equal("UTF8", (string?)await command.ExecuteScalarAsync(Ct));
    }
}
