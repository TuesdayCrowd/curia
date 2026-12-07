using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Client;
using Curia.Domain.Acta;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR12 and AR14 (errata G91, R6.73, R14.19): the documents of the five routes, served from the stored nodes, are what the independent verifier and the reference client read. The same documents are asked of the route and of
/// today's whole-log handler (the oracle), written to files, and handed to <c>curia-testis log head</c>, <c>inclusion</c> and <c>consistency</c> (written without this solution's code) and to <c>Curia.Client</c>'s parsers: the
/// exit codes and verdicts must be 0 and must be the same, the roots must be the ones the head signed, and a changed byte must be refused (the control, so a verifier that said yes to anything is red).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesVerifiersTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Documents(string Head1, string Head2, string Jwks, List<(long Index, string Entry, string Proof, string ProofAtFirst)> Leaves, string Consistency, long FirstSize, long SecondSize);

    /// <summary>The documents of one side (the route or the oracle) for the scene, asked of the same log.</summary>
    private static async Task<Documents> CollectAsync(HttpClient client, long first, long second, long[] indexes)
    {
        async Task<string> Get(string path)
        {
            var (status, body) = await GetAsync(client, path, Ct);
            Assert.True(status == 200, $"{path}: {status} {body}");
            return body;
        }

        var leaves = new List<(long, string, string, string)>();
        foreach (var index in indexes)
            leaves.Add((index, await Get($"/v1/log/entries/{Q(index)}"), await Get($"/v1/log/proof/{Q(index)}"), index < first ? await Get($"/v1/log/proof/{Q(index)}?tree_size={Q(first)}") : string.Empty));
        return new Documents(string.Empty, await Get("/v1/log/head"), await Get("/v1/log/jwks"), leaves, await Get($"/v1/log/consistency?from={Q(first)}&to={Q(second)}"), first, second);
    }

    private static (int Code, string Out) Run(string verifier, string arguments)
    {
        var (code, stdout, stderr) = TestisBinary.Run(verifier, arguments);
        return (code, stdout + "|" + stderr);
    }

    private static async Task<string> WriteAsync(string dir, string name, string body)
    {
        var path = Path.Combine(dir, name);
        await File.WriteAllTextAsync(path, body, Ct);
        return path;
    }

    [Fact]
    public async Task AR12_AR14_TheIndependentVerifierAndTheReferenceClientReadTheDocumentsFromNodesAsTheyReadTodays()
    {
        var log = new ActaLogBuilder(forum, Ct);
        using var probe = new ActaRouteProbe(forum);
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);
        await log.BurnAsync(2);
        await log.FillAsync(40);
        await log.SignHeadAsync(key);
        var first = await log.CountAsync() - 1;
        var firstHead = await probe.AskAsync("/v1/log/head", Ct);
        Assert.Equal(firstHead.OracleBody, firstHead.Body);
        await log.FillAsync(23);
        await log.SignHeadAsync(key);
        var second = await log.CountAsync() - 1;

        var indexes = new[] { 0L, 1, 10, first - 1, first + 3, second - 1 };
        var routeDocs = await CollectAsync(probe.Route, first, second, indexes);
        var oracleDocs = await CollectAsync(probe.Oracle, first, second, indexes);
        Assert.Equal(oracleDocs.Head2, routeDocs.Head2);
        Assert.Equal(oracleDocs.Jwks, routeDocs.Jwks);
        Assert.Equal(oracleDocs.Consistency, routeDocs.Consistency);

        var verifier = TestisBinary.Locate();
        var results = new Dictionary<string, List<(int Code, string Out)>>();
        var dir = Directory.CreateTempSubdirectory("curia-ar12-").FullName;
        try
        {
            foreach (var (label, docs) in new[] { ("route", routeDocs), ("today", oracleDocs) })
            {
                var d = Path.Combine(dir, label);
                Directory.CreateDirectory(d);
                var head1 = await WriteAsync(d, "head1.json", firstHead.Body);
                var head2 = await WriteAsync(d, "head2.json", docs.Head2);
                var jwks = await WriteAsync(d, "jwks.json", docs.Jwks);
                var outcomes = new List<(int, string)>
                {
                    Run(verifier, $"log head --head \"{head2}\" --log-jwks \"{jwks}\""),
                    Run(verifier, $"log head --head \"{head1}\" --log-jwks \"{jwks}\""),
                    Run(verifier, $"log consistency --proof \"{await WriteAsync(d, "consistency.json", docs.Consistency)}\" --from-head \"{head1}\" --to-head \"{head2}\" --log-jwks \"{jwks}\""),
                };

                foreach (var (index, entry, proof, proofAtFirst) in docs.Leaves)
                {
                    var entryPath = await WriteAsync(d, $"entry-{index}.json", entry);
                    outcomes.Add(Run(verifier, $"log inclusion --entry \"{entryPath}\" --proof \"{await WriteAsync(d, $"proof-{index}.json", proof)}\" --head \"{head2}\" --log-jwks \"{jwks}\""));
                    if (proofAtFirst.Length > 0)
                        outcomes.Add(Run(verifier, $"log inclusion --entry \"{entryPath}\" --proof \"{await WriteAsync(d, $"proof-first-{index}.json", proofAtFirst)}\" --head \"{head1}\" --log-jwks \"{jwks}\""));
                }

                results[label] = outcomes;
            }

            // Every verdict is a yes, and the two sides' verdicts and printed roots are the same.
            Assert.True(results["route"].Count >= 12, "the verifier ran too few times to mean anything");
            for (var i = 0; i < results["route"].Count; i++)
            {
                Assert.True(results["route"][i].Code == 0, $"curia-testis refused a document from nodes (run {i}): {results["route"][i].Out}");
                Assert.Equal(results["today"][i], results["route"][i]);
            }

            // The control: one hex digit of a served audit path changed, and the verifier refuses what it accepted.
            var proofBody = routeDocs.Leaves[2].Proof;
            using var parsed = JsonDocument.Parse(proofBody);
            var firstStep = parsed.RootElement.GetProperty("audit_path")[0].GetString()!;
            var changed = firstStep[..^1] + (firstStep[^1] == '0' ? '1' : '0');
            var tampered = proofBody.Replace(firstStep, changed, StringComparison.Ordinal);
            Assert.NotEqual(proofBody, tampered);
            var rejected = Run(verifier, $"log inclusion --entry \"{Path.Combine(dir, "route", "entry-10.json")}\" --proof \"{await WriteAsync(dir, "tampered.json", tampered)}\" --head \"{Path.Combine(dir, "route", "head2.json")}\" --log-jwks \"{Path.Combine(dir, "route", "jwks.json")}\"");
            Assert.Equal(1, rejected.Code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        // AR14: the reference client's parsers read the same documents from the route as from today's handler, and the proof is the one it verifies.
        var http = new ForumClient(probe.Route, probe.Route.BaseAddress!);
        var viaRoute = await ReadAllAsync(new ForumClient(probe.Route, probe.Route.BaseAddress!), first, second, 10);
        var viaToday = await ReadAllAsync(new ForumClient(probe.Oracle, probe.Oracle.BaseAddress!), first, second, 10);
        _ = http;
        Assert.Equal(viaToday, viaRoute);
        Assert.Contains($"tree={second}", viaRoute, StringComparison.Ordinal);
    }

    private static async Task<string> ReadAllAsync(ForumClient client, long first, long second, long index)
    {
        var head = await client.GetLogHeadAsync(Ct);
        Assert.True(head.TryGetValue(out var h, out var headRefusal), headRefusal?.Summary);
        var proof = await client.GetInclusionProofAsync(index, null, Ct);
        Assert.True(proof.TryGetValue(out var p, out var proofRefusal), proofRefusal?.Summary);
        var consistency = await client.GetConsistencyProofAsync(first, second, Ct);
        Assert.True(consistency.TryGetValue(out var c, out var consistencyRefusal), consistencyRefusal?.Summary);
        var entry = await client.GetLogEntryAsync(index, Ct);
        Assert.True(entry.TryGetValue(out var e, out var entryRefusal), entryRefusal?.Summary);
        var keys = await client.GetLogJwksAsync(Ct);
        Assert.True(keys.TryGetValue(out var k, out var keysRefusal), keysRefusal?.Summary);
        return $"tree={h!.TreeSize} root={h.RootHash} kid={h.Kid} idx={h.LogIndex} valid={h.ForumClaimsSignatureValid} cur={h.CurrentTreeSize} | proof {p!.LogIndex}/{p.TreeSize} {p.LeafHash} {string.Join(',', p.AuditPath)} {p.RootHash} {p.HeadSigned} | cons {c!.FromSize}/{c.ToSize} {c.FromRoot} {c.ToRoot} {string.Join(',', c.Path)} | entry {e!.LogIndex} {e.LeafHash} | keys {k!.Keys.Length}";
    }
}
