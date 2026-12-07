using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.Fuzz;

/// <summary>
/// AR13 (errata G91, R14.10): the request fuzzer over the five Acta routes, which now read a plan and fall back to the whole-log handler, with the node table whole (the closed pass, which runs every route, holds this
/// state), empty (a Forum whose <c>backfill-nodes</c> has not run) and lagging (the last half of the log has no node). The oracle is the closed pass's: no 5xx, every refusal a problem document, a budget per request.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements.")]
[Collection("fuzz")]
public sealed class ActaRoutesFuzzTests
{
    private static async Task OwnerAsync(ForumFixture forum, string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<string>> RunAsync(Func<ForumFixture, Task> arrange)
    {
        await using var fixture = new FuzzForumFixture();
        await fixture.InitializeAsync();
        return await FuzzRun.ActaRoutesAsync(fixture, arrange, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AR13_TheFuzzerFindsNoFaultInTheActaRoutesWithTheNodeTableWhole()
    {
        var failures = await RunAsync(async forum =>
        {
            Assert.True(await CountAsync(forum) > 0, "the seed wrote no node: the state under test is not the whole table");
        });
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    [Fact]
    public async Task AR13_TheFuzzerFindsNoFaultInTheActaRoutesWithTheNodeTableEmpty()
    {
        var failures = await RunAsync(async forum =>
        {
            await OwnerAsync(forum, "TRUNCATE acta_nodes");
            Assert.Equal(0, await CountAsync(forum));
        });
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    [Fact]
    public async Task AR13_TheFuzzerFindsNoFaultInTheActaRoutesWithTheNodeTableLagging()
    {
        var failures = await RunAsync(async forum =>
        {
            var before = await CountAsync(forum);
            await OwnerAsync(forum, "DELETE FROM acta_nodes WHERE level = 0 AND idx >= (SELECT count(*) / 2 FROM acta_nodes WHERE level = 0)");
            var after = await CountAsync(forum);
            Assert.True(after > 0 && after < before, $"the table was not made to lag: {before} nodes, {after} after");
        });
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    private static async Task<long> CountAsync(ForumFixture forum)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand("SELECT count(*) FROM acta_nodes");
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }
}
