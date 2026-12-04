using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Canon.Acta;
using Curia.OperatorTool;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR4's last class and AR15 (errata G91, R6.73, R6.74 and non-properties (a) and (c)). A node corrupted <i>consistently</i> (the node and every perfect node above it, so the root the nodes give is the corrupted one) over rows
/// newer than the latest signed head is not seen by any check a route has: it is served, from the nodes, and the test says that and what does find it (<c>sign-head</c> refuses, and the signed head that comes after it
/// refutes the served proof for the independent verifier). A row whose leaf cannot be computed makes today's handler answer 500 on every route and makes a route that does not read it answer 200: the one place the answers
/// differ, which is the intended change and not a tolerance.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements; the numbers are integers this test chose.")]
public sealed class ActaRoutesConsistentCorruptionTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string LogKeyPem = LogSigningKey.GeneratePem();

    private async Task<int> SignHeadAsync()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        return await OperatorCommands.RunAsync(
            ["sign-head", "--by", "ops"], forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct, readLogSigningKeyPem: () => LogKeyPem);
    }

    [Fact]
    public async Task AR4_AConsistentlyCorruptedNodeOverRowsNewerThanTheLatestHeadIsServedAndTheAuditAndTheNextHeadAreWhatFindIt()
    {
        var log = new ActaLogBuilder(forum, Ct);
        await log.FillAsync(30);
        Assert.Equal(ExitCode.Ok, await SignHeadAsync());                        // a signed head over the honest log: the control that sign-head signs here
        var @base = await log.CountAsync();
        var a = (@base + 7) / 8 * 8;                                             // an aligned block of four leaves, newer than the head, which is a peak of the tree of size a + 4
        await log.FillAsync(checked((int)(a + 4 - @base)));
        var treeSize = await log.CountAsync();
        Assert.Equal(a + 4, treeSize);

        using var probe = new ActaRouteProbe(forum);
        var before = await probe.AskAsync($"/v1/log/proof/{Q(a)}?tree_size={Q(treeSize)}", Ct);
        Assert.Equal(before.OracleBody, before.Body);
        Assert.Equal(0, before.Report!.NodesFellBack);

        // The node of the leaf beside the proven one, its parent and the peak above them: each is changed to what the nodes below it hash to, so the proof and the root agree with each other.
        var leaf = (await ActaRoutesFallBackTests.NodeHashAsync(forum, 0, a, Ct))!;
        var sibling = (await ActaRoutesFallBackTests.NodeHashAsync(forum, 0, a + 1, Ct))!;
        var uncle = (await ActaRoutesFallBackTests.NodeHashAsync(forum, 1, a / 2 + 1, Ct))!;
        var parent = (await ActaRoutesFallBackTests.NodeHashAsync(forum, 1, a / 2, Ct))!;
        var peak = (await ActaRoutesFallBackTests.NodeHashAsync(forum, 2, a / 4, Ct))!;
        var plantedSibling = ActaRoutesFallBackTests.Flipped(sibling);
        var plantedParent = MerkleTree.NodeHash(leaf, plantedSibling).ToArray();
        var plantedPeak = MerkleTree.NodeHash(plantedParent, uncle).ToArray();
        await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 0, a + 1, plantedSibling, Ct);
        await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 1, a / 2, plantedParent, Ct);
        await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 2, a / 4, plantedPeak, Ct);

        string servedProof;
        try
        {
            var o = await probe.AskAsync($"/v1/log/proof/{Q(a)}?tree_size={Q(treeSize)}", Ct);

            // What is true and is said (non-property (a)): no check sees it, so the route serves the corrupted proof from the nodes and does not fall back; today's handler (the stored leaves) serves another root.
            Assert.Equal(200, o.Status);
            Assert.Equal(0, o.Report!.NodesFellBack);
            Assert.Equal(0, o.Whole);
            Assert.NotEqual(o.OracleBody, o.Body);
            using var served = JsonDocument.Parse(o.Body);
            using var today = JsonDocument.Parse(o.OracleBody);
            Assert.NotEqual(today.RootElement.GetProperty("root_hash").GetString(), served.RootElement.GetProperty("root_hash").GetString());
            servedProof = o.Body;

            // The proof of an older leaf, against the head's own size, is untouched: the head's size is checked against the head's root.
            var older = await probe.AskAsync("/v1/log/proof/10", Ct);
            Assert.Equal(older.OracleBody, older.Body);

            // What finds it: the signer recomputes before it signs, and refuses.
            Assert.NotEqual(ExitCode.Ok, await SignHeadAsync());
        }
        finally
        {
            await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 0, a + 1, sibling, Ct);
            await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 1, a / 2, parent, Ct);
            await ActaRoutesFallBackTests.SetNodeHashAsync(forum, 2, a / 4, peak, Ct);
        }

        // With the table honest the signer signs a head over the size, and the proof the route served is one the independent verifier rejects against it.
        Assert.Equal(ExitCode.Ok, await SignHeadAsync());
        var verifier = TestisBinary.Locate();
        var dir = Directory.CreateTempSubdirectory("curia-ar4-").FullName;
        try
        {
            var headPath = Path.Combine(dir, "head.json");
            var jwksPath = Path.Combine(dir, "jwks.json");
            var entryPath = Path.Combine(dir, "entry.json");
            var proofPath = Path.Combine(dir, "proof.json");
            await File.WriteAllTextAsync(headPath, (await GetAsync(probe.Route, "/v1/log/head", Ct)).Body, Ct);
            await File.WriteAllTextAsync(jwksPath, (await GetAsync(probe.Route, "/v1/log/jwks", Ct)).Body, Ct);
            await File.WriteAllTextAsync(entryPath, (await GetAsync(probe.Route, $"/v1/log/entries/{Q(a)}", Ct)).Body, Ct);
            await File.WriteAllTextAsync(proofPath, servedProof, Ct);
            var (code, _, failure) = TestisBinary.Run(verifier, $"log inclusion --entry \"{entryPath}\" --proof \"{proofPath}\" --head \"{headPath}\" --log-jwks \"{jwksPath}\"");
            Assert.True(code == 1, $"the verifier did not refuse the corrupted proof (exit {code}): {failure}");

            // The same call over the honest proof of the same leaf and size is a yes: the refusal is the corruption's.
            var honest = await probe.AskAsync($"/v1/log/proof/{Q(a)}?tree_size={Q(treeSize)}", Ct);
            Assert.Equal(honest.OracleBody, honest.Body);
            await File.WriteAllTextAsync(proofPath, honest.Body, Ct);
            var (okCode, _, okFailure) = TestisBinary.Run(verifier, $"log inclusion --entry \"{entryPath}\" --proof \"{proofPath}\" --head \"{headPath}\" --log-jwks \"{jwksPath}\"");
            Assert.True(okCode == 0, okFailure);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>AR15 (errata G91, R6.74, non-property (c)): the one place a route's answer differs from today's, labelled.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements.")]
public sealed class ActaRoutesUncomputableLeafTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AR15_ARowWhoseLeafCannotBeComputedIsTheAuditsFindingAndNotTheRoutes_TheIntendedChange()
    {
        var (log, probe, _) = await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);
        using var _p = probe;

        // The planted row: rank 10, its stored leaf absent and its payload a number no double holds, which the canonical form refuses, written by the database owner behind the Forum's back. Nothing the Forum writes can produce it:
        // an append computes the leaf before it inserts.
        await log.OwnerAsync("ALTER TABLE events DISABLE TRIGGER USER");
        await log.OwnerAsync("UPDATE events SET payload = '{\"n\": 1e400}'::jsonb, leaf_hash = NULL WHERE seq = (SELECT seq FROM acta_nodes WHERE level = 0 AND idx = 10)");
        await log.OwnerAsync("ALTER TABLE events ENABLE TRIGGER USER");

        string[] notReadingTheRow = ["/v1/log/head", "/v1/log/jwks", "/v1/log/proof/3", "/v1/log/proof/20", "/v1/log/consistency?from=3&to=30", "/v1/log/entries/3", "/v1/log/entries/30"];
        string[] readingTheRow = ["/v1/log/proof/10", "/v1/log/entries/10"];

        foreach (var path in notReadingTheRow)
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.True(o.OracleStatus == 500, $"{path}: today's handler answered {o.OracleStatus}: the plant does not make the fold fail, so the probe is vacuous");
            Assert.True(o.Status == 200, $"{path}: the route answered {o.Status} {o.Body}");
            Assert.Equal(0, o.Whole);
            Assert.Equal(0, o.Report!.NodesFellBack);
        }

        // A route that reads the row recomputes its leaf, cannot, and answers as today's handler does: the failure is the row's.
        foreach (var path in readingTheRow)
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(500, o.OracleStatus);
            Assert.Equal(o.OracleStatus, o.Status);
            Assert.Equal(o.OracleBody, o.Body);
        }
    }
}

