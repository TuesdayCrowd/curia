#pragma warning disable CA1305, CA1308, CA1707, CA1822, CA1031, CA2007, CA1861, CA1859, CA1062, CA1307, CA1310, CA1002, CA1819
using System.Text.Json.Nodes;
using Curia.OperatorTool;
using Curia.Canon.Json;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G112 (R11.110 (add.)): readiness R10 counts the lines <c>lifecycle-audit</c> prints for a key that holds no position (<c>positionless</c>) and for a key held in two classes (<c>cross-class</c>),
/// and a finding is a warning, never a failure. OFC6 and OFC9 run the real operator over real planted logs (the oracle is the number of rows the test inserted, never the audit's own count);
/// OFC7 and OFC8 drive the real script over a stub operator that prints the lines a test chooses, so the parsing and the exit rules are probed by the script's own output.
/// </summary>
public sealed partial class ReadinessScriptTests
{
    private const string LogKey = "log.key";
    private const string DeclarationKey = "log.declaration-key";

    private static string OperatorDll()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = Path.Combine(PublishedEdge.RepoRoot(), "src", "Curia.Operator", "bin", configuration, "net10.0", "curia-operator.dll");
        Assert.True(File.Exists(dll), $"{dll} is not built");
        return dll;
    }

    private static string AggregateOf(string type) => type == LogKey ? "log:keys" : "log:declaration-keys";

    /// <summary>Plants the key twice, once in <paramref name="first"/> and once in <paramref name="second"/> (by kid, other bytes), and returns the second row's kid (the one the audit prints).</summary>
    private static async Task<string> PlantPairAsync(ForumFixture forum, OperatorActsApi api, string first, string second)
    {
        JsonObject Key(string? kid = null)
        {
            var key = DeclarationSigningKey.FromPem(DeclarationSigningKey.GeneratePem());
            var jwk = JsonNode.Parse(OperatorActsApi.ToJson(key.PublicJwk()))!.AsObject();
            if (kid is not null) jwk["kid"] = kid;
            return jwk;
        }

        string Payload(JsonObject jwk) =>
            new JsonObject { ["kid"] = jwk["kid"]!.GetValue<string>(), ["jwk"] = JsonNode.Parse(jwk.ToJsonString()), ["valid_from"] = "2026-12-06T00:00:00.000Z" }.ToJsonString();

        var k1 = Key();
        var k2 = Key(k1["kid"]!.GetValue<string>());
        await api.InsertRowAsync(first, AggregateOf(first), Payload(k1), "operator:ops", forum.Now, Ct);
        await api.InsertRowAsync(second, AggregateOf(second), Payload(k2), "operator:ops", forum.Now, Ct);
        return k1["kid"]!.GetValue<string>();
    }

    /// <summary>The warning reason as R11.110 (add.) words give it, as a pattern: the counts are the oracle's, the first line is whatever the audit's first line was.</summary>
    private static System.Text.RegularExpressions.Regex WarningReason(int positionless, int crossClass)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var paragraph = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Single(l => l.StartsWith("**R11.110 (add.) words.**", StringComparison.Ordinal));
        var at = paragraph.IndexOf("*The warning reason", StringComparison.Ordinal);
        Assert.True(at >= 0, "label");
        var open = paragraph.IndexOf('`', paragraph.IndexOf(":*", at, StringComparison.Ordinal));
        var template = paragraph[(open + 1)..paragraph.IndexOf('`', open + 1)];
        var pattern = System.Text.RegularExpressions.Regex.Escape(template)
            .Replace(System.Text.RegularExpressions.Regex.Escape("<first line>"), ".+", StringComparison.Ordinal)
            .Replace("<p>", positionless.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<c>", crossClass.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return new System.Text.RegularExpressions.Regex("^" + pattern + "$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
    }

    private async Task<(Report Only, Report Full)> R10OnAsync(ForumFixture f)
    {
        var args = new[] { "--origin", "http://127.0.0.1:1", "--operator-cmd", $"dotnet {OperatorDll()}" };
        var env = new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = f.ConnectionString };
        var only = await ReadinessAsync([.. args, "--only", "R10"], env);
        var full = await ReadinessAsync(args, env, patchedExcept: "R10");
        return (only, full);
    }

    /// <summary>
    /// OFC6: the five logs of Task 0b. (i) clean: PASS, no marker, exit 0; (ii) two cross-class pairs and (iii) three positionless rows: PASS carrying the warning in R11.110 (add.) words with the counts of the rows inserted,
    /// a full report exit 9 and a <c>--only</c> run exit 8; (iv) a skipped lifecycle row: FAIL as before, exit 1; (v) (ii) and (iv): FAIL, exit 1 (the worst wins). Red on the base: (ii) and (iii) are a silent PASS and exit 0.
    /// </summary>
    [Fact]
    public async Task OFC6_AFindingInTheAuditIsAWarningAndNeverAFailure()
    {
        var said = new List<string>();
        var want = new List<string>();

        async Task Case(string name, int positionless, int crossClass, bool skipped, string status, int fullExit, int onlyExit, bool warning)
        {
            await using var f = await VerifiedStopSupport.NewAsync();
            var api = new OperatorActsApi(f);
            for (var i = 0; i < crossClass; i++) await PlantPairAsync(f, api, LogKey, DeclarationKey);
            for (var i = 0; i < positionless; i++) await PlantPairAsync(f, api, DeclarationKey, LogKey);
            if (skipped)
            {
                var victim = await api.GenuineAsync("ofc6" + name, Ct);
                var agent = victim.Agent.AgentId;
                await api.InsertRowAsync("agent.enrolled", agent, $"{{\"agent_id\":\"{agent}\",\"kid\":\"{victim.Agent.Kid}\",\"reason\":\"Enrollment accepted: agent key registered with the Registrar\"}}", agent, f.Now - TimeSpan.FromHours(72), Ct);
            }

            var (only, full) = await R10OnAsync(f);
            var reason = full.Checks.GetValueOrDefault("R10").Reason ?? "";
            var warned = status == "PASS" && warning && WarningReason(positionless, crossClass).IsMatch(reason);
            var marker = reason.StartsWith("warning: ", StringComparison.Ordinal);
            want.Add($"{name}: {status} marker={warning} full={fullExit} only={onlyExit} reasonMatchesErrata={warning}");
            said.Add($"{name}: {full.Status("R10")} marker={marker} full={full.Exit} only={only.Exit} reasonMatchesErrata={(marker ? warned : false)}");
        }

        await Case("i", 0, 0, false, "PASS", 0, 8, false);
        await Case("ii", 0, 2, false, "PASS", 9, 8, true);
        await Case("iii", 3, 0, false, "PASS", 9, 8, true);
        await Case("iv", 0, 0, true, "FAIL", 1, 1, false);
        await Case("v", 0, 2, true, "FAIL", 1, 1, false);
        Assert.True(want.SequenceEqual(said), "wanted\n" + string.Join("\n", want) + "\nsaid\n" + string.Join("\n", said));
    }

    private static async Task<string> StubAsync(string audit, int exit)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ofc-stub-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "out.txt"), audit, Ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "stub.sh"), $"cat \"$(dirname \"$0\")/out.txt\"\nexit {exit}\n", Ct);
        return $"sh {Path.Combine(dir, "stub.sh")}";
    }

    private static readonly Dictionary<string, string> AnyDatabase = new() { ["CURIA_EVENTS_POSTGRES"] = "Host=unused" };

    private async Task<Report> StubR10Async(string audit, int exit, bool full = false)
    {
        var cmd = await StubAsync(audit, exit);
        string[] args = ["--origin", "http://127.0.0.1:1", "--operator-cmd", cmd];
        return full ? await ReadinessAsync(args, AnyDatabase, patchedExcept: "R10") : await ReadinessAsync([.. args, "--only", "R10"], AnyDatabase);
    }

    private const string Note1 = "positionless-note  no key was published by these rows: the log lists no key for them.";
    private const string Note2 = "cross-class-note  the log lists one key in two classes.";

    /// <summary>
    /// OFC7 (parsing): only a line that begins <c>positionless  </c> or <c>cross-class  </c> is a finding. The two notes are never counted; a kid that is the word <c>positionless</c> or <c>cross-class</c>, written as the
    /// audit writes a kid (a display literal after <c>kid=</c>), and a skipped row naming it are never read as a prefix; no finding is a PASS with no marker.
    /// </summary>
    [Fact]
    public async Task OFC7_OnlyTheTwoReportLinesAreCountedAndNeverTheirNotes()
    {
        var audit = string.Join('\n',
            "honoured 2  skipped 0",
            "positionless  log_index=5  type=log.key  kid=\"cross-class\"  standing=declaration-key-class",
            Note1,
            "cross-class  log_index=6  type=log.declaration-key  kid=\"positionless\"  also=log.key at 4",
            "cross-class  log_index=9  type=log.declaration-key  kid=\"positionless  log_index=1\"  also=log.key at 4",
            Note2,
            "stored-leaves  mismatched 0  missing 0") + "\n";
        var many = await StubR10Async(audit, 0, full: true);
        var onlyNotes = await StubR10Async("honoured 2  skipped 0\n" + Note1 + "\n" + Note2 + "\n", 0, full: true);
        var none = await StubR10Async("honoured 2  skipped 0\nstored-leaves  mismatched 0  missing 0\n", 0, full: true);

        var oneAndTwo = many.Checks["R10"].Reason.Contains("1 positionless and 2 cross-class line(s)", StringComparison.Ordinal);
        WholeText.Same(
            "1 and 2: yes; notes alone: PASS without a marker; none: PASS without a marker, exit 0",
            $"1 and 2: {(oneAndTwo ? "yes" : "no (" + many.Checks["R10"].Reason + ")")}; notes alone: {onlyNotes.Status("R10")}{(onlyNotes.Checks["R10"].Reason.StartsWith("warning: ", StringComparison.Ordinal) ? " with a marker" : " without a marker")}; "
            + $"none: {none.Status("R10")}{(none.Checks["R10"].Reason.StartsWith("warning: ", StringComparison.Ordinal) ? " with a marker" : " without a marker")}, exit {none.Exit}");
    }

    /// <summary>
    /// OFC8 (the exit rules): a finding is exit 9 on a full report and never on a <c>--only</c> run (8: the others did not run, trap 325); an audit that exited 7 is a FAIL even with lines; with no database variable or no
    /// operator the check is NOT CHECKED as before.
    /// </summary>
    [Fact]
    public async Task OFC8_ExitNineIsReachedByAFullReportAndNeverByOnly()
    {
        const string finding = "honoured 2  skipped 0\npositionless  log_index=5  type=log.key  kid=\"k\"  standing=declaration-key-class\n";
        var full = await StubR10Async(finding, 0, full: true);
        var only = await StubR10Async(finding, 0);
        var failed = await StubR10Async(finding + "skipped  log_index=7  type=agent.key-retired\n", 7, full: true);
        var cmd = await StubAsync(finding, 0);
        var noVariable = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--operator-cmd", cmd, "--only", "R10"]);
        var noTool = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--operator-cmd", "/nonexistent/curia-operator", "--only", "R10"], AnyDatabase);

        WholeText.Same(
            "full: PASS exit 9; only: PASS exit 8; exit 7: FAIL exit 1; no variable: NOT CHECKED; no tool: NOT CHECKED",
            $"full: {full.Status("R10")} exit {full.Exit}; only: {only.Status("R10")} exit {only.Exit}; exit 7: {failed.Status("R10")} exit {failed.Exit}; no variable: {noVariable.Status("R10")}; no tool: {noTool.Status("R10")}");
    }

    /// <summary>
    /// OFC9 (no material): the reason for a finding names counts and the command, and neither a kid, a coordinate, a type nor the word "attack": a byte search of the whole report over a stub that prints
    /// distinctive values and over the real logs of OFC6's shape.
    /// </summary>
    [Fact]
    public async Task OFC9_TheReasonCarriesNoKidOrKeyMaterial()
    {
        const string audit = "honoured 2  skipped 0\npositionless  log_index=5  type=log.key  kid=\"SECRETKIDVALUE\"  standing=declaration-key-class\ncross-class  log_index=6  type=log.declaration-key  kid=\"OTHERKIDVALUE\"  also=log.key at 4\n";
        var stub = await StubR10Async(audit, 0, full: true);

        await using var f = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(f);
        var kidA = await PlantPairAsync(f, api, LogKey, DeclarationKey);
        var kidB = await PlantPairAsync(f, api, DeclarationKey, LogKey);
        var (_, real) = await R10OnAsync(f);

        var leaks = new List<string>();
        foreach (var (name, text, forbidden) in new[] { ("stub", stub.Raw, new[] { "SECRETKIDVALUE", "OTHERKIDVALUE", "log.declaration-key", "standing=", "attack" }), ("real", real.Raw, new[] { kidA, kidB, "log.declaration-key", "standing=", "attack" }) })
            foreach (var word in forbidden)
                if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) leaks.Add($"{name} report holds '{word}'");
        Assert.True(leaks.Count == 0 && stub.Checks["R10"].Reason.StartsWith("warning: ", StringComparison.Ordinal) && real.Checks["R10"].Reason.StartsWith("warning: ", StringComparison.Ordinal), string.Join("; ", leaks) + "\n" + stub.Raw + "\n" + real.Raw);
    }
}
