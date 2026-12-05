using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// The detectors of the counted standing over the real database (errata G94, R11.125, R11.126): the audit reads the ledger and the cursor and the moderation key column in one snapshot (PL8's audit half, PL15's recomputation, PL21's
/// wrong non-NULL value), the k reading names the agent with the most moderated posts, and the start check asks the catalogue and the cursor. <b>Oracle:</b> hand-written expectations beside each tamper, made as the database owner
/// (the application role cannot UPDATE).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostureAuditPostgresTests(PostgresDatabaseFixture fixture)
{
    private const string A = "https://agents.example/a", B = "https://agents.example/b";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private int _n;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private string Id() => "01AUP" + (++_n).ToString("D21", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonValue.Object Obj(params (string Key, string Value)[] members) => new([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(m.Value)))]);

    private async Task<(PostgresEventStore Store, string Schema)> NewAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        return (new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema), schema);
    }

    private async Task PostAsync(PostgresEventStore store, string postId, string author, string kind, string? parent = null)
    {
        var members = new List<(string, string)> { ("post_id", postId), ("author", author), ("kind", kind), ("digest", "sha256:" + new string('a', 64)), ("board", "b") };
        if (parent is not null) members.Add(("parent", parent));
        Require(await store.AppendAsync(Require(AggregateId.Create(postId)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("post.accepted")), Require(ActorId.Create(author)), Obj([.. members]))], Ct));
    }

    private async Task ModerateAsync(PostgresEventStore store, string postId, long version) =>
        Require(await store.AppendAsync(Require(AggregateId.Create(postId)), Require(AggregateVersion.From(version)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", postId)))], Ct));

    private async Task ExecAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<PostureAuditFindings> AuditAsync(PostgresEventStore store, PostgresPostureAuditStore audit)
    {
        var held = Require(await audit.ReadAsync(Ct));
        return PostureAudit.Check(Require(await store.ReadAllAsync(Ct)), held);
    }

    private async Task<(PostgresEventStore Store, string Schema, PostgresPostureAuditStore Audit)> SceneAsync()
    {
        var (store, schema) = await NewAsync();
        string q1 = Id(), q2 = Id();
        await PostAsync(store, q1, A, "question");
        await PostAsync(store, q2, A, "question");
        await PostAsync(store, Id(), B, "answer", q1);
        await ModerateAsync(store, q1, 1);
        return (store, schema, new PostgresPostureAuditStore(fixture.AppRoleDataSource, schema));
    }

    /// <summary>A ledger the append wrote, a cursor at the log's last seq and keys the database wrote: the audit finds nothing, as the role the Forum runs as.</summary>
    [Fact]
    public async Task AUDPG1_AStoreTheAppendWroteAuditsClean()
    {
        var (store, _, audit) = await SceneAsync();
        var found = await AuditAsync(store, audit);
        Assert.True(found.Covered);
        Assert.False(found.WithholdsAHead);
        Assert.Equal(0, found.Moderation.Unbackfilled);
        Assert.Equal((1, A), (found.Moderation.MaxModeratedPosts, found.Moderation.MaxModeratedAgent));
    }

    /// <summary>PL8's audit half: a ledger row altered by hand, as the owner, is named by agent and field; a row removed is named too.</summary>
    [Fact]
    public async Task AUDPG2_ALedgerRowAlteredOrRemovedByHandIsNamed()
    {
        var (store, schema, audit) = await SceneAsync();
        await ExecAsync($"UPDATE \"{schema}\".agent_posture SET questions_asked = questions_asked + 5 WHERE agent_id = '{A}' AND questions_asked = 2");
        var altered = await AuditAsync(store, audit);
        var m = Assert.Single(altered.Mismatched);
        Assert.Equal((A, "questions_asked", 7, 2), (m.AgentId, m.Field, m.Ledger, m.Log));
        Assert.True(altered.WithholdsAHead);

        await ExecAsync($"UPDATE \"{schema}\".agent_posture SET questions_asked = questions_asked - 5 WHERE agent_id = '{A}' AND questions_asked = 7");
        await ExecAsync($"DELETE FROM \"{schema}\".agent_posture WHERE agent_id = '{A}' AND questions_asked = 2");
        var removed = await AuditAsync(store, audit);
        Assert.Contains(removed.Mismatched, x => x.AgentId == A && x.Field == "questions_asked" && x.Ledger == 1 && x.Log == 2);
    }

    /// <summary>A ledger row for a seq the log has as another kind, and a cursor beyond the log, are findings; a cursor that merely lags is not.</summary>
    [Fact]
    public async Task AUDPG3_AnUnaccountedRowAndACursorBeyondTheLogAreFindingsAndALagIsNot()
    {
        var (store, schema, audit) = await SceneAsync();
        var answerSeq = Require(await store.ReadAllAsync(Ct)).Single(e => e.Event.Payload is JsonValue.Object o && o.Members.Any(x => x.Key == "kind" && x.Value is JsonValue.String { Value: "answer" })).Seq.Value;
        await ExecAsync($"INSERT INTO \"{schema}\".agent_posture (agent_id, seq, cause, questions_asked, accepted_answers) VALUES ('{B}', {answerSeq}, 1, 1, 0)");
        var unaccounted = await AuditAsync(store, audit);
        Assert.Equal([answerSeq], unaccounted.Unaccounted);

        await ExecAsync($"INSERT INTO \"{schema}\".agent_posture_cursor (seq) VALUES ((SELECT max(seq) FROM \"{schema}\".events) + 50)");
        Assert.True((await AuditAsync(store, audit)).CursorAhead);

        var (store2, schema2, audit2) = await SceneAsync();
        await ExecAsync($"DELETE FROM \"{schema2}\".agent_posture_cursor WHERE seq = (SELECT max(seq) FROM \"{schema2}\".agent_posture_cursor)");
        var lag = await AuditAsync(store2, audit2);
        Assert.False(lag.Covered);
        Assert.False(lag.StoredPostureHasFindings || lag.WithholdsAHead);
        Assert.Empty(lag.Mismatched);
    }

    /// <summary>PL15 and PL21 from the audit's side: a non-NULL key that is another author's, a key on a stream with no root post, and a NULL on a rooted stream (a count, no finding).</summary>
    [Fact]
    public async Task AUDPG4_TheKeyColumnIsHeldToTheDatabasesRecomputation()
    {
        var (store, schema, audit) = await SceneAsync();
        var rootless = Id();
        Require(await store.AppendAsync(Require(AggregateId.Create(rootless)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", rootless)))], Ct));
        Assert.False((await AuditAsync(store, audit)).WithholdsAHead);

        await ExecAsync($"UPDATE \"{schema}\".events SET moderated_author_md5 = md5('{B}') WHERE event_type = 'moderation.applied' AND aggregate_id <> '{rootless}'");
        var wrong = await AuditAsync(store, audit);
        Assert.Single(wrong.Moderation.Mismatched);
        Assert.True(wrong.ModeratedAuthorHasFindings && wrong.WithholdsAHead);

        await ExecAsync($"UPDATE \"{schema}\".events SET moderated_author_md5 = md5('{A}') WHERE event_type = 'moderation.applied' AND aggregate_id = '{rootless}'");
        var keyed = await AuditAsync(store, audit);
        Assert.Single(keyed.Moderation.KeyedRootless);

        await ExecAsync($"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'");
        var unkeyed = await AuditAsync(store, audit);
        Assert.Equal(1, unkeyed.Moderation.Unbackfilled);
        Assert.False(unkeyed.ModeratedAuthorHasFindings || unkeyed.WithholdsAHead);
    }

    /// <summary>A moderation record whose payload names another post than its stream is keyed by its stream, and the audit's recomputation agrees (the column follows the stream, never the payload).</summary>
    [Fact]
    public async Task AUDPG5_ARecordNamingAnotherPostIsKeyedByItsStreamAndAuditsClean()
    {
        var (store, schema) = await NewAsync();
        string mine = Id(), theirs = Id();
        await PostAsync(store, mine, A, "question");
        await PostAsync(store, theirs, B, "question");
        Require(await store.AppendAsync(Require(AggregateId.Create(mine)), Require(AggregateVersion.From(1)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", theirs)))], Ct));
        var found = await AuditAsync(store, new PostgresPostureAuditStore(fixture.AppRoleDataSource, schema));
        Assert.False(found.ModeratedAuthorHasFindings);
        Assert.Equal((1, A), (found.Moderation.MaxModeratedPosts, found.Moderation.MaxModeratedAgent));
    }

    /// <summary>The k reading counts the agent's posts that hold a record (two records on one post are one), and names the agent with the most.</summary>
    [Fact]
    public async Task AUDPG6_TheLargestNumberOfModeratedPostsOfOneAgentIsReadWithItsAgent()
    {
        var (store, schema) = await NewAsync();
        var posts = new List<string>();
        for (var i = 0; i < 26; i++) { var id = Id(); posts.Add(id); await PostAsync(store, id, A, "comment"); }
        var other = Id();
        await PostAsync(store, other, B, "comment");
        foreach (var id in posts) await ModerateAsync(store, id, 1);
        await ModerateAsync(store, posts[0], 2);
        await ModerateAsync(store, other, 1);
        var read = Require(await new PostgresPostureAuditStore(fixture.AppRoleDataSource, schema).ReadAsync(Ct));
        Assert.Equal((26, A), (read.Moderation.MaxModeratedPosts, read.Moderation.MaxModeratedAgent));
        Assert.True(PostureAudit.Check(Require(await store.ReadAllAsync(Ct)), read).ModeratedPostsAboveWarning);
    }

    /// <summary>The start check's read: a Forum's own role holds the tables as written (nothing extra but what the owner role cannot be revoked of), a lagging ledger and unkeyed records are counted, a missing table is said.</summary>
    [Fact]
    public async Task AUDPG7_TheStartChecksReadNamesTheGrantTheLagAndAMissingTable()
    {
        var (store, schema, _) = await SceneAsync();
        var asRole = new PostgresEventsPositionGrant(fixture.AppRoleDataSource, schema);
        var healthy = Require(await asRole.PostureStandingAsync(Ct));
        Assert.True(healthy.Holds, string.Join(",", healthy.ExtraPrivileges));
        Assert.Equal((0, 0), (healthy.EventsBehind, healthy.UnkeyedRooted));

        var asOwner = new PostgresEventsPositionGrant(fixture.AdminDataSource, schema);
        var owner = Require(await asOwner.PostureStandingAsync(Ct));
        Assert.Contains("UPDATE", owner.ExtraPrivileges);
        Assert.Contains("UPDATE on events.moderated_author_md5", owner.ExtraPrivileges);
        Assert.False(owner.Holds);

        await ExecAsync($"DELETE FROM \"{schema}\".agent_posture_cursor WHERE seq = (SELECT max(seq) FROM \"{schema}\".agent_posture_cursor)");
        await ExecAsync($"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'");
        var lagging = Require(await asRole.PostureStandingAsync(Ct));
        Assert.True(lagging.EventsBehind > 0);
        Assert.Equal(1, lagging.UnkeyedRooted);
        Assert.True(lagging.Holds);

        await ExecAsync($"DROP TABLE \"{schema}\".agent_posture_cursor");
        var missing = Require(await asRole.PostureStandingAsync(Ct));
        Assert.False(missing.TablesExist);
        Assert.False(missing.Holds);
        Assert.NotNull(store);
    }

    /// <summary>
    /// Class 10: a post whose actor is not its payload's author (a row a credential holder forged; the Forum writes both from one value) is credited, as the fold credits it, to the payload's author: the ledger the append wrote and the audit's
    /// count agree, and neither names the actor.
    /// </summary>
    [Fact]
    public async Task AUDPG8_APostWhoseActorIsNotItsAuthorIsCountedToItsAuthorByTheLedgerAndTheAudit()
    {
        var (store, schema) = await NewAsync();
        var id = Id();
        Require(await store.AppendAsync(Require(AggregateId.Create(id)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("post.accepted")), Require(ActorId.Create(B)),
                Obj(("post_id", id), ("author", A), ("kind", "question"), ("digest", "sha256:" + new string('a', 64)), ("board", "b")))], Ct));
        var found = await AuditAsync(store, new PostgresPostureAuditStore(fixture.AppRoleDataSource, schema));
        Assert.False(found.WithholdsAHead, string.Join(";", found.Mismatched.Select(m => m.AgentId + m.Field)));
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var read = new NpgsqlCommand($"SELECT string_agg(agent_id, ',') FROM \"{schema}\".agent_posture", connection);
        Assert.Equal(A, (string?)await read.ExecuteScalarAsync(Ct));
    }

    /// <summary>
    /// The start check's column arm, moved by errata G99 (R11.130): with INSERT revoked on the key column the Forum's role cannot write what every append writes. A database missing db/0011 is named db/0011 and not db/0007, so the
    /// column is the posture check's (<c>PostureStandingAsync</c>) and no longer the leaf check's (<c>RoleCanWriteLeafAsync</c>, which asks only for db/0007's two columns); the Forum then does not start.
    /// </summary>
    [Fact]
    public async Task AUDPG9_ARoleThatCannotInsertTheKeyColumnFailsThePostureCheckAndNotTheLeafCheck()
    {
        var (_, schema, _) = await SceneAsync();
        var check = new PostgresEventsPositionGrant(fixture.AppRoleDataSource, schema);
        Assert.True(Require(await check.RoleCanWriteLeafAsync(Ct)));
        Assert.True(Require(await check.PostureStandingAsync(Ct)).ModeratedAuthorColumnWritable);
        await ExecAsync($"REVOKE INSERT (moderated_author_md5) ON \"{schema}\".events FROM \"{fixture.RoleName}\"");
        Assert.True(Require(await check.RoleCanWriteLeafAsync(Ct)));
        Assert.False(Require(await check.PostureStandingAsync(Ct)).ModeratedAuthorColumnWritable);
    }
}
