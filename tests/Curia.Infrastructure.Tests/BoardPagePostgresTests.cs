using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests;
using Curia.Application.Tests.Reads;
using Curia.Domain;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// BP2 and BP3 over the database (errata G92, R9.85, R11.113 (rev. 6), R14.20): the board's page over Postgres, whose index rows the real append wrote and whose statements are the production ones, held to the whole-log
/// reference over the same log, page by page at several limits and across everything that lands between two pages, with identity values burnt between appends. The in-memory twin is <c>BoardPageTests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class BoardPagePostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(PostgresEventStore Store, BoardPageBuilt Built)> SceneAsync(int seed)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var clock = new SteppingClock();
        var store = new PostgresEventStore(fixture.AppRoleDataSource, clock, fixture.PermissiveLifecycleGate(), schema);
        var search = await SearchScene.BuildAsync(store, seed, burn: null, Ct, namedLarge: 20, twinHeavy: 24);
        var built = await BoardPageScene.ExtendAsync(store, search, clock, seed, Ct);

        // Burn identity values: the log's seq is not its row count, so an index by position is told from one by seq.
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var burn = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
        await burn.ExecuteScalarAsync(Ct);
        return (store, built);
    }

    private static async Task<IReadOnlyList<AppendedEvent>> LogAsync(PostgresEventStore store) =>
        (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));

    [Fact]
    public async Task BP2_TheWalkOfEveryBoardOverPostgresEqualsTheWholeLogsFold()
    {
        var (store, _) = await SceneAsync(1);
        await BoardPageChecks.WalkEveryBoardAsync(store, () => LogAsync(store), Ct);
    }

    [Theory]
    [InlineData("append")]
    [InlineData("other-board")]
    [InlineData("withhold-later")]
    [InlineData("withhold-returned")]
    [InlineData("restore-ahead")]
    [InlineData("declare")]
    [InlineData("revision")]
    [InlineData("accept")]
    public async Task BP3_WhatLandsBetweenTwoPagesOverPostgresIsTheReferenceAtEachPagesRead(string move)
    {
        var (store, built) = await SceneAsync(1);
        await BoardPageChecks.MoveBetweenPagesAsync(store, () => LogAsync(store), built, move, Ct);
    }
}
