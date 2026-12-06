#pragma warning disable CA1305, CA1308, CA1707, CA1822, CA1031, CA2007, CA1861, CA1859, CA1062, CA1307, CA1310, CA1002, CA1819, CA2100
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Domain.Primitives;
using Curia.Infrastructure.Migrations;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G104 (R6.76, register item 426, D128): the three key publishers judge R6.66's class rule a second time inside their append. The probe is two real <c>curia-operator</c> processes
/// whose overlap is <b>observed</b> (trap 333): a lock holder takes the store's whole-log advisory lock, each verb is started and seen queued on it in <c>pg_locks</c> (a verb takes that
/// lock after its read and every check, so a queued verb has already decided), and only then is the lock released. A process merely started together with another has not been shown to
/// overlap; a wait that never sees two queued FAILS and never skips. The oracles are the exit codes, the rows read back from the database and the audit's own output, none derived from the
/// guard. Every refusal type is read from the errata's <c>R6.76 cells</c> span, a different artifact from <c>KeyActErrors</c>.
/// </summary>
public sealed class KeyClassRaceTests : IAsyncLifetime
{
    private const string Log = "log.key";
    private const string Declaration = "log.declaration-key";
    private const string Operator = "log.operator-key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private readonly List<string> _databases = [];
    private string _template = string.Empty;
    private string _role = string.Empty;
    private string _password = string.Empty;

    private sealed record Verb(string Name, string[] Args, string KeyVariable, string Class);

    private static readonly Verb Sign = new("sign", ["sign-head", "--by", "operator"], "CURIA_LOG_SIGNING_KEY_PEM", Log);
    private static readonly Verb Decl = new("decl", ["publish-declaration-key", "--by", "operator"], "CURIA_DECLARATION_SIGNING_KEY_PEM", Declaration);
    private static readonly Verb Oper = new("oper", ["publish-operator-key", "--by", "operator"], "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", Operator);

