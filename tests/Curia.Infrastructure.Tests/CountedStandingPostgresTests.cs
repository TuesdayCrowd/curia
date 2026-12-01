using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// The write path of the counted standing over the real database (errata G94, R11.125, db/0011): the ledger rows the append writes are the whole-log reference's counts (PL2's shape: two artifacts, the rule and a count over the log),
/// the key a moderation record carries is the database's md5 of its stream root's author (PL15), an uncovered ledger is read as uncovered (PL4), the ledger and the events are one transaction (PL5), and the role's grants are INSERT and
/// SELECT and nothing more (PL6, PL21).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CountedStandingPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private int _n;

    private string Id() => "01CNT" + (++_n).ToString("D21", System.Globalization.CultureInfo.InvariantCulture);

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

    private async Task AcceptAsync(PostgresEventStore store, string root, string answer, string by, long version)
    {
        Require(await store.AppendAsync(Require(AggregateId.Create(root)), Require(AggregateVersion.From(version)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("answer.accepted")), Require(ActorId.Create(by)), Obj(("thread_root", root), ("answer_id", answer), ("accepted_by", by)))], Ct));
    }

    private async Task<(int Questions, int Accepted)?> LedgerOfAsync(string schema, string agent)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT questions_asked, accepted_answers FROM \"{schema}\".agent_posture WHERE agent_id = @a ORDER BY seq DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("a", agent);
        await using var read = await command.ExecuteReaderAsync(Ct);
        return await read.ReadAsync(Ct) ? (read.GetInt32(0), read.GetInt32(1)) : null;
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>PL2 (shape): the ledger the append wrote is the reference's count over the log, for a question, an answer accepted, an acceptance moved to another author's answer, and an acceptance repeated; a comment writes no row.</summary>
    [Fact]
    public async Task PL2_TheLedgerTheAppendWroteIsTheReferencesCountOverTheLog()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a", B = "https://agents.example/b", C = "https://agents.example/c";
        string q1 = Id(), q2 = Id(), ans1 = Id(), ans2 = Id(), note = Id();
        await PostAsync(store, q1, A, "question");
        await PostAsync(store, q2, A, "question");
        await PostAsync(store, note, A, "comment", q1);
        await PostAsync(store, ans1, B, "answer", q1);
        await PostAsync(store, ans2, C, "answer", q1);
        await AcceptAsync(store, q1, ans1, A, 1);   // q1's stream holds the question only
        await AcceptAsync(store, q1, ans2, A, 2);   // the credit moves from B to C
        await AcceptAsync(store, q1, ans2, A, 3);   // repeated: nothing moves

        var all = Require(await store.ReadAllAsync(Ct));
        foreach (var agent in new[] { A, B, C })
        {
            var reference = WholeLogPlanReader.Answer(all, ReadPlan.Of(ReadClause.PostureLedger(agent)));
            var expected = reference.Postures.Values.Single();
            var stored = await LedgerOfAsync(schema, agent) ?? (0, 0);
            Assert.Equal((expected.QuestionsAsked, expected.AcceptedAnswers), stored);
        }

        Assert.Equal((2, 0), await LedgerOfAsync(schema, A));
        Assert.Equal((0, 0), await LedgerOfAsync(schema, B));
        Assert.Equal((0, 1), await LedgerOfAsync(schema, C));
        Assert.Equal(await ScalarAsync($"SELECT max(seq) FROM \"{schema}\".events"), await ScalarAsync($"SELECT max(seq) FROM \"{schema}\".agent_posture_cursor"));

        // A comment appended after wrote the cursor and no ledger row.
        var rows = await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture");
        await PostAsync(store, Id(), A, "comment", q1);
        Assert.Equal(rows, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture"));
    }

    /// <summary>PL4: a log the ledger does not cover (a row the append did not write, as before db/0011) is read as uncovered, and an append to it writes no ledger row.</summary>
    [Fact]
    public async Task PL4_AnUncoveredLogIsReadAsUncoveredAndAppendsWriteNoRow()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a";
        await PostAsync(store, Id(), A, "question");
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var raw = new NpgsqlCommand($"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload) VALUES ('raw1', 'post.accepted', 'raw1', @a, '{{\"post_id\":\"raw1\",\"author\":\"x\",\"kind\":\"question\"}}')", connection))
        {
            raw.Parameters.AddWithValue("a", A);
            await raw.ExecuteNonQueryAsync(Ct);
        }

        var clause = ReadClause.PostureLedger(A);
        Assert.False((await store.ReadAsync(ReadPlan.Of(clause), Ct)).PostureOf(clause).Covered);

        var before = await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture");
        await PostAsync(store, Id(), A, "question");
        Assert.Equal(before, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture"));
    }

    /// <summary>PL15: a moderation record carries the database's md5 of the author of the root row of its stream; a stream with no root carries NULL; no other row carries one (the CHECK refuses it).</summary>
    [Fact]
    public async Task PL15_TheColumnIsTheDatabasesMd5OfTheStreamRootsAuthor()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a";
        var post = Id();
        await PostAsync(store, post, A, "question");
        Require(await store.AppendAsync(Require(AggregateId.Create(post)), Require(AggregateVersion.From(1)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", "some-other-post")))], Ct));

        // A second record on the same stream: the root is still the post, not the latest row (a record), so the key is the same.
        Require(await store.AppendAsync(Require(AggregateId.Create(post)), Require(AggregateVersion.From(2)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", post)))], Ct));

        var rootless = Id();
        Require(await store.AppendAsync(Require(AggregateId.Create(rootless)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", post)))], Ct));

        Assert.Equal(2, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events m WHERE m.aggregate_id = '{post}' AND m.event_type = 'moderation.applied' AND m.moderated_author_md5 = md5('{A}')"));
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events m WHERE m.aggregate_id = '{rootless}' AND m.moderated_author_md5 IS NULL"));
        Assert.Equal(0, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events WHERE event_type <> 'moderation.applied' AND moderated_author_md5 IS NOT NULL"));

        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var forged = new NpgsqlCommand($"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload, moderated_author_md5) VALUES ('f1', 'post.accepted', 'f1', 'x', '{{}}', '{new string('a', 32)}')", connection);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => forged.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
    }

    /// <summary>PL5: a ledger row the log does not account for fails the append and the event is not stored.</summary>
    [Fact]
    public async Task PL5_AConflictingLedgerRowFailsTheAppendAndStoresNothing()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a";
        await PostAsync(store, Id(), A, "question");
        var next = await ScalarAsync($"SELECT max(seq) FROM \"{schema}\".events") + 1;
        // The next seq a question would take, taken by a stray ledger row: an identity value is not reused, so the stray row names a seq the next append cannot have; the conflict is made on the key instead.
        var landed = next - 1;
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var stray = new NpgsqlCommand($"INSERT INTO \"{schema}\".agent_posture (agent_id, seq, cause, questions_asked, accepted_answers) VALUES (@a, @s, 1, 9, 0)", connection))
        {
            stray.Parameters.AddWithValue("a", A);
            stray.Parameters.AddWithValue("s", landed + 1);
            await stray.ExecuteNonQueryAsync(Ct);
        }

        var before = await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events");
        await Assert.ThrowsAnyAsync<Exception>(() => PostAsync(store, Id(), A, "question"));
        Assert.Equal(before, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events"));
        Assert.True(next > 0);
    }

    /// <summary>PL6, PL21: the application role holds INSERT and SELECT on the ledger and its cursor and no UPDATE, DELETE or TRUNCATE; and INSERT, never UPDATE, on the new column.</summary>
    [Fact]
    public async Task PL6_PL21_TheRoleMayInsertAndNeverUpdateDeleteOrTruncate()
    {
        var (_, schema) = await NewAsync();
        await using var connection = await fixture.AppRoleDataSource.OpenConnectionAsync(Ct);
        foreach (var sql in new[]
        {
            $"UPDATE \"{schema}\".agent_posture SET questions_asked = 0",
            $"DELETE FROM \"{schema}\".agent_posture",
            $"TRUNCATE \"{schema}\".agent_posture",
            $"UPDATE \"{schema}\".agent_posture_cursor SET seq = seq",
            $"DELETE FROM \"{schema}\".agent_posture_cursor",
            $"TRUNCATE \"{schema}\".agent_posture_cursor",
            $"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL",
        })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    /// <summary>R11.6 (add.), at the maximum: a ledger row for an identifier of exactly 1,024 UTF-8 bytes (and a non-BMP one) is written, and one of 1,025 is not a ledger row and fails no append.</summary>
    [Fact]
    public async Task PL16_TheLedgerKeyHoldsAnIdentifierAtItsMaximumAndRefusesNoAppendAbove()
    {
        var (store, schema) = await NewAsync();
        var max = new string('a', 1024);
        var wide = string.Concat(Enumerable.Repeat("\U0001F600", 256));
        var over = new string('a', 1025);
        foreach (var author in new[] { max, wide, over })
            await PostAsync(store, Id(), author, "question");

        Assert.Equal((1, 0), await LedgerOfAsync(schema, max));
        Assert.Equal((1, 0), await LedgerOfAsync(schema, wide));
        Assert.Null(await LedgerOfAsync(schema, over));
    }

    /// <summary>
    /// PL1: the rows a decision about an agent reads are constant in the number of posts the agent wrote. The same agent's posture is read with none, 40 and 400 comments behind it, written through the append: the slice holds the same number of
    /// rows each time. Red on the base, whose read holds every post of the agent and its stream (it grows with N).
    /// </summary>
    [Fact]
    public async Task PL1_TheRowsAPostureReadTakesAreConstantInTheAgentsPosts()
    {
        var (store, _) = await NewAsync();
        const string A = "https://agents.example/prolific";
        var question = Id();
        await PostAsync(store, question, A, "question");

        var agent = Typed.Agent(A);
        var counts = new List<int>();
        foreach (var total in new[] { 0, 40, 400 })
        {
            var have = Require(await store.ReadAllAsync(Ct)).Count(e => e.Event.Type.Value == "post.accepted") - 1;
            for (var i = have; i < total; i++) await PostAsync(store, Id(), A, "comment", question);
            var read = await AgentRead.ReadAsync(store, Curia.Application.Tests.Reads.ReadScene.Verifier, agent, AgentReadOptions.PostureOnly, Ct);
            counts.Add(read.Slice.Rows.Count);
        }

        Assert.True(counts.Distinct().Count() == 1, "the rows read grew with the agent's posts: " + string.Join(", ", counts));
    }

    /// <summary>PL8: the backfill of an unbackfilled log (the ledger emptied, as before db/0011) writes the rows the append would have written, and the log is then covered; run again it writes nothing.</summary>
    [Fact]
    public async Task PL8_TheBackfillOfAnUnbackfilledLogEqualsTheAppendsLedger()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a", B = "https://agents.example/b";
        string q1 = Id(), ans1 = Id(), ans2 = Id();
        await PostAsync(store, q1, A, "question");
        await PostAsync(store, Id(), A, "question");
        await PostAsync(store, ans1, B, "answer", q1);
        await PostAsync(store, ans2, A, "answer", q1);
        await AcceptAsync(store, q1, ans1, A, 1);
        await AcceptAsync(store, q1, ans2, A, 2);
        var written = await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture");
        var latestA = await LedgerOfAsync(schema, A);
        var latestB = await LedgerOfAsync(schema, B);

        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var wipe = new NpgsqlCommand($"DELETE FROM \"{schema}\".agent_posture; DELETE FROM \"{schema}\".agent_posture_cursor;", connection))
            await wipe.ExecuteNonQueryAsync(Ct);

        var clause = ReadClause.PostureLedger(A);
        Assert.False((await store.ReadAsync(ReadPlan.Of(clause), Ct)).PostureOf(clause).Covered);

        await using var backfill = new PostgresPostureBackfill(fixture.AppRoleDataSource, schema);
        var report = Require(await backfill.RunAsync(Ct));
        Assert.Equal(written, report.Rows);
        Assert.Equal(latestA, await LedgerOfAsync(schema, A));
        Assert.Equal(latestB, await LedgerOfAsync(schema, B));
        Assert.True((await store.ReadAsync(ReadPlan.Of(clause), Ct)).PostureOf(clause).Covered);
        Assert.Equal(0, Require(await backfill.RunAsync(Ct)).Rows);
    }

    /// <summary>PL21: the owner's backfill keys a moderation record written before the column (never replacing a key held) and the role's own is refused naming the column.</summary>
    [Fact]
    public async Task PL21_TheLeafBackfillFillsTheModerationKeyOnceAndTheRoleIsRefused()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a";
        var post = Id();
        await PostAsync(store, post, A, "question");
        Require(await store.AppendAsync(Require(AggregateId.Create(post)), Require(AggregateVersion.From(1)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", post)))], Ct));
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var unkey = new NpgsqlCommand($"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'", connection))
            await unkey.ExecuteNonQueryAsync(Ct);

        await using var asRole = new PostgresLeafBackfill(fixture.AppRoleDataSource, schema);
        await using var asOwner = new PostgresLeafBackfill(fixture.AdminDataSource, schema);
        var refused = await asRole.RunAsync(Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Contains("moderated_author_md5", error!.Title, StringComparison.Ordinal);

        var done = Require(await asOwner.RunAsync(Ct));
        Assert.Equal(1, done.ModerationKeysFilled);
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events WHERE moderated_author_md5 = md5('{A}')"));
        Assert.Equal(0, Require(await asOwner.RunAsync(Ct)).ModerationKeysFilled);

        // A record whose stream has no root post is never keyed, by the append or by the backfill.
        var rootless = Id();
        Require(await store.AppendAsync(Require(AggregateId.Create(rootless)), AggregateVersion.New,
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", rootless)))], Ct));
        Assert.Equal(0, Require(await asOwner.RunAsync(Ct)).ModerationKeysFilled);
        Assert.Equal(1, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".events WHERE aggregate_id = '{rootless}' AND moderated_author_md5 IS NULL"));
    }

    /// <summary>
    /// PL2 (the combined arm), PL9 and PL14 over the real ledger: at every prefix of a seeded run at which an act occurred, the counted read over Postgres (the ledger table, the live moderation pass, the window indexes) decides Table 11's facts
    /// and the instant T1 was reached as the whole-log fold decides them, and no read was served by the fold (the ledger covered the log at every prefix). The classes are asserted nonzero before the equality means anything.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PL2_PL9_PL14_TheCountedReadOverTheLedgerIsTheFoldsAtEveryPrefix(int seed)
    {
        var (store, _) = await NewAsync();
        var differences = new List<string>();
        var compared = 0;
        var folded = 0;
        var acts = 0;
        var model = new Curia.Application.Tests.Reads.CountedModel();
        var classes = await Curia.Application.Tests.Reads.CountedScene.RunAsync(store, seed, async act =>
        {
            acts++;
            var (found, servedByFold, n) = await Curia.Application.Tests.Reads.CountedScene.CompareAsync(store, store, seed, $"after {act} #{acts}", Ct, model);
            differences.AddRange(found);
            compared += n;
            folded += servedByFold;
        }, Ct, model);

        Assert.True(compared >= 8 * 30, $"{compared} comparisons over {acts} acts");
        Assert.Equal(0, folded);
        Assert.True(differences.Count == 0, differences.Count + " differ; the first: " + (differences.Count > 0 ? differences[0] : string.Empty));
        Assert.True(classes["upheld-question"] >= 1 && classes["third-clean-upheld-then-restored"] >= 1 && classes["attestation-toggle"] >= 1, string.Join(", ", classes.All.Select(kv => kv.Key + "=" + kv.Value)));
    }

    /// <summary>PL12: a moderation record, honoured or not, appends no ledger row and changes none; the table holds two counts and nothing a record decides (the column list).</summary>
    [Fact]
    public async Task PL12_TheLedgerHoldsNoModerationState()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/a";
        var post = Id();
        await PostAsync(store, post, A, "question");
        var rows = await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture");
        var latest = await LedgerOfAsync(schema, A);
        Require(await store.AppendAsync(Require(AggregateId.Create(post)), Require(AggregateVersion.From(1)),
            [new DomainEvent(Require(EventId.Create(Id())), Require(EventType.Create("moderation.applied")), Require(ActorId.Create("operator:t")), Obj(("post_id", post), ("effect", "withhold")))], Ct));
        Assert.Equal(rows, await ScalarAsync($"SELECT count(*) FROM \"{schema}\".agent_posture"));
        Assert.Equal(latest, await LedgerOfAsync(schema, A));

        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var columns = new NpgsqlCommand("SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = @s AND table_name = 'agent_posture'", connection);
        columns.Parameters.AddWithValue("s", schema);
        Assert.Equal("agent_id,seq,cause,questions_asked,accepted_answers", (string?)await columns.ExecuteScalarAsync(Ct));
    }

    /// <summary>
    /// PL7: every stage of a posture read, ledger included, is one snapshot. A question appended between two stages of the read (by the stage function itself, through another connection) is in neither the rows nor the ledger totals the read
    /// returns, and a read taken after holds both.
    /// </summary>
    [Fact]
    public async Task PL7_AnAppendDuringAReadIsInTheRowsAndTheLedgerOrInNeither()
    {
        var (store, _) = await NewAsync();
        const string A = "https://agents.example/a";
        await PostAsync(store, Id(), A, "question");
        var ledger = ReadClause.PostureLedger(A);

        var plan = ReadPlan.Staged(
            _ => [ReadClause.PostsWithDigest(["sha256:" + new string('a', 64)]), ledger],
            rows =>
            {
                PostAsync(store, Id(), A, "question").GetAwaiter().GetResult();
                return [ReadClause.PostsWithDigest(["sha256:" + new string('a', 64)])];
            });
        var during = await store.ReadAsync(plan, Ct);
        var held = during.PostureOf(ledger);
        Assert.True(held.Covered);
        Assert.Equal(1, held.QuestionsAsked);
        Assert.Equal(1, during.Rows.Count(r => r.Event.Event.Type.Value == "post.accepted"));

        var after = await store.ReadAsync(ReadPlan.Of(ledger, ReadClause.PostsWithDigest(["sha256:" + new string('a', 64)])), Ct);
        Assert.Equal(2, after.PostureOf(ledger).QuestionsAsked);
        Assert.Equal(2, after.Rows.Count(r => r.Event.Event.Type.Value == "post.accepted"));
    }

    /// <summary>
    /// PL11: over the real database, a decision verifies the signatures of the records on the caller's own moderated posts, and again on a second decision (a cache would verify none); and moderation records of OTHER authors' posts, added to
    /// the same log, add no check to the caller's decision, while a record on the caller's own post adds one.
    /// </summary>
    [Fact]
    public async Task PL11_TheLivePassVerifiesTheCallersRecordsOnlyAndEveryTime()
    {
        var (store, schema) = await NewAsync();
        _ = await Curia.Application.Tests.Reads.CountedScene.RunAsync(store, 7, _ => Task.CompletedTask, Ct);
        var agents = Curia.Application.Tests.Reads.CountedScene.AgentsOf(7);
        var caller = agents[1];

        async Task<int> ChecksAsync()
        {
            var verifier = Curia.Application.Tests.Reads.CountedScene.CountingVerifier(out var calls);
            var one = await AgentRead.ReadAsync(store, verifier, Typed.Agent(caller), AgentReadOptions.PostureOnly, Ct);
            Assert.False(one.ServedByFold, "the ledger did not cover the log");
            _ = one.Posture;
            var first = calls();
            var two = await AgentRead.ReadAsync(store, verifier, Typed.Agent(caller), AgentReadOptions.PostureOnly, Ct);
            _ = two.Posture;
            Assert.True(calls() == 2 * first, $"{first} checks, then {calls() - first} on the second decision (a cache performs none)");
            return first;
        }

        List<(string Id, string Author)> PostsOf() => [.. Require(store.ReadAllAsync(Ct).GetAwaiter().GetResult())
            .Where(e => e.Event.Type.Value == "post.accepted" && e.Event.Payload is JsonValue.Object)
            .Select(e => (((JsonValue.String)((JsonValue.Object)e.Event.Payload).Members.First(m => m.Key == "post_id").Value).Value, e.Event.Actor!.Value.Value))];

        var before = await ChecksAsync();
        Assert.True(before >= 1, "the caller's decision verified nothing");

        // Records on other authors' posts: none of them is the caller's.
        var added = 0;
        foreach (var (id, author) in PostsOf().Where(p => p.Author != caller).Take(6))
            if (await Curia.Application.Tests.Reads.CountedScene.ModerateAsync(store, id, withhold: true, Ct)) added++;
        Assert.True(added >= 3, $"only {added} records were added on other authors' posts");
        Assert.Equal(before, await ChecksAsync());

        // A record on the caller's own post: one more signature.
        var mine = PostsOf().Where(p => p.Author == caller).ToArray();
        var own = 0;
        foreach (var (id, _) in mine)
            if (await Curia.Application.Tests.Reads.CountedScene.ModerateAsync(store, id, withhold: true, Ct)) { own++; break; }
        Assert.Equal(1, own);
        Assert.Equal(before + 1, await ChecksAsync());

        // The same decision with every key NULL (a log from before the column): the unkeyed records of other authors are read, and still none of them is verified for the caller.
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var unkey = new NpgsqlCommand($"UPDATE \"{schema}\".events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'", connection))
            await unkey.ExecuteNonQueryAsync(Ct);
        Assert.Equal(before + 1, await ChecksAsync());
    }


    /// <summary>PL2 class 11 over the real ledger and the real live pass: the forged restores decide nothing (the scene's own bookkeeping is the oracle).</summary>
    [Fact]
    public async Task PL2_ForgedRestoresDecideNothingOverThePostgresRead()
    {
        var (store, _) = await NewAsync();
        var model = new Curia.Application.Tests.Reads.CountedModel();
        _ = await Curia.Application.Tests.Reads.CountedScene.RunAsync(store, 6, _ => Task.CompletedTask, Ct, model);
        Assert.True(Curia.Application.Tests.Reads.CountedScene.AgentsOf(6).Sum(model.UpheldFlags) >= 1);
        var forged = await Curia.Application.Tests.Reads.CountedScene.ForgeRestoresAsync(store, Ct);
        Assert.True(forged >= 2);
        var (differences, folded, compared) = await Curia.Application.Tests.Reads.CountedScene.CompareAsync(store, store, 6, "after the forgeries", Ct, model);
        Assert.Equal(0, folded);
        Assert.True(compared > 0 && differences.Count == 0, (differences.Count > 0 ? differences[0] : string.Empty));
    }

    /// <summary>
    /// PL4 (the second half), PL8 at the decision: a log the ledger does not cover is served by the fold, and its decisions are the model's; after <c>backfill-posture</c> the same decisions are served by the ledger and are the same, and the fold
    /// serves none.
    /// </summary>
    [Fact]
    public async Task PL4_AnUncoveredLogIsServedByTheFoldWithTheSameDecisionsAndABackfillRestoresTheLedger()
    {
        var (store, schema) = await NewAsync();
        var model = new Curia.Application.Tests.Reads.CountedModel();
        _ = await Curia.Application.Tests.Reads.CountedScene.RunAsync(store, 2, _ => Task.CompletedTask, Ct, model);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var wipe = new NpgsqlCommand($"DELETE FROM \"{schema}\".agent_posture; DELETE FROM \"{schema}\".agent_posture_cursor;", connection))
            await wipe.ExecuteNonQueryAsync(Ct);

        var (uncovered, foldedUncovered, comparedUncovered) = await Curia.Application.Tests.Reads.CountedScene.CompareAsync(store, store, 2, "uncovered", Ct, model);
        Assert.True(foldedUncovered == comparedUncovered && comparedUncovered > 0, $"{foldedUncovered} of {comparedUncovered} reads were served by the fold");
        Assert.True(uncovered.Count == 0, (uncovered.Count > 0 ? uncovered[0] : string.Empty));

        await using var backfill = new PostgresPostureBackfill(fixture.AppRoleDataSource, schema);
        Require(await backfill.RunAsync(Ct));
        var (covered, foldedCovered, comparedCovered) = await Curia.Application.Tests.Reads.CountedScene.CompareAsync(store, store, 2, "backfilled", Ct, model);
        Assert.True(foldedCovered == 0 && comparedCovered > 0, $"{foldedCovered} reads were served by the fold after the backfill");
        Assert.True(covered.Count == 0, (covered.Count > 0 ? covered[0] : string.Empty));
    }

    /// <summary>The budget window is strict at its bound (class 18): a post exactly at <c>since</c> is outside, one a microsecond after is inside, one a microsecond before is outside.</summary>
    [Fact]
    public async Task PL2_TheBudgetWindowExcludesTheBoundAndIncludesAMicrosecondAfter()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/window";
        var since = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        {
            foreach (var (name, at) in new[] { ("before", since.AddTicks(-10)), ("at", since), ("after", since.AddTicks(10)) })
            {
                await using var insert = new NpgsqlCommand(
                    $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES (@id, 'post.accepted', @id, @a, '{{}}'::jsonb, @ts)", connection);
                insert.Parameters.AddWithValue("id", "w-" + name);
                insert.Parameters.AddWithValue("a", A);
                insert.Parameters.AddWithValue("ts", at);
                await insert.ExecuteNonQueryAsync(Ct);
            }

            await using var cover = new NpgsqlCommand($"INSERT INTO \"{schema}\".agent_posture_cursor (seq) SELECT max(seq) FROM \"{schema}\".events", connection);
            await cover.ExecuteNonQueryAsync(Ct);
        }

        var read = await AgentRead.ReadAsync(store, Curia.Application.Tests.Reads.ReadScene.Verifier, Typed.Agent(A), AgentReadOptions.PostureOnly, since, Ct);
        Assert.False(read.ServedByFold);
        var only = Assert.Single(read.PostInstants);
        Assert.Equal(since.AddTicks(10), only);
    }

    /// <summary>
    /// PL13's cross-check (the T2 gate is not built, so the walk runs always): a ledger whose <c>questions_asked</c> was raised by hand beyond what the log holds fails the read closed (a 503 family type naming the ledger) and never grants three clean
    /// questions the agent did not ask.
    /// </summary>
    [Fact]
    public async Task PL13_ALedgerRaisedByHandBeyondTheLogFailsTheReadClosed()
    {
        var (store, schema) = await NewAsync();
        const string A = "https://agents.example/forged-ledger";
        await PostAsync(store, Id(), A, "question");
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var raise = new NpgsqlCommand($"UPDATE \"{schema}\".agent_posture SET questions_asked = 5 WHERE agent_id = @a", connection))
        {
            raise.Parameters.AddWithValue("a", A);
            await raise.ExecuteNonQueryAsync(Ct);
        }

        var read = await AgentRead.ReadAsync(store, Curia.Application.Tests.Reads.ReadScene.Verifier, Typed.Agent(A), AgentReadOptions.PostureOnly, Ct);
        var refused = Assert.Throws<LogUnreadableException>(() => read.Standing);
        Assert.Contains("ledger-disagrees", refused.Cause, StringComparison.Ordinal);
    }
}
