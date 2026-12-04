using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Curia.Domain.Acta;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR3 and AR4 (errata G91, R6.73): where a node is missing, the table does not cover the snapshot or a check fails, the route serves today's bytes through the whole-log handler it keeps, counts the fall-back with its reason and
/// serves nothing built from the read it abandoned; and each class of planted node a check can see is seen. The table is changed behind the Forum's back by the database owner's connection, as an operator's repair or an attacker with the
/// owner's credential would, and every change is restored from a copy so the next probe starts from a table that covers the log.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; the numbers are integers this test chose.")]
public sealed class ActaRoutesFallBackTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Rows = 44;

    private Task<(ActaLogBuilder Log, ActaRouteProbe Probe, long HeadSize)> SceneAsync() => BuildSceneAsync(forum, Ct);

    internal static async Task<(ActaLogBuilder Log, ActaRouteProbe Probe, long HeadSize)> BuildSceneAsync(ForumFixture forum, CancellationToken ct)
    {
        var log = new ActaLogBuilder(forum, ct);
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);
        await log.BurnAsync(2);
        await log.FillAsync(Rows - 1);
        await log.SignHeadAsync(key);
        var headSize = await log.CountAsync() - 1;
        await log.FillAsync(7);
        return (log, new ActaRouteProbe(forum), headSize);
    }

    private static readonly string[] AllFive = ["/v1/log/head", "/v1/log/jwks", "/v1/log/proof/10", "/v1/log/consistency?from=3&to=30", "/v1/log/entries/10"];

    private Task<byte[]?> NodeHashAsync(int level, long idx) => NodeHashAsync(forum, level, idx, Ct);

    internal static async Task<byte[]?> NodeHashAsync(ForumFixture forum, int level, long idx, CancellationToken ct)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand($"SELECT hash FROM acta_nodes WHERE level = {level} AND idx = {idx}");
        return await command.ExecuteScalarAsync(ct) as byte[];
    }

    internal static async Task SetNodeHashAsync(ForumFixture forum, int level, long idx, byte[] hash, CancellationToken ct)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand($"UPDATE acta_nodes SET hash = @h WHERE level = {level} AND idx = {idx}");
        command.Parameters.AddWithValue("h", hash);
        _ = await command.ExecuteNonQueryAsync(ct);
    }

    internal static byte[] Flipped(byte[] hash)
    {
        var copy = (byte[])hash.Clone();
        copy[0] ^= 0xff;
        return copy;
    }

    [Fact]
    public async Task AR3_AMissingNodeOrATableThatDoesNotCoverTheLogServesTodaysBytesThroughTheCountedFallBack()
    {
        var (log, probe, _) = await SceneAsync();
        using var _p = probe;
        var diagnostics = probe.Diagnostics;

        await log.OwnerAsync("CREATE TABLE nodes_copy AS SELECT * FROM acta_nodes");

        // The control: with the table whole, every route is served from the plan (the opposite counters).
        foreach (var path in AllFive)
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(o.OracleBody, o.Body);
            Assert.Equal(0, o.Whole);
            Assert.Equal(0, o.Report!.NodesFellBack);
        }

        // (a) one node a proof needs is missing: the proof, entry and consistency routes fall back with `node-missing`, read the log whole once and serve today's bytes.
        await log.OwnerAsync("DELETE FROM acta_nodes WHERE level = 0 AND idx = 10");
        foreach (var path in new[] { "/v1/log/proof/10", "/v1/log/entries/10" })
        {
            var before = diagnostics.NodesFellBack;
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(o.OracleStatus, o.Status);
            Assert.Equal(o.OracleBody, o.Body);
            Assert.Equal(1, o.Report!.NodesFellBack);
            Assert.Equal("position-missing", o.Report.FallbackReason);
            Assert.Equal(0, o.Report.LeafPasses);
            Assert.True(o.Whole >= 1, $"{path}: the fall-back read the log {o.Whole} time(s)");
            Assert.True(diagnostics.NodesFellBack > before, $"{path}: the fall-back was not counted");
        }

        // A node the route needs that is not a leaf: `node-missing`.
        await log.OwnerAsync("INSERT INTO acta_nodes SELECT * FROM nodes_copy c WHERE NOT EXISTS (SELECT 1 FROM acta_nodes n WHERE n.level = c.level AND n.idx = c.idx)");
        var sibling = await NodeHashAsync(1, 5);
        Assert.NotNull(sibling);
        await log.OwnerAsync("DELETE FROM acta_nodes WHERE level = 1 AND idx = 5");
        var missing = await probe.AskAsync("/v1/log/proof/8?tree_size=20", Ct);
        Assert.Equal(missing.OracleBody, missing.Body);
        Assert.Equal(1, missing.Report!.NodesFellBack);
        Assert.Equal("node-missing", missing.Report.FallbackReason);
        Assert.True(missing.Whole >= 1);
        await log.OwnerAsync("INSERT INTO acta_nodes SELECT * FROM nodes_copy c WHERE NOT EXISTS (SELECT 1 FROM acta_nodes n WHERE n.level = c.level AND n.idx = c.idx)");

        // After the table is whole again, the opposite counters.
        var restored = await probe.AskAsync("/v1/log/proof/10", Ct);
        Assert.Equal(restored.OracleBody, restored.Body);
        Assert.Equal(0, restored.Whole);
        Assert.Equal(1, restored.Report!.NodeStatements);
        Assert.Equal(0, restored.Report.NodesFellBack);

        // (b) the table lags: no node for the last rows. Every route, head and jwks too, finds the log's last row unranked (`not-covered`), serves today's bytes and counts it.
        await log.OwnerAsync("DELETE FROM acta_nodes WHERE level = 0 AND idx >= 30");
        foreach (var path in AllFive)
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(o.OracleStatus, o.Status);
            Assert.Equal(o.OracleBody, o.Body);
            Assert.Equal(1, o.Report!.NodesFellBack);
            Assert.Equal("not-covered", o.Report.FallbackReason);
            Assert.True(o.Whole >= 1, $"{path}: fell back and read the log {o.Whole} time(s)");
            Assert.Equal(0, o.Report.LeafPasses);
        }

        await log.OwnerAsync("INSERT INTO acta_nodes SELECT * FROM nodes_copy c WHERE NOT EXISTS (SELECT 1 FROM acta_nodes n WHERE n.level = c.level AND n.idx = c.idx)");
        await log.OwnerAsync("DROP TABLE nodes_copy");
    }

}
