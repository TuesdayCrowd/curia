using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Acta;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR1 above 97 (errata G91, H2(b), R14.19): every 2^k - 1, 2^k, 2^k + 1 from 127 to 4097, 3 * 2^k + 1 and 25,001 log entries, behind burnt runs and with signed heads at some of them. At these sizes every index is too many requests,
/// so the first, last, every power of two and its neighbours, the extremes and 64 seeded random indexes and pairs are asked of the route and of today's handler (the oracle); the bytes, the status and the counters of AR1 are
/// held, and the log's manifest is counted from the table (a class the builder meant to write and did not fails the test).
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded sample of indexes and sizes, so the run is repeatable; nothing here is a secret.")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesLargerSizesTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task CompareSampledAsync(ActaRouteProbe probe, long n, int seed, int random)
    {
        var rng = new Random(seed);
        var paths = new List<(string Route, string Path)> { ("head", "/v1/log/head"), ("jwks", "/v1/log/jwks") };

        var indexes = new SortedSet<long> { -1, 0, 1, n - 2, n - 1, n, n + 1, long.MinValue, long.MaxValue };
        for (long p = 1; p <= n + 1; p *= 2) { indexes.Add(p - 1); indexes.Add(p); indexes.Add(p + 1); }
        for (var i = 0; i < random; i++) indexes.Add(rng.NextInt64(0, n));
        foreach (var i in indexes)
        {
            paths.Add(("entries", $"/v1/log/entries/{Q(i)}"));
            paths.Add(("proof", $"/v1/log/proof/{Q(i)}"));
        }

        var sizes = new SortedSet<long> { 0, -1, 1, 2, n - 1, n, n + 1, long.MaxValue };
        for (long p = 1; p <= n + 1; p *= 2) { sizes.Add(p - 1); sizes.Add(p); sizes.Add(p + 1); }
        for (var i = 0; i < random; i++) sizes.Add(rng.NextInt64(1, n + 1));
        foreach (var i in new[] { 0L, n / 2, n - 1, n, -1 })
            foreach (var t in sizes.Where(s => s <= n + 1 || s == long.MaxValue).OrderBy(_ => rng.Next()).Take(random))
                paths.Add(("proof", $"/v1/log/proof/{Q(i)}?tree_size={Q(t)}"));

        var shortList = new SortedSet<long> { 0, 1, 2, n - 1, n, n + 1, -1, long.MaxValue };
        for (long p = 1; p <= n + 1; p *= 2) { shortList.Add(p - 1); shortList.Add(p); shortList.Add(p + 1); }
        foreach (var from in shortList)
        {
            paths.Add(("consistency", $"/v1/log/consistency?from={Q(from)}"));
            foreach (var to in shortList.Where(_ => rng.Next(4) == 0).Append(n)) paths.Add(("consistency", $"/v1/log/consistency?from={Q(from)}&to={Q(to)}"));
        }

        for (var i = 0; i < random; i++)
        {
            var from = rng.NextInt64(1, n + 1);
            paths.Add(("consistency", $"/v1/log/consistency?from={Q(from)}&to={Q(rng.NextInt64(from, n + 1))}"));
        }

        var served = 0;
        foreach (var (route, path) in paths.Distinct())
        {
            var o = await probe.AskAsync(path, Ct);
            var what = $"n={n} {path}";
            ActaRoutesNodesTests.AssertSameAsToday(what, o);
            var nodeStatements = o.Status == 200 && route is "proof" or "entries" or "consistency" ? 1 : 0;
            ActaRoutesNodesTests.AssertServedFromThePlan(what, o, nodeStatements, positioned: true);
            if (o.Status == 200) served++;
        }

        Assert.True(served > 30, $"n={n}: only {served} requests were answered 200: the comparison is thin");
    }

    [Fact]
    public async Task AR1_TheRoutesServeTodaysBytesFor127To4097AndThreeTimesAPowerOfTwoPlusOneEntries()
    {
        using var probe = new ActaRouteProbe(forum);
        var log = new ActaLogBuilder(forum, Ct);
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);
        await log.BurnAsync(1);

        var targets = new SortedSet<long>();
        for (var k = 7; k <= 12; k++)
        {
            var p = 1L << k;
            targets.Add(p - 1);
            targets.Add(p);
            targets.Add(p + 1);
        }

        for (var k = 6; k <= 10; k++) targets.Add(3 * (1L << k) + 1);

        var headAt = new HashSet<long> { 255, 1025, 3073 };
        var compared = 0;
        foreach (var target in targets)
        {
            var count = await log.CountAsync();
            if (count < target)
            {
                if (target % 4 == 0) await log.BurnAsync(2);
                await log.FillAsync(checked((int)(target - count)));
            }

            // The head at a size is signed after the comparison at it and read by the ones after.
            await CompareSampledAsync(probe, await log.CountAsync(), seed: (int)target, random: target > 2000 ? 12 : 24);
            compared++;
            if (headAt.Contains(target)) await log.SignHeadAsync(key);
        }

        Assert.True(compared >= 23, $"compared {compared} sizes");
        var manifest = await log.ManifestAsync();
        Assert.True(manifest.Heads == 3 && manifest.LogKeys == 1 && manifest.SeqGaps >= 1, $"a class of the log was not written: {manifest}");
        Assert.True(manifest.Nodes >= manifest.Rows, $"the table does not cover the log: {manifest}");
    }
}

/// <summary>AR1 at 25,001 entries (errata G91, H2(b)): a log of its own, so the count is the size.</summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seeded sample of indexes and sizes, so the run is repeatable; nothing here is a secret.")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesTwentyFiveThousandTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AR1_TheRoutesServeTodaysBytesAtTwentyFiveThousandAndOneEntries()
    {
        using var probe = new ActaRouteProbe(forum);
        var log = new ActaLogBuilder(forum, Ct);
        var key = ActaLogBuilder.NewKey();
        await log.PublishKeyAsync(LogEntries.KeyType, key);
        await log.BurnAsync(100);
        await log.FillAsync(12_000);
        await log.SignHeadAsync(key);
        await log.FillAsync(25_001 - 1 - 12_000 - 1);
        Assert.Equal(25_001, await log.CountAsync());
        await ActaRoutesLargerSizesTests.CompareSampledAsync(probe, 25_001, seed: 25_001, random: 6);
        var manifest = await log.ManifestAsync();
        Assert.True(manifest.Rows == 25_001 && manifest.Heads == 1 && manifest.SeqGaps >= 100 && manifest.Nodes >= manifest.Rows, $"{manifest}");
    }
}
