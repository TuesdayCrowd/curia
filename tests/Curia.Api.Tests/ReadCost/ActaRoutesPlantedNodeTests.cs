using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Curia.Domain.Acta;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>AR4: see <see cref="ActaRoutesFallBackTests"/>; its own class so that its log is its own.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; the numbers are integers this test chose.")]
public sealed class ActaRoutesPlantedNodeTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(ActaLogBuilder Log, ActaRouteProbe Probe, long HeadSize)> SceneAsync() => await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);

    private async Task<byte[]?> NodeHashAsync(int level, long idx) => await ActaRoutesFallBackTests.NodeHashAsync(forum, level, idx, Ct);

    private async Task SetNodeHashAsync(int level, long idx, byte[] hash) => await ActaRoutesFallBackTests.SetNodeHashAsync(forum, level, idx, hash, Ct);

    private static byte[] Flipped(byte[] hash) => ActaRoutesFallBackTests.Flipped(hash);

    [Fact]
    public async Task AR4_APlantedNodeAnyCheckCanSeeIsServedThroughTheFallBackAndNeverFromTheNodes()
    {
        var (log, probe, headSize) = await SceneAsync();
        using var _p = probe;
        Assert.True(headSize >= 40, "the head is the log as it stood: a proof of leaf 10 is against it");

        // Every node the proof of leaf 10 against the head's size names, changed in turn: the root the nodes give then differs from the head's (or the leaf from its column), and the route serves today's bytes through the fall-back.
        var request = ActaNodeRequest.ForAsk([], headSize + 1, new ActaAsk([], [(10, headSize)], [], []));
        Assert.NotNull(request);
        var planted = 0;
        foreach (var (level, index) in request.Keys)
        {
            var original = await NodeHashAsync(level, index);
            Assert.NotNull(original);
            await SetNodeHashAsync(level, index, Flipped(original));
            try
            {
                var o = await probe.AskAsync("/v1/log/proof/10", Ct);
                Assert.Equal(o.OracleBody, o.Body);
                Assert.True(o.Report!.NodesFellBack == 1 && (o.Report.FallbackReason ?? string.Empty).StartsWith("check-failed:", StringComparison.Ordinal), $"node ({level}, {index}): {o.Report.NodesFellBack} {o.Report.FallbackReason}");
                Assert.True(o.Whole >= 1);
                planted++;
            }
            finally
            {
                await SetNodeHashAsync(level, index, original);
            }
        }

        Assert.True(planted >= 5, $"the probe planted {planted} nodes: it is vacuous");

        // The level-0 node of the row of rank 10, for entries: the leaf the row hashes to is not the node.
        var leaf = (await NodeHashAsync(0, 10))!;
        await SetNodeHashAsync(0, 10, Flipped(leaf));
        var entry = await probe.AskAsync("/v1/log/entries/10", Ct);
        await SetNodeHashAsync(0, 10, leaf);
        Assert.Equal(entry.OracleBody, entry.Body);
        Assert.Equal(1, entry.Report!.NodesFellBack);
        Assert.Equal("check-failed:leaf", entry.Report.FallbackReason);

        // Check (f): a node of the consistency path that no root uses. The pair names no head's size, so the head-root check cannot see it and only VerifyConsistency can: at least one node of the path is seen by it alone.
        var consistencyRequest = ActaNodeRequest.ForAsk([], headSize + 1, new ActaAsk([], [], [(10, 30)], []));
        Assert.NotNull(consistencyRequest);
        var seenByConsistency = 0;
        foreach (var (level, index) in consistencyRequest.Keys)
        {
            var original = await NodeHashAsync(level, index);
            Assert.NotNull(original);
            await SetNodeHashAsync(level, index, Flipped(original));
            try
            {
                var o = await probe.AskAsync("/v1/log/consistency?from=10&to=30", Ct);
                // A node the roots and the path use alike (no check sees it, non-property (a)) is served; the ones a check sees fall back to today's bytes.
                if (o.Report!.NodesFellBack == 1) Assert.Equal(o.OracleBody, o.Body);
                if (o.Report.FallbackReason == "check-failed:consistency") seenByConsistency++;
            }
            finally
            {
                await SetNodeHashAsync(level, index, original);
            }
        }

        Assert.True(seenByConsistency >= 1, "no node of the consistency path was seen by VerifyConsistency alone: check (f) is not held");

        // A node of a head's size changed to what a head does not say: the consistency route's roots are checked against the head's.
        var headNode = await NodeHashAsync(5, 0);   // the first 32 leaves: part of every root over 33 or more leaves
        Assert.NotNull(headNode);
        await SetNodeHashAsync(5, 0, Flipped(headNode));
        var consistency = await probe.AskAsync($"/v1/log/consistency?from=10&to={Q(headSize)}", Ct);
        await SetNodeHashAsync(5, 0, headNode);
        Assert.Equal(consistency.OracleBody, consistency.Body);
        Assert.Equal(1, consistency.Report!.NodesFellBack);
        Assert.StartsWith("check-failed:", consistency.Report.FallbackReason, StringComparison.Ordinal);

        // Check (e): the stored leaf of the row and the node are changed together (the row's column and the node agree and neither is what the row hashes to). No other check sees it; the route serves what today's handler serves
        // (the column), by the fall-back, which is what makes (e) the one check that does not derive from the table.
        var column = Flipped(leaf);
        await log.OwnerAsync("ALTER TABLE events DISABLE TRIGGER USER");
        await using (var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build())
        {
            await using var plant = source.CreateCommand("UPDATE events SET leaf_hash = @h WHERE seq = (SELECT seq FROM acta_nodes WHERE level = 0 AND idx = 10)");
            plant.Parameters.AddWithValue("h", column);
            _ = await plant.ExecuteNonQueryAsync(Ct);
        }

        await log.OwnerAsync("ALTER TABLE events ENABLE TRIGGER USER");
        await SetNodeHashAsync(0, 10, column);
        var both = await probe.AskAsync("/v1/log/entries/10", Ct);
        Assert.Equal(1, both.Report!.NodesFellBack);
        Assert.Equal("check-failed:leaf-recomputed", both.Report.FallbackReason);
        Assert.Equal(both.OracleBody, both.Body);
    }
}
