using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Curia.OperatorTool;
using Microsoft.Extensions.DependencyInjection;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// G89_RDY22 to G89_RDY27 (errata G89, R12.21): readiness R14, the Acta's stored subtrees against the log. The count is the formula's (the sum over L of floor(n / 2^L), read from the script's own text and not typed twice in a test);
/// a table that lacks nodes or holds more FAILs naming the count; a node the operator's audit says differs FAILs; and a check that read only one of the two, or neither, is NOT CHECKED and never PASS.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every identifier is generated here from a literal prefix and a GUID's hex digits.")]
public sealed partial class ReadinessScriptTests
{
    private static long Formula(long events) => Enumerable.Range(0, 63).Sum(level => events >> level);

    private static async Task<string> NodesDatabaseAsync(string name, int events, long nodes)
    {
        var admin = new NpgsqlConnectionStringBuilder(forumConnection) { Database = "postgres" }.ConnectionString;
        await using var source = new NpgsqlDataSourceBuilder(admin).Build();
        await using (var create = source.CreateCommand($"CREATE DATABASE \"{name}\"")) await create.ExecuteNonQueryAsync(Ct);
        await using var target = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString).Build();
        await using var fill = target.CreateCommand(
            $"CREATE TABLE events (seq bigint NOT NULL); INSERT INTO events SELECT g FROM generate_series(1, {events}) AS g; " +
            $"CREATE TABLE acta_nodes (level smallint NOT NULL, idx bigint NOT NULL); INSERT INTO acta_nodes SELECT 0, g FROM generate_series(1, {nodes}) AS g");
        await fill.ExecuteNonQueryAsync(Ct);
        return AdminUrl(forumConnection, name);
    }

    private static string forumConnection = string.Empty;

    private static string OperatorStub(string stdout, int exit)
    {
        var path = Path.Combine(Path.GetTempPath(), "curia-op-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "#!/bin/sh\ncat <<'EOF'\n" + stdout + "\nEOF\nexit " + exit + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private async Task<Report> NodesAsync(int events, long nodes, string? operatorStdout, int operatorExit = 0)
    {
        forumConnection = forum.ConnectionString;
        var name = $"curia_rdy_k_{Guid.NewGuid():N}"[..28];
        var stub = operatorStdout is null ? null : OperatorStub(operatorStdout, operatorExit);
        try
        {
            var url = await NodesDatabaseAsync(name, events, nodes);
            string[] args = ["--origin", "http://127.0.0.1:1", "--only", "R14", "--db-admin-url", url];
            return stub is null
                ? await ReadinessAsync([.. args, "--operator-cmd", "/nonexistent/curia-operator"], new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = "Host=unused" })
                : await ReadinessAsync([.. args, "--operator-cmd", stub], new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = "Host=unused" });
        }
        finally
        {
            if (stub is not null) File.Delete(stub);
            await DropDatabaseAsync(forum, name);
        }
    }

    [Fact]
    public async Task G89_RDY22_ATableThatCoversTheLogAndAnAuditThatFindsNothingPasses()
    {
        Assert.False(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "the operator stub is a shell script");
        var r = await NodesAsync(37, Formula(37), "honoured 0  skipped 0");
        Assert.True(r.Status("R14") == "PASS", $"R14 was {r.Status("R14")}: {r.Raw}");
    }

    [Fact]
    public async Task G89_RDY23_AbsentNodesFailNamingTheCountAndExtraNodesFailToo()
    {
        var short5 = await NodesAsync(37, Formula(37) - 5, "honoured 0  skipped 0");
        var extra3 = await NodesAsync(37, Formula(37) + 3, "honoured 0  skipped 0");
        Assert.True(short5.Status("R14") == "FAIL" && short5.Checks["R14"].Reason.Contains("5 absent", StringComparison.Ordinal) && short5.Checks["R14"].Reason.Contains("backfill-nodes", StringComparison.Ordinal),
            $"5 absent: R14 was {short5.Status("R14")}: {short5.Raw}");
        Assert.True(extra3.Status("R14") == "FAIL" && extra3.Checks["R14"].Reason.Contains("3 more nodes", StringComparison.Ordinal), $"3 extra: R14 was {extra3.Status("R14")}: {extra3.Raw}");
    }

    [Fact]
    public async Task G89_RDY24_ANodeThatDiffersFromItsRecomputationFails()
    {
        var r = await NodesAsync(37, Formula(37), "honoured 0  skipped 0\nstored-nodes  expected 74  held 74  missing 0  differing 2  extra 0\ndiffering  level=0  index=3  stored node is not the recomputed node", exit: 0, operatorExit: 7);
        Assert.True(r.Status("R14") == "FAIL" && r.Checks["R14"].Reason.Contains("2 stored node(s) differ", StringComparison.Ordinal), $"R14 was {r.Status("R14")}: {r.Raw}");
    }

    private Task<Report> NodesAsync(int events, long nodes, string operatorStdout, int exit, int operatorExit) => NodesAsync(events, nodes, operatorStdout, operatorExit);

    [Fact]
    public async Task G89_RDY25_ACheckThatReadOnlyOneOfTheTwoIsNotCheckedNeverPassed()
    {
        var noOperator = await NodesAsync(37, Formula(37), operatorStdout: null);
        var noUrl = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R14"]);
        var unreachable = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R14", "--db-admin-url", "postgresql://127.0.0.1:1/none"]);
        var failedAudit = await NodesAsync(37, Formula(37), "something went wrong", operatorExit: 5);
        Assert.True(
            noOperator.Status("R14") == "NOT CHECKED" && noUrl.Status("R14") == "NOT CHECKED" && unreachable.Status("R14") == "NOT CHECKED" && failedAudit.Status("R14") == "NOT CHECKED"
            && noOperator.Exit == 8 && noUrl.Exit == 8,
            $"no operator / no URL / unreachable / a failed audit: R14 was {noOperator.Status("R14")} / {noUrl.Status("R14")} / {unreachable.Status("R14")} / {failedAudit.Status("R14")} (exits {noOperator.Exit}, {noUrl.Exit})");
    }

    [Fact]
    public void G89_RDY26_TheFigureIsTheTreesFormulaAndTheScriptTypesNoCount()
    {
        var script = File.ReadAllText(Path.Combine(PublishedEdge.RepoRoot(), "tools", "deploy", "readiness.py"));
        var body = script[script.IndexOf("def check_r14", StringComparison.Ordinal)..script.IndexOf("def enrol_answer", StringComparison.Ordinal)];
        Assert.Contains("sum(events >> level for level in range(64))", body, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"\b\d{4,}\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)), body);
        Assert.Contains("R14", script[script.IndexOf("ALL_CHECKS", StringComparison.Ordinal)..][..120], StringComparison.Ordinal);
    }
}

