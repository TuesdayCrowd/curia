using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Curia.Tests.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// G86_RDY13 to G86_RDY20 (errata G86, R11.110 (add.)): readiness R12 (the log's size against the ceiling) and R13 (the enrolment edge observed from outside). The ceiling and the warning figure are read
/// from the errata and never from the script (RDY13, RDY14, RDY19); R13's probes run against fake upstreams that answer as a closed edge, as an open Forum, and as an edge that closes one spelling of the
/// route, so that a check that passes on any refusal, or on the lowercase spelling alone, is red.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each upstream is an await using declaration; the analyzer loses the ownership through the factory.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every identifier is generated here from a literal prefix and a GUID's hex digits.")]
public sealed partial class ReadinessScriptTests
{
    /// <summary>A server on a loopback port that answers as the test says: the Forum, or the edge, the readiness script is pointed at.</summary>
    private sealed class FakeUpstream : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeUpstream(WebApplication app, int port)
        {
            _app = app;
            Port = port;
        }

        internal int Port { get; }

        internal string Origin => $"http://127.0.0.1:{Port}";

        internal static async Task<FakeUpstream> StartAsync(Func<HttpContext, Task> handler)
        {
            int port;
            using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)probe.LocalEndPoint!).Port;
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
            var app = builder.Build();
            app.Run(ctx => handler(ctx));
            await app.StartAsync();
            return new FakeUpstream(app, port);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private static async Task Answer(HttpContext ctx, int status, string type)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        await ctx.Response.WriteAsync($"{{\"type\":\"{type}\",\"title\":\"x\",\"status\":{status}}}", Ct);
    }

    /// <summary>The Forum's own answer to an enrolment body: <c>proof-required</c> to a well-formed one with no proof, <c>invalid</c> to a body that is not (Task 0 measured each; an empty body is <c>unreadable</c>).</summary>
    private static async Task ForumEnrolment(HttpContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.Body);
        var text = await reader.ReadToEndAsync(Ct);
        if (text.Length == 0)
        {
            await Answer(ctx, 400, "curia/request/unreadable");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            string? Member(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var key = Member("public_key");
            var wellFormed = Member("agent_id") is { Length: > 0 } && Member("kid") is { Length: > 0 } && Member("alg") == "ES256" && key is not null && IsSpki(key);
            if (!wellFormed || root.TryGetProperty("proof", out _)) await Answer(ctx, 400, "curia/enroll/invalid");
            else await Answer(ctx, 400, "curia/enroll/proof-required");
        }
        catch (JsonException)
        {
            await Answer(ctx, 400, "curia/request/unreadable");
        }
    }

    private static bool IsSpki(string base64)
    {
        try
        {
            var der = Convert.FromBase64String(base64);
            return der.Length == 91 && der[0] == 0x30;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsEnrolmentPath(HttpContext ctx) => string.Equals(ctx.Request.Path.Value?.TrimEnd('/'), "/v1/agents", StringComparison.OrdinalIgnoreCase);

    private static Func<HttpContext, Task> ClosedEdge(Func<HttpContext, bool>? closes = null) => async ctx =>
    {
        if (IsEnrolmentPath(ctx) && (closes?.Invoke(ctx) ?? true)) await Answer(ctx, 403, PublishedEdge.EnrolmentClosedType());
        else if (IsEnrolmentPath(ctx)) await ForumEnrolment(ctx);
        else await Answer(ctx, 404, "curia/request/no-route");
    };

    private static async Task<string> CountDatabaseAsync(ForumFixture f, string name, int rows, bool plantNonPositive = false)
    {
        var admin = new NpgsqlConnectionStringBuilder(f.ConnectionString) { Database = "postgres" }.ConnectionString;
        await using var source = new NpgsqlDataSourceBuilder(admin).Build();
        await using (var create = source.CreateCommand($"CREATE DATABASE \"{name}\"")) await create.ExecuteNonQueryAsync(Ct);
        await using var target = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString).Build();
        await using var fill = target.CreateCommand($"CREATE TABLE events (seq bigint NOT NULL); INSERT INTO events SELECT g FROM generate_series(1, {rows}) AS g" + (plantNonPositive ? "; INSERT INTO events VALUES (0), (-5)" : string.Empty));
        await fill.ExecuteNonQueryAsync(Ct);
        return AdminUrl(f.ConnectionString, name);
    }

    private static async Task DropDatabaseAsync(ForumFixture f, string name)
    {
        var admin = new NpgsqlConnectionStringBuilder(f.ConnectionString) { Database = "postgres" }.ConnectionString;
        await using var source = new NpgsqlDataSourceBuilder(admin).Build();
        await using var drop = source.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        await drop.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<Report> CountedAsync(int rows, params string[] extra) => await CountedWithAsync(rows, false, false, extra);

    /// <summary><paramref name="full"/>: a full report with every check but R12 replaced by a PASS (the only way to see exit 9, trap 325); <paramref name="plant"/>: rows at seq 0 and -5 beside the <paramref name="rows"/> the log holds.</summary>
    private async Task<Report> CountedWithAsync(int rows, bool full, bool plant, params string[] extra)
    {
        var name = $"curia_rdy_n_{Guid.NewGuid():N}"[..28];
        try
        {
            var url = await CountDatabaseAsync(forum, name, rows, plant);
            return full
                ? await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--db-admin-url", url, .. extra], null, "R12")
                : await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R12", "--db-admin-url", url, .. extra]);
        }
        finally
        {
            await DropDatabaseAsync(forum, name);
        }
    }

    /// <summary>RDY13 (R11.110 (add.)): a log of exactly the ceiling PASSes and one event more FAILs, the ceiling being the one the errata states (parsed, not typed), counted by <c>psql</c>.</summary>
    [Fact]
    public async Task G86_RDY13_TheCeilingIsTheErratasAndOneOverFails()
    {
        var (ceiling, _) = PublishedEdge.EventBand();
        var at = await CountedAsync(ceiling);
        var over = await CountedAsync(ceiling + 1);
        Assert.True(at.Status("R12") == "PASS" && over.Status("R12") == "FAIL" && over.Exit == 1,
            $"{ceiling} events / {ceiling + 1} events: R12 was {at.Status("R12")} / {over.Status("R12")} (exit {over.Exit}); {at.Raw} {over.Raw}");
    }

    /// <summary>RDY14: above the warning figure (the errata's) a PASS carries <c>warning:</c> in its reason; at the figure it does not; and the reason names no connection string.</summary>
    [Fact]
    public async Task G86_RDY14_AboveTheWarningFigureAPassSaysSo()
    {
        var (_, warn) = PublishedEdge.EventBand();
        var above = await CountedAsync(warn + 1);
        var at = await CountedAsync(warn);
        var reason = above.Checks.GetValueOrDefault("R12").Reason ?? string.Empty;
        Assert.True(above.Status("R12") == "PASS" && reason.StartsWith("warning:", StringComparison.Ordinal) && at.Status("R12") == "PASS" && !at.Checks["R12"].Reason.Contains("warning", StringComparison.Ordinal) && !reason.Contains("postgresql://", StringComparison.Ordinal),
            $"{warn + 1} events / {warn} events: R12 {above.Status("R12")} '{reason}' / {at.Status("R12")} '{at.Checks.GetValueOrDefault("R12").Reason}'");
    }

    /// <summary>RDY15: with no database URL and no head, or a database that cannot be read and no head to fall back on, R12 is NOT CHECKED and the exit is 8; never PASS (R11.110).</summary>
    [Fact]
    public async Task G86_RDY15_AnUnreadableSizeIsNotCheckedNeverPassed()
    {
        var none = await ReadinessAsync(["--origin", Origin(forum), "--only", "R12"]);
        var unreachable = await ReadinessAsync(["--origin", Origin(forum), "--only", "R12", "--db-admin-url", "postgresql://127.0.0.1:1/none"]);
        await using var head = await FakeUpstream.StartAsync(ctx => HeadOf(ctx, 100));
        var fellBack = await ReadinessAsync(["--origin", head.Origin, "--only", "R12", "--db-admin-url", "postgresql://127.0.0.1:1/none"]);
        Assert.True(none.Status("R12") == "NOT CHECKED" && none.Exit == 8 && unreachable.Status("R12") == "NOT CHECKED" && fellBack.Status("R12") == "NOT CHECKED",
            $"no source / an unreachable database with no head / an unreachable database with a head: R12 was {none.Status("R12")} (exit {none.Exit}) / {unreachable.Status("R12")} / {fellBack.Status("R12")}: a configured database that fails is never answered by the head\n{none.Raw}");
    }

    private static async Task HeadOf(HttpContext ctx, int treeSize)
    {
        if (ctx.Request.Path.Value != "/v1/log/head")
        {
            await Answer(ctx, 404, "curia/request/no-route");
            return;
        }

        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync($"{{\"head\":{{\"tree_size\":{treeSize},\"timestamp\":\"2026-01-01T00:00:00+00:00\"}}}}", Ct);
    }

    /// <summary>RDY16: the head's <c>tree_size</c> understates the log (the head's own row, and every row since), so it certifies only a size at or below the warning figure: 100 PASSes, one between the warning and the ceiling is NOT CHECKED, one above the ceiling FAILs.</summary>
    [Fact]
    public async Task G86_RDY16_ARowCountFromTheHeadCertifiesOnlyTheBandBelowTheWarning()
    {
        var (ceiling, warn) = PublishedEdge.EventBand();
        var states = new List<string>();
        foreach (var size in new[] { 100, warn, (warn + ceiling) / 2, ceiling, ceiling + 2000 })
        {
            await using var upstream = await FakeUpstream.StartAsync(ctx => HeadOf(ctx, size));
            var r = await ReadinessAsync(["--origin", upstream.Origin, "--only", "R12"]);
            states.Add($"{size}:{r.Status("R12")}");
        }

        Assert.True(string.Join(' ', states) == $"100:PASS {warn}:PASS {(warn + ceiling) / 2}:NOT CHECKED {ceiling}:NOT CHECKED {ceiling + 2000}:FAIL", $"R12 from the head's tree_size: {string.Join(' ', states)}");
    }

    // ---------------------------------------------------------------- G98 (R11.110 (rev. 5))

    private static async Task HeadWith(HttpContext ctx, int treeSize, string? current)
    {
        if (ctx.Request.Path.Value != "/v1/log/head")
        {
            await Answer(ctx, 404, "curia/request/no-route");
            return;
        }

        ctx.Response.ContentType = "application/json";
        var tail = current is null ? string.Empty : $",\"current_tree_size\":{current}";
        await ctx.Response.WriteAsync($"{{\"head\":{{\"tree_size\":{treeSize},\"timestamp\":\"2026-01-01T00:00:00+00:00\"}}{tail}}}", Ct);
    }

    private static async Task<Report> HeadReadAsync(int treeSize, string? current, params string[] extra)
    {
        await using var upstream = await FakeUpstream.StartAsync(ctx => HeadWith(ctx, treeSize, current));
        return await ReadinessAsync(["--origin", upstream.Origin, "--only", "R12", .. extra]);
    }

    /// <summary>
    /// G98_RDY1 (R11.110 (rev. 5), non-property (g)): under <c>--only R12</c> a warning neither lowers nor raises the code. At the errata's <c>warn + 1</c> R12 PASSes with <c>warning:</c> and the exit is 8; at <c>warn</c> it PASSes
    /// without it and the exit is also 8 (every unselected check is NOT CHECKED and 8 outranks 9: a partial run never exits 9).
    /// </summary>
    [Fact]
    public async Task G98_RDY1_APartialRunNeverExitsNineWhateverR12Says()
    {
        var (_, warn) = PublishedEdge.EventBand();
        var above = await CountedAsync(warn + 1);
        var at = await CountedAsync(warn);
        var reason = above.Checks.GetValueOrDefault("R12").Reason ?? string.Empty;
        Assert.True(
            above.Status("R12") == "PASS" && reason.StartsWith("warning:", StringComparison.Ordinal) && above.Exit == 8 && at.Status("R12") == "PASS" && !at.Checks["R12"].Reason.StartsWith("warning:", StringComparison.Ordinal) && at.Exit == 8,
            $"under --only R12 at {warn + 1} / {warn} events: R12 {above.Status("R12")} '{reason}' exit {above.Exit} / {at.Status("R12")} exit {at.Exit}");
        var help = await ReadinessAsync(["--help"]);
        var flat = System.Text.RegularExpressions.Regex.Replace(help.Raw, @"\s+", " ", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5));
        Assert.True(flat.Contains(PublishedEdge.ReadinessWords()[1], StringComparison.Ordinal), $"--help does not carry the errata's sentence '{PublishedEdge.ReadinessWords()[1]}': {help.Raw}");
    }

    /// <summary>
    /// G98_RDY1c (end to end): a full report, R12 real against a real database, every other check a PASS. At <c>warn + 1</c> the process exits 9, the result line says <c>exit 9</c> and the one sentence of the errata follows it;
    /// at <c>warn</c> the exit is 0 and the sentence is not printed. A shell's <c>&amp;&amp;</c> sees the difference (the code is the process's own).
    /// </summary>
    [Fact]
    public async Task G98_RDY1c_AFullReportWithAWarningExitsNineAndWithoutOneZero()
    {
        var (_, warn) = PublishedEdge.EventBand();
        var words = PublishedEdge.ReadinessWords();
        var above = await CountedWithAsync(warn + 1, true, false);
        var at = await CountedWithAsync(warn, true, false);
        Assert.True(
            above.Exit == 9 && above.Raw.Contains("; " + words[0].Replace("<n>", "9", StringComparison.Ordinal), StringComparison.Ordinal) && above.Raw.Contains("17 PASS, 0 FAIL, 0 NOT CHECKED", StringComparison.Ordinal) && above.Raw.TrimEnd().EndsWith(words[3], StringComparison.Ordinal),
            $"{warn + 1} events, full report: exit {above.Exit}: {above.Raw}");
        Assert.True(at.Exit == 0 && !at.Raw.Contains(words[3], StringComparison.Ordinal) && at.Raw.Contains("exit 0", StringComparison.Ordinal), $"{warn} events, full report: exit {at.Exit}: {at.Raw}");
    }

    /// <summary>G98_RDY4: with no database URL, the head route's <c>current_tree_size</c> is read exactly: at <c>warn</c> PASS, between the warning and the ceiling a PASS with <c>warning:</c> (the signed <c>tree_size</c> of 100 would have been NOT CHECKED or PASS), at the ceiling PASS, above FAIL; the reason names the source in the errata's words.</summary>
    [Fact]
    public async Task G98_RDY4_TheHeadRoutesExactCountCertifiesTheWholeBand()
    {
        var (ceiling, warn) = PublishedEdge.EventBand();
        var words = PublishedEdge.ReadinessWords();
        var states = new List<string>();
        var mid = (warn + ceiling) / 2;
        foreach (var size in new[] { warn, mid, ceiling, ceiling + 1 })
        {
            var r = await HeadReadAsync(100, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var reason = r.Checks.GetValueOrDefault("R12").Reason ?? string.Empty;
            states.Add($"{size}:{r.Status("R12")}{(reason.StartsWith("warning:", StringComparison.Ordinal) ? "+warning" : string.Empty)}{(reason.Contains(words[2], StringComparison.Ordinal) ? "+named" : string.Empty)}");
        }

        Assert.True(string.Join(' ', states) == $"{warn}:PASS+named {mid}:PASS+warning+named {ceiling}:PASS+warning+named {ceiling + 1}:FAIL+named", $"R12 from current_tree_size: {string.Join(' ', states)}");
    }

    /// <summary>G98_RDY5: a <c>current_tree_size</c> that is not a count (a string, a boolean, a negative number) or is below the head's own <c>tree_size</c> is NOT CHECKED and never PASS; a head with no such member falls to the signed band as before; and a configured database that fails is not answered by a head that states an exact count.</summary>
    [Fact]
    public async Task G98_RDY5_AnInconsistentOrMissingCurrentSizeIsNotCheckedOrFallsToTheSignedBand()
    {
        var (_, warn) = PublishedEdge.EventBand();
        var cases = new Dictionary<string, Report>
        {
            ["below the head's tree_size"] = await HeadReadAsync(500, "100"),
            ["a string"] = await HeadReadAsync(100, "\"100\""),
            ["a boolean (1 is not below a tree_size of 0, so only the type check refuses it)"] = await HeadReadAsync(0, "true"),
            ["negative"] = await HeadReadAsync(100, "-1"),
            ["null"] = await HeadReadAsync(100, "null"),
        };
        foreach (var (what, r) in cases) Assert.True(r.Status("R12") == "NOT CHECKED" && r.Exit == 8, $"current_tree_size {what}: R12 was {r.Status("R12")} (exit {r.Exit}): {r.Raw}");
        var missingLow = await HeadReadAsync(100, null);
        var missingMid = await HeadReadAsync(warn + 1, null);
        Assert.True(missingLow.Status("R12") == "PASS" && missingMid.Status("R12") == "NOT CHECKED", $"no current_tree_size: {missingLow.Status("R12")} at 100, {missingMid.Status("R12")} at {warn + 1}");
        var failedDatabase = await HeadReadAsync(100, "100", "--db-admin-url", "postgresql://127.0.0.1:1/none");
        Assert.True(failedDatabase.Status("R12") == "NOT CHECKED", $"a configured database that fails was answered by the head: {failedDatabase.Raw}");
    }

    /// <summary>G98_RDY7: the count is of the rows at positions above zero: a log of exactly the ceiling beside two rows the database owner planted at seq 0 and -5 still PASSes and one event more FAILs. Red on the tree: the planted rows are counted.</summary>
    [Fact]
    public async Task G98_RDY7_RowsAtPositionsAtOrBelowZeroAreNotTheLogs()
    {
        var (ceiling, _) = PublishedEdge.EventBand();
        var at = await CountedWithAsync(ceiling, false, true);
        var over = await CountedWithAsync(ceiling + 1, false, true);
        Assert.True(at.Status("R12") == "PASS" && over.Status("R12") == "FAIL", $"{ceiling} events beside two rows at seq <= 0: R12 {at.Status("R12")} ({at.Checks.GetValueOrDefault("R12").Reason}); one more: {over.Status("R12")}");
    }

    private static async Task<Report> EnrolmentCheckAsync(Func<HttpContext, Task> upstreamBehaviour, params string[] extra)
    {
        await using var upstream = await FakeUpstream.StartAsync(upstreamBehaviour);
        return await ReadinessAsync(["--origin", upstream.Origin, "--only", "R13", .. extra]);
    }

    /// <summary>RDY17 (R11.110 (add.)), closed expected: an edge that closes both spellings PASSes; a Forum that answers the route FAILs; an edge that closes only the lowercase spelling FAILs; a <c>403</c> of another type and a <c>404</c> FAIL (not any refusal will do).</summary>
    [Fact]
    public async Task G86_RDY17_AClosedEdgeIsObservedInTwoSpellingsAndOnlyAClosedOneThere()
    {
        var closed = await EnrolmentCheckAsync(ClosedEdge());
        var open = await EnrolmentCheckAsync(ctx => IsEnrolmentPath(ctx) ? ForumEnrolment(ctx) : Answer(ctx, 404, "curia/request/no-route"));
        var lowercaseOnly = await EnrolmentCheckAsync(ClosedEdge(ctx => ctx.Request.Path.Value == "/v1/agents"));
        var otherType = await EnrolmentCheckAsync(ctx => Answer(ctx, 403, "curia/keys/lifecycle-not-enabled"));
        var notFound = await EnrolmentCheckAsync(ctx => Answer(ctx, 404, "curia/request/no-route"));
        Assert.True(
            closed.Status("R13") == "PASS" && open.Status("R13") == "FAIL" && lowercaseOnly.Status("R13") == "FAIL" && otherType.Status("R13") == "FAIL" && notFound.Status("R13") == "FAIL",
            $"closed edge / an open Forum / one spelling closed / another 403 / a 404: R13 was {closed.Status("R13")} / {open.Status("R13")} / {lowercaseOnly.Status("R13")} / {otherType.Status("R13")} / {notFound.Status("R13")}; {closed.Raw} {lowercaseOnly.Raw}");
        Assert.Contains("reached the Forum's enrolment route", open.Checks["R13"].Reason, StringComparison.Ordinal);
    }

    /// <summary>RDY18, the mirror: with <c>--expect-enrolment open</c> a Forum that answers a well-formed body with <c>proof-required</c> in both spellings PASSes, and a closed edge FAILs; a body the Forum cannot read as an enrolment (an empty one) is not what the probe sends.</summary>
    [Fact]
    public async Task G86_RDY18_OpenIsExpectedAndTheForumsOwnProofRequiredIsWhatPasses()
    {
        var open = await EnrolmentCheckAsync(ctx => IsEnrolmentPath(ctx) ? ForumEnrolment(ctx) : Answer(ctx, 404, "curia/request/no-route"), "--expect-enrolment", "open");
        var closed = await EnrolmentCheckAsync(ClosedEdge(), "--expect-enrolment", "open");
        var bare = await EnrolmentCheckAsync(ctx => Answer(ctx, 400, "curia/enroll/invalid"), "--expect-enrolment", "open");
        Assert.True(open.Status("R13") == "PASS" && closed.Status("R13") == "FAIL" && bare.Status("R13") == "FAIL",
            $"an open Forum / a closed edge / a Forum that does not say proof-required: R13 was {open.Status("R13")} / {closed.Status("R13")} / {bare.Status("R13")}; {open.Raw}");
    }

    /// <summary>RDY19: the script's two defaults are the errata's two figures (read from the errata, not from the script), and the default expectation is that enrolment is closed.</summary>
    [Fact]
    public async Task G86_RDY19_TheDefaultsAreTheErratasFigures()
    {
        var (ceiling, warn) = PublishedEdge.EventBand();
        var script = Path.Combine(PublishedEdge.RepoRoot(), "tools", "deploy", "readiness.py");
        var start = new System.Diagnostics.ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-I", "-c", "import importlib.util, sys; s = importlib.util.spec_from_file_location('readiness', sys.argv[1]); m = importlib.util.module_from_spec(s); s.loader.exec_module(m); a = m.parse(['--origin', 'http://x']); print(a.event_ceiling, a.event_warn, a.expect_enrolment)", script }) start.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(start)!;
        var text = (await process.StandardOutput.ReadToEndAsync(Ct)).Trim();
        var err = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(text == $"{ceiling} {warn} closed", $"the script's defaults are '{text}', the errata's are '{ceiling} {warn} closed' {err}");
    }

    /// <summary>RDY20 (RDY12's contract for the two new checks): an unselected R12 and R13 are NOT CHECKED, an edge that cannot be reached FAILs R13 (a transport fault is a failure), and none of them is ever PASS unrun.</summary>
    [Fact]
    public async Task G86_RDY20_AnUnrunR12AndR13AreNeverPassed()
    {
        var unselected = await ReadinessAsync(["--origin", Origin(forum), "--only", "R1"]);
        var down = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R13"]);
        Assert.True(unselected.Status("R12") == "NOT CHECKED" && unselected.Status("R13") == "NOT CHECKED" && down.Status("R13") == "FAIL",
            $"not selected: R12 {unselected.Status("R12")}, R13 {unselected.Status("R13")}; an edge that is down: R13 {down.Status("R13")}");
    }

    /// <summary>
    /// RDY21 (the RDY6 flake): a key id is base64url, so about one in 64 begins with <c>-</c>, which argparse reads as an option: <c>--log-kid: expected one argument</c> and no report. Whatever a kid begins with, the
    /// separate form (<c>--log-kid -abc</c>) and the joined form (<c>--log-kid=-abc</c>) reach R6, which says the Forum does not list it (FAIL); no usage error, no missing check.
    /// </summary>
    [Fact]
    public async Task G86_RDY21_AKidThatBeginsWithAHyphenIsAKidAndNotAnOption()
    {
        var origin = Origin(forum);
        var separate = await ReadinessAsync(["--origin", origin, "--only", "R6", "--log-kid", "-abc"]);
        var doubled = await ReadinessAsync(["--origin", origin, "--only", "R6", "--declaration-kid", "--abc", "--operator-kid", "-_x"]);
        var joined = await ReadinessAsync(["--origin", origin, "--only", "R6", "--log-kid=-abc"]);
        Assert.True(
            separate.Status("R6") == "FAIL" && doubled.Status("R6") == "FAIL" && joined.Status("R6") == "FAIL",
            $"R6 for a kid beginning with a hyphen, separate / doubled / joined: {separate.Status("R6")} (exit {separate.Exit}) / {doubled.Status("R6")} (exit {doubled.Exit}) / {joined.Status("R6")} (exit {joined.Exit}); {separate.Raw}");
    }

    private const string ForumClosedType = "curia/enrol/closed";

    /// <summary>
    /// ENRR1 (errata G95, R11.110 (add.)): with <c>--expect-enrolment closed</c> (the default), a <c>403</c> of the Forum's own <c>curia/enrol/closed</c> is a FAIL that says the edge is open and the Forum's own gate answered, so the
    /// closure is the Forum's alone: it is not the edge's type and not a pass. Red on the tree: R13 words it as "a 403 of another type".
    /// </summary>
    [Fact]
    public async Task G95_ENRR1_AClosedForumBehindAnOpenEdgeIsNamedAsTheForumsClosureAlone()
    {
        var r = await EnrolmentCheckAsync(ctx => Answer(ctx, 403, ForumClosedType));
        Assert.True(r.Status("R13") == "FAIL", $"R13 passed the Forum's own closure as the edge's: {r.Raw}");
        var reason = r.Checks["R13"].Reason;
        Assert.True(reason.Contains("the edge is open and the Forum's own gate answered", StringComparison.Ordinal) && reason.Contains("the closure is the Forum's alone", StringComparison.Ordinal), $"R13's words: {reason}");
    }

    /// <summary>
    /// ENRR2: with <c>--expect-enrolment open</c>, a <c>403</c> of <c>curia/enrol/closed</c> is a FAIL that says the Forum is closed and names the restart with <c>CURIA_ENROLMENT=open</c>. Red on the tree: R13 words it as "not the
    /// Forum's own 400".
    /// </summary>
    [Fact]
    public async Task G95_ENRR2_AnOpenWindowOnAClosedForumNamesTheRestart()
    {
        var r = await EnrolmentCheckAsync(ctx => Answer(ctx, 403, ForumClosedType), "--expect-enrolment", "open");
        Assert.True(r.Status("R13") == "FAIL", $"R13 passed a closed Forum for an open window: {r.Raw}");
        var reason = r.Checks["R13"].Reason;
        Assert.True(reason.Contains("the Forum is closed", StringComparison.Ordinal) && reason.Contains("CURIA_ENROLMENT=open", StringComparison.Ordinal), $"R13's words: {reason}");
    }

    /// <summary>ENRR3: the two passing answers are unchanged (the edge's <c>403</c> when closed is expected, the Forum's own <c>400</c> <c>proof-required</c> when open is), and the type the checks read is the errata's. Green on the tree.</summary>
    [Fact]
    public async Task G95_ENRR3_TheTwoPassingAnswersAreUnchanged()
    {
        var closed = await EnrolmentCheckAsync(ClosedEdge());
        var open = await EnrolmentCheckAsync(ctx => IsEnrolmentPath(ctx) ? ForumEnrolment(ctx) : Answer(ctx, 404, "curia/request/no-route"), "--expect-enrolment", "open");
        Assert.True(closed.Status("R13") == "PASS" && open.Status("R13") == "PASS", $"closed edge expected closed / open Forum expected open: {closed.Status("R13")} / {open.Status("R13")}");
        var errata = await File.ReadAllTextAsync(Path.Combine(PublishedEdge.RepoRoot(), "curia-whitepaper-ERRATA-AND-ADDENDUM.md"), Ct);
        Assert.Contains("`" + ForumClosedType + "`", errata, StringComparison.Ordinal);
    }

    /// <summary>
    /// G100_RDY22 (errata G100, R11.110 (add.)): <c>readiness.py --help</c> lists the exit codes 0, 1, 8 and 9, each with the meaning the module's docstring gives it. The clauses are checked against the docstring first (so a clause
    /// the docstring does not hold fails here and is not "typed twice"), then each must be on the line of its code in the help.
    /// </summary>
    [Fact]
    public async Task G100_RDY22_TheHelpListsTheFourExitsWithTheDocstringsMeanings()
    {
        var script = await File.ReadAllTextAsync(Path.Combine(PublishedEdge.RepoRoot(), "tools", "deploy", "readiness.py"), Ct);
        var docstring = System.Text.RegularExpressions.Regex.Replace(script[..script.IndexOf("Checks (the runbook", StringComparison.Ordinal)], @"\s+", " ");
        var clauses = new Dictionary<int, string>
        {
            [0] = "every check PASSed with no warning",
            [1] = "any FAILed",
            [8] = "none FAILed and any was NOT CHECKED",
            [9] = "none FAILed, none was NOT CHECKED and at least one PASS carries a warning",
        };
        var help = await ReadinessAsync(["--help"]);
        var problems = new List<string>();
        if (help.Exit != 0) problems.Add($"--help exited {help.Exit}");
        foreach (var (code, clause) in clauses)
        {
            if (!docstring.Contains($"{code} only if {clause}", StringComparison.Ordinal) && !docstring.Contains($"{code} if {clause}", StringComparison.Ordinal)) problems.Add($"the docstring has no '{code} ... {clause}'");
            if (!System.Text.RegularExpressions.Regex.IsMatch(help.Raw, $@"(?m)^\s+{code}\s+.*{System.Text.RegularExpressions.Regex.Escape(clause)}", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5))) problems.Add($"--help has no line for exit {code} holding '{clause}'");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems) + "\n" + help.Raw);
    }

    /// <summary>
    /// G100_RDY22b: the reasons of R13 that tell the operator to list or unlist an address name the file where that is done, <c>curia-enrolment-allow.conf</c>: the four FAILs that bear on the edge's list (the edge open when closed was expected,
    /// the edge closed when open was expected, the Forum's own closure either way) and the PASS of an open window.
    /// </summary>
    [Fact]
    public async Task G100_RDY22b_R13NamesTheFileWhereAnAddressIsListed()
    {
        const string file = "curia-enrolment-allow.conf";
        var reasons = new Dictionary<string, Report>
        {
            ["closed expected, a Forum's own closure behind an open edge"] = await EnrolmentCheckAsync(ctx => Answer(ctx, 403, ForumClosedType)),
            ["closed expected, the route reached the Forum"] = await EnrolmentCheckAsync(ctx => IsEnrolmentPath(ctx) ? ForumEnrolment(ctx) : Answer(ctx, 404, "curia/request/no-route")),
            ["open expected, the edge closed"] = await EnrolmentCheckAsync(ClosedEdge(), "--expect-enrolment", "open"),
            ["open expected, the Forum closed"] = await EnrolmentCheckAsync(ctx => Answer(ctx, 403, ForumClosedType), "--expect-enrolment", "open"),
            ["open expected, open"] = await EnrolmentCheckAsync(ctx => IsEnrolmentPath(ctx) ? ForumEnrolment(ctx) : Answer(ctx, 404, "curia/request/no-route"), "--expect-enrolment", "open"),
        };
        var missing = reasons.Where(r => !r.Value.Checks.GetValueOrDefault("R13").Reason.Contains(file, StringComparison.Ordinal)).Select(r => r.Key).ToList();
        Assert.True(missing.Count == 0, $"R13's reason does not name {file}: {string.Join("; ", missing)}\n{string.Join('\n', reasons.Select(r => r.Key + " => " + r.Value.Checks.GetValueOrDefault("R13").Reason))}");
    }
}