    private static string AdminConnectionString =>
        Environment.GetEnvironmentVariable("CURIA_TEST_POSTGRES")
        ?? new NpgsqlConnectionStringBuilder { Host = "localhost", Port = 5432, Username = Environment.UserName, Database = "postgres", Timeout = 5 }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        _template = $"curia_kcr_t_{_suffix}";
        _role = $"curia_kcr_r_{_suffix}";
        _password = Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlDataSourceBuilder(AdminConnectionString).Build();
        await using (var create = admin.CreateCommand($"CREATE DATABASE \"{_template}\""))
            await create.ExecuteNonQueryAsync(Ct);
        var target = new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = _template, Pooling = false }.ConnectionString;
        await using var data = new NpgsqlDataSourceBuilder(target).Build();
        await using var apply = data.CreateCommand(SchemaMigrations.RenderAll(_role, _password));
        await apply.ExecuteNonQueryAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlDataSourceBuilder(AdminConnectionString).Build();
        foreach (var database in _databases.Append(_template))
        {
            await using var drop = admin.CreateCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            await drop.ExecuteNonQueryAsync();
        }

        await using (var dropRole = admin.CreateCommand($"DROP ROLE IF EXISTS \"{_role}\""))
            await dropRole.ExecuteNonQueryAsync();
        GC.SuppressFinalize(this);
    }

    private static string NewPem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportECPrivateKeyPem();
    }

    private static string OperatorDll()
    {
        // The operator as its own project builds it: the copy beside the tests lacks the assemblies a database verb loads (which `--help` does not need), so --help is no check that this runs.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = Path.Combine(PublishedEdge.RepoRoot(), "src", "Curia.Operator", "bin", configuration, "net10.0", "curia-operator.dll");
        Assert.True(File.Exists(dll), $"{dll} is not built: build Curia.Operator in {configuration} first");
        return dll;
    }

    /// <summary>The refusal type for a cell, read from the errata's R6.76 cells span (the publisher's class before the bar, the class the key was first published in after it).</summary>
    private static string CellType(string ours, string first)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var paragraph = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Single(l => l.StartsWith("**R6.76 cells.**", StringComparison.Ordinal));
        var match = Regex.Match(paragraph, Regex.Escape($"{ours}|{first}=") + @"(curia/keys/[a-z-]+)");
        Assert.True(match.Success, $"R6.76 cells has no cell {ours}|{first}");
        return match.Groups[1].Value;
    }

    private async Task<string> CloneAsync(string name)
    {
        var database = $"curia_kcr_{name}_{_suffix}".ToLowerInvariant();
        await using var admin = new NpgsqlDataSourceBuilder(AdminConnectionString).Build();
        await using var create = admin.CreateCommand($"CREATE DATABASE \"{database}\" TEMPLATE \"{_template}\"");
        await create.ExecuteNonQueryAsync(Ct);
        _databases.Add(database);
        return database;
    }

    private string RoleConnection(string database) =>
        new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = database, Username = _role, Password = _password, Pooling = false }.ConnectionString;

    private static async Task<List<string>> RowTypesAsync(string connection)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var q = new NpgsqlCommand("SELECT event_type FROM events ORDER BY seq", c);
        await using var r = await q.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await r.ReadAsync(Ct)) rows.Add(r.GetString(0));
        return rows;
    }

    private static async Task<string?> PayloadKidAsync(string connection, string type)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var q = new NpgsqlCommand("SELECT payload->>'kid' FROM events WHERE event_type = @t ORDER BY seq LIMIT 1", c);
        q.Parameters.AddWithValue("t", type);
        return await q.ExecuteScalarAsync(Ct) as string;
    }

    private static async Task<int> QueuedOnTheLogAsync(string database)
    {
        await using var admin = new NpgsqlDataSourceBuilder(AdminConnectionString).Build();
        await using var q = admin.CreateCommand(
            "SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE l.locktype = 'advisory' AND NOT l.granted AND a.datname = @db AND a.wait_event = 'advisory'");
        q.Parameters.AddWithValue("db", database);
        return (int)(long)(await q.ExecuteScalarAsync(Ct))!;
    }

    private sealed record Run(int Exit, string Out, string Err);

    private sealed class Started
    {
        public required Process Process { get; init; }
        public required Task<string> Out { get; init; }
        public required Task<string> Err { get; init; }
    }

    private static Started Start(string dll, string connection, string[] args, string? keyVariable, string? pem)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        info.ArgumentList.Add(dll);
        foreach (var a in args) info.ArgumentList.Add(a);
        foreach (var v in new[] { "CURIA_LOG_SIGNING_KEY_PEM", "CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM" }) info.Environment.Remove(v);
        info.Environment["CURIA_EVENTS_POSTGRES"] = connection;
        if (keyVariable is not null) info.Environment[keyVariable] = pem!;
        var p = Process.Start(info)!;
        p.StandardInput.Close();
        return new Started { Process = p, Out = p.StandardOutput.ReadToEndAsync(Ct), Err = p.StandardError.ReadToEndAsync(Ct) };
    }

    private static async Task<Run> FinishAsync(Started s)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(180));
        await s.Process.WaitForExitAsync(timeout.Token);
        return new Run(s.Process.ExitCode, await s.Out, await s.Err);
    }

    private static async Task<Run> RunAsync(string dll, string connection, Verb verb, string pem) => await FinishAsync(Start(dll, connection, verb.Args, verb.KeyVariable, pem));

    private static async Task WaitQueuedAsync(string database, int count, Started process, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            if (await QueuedOnTheLogAsync(database) >= count) return;
            if (process.Process.HasExited)
                throw new Xunit.Sdk.XunitException($"{what} exited {process.Process.ExitCode} before it queued on the log's lock: {await process.Err}");
            await Task.Delay(50, Ct);
        }

        throw new Xunit.Sdk.XunitException($"the overlap was never observed: fewer than {count} sessions queued on the log's lock for {what} (this fails, it never skips)");
    }

    private sealed record Trial(string Order, Run First, Run Second, int Queued, List<string> Rows, string Database);

    /// <summary>One held-lock trial: the holder takes the log's lock, <paramref name="first"/> is observed queued, then <paramref name="second"/>, then release. The advisory lock queues in arrival order.</summary>
    private async Task<Trial> HeldPairAsync(string name, Verb first, string firstPem, Verb second, string secondPem, Func<LateCommitHolder, Task>? whileHeld = null)
    {
        var dll = OperatorDll();
        var database = await CloneAsync(name);
        var connection = RoleConnection(database);
        await using var source = new NpgsqlDataSourceBuilder(connection).Build();
        Started? a = null, b = null;
        try
        {
            await using var holder = await LateCommitHolder.BeginAsync(source, "public", Ct);
            a = Start(dll, connection, first.Args, first.KeyVariable, firstPem);
            await WaitQueuedAsync(database, 1, a, first.Name);
            b = Start(dll, connection, second.Args, second.KeyVariable, secondPem);
            await WaitQueuedAsync(database, 2, b, second.Name);
            var queued = await QueuedOnTheLogAsync(database);
            if (whileHeld is not null) await whileHeld(holder);
            await holder.CommitAsync(Ct);
            var ra = await FinishAsync(a);
            var rb = await FinishAsync(b);
            return new Trial($"{first.Name} then {second.Name}", ra, rb, queued, await RowTypesAsync(connection), database);
        }
        finally
        {
            foreach (var s in new[] { a, b })
                if (s is not null && !s.Process.HasExited) s.Process.Kill(true);
        }
    }

    private static string TypeOf(string stderr)
    {
        var m = Regex.Match(stderr, @"\((curia/[^)]+)\)");
        return m.Success ? m.Groups[1].Value : stderr.Trim();
    }

    /// <summary>What the pair must be: the first verb to reach the lock wins; the second is refused with its cell's type and exit 2; and sign-head writes its head after its own key row.</summary>
    private static (string Verdict, bool BothClasses) Judge(Trial t, Verb first, Verb second)
    {
        var problems = new List<string>();
        var expectedRows = new List<string> { first.Class };
        if (first == Sign) expectedRows.Add("log.head");
        if (t.Queued < 2) problems.Add($"overlap not observed ({t.Queued} queued)");
        if (t.First.Exit != 0) problems.Add($"winner exited {t.First.Exit}: {t.First.Err.Trim()}");
        if (t.Second.Exit != 2) problems.Add($"loser exited {t.Second.Exit}, not 2");
        else if (TypeOf(t.Second.Err) != CellType(second.Class, first.Class)) problems.Add($"loser said {TypeOf(t.Second.Err)}, not {CellType(second.Class, first.Class)}");
        if (!t.Rows.SequenceEqual(expectedRows)) problems.Add($"rows [{string.Join(", ", t.Rows)}], not [{string.Join(", ", expectedRows)}]");
        var both = t.Rows.Contains(first.Class) && t.Rows.Contains(second.Class);
        return (string.Join("; ", problems), both);
    }

    /// <summary>
    /// KCR1 (the race, two real processes; the stage's content). Three pairs, both start orders, four trials each, one key in two environments: 24 trials, each with the overlap observed. The loser of each trial exits 2
    /// with the type the sequential refusal gives for its cell, the log holds exactly the winner's class (and, where sign-head won, its head), and <c>lifecycle-audit</c> prints no <c>positionless</c> line and exits 0.
    /// <b>Red on the base: both classes in 24 of 24.</b>
    /// </summary>
    [Fact]
    public async Task R6_76_KCR1_TwoVerbsQueuedTogetherWithOneKeyWriteOneClass()
    {
        var pairs = new[] { (Sign, Decl), (Sign, Oper), (Decl, Oper) };
        var report = new StringBuilder();
        var failures = 0;
        var both = 0;
        var n = 0;
        foreach (var (p, q) in pairs)
        {
            foreach (var swap in new[] { false, true })
            {
                var first = swap ? q : p;
                var second = swap ? p : q;
                for (var k = 1; k <= 4; k++)
                {
                    n++;
                    var pem = NewPem();
                    var t = await HeldPairAsync($"r{n}", first, pem, second, pem);
                    var (verdict, hasBoth) = Judge(t, first, second);
                    var connection = RoleConnection(t.Database);
                    var audit = await RunAsync(OperatorDll(), connection, new Verb("audit", ["lifecycle-audit"], string.Empty, string.Empty), string.Empty);
                    var auditProblem = audit.Exit != 0 || audit.Out.Split('\n').Any(l => l.StartsWith("positionless", StringComparison.Ordinal))
                        ? $"audit exit {audit.Exit}, positionless line: {audit.Out.Split('\n').Any(l => l.StartsWith("positionless", StringComparison.Ordinal))}"
                        : string.Empty;
                    var headProblem = string.Empty;
                    if (first == Sign && t.Rows.Contains("log.head") && await PayloadKidAsync(connection, "log.head") != await PayloadKidAsync(connection, Log)) headProblem = "the head's kid is not the listed log key's";
                    if (hasBoth) both++;
                    var all = string.Join("; ", new[] { verdict, auditProblem, headProblem }.Where(s => s.Length > 0));
                    if (all.Length > 0) failures++;
                    report.AppendLine(CultureInfo.InvariantCulture, $"trial {n,2}  {first.Name}+{second.Name}  order {t.Order}  exits {t.First.Exit}/{t.Second.Exit}  queued {t.Queued}  rows [{string.Join(", ", t.Rows)}]  {(hasBoth ? "BOTH CLASSES" : "one class")}{(all.Length > 0 ? "  FAIL: " + all : string.Empty)}");
                }
            }
        }

        report.AppendLine(CultureInfo.InvariantCulture, $"trials {n}, both classes written in {both} of {n}, trials with a failed assertion {failures}");
        TestContext.Current.TestOutputHelper?.WriteLine(report.ToString());
        Assert.True(failures == 0, report.ToString());
    }

    /// <summary>KCR2b: different keys run together by every pair in both orders all succeed: the guard does not over-refuse. Green on both trees.</summary>
    [Fact]
    public async Task R6_76_KCR2b_DifferentKeysRunTogetherBothSucceed()
    {
        var problems = new List<string>();
        foreach (var (p, q) in new[] { (Sign, Decl), (Sign, Oper), (Decl, Oper) })
            foreach (var swap in new[] { false, true })
            {
                var first = swap ? q : p;
                var second = swap ? p : q;
                var t = await HeldPairAsync($"d{problems.Count}{first.Name}{second.Name}", first, NewPem(), second, NewPem());
                var expected = new List<string> { first.Class, second.Class };
                if (first == Sign || second == Sign) expected.Add("log.head");
                var rows = t.Rows.OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (t.First.Exit != 0 || t.Second.Exit != 0 || !rows.SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal)) || t.Queued < 2)
                    problems.Add($"{t.Order}: exits {t.First.Exit}/{t.Second.Exit} queued {t.Queued} rows [{string.Join(", ", t.Rows)}] {t.Second.Err.Trim()}");
            }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>KCR2c: an unrelated row appended by the holder while both are queued stops neither verb (different keys). Green on both trees.</summary>
    [Fact]
    public async Task R6_76_KCR2c_AnUnrelatedRowBetweenTheReadAndTheAppendStopsNeitherVerb()
    {
        var ids = new UlidGenerator(TimeProvider.System);
        var problems = new List<string>();
        foreach (var (first, second) in new[] { (Sign, Decl), (Decl, Oper) })
        {
            var t = await HeldPairAsync(
                $"c{first.Name}",
                first, NewPem(), second, NewPem(),
                async holder =>
                    await holder.InsertAsync(ids.Next().Match(u => u.ToString(), e => throw new InvalidOperationException(e.Type)), "x.unrelated", "x:unrelated", "operator:test", "{}", DateTimeOffset.UtcNow, Ct));
            var expected = new List<string> { "x.unrelated", first.Class, second.Class };
            if (first == Sign) expected.Add("log.head");
            if (t.First.Exit != 0 || t.Second.Exit != 0 || !t.Rows.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal)))
                problems.Add($"{t.Order}: exits {t.First.Exit}/{t.Second.Exit} rows [{string.Join(", ", t.Rows)}] {t.Second.Err.Trim()}");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>KCR2d: the same-aggregate collisions are the aggregate version's, on both trees: sign-head twice with one key and two declaration keys exit 0 and 2 with <c>curia/domain/concurrency-conflict</c>.</summary>
    [Fact]
    public async Task R6_76_KCR2d_TheSameAggregateCollisionsAreTheAggregateVersions()
    {
        var shared = NewPem();
        var one = await HeldPairAsync("e1", Sign, shared, Sign, shared);
        var two = await HeldPairAsync("e2", Decl, NewPem(), Decl, NewPem());
        WholeText.Same(
            "sign twice: 0/2 curia/domain/concurrency-conflict; declaration twice: 0/2 curia/domain/concurrency-conflict",
            $"sign twice: {one.First.Exit}/{one.Second.Exit} {TypeOf(one.Second.Err)}; declaration twice: {two.First.Exit}/{two.Second.Exit} {TypeOf(two.Second.Err)}");
    }

    /// <summary>KCR2a: the six sequential cells exit 0 then 2 with the cell's type (G97's behaviour, unchanged). Green on both trees.</summary>
    [Fact]
    public async Task R6_76_KCR2a_TheSixSequentialCellsRefuseAsBefore()
    {
        var dll = OperatorDll();
        var problems = new List<string>();
        var n = 0;
        foreach (var (first, second) in new[] { (Sign, Decl), (Sign, Oper), (Decl, Sign), (Decl, Oper), (Oper, Sign), (Oper, Decl) })
        {
            var connection = RoleConnection(await CloneAsync($"s{n++}"));
            var pem = NewPem();
            var a = await RunAsync(dll, connection, first, pem);
            var b = await RunAsync(dll, connection, second, pem);
            if (a.Exit != 0 || b.Exit != 2 || TypeOf(b.Err) != CellType(second.Class, first.Class))
                problems.Add($"{first.Name} then {second.Name}: {a.Exit}/{b.Exit} {TypeOf(b.Err)}");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// KCR6 (the cap): a delta of 2,001 rows between a verb's read and its append is refused by the store with <c>curia/append/delta-too-large</c>, exit 2, and nothing is appended. Red on the base, which appends.
    /// </summary>
    [Fact]
    public async Task R6_76_KCR6_ADeltaOverTheCapIsRefusedAndNothingIsAppended()
    {
        var dll = OperatorDll();
        var database = await CloneAsync("cap");
        var connection = RoleConnection(database);
        await using var source = new NpgsqlDataSourceBuilder(connection).Build();
        Started? a = null;
        try
        {
            await using var holder = await LateCommitHolder.BeginAsync(source, "public", Ct);
            a = Start(dll, connection, Decl.Args, Decl.KeyVariable, NewPem());
            await WaitQueuedAsync(database, 1, a, Decl.Name);
            await holder.ExecuteAsync(
                "INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) SELECT 'kcr6-' || g, 'x.filler', 'x:filler', 'operator:test', '{}'::jsonb, now() FROM generate_series(1, 2001) g",
                Ct);
            await holder.CommitAsync(Ct);
            var run = await FinishAsync(a);
            var published = (await RowTypesAsync(connection)).Count(t => t == Declaration);
            WholeText.Same(
                "exit 2, curia/append/delta-too-large, declaration rows 0",
                $"exit {run.Exit}, {TypeOf(run.Err)}, declaration rows {published}");
        }
        finally
        {
            if (a is not null && !a.Process.HasExited) a.Process.Kill(true);
        }
    }
}
