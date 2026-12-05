using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// G94_RDY1 to G94_RDY9 (errata G94, R11.126): readiness R16, the counted standing is whole. psql reads the ledger's cursor against the log's last seq, the moderation records on a rooted stream that hold no key and the number of
/// moderation records against M*; the operator's lifecycle-audit supplies the two findings only it can make. A FAIL names what failed and the verb that answers it; a check that read only one of the two, or neither, is NOT CHECKED
/// and never PASS; M* is read from the errata and not typed twice.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every identifier is generated here from a literal prefix and a GUID's hex digits.")]
public sealed partial class ReadinessScriptTests
{
    private const string CleanAudit = "honoured 0  skipped 0";

    /// <summary>
    /// A log of <paramref name="posts"/> posts by one author, each followed by <paramref name="keyed"/> keyed and <paramref name="unkeyed"/> unkeyed moderation records (on the first posts), and one moderation record on a stream with no root post
    /// (never counted as unkeyed); a ledger cursor at <paramref name="cursor"/> (a seq) or none.
    /// </summary>
    private async Task<Report> PostureAsync(long? cursor, int keyed, int unkeyed, string? audit, int auditExit = 0, string[]? extra = null, int posts = 4, bool operatorEnvironment = true, bool searchTables = true, bool full = false)
    {
        forumConnection = forum.ConnectionString;
        var name = $"curia_rdy_p_{Guid.NewGuid():N}"[..28];
        var admin = new NpgsqlConnectionStringBuilder(forumConnection) { Database = "postgres" }.ConnectionString;
        var stub = audit is null ? null : OperatorStub(audit, auditExit);
        try
        {
            await using (var source = new NpgsqlDataSourceBuilder(admin).Build())
            await using (var create = source.CreateCommand($"CREATE DATABASE \"{name}\"")) await create.ExecuteNonQueryAsync(Ct);
            await using var target = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString).Build();
            var sql = new System.Text.StringBuilder(
                "CREATE TABLE events (seq bigint GENERATED ALWAYS AS IDENTITY, event_type text NOT NULL, aggregate_id text NOT NULL, actor_id text, moderated_author_md5 text, payload jsonb); CREATE TABLE agent_posture_cursor (seq bigint PRIMARY KEY); ");
            if (searchTables) sql.Append("CREATE TABLE search_index_versions (index_version smallint); INSERT INTO search_index_versions VALUES (1); CREATE TABLE search_docs (index_version smallint, post_id text, kind text, board text, author text); ");
            for (var i = 0; i < posts; i++) sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO events (event_type, aggregate_id, actor_id) VALUES ('post.accepted', 'p{i}', 'a'); ");
            if (searchTables) for (var i = 0; i < posts; i++) sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO search_docs VALUES (1, 'p{i}', 'question', 'b', 'a'); ");
            for (var i = 0; i < keyed; i++) sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO events (event_type, aggregate_id, actor_id, moderated_author_md5) VALUES ('moderation.applied', 'p{i % posts}', 'operator:t', md5('a')); ");
            for (var i = 0; i < unkeyed; i++) sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO events (event_type, aggregate_id, actor_id) VALUES ('moderation.applied', 'p{i % posts}', 'operator:t'); ");
            sql.Append("INSERT INTO events (event_type, aggregate_id, actor_id) VALUES ('moderation.applied', 'rootless', 'operator:t'); ");
            if (cursor is { } c) sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO agent_posture_cursor VALUES ({c}); ");
            await using (var fill = target.CreateCommand(sql.ToString())) await fill.ExecuteNonQueryAsync(Ct);
            string[] args = full
                ? ["--origin", "http://127.0.0.1:1", "--db-admin-url", AdminUrl(forumConnection, name), .. extra ?? []]
                : ["--origin", "http://127.0.0.1:1", "--only", "R16", "--db-admin-url", AdminUrl(forumConnection, name), .. extra ?? []];
            var env = operatorEnvironment ? new Dictionary<string, string> { ["CURIA_EVENTS_POSTGRES"] = "Host=unused" } : new Dictionary<string, string>();
            var patched = full ? "R16" : null;
            return stub is null
                ? await ReadinessAsync([.. args, "--operator-cmd", "/nonexistent/curia-operator"], env, patched)
                : await ReadinessAsync([.. args, "--operator-cmd", stub], env, patched);
        }
        finally
        {
            if (stub is not null) File.Delete(stub);
            await DropDatabaseAsync(forum, name);
        }
    }

    private static long LogLast(int keyed, int unkeyed, int posts = 4) => posts + keyed + unkeyed + 1;

    [Fact]
    public async Task G94_RDY1_ACoveredLogWithKeyedRecordsAndACleanAuditPasses()
    {
        Assert.False(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "the operator stub is a shell script");
        var r = await PostureAsync(LogLast(2, 0), keyed: 2, unkeyed: 0, CleanAudit);
        Assert.True(r.Status("R16") == "PASS" && r.Checks["R16"].Reason.Contains("covers the log", StringComparison.Ordinal), $"R16 was {r.Status("R16")}: {r.Raw}");
    }

    [Fact]
    public async Task G94_RDY2_ALedgerBehindOrBeyondTheLogFailsNamingTheVerb()
    {
        var behind = await PostureAsync(LogLast(1, 0) - 2, keyed: 1, unkeyed: 0, CleanAudit);
        var none = await PostureAsync(cursor: null, keyed: 1, unkeyed: 0, CleanAudit);
        var beyond = await PostureAsync(LogLast(1, 0) + 5, keyed: 1, unkeyed: 0, CleanAudit);
        Assert.True(behind.Status("R16") == "FAIL" && behind.Checks["R16"].Reason.Contains("backfill-posture", StringComparison.Ordinal), $"behind: R16 was {behind.Status("R16")}: {behind.Raw}");
        Assert.True(none.Status("R16") == "FAIL" && none.Checks["R16"].Reason.Contains("backfill-posture", StringComparison.Ordinal), $"no cursor: R16 was {none.Status("R16")}: {none.Raw}");
        Assert.True(beyond.Status("R16") == "FAIL" && beyond.Checks["R16"].Reason.Contains("beyond", StringComparison.Ordinal), $"beyond: R16 was {beyond.Status("R16")}: {beyond.Raw}");
    }

    [Fact]
    public async Task G94_RDY3_ARecordOnARootedStreamWithNoKeyFailsAndARootlessOneDoesNot()
    {
        var unkeyed = await PostureAsync(LogLast(1, 2), keyed: 1, unkeyed: 2, CleanAudit);
        var rootlessOnly = await PostureAsync(LogLast(0, 0), keyed: 0, unkeyed: 0, CleanAudit);
        Assert.True(unkeyed.Status("R16") == "FAIL" && unkeyed.Checks["R16"].Reason.Contains("2 moderation record(s)", StringComparison.Ordinal) && unkeyed.Checks["R16"].Reason.Contains("backfill-leaves", StringComparison.Ordinal), $"unkeyed: R16 was {unkeyed.Status("R16")}: {unkeyed.Raw}");
        Assert.True(rootlessOnly.Status("R16") == "PASS", $"a record on a stream with no root is not unkeyed: R16 was {rootlessOnly.Status("R16")}: {rootlessOnly.Raw}");
    }

    /// <summary>
    /// Errata G94, fourth part (R12.22 (rev.)): no number of moderation records fails R16. A log of 200 keyed records passes (the M* it once failed above is removed), and the flag that carried M* is refused as an unknown argument.
    /// </summary>
    [Fact]
    public async Task G94_RDY4_NoNumberOfModerationRecordsFailsAndTheCeilingFlagIsGone()
    {
        var many = await PostureAsync(LogLast(200, 0), keyed: 200, unkeyed: 0, CleanAudit);
        Assert.True(many.Status("R16") == "PASS" && many.Checks["R16"].Reason.Contains("201 moderation records", StringComparison.Ordinal), $"200 records: R16 was {many.Status("R16")}: {many.Raw}");

        var flag = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R16", "--moderation-ceiling", "3"]);
        Assert.True(flag.Exit == 2 && flag.Raw.Contains("unrecognized arguments", StringComparison.Ordinal), $"--moderation-ceiling was accepted: exit {flag.Exit}: {flag.Raw}");
    }

    [Fact]
    public async Task G94_RDY5_ANonEmptyAuditLineFailsWhicheverItIs()
    {
        const string posture = "honoured 0  skipped 0\nstored-posture  covered yes  cursor 7  log_max 7  mismatched 1  unaccounted 0  cursor_ahead no\nposture-mismatch  agent=\"a\"  field=questions_asked  ledger=1  log=2";
        const string unaccounted = "stored-posture  covered yes  cursor 7  log_max 7  mismatched 0  unaccounted 2  cursor_ahead no";
        const string ahead = "stored-posture  covered no  cursor 9  log_max 7  mismatched 0  unaccounted 0  cursor_ahead yes";
        const string author = "moderated-author  mismatched 1  keyed_rootless 0  unbackfilled 0\nmoderation-key-mismatch  seq=6  the key is not the md5 of the author of the post's own stream root";
        const string rootless = "moderated-author  mismatched 0  keyed_rootless 1  unbackfilled 0";
        var results = new Dictionary<string, Report>
        {
            ["a total"] = await PostureAsync(LogLast(1, 0), 1, 0, posture, 7),
            ["an unaccounted row"] = await PostureAsync(LogLast(1, 0), 1, 0, unaccounted, 7),
            ["a cursor beyond the log"] = await PostureAsync(LogLast(1, 0), 1, 0, ahead, 7),
            ["a mismatched key"] = await PostureAsync(LogLast(1, 0), 1, 0, author, 7),
            ["a key on a rootless record"] = await PostureAsync(LogLast(1, 0), 1, 0, rootless, 7),
        };
        foreach (var (what, r) in results) Assert.True(r.Status("R16") == "FAIL", $"{what}: R16 was {r.Status("R16")}: {r.Raw}");
    }

    [Fact]
    public async Task G94_RDY6_ACheckThatReadOnlyOneOfTheTwoIsNotCheckedNeverPassed()
    {
        var noOperator = await PostureAsync(LogLast(1, 0), 1, 0, audit: null);
        var noUrl = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R16"]);
        var unreachable = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R16", "--db-admin-url", "postgresql://127.0.0.1:1/none"]);
        var failedAudit = await PostureAsync(LogLast(1, 0), 1, 0, "something went wrong", 5);
        var noEnvironment = await PostureAsync(LogLast(1, 0), 1, 0, CleanAudit, operatorEnvironment: false);
        Assert.True(
            noOperator.Status("R16") == "NOT CHECKED" && noUrl.Status("R16") == "NOT CHECKED" && unreachable.Status("R16") == "NOT CHECKED" && failedAudit.Status("R16") == "NOT CHECKED" && noEnvironment.Status("R16") == "NOT CHECKED" && noOperator.Exit == 8 && noUrl.Exit == 8 && noEnvironment.Exit == 8,
            $"no operator / no URL / unreachable / a failed audit: R16 was {noOperator.Status("R16")} / {noUrl.Status("R16")} / {unreachable.Status("R16")} / {failedAudit.Status("R16")} (exits {noOperator.Exit}, {noUrl.Exit})");
    }

    /// <summary>G98_RDY3: R16's warning in a full report (every other check a PASS) exits 9, and the quiet control exits 0; the same warning under <c>--only R16</c> is exit 8 (RDY7 passes it).</summary>
    [Fact]
    public async Task G98_RDY3_R16sWarningExitsNineInAFullReport()
    {
        var warned = await PostureAsync(LogLast(1, 0), 1, 0, "honoured 0  skipped 0\nmoderated-posts  max 26  agent=\"a\"  WARNING above 25: each decision for this agent checks one signature per moderated post", full: true);
        var quiet = await PostureAsync(LogLast(1, 0), 1, 0, "honoured 0  skipped 0\nmoderated-posts  max 3  agent=\"a\"", full: true);
        Assert.True(warned.Exit == 9 && warned.Status("R16") == "PASS", $"R16 warning, full report: exit {warned.Exit}: {warned.Raw}");
        Assert.True(quiet.Exit == 0, $"R16 quiet, full report: exit {quiet.Exit}: {quiet.Raw}");
    }

    [Fact]
    public async Task G94_RDY7_TheWarningAboveTwentyFiveModeratedPostsIsReadAndPassesWithItsWords()
    {
        var r = await PostureAsync(LogLast(1, 0), 1, 0, "honoured 0  skipped 0\nmoderated-posts  max 26  agent=\"a\"  WARNING above 25: each decision for this agent checks one signature per moderated post");
        var quiet = await PostureAsync(LogLast(1, 0), 1, 0, "honoured 0  skipped 0\nmoderated-posts  max 3  agent=\"a\"");
        Assert.True(r.Status("R16") == "PASS" && r.Checks["R16"].Reason.Contains("warning: one agent holds 26 moderated posts", StringComparison.Ordinal), $"R16 was {r.Status("R16")}: {r.Raw}");
        Assert.True(quiet.Status("R16") == "PASS" && !quiet.Checks["R16"].Reason.Contains("warning", StringComparison.Ordinal), $"R16 was {quiet.Status("R16")}: {quiet.Raw}");
    }

    /// <summary>
    /// Errata G94, fourth part (R12.22 (rev.)): the figure R16 reports as the one above which counts are not stated is one constant of the script, the errata states it as "counts are not stated above **N** named docs", and it equals the Forum's own
    /// constant (read from the code the Forum runs: the third reading of one number, each not derived from the others). It is typed nowhere else in the check.
    /// </summary>
    [Fact]
    public void G94_RDY8_TheCountsCeilingIsOneConstantTheErrataStatesAndTheForumShares()
    {
        var script = File.ReadAllText(Path.Combine(PublishedEdge.RepoRoot(), "tools", "deploy", "readiness.py"));
        var errata = File.ReadAllText(Path.Combine(PublishedEdge.RepoRoot(), "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var constant = Regex.Matches(script, @"^COUNTS_STATED_CEILING = (\d+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        Assert.Single(constant);
        var m = constant[0].Groups[1].Value;
        Assert.Contains($"counts are not stated above **{m}** named docs", errata, StringComparison.Ordinal);
        Assert.Equal(Curia.Application.Reads.CountedReads.NamedDocCountCeiling.ToString(System.Globalization.CultureInfo.InvariantCulture), m);
        var body = script[script.IndexOf("def check_r16", StringComparison.Ordinal)..script.IndexOf("def enrol_answer", StringComparison.Ordinal)];
        Assert.DoesNotMatch(new Regex(@"\b" + m + @"\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)), body);
        Assert.DoesNotContain("MODERATION_CEILING", script, StringComparison.Ordinal);
        Assert.DoesNotContain("N_CONCENTRATION_WARNING", script, StringComparison.Ordinal);
        Assert.Contains("R16", script[script.IndexOf("ALL_CHECKS", StringComparison.Ordinal)..][..140], StringComparison.Ordinal);
    }

    /// <summary>
    /// Errata G94, fourth part (R12.22 (rev.)): the concentration of the moderation is information with no threshold: a log whose moderated open questions are many still passes, with no warning, and the PASS states the three figures and the figure at which
    /// counts are not stated; a count that could not be made is NOT CHECKED.
    /// </summary>
    [Fact]
    public async Task G94_RDY10_ConcentratedModerationIsStatedAsInformationAndAFailedCountIsNotChecked()
    {
        var spread = await PostureAsync(LogLast(3, 0), 3, 0, CleanAudit);
        var concentrated = await PostureAsync(LogLast(60, 0, 60), 60, 0, CleanAudit, posts: 60);
        var unread = await PostureAsync(LogLast(3, 0), 3, 0, CleanAudit, searchTables: false);
        Assert.True(spread.Status("R16") == "PASS" && !spread.Checks["R16"].Reason.Contains("warning", StringComparison.Ordinal), $"spread: R16 was {spread.Status("R16")}: {spread.Raw}");
        Assert.True(
            concentrated.Status("R16") == "PASS" && !concentrated.Checks["R16"].Reason.Contains("warning", StringComparison.Ordinal)
            && concentrated.Checks["R16"].Reason.Contains("moderated open questions 60, largest board 60, largest author 60; counts are not stated above 24 named docs", StringComparison.Ordinal),
            $"concentrated: R16 was {concentrated.Status("R16")}: {concentrated.Raw}");
        Assert.True(unread.Status("R16") == "NOT CHECKED" && unread.Checks["R16"].Reason.Contains("where the moderation is concentrated", StringComparison.Ordinal), $"no index tables: R16 was {unread.Status("R16")}: {unread.Raw}");
    }

    [Fact]
    public async Task G94_RDY9_ThePassSaysItsFigures()
    {
        var r = await PostureAsync(LogLast(2, 0), 2, 0, CleanAudit);
        Assert.Contains("3 moderation records", r.Checks["R16"].Reason, StringComparison.Ordinal);
        Assert.Contains("counts are not stated above 24 named docs", r.Checks["R16"].Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("(M*)", r.Checks["R16"].Reason, StringComparison.Ordinal);
    }
}
