using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests.Reads;
using Curia.Domain;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// PL16 and PL17 (errata G94, Q-E): the moderation key column and the cost of a decision in the number of records. <b>PL16</b>: on a generated log a decision is the same whether the column is written by the append, every key is NULL (as
/// before a backfill) or <c>backfill-leaves</c> keyed it, and the read of a fully keyed log touches no row of another author's moderated post (a silently slow read is the failure a decision's equality cannot see). <b>PL17</b>: the rows a
/// caller with no moderated post reads are the same at 0, 100 and 1,000 records of other authors.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CountedStandingKeyTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private async Task ExecAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> FactsAsync(PostgresEventStore store, int seed)
    {
        var lines = new List<string>();
        foreach (var name in CountedScene.AgentsOf(seed))
        {
            var read = await AgentRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(name), new AgentReadOptions(Posture: true, Findings: true, Acceptances: true), Ct);
            Assert.False(read.ServedByFold);
            lines.Add($"{name}: {Require(read.Posture)} | T1 {read.Standing?.ReachedT1At}");
        }

        return string.Join("\n", lines);
    }

    [Fact]
    public async Task PL16_AKeyedANullAndABackfilledColumnDecideAlikeAndTheKeyedReadTouchesNoOtherAuthorsRecord()
    {
        const int seed = 5;
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        _ = await CountedScene.RunAsync(store, seed, _ => Task.CompletedTask, Ct);
        Assert.True(await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events WHERE moderated_author_md5 IS NOT NULL") >= 4, "the scene wrote too few keyed records");

        var keyed = await FactsAsync(store, seed);

        // The tuple probe: a caller's read returns the records keyed to its own posts, and no other author's.
        var all = Require(await store.ReadAllAsync(Ct));
        string? RootAuthor(string aggregate) => all.FirstOrDefault(e => e.AggregateId.Value == aggregate && e.Event.Type.Value == "post.accepted")?.Event.Actor?.Value;
        foreach (var name in CountedScene.AgentsOf(seed))
        {
            var read = await AgentRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(name), AgentReadOptions.PostureOnly, Ct);
            var returned = read.Slice.Rows.Where(r => r.Event.Event.Type.Value == "moderation.applied").Select(r => RootAuthor(r.Event.AggregateId.Value)).ToArray();
            Assert.True(returned.All(a => a == name), $"{name}: the read returned a record of {returned.FirstOrDefault(a => a != name)}");
            Assert.Equal(all.Count(e => e.Event.Type.Value == "moderation.applied" && RootAuthor(e.AggregateId.Value) == name), returned.Length);
        }

        await ExecAsync($"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'");
        var unkeyed = await FactsAsync(store, seed);
        Assert.Equal(keyed, unkeyed);

        await using (var owner = new PostgresLeafBackfill(fixture.AdminDataSource, schema))
        {
            var done = Require(await owner.RunAsync(Ct));
            Assert.True(done.ModerationKeysFilled >= 4);
        }

        Assert.Equal(keyed, await FactsAsync(store, seed));
    }

    [Fact]
    public async Task PL17_ACallerWithNoModeratedPostReadsTheSameRowsAtZeroOneHundredAndOneThousandOtherRecords()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        const string quiet = "https://agents.example/quiet";
        _ = await CountedScene.RunAsync(store, 9, _ => Task.CompletedTask, Ct);

        async Task<int> RowsAsync()
        {
            var read = await AgentRead.ReadAsync(store, ReadScene.Verifier, Typed.Agent(quiet), AgentReadOptions.PostureOnly, Ct);
            Assert.False(read.ServedByFold);
            return read.Slice.Rows.Count;
        }

        var counts = new List<int> { await RowsAsync() };
        var made = 0;
        foreach (var target in new[] { 100, 1000 })
        {
            // Records keyed to other authors, in the thousands: raw rows, as the owner (the read returns by key and never verifies them).
            await ExecAsync(
                $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload, moderated_author_md5) " +
                $"SELECT 'm{made}-' || g, 'moderation.applied', 'other-' || (g % 40), 'operator:t', '{{}}'::jsonb, md5('another-author-' || (g % 40)) FROM generate_series(1, {target - made}) g");
            made = target;
            await ExecAsync($"INSERT INTO \"{schema}\".agent_posture_cursor (seq) SELECT max(seq) FROM \"{schema}\".events");
            counts.Add(await RowsAsync());
        }

        Assert.True(counts.Distinct().Count() == 1, "the rows a decision reads grew with other authors' records: " + string.Join(", ", counts));

        // And the same agent with k of its own records reads k more, the plan's only growth.
        await ExecAsync(
            $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload) VALUES " +
            $"('mine-1', 'post.accepted', 'mine-1', '{quiet}', '{{\"post_id\":\"mine-1\",\"author\":\"{quiet}\",\"kind\":\"comment\"}}'::jsonb), ('mine-2', 'post.accepted', 'mine-2', '{quiet}', '{{\"post_id\":\"mine-2\",\"author\":\"{quiet}\",\"kind\":\"comment\"}}'::jsonb)");
        await ExecAsync(
            $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload, moderated_author_md5) VALUES ('mrec-1', 'moderation.applied', 'mine-1', 'operator:t', '{{}}'::jsonb, md5('{quiet}')), ('mrec-2', 'moderation.applied', 'mine-2', 'operator:t', '{{}}'::jsonb, md5('{quiet}'))");
        await ExecAsync($"INSERT INTO \"{schema}\".agent_posture_cursor (seq) SELECT max(seq) FROM \"{schema}\".events");
        Assert.Equal(counts[0] + 4, await RowsAsync());   // two posts and their two records: the plan's only growth is the caller's own
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
