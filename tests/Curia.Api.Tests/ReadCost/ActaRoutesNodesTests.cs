using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Reads;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR1 (errata G91, R6.73, R6.74, R14.19): each of the five Acta routes serves the bytes today's handler serves, for the same snapshot, from the plan's own reads and not from the whole log. The oracle is today's handler (the
/// route's whole-log fall-back, run by a host whose plan reader always abandons); the route host's own counters assert, for every request, that no whole-log read was made, that one plan was read, that <c>head</c> and <c>jwks</c>
/// read no node and that <c>proof</c>, <c>consistency</c> and <c>entries</c> read exactly one node statement when they answer a leaf of this log and none when they refuse (the vacuity trap: the fall-back is today's handler, so every
/// equivalence is green on a build that never reads a node, and only the counters are red).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesNodesTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static void AssertSameAsToday(string what, Outcome o)
    {
        Assert.True(o.Status == o.OracleStatus, $"{what}: the route answered {o.Status}, today's handler {o.OracleStatus}");
        Assert.True(o.Body == o.OracleBody, $"{what}: the bytes differ\nroute:  {o.Body}\ntoday:  {o.OracleBody}");
    }

    /// <summary>The counters of a request served from the plan: no whole-log read, one plan, one report, no leaf pass and no fall-back.</summary>
    internal static void AssertServedFromThePlan(string what, Outcome o, int nodeStatements, bool positioned)
    {
        Assert.True(o.Whole == 0, $"{what}: read the log whole {o.Whole} time(s)");
        Assert.True(o.Plans == 1 && o.Reports == 1, $"{what}: {o.Plans} plan(s) read, {o.Reports} report(s)");
        var r = o.Report!;
        Assert.True(r.NodesFellBack == 0, $"{what}: fell back ({r.FallbackReason})");
        Assert.True(r.LeafPasses == 0, $"{what}: made {r.LeafPasses} leaf pass(es)");
        Assert.True(r.NodeStatements == nodeStatements, $"{what}: {r.NodeStatements} node statement(s), expected {nodeStatements}");
        if (positioned) Assert.True(r.PositionStatements >= 1, $"{what}: made no position statement");
    }

    private static async Task CompareAsync(ActaRouteProbe probe, long n, bool heavy)
    {
        var paths = new List<(string Route, string Path)>();
        paths.Add(("head", "/v1/log/head"));
        paths.Add(("jwks", "/v1/log/jwks"));

        // Every index (to 130) for entries and the default proof; the extremes besides.
        var indexes = new SortedSet<long> { -1, 0, n - 1, n, n + 1, long.MinValue, long.MaxValue };
        for (long i = 0; i < n; i++) indexes.Add(i);
        foreach (var i in indexes)
        {
            paths.Add(("entries", $"/v1/log/entries/{Q(i)}"));
            paths.Add(("proof", $"/v1/log/proof/{Q(i)}"));
        }

        // tree_size: every size for small logs; for the rest the first, last, powers of two and their neighbours and the extremes.
        var treeSizes = new SortedSet<long> { 0, -1, n - 1, n, n + 1, long.MaxValue };
        for (long p = 1; p <= n + 1; p *= 2) { treeSizes.Add(p - 1); treeSizes.Add(p); treeSizes.Add(p + 1); }
        if (n <= 12) for (long t = 0; t <= n + 1; t++) treeSizes.Add(t);
        var probeIndexes = n <= 12 ? indexes.Where(i => i >= -1 && i <= n + 1) : new[] { 0L, 1, n / 2, n - 1, n, long.MaxValue }.Where(i => i >= 0 || i == -1);
        foreach (var i in probeIndexes)
            foreach (var t in treeSizes)
                paths.Add(("proof", $"/v1/log/proof/{Q(i)}?tree_size={Q(t)}"));

        // Consistency: every (from, to) for small logs (and to absent); a sample above.
        var sizes = new SortedSet<long> { 0, -1, 1, n - 1, n, n + 1, long.MaxValue };
        for (long p = 1; p <= n + 1; p *= 2) { sizes.Add(p - 1); sizes.Add(p); sizes.Add(p + 1); }
        if (n <= (heavy ? 40 : 12)) for (long t = 0; t <= n + 1; t++) sizes.Add(t);
        foreach (var from in sizes)
        {
            paths.Add(("consistency", $"/v1/log/consistency?from={Q(from)}"));
            foreach (var to in sizes) paths.Add(("consistency", $"/v1/log/consistency?from={Q(from)}&to={Q(to)}"));
        }

        var served = 0;
        foreach (var (route, path) in paths)
        {
            var o = await probe.AskAsync(path, Ct);
            var what = $"n={n} {path}";
            AssertSameAsToday(what, o);
            var nodeStatements = o.Status == 200 && route is "proof" or "entries" or "consistency" ? 1 : 0;
            AssertServedFromThePlan(what, o, nodeStatements, positioned: n > 0);
            if (o.Status == 200) served++;
        }

        Assert.True(served > 0, $"n={n}: no request was answered 200: the comparison is vacuous");
    }

    [Fact]
    public async Task AR1_EveryRouteServesTodaysBytesForEveryParameterAndLogShapeFromThePlanAndNotTheWholeLog()
    {
        using var probe = new ActaRouteProbe(forum);
        var log = new ActaLogBuilder(forum, Ct);

        // n = 0: an empty log is not an unreadable one (head 404, proof 404, entries 404, consistency 400, jwks 200).
        Assert.Equal(0, await log.CountAsync());
        await CompareAsync(probe, 0, heavy: true);
        Assert.Equal(200, (await GetAsync(probe.Route, "/v1/log/jwks", Ct)).Status);
        Assert.Equal(404, (await GetAsync(probe.Route, "/v1/log/head", Ct)).Status);

        var key = ActaLogBuilder.NewKey();
        var second = ActaLogBuilder.NewKey();
        var unpublished = ActaLogBuilder.NewKey();
        var operatorKey = ActaLogBuilder.NewKey();
        var declarationKey = ActaLogBuilder.NewKey();
        var other = ActaLogBuilder.NewKey();

        // The schedule: a special row (a key of some class, a head) or a batch of filler rows after a burnt identity value, then every comparison at that size.
        async Task Step(Func<Task> act, bool heavy = false)
        {
            await act();
            await CompareAsync(probe, await log.CountAsync(), heavy);
        }

        Task Fill(int k) => log.FillAsync(k);
        async Task BurnThenFill(int burn, int k) { await log.BurnAsync(burn); await log.FillAsync(k); }

        await Step(() => BurnThenFill(1, 1), heavy: true);                                          // 1: a row after a burnt value
        await Step(() => log.PublishKeyAsync(LogEntries.KeyType, key), heavy: true);                // 2: the log key at rank 1
        await Step(() => log.SignHeadAsync(key, size: 2), heavy: true);                             // 3: a head at size 2, signed by the published key
        await Step(() => BurnThenFill(2, 1), heavy: true);                                          // 4: 2^k
        await Step(() => log.SignHeadAsync(key), heavy: true);                                      // 5: a head at size 4 (a head of the size the tree had)
        await Step(() => BurnThenFill(100, 2), heavy: true);                                        // 7: a run of 100 burnt values
        await Step(() => log.SignHeadAsync(key, size: 7), heavy: true);                             // 8: a head that is the last row
        await Step(() => log.SignHeadAsync(key, size: 7), heavy: true);                             // 9: two heads of one size
        await Step(() => Fill(3), heavy: true);                                                     // 12: a batch of 3
        await Step(() => log.PublishKeyAsync(LogEntries.KeyType, second, kid: key.Kid), heavy: true); // 13: a second log.key of one kid, another key (LastOrDefault matters)
        await Step(() => log.SignHeadAsync(key, size: 12), heavy: true);                            // 14: a head whose kid is repeated
        await Step(() => log.SignHeadAsync(unpublished), heavy: true);                              // 15: a head whose kid has no log.key
        await Step(() => log.PublishKeyAsync(LogEntries.OperatorKeyType, operatorKey), heavy: true); // 16: an operator key
        await Step(() => log.PublishKeyAsync(LogEntries.KeyType, operatorKey, kid: "alias-of-operator"), heavy: true); // 17: a log.key whose key an earlier operator key already is (OperatorKeyClass)
        await Step(() => log.PublishKeyAsync(LogEntries.OperatorKeyType, key, kid: "operator-of-log"), heavy: true);  // 18: an operator key whose key an earlier log key already is (FirstPublishedElsewhere)
        await Step(() => log.PublishKeyAsync(LogEntries.OperatorKeyType, other, kid: operatorKey.Kid), heavy: true); // 19: an operator key repeating a kid
        await Step(() => log.PublishKeyAsync(LogEntries.DeclarationKeyType, declarationKey), heavy: true);            // 20: a declaration key
        await Step(() => log.PublishKeyAsync(LogEntries.DeclarationKeyType, other, kid: key.Kid), heavy: true);       // 21: a declaration key sharing a kid with a log key
        await Step(() => log.PublishLooseKeyAsync(LogEntries.KeyType, "loose", new JsonValue.Object([new("anything", new JsonValue.String("at all"))])), heavy: true); // 22: passes ReadKey, not R6.62's closed form
        await Step(() => Fill(5), heavy: true);                                                     // 27: a batch of 5
        await Step(() => log.SignHeadAsync(key, size: 16), heavy: true);                            // 28: a head below the tree size, at 2^k
        await Step(() => Fill(4));                                                                  // 32
        await Step(() => log.SignHeadAsync(key, size: 33 - 1));                                     // 33: a head at 2^k - 1... of an earlier size
        await Step(() => Fill(8));                                                                  // 41: a batch of 8
        await Step(() => BurnThenFill(3, 24));                                                      // 65: 2^k + 1
        await Step(() => log.SignHeadAsync(key));                                                   // 66
        await Step(() => Fill(31));                                                                 // 97

        var manifest = await log.ManifestAsync();
        Assert.True(manifest.SeqGaps >= 100, $"the log burnt no run of 100 values: {manifest}");
        Assert.True(manifest.Heads >= 6 && manifest.LogKeys >= 3 && manifest.DeclarationKeys >= 2 && manifest.OperatorKeys >= 3, $"a class of the log was never written: {manifest}");
        Assert.True(manifest.Nodes >= manifest.Rows, $"the table does not cover the log: {manifest}");
        Assert.Equal(0, manifest.RowsWithoutLeaf);

        // The classes of the head and key rows, counted from the table's own rows (a generator that quietly stopped writing one leaves a count at zero and this red).
        Assert.True(await log.OwnerScalarAsync($"SELECT count(DISTINCT payload->'head'->>'tree_size') FROM events WHERE event_type = '{LogEntries.HeadType}'") >= 6, "fewer than six distinct head sizes");
        Assert.True(await log.OwnerScalarAsync($"SELECT count(*) FROM (SELECT 1 FROM events WHERE event_type = '{LogEntries.HeadType}' GROUP BY payload->'head'->>'tree_size' HAVING count(*) > 1) t") >= 1, "no two heads of one size");
        Assert.True(await log.OwnerScalarAsync($"SELECT count(*) FROM (SELECT 1 FROM events WHERE event_type = '{LogEntries.KeyType}' GROUP BY payload->>'kid' HAVING count(*) > 1) t") >= 1, "no log.key kid listed twice");
        Assert.True(await log.OwnerScalarAsync($"SELECT count(*) FROM events h WHERE h.event_type = '{LogEntries.HeadType}' AND NOT EXISTS (SELECT 1 FROM events k WHERE k.event_type = '{LogEntries.KeyType}' AND k.payload->>'kid' = h.payload->>'kid')") >= 1, "no head whose kid no log.key lists");
        Assert.True(await log.OwnerScalarAsync($"SELECT count(*) FROM events WHERE event_type = '{LogEntries.HeadType}' AND (payload->'head'->>'tree_size')::bigint < seq - 1") >= 1, "no head below the tree size of the moment");
    }
}
