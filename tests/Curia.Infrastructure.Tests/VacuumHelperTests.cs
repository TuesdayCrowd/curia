using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// VAC1 (errata G103, item 428 (h)): <see cref="PostgresDatabaseFixture.VacuumAnalyzeAsync"/> leaves every page all-visible even when an earlier test leaked a session idle in a transaction (the cause of PL35's and SS7's red in a
/// full Release run: a pooled session of the agent write gate held the horizon for 23 minutes). The leak is made here on purpose, on a session of the fixture's own admin pool, and left for longer than the helper's age bound.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class VacuumHelperTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task VAC1_TheHelperLeavesEveryPageAllVisibleBesideASessionThatStaysIdleInATransaction()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        // The leak: a snapshot taken BEFORE the rows exist (a vacuum can mark a page all-visible beside a snapshot that already sees all its rows, so a leak after them proves nothing), kept open (the connection is not returned until the end of the test).
        var leaked = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using (var begin = new NpgsqlCommand("BEGIN ISOLATION LEVEL REPEATABLE READ; SELECT count(*) FROM pg_class;", leaked)) await begin.ExecuteScalarAsync(Ct);
        await Task.Delay(TimeSpan.FromSeconds(6), Ct);

        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload) SELECT 'v' || g, 'post.accepted', 'v' || g, 'a', '{{}}'::jsonb FROM generate_series(1, 3000) g;", connection))
            await fill.ExecuteNonQueryAsync(Ct);

        try
        {
            await fixture.VacuumAnalyzeAsync(schema, ["events"], Ct);

        }
        finally
        {
            // The helper ended the session (57P01), which is what the test shows; the pool's reset of it then reports that.
            try { await leaked.DisposeAsync(); }
            catch (PostgresException e) when (e.SqlState == "57P01") { }
        }

        await using var check = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var read = new NpgsqlCommand($"SELECT relpages, relallvisible FROM pg_class WHERE oid = '\"{schema}\".events'::regclass;", check);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.True(reader.GetInt32(0) > 0, "the table has no pages: the probe is vacuous");
        Assert.Equal(reader.GetInt32(0), reader.GetInt32(1));
    }
}
