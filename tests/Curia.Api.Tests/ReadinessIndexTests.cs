using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// G88_RDY28 to G88_RDY31 (errata G88, R12.19): readiness R15, the log's discussion posts against the posts the keyword index holds under its newest version. A log with discussion posts, votes and verifications passes when the
/// counts match (votes and verifications are not discussion posts); an index that lacks a post FAILs naming both counts, and one that holds an extra FAILs too; a check that could not read both counts is NOT CHECKED and never PASS.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every identifier is generated here from a literal prefix and a GUID's hex digits.")]
public sealed partial class ReadinessScriptTests
{
    private const int DiscussionPosts = 3;

    /// <summary>A log of three discussion posts (a question, an answer, a comment), two votes, a verification and an event that is no post; an older index version of one document and the newest of <paramref name="indexed"/>.</summary>
    private async Task<Report> IndexAsync(int indexed)
    {
        forumConnection = forum.ConnectionString;
        var name = $"curia_rdy_i_{Guid.NewGuid():N}"[..28];
        var admin = new NpgsqlConnectionStringBuilder(forumConnection) { Database = "postgres" }.ConnectionString;
        try
        {
            await using (var source = new NpgsqlDataSourceBuilder(admin).Build())
            await using (var create = source.CreateCommand($"CREATE DATABASE \"{name}\"")) await create.ExecuteNonQueryAsync(Ct);
            await using var target = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString).Build();
            await using var fill = target.CreateCommand(
                "CREATE TABLE events (seq bigint NOT NULL, event_type text NOT NULL, payload jsonb NOT NULL); " +
                "INSERT INTO events VALUES (0, 'post.accepted', '{\"kind\":\"question\"}'), (1, 'post.accepted', '{\"kind\":\"question\"}'), (2, 'post.accepted', '{\"kind\":\"answer\"}'), (3, 'post.accepted', '{\"kind\":\"comment\"}'), " +
                "(4, 'post.accepted', '{\"kind\":\"vote\"}'), (5, 'post.accepted', '{\"kind\":\"vote\"}'), (6, 'post.accepted', '{\"kind\":\"verification\"}'), (7, 'agent.enrolled', '{\"kind\":\"question\"}'); " +
                "CREATE TABLE search_index_versions (index_version int NOT NULL); INSERT INTO search_index_versions VALUES (1), (2); " +
                "CREATE TABLE search_docs (seq bigint NOT NULL, index_version int NOT NULL); INSERT INTO search_docs VALUES (1, 1); " +
                $"INSERT INTO search_docs SELECT g, 2 FROM generate_series(1, {indexed}) AS g");
            await fill.ExecuteNonQueryAsync(Ct);
            return await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R15", "--db-admin-url", AdminUrl(forumConnection, name)]);
        }
        finally
        {
            await DropDatabaseAsync(forum, name);
        }
    }

    [Fact]
    public async Task G88_RDY28_EqualCountsPassAndVotesAndVerificationsAreNotDiscussionPosts()
    {
        var r = await IndexAsync(DiscussionPosts);
        Assert.True(r.Status("R15") == "PASS" && r.Checks["R15"].Reason.Contains("3 discussion posts and the keyword index holds 3", StringComparison.Ordinal), $"R15 was {r.Status("R15")}: {r.Raw}");
    }

    [Fact]
    public async Task G88_RDY29_AnIndexThatLacksAPostFailsNamingBothCounts()
    {
        var r = await IndexAsync(DiscussionPosts - 1);
        Assert.True(r.Status("R15") == "FAIL" && r.Checks["R15"].Reason.Contains("3 discussion posts and the keyword index holds 2", StringComparison.Ordinal) && r.Checks["R15"].Reason.Contains("search-audit", StringComparison.Ordinal), $"R15 was {r.Status("R15")}: {r.Raw}");
    }

    [Fact]
    public async Task G88_RDY30_AnIndexThatHoldsAnExtraFailsToo()
    {
        var r = await IndexAsync(DiscussionPosts + 1);
        Assert.True(r.Status("R15") == "FAIL" && r.Checks["R15"].Reason.Contains("3 discussion posts and the keyword index holds 4", StringComparison.Ordinal), $"R15 was {r.Status("R15")}: {r.Raw}");
    }

    [Fact]
    public async Task G88_RDY31_ACountThatCouldNotBeMadeIsNotCheckedNeverPassed()
    {
        var noUrl = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R15"]);
        var unreachable = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R15", "--db-admin-url", "postgresql://127.0.0.1:1/none"]);
        forumConnection = forum.ConnectionString;
        var name = $"curia_rdy_i_{Guid.NewGuid():N}"[..28];
        var admin = new NpgsqlConnectionStringBuilder(forumConnection) { Database = "postgres" }.ConnectionString;
        Report noTables;
        try
        {
            await using (var source = new NpgsqlDataSourceBuilder(admin).Build())
            await using (var create = source.CreateCommand($"CREATE DATABASE \"{name}\"")) await create.ExecuteNonQueryAsync(Ct);
            noTables = await ReadinessAsync(["--origin", "http://127.0.0.1:1", "--only", "R15", "--db-admin-url", AdminUrl(forumConnection, name)]);
        }
        finally
        {
            await DropDatabaseAsync(forum, name);
        }

        Assert.True(noUrl.Status("R15") == "NOT CHECKED" && unreachable.Status("R15") == "NOT CHECKED" && noTables.Status("R15") == "NOT CHECKED" && noUrl.Exit == 8,
            $"no URL / unreachable / no tables: R15 was {noUrl.Status("R15")} / {unreachable.Status("R15")} / {noTables.Status("R15")} (exit {noUrl.Exit})");
    }
}