public sealed partial class ReadinessScriptTests
{
    private static async Task<(int Exit, string Out, string Err)> RunOperatorCodeAsync(ForumFixture f, string[] args, Func<string?>? logKey = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            args, f.ConnectionString, f.Clock, f.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct,
            readLogSigningKeyPem: logKey, readDeclarationSigningKeyPem: null, readOperatorActsSigningKeyPem: await f.OperatorActsKeyForAsync(args, Ct));
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static async Task AppendPlainRowsAsync(ReadinessForumFixture f, int count)
    {
        var store = f.Services.GetRequiredService<Curia.Application.Ports.IEventStore>();
        for (var i = 0; i < count; i++)
        {
            var e = new Curia.Domain.DomainEvent(
                Curia.Domain.EventId.Create("an12-" + Guid.NewGuid().ToString("N")).Match(v => v, x => throw new InvalidOperationException(x.Type)),
                Curia.Domain.EventType.Create("test.event").Match(v => v, x => throw new InvalidOperationException(x.Type)), null,
                new Curia.Canon.Json.JsonValue.Object([new("n", new Curia.Canon.Json.JsonValue.Number(i))]));
            _ = (await store.AppendAsync(Curia.Domain.AggregateId.Create("an12-" + Guid.NewGuid().ToString("N")).Match(v => v, x => throw new InvalidOperationException(x.Type)), Curia.Domain.AggregateVersion.New, [e], Ct)).Match(v => v, x => throw new InvalidOperationException(x.Type));
        }
    }

    private static async Task<int> HeadsAsync(ForumFixture f) => (int)await ScalarAsync(f, "SELECT count(*) FROM events WHERE event_type = 'log.head'");

    private static async Task<long> ScalarAsync(ForumFixture f, string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(f.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private static async Task ExecAsync(ForumFixture f, string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(f.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// AN12 (errata G89, R6.72, H9): the control that signs is not the table. A log whose table lacks a node is signed and the audit says so (exit 0: a missing node is reported, never an integrity finding); a log in which a
    /// stored node differs from its recomputation is refused (exit 7, nothing written, the node named by level and index and never by a hash), and the audit exits 7 too.
    /// </summary>
    [Fact]
    public async Task G89_AN12_SignHeadSignsPastAMissingNodeAndRefusesADifferingOne()
    {
        await using var missing = await NewAsync<ReadinessForumFixture>();
        _ = missing.Client;
        await AppendPlainRowsAsync(missing, 6);
        var pem = LogSigningKey.GeneratePem();
        Assert.True(await ScalarAsync(missing, "SELECT count(*) FROM acta_nodes") >= 3, "the fixture's log holds too few nodes to plant one");
        await ExecAsync(missing, "DELETE FROM acta_nodes WHERE level = 0 AND idx = 1");
        var before = await HeadsAsync(missing);
        var signed = await RunOperatorCodeAsync(missing, ["sign-head", "--by", "ops"], () => pem);
        var audit = await RunOperatorCodeAsync(missing, ["lifecycle-audit"]);
        Assert.True(signed.Exit == 0 && await HeadsAsync(missing) == before + 1, $"a missing node stopped the head: exit {signed.Exit}: {signed.Err}");
        Assert.True(audit.Exit == 0 && audit.Out.Contains("stored-nodes", StringComparison.Ordinal) && audit.Out.Contains("missing 1", StringComparison.Ordinal), $"the audit: exit {audit.Exit}: {audit.Out}");

        await using var differing = await NewAsync<ReadinessForumFixture>();
        _ = differing.Client;
        await AppendPlainRowsAsync(differing, 6);
        await ExecAsync(differing, $"UPDATE acta_nodes SET hash = '\\x{new string('9', 64)}'::bytea WHERE level = 1 AND idx = 0");
        var headsBefore = await HeadsAsync(differing);
        var refused = await RunOperatorCodeAsync(differing, ["sign-head", "--by", "ops"], () => pem);
        var auditDiffering = await RunOperatorCodeAsync(differing, ["lifecycle-audit"]);
        Assert.True(refused.Exit == 7 && await HeadsAsync(differing) == headsBefore, $"a differing node did not stop the head: exit {refused.Exit}: {refused.Err}");
        Assert.True(refused.Err.Contains("level=1  index=0", StringComparison.Ordinal) && !refused.Err.Contains(new string('9', 16), StringComparison.Ordinal), refused.Err);
        Assert.True(auditDiffering.Exit == 7 && auditDiffering.Out.Contains("differing 1", StringComparison.Ordinal), $"the audit: exit {auditDiffering.Exit}: {auditDiffering.Out}");
    }
}
