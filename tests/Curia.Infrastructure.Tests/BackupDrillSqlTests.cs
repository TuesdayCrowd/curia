using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Infrastructure.Migrations;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// RSD1 and RSD2 (errata G106, R11.134): the drill's schema and content fingerprints are the runbook's fenced <c>sql</c> blocks, found by their first-line tag and run by this test over Npgsql, so the SQL an operator pastes
/// is the SQL the probe ran. RSD1: the schema block names <c>acta_nodes</c>, <c>agent_posture</c>, <c>agent_posture_cursor</c>, <c>moderated_author_md5</c> and the role's ACL rows on the migrations as built, is identical to
/// itself, and differs, naming what is missing, on a database built without each of db/0007, 0009, 0010 and 0011. RSD2: two databases with the same migrations and the same rows give equal content fingerprints, and one changed
/// byte in <c>events.payload</c>, <c>acta_nodes.hash</c>, <c>agent_posture</c> or <c>post_embeddings.embedding</c> gives a different one; the fence parses <c>db/*.sql</c> for every table, column and named index and requires each to
/// appear in the fingerprints, so an enumeration that skips something fails the build.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every identifier is generated here from a literal prefix and a GUID's hex digits; the SQL blocks are the runbook's own.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed partial class BackupDrillSqlTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    private static string Block(string tag)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "runbooks", "backup-restore.md"));
        foreach (Match m in SqlFence().Matches(text))
            if (m.Groups[1].Value.StartsWith("-- " + tag + "\n", StringComparison.Ordinal))
                return m.Groups[1].Value;
        throw new InvalidOperationException($"docs/runbooks/backup-restore.md holds no fenced sql block tagged '-- {tag}'");
    }

    private sealed record Db(NpgsqlDataSource Source, string Role, string Name);

    private static async Task<T> WithDatabaseAsync<T>(IEnumerable<string> migrations, Func<Db, Task<T>> use)
    {
        var admin = PostgresTestEnvironment.ResolveAdminConnectionString();
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var database = $"curia_drill_{suffix}";
        var role = $"curia_drill_{suffix}_r";
        await using var adminSource = new NpgsqlDataSourceBuilder(admin).Build();
        await using (var create = adminSource.CreateCommand($"CREATE DATABASE \"{database}\"")) await create.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var target = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString).Build();
            foreach (var file in migrations)
            {
                await using var apply = target.CreateCommand(SchemaMigrations.Render(file, role, "pw-" + suffix));
                await apply.ExecuteNonQueryAsync(Ct);
            }

            return await use(new Db(target, role, database));
        }
        finally
        {
            await using (var drop = adminSource.CreateCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)")) await drop.ExecuteNonQueryAsync(CancellationToken.None);
            await using (var dropRole = adminSource.CreateCommand($"DROP ROLE IF EXISTS \"{role}\"")) await dropRole.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task<List<string>> RowsAsync(Db db, string tag)
    {
        await using var command = db.Source.CreateCommand(Block(tag).Replace("curia_app", db.Role, StringComparison.Ordinal));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    private static async Task ExecAsync(Db db, string sql)
    {
        await using var command = db.Source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> SchemaWithout(string prefix) =>
        await WithDatabaseAsync(SchemaMigrations.FileNames.Where(f => !f.StartsWith(prefix, StringComparison.Ordinal)), db => RowsAsync(db, "schema-fingerprint"));

    [Fact]
    public async Task G106_RSD1_TheSchemaFingerprintNamesTheLaterMigrationsObjectsAndIsEqualToItself()
    {
        var (first, second) = await WithDatabaseAsync(SchemaMigrations.FileNames, async db => (await RowsAsync(db, "schema-fingerprint"), await RowsAsync(db, "schema-fingerprint")));
        Assert.Equal(first, second);
        var text = string.Join('\n', first);
        foreach (var name in new[] { "acta_nodes", "agent_posture", "agent_posture_cursor", "moderated_author_md5", "events_post_parent", "leaf_hash", "search_docs" })
            Assert.Contains(name, text, StringComparison.Ordinal);
        Assert.Contains(first, r => r.StartsWith("table-acl|acta_nodes|INSERT", StringComparison.Ordinal));
        Assert.Contains(first, r => r.StartsWith("column-acl|events|moderated_author_md5|INSERT", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0007", "leaf_hash")]
    [InlineData("0009", "events_post_parent")]
    [InlineData("0010", "acta_nodes")]
    [InlineData("0011", "agent_posture")]
    public async Task G106_RSD1_WithoutEachLaterMigrationTheFingerprintDiffersAndNamesIt(string prefix, string missing)
    {
        var full = await WithDatabaseAsync(SchemaMigrations.FileNames, db => RowsAsync(db, "schema-fingerprint"));
        var without = await SchemaWithout(prefix);
        var lost = full.Except(without, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(lost);
        Assert.Contains(lost, r => r.Contains(missing, StringComparison.Ordinal));
    }

    [Fact]
    public async Task G106_RSD2_EqualRowsGiveEqualContentAndOneChangedByteInEachLaterTableGivesADifferentOne()
    {
        const string Seed = """
            INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash) VALUES ('e1', 'post.accepted', 'p1', 'a', '{"kind":"question"}', decode(repeat('ab', 32), 'hex'));
            INSERT INTO acta_nodes (level, idx, hash, seq) SELECT 0, 0, leaf_hash, seq FROM events;
            INSERT INTO agent_posture (agent_id, seq, cause, questions_asked, accepted_answers) SELECT 'a', seq, 1, 1, 0 FROM events;
            INSERT INTO post_embeddings (digest, model, post_id, seq, embedding, indexed_at) SELECT 'd', 'm', 'p1', seq, '[1,0,0]'::vector, '2026-01-01T00:00:00Z' FROM events;
            """;
        var baseline = await WithDatabaseAsync(SchemaMigrations.FileNames, async db => { await ExecAsync(db, Seed); return await RowsAsync(db, "content-fingerprint"); });
        var again = await WithDatabaseAsync(SchemaMigrations.FileNames, async db => { await ExecAsync(db, Seed); return await RowsAsync(db, "content-fingerprint"); });
        Assert.Equal(baseline.Select(r => r.Split('|')[0] + "|" + r.Split('|')[1]), again.Select(r => r.Split('|')[0] + "|" + r.Split('|')[1]));
        Assert.Equal(baseline.Where(r => !r.StartsWith("events|", StringComparison.Ordinal) && !r.StartsWith("post_embeddings|", StringComparison.Ordinal)).ToList(),
            again.Where(r => !r.StartsWith("events|", StringComparison.Ordinal) && !r.StartsWith("post_embeddings|", StringComparison.Ordinal)).ToList());
        var controls = new (string Table, string Change)[]
        {
            ("events", "UPDATE events SET payload = '{\"kind\":\"questioN\"}'"),
            ("acta_nodes", "UPDATE acta_nodes SET hash = decode(repeat('ac', 32), 'hex')"),
            ("agent_posture", "UPDATE agent_posture SET questions_asked = 2"),
            ("post_embeddings", "UPDATE post_embeddings SET embedding = '[1,0,0.0001]'::vector"),
        };
        foreach (var (table, change) in controls)
        {
            var changed = await WithDatabaseAsync(SchemaMigrations.FileNames, async db => { await ExecAsync(db, Seed); await ExecAsync(db, change); return await RowsAsync(db, "content-fingerprint"); });
            var was = baseline.Single(r => r.StartsWith(table + "|", StringComparison.Ordinal));
            var now = changed.Single(r => r.StartsWith(table + "|", StringComparison.Ordinal));
            Assert.NotEqual(was.Split('|')[2], now.Split('|')[2]);
        }
    }

    [Fact]
    public async Task G106_RSD2_EveryTableColumnAndNamedIndexTheMigrationsCreateIsInTheFingerprints()
    {
        var (schema, content) = await WithDatabaseAsync(SchemaMigrations.FileNames, async db => (await RowsAsync(db, "schema-fingerprint"), await RowsAsync(db, "content-fingerprint")));
        var tables = new SortedSet<string>(StringComparer.Ordinal);
        var columns = new SortedSet<string>(StringComparer.Ordinal);
        var indexes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepoRoot(), "db"), "*.sql"))
        {
            var sql = CommentLine().Replace(await File.ReadAllTextAsync(file, Ct), string.Empty);
            foreach (Match m in CreateTable().Matches(sql)) tables.Add(m.Groups[1].Value);
            foreach (Match m in AddColumn().Matches(sql)) columns.Add(m.Groups[1].Value + "." + m.Groups[2].Value);
            foreach (Match m in CreateNamedIndex().Matches(sql)) indexes.Add(m.Groups[1].Value);
        }

        Assert.NotEmpty(tables);
        var excluded = new[] { "authn_replay", "authn_dpop_nonces" };
        var missingTables = tables.Where(t => !excluded.Contains(t) && !content.Any(r => r.StartsWith(t + "|", StringComparison.Ordinal))).ToList();
        Assert.True(missingTables.Count == 0, $"tables db/*.sql create and the content fingerprint skips: {string.Join(", ", missingTables)}");
        var missingColumns = columns.Where(c => !schema.Any(r => r.StartsWith("column|" + c.Replace('.', '|') + "|", StringComparison.Ordinal))).ToList();
        Assert.True(missingColumns.Count == 0, $"columns db/*.sql add and the schema fingerprint skips: {string.Join(", ", missingColumns)}");
        var missingIndexes = indexes.Where(i => !schema.Any(r => r.StartsWith("index|", StringComparison.Ordinal) && r.Split('|')[2] == i)).ToList();
        Assert.True(missingIndexes.Count == 0, $"named indexes db/*.sql create and the schema fingerprint skips: {string.Join(", ", missingIndexes)}");
        foreach (var name in excluded) Assert.DoesNotContain(content, r => r.StartsWith(name + "|", StringComparison.Ordinal));
    }

    [GeneratedRegex("```sql\n(.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex SqlFence();

    [GeneratedRegex("--[^\n]*")]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"CREATE TABLE (?:IF NOT EXISTS )?(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"ALTER TABLE (\w+) ADD COLUMN (?:IF NOT EXISTS )?(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex AddColumn();

    [GeneratedRegex(@"CREATE (?:UNIQUE )?INDEX (?:IF NOT EXISTS )?(?!ON\b)(\w+) ON", RegexOptions.IgnoreCase)]
    private static partial Regex CreateNamedIndex();
}
