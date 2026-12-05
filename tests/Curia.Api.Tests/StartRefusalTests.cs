using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Curia.Infrastructure.Migrations;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G99, R11.130: a refused start is one line, the exit code 78 and no stack, in a real <c>Curia.Api</c> process (DEV4b's reason: <c>WebApplicationFactory</c> builds every host in-process and in Development).
/// The rows that need the embedding model (every row past the embedder's check) run it when <c>CURIA_EMBEDDING_MODEL_DIR</c> names one; without it the embedder's own refusal answers first, and a row then asserts
/// the same shape (78, one line, no frame) and not its own words. Every database a row makes is dropped when the row ends.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class StartRefusalTests
{
    private const string Prefix = "curia-forum: start refused:";
    private const string Password = "PWSENTINELx7q3";

    private sealed record Outcome(int Exit, string Out, string Err, int Port);

    private static string? ModelDirectory => Environment.GetEnvironmentVariable("CURIA_EMBEDDING_MODEL_DIR") is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    private static readonly string Key = ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportPkcs8PrivateKeyPem();
    private static string KeyBodyLine => Key.Split('\n').First(l => l.Length > 20 && !l.StartsWith("-----", StringComparison.Ordinal));

    private static int NextPort = 24000 + (Environment.ProcessId % 3000);

    private static async Task<Outcome> RunAsync(Dictionary<string, string?> over, string? connection = null, bool withModel = true)
    {
        var port = Interlocked.Increment(ref NextPort);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Curia.Api.dll"));
        foreach (var inherited in start.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || (k.StartsWith("DOTNET_", StringComparison.Ordinal) && k != "DOTNET_ROOT") || k.StartsWith("CURIA_", StringComparison.Ordinal) || k.StartsWith("Curia__", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(inherited);
        start.Environment["CURIA_PUBLIC_ORIGIN"] = $"http://127.0.0.1:{port}";
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["CURIA_EVENTS_POSTGRES"] = connection ?? "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Timeout=1;Command Timeout=1";
        start.Environment["CURIA_ISSUER_SIGNING_KEY_PEM"] = Key;
        if (withModel && ModelDirectory is { } dir) start.Environment["CURIA_EMBEDDING_MODEL_DIR"] = dir;
        foreach (var (name, value) in over)
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value.Replace("{PORT}", port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }

        return new Outcome(process.ExitCode, await stdout, await stderr, port);
    }

    private static string AdminConnection =>
        Environment.GetEnvironmentVariable("CURIA_TEST_POSTGRES") is { Length: > 0 } c ? c : "Host=localhost;Port=5432;Username=postgres;Database=postgres";

    /// <summary>A throwaway database with every migration but the named ones, and the connection string of its own role; dropped by the returned disposable.</summary>
    private static async Task<(string Connection, NpgsqlDataSource Data, IAsyncDisposable Drop)> DatabaseWithoutAsync(params string[] omitted)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var database = $"curia_e2e_sr_{suffix}";
        var role = $"curia_e2e_sr_role_{suffix}";
        await using var admin = new NpgsqlDataSourceBuilder(AdminConnection).Build();
        await using (var create = admin.CreateCommand($"CREATE DATABASE \"{database}\"")) await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var adminBuilder = new NpgsqlConnectionStringBuilder(AdminConnection) { Database = database };
        var sql = string.Concat(SchemaMigrations.FileNames.Where(f => !omitted.Contains(f[..4])).Select(f => SchemaMigrations.Render(f, role, Password) + "\n"));
        var data = new NpgsqlDataSourceBuilder(adminBuilder.ConnectionString).Build();
        await using (var apply = data.CreateCommand(sql)) await apply.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var app = new NpgsqlConnectionStringBuilder(AdminConnection) { Database = database, Username = role, Password = Password, Timeout = 3, CommandTimeout = 5 };
        return (app.ConnectionString, data, new Dropper(database, role, data));
    }

    private sealed class Dropper(string database, string role, NpgsqlDataSource data) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await data.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlDataSourceBuilder(AdminConnection).Build();
            await using (var drop = admin.CreateCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)")) await drop.ExecuteNonQueryAsync(CancellationToken.None);
            await using (var dropRole = admin.CreateCommand($"DROP ROLE IF EXISTS \"{role}\"")) await dropRole.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static int Frames(string text) => FramePattern().Count(text);

    /// <summary>The shape R11.130 gives every refusal: 78, exactly one non-blank stderr line beginning the prefix, no frame on either stream, and no host Critical copy on stdout.</summary>
    private static void ExpectRefusal(List<string> failures, string row, Outcome o)
    {
        if (o.Exit != 78) failures.Add($"{row}: exit {o.Exit}, expected 78");
        var lines = o.Err.Split('\n').Where(l => l.Trim().Length > 0).ToArray();
        if (lines.Length != 1 || !lines[0].StartsWith(Prefix, StringComparison.Ordinal)) failures.Add($"{row}: stderr is not exactly one line beginning '{Prefix}': {Clip(o.Err)}");
        if (Frames(o.Out) + Frames(o.Err) != 0) failures.Add($"{row}: a stack frame was printed ({Frames(o.Out)} on stdout, {Frames(o.Err)} on stderr)");
        if (o.Out.Contains("Hosting failed to start", StringComparison.Ordinal)) failures.Add($"{row}: the host's Critical copy is on stdout");
    }

    private static string Clip(string text) => text.Length > 400 ? text[..400] + "..." : text;

    private static void NoFailures(List<string> failures, string claim) => Assert.True(failures.Count == 0, claim + ":\n" + string.Join("\n", failures));

    /// <summary>The refusals that need the embedding model: only when one is configured do they reach their own site, and then each also names what refused.</summary>
    private static (string Name, Dictionary<string, string?> Env, string? Names)[] BuildRows() =>
    [
        ("issuer key absent", new() { ["CURIA_ISSUER_SIGNING_KEY_PEM"] = null }, "CURIA_ISSUER_SIGNING_KEY_PEM"),
        ("issuer key not a PEM", new() { ["CURIA_ISSUER_SIGNING_KEY_PEM"] = "this is not a PEM" }, "CURIA_ISSUER_SIGNING_KEY_PEM"),
        ("issuer key truncated", new() { ["CURIA_ISSUER_SIGNING_KEY_PEM"] = Key[..(Key.Length / 2)] }, "CURIA_ISSUER_SIGNING_KEY_PEM"),
        ("issuer key armour over garbage", new() { ["CURIA_ISSUER_SIGNING_KEY_PEM"] = "-----BEGIN PRIVATE KEY-----\nAAAAAAAAAAAAAAAAAAAAAAAA\n-----END PRIVATE KEY-----\n" }, "CURIA_ISSUER_SIGNING_KEY_PEM"),
        ("bad floors", new() { ["Curia__Retrieval__Floors__nonsense"] = "V9" }, "Curia:Retrieval:Floors"),
        ("bad dedupe thresholds", new() { ["Curia__Retrieval__Dedupe__RefuseCosine"] = "2" }, "Curia:Retrieval:Dedupe"),
    ];

    /// <summary>
    /// SR1. Every enumerated refusal ends the process as R11.130 says: the Build-time ones (the origin absent, not canonical, with a user part; Development with a public origin; the enrolment setting; the replaced
    /// issuer; the lifecycle opt-in; the embedding directory absent) and, with the model, the issuer key (absent, not a PEM, truncated, armour over garbage), the floors and the dedupe thresholds, which the Forum used
    /// to resolve at the first request. Red on the tree: every row exits -6 with frames.
    /// </summary>
    [Fact]
    public async Task R11_130_SR1_EveryRefusalIsOneLineAndExit78()
    {
        var rows = new List<(string Name, Dictionary<string, string?> Env, string? Names)>
        {
            ("origin absent", new() { ["CURIA_PUBLIC_ORIGIN"] = null }, "Curia:PublicOrigin"),
            ("origin not canonical", new() { ["CURIA_PUBLIC_ORIGIN"] = "HTTP://127.0.0.1:{PORT}/" }, "Curia:PublicOrigin"),
            ("origin with a user part", new() { ["CURIA_PUBLIC_ORIGIN"] = "http://user:secret@127.0.0.1:{PORT}" }, "Curia:PublicOrigin"),
            ("Development with a public origin", new() { ["CURIA_PUBLIC_ORIGIN"] = "https://forum.example", ["ASPNETCORE_ENVIRONMENT"] = "Development", ["DOTNET_ENVIRONMENT"] = "Development" }, "R11.112"),
            ("enrolment setting Open", new() { ["CURIA_ENROLMENT"] = "Open" }, "CURIA_ENROLMENT"),
            ("replaced issuer setting", new() { ["Curia__Issuer"] = "https://forum.local" }, "Curia:PublicOrigin"),
            ("lifecycle opt-in rotate,retire", new() { ["Curia__Lifecycle__Enabled"] = "rotate,retire" }, "Curia:Lifecycle:Enabled"),
            ("embedding directory absent", new() { ["CURIA_EMBEDDING_MODEL_DIR"] = null }, null),
        };
        rows.AddRange(BuildRows());
        var failures = new List<string>();
        foreach (var (name, env, names) in rows)
        {
            var o = await RunAsync(env, withModel: !env.ContainsKey("CURIA_EMBEDDING_MODEL_DIR"));
            ExpectRefusal(failures, name, o);
            if (names is not null && ModelDirectory is not null && !o.Err.Contains(names, StringComparison.Ordinal)) failures.Add($"{name}: the line does not name {names}: {Clip(o.Err)}");
        }

        NoFailures(failures, "R11.130: every refusal row is one line and exit 78");
    }

    /// <summary>
    /// SR2. A fault is not a refusal: a database that cannot be reached ends as the unhandled exception it was (exit -6 here, 134 in a shell, its frames kept) and is never worded with the refusal's prefix. Needs the
    /// model to reach the first hosted service; without it the row asserts only that the line is not a connection refusal. Red on the tree only by the word "never worded": the exit is -6 today and stays.
    /// </summary>
    [Fact]
    public async Task R11_130_SR2_AFaultIsNeverWordedAsARefusal()
    {
        var o = await RunAsync([]);
        if (ModelDirectory is null) { Assert.DoesNotContain("curia/store/unavailable", o.Err.Split('\n').FirstOrDefault(l => l.StartsWith(Prefix, StringComparison.Ordinal)) ?? string.Empty, StringComparison.Ordinal); return; }
        var failures = new List<string>();
        if (o.Exit == 78) failures.Add("a database that cannot be reached exited 78, the refusal's code");
        if (o.Err.Contains(Prefix, StringComparison.Ordinal)) failures.Add("a fault is worded as a refusal");
        if (o.Exit != -6 && o.Exit != 134) failures.Add($"a fault exits with {o.Exit}, expected the abort (-6, 134 in a shell)");
        if (Frames(o.Err) == 0) failures.Add("a fault lost its stack");
        NoFailures(failures, "R11.130: an unreachable database is a fault and keeps its exception");
    }

    /// <summary>
    /// SR3. The line quotes nothing it must not: a password in the connection string, a body line of the key, a user part, a query and a fragment on the origin, and the enrolment value are in no output of any row; the
    /// origin refusal omits a value that carries <c>@</c>, <c>?</c> or <c>#</c>. Red on the tree: the non-canonical origin's refusal quotes the whole value.
    /// </summary>
    [Fact]
    public async Task R11_130_SR3_NoRefusalQuotesASecretOrAValueThatCarriesAUserPartQueryOrFragment()
    {
        var failures = new List<string>();
        var rows = new (string Name, Dictionary<string, string?> Env, string Sentinel)[]
        {
            ("origin user part", new() { ["CURIA_PUBLIC_ORIGIN"] = "HTTP://user:ORIGINSECRET1@127.0.0.1:{PORT}/" }, "ORIGINSECRET1"),
            ("origin query", new() { ["CURIA_PUBLIC_ORIGIN"] = "HTTP://127.0.0.1:{PORT}/?token=QUERYSECRET2" }, "QUERYSECRET2"),
            ("origin fragment", new() { ["CURIA_PUBLIC_ORIGIN"] = "HTTP://127.0.0.1:{PORT}/#FRAGSECRET3" }, "FRAGSECRET3"),
            ("enrolment value", new() { ["CURIA_ENROLMENT"] = "ENROLSECRET4" }, "ENROLSECRET4"),
            ("key body", new() { ["CURIA_ISSUER_SIGNING_KEY_PEM"] = Key[..(Key.Length / 2)] }, KeyBodyLine),
            ("connection string password", new() { ["CURIA_EVENTS_POSTGRES"] = $"Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Password={Password};Timeout=1;Command Timeout=1", ["CURIA_ISSUER_SIGNING_KEY_PEM"] = "this is not a PEM" }, Password),
        };
        foreach (var (name, env, sentinel) in rows)
        {
            var o = await RunAsync(env);
            if ((o.Out + o.Err).Contains(sentinel, StringComparison.Ordinal)) failures.Add($"{name}: the sentinel '{sentinel}' is in the process's output");
            if (name.StartsWith("origin", StringComparison.Ordinal)) ExpectRefusal(failures, name, o);
        }

        // Amendment 2: a path carries a secret as readily as a query: omitted, the form named, 78, the sentinel in neither stream.
        foreach (var (name, origin, sentinel) in new[]
        {
            ("origin path", "https://forum.example/PATHSECRET5", "PATHSECRET5"),
            ("origin deeper path", "https://forum.example/a/PATHSECRET6", "PATHSECRET6"),
            ("origin trailing slash only", "https://forum.example/", "forum.example/"),
        })
        {
            var o = await RunAsync(new() { ["CURIA_PUBLIC_ORIGIN"] = origin });
            ExpectRefusal(failures, name, o);
            if ((o.Out + o.Err).Contains(sentinel, StringComparison.Ordinal)) failures.Add($"{name}: '{sentinel}' is in the process's output");
            if (!o.Err.Contains("scheme://host[:port]", StringComparison.Ordinal)) failures.Add($"{name}: the line does not name the form: {Clip(o.Err)}");
        }

        // The accepting side: a clean origin that is only not canonical (an upper-case scheme) still has its value quoted, so the omission cannot pass by omitting everything.
        var clean = await RunAsync(new() { ["CURIA_PUBLIC_ORIGIN"] = "HTTP://127.0.0.1:{PORT}" });
        ExpectRefusal(failures, "clean origin", clean);
        if (!clean.Err.Contains("The value was \"HTTP://127.0.0.1:", StringComparison.Ordinal)) failures.Add($"clean origin: the value was not quoted: {Clip(clean.Err)}");
        NoFailures(failures, "R11.130: nothing secret in a refusal and no value that carries a user part, query or fragment");
    }

    /// <summary>
    /// SR4. A refusal thrown from a hosted service's <c>StartAsync</c> is the same line, code and absence of frames as a Build-time one: the connection string absent, and each omitted migration. With the host's
    /// Critical copy gone from stdout. Needs the model to reach the hosted services; without it the rows are the embedder's refusal and assert the same shape.
    /// </summary>
    [Fact]
    public async Task R11_130_SR4_ARefusalFromAHostedServiceIsTheSameAsOneFromBuild()
    {
        var failures = new List<string>();
        ExpectRefusal(failures, "connection string absent", await RunAsync(new() { ["CURIA_EVENTS_POSTGRES"] = null }));
        foreach (var omitted in new[] { "0010", "0011" })
        {
            var (connection, _, drop) = await DatabaseWithoutAsync(omitted);
            await using (drop) ExpectRefusal(failures, $"db/{omitted} absent", await RunAsync([], connection));
        }

        NoFailures(failures, "R11.130: a hosted-service refusal reads as a Build-time one");
    }

    /// <summary>SR5. No refusal leaves a listener or an event row: a connect to the configured loopback port fails after the exit, and the database a migration row used holds no event.</summary>
    [Fact]
    public async Task R11_130_SR5_ARefusalLeavesNoListenerAndNoEventRow()
    {
        var failures = new List<string>();
        var (connection, data, drop) = await DatabaseWithoutAsync("0010");
        await using (drop)
        {
            var o = await RunAsync([], connection);
            ExpectRefusal(failures, "db/0010 absent", o);
            using var client = new TcpClient();
            try { await client.ConnectAsync("127.0.0.1", o.Port, TestContext.Current.CancellationToken); failures.Add("a listener answers after the refusal"); }
            catch (SocketException) { }
            await using var count = data.CreateCommand("SELECT count(*) FROM events");
            if ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))! != 0) failures.Add("the refused start appended an event");
        }

        var origin = await RunAsync(new() { ["CURIA_PUBLIC_ORIGIN"] = null });
        using var client2 = new TcpClient();
        try { await client2.ConnectAsync("127.0.0.1", origin.Port, TestContext.Current.CancellationToken); failures.Add("a listener answers after an origin refusal"); }
        catch (SocketException) { }
        NoFailures(failures, "R11.130: a refusal leaves nothing behind");
    }

    /// <summary>SR8. A database missing one of db/0007, db/0010, db/0011 names its own migration and no other. Red on the tree: db/0011 is refused as db/0007. Needs the model.</summary>
    [Fact]
    public async Task R11_130_SR8_AMissingMigrationIsNamedByItsOwnNumberAndNoOther()
    {
        if (ModelDirectory is null) return;
        var failures = new List<string>();
        foreach (var omitted in new[] { "0007", "0008", "0010", "0011" })
        {
            var (connection, _, drop) = await DatabaseWithoutAsync(omitted);
            await using (drop)
            {
                var o = await RunAsync([], connection);
                ExpectRefusal(failures, $"db/{omitted} absent", o);
                foreach (var other in new[] { "0007", "0008", "0010", "0011" })
                {
                    var named = o.Err.Contains($"db/{other}", StringComparison.Ordinal);
                    if (named != (other == omitted)) failures.Add($"db/{omitted} absent: the line {(named ? "names" : "does not name")} db/{other}: {Clip(o.Err)}");
                }
            }
        }

        NoFailures(failures, "R11.130: each missing migration is named by its own number");
    }

    /// <summary>SR10. A missing db/0009 starts: the process is alive after the other checks, logs EventId 7020 at Error and is not a refusal (R11.117). Needs the model.</summary>
    [Fact]
    public async Task R11_130_SR10_AMissingDb0009StartsAndSaysSo()
    {
        if (ModelDirectory is null) return;
        var (connection, _, drop) = await DatabaseWithoutAsync("0009");
        await using (drop)
        {
            var port = Interlocked.Increment(ref NextPort);
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Curia.Api.dll"));
            foreach (var inherited in start.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || (k.StartsWith("DOTNET_", StringComparison.Ordinal) && k != "DOTNET_ROOT") || k.StartsWith("CURIA_", StringComparison.Ordinal)).ToList())
                start.Environment.Remove(inherited);
            start.Environment["CURIA_PUBLIC_ORIGIN"] = $"http://127.0.0.1:{port}";
            start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            start.Environment["DOTNET_ENVIRONMENT"] = "Production";
            start.Environment["CURIA_EVENTS_POSTGRES"] = connection;
            start.Environment["CURIA_ISSUER_SIGNING_KEY_PEM"] = Key;
            start.Environment["CURIA_EMBEDDING_MODEL_DIR"] = ModelDirectory!;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var status = 0;
                for (var i = 0; i < 60 && status != 200 && !process.HasExited; i++)
                {
                    try { status = (int)(await http.GetAsync($"http://127.0.0.1:{port}/health", TestContext.Current.CancellationToken)).StatusCode; }
                    catch (HttpRequestException) { await Task.Delay(500, TestContext.Current.CancellationToken); }
                    catch (TaskCanceledException) { await Task.Delay(500, TestContext.Current.CancellationToken); }
                }

                Assert.True(status == 200, "a Forum without db/0009 did not start and serve /health");
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            var output = await stdout + await stderr;
            Assert.Contains("7020", output, StringComparison.Ordinal);
            Assert.DoesNotContain(Prefix, output, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex(@"^\s+at ", RegexOptions.Multiline)]
    private static partial Regex FramePattern();
}
