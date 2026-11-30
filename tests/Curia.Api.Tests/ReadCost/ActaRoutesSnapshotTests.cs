using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR2 and AR22 (errata G91, R6.73, H3): one plan of an Acta route is one snapshot. A seam of the reader (<see cref="ActaNodeDiagnostics.Between"/>) is called between two of the plan's statements, and the probe commits, from
/// another connection and through the Forum's own store, an append, a signed head, a key and a moderation record at that point. The route's answer must be the answer of the log as it stood when the plan began (asked of today's
/// handler just before), and the next request must see the writes. A build that read the node statement (or the row statement) on a second connection would see the writes and go red (FAR5).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesSnapshotTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (string Path, bool ReadsNodes)[] Routes =
    [
        ("/v1/log/head", false),
        ("/v1/log/jwks", false),
        ("/v1/log/proof/10", true),
        ("/v1/log/consistency?from=3&to=30", true),
        ("/v1/log/entries/10", true),
    ];

    [Fact]
    public async Task AR2_ARouteAnswersTheLogAsItStoodAtTheSnapshotWhateverIsCommittedBetweenItsStatements()
    {
        var (log, probe, _) = await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);
        using var _p = probe;
        var fired = 0;

        foreach (var point in new[] { "after-positions", "after-rows", "after-nodes" })
        {
            foreach (var (path, readsNodes) in Routes)
            {
                // The log as it stands before the plan begins: what the whole-log handler answers now.
                var (oracleStatus, oracleBody) = await GetAsync(probe.Oracle, path, Ct);

                var hit = false;
                probe.Diagnostics.Between = async at =>
                {
                    if (at != point || hit) return;
                    hit = true;
                    await log.FillAsync(2);
                    await log.PublishKeyAsync(LogEntries.KeyType, ActaLogBuilder.NewKey());
                    await log.SignHeadAsync(ActaLogBuilder.NewKey());
                    await log.AppendAsync("moderation:ar2-" + Guid.NewGuid().ToString("N"), FlagProjector.ModerationAppliedType, new JsonValue.Object([new("note", new JsonValue.String("a withhold"))]));
                };

                Outcome o;
                try
                {
                    o = await probe.AskAsync(path, Ct, withOracle: false);
                }
                finally
                {
                    probe.Diagnostics.Between = null;
                }

                var reaches = point != "after-nodes" || readsNodes;
                Assert.True(hit == reaches, $"{point} {path}: the seam {(hit ? "fired" : "did not fire")}, expected {(reaches ? "to fire" : "not to")}");
                Assert.True(o.Status == oracleStatus && o.Body == oracleBody, $"{point} {path}: the route answered a log that moved under it\nroute:  {o.Status} {o.Body}\nsnapshot: {oracleStatus} {oracleBody}");
                Assert.Equal(0, o.Whole);
                Assert.Equal(0, o.Report!.NodesFellBack);
                if (hit) fired++;

                // The next request is a new snapshot and sees the writes.
                var next = await probe.AskAsync(path, Ct);
                Assert.Equal(next.OracleStatus, next.Status);
                Assert.Equal(next.OracleBody, next.Body);
            }
        }

        // Three points, five routes: 3 x 5 less the two routes that read no node at the third point.
        Assert.Equal(13, fired);
    }

    /// <summary>
    /// AR2 for what an append cannot show (a row and a perfect node never change by an append): between two statements the database owner changes the very rows and nodes the next statement reads. The route still answers the
    /// snapshot, counted as read from the plan (no fall-back, no whole-log read). A build that read its rank, row or node statement on a second connection would see the change and fall back (FAR5).
    /// </summary>
    [Fact]
    public async Task AR2_ARouteReadsItsRanksRowsAndNodesInTheSnapshotAndNotWhatAnOwnerChangesBetweenTheStatements()
    {
        var (log, probe, _) = await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);
        using var _p = probe;
        await log.OwnerAsync("CREATE TABLE nodes_copy AS SELECT * FROM acta_nodes");
        await log.OwnerAsync("CREATE TABLE row_copy AS SELECT seq, payload FROM events WHERE seq = (SELECT seq FROM acta_nodes WHERE level = 0 AND idx = 10)");

        (string Point, string Mutation, string Restore, string[] Paths)[] cases =
        [
            ("after-positions", "DELETE FROM acta_nodes WHERE level = 0 AND idx = 10", "INSERT INTO acta_nodes SELECT * FROM nodes_copy c WHERE NOT EXISTS (SELECT 1 FROM acta_nodes n WHERE n.level = c.level AND n.idx = c.idx)", ["/v1/log/proof/10", "/v1/log/entries/10"]),
            ("after-positions", "ALTER TABLE events DISABLE TRIGGER USER; UPDATE events SET payload = '{\"changed\": true}'::jsonb, leaf_hash = NULL WHERE seq = (SELECT seq FROM row_copy); ALTER TABLE events ENABLE TRIGGER USER",
                "ALTER TABLE events DISABLE TRIGGER USER; UPDATE events e SET payload = c.payload FROM row_copy c WHERE e.seq = c.seq; ALTER TABLE events ENABLE TRIGGER USER", ["/v1/log/entries/10", "/v1/log/proof/10"]),
            ("after-rows", "DELETE FROM acta_nodes WHERE level >= 1", "INSERT INTO acta_nodes SELECT * FROM nodes_copy c WHERE NOT EXISTS (SELECT 1 FROM acta_nodes n WHERE n.level = c.level AND n.idx = c.idx)", ["/v1/log/proof/10", "/v1/log/consistency?from=3&to=30"]),
        ];

        foreach (var (point, mutation, restore, paths) in cases)
        {
            foreach (var path in paths)
            {
                var (oracleStatus, oracleBody) = await GetAsync(probe.Oracle, path, Ct);
                var hit = false;
                probe.Diagnostics.Between = async at =>
                {
                    if (at != point || hit) return;
                    hit = true;
                    await log.OwnerAsync(mutation);
                };

                Outcome o;
                try
                {
                    o = await probe.AskAsync(path, Ct, withOracle: false);
                }
                finally
                {
                    probe.Diagnostics.Between = null;
                    await log.OwnerAsync(restore);
                }

                Assert.True(hit, $"{point} {path}: the seam did not fire");
                Assert.True(o.Status == oracleStatus && o.Body == oracleBody, $"{point} {path}: the route saw what changed under its snapshot\nroute:  {o.Status} {o.Body}\nsnapshot: {oracleStatus} {oracleBody}");
                Assert.Equal(0, o.Whole);
                Assert.True(o.Report!.NodesFellBack == 0, $"{point} {path}: fell back ({o.Report.FallbackReason}): a statement read outside the snapshot");
            }
        }

        await log.OwnerAsync("DROP TABLE nodes_copy");
        await log.OwnerAsync("DROP TABLE row_copy");
    }

    [Fact]
    public async Task AR22_ARequestAfterAnAppendIsAnsweredFromTheLogAfterIt_NoRouteKeepsWhatItReadBefore()
    {
        var (log, probe, _) = await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);
        using var _p = probe;
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);

        string[] paths = ["/v1/log/head", "/v1/log/jwks", "/v1/log/proof/10", "/v1/log/proof/3?tree_size=20", "/v1/log/consistency?from=3", "/v1/log/entries/10"];
        var seen = new Dictionary<string, string>();
        for (var round = 0; round < 3; round++)
        {
            foreach (var path in paths)
            {
                var o = await probe.AskAsync(path, Ct);
                Assert.Equal(o.OracleStatus, o.Status);
                Assert.Equal(o.OracleBody, o.Body);
                Assert.Equal(0, o.Whole);
                if (round > 0 && !path.Contains("tree_size", StringComparison.Ordinal) && !path.Contains("entries", StringComparison.Ordinal))
                    Assert.NotEqual(seen[path], o.Body);   // the log grew: a proof, a head or a consistency of the default size is a different document
                seen[path] = o.Body;
            }

            await log.FillAsync(3);
            await log.SignHeadAsync(key);
            await log.PublishKeyAsync(LogEntries.KeyType, ActaLogBuilder.NewKey());
        }
    }
}
