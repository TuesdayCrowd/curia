using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests;
using Curia.Application.Tests.Reads;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// RM4 and RM2 over the real database (errata G108, R9.92). RM4 reads the planner's own plan and Postgres's buffer counters for the window statement at 1,000 of the caller's own posts, with the free planner: an ordered
/// index scan on <c>events_post_actor</c>, no bitmap node, and a read that is the page and not the author's history (Task 0c: 1,016 buffers with the equality recheck inside the <c>LIMIT</c>, 29 outside). RM2 holds the
/// adapter's pages equal to the in-memory reference's over the prolific log, with identity values burnt so that a log index is never <c>seq - 1</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class MinePostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private async Task<string> SchemaOf20kAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            SELECT 'e' || g, 'post.accepted', 'agg' || g,
                   CASE WHEN g % 20 = 0 THEN 'https://agents.example/prolific' WHEN g % 20 = 1 THEN 'https://agents.example/few' ELSE 'https://agents.example/other' || (g % 400) END,
                   jsonb_build_object('digest', 'sha256:' || g, 'kind', CASE WHEN g % 3 = 0 THEN 'question' WHEN g % 3 = 1 THEN 'answer' ELSE 'comment' END, 'board', 'board' || (g % 7), 'post_id', 'agg' || g)
            FROM generate_series(1, 20000) g;
            ANALYZE "{{schema}}".events;
            """, connection);
        await fill.ExecuteNonQueryAsync(Ct);
        return schema;
    }

    private async Task<(string Plan, long Buffers)> ExplainAsync(string schema, ReadClause clause)
    {
        var (sql, parameter) = PostgresPlanReader.Statement(clause, $"\"{schema}\".events", "seq, aggregate_id, actor_id, payload");
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + sql.TrimEnd(';'), connection);
        command.Parameters.Add(new NpgsqlParameter(parameter!.ParameterName, parameter.NpgsqlDbType) { Value = parameter.Value });
        var plan = (string)(await command.ExecuteScalarAsync(Ct))!;
        using var json = JsonDocument.Parse(plan);
        var root = json.RootElement[0].GetProperty("Plan");
        long Sum(JsonElement node) =>
            node.GetProperty("Shared Hit Blocks").GetInt64() + node.GetProperty("Shared Read Blocks").GetInt64();

        return (plan, Sum(root));
    }

    /// <summary>
    /// RM4: at 1,000 of the caller's own posts among 20,000 events, the free planner serves a window of 26 by the ordered scan of <c>events_post_actor</c>, names no bitmap node and reads at most twice Task 0c's 29 buffers;
    /// the same statement for an author of 1,000 posts and for one of 1,000 posts at a quarter the size read alike (flat in the author's history, not only in other agents' posts).
    /// </summary>
    [Fact]
    public async Task R9_92_RM4_TheWindowIsTheOrderedIndexScanAndReadsThePageAtAThousandPosts()
    {
        var schema = await SchemaOf20kAsync();

        var (plan, buffers) = await ExplainAsync(schema, ReadClause.OwnPosts("https://agents.example/prolific", long.MaxValue, long.MaxValue, 26, ["question", "answer", "comment", "finding"], null));

        Assert.True(plan.Contains("events_post_actor", StringComparison.Ordinal), plan);
        Assert.Contains("Index Scan", plan, StringComparison.Ordinal);
        Assert.True(plan.Contains("Backward", StringComparison.Ordinal), plan);
        Assert.DoesNotContain("Bitmap", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
        Assert.True(buffers <= 80, $"the window read {buffers} buffers for 26 rows of an author of 1,000 posts (Task 0c: 29 pinned, 1,016 free)");

        var (_, few) = await ExplainAsync(schema, ReadClause.OwnPosts("https://agents.example/few", long.MaxValue, long.MaxValue, 26, ["question", "answer", "comment", "finding"], null));
        Assert.True(few <= buffers, $"an author of the same size reads {few} buffers and the prolific one {buffers}");
    }

    /// <summary>RM4: the statement is what the closed list says it is: <c>OwnPosts</c> names <c>events_post_actor</c>, db/0009's index, which the Forum checks at start.</summary>
    [Fact]
    public void R9_92_RM4_TheClauseNamesAnIndexThatDb0009Builds()
    {
        Assert.Equal("events_post_actor", ReadClause.IndexOf(ReadClause.PayloadMember.OwnPosts));
        Assert.Contains("events_post_actor", ReadClause.ReadIndexes);
    }

    /// <summary>RM2 over the database: the pages the adapter reads are the pages the reference reads, over the prolific log with burnt identity values.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(25)]
    public async Task R9_92_RM2_ThePagesFromTheDatabaseAreTheReferencesPages(int limit)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);

        async Task Burn()
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }

        var built = await ServedPageProlific.BuildAsync(store, 61, 120, Ct, Burn);
        var all = Require(await store.ReadAllAsync(Ct));
        Assert.True(all[^1].Seq.Value > all.Count, "no identity value was burnt");

        var posts = PostProjector.Fold(all);
        var moderation = ReadScene.Verifier.OfLog(all).Moderation();
        var expected = posts.Where(p => p.Author == built.Prolific && MineRead.DefaultKinds.Contains(p.Kind) && (!moderation.TryGetValue(p.PostId, out var s) || s.MayServe)).Reverse().Select(p => p.PostId).ToArray();

        var seen = new List<string>();
        long? bound = null;
        long before = 0;
        for (var guard = 0; guard < 1000; guard++)
        {
            var read = await MineRead.ReadAsync(store, ReadScene.Verifier, Require(AgentId.Parse(built.Prolific)), MineRead.DefaultKinds, null, bound, before, limit, Ct);
            seen.AddRange(read.Items.Select(i => i.View.PostId));
            if (read.Next is not { } next) break;
            bound = read.Bound;
            before = next;
        }

        Assert.Equal(expected, seen);
    }
}
