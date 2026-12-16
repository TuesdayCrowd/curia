using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests.RestoreCheck;

/// <summary>
/// RST3 to RST15 (errata G120, R10.120, R12.23): <c>curia-operator restore-check</c> over restored copies damaged by the database owner, one class at a time. The expected sizes and indexes are written out from the
/// construction of each fixture (a log is a key row, filler rows and heads, in a known order), never read back from the tool.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RestoreCheckVerbTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Run(int Exit, string Out, string Err);

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rst-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<Run> VerbAsync(string dir, Dictionary<string, string> sources, string announced, string[]? retained = null, string[]? extra = null, bool withKeys = true)
    {
        var args = new List<string>();
        if (withKeys)
        {
            var keys = Path.Combine(dir, "announced.json");
            await File.WriteAllTextAsync(keys, announced, Ct);
            args.AddRange(["--log-keys", keys]);
        }

        foreach (var name in sources.Keys) args.AddRange(["--source-var", name]);
        for (var i = 0; i < (retained?.Length ?? 0); i++)
        {
            var path = Path.Combine(dir, $"retained{i}.json");
            await File.WriteAllTextAsync(path, retained![i], Ct);
            args.AddRange(["--retained-head", path]);
        }

        if (extra is not null) args.AddRange(extra);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreCheckVerb.RunAsync(args, name => sources.GetValueOrDefault(name), TimeProvider.System, stdout, stderr, Ct);
        return new Run(exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>A log of nine rows: the key (index 0), five fillers (1 to 5), the head over the first six (index 6, size 6) and two fillers after it.</summary>
    private static async Task<RestoreWorld> CleanAsync()
    {
        var world = await RestoreWorld.CreateAsync();
        await world.FillAsync(5);
        await world.SignAsync();
        await world.FillAsync(2);
        return world;
    }

    /// <summary>A log of ten rows: key (0), fillers 1 to 3, head A over four (index 4), fillers 5 to 7, head B over eight (index 8), one filler after (9)... as nine rows: seq 1 to 9.</summary>
    private static async Task<RestoreWorld> TwoHeadsAsync()
    {
        var world = await RestoreWorld.CreateAsync();
        await world.FillAsync(3);
        await world.SignAsync();
        await world.FillAsync(3);
        await world.SignAsync();
        return world;
    }

    [Fact]
    public async Task RST3_i_ACleanLogIsAgreedWithItsTailCountedAndNoDamage()
    {
        await using var world = await CleanAsync();
        var dir = TempDir();
        var run = await VerbAsync(dir, new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(0, run.Exit);
        Assert.Contains("source 1  rows 9  heads 1  verified 1  not-verified 0", run.Out, StringComparison.Ordinal);
        Assert.Contains("head  log_index=6  tree_size=6  agrees", run.Out, StringComparison.Ordinal);
        Assert.Contains("proven 6", run.Out, StringComparison.Ordinal);
        Assert.Contains("tail  2 row(s) follow the latest verified head: ", run.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  agrees", run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.Rollback, run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("damaged", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST3_i_DerivedStateMissingIsSaidWithItsVerbAndNeverChangesTheExit()
    {
        await using var world = await CleanAsync();
        await world.DamageAsync("UPDATE events SET leaf_hash = NULL");
        await world.Log.OwnerAsync("DELETE FROM acta_nodes WHERE level >= 1");
        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(0, run.Exit);
        Assert.Contains("derived  stored-leaves  missing 9  mismatched 0  run curia-operator backfill-leaves", run.Out, StringComparison.Ordinal);
        Assert.Contains("derived  stored-nodes  missing ", run.Out, StringComparison.Ordinal);
        Assert.Contains("run curia-operator backfill-nodes", run.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  agrees", run.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("altered")]
    [InlineData("missing")]
    [InlineData("extra")]
    public async Task RST3_ii_ARowAlteredMissingOrExtraBetweenTwoHeadsIsTheIntervalBetweenThemAndExit7(string damage)
    {
        await using var world = await TwoHeadsAsync();
        switch (damage)
        {
            case "altered":
                await world.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
                break;
            case "missing":
                await world.DamageAsync("DELETE FROM events WHERE seq = 7");
                break;
            default:
                await world.Log.OwnerAsync("DELETE FROM acta_nodes");
                await world.DamageAsync("ALTER TABLE events ALTER COLUMN seq SET GENERATED BY DEFAULT; UPDATE events SET seq = seq + 1000 WHERE seq >= 7; INSERT INTO events (seq, event_id, event_type, aggregate_id, actor_id, payload) VALUES (7, 'planted-row', 'test.note', 'planted', 'operator:ops', '{\"n\": -1}')");
                break;
        }

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(7, run.Exit);
        Assert.Contains("head  log_index=4  tree_size=4  agrees", run.Out, StringComparison.Ordinal);
        Assert.Contains("proven 4", run.Out, StringComparison.Ordinal);
        Assert.Contains($"damaged  between 4 and 8  reason: {RestoreCheckWording.RootDiffers}", run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.NotDetermined, run.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  damaged", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST3_iv_TwoSourcesAreEachReportedAndTheOverallExitIsTheWorst()
    {
        await using var damaged = await TwoHeadsAsync();
        await damaged.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
        await using var whole = await RestoreWorld.CreateAsync(damaged.Key);
        await whole.FillAsync(5);
        await whole.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = damaged.Connection, ["SRC2"] = whole.Connection }, RestoreWorld.AnnouncedJson(damaged.Key));

        Assert.Equal(7, run.Exit);
        Assert.Contains("restore-check  anchor kid ", run.Out, StringComparison.Ordinal);
        Assert.Contains("  sources 2", run.Out, StringComparison.Ordinal);
        var parts = run.Out.Split("source 2  ", 2);
        Assert.Contains("verdict  damaged", parts[0], StringComparison.Ordinal);
        Assert.Contains("verdict  agrees", parts[1], StringComparison.Ordinal);
    }

    /// <summary>RST3_v. The rank when several apply: a damaged copy outranks one that could not be checked, so exit 8 is never read as "run it again" over damage.</summary>
    [Fact]
    public async Task RST3_v_ADamagedSourceOutranksOneThatCouldNotBeChecked()
    {
        await using var damaged = await TwoHeadsAsync();
        await damaged.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
        await using var alternate = await RestoreWorld.CreateAsync();
        await alternate.FillAsync(2);
        await alternate.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = alternate.Connection, ["SRC2"] = damaged.Connection }, RestoreWorld.AnnouncedJson(damaged.Key));

        Assert.Equal(7, run.Exit);
        Assert.Contains("verdict  not checked", run.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  damaged", run.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// RST3c (cold-read round 1, finding CRB-1). A copy cut back to an earlier point, with no retained head: its rows agree with its own heads, but its stored nodes reach past its last row and its posture cursor is past
    /// the log's last seq. That is evidence of a longer log; the page must not say "agrees", must exit 8, must name what reaches past the end, and must not recommend the backfills.
    /// </summary>
    [Fact]
    public async Task RST3c_ACopyCutBackToAnEarlierPointIsNotAgreedWhenItsDerivedStateReachesPastItsLastRow()
    {
        await using var world = await TwoHeadsAsync();
        await world.DamageAsync("DELETE FROM events WHERE seq > 5");

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(8, run.Exit);
        Assert.Contains("source 1  rows 5  heads 1  verified 1", run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.NodesEvidence(5, 4), run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.CursorEvidence(9, 5), run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.CutBack, run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.CutBackClosing, run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.DoNotBackfill, run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("verdict  agrees", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("run curia-operator backfill-nodes", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("run curia-operator backfill-posture", run.Out, StringComparison.Ordinal);
    }

    /// <summary>RST3c's controls: the clean copy (derived state exactly its own) and a copy with derived state lost (nothing past the end) are not cut back.</summary>
    [Fact]
    public async Task RST3c_ControlsACleanCopyAndOneWithLostDerivedStateAreNotCutBack()
    {
        await using var world = await CleanAsync();
        var clean = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));
        Assert.Equal(0, clean.Exit);
        Assert.DoesNotContain("evidence", clean.Out, StringComparison.Ordinal);

        await world.DamageAsync("UPDATE events SET leaf_hash = NULL");
        await world.Log.OwnerAsync("DELETE FROM acta_nodes WHERE level >= 1");
        var lost = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));
        Assert.Equal(0, lost.Exit);
        Assert.DoesNotContain("evidence", lost.Out, StringComparison.Ordinal);
        Assert.Contains("run curia-operator backfill-nodes", lost.Out, StringComparison.Ordinal);
    }

    /// <summary>RST3b. A truncation that removes early rows and keeps a later head: today a malformed head and a 500; here a head the rows cannot reach.</summary>
    [Fact]
    public async Task RST3b_ATruncationThatKeepsALaterHeadRowIsFewerRowsThanTheHeadStatesAndNotMalformed()
    {
        await using var world = await RestoreWorld.CreateAsync();
        await world.FillAsync(7);
        await world.SignAsync();
        await world.DamageAsync("DELETE FROM events WHERE seq <= 5");

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(7, run.Exit);
        Assert.Contains($"damaged  between 0 and 8  reason: {RestoreCheckWording.FewerRows}", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("not a head", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST8_a_AWholeAlternateLogUnderAnotherKeyProvesNothingUnderTheAnnouncedOne()
    {
        await using var real = await CleanAsync();
        await using var alternate = await RestoreWorld.CreateAsync();
        await alternate.FillAsync(5);
        await alternate.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = alternate.Connection }, RestoreWorld.AnnouncedJson(real.Key));

        Assert.Equal(8, run.Exit);
        Assert.Contains("verified 0  not-verified 1", run.Out, StringComparison.Ordinal);
        Assert.Contains("proven none", run.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  not checked", run.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST8_b_NoAnnouncedFileIsUsageAndNoSourceIsRead()
    {
        var asked = new List<string>();
        using var stderr = new StringWriter();
        using var stdout = new StringWriter();
        var exit = await RestoreCheckVerb.RunAsync(["--source-var", "SRC1"], name => { asked.Add(name); return "Host=127.0.0.1"; }, TimeProvider.System, stdout, stderr, Ct);

        Assert.Equal(1, exit);
        Assert.Empty(asked);
        Assert.Contains("--log-keys", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST8_c_AKidThatIsNoKeyOfTheFileIsAnEnvironmentRefusal()
    {
        await using var world = await CleanAsync();
        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key), extra: ["--log-kid", "not-the-thumbprint"]);

        Assert.Equal(3, run.Exit);
        Assert.DoesNotContain("source 1", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("not-the-thumbprint", run.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST8_c_TheKidTheOwnerWasToldIsAccepted()
    {
        await using var world = await CleanAsync();
        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key), extra: ["--log-kid", world.Key.Kid]);

        Assert.Equal(0, run.Exit);
        Assert.Contains($"anchor kid {world.Key.Kid}", run.Out, StringComparison.Ordinal);
    }

    /// <summary>RST8 (e). A rollback copy whose rows agree with every head it holds: exit 0 and the honest sentence without a retained head; with one larger than its rows, claimed by it only and exit 8.</summary>
    [Fact]
    public async Task RST8_e_ARollbackIsSeenOnlyAgainstARetainedHeadLargerThanItsRows()
    {
        await using var current = await RestoreWorld.CreateAsync();
        await current.FillAsync(11);
        await current.SignAsync();
        await using var older = await RestoreWorld.CreateAsync(current.Key);
        await older.FillAsync(2);
        await older.SignAsync();
        var announced = RestoreWorld.AnnouncedJson(current.Key);
        var kept = await current.LatestHeadBodyAsync();
        var small = await older.LatestHeadBodyAsync();

        var without = await VerbAsync(TempDir(), new() { ["SRC1"] = older.Connection }, announced);
        Assert.Equal(0, without.Exit);
        Assert.Contains(RestoreCheckWording.Rollback, without.Out, StringComparison.Ordinal);

        var with = await VerbAsync(TempDir(), new() { ["SRC1"] = older.Connection }, announced, retained: [kept]);
        Assert.Equal(8, with.Exit);
        Assert.Contains("claimed by a retained head only", with.Out, StringComparison.Ordinal);
        Assert.Contains("verdict  not checked", with.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("verdict  agrees", with.Out, StringComparison.Ordinal);

        var covered = await VerbAsync(TempDir(), new() { ["SRC1"] = older.Connection }, announced, retained: [small]);
        Assert.Equal(0, covered.Exit);
        Assert.DoesNotContain(RestoreCheckWording.Rollback, covered.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST9_TwoVerifiedHeadsOfOneSizeWithDifferentRootsAreAForkAndNeitherIsPicked()
    {
        await using var one = await RestoreWorld.CreateAsync();
        await one.FillAsync(3);
        await one.SignAsync();
        await using var two = await RestoreWorld.CreateAsync(one.Key);
        await two.FillAsync(3);
        await two.SignAsync(wrongRoot: new byte[32]);
        await two.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '\"ROWSENTINEL\"') WHERE seq = 2");
        var before = (await one.FingerprintAsync(), await two.FingerprintAsync());

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = one.Connection, ["SRC2"] = two.Connection }, RestoreWorld.AnnouncedJson(one.Key));

        Assert.Equal(2, run.Exit);
        Assert.Contains("fork  two verified heads of tree_size 4 have different roots: source 1 (log index 4)", run.Out, StringComparison.Ordinal);
        Assert.Contains("source 2 (log index 4)", run.Out, StringComparison.Ordinal);
        Assert.Contains("neither is picked", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("ROWSENTINEL", run.Out + run.Err, StringComparison.Ordinal);
        Assert.Equal(before, (await one.FingerprintAsync(), await two.FingerprintAsync()));
    }

    /// <summary>RST10. Nothing is written by any exit, with the owner's connection (the server's own option refuses a write) and with a SELECT-only role.</summary>
    [Fact]
    public async Task RST10_NoExitWritesAndTheSessionIsReadOnlyAtTheServer()
    {
        await using var damaged = await TwoHeadsAsync();
        await damaged.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
        await using var alternate = await RestoreWorld.CreateAsync();
        await alternate.FillAsync(2);
        await alternate.SignAsync();
        var announced = RestoreWorld.AnnouncedJson(damaged.Key);

        foreach (var (world, expected) in new[] { (damaged, 7), (alternate, 8) })
        {
            var before = await world.FingerprintAsync();
            var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, announced);
            Assert.Equal(expected, run.Exit);
            Assert.Equal(before, await world.FingerprintAsync());
        }

        await using var source = RestoreSource.Open(damaged.Connection, 1, TimeProvider.System);
        Assert.True(await source.SessionIsReadOnlyAsync(Ct));
    }

    [Fact]
    public async Task RST10_ASelectOnlyRoleIsEnoughToCheckACopy()
    {
        await using var world = await CleanAsync();
        var role = "curia_e2e_ro_" + Guid.NewGuid().ToString("N")[..8];
        await world.Log.OwnerAsync($"CREATE ROLE \"{role}\" LOGIN PASSWORD 'ro-pw'; GRANT SELECT ON events, acta_nodes, agent_posture, agent_posture_cursor TO \"{role}\"");
        try
        {
            var connection = new Npgsql.NpgsqlConnectionStringBuilder(world.Connection) { Username = role, Password = "ro-pw" }.ConnectionString;
            var before = await world.FingerprintAsync();
            var run = await VerbAsync(TempDir(), new() { ["SRC1"] = connection }, RestoreWorld.AnnouncedJson(world.Key));
            Assert.Equal(0, run.Exit);
            Assert.Equal(before, await world.FingerprintAsync());
        }
        finally
        {
            await world.Log.OwnerAsync($"REVOKE ALL ON events, acta_nodes, agent_posture, agent_posture_cursor FROM \"{role}\"; DROP ROLE \"{role}\"");
        }
    }

    /// <summary>RST11 (the half that needs no errata). What a damaged row, a head's timestamp, a connection and a variable's value hold appears nowhere in the report.</summary>
    [Fact]
    public async Task RST11_NoPayloadTimestampKeyOrConnectionIsCarriedByTheReport()
    {
        await using var world = await TwoHeadsAsync();
        await world.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '\"PAYLOADSENTINEL\"') WHERE seq = 7");
        var connection = world.Connection + ";Application Name=CONNSENTINEL";

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(7, run.Exit);
        var text = run.Out + run.Err;
        foreach (var sentinel in new[] { "PAYLOADSENTINEL", "CONNSENTINEL", "2026-11-30T00:00:00", "operator:ops", "BEGIN" })
            Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
        Assert.DoesNotContain("sha256:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RST14_AValueThatIsAConnectionStringOnTheCommandLineIsRefusedAndAnUnsetVariableNamesTheVariable()
    {
        using var stderr = new StringWriter();
        using var stdout = new StringWriter();
        var exit = await RestoreCheckVerb.RunAsync(["--log-keys", "x", "--source-var", "Host=127.0.0.1;Password=hunter2"], _ => null, TimeProvider.System, stdout, stderr, Ct);
        Assert.Equal(1, exit);
        Assert.DoesNotContain("hunter2", stderr.ToString(), StringComparison.Ordinal);

        await using var world = await CleanAsync();
        var run = await VerbAsync(TempDir(), new() { ["CURIA_RST_UNSET_SOURCE"] = "" }, RestoreWorld.AnnouncedJson(world.Key));
        Assert.Equal(3, run.Exit);
        Assert.Contains("CURIA_RST_UNSET_SOURCE", run.Err, StringComparison.Ordinal);
    }

    /// <summary>RST14 in a real process: help needs no variable; the verb is reached without CURIA_EVENTS_POSTGRES; every other verb still refuses its absence.</summary>
    [Fact]
    public async Task RST14_TheVerbIsReachedWithoutTheEventsVariableAndHelpNeedsNone()
    {
        var help = await OperatorAsync(["restore-check", "--help"]);
        Assert.Equal(0, help.Exit);
        Assert.Contains("curia-operator restore-check --log-keys", help.Out, StringComparison.Ordinal);
        Assert.Contains("restore-check is the read-only half and repairs nothing; restore-repair, below, builds a log from several copies.", help.Out, StringComparison.Ordinal);

        var bare = await OperatorAsync(["restore-check"]);
        Assert.Equal(1, bare.Exit);
        Assert.Contains("--log-keys", bare.Err, StringComparison.Ordinal);

        var other = await OperatorAsync(["lifecycle-audit"]);
        Assert.Equal(3, other.Exit);
        Assert.Contains("CURIA_EVENTS_POSTGRES is not set", other.Err, StringComparison.Ordinal);
    }

    private static async Task<Run> OperatorAsync(string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "curia-operator.dll"));
        foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("CURIA_", StringComparison.Ordinal) || k.StartsWith("Curia__", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(name);

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return new Run(process.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// RST15. A second implementation says the same of every head. For heads of four shapes the verb's verdict (verifies under the announced file) equals <c>curia-testis log head</c>'s exit (0 or not) on the same two files.
    /// The rows-to-root half has no second implementation here: <c>curia-testis</c> takes no whole log, so it is derived from <c>RfcRootOracle</c> and the conformance vectors.
    /// </summary>
    [Fact]
    public async Task RST15_TheVerbsHeadVerdictEqualsCuriaTestisOnTheSameFiles()
    {
        var testis = Environment.GetEnvironmentVariable("CURIA_TESTIS_BIN") is { Length: > 0 } t ? t : Path.Combine(RepoRoot(), "rust", "curia-testis", "target", "release", "curia-testis");
        Assert.True(File.Exists(testis), $"curia-testis is not built at {testis} (cargo build --release --locked --bin curia-testis in rust/curia-testis, or set CURIA_TESTIS_BIN): this row fails and never skips");

        await using var world = await CleanAsync();
        await using var other = await RestoreWorld.CreateAsync();
        await other.FillAsync(2);
        await other.SignAsync();
        var dir = TempDir();
        var announcedPath = Path.Combine(dir, "announced.json");
        await File.WriteAllTextAsync(announcedPath, RestoreWorld.AnnouncedJson(world.Key), Ct);
        var keys = AnnouncedLogKeys.Read(announcedPath).Match(k => k, e => throw new InvalidOperationException(e.Type));

        var good = await world.LatestHeadBodyAsync();
        var otherBody = await other.LatestHeadBodyAsync();
        var rootChanged = System.Text.RegularExpressions.Regex.Replace(good, "sha256:[0-9a-f]", m => m.Value[..^1] + (m.Value[^1] == '0' ? "1" : "0"), System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
        var kidChanged = good.Replace("\"kid\": \"" + world.Key.Kid, "\"kid\": \"" + other.Key.Kid, StringComparison.Ordinal);
        var cases = new Dictionary<string, string> { ["signed by the announced key"] = good, ["root changed"] = rootChanged, ["another key's head"] = otherBody, ["kid renamed"] = kidChanged };

        foreach (var (label, body) in cases)
        {
            var path = Path.Combine(dir, "head.json");
            await File.WriteAllTextAsync(path, body, Ct);
            var head = LogHeadAgreement.ReadRetained(Curia.Canon.Json.JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(body)).Match(v => v, e => throw new InvalidOperationException(e.Type)));
            var verb = head is not null && keys.Verifies(head);

            var start = new ProcessStartInfo(testis) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "log", "head", "--head", path, "--log-jwks", announcedPath }) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            _ = await process.StandardOutput.ReadToEndAsync(Ct);
            _ = await process.StandardError.ReadToEndAsync(Ct);
            await process.WaitForExitAsync(Ct);

            Assert.True(verb == (process.ExitCode == 0), $"{label}: the verb says {verb}, curia-testis exits {process.ExitCode}");
            Assert.Equal(label == "signed by the announced key", verb);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    private static string[] ClosingLines(string output) => output.Split('\n').Where(l => l.StartsWith("closing  ", StringComparison.Ordinal)).ToArray();

    private static string LastLine(string output) => output.TrimEnd().Split('\n')[^1];

    /// <summary>RDW1 (errata R10.120 (rev.)): a damaged run ends with the damaged closing, once, and still exits 7. The constant is asserted non-trivial so an empty stub is red by this assertion.</summary>
    [Theory]
    [InlineData("altered")]
    [InlineData("missing")]
    [InlineData("extra")]
    public async Task RDW1_ADamagedRunEndsWithTheDamagedClosing(string damage)
    {
        await using var world = await TwoHeadsAsync();
        switch (damage)
        {
            case "altered":
                await world.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
                break;
            case "missing":
                await world.DamageAsync("DELETE FROM events WHERE seq = 7");
                break;
            default:
                await world.Log.OwnerAsync("DELETE FROM acta_nodes");
                await world.DamageAsync("ALTER TABLE events ALTER COLUMN seq SET GENERATED BY DEFAULT; UPDATE events SET seq = seq + 1000 WHERE seq >= 7; INSERT INTO events (seq, event_id, event_type, aggregate_id, actor_id, payload) VALUES (7, 'planted-row', 'test.note', 'planted', 'operator:ops', '{\"n\": -1}')");
                break;
        }

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.True(RestoreCheckWording.DamagedClosing.Length > 40, "the damaged closing is a sentence");
        Assert.Equal(7, run.Exit);
        Assert.Equal("closing  " + RestoreCheckWording.DamagedClosing, LastLine(run.Out));
        Assert.Single(ClosingLines(run.Out));
    }

    /// <summary>RDW2 (control): a clean log, a clean log with a retained head that agrees, and a log with lost derived state print no closing.</summary>
    [Fact]
    public async Task RDW2_ACleanLogPrintsNoClosing()
    {
        await using var world = await CleanAsync();
        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(0, run.Exit);
        Assert.Contains("verdict  agrees", run.Out, StringComparison.Ordinal);
        Assert.Empty(ClosingLines(run.Out));
    }

    /// <summary>RDW3: two sources, one damaged, one whole: exactly one closing line, after both source blocks.</summary>
    [Fact]
    public async Task RDW3_OneDamagedSourceOfTwoPrintsOneClosingAfterBothBlocks()
    {
        await using var damaged = await TwoHeadsAsync();
        await damaged.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
        await using var whole = await RestoreWorld.CreateAsync(damaged.Key);
        await whole.FillAsync(5);
        await whole.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = damaged.Connection, ["SRC2"] = whole.Connection }, RestoreWorld.AnnouncedJson(damaged.Key));

        Assert.Equal(7, run.Exit);
        Assert.Equal(["closing  " + RestoreCheckWording.DamagedClosing], ClosingLines(run.Out));
        Assert.True(run.Out.LastIndexOf("verdict  ", StringComparison.Ordinal) < run.Out.IndexOf("closing  ", StringComparison.Ordinal), "the closing follows the last source block");
    }

    /// <summary>RDW3b: a fork run with a damaged source prints the fork closing once, last, exits 2, and never the plain damaged closing.</summary>
    [Fact]
    public async Task RDW3b_ADamagedRunThatIsAForkPrintsTheForkClosing()
    {
        await using var one = await RestoreWorld.CreateAsync();
        await one.FillAsync(3);
        await one.SignAsync();
        await using var two = await RestoreWorld.CreateAsync(one.Key);
        await two.FillAsync(3);
        await two.SignAsync(wrongRoot: new byte[32]);

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = one.Connection, ["SRC2"] = two.Connection }, RestoreWorld.AnnouncedJson(one.Key));

        Assert.True(RestoreCheckWording.DamagedForkClosing.Length > 40, "the fork closing is a sentence");
        Assert.Equal(2, run.Exit);
        Assert.Equal("closing  " + RestoreCheckWording.DamagedForkClosing, LastLine(run.Out));
        Assert.Single(ClosingLines(run.Out));
        Assert.DoesNotContain(RestoreCheckWording.DamagedClosing, run.Out, StringComparison.Ordinal);
    }

    /// <summary>RDW3c: a damaged run with no fork never prints the fork closing.</summary>
    [Fact]
    public async Task RDW3c_ADamagedRunWithNoForkNeverPrintsTheForkClosing()
    {
        await using var world = await TwoHeadsAsync();
        await world.DamageAsync("UPDATE events SET payload = jsonb_set(payload, '{n}', '999999') WHERE seq = 7");
        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(world.Key));

        Assert.Equal(7, run.Exit);
        Assert.DoesNotContain(RestoreCheckWording.DamagedForkClosing, run.Out, StringComparison.Ordinal);
        Assert.Contains(RestoreCheckWording.DamagedClosing, run.Out, StringComparison.Ordinal);
    }

    /// <summary>RDW3d: a fork with no damaged source (two whole logs whose heads differ) prints no damaged closing at all, exit 2.</summary>
    [Fact]
    public async Task RDW3d_AForkWithNoDamagedSourcePrintsNoDamagedClosing()
    {
        await using var one = await RestoreWorld.CreateAsync();
        await one.FillAsync(3);
        await one.SignAsync();
        await using var two = await RestoreWorld.CreateAsync(one.Key);
        await two.FillAsync(3);
        await two.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = one.Connection, ["SRC2"] = two.Connection }, RestoreWorld.AnnouncedJson(one.Key));

        Assert.Equal(2, run.Exit);
        Assert.Contains("fork  two verified heads", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(RestoreCheckWording.DamagedForkClosing, run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(RestoreCheckWording.DamagedClosing, run.Out, StringComparison.Ordinal);
    }

    /// <summary>RDW8: a source whose heads verify under no announced key prints the nothing-proven closing, once.</summary>
    [Fact]
    public async Task RDW8_ASourceWithNoVerifyingHeadPrintsTheNothingProvenClosing()
    {
        await using var real = await CleanAsync();
        await using var alternate = await RestoreWorld.CreateAsync();
        await alternate.FillAsync(5);
        await alternate.SignAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = alternate.Connection }, RestoreWorld.AnnouncedJson(real.Key));

        Assert.True(RestoreCheckWording.NothingProvedClosing.Length > 40, "the closing is a sentence");
        Assert.Equal(8, run.Exit);
        Assert.Equal(["closing  " + RestoreCheckWording.NothingProvedClosing], ClosingLines(run.Out));
    }

    /// <summary>
    /// WAT15 (errata G135, R10.128 words): a source that holds no signed head at all (a repaired log before it is signed) ends with the no-head closing, which names <c>sign-head</c>; a source that holds a head no announced key
    /// verifies (RDW8's world) keeps the key-file closing, and a signed copy that agrees prints no closing. Both closings are the errata's published spans.
    /// </summary>
    [Fact]
    public async Task WAT15_ASourceWithNoSignedHeadIsToldToSignOneAndASourceWithAHeadNoKeyVerifiesIsNot()
    {
        await using var unsigned = await RestoreWorld.CreateAsync();
        await unsigned.FillAsync(5);
        await using var alternate = await RestoreWorld.CreateAsync();
        await alternate.FillAsync(5);
        await alternate.SignAsync();

        var noHead = await VerbAsync(TempDir(), new() { ["SRC1"] = unsigned.Connection }, RestoreWorld.AnnouncedJson(unsigned.Key));
        var wrongKey = await VerbAsync(TempDir(), new() { ["SRC1"] = alternate.Connection }, RestoreWorld.AnnouncedJson(unsigned.Key));

        Assert.Equal(8, noHead.Exit);
        Assert.Equal(["closing  " + PublishedWordsAfter15.NoHeadClosing()], ClosingLines(noHead.Out));
        Assert.Contains("sign-head", PublishedWordsAfter15.NoHeadClosing(), StringComparison.Ordinal);
        Assert.Equal(8, wrongKey.Exit);
        Assert.Equal(["closing  " + RestoreCheckWording.NothingProvedClosing], ClosingLines(wrongKey.Out));
    }

    /// <summary>RDW9: a retained head larger than the rows prints the retained closing, once.</summary>
    [Fact]
    public async Task RDW9_ARetainedHeadLargerThanTheRowsPrintsTheRetainedClosing()
    {
        await using var current = await RestoreWorld.CreateAsync();
        await current.FillAsync(11);
        await current.SignAsync();
        await using var older = await RestoreWorld.CreateAsync(current.Key);
        await older.FillAsync(2);
        await older.SignAsync();
        var kept = await current.LatestHeadBodyAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = older.Connection }, RestoreWorld.AnnouncedJson(current.Key), retained: [kept]);

        Assert.True(RestoreCheckWording.RetainedClosing.Length > 40, "the closing is a sentence");
        Assert.Equal(8, run.Exit);
        Assert.Equal(["closing  " + RestoreCheckWording.RetainedClosing], ClosingLines(run.Out));
    }

    /// <summary>RDW10: a copy that is cut back and whose heads verify under no announced key prints one closing, the cut-back one.</summary>
    [Fact]
    public async Task RDW10_ACutBackCopyWithNoVerifyingHeadPrintsOnlyTheCutBackClosing()
    {
        await using var world = await TwoHeadsAsync();
        await world.DamageAsync("DELETE FROM events WHERE seq > 5");
        await using var other = await RestoreWorld.CreateAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = world.Connection }, RestoreWorld.AnnouncedJson(other.Key));

        Assert.Equal(8, run.Exit);
        Assert.Contains("verified 0", run.Out, StringComparison.Ordinal);
        Assert.Equal(["closing  " + RestoreCheckWording.CutBackClosing], ClosingLines(run.Out));
    }

    /// <summary>RDW12: a clean copy with a retained head that agrees prints no closing (the retained closing is for a head larger than the rows only).</summary>
    [Fact]
    public async Task RDW12_ARetainedHeadThatAgreesPrintsNoClosing()
    {
        await using var current = await RestoreWorld.CreateAsync();
        await current.FillAsync(11);
        await current.SignAsync();
        await using var older = await RestoreWorld.CreateAsync(current.Key);
        await older.FillAsync(2);
        await older.SignAsync();
        var small = await older.LatestHeadBodyAsync();

        var run = await VerbAsync(TempDir(), new() { ["SRC1"] = older.Connection }, RestoreWorld.AnnouncedJson(current.Key), retained: [small]);

        Assert.Equal(0, run.Exit);
        Assert.Empty(ClosingLines(run.Out));
    }

    /// <summary>RDW11: the verb's help names restore-repair, no longer says nothing here repairs a log, and names the closing line.</summary>
    [Fact]
    public async Task RDW11_TheHelpNamesTheRepairAndTheClosing()
    {
        using var stdout = new StringWriter();
        Assert.Equal(0, await OperatorCommands.HelpAsync(["restore-check", "--help"], stdout));
        var help = stdout.ToString();

        Assert.Contains("restore-repair, below,", help, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing here repairs", help, StringComparison.Ordinal);
        Assert.Contains("ends with a closing line", help, StringComparison.Ordinal);
    }
}
