using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Api.Tests.RestoreCheck;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// RRV1 to RRV9 (errata G122, R6.78, R12.24, R10.122): <c>curia-operator restore-repair</c> and <c>restore-obligations</c> over real databases. A log is a key row (index 0), five fillers, a head over six (index 6), three
/// fillers, a head over ten (index 10) and two fillers: thirteen rows, the latest head proving ten and the last three rows the tail. Every expectation is written from that construction (which row was altered or
/// removed and what must follow), never read back from the verb; the copies are made row by row from one source so they share one numbering, as copies of one Forum's log do.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RestoreRepairVerbTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Run(int Exit, string Out, string Err, string Dir);

    private static async Task<RestoreWorld> LogAsync()
    {
        var world = await RestoreWorld.CreateAsync();
        await world.FillAsync(5);
        await world.SignAsync();
        await world.FillAsync(3);
        await world.SignAsync();
        await world.FillAsync(2);
        return world;
    }

    /// <summary>Thirteen rows proven by a third head: the key, five fillers, a head over six (index 6), three fillers, a head over ten (index 10), two fillers, a head over thirteen (index 13) and one filler.</summary>
    private static async Task<RestoreWorld> ThreeHeadsAsync()
    {
        var world = await RestoreWorld.CreateAsync();
        await world.FillAsync(5);
        await world.SignAsync();
        await world.FillAsync(3);
        await world.SignAsync();
        await world.FillAsync(2);
        await world.SignAsync();
        await world.FillAsync(1);
        return world;
    }

    /// <summary>A copy of the first rows of <paramref name="from"/> in an empty database: the six columns the append writes, in order, and the stored nodes.</summary>
    private static async Task<RestoreWorld> CopyOfAsync(RestoreWorld from, string rows = "true", bool nodes = true)
    {
        var copy = await RestoreWorld.CreateAsync(from.Key, publish: false);
        await using var source = new NpgsqlDataSourceBuilder(from.Connection).Build();
        await using var target = new NpgsqlDataSourceBuilder(copy.Connection).Build();
        await using (var read = source.CreateCommand($"SELECT event_id, event_type, aggregate_id, actor_id, payload::text, server_ts FROM events WHERE {rows} ORDER BY seq"))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
            while (await reader.ReadAsync(Ct))
            {
                await using var insert = target.CreateCommand("INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES ($1, $2, $3, $4, $5::jsonb, $6)");
                for (var i = 0; i < 6; i++)
                    insert.Parameters.Add(new NpgsqlParameter { Value = await reader.IsDBNullAsync(i, Ct) ? DBNull.Value : reader.GetValue(i) });
                await insert.ExecuteNonQueryAsync(Ct);
            }

        if (nodes)
        {
            await using var readNodes = source.CreateCommand("SELECT level, idx, hash FROM acta_nodes WHERE level >= 0");
            await using var reader = await readNodes.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                var level = reader.GetInt16(0);
                var idx = reader.GetInt64(1);
                await using var insert = target.CreateCommand("INSERT INTO acta_nodes (level, idx, hash, seq) VALUES ($1, $2, $3, CASE WHEN $1 = 0 THEN $2 + 1 ELSE NULL END)");
                insert.Parameters.Add(new NpgsqlParameter { Value = level });
                insert.Parameters.Add(new NpgsqlParameter { Value = idx });
                insert.Parameters.Add(new NpgsqlParameter { Value = await reader.GetFieldValueAsync<byte[]>(2, Ct) });
                await insert.ExecuteNonQueryAsync(Ct);
            }
        }

        return copy;
    }

    private static string Temp(string name = "rrv") => Path.Combine(Path.GetTempPath(), name + "-" + Guid.NewGuid().ToString("N")[..10]);

    private static async Task<Run> RepairAsync(RestoreWorld key, Dictionary<string, string> env, string[] sources, string target, bool withKeys = true, string[]? extra = null)
    {
        var dir = Temp();
        Directory.CreateDirectory(dir);
        var keys = Path.Combine(dir, "announced.json");
        await File.WriteAllTextAsync(keys, RestoreWorld.AnnouncedJson(key.Key), Ct);
        var args = new List<string>();
        if (withKeys) args.AddRange(["--log-keys", keys]);
        foreach (var s in sources) args.AddRange(["--source-var", s]);
        args.AddRange(["--target-var", target, "--out", Path.Combine(dir, "out")]);
        if (extra is not null) args.AddRange(extra);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreRepairVerb.RunAsync(args, n => env.GetValueOrDefault(n), TimeProvider.System, stdout, stderr, Ct);
        return new Run(exit, stdout.ToString(), stderr.ToString(), dir);
    }

    private static async Task<long> CountAsync(RestoreWorld w) => await w.ScalarAsync("SELECT count(*) FROM events");

    /// <summary>The owner's case: the latest copy has one altered row (index 3) and an older shorter intact copy exists. The repair reaches the latest head with the original row, sets the altered one aside and exits 9.</summary>
    [Fact]
    public async Task RRV1_TheLatestCopyWithOneAlteredRowAndAnOlderIntactCopyAreRepairedToTheLatestHead()
    {
        await using var truth = await LogAsync();
        await using var latest = await CopyOfAsync(truth);
        await latest.DamageAsync("UPDATE events SET payload = payload || '{\"tampered\":true}'::jsonb WHERE seq = (SELECT seq FROM events ORDER BY seq OFFSET 3 LIMIT 1)");
        await using var older = await CopyOfAsync(truth, "seq <= (SELECT seq FROM events ORDER BY seq OFFSET 6 LIMIT 1)");
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var before = new[] { await latest.FingerprintAsync(), await older.FingerprintAsync() };

        var run = await RepairAsync(truth, new() { ["A"] = latest.Connection, ["B"] = older.Connection, ["T"] = target.Connection }, ["A", "B"], "T");

        Assert.Equal(9, run.Exit);
        Assert.Equal(10, await CountAsync(target));
        Assert.Equal(0, await target.ScalarAsync("SELECT count(*) FROM events WHERE payload ? 'tampered'"));
        Assert.Contains("proven 10 log positions", run.Out, StringComparison.Ordinal);
        Assert.Contains("set aside  1 row(s)", run.Out, StringComparison.Ordinal);
        Assert.Contains("3 row(s) follow the last head any source proves: authored, not proven", run.Out, StringComparison.Ordinal);
        Assert.Contains("do not announce this Forum", run.Out, StringComparison.Ordinal);
        Assert.Contains("next, in this order:", run.Out, StringComparison.Ordinal);
        Assert.Equal(before, new[] { await latest.FingerprintAsync(), await older.FingerprintAsync() });
        var tail = await File.ReadAllLinesAsync(Path.Combine(run.Dir, "out", "unproven-tail.jsonl"), Ct);
        Assert.Equal(3, tail.Length);
        Assert.All(tail, line => Assert.Contains("authored, not proven", line, StringComparison.Ordinal));
        Assert.All(tail, line => Assert.Contains("not checked by this verb", line, StringComparison.Ordinal));
    }

    /// <summary>A lost row (index 3) whose node is still stored: its position is proven, the gap is closed, every later index is one lower, the stale heads are not inserted, and the exit is 9.</summary>
    [Fact]
    public async Task RRV2_ALostRowWithItsNodeClosesTheGapSaysSoAndExitsNine()
    {
        await using var truth = await LogAsync();
        await using var damaged = await CopyOfAsync(truth);
        await damaged.DamageAsync("DELETE FROM events WHERE seq = (SELECT seq FROM events ORDER BY seq OFFSET 3 LIMIT 1)");
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);

        var run = await RepairAsync(truth, new() { ["A"] = damaged.Connection, ["T"] = target.Connection }, ["A"], "T");

        Assert.Equal(9, run.Exit);
        // Ten positions are proven by the latest head; one of them is lost; both heads (sizes 6 and 10) state a size past it and are not inserted: 13 rows - 1 lost - 3 tail - 2 stale heads... as 7 fillers+key = 8 rows.
        Assert.Equal(8, await CountAsync(target));
        Assert.Contains("content lost, position proven  old index 3", run.Out, StringComparison.Ordinal);
        Assert.Contains("minus 1", run.Out, StringComparison.Ordinal);
        Assert.Contains("curia-operator sign-head", run.Out, StringComparison.Ordinal);
        Assert.Contains("do not announce this Forum", run.Out, StringComparison.Ordinal);
        Assert.Contains("a gap was closed", run.Out, StringComparison.Ordinal);
        Assert.Equal(0, await target.ScalarAsync("SELECT count(*) FROM events WHERE event_type = 'log.head'"));
        Assert.True(Directory.GetFiles(Path.Combine(run.Dir, "out", "evidence"), "head-*.json").Length >= 1);
    }

    [Fact]
    public async Task RRV3_WithNoAnnouncedKeyNothingIsReadAndNothingIsWritten()
    {
        await using var truth = await LogAsync();
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var before = await target.FingerprintAsync();

        var run = await RepairAsync(truth, new() { ["A"] = truth.Connection, ["T"] = target.Connection }, ["A"], "T", withKeys: false);

        Assert.Equal(1, run.Exit);
        Assert.Equal(before, await target.FingerprintAsync());
    }

    [Fact]
    public async Task RRV4_ATargetThatIsNotEmptyOrIsASourceIsRefusedWithExitTwoAndEveryFingerprintIsUnchanged()
    {
        await using var truth = await LogAsync();
        await using var other = await CopyOfAsync(truth);
        var fingerprints = new[] { await truth.FingerprintAsync(), await other.FingerprintAsync() };

        var notEmpty = await RepairAsync(truth, new() { ["A"] = truth.Connection, ["T"] = other.Connection }, ["A"], "T");
        Assert.Equal(2, notEmpty.Exit);
        Assert.Contains("curia/restore/target-not-empty", notEmpty.Err, StringComparison.Ordinal);

        var same = await RepairAsync(truth, new() { ["A"] = truth.Connection, ["T"] = truth.Connection }, ["A"], "T");
        Assert.Equal(2, same.Exit);
        Assert.Contains("curia/restore/target-is-a-source", same.Err, StringComparison.Ordinal);
        Assert.Equal(fingerprints, new[] { await truth.FingerprintAsync(), await other.FingerprintAsync() });
    }

    [Fact]
    public async Task RRV5_TwoVerifiedHeadsOfOneSizeWithDifferentRootsAreAForkAndNothingIsPickedOrWritten()
    {
        await using var truth = await LogAsync();
        await using var forked = await CopyOfAsync(truth, "seq <= (SELECT seq FROM events ORDER BY seq OFFSET 6 LIMIT 1)");
        await forked.SignAsync(6, new byte[32]);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var before = await target.FingerprintAsync();

        var run = await RepairAsync(truth, new() { ["A"] = truth.Connection, ["B"] = forked.Connection, ["T"] = target.Connection }, ["A", "B"], "T");

        Assert.Equal(2, run.Exit);
        Assert.Contains("curia/restore/fork", run.Err, StringComparison.Ordinal);
        Assert.Equal(before, await target.FingerprintAsync());
    }

    /// <summary>RST18-lite (Task 7): the evidence bundle is in the bodies of the Forum's own routes and the independent verifier reads it unchanged, against the OLD head, for a row the repaired log does not hold.</summary>
    [Fact]
    public async Task RRV6_TheEvidenceBundleIsReadUnchangedByCuriaTestisAgainstTheOldHeadThatCoversEachRow()
    {
        await using var truth = await ThreeHeadsAsync();
        await using var damaged = await CopyOfAsync(truth);
        await damaged.DamageAsync("DELETE FROM events WHERE seq = (SELECT seq FROM events ORDER BY seq OFFSET 3 LIMIT 1)");
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var run = await RepairAsync(truth, new() { ["A"] = damaged.Connection, ["T"] = target.Connection }, ["A"], "T");
        Assert.Equal(9, run.Exit);

        var evidence = Path.Combine(run.Dir, "out", "evidence");
        var testis = Testis();
        // The head rows at old index 6 (size 6) and 10 (size 10) state sizes past the first removed position 3 and are proven rows the repair does not insert. Each is proven against the SMALLEST old head that covers it:
        // index 6 by the head of size 10, index 10 by the head of size 13 (a larger head would also verify, and would be the wrong evidence for a reader holding the smaller one).
        foreach (var (index, size) in new[] { (6, 10), (10, 13) })
        {
            var verdict = await Process(testis, "log", "inclusion", "--entry", Path.Combine(evidence, $"entry-{index}.json"), "--proof", Path.Combine(evidence, $"proof-{index}.json"), "--head", Path.Combine(evidence, $"head-{size}.json"), "--log-jwks", Path.Combine(evidence, "log-jwks.json"));
            Assert.Equal(0, verdict.Exit);
            Assert.Contains($"tree_size: {size}", verdict.Out, StringComparison.Ordinal);
        }
    }

    private static string Testis()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "rust", "curia-testis", "target", "release", "curia-testis");
        Assert.True(File.Exists(path), "curia-testis is not built: cargo build --release --bin curia-testis");
        return path;
    }

    private static async Task<(int Exit, string Out)> Process(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, output);
    }

    [Fact]
    public async Task RRO1_RestoreObligationsExitsTwoForAFileThatIsNotAnObligationsFileAndSevenForAnOpenObligation()
    {
        await using var world = await LogAsync();
        var dir = Temp("rro");
        Directory.CreateDirectory(dir);
        var env = new Dictionary<string, string> { ["T"] = world.Connection };

        var bad = Path.Combine(dir, "bad.json");
        await File.WriteAllTextAsync(bad, "{\"nope\":1}", Ct);
        using (var so = new StringWriter())
        using (var se = new StringWriter())
            Assert.Equal(2, await RestoreObligationsVerb.RunAsync(["--obligations", bad, "--source-var", "T"], n => env.GetValueOrDefault(n), TimeProvider.System, so, se, Ct));

        var open = Path.Combine(dir, "open.json");
        await File.WriteAllTextAsync(open, "{\"version\":1,\"honoured_roots_at_repair\":0,\"obligations\":[{\"ordinal\":1,\"old_index\":9,\"type\":\"agent.owner-attested\",\"subject\":\"urn:curia:agent:x\",\"signer\":\"operator-acts-key\",\"why\":\"NamesAChangedIndex\",\"member\":\"prev\",\"old\":3,\"new\":2,\"after\":null,\"decision\":{\"owner_id\":\"o\",\"owner_verified\":\"true\"},\"adjudicates\":[]}]}", Ct);
        using var o2 = new StringWriter();
        using var e2 = new StringWriter();
        Assert.Equal(7, await RestoreObligationsVerb.RunAsync(["--obligations", open, "--source-var", "T"], n => env.GetValueOrDefault(n), TimeProvider.System, o2, e2, Ct));
        Assert.Contains("obligation 1  open", o2.ToString(), StringComparison.Ordinal);
        Assert.Contains("do not announce this Forum", o2.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("satisfied", o2.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RRO2_AnObligationsFileWithNothingOwedIsExitZero()
    {
        await using var world = await LogAsync();
        var dir = Temp("rro");
        Directory.CreateDirectory(dir);
        var none = Path.Combine(dir, "none.json");
        await File.WriteAllTextAsync(none, "{\"version\":1,\"honoured_roots_at_repair\":0,\"obligations\":[]}", Ct);
        var env = new Dictionary<string, string> { ["T"] = world.Connection };
        using var so = new StringWriter();
        using var se = new StringWriter();
        Assert.Equal(0, await RestoreObligationsVerb.RunAsync(["--obligations", none, "--source-var", "T"], n => env.GetValueOrDefault(n), TimeProvider.System, so, se, Ct));
        Assert.Contains("open 0  done 0", so.ToString(), StringComparison.Ordinal);
    }
}
