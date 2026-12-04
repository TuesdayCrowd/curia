using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR8 (errata G91, R6.73): the cost of an Acta route is what its plan says, counted by Postgres's own counters and the reader's own report and never by a clock. The same five requests are made over a log of about a thousand
/// events and one of about twenty-five thousand, whose last rows carry 32 KB payloads (the bytes the whole-log read paid for): the statements are the plan's (no node statement for <c>head</c> and <c>jwks</c>, one for the others),
/// the node entries one request reads are at most 2 * 63 * 2 and grow with the log by at most the ratio of the logarithms, and the heap tuples of <c>events</c> are the heads, the keys and at most one entry, whatever the size of the log.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements.")]
public sealed class ActaRoutesReadCostTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Stats(long EventTuples, long NodeEntries, long EventSeqScans, long NodeSeqScans);

    private async Task<Stats> StatsAsync()
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using (var clear = new NpgsqlCommand("SELECT pg_stat_clear_snapshot();", connection)) await clear.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT COALESCE((SELECT idx_tup_fetch + seq_tup_read FROM pg_stat_user_tables WHERE relname = 'events'), 0),
                   COALESCE((SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE relname = 'acta_nodes'), 0),
                   COALESCE((SELECT seq_scan FROM pg_stat_user_tables WHERE relname = 'events'), 0),
                   COALESCE((SELECT seq_scan FROM pg_stat_user_tables WHERE relname = 'acta_nodes'), 0)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return new Stats(reader.GetInt64(0), (long)reader.GetDecimal(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    /// <summary>The per-request counters of <paramref name="path"/>: <paramref name="repeats"/> requests, then one wait for the backends to publish what they counted (PGSTAT_IDLE_INTERVAL).</summary>
    private async Task<(double EventTuples, double NodeEntries, long EventSeqScans, long NodeSeqScans, Outcome Last)> MeasureAsync(ActaRouteProbe probe, string path, int repeats)
    {
        var before = await StatsAsync();
        Outcome last = null!;
        for (var i = 0; i < repeats; i++) last = await probe.AskAsync(path, Ct, withOracle: false);
        await Task.Delay(TimeSpan.FromSeconds(11), Ct);
        var after = await StatsAsync();
        return ((after.EventTuples - before.EventTuples) / (double)repeats, (after.NodeEntries - before.NodeEntries) / (double)repeats, after.EventSeqScans - before.EventSeqScans, after.NodeSeqScans - before.NodeSeqScans, last);
    }

    /// <summary>Warms every route once and waits for every backend that wrote or read to publish what it counted, so that the next window holds nothing earlier.</summary>
    private static async Task SettleAsync(ActaRouteProbe probe, IEnumerable<string> paths)
    {
        foreach (var path in paths) _ = await probe.AskAsync(path, Ct, withOracle: false);
        await Task.Delay(TimeSpan.FromSeconds(11), Ct);
    }

    private static async Task GrowAsync(ActaLogBuilder log, long to)
    {
        while (await log.CountAsync() < to) await log.FillAsync((int)Math.Min(200, to - await log.CountAsync()));
    }

    [Fact]
    public async Task AR8_TheStatementsAndTuplesOfARouteAreThePlansAndGrowByTheLogarithmOfTheLogAtMost()
    {
        var log = new ActaLogBuilder(forum, Ct);
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);
        await GrowAsync(log, 1_000);
        await log.SignHeadAsync(key);
        using var probe = new ActaRouteProbe(forum);
        var big = new JsonValue.Object([new("body", new JsonValue.String(new string('x', 32 * 1024)))]);

        async Task Slab(int count) { for (var i = 0; i < count; i++) await log.AppendAsync("slab:" + i.ToString(CultureInfo.InvariantCulture), "test.slab", big); }
        await Slab(10);
        await using (var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build())
        {
            await using var vacuum = source.CreateCommand("VACUUM (ANALYZE) events, acta_nodes");
            _ = await vacuum.ExecuteNonQueryAsync(Ct);
        }

        var routes = new (string Name, string Path, int Nodes)[]
        {
            ("head", "/v1/log/head", 0), ("jwks", "/v1/log/jwks", 0), ("proof", "/v1/log/proof/500", 1), ("consistency", "/v1/log/consistency?from=100&to=900", 1), ("entries", "/v1/log/entries/500", 1),
        };

        var small = new Dictionary<string, (double EventTuples, double NodeEntries, long EventSeqScans, long NodeSeqScans, Outcome Last)>();
        var smallRows = await log.CountAsync();
        await SettleAsync(probe, routes.Select(r => r.Path));
        foreach (var r in routes) small[r.Name] = await MeasureAsync(probe, r.Path, 4);

        await GrowAsync(log, 25_000);
        await Slab(10);
        await using (var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build())
        {
            await using var vacuum = source.CreateCommand("VACUUM (ANALYZE) events, acta_nodes");
            _ = await vacuum.ExecuteNonQueryAsync(Ct);
        }

        var bigRows = await log.CountAsync();
        await SettleAsync(probe, routes.Select(r => r.Path));
        var ratio = Math.Log2(bigRows) / Math.Log2(smallRows);
        var manifest = await log.ManifestAsync();
        foreach (var (name, path, nodes) in routes)
        {
            var large = await MeasureAsync(probe, path, 4);
            var s = small[name];
            TestContext.Current.TestOutputHelper?.WriteLine($"AR8 {name}: events tuples {s.EventTuples} -> {large.EventTuples}, node entries {s.NodeEntries} -> {large.NodeEntries}, seq scans (events, nodes) at {bigRows}: {large.EventSeqScans}, {large.NodeSeqScans}");

            Assert.Equal(200, large.Last.Status);
            Assert.True(large.Last.Whole == 0 && large.Last.Report is { NodesFellBack: 0, LeafPasses: 0 }, $"{name}: not served from the plan");
            Assert.Equal(nodes, large.Last.Report!.NodeStatements);
            if (nodes == 0) Assert.True(large.NodeEntries <= small[name].NodeEntries + 6, $"{name}: node entries {s.NodeEntries} -> {large.NodeEntries}");
            if (nodes == 1) Assert.True(large.Last.Report!.KeysRead <= 2 * 63 * 2, $"{name}: {large.Last.Report!.KeysRead} node keys");

            // Rows: the heads, the key rows and at most one entry, whatever the size of the log (a slack of 3 for a statement's own bookkeeping).
            var expectedRows = manifest.Heads + manifest.LogKeys + manifest.DeclarationKeys + manifest.OperatorKeys + 1 + 3;
            Assert.True(large.EventTuples <= expectedRows, $"{name}: {large.EventTuples} heap tuples of events for {manifest.Heads} heads and {manifest.LogKeys} keys");
            Assert.True(large.EventTuples <= s.EventTuples + 3, $"{name}: events tuples grew from {s.EventTuples} to {large.EventTuples} with the log");

            // Node entries: at most the ratio of the logarithms of the sizes (the O(log n) probe that is not a timing), and the plan names no sequential scan of either table.
            Assert.True(large.NodeEntries <= s.NodeEntries * (ratio + 0.25) + 4, $"{name}: node entries {s.NodeEntries} -> {large.NodeEntries}, ratio of logarithms {ratio:0.00}");
            Assert.Equal(0, large.EventSeqScans);
            Assert.Equal(0, large.NodeSeqScans);
        }

        Assert.True(small["proof"].NodeEntries > 0 && small["entries"].EventTuples > 0, "the counters never moved: the probe is vacuous");
    }
}