/// <summary>H2(d), rows with no stored leaf (errata G91): a log from before db/0007, whose rows carry no <c>leaf_hash</c>. The route hashes the row it serves (the leaf is the row's, never the column's) and serves today's bytes from the nodes.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Constant statements.")]
public sealed class ActaRoutesNoStoredLeafTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AR1_ARowWithNoStoredLeafIsServedFromTheNodesAndTheRowsOwnHash()
    {
        var (log, probe, _) = await ActaRoutesFallBackTests.BuildSceneAsync(forum, Ct);
        using var _p = probe;
        await log.OwnerAsync("ALTER TABLE events DISABLE TRIGGER USER");
        await log.OwnerAsync("UPDATE events SET leaf_hash = NULL WHERE seq IN (SELECT seq FROM acta_nodes WHERE level = 0 AND idx BETWEEN 5 AND 12)");
        await log.OwnerAsync("ALTER TABLE events ENABLE TRIGGER USER");
        var manifest = await log.ManifestAsync();
        Assert.Equal(8, manifest.RowsWithoutLeaf);

        foreach (var path in new[] { "/v1/log/entries/7", "/v1/log/proof/7", "/v1/log/proof/7?tree_size=40", "/v1/log/consistency?from=3&to=30", "/v1/log/head", "/v1/log/jwks", "/v1/log/entries/20" })
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(o.OracleStatus, o.Status);
            Assert.Equal(o.OracleBody, o.Body);
            Assert.Equal(0, o.Whole);
            Assert.Equal(0, o.Report!.NodesFellBack);
            if (path.Contains('7', StringComparison.Ordinal) && !path.Contains("consistency", StringComparison.Ordinal))
                Assert.True(o.Report.LeavesRecomputed > 0, $"{path}: the leaf of a row with no stored leaf was not hashed from the row");
        }
    }
}
