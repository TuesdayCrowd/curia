using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// SA12 (S2, amendment 3, ruling 3): the digest clause is served by <c>events_post_digest</c> at every caller's maximum count, read from the planner's own default plan (no <c>enable_seqscan</c> override) over a
/// log of 25,000 events, and returns the rows the digests name. A plan read over a few hundred rows chooses the index whatever the statement says, so the probe's log is the size at which the planner's
/// row estimate for a long list of digests makes a sequential scan the cheaper plan.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class DigestClausePlanTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Events = 25_000;

    /// <summary>The callers' maxima (guard and checks 1, the dedupe's neighbours 50, the batch route 64, S2's refetch 200) and the bound the brief asks every clause to hold.</summary>
    public static TheoryData<int> Counts => new() { 1, 50, 64, 200, 1000 };

    private async Task<string> SceneAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);

        // Every event is a post, a key or an enrolment (60 percent posts); a post's digest is 71 bytes and distinct, as a server-made digest is.
        await using var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            SELECT 'e' || g, CASE WHEN g % 5 < 3 THEN 'post.accepted' WHEN g % 5 = 3 THEN 'agent.enrolled' ELSE 'log.key' END,
                   'agg' || (g % 4000), 'actor' || (g % 50),
                   CASE WHEN g % 5 < 3 THEN jsonb_build_object('digest', 'sha256:' || md5(g::text) || md5((g + 1)::text), 'kind', 'question', 'board', 'b')
                        ELSE jsonb_build_object('kid', 'k' || g) END
            FROM generate_series(1, {{Events}}) g;
            """, connection);
        await fill.ExecuteNonQueryAsync(Ct);
        await using var analyze = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events;", connection);
        await analyze.ExecuteNonQueryAsync(Ct);
        return schema;
    }

    /// <summary>The digests of the first <paramref name="count"/> posts (posts are the generated numbers whose remainder mod 5 is below 3) spread across the log.</summary>
    private static string[] DigestsOf(NpgsqlConnection connection, string schema, int count)
    {
        using var command = new NpgsqlCommand(
            $"""
            SELECT payload->>'digest' FROM "{schema}".events WHERE event_type = 'post.accepted' AND seq % 7 = 0 ORDER BY seq LIMIT {count};
            """, connection);
        var list = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) list.Add(reader.GetString(0));
        return [.. list];
    }

    [Theory]
    [MemberData(nameof(Counts))]
    public async Task SA12_TheDigestClauseNamesItsIndexUnderTheDefaultPlannerAtEveryCallersMaximum(int count)
    {
        var schema = await SceneAsync();
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        var digests = DigestsOf(connection, schema, count);
        Assert.Equal(count, digests.Length);

        var (sql, parameter) = PostgresPlanReader.Statement(ReadClause.PostsWithDigest(digests), $"\"{schema}\".events", "seq");

        await using var explain = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql.TrimEnd(';'), connection);
        explain.Parameters.Add(new NpgsqlParameter(parameter!.ParameterName, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = parameter.Value });
        var plan = (string)(await explain.ExecuteScalarAsync(Ct))!;

        Assert.DoesNotContain("\"Seq Scan\"", plan, StringComparison.Ordinal);
        Assert.Contains("events_post_digest", plan, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Counts))]
    public async Task SA12_TheDigestClauseReturnsTheRowsTheDigestsNameAndNoOther(int count)
    {
        var schema = await SceneAsync();
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        var digests = DigestsOf(connection, schema, count);

        // The expected rows by the event table's own unique key, never by the clause's predicate.
        var expected = new List<long>();
        await using (var seqs = new NpgsqlCommand(
            $"""
            SELECT seq FROM "{schema}".events WHERE event_type = 'post.accepted' AND md5((payload->>'digest')) = ANY(ARRAY(SELECT md5(v) FROM unnest(@d) v)) AND payload->>'digest' = ANY(@d) ORDER BY seq;
            """, connection))
        {
            seqs.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = digests });
            await using var reader = await seqs.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) expected.Add(reader.GetInt64(0));
        }

        Assert.Equal(count, expected.Count);

        var (sql, parameter) = PostgresPlanReader.Statement(ReadClause.PostsWithDigest(digests), $"\"{schema}\".events", "seq");
        var actual = new List<long>();
        await using (var run = new NpgsqlCommand(sql.TrimEnd(';') + " ORDER BY seq", connection))
        {
            run.Parameters.Add(new NpgsqlParameter(parameter!.ParameterName, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = parameter.Value });
            await using var reader = await run.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) actual.Add(reader.GetInt64(0));
        }

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task SA12_TwoHundredDigestsAreAnsweredInUnderEightMillisecondsAtTheMedian()
    {
        var schema = await SceneAsync();
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        var digests = DigestsOf(connection, schema, 200);
        var (sql, parameter) = PostgresPlanReader.Statement(ReadClause.PostsWithDigest(digests), $"\"{schema}\".events", "seq");

        var times = new List<double>();
        for (var i = 0; i < 9; i++)
        {
            await using var run = new NpgsqlCommand(sql, connection);
            run.Parameters.Add(new NpgsqlParameter(parameter!.ParameterName, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = parameter.Value });
            var watch = Stopwatch.StartNew();
            await using (var reader = await run.ExecuteReaderAsync(Ct))
                while (await reader.ReadAsync(Ct)) { }
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        Assert.True(times[times.Count / 2] <= 8, $"p50 {times[times.Count / 2]:F1} ms over 200 digests");
    }
}
