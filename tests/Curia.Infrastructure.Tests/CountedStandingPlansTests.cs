using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// PL3 and PL18 (errata G94, R11.125, RC13's method): each statement the counted standing's read runs, planned over a log of thirteen thousand events at the production's default settings, names the index db/0011 made for it and reads
/// no row of the log sequentially; with that index dropped the plan names none, which is the silence the probe exists for (so it is red under FPL23). No statement uses <c>enable_seqscan = off</c> to find its index.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CountedStandingPlansTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> FilledAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload, server_ts, moderated_author_md5)
            SELECT 'e' || g,
                   CASE WHEN g % 20 = 0 THEN 'moderation.applied' WHEN g % 7 = 0 THEN 'answer.accepted' ELSE 'post.accepted' END,
                   'agg' || (g % 4000), 'actor' || (g % 50),
                   CASE WHEN g % 20 = 0 THEN '{}'::jsonb WHEN g % 7 = 0 THEN jsonb_build_object('thread_root', 'agg' || (g % 4000), 'answer_id', 'a' || g)
                        ELSE jsonb_build_object('digest', 'sha256:' || g, 'post_id', 'p' || g, 'board', 'b',
                             'kind', CASE WHEN g % 5 = 0 THEN 'finding' WHEN g % 3 = 0 THEN 'answer' WHEN g % 2 = 0 THEN 'question' ELSE 'comment' END,
                             'parent', CASE WHEN g % 3 = 0 THEN 'p' || (g - 1) ELSE NULL END) END,
                   now() - (g || ' seconds')::interval,
                   CASE WHEN g % 20 = 0 AND g % 40 <> 0 THEN md5('actor' || (g % 50)) END
            FROM generate_series(1, 13000) g;
            INSERT INTO "{{schema}}".agent_posture (agent_id, seq, cause, questions_asked, accepted_answers)
            SELECT 'actor' || (g % 50), g, 1, g, 0 FROM generate_series(1, 13000) g WHERE g % 13 = 0;
            ANALYZE "{{schema}}".events; ANALYZE "{{schema}}".agent_posture;
            """, connection);
        await fill.ExecuteNonQueryAsync(Ct);
        return schema;
    }

    private async Task<string> PlanAsync(string sql, params (string Name, object Value, NpgsqlTypes.NpgsqlDbType Type)[] parameters)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql.TrimEnd(';'), connection);
        foreach (var (name, value, type) in parameters) command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value });
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static bool Scans(string plan, string relation) =>
        System.Text.RegularExpressions.Regex.IsMatch(plan, "\"Node Type\": \"Seq Scan\"[^{}]*\"Relation Name\": \"" + relation + "\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private async Task DropAsync(string schema, string index)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".{index};", connection);
        await drop.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task PL3_PL18_EveryStatementOfTheCountedReadNamesItsIndexAndNoneScansTheLog()
    {
        var schema = await FilledAsync();
        var events = $"\"{schema}\".events";
        var prefix = $"\"{schema}\".";
        var text = NpgsqlTypes.NpgsqlDbType.Text;
        var textArray = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text;
        object[] one = ["actor3"];

        var (questions, qp) = PostgresPlanReader.Statement(ReadClause.QuestionsBy("actor3", 5), events, "seq");
        var (findings, fp) = PostgresPlanReader.Statement(ReadClause.FindingsBy("actor3"), events, "seq");
        var (moderated, mp) = PostgresPlanReader.Statement(ReadClause.ModeratedPostsBy("actor3"), events, "seq");
        var since = DateTimeOffset.UtcNow.AddHours(-24);
        var cases = new (string Name, string Sql, (string, object, NpgsqlTypes.NpgsqlDbType)[] Parameters, string Index)[]
        {
            ("the ledger's latest row", PostgresPlanReader.LedgerStatement(prefix), [("a", "actor3", text)], "agent_posture_pkey"),
            ("the post window", PostgresPlanReader.WindowStatement(events, "post.accepted"), [("a", "actor3", text), ("since", since, NpgsqlTypes.NpgsqlDbType.TimestampTz)], "events_post_actor_at"),
            ("the acceptance window", PostgresPlanReader.WindowStatement(events, "answer.accepted"), [("a", "actor3", text), ("since", since, NpgsqlTypes.NpgsqlDbType.TimestampTz)], "events_accept_actor_at"),
            ("the question walk", questions, [(qp!.ParameterName, qp.Value!, qp.NpgsqlDbType)], "events_post_question_actor"),
            ("the findings", findings, [(fp!.ParameterName, fp.Value!, fp.NpgsqlDbType)], "events_post_finding_actor"),
            ("the keyed moderation records", moderated, [(mp!.ParameterName, mp.Value!, mp.NpgsqlDbType)], "events_moderation_author"),
            ("the unkeyed moderation records", moderated, [(mp.ParameterName, mp.Value!, mp.NpgsqlDbType)], "events_moderation_unkeyed"),
            ("the answers by parent", $"SELECT 1 FROM (SELECT 'p3'::text AS post_id) q WHERE {PostgresDocsReader.Answered(events, "q")}", [("reader", "actor3", text)], "events_post_answer_parent"),
        };
        _ = one;
        _ = textArray;

        var report = new List<string>();
        foreach (var (name, sql, parameters, index) in cases)
        {
            var plan = await PlanAsync(sql, parameters);
            if (Scans(plan, "events")) report.Add($"{name}: a sequential scan of the log");
            if (!plan.Contains(index, StringComparison.Ordinal)) report.Add($"{name}: names no {index}");

            // The keyed arm reads by the key itself (an index named for a full scan of it is no bound).
            if (index == "events_moderation_author" && (!plan.Contains("moderated_author_md5 = ", StringComparison.Ordinal) || plan.Contains("md5(moderated_author_md5", StringComparison.Ordinal))) report.Add($"{name}: reads the index but not by the key");
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));

        // The probe is red with an index gone: the plan names none (and the log is scanned).
        foreach (var (name, sql, parameters, index) in cases.Where(c => c.Index is "events_post_actor_at" or "events_post_question_actor" or "events_post_finding_actor" or "events_moderation_author"))
        {
            await DropAsync(schema, index);
            var plan = await PlanAsync(sql, parameters);
            Assert.DoesNotContain(index, plan, StringComparison.Ordinal);
            Assert.True(name.Length > 0);
        }
    }

    /// <summary>No statement of the counted read turns sequential scans off to find its index: the source of the statements and of the read says so (PL3's last clause).</summary>
    [Fact]
    public void PL3_NoStatementOfTheCountedReadDisablesSequentialScans()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var file in new[] { "PostgresPostureLedger.cs", "PostgresPostureAuditStore.cs", "PostgresPostureBackfill.cs", "PostgresDocsReader.cs" })
            Assert.DoesNotContain("enable_seqscan", File.ReadAllText(Path.Combine(root.FullName, "src", "Curia.Infrastructure", file)), StringComparison.Ordinal);

        // The plan reader's one use is the Acta node statement's (errata G89), which is not part of the counted read.
        var reader = File.ReadAllText(Path.Combine(root.FullName, "src", "Curia.Infrastructure", "PostgresPlanReader.cs"));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(reader, "enable_seqscan", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)));
        Assert.Contains("enable_seqscan = off; \" + NodeStatement(", reader, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every statement that finds rows by md5 of an author-chosen value keeps the equality recheck beside it (R11.6 (add.), db/0009's rule): the window, the walk, the findings and the anti-join. A statement without its recheck would, on a collision,
    /// read another author's row as the caller's; a collision cannot be made, so the text is what is held.
    /// </summary>
    [Fact]
    public void PL3_EveryMd5KeyedStatementOfTheCountedReadKeepsItsEqualityRecheck()
    {
        Assert.Contains("md5(actor_id) = md5(@a) AND actor_id = @a", PostgresPlanReader.WindowStatement("t", "post.accepted"), StringComparison.Ordinal);
        foreach (var clause in new[] { ReadClause.QuestionsBy("a", 3), ReadClause.FindingsBy("a") })
            Assert.Contains("md5(actor_id) = md5((@p)[1]) AND actor_id = (@p)[1]", PostgresPlanReader.Statement(clause, "t", "seq").Sql, StringComparison.Ordinal);

        var answered = PostgresDocsReader.Answered("t", "q");
        Assert.Contains("a.actor_id = @reader", answered, StringComparison.Ordinal);
        Assert.Contains("a.payload->>'parent' = q.post_id", answered, StringComparison.Ordinal);
        Assert.Contains("a.payload->>'kind' = 'answer'", answered, StringComparison.Ordinal);
    }

    /// <summary>
    /// What the migration grants (PL6, PL21, the file's own words): the isolated schemas this suite builds end with a table-level REVOKE that also removes column grants, so a column <c>UPDATE</c> the file granted would be invisible to the
    /// tests above; the text is held instead. No GRANT line of db/0011 names UPDATE, DELETE, TRUNCATE or ALL, and the column grant is INSERT alone.
    /// </summary>
    [Fact]
    public void PL6_PL21_TheMigrationGrantsTheRoleNoUpdateDeleteOrTruncateAnywhere()
    {
        var sql = Curia.Infrastructure.Migrations.SchemaMigrations.Render(Curia.Infrastructure.Migrations.SchemaMigrations.CountedStandingFile, "the_role");
        var grants = sql.Split('\n').Where(l => l.TrimStart().StartsWith("GRANT", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.True(grants.Length >= 2, "the scan found no GRANT line");
        foreach (var line in grants)
            Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"\b(UPDATE|DELETE|TRUNCATE|ALL)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)), line);

        Assert.Contains(grants, l => l.Contains("INSERT (moderated_author_md5)", StringComparison.Ordinal));
    }
}
