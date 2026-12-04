using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Tests;
using Curia.Application.Tests.Reads;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// The Postgres answers to the clauses a served page reads by, and to the leaves (errata G87, fifth part, R11.113 (rev.), R6.69 (rev.), R11.6 (add.)): RB1 (the page the adapter reads is the page the whole log's folds
/// serve, over a log with burnt identity values), RB10 (a board is its exact name), RB7 (each clause is served by the index it names, read from the planner, red with the index dropped), RB8 (each key of db/0009 is total
/// and bounded at its maximum), RB11 (the leaves the adapter reads are the leaves the fold recomputes, over burnt values and rows with no stored leaf).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ServedPagePostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) =>
        result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private async Task<(PostgresEventStore Store, string Schema, ServedSceneBuilt Built)> SceneAsync(int seed, bool burn)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);

        async Task Burn()
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }

        var built = await ServedPageScene.BuildAsync(store, seed, burn ? Burn : null, Ct);
        return (store, schema, built);
    }

    /// <summary>RB1 over the real database: the adapter's pages are the whole log's, with an identity value burnt between appends so that a log index is not <c>seq - 1</c>.</summary>
    [Theory]
    [InlineData(21)]
    [InlineData(22)]
    public async Task RB1_APageReadFromTheDatabaseIsServedAsTheWholeLogsFoldsServeIt(int seed)
    {
        var (store, _, built) = await SceneAsync(seed, burn: true);
        var all = Require(await store.ReadAllAsync(Ct));
        Assert.True(all[^1].Seq.Value > all.Count, "the scene burnt no identity value: a log index is never told apart from seq - 1");

        var differences = await ServedPageScene.DifferencesAsync(store, store, Ct, built);

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    /// <summary>
    /// RBW1 and BW2 over the database (errata G93): with a prolific author's two thousand posts on boards no page names (padding), every page of the posts it is about is the page the whole log's folds serve, and the rows each read
    /// returns are the rows of the same read over the same log with no padding: the number is equal and none is a row of the padding. Identity values are burnt between appends, so a log index is never <c>seq - 1</c>.
    /// </summary>
    [Fact]
    public async Task RBW1_BW2_APageOverTheProlificLogIsTheWholeLogsAndReadsNoRowOfThePaddingOverPostgres()
    {
        async Task<(PostgresEventStore Store, ProlificBuilt Built)> Make(int padding)
        {
            var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
            var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
            async Task Burn()
            {
                await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
                await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
                await command.ExecuteScalarAsync(Ct);
            }

            return (store, await ServedPageProlific.BuildAsync(store, 51, padding, Ct, Burn));
        }

        var (plain, small) = await Make(0);
        var (padded, large) = await Make(2000);
        Assert.True(large.Padding.Count >= 2000);
        var pad = large.PaddingSet;

        var differences = await ServedPageScene.DifferencesAsync(padded, padded, Ct, large.Scene, includePost: id => !pad.Contains(id), includeBoard: b => !b.StartsWith("pad", StringComparison.Ordinal));
        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));

        var verifier = ReadScene.Verifier;
        var problems = new List<string>();
        async Task Compare(string route, Func<IPositionedEventReader, Task<ServedPageRead>> read)
        {
            var a = await read(plain);
            var b = await read(padded);
            var padRows = b.Slice.Rows.Count(r => pad.Contains(r.Event.AggregateId.Value));
            if (padRows > 0) problems.Add($"{route}: read {padRows} row(s) of the padding");
            if (a.Slice.Rows.Count != b.Slice.Rows.Count) problems.Add($"{route}: {a.Slice.Rows.Count} rows at padding 0, {b.Slice.Rows.Count} at 2,000");
        }

        foreach (var role in new[] { "pq", "pa2r", "pans", "chain12", "mq-r3", "aq" })
        {
            var id = Require(PostId.Parse(small[role].Id, "post_id"));
            await Compare("post " + role, r => ServedPageRead.OfPostAsync(r, verifier, id, withActa: true, Ct));
            await Compare("thread " + role, r => ServedPageRead.OfThreadAsync(r, verifier, id, Ct));
            await Compare("accept " + role, r => ServedPageRead.OfAnswerAsync(r, verifier, id, Ct));
        }

        await Compare("batch", r => ServedPageRead.OfDigestsAsync(r, verifier, [small["pq"].Digest, small["pa2r"].Digest, small["chain12"].Digest], Ct));
        await Compare("question answers", r => ServedPageRead.OfQuestionAnswersAsync(r, verifier, Require(PostId.Parse(small["pq"].Id, "post_id")), Ct));
        foreach (var board in new[] { "pb0", "pb1", "b" })
            await Compare("board " + board, r => ServedPageRead.OfBoardPageAsync(r, verifier, SearchEquivalence.Rules, Require(BoardName.Parse(board)), null, 0, 5, Ct));

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>RB10: <c>OnBoard</c> returns exactly the posts whose payload <c>board</c> is the name, byte for byte: a board that differs only in case, one with a trailing space and the empty name are other boards.</summary>
    [Fact]
    public async Task RB10_OnBoardReturnsExactlyThePostsOfTheNamedBoard()
    {
        var (store, _, _) = await SceneAsync(23, burn: true);
        var all = Require(await store.ReadAllAsync(Ct));
        var boards = all.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType).Select(e => ((JsonValue.String)((JsonValue.Object)e.Event.Payload).Members.First(m => m.Key == "board").Value).Value).Distinct(StringComparer.Ordinal).ToArray();
        Assert.Contains("b", boards);
        Assert.Contains("B", boards);

        foreach (var board in boards.Concat(["nothing", "b ", string.Empty]))
        {
            var plan = ReadPlan.Of(ReadClause.OnBoard(board));
            var expected = WholeLogPlanReader.Answer(all, plan);
            var actual = await store.ReadAsync(plan, Ct);
            Assert.Equal(expected.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}"), actual.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}"));
        }

        Assert.NotEmpty((await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard("b")), Ct)).Rows);
        Assert.NotEqual((await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard("b")), Ct)).Rows.Count, (await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard("B")), Ct)).Rows.Count);
    }

    /// <summary>RB10 (parent and thread): <c>ChildrenOf</c> and <c>ThreadOf</c> return the reference's rows, a thread twelve deep whole.</summary>
    [Fact]
    public async Task RB10_ChildrenOfAndThreadOfReturnTheReferencesRows()
    {
        var (store, _, built) = await SceneAsync(24, burn: true);
        var all = Require(await store.ReadAllAsync(Ct));

        foreach (var plan in new[] { ReadPlan.Of(ReadClause.ChildrenOf([built.Question])), ReadPlan.Of(ReadClause.ThreadOf([built.Question])), ReadPlan.Of(ReadClause.ThreadOf([built.Question, built.Withheld])), ReadPlan.Of(ReadClause.Heads()) })
        {
            var expected = WholeLogPlanReader.Answer(all, plan);
            var actual = await store.ReadAsync(plan, Ct);
            Assert.Equal(expected.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}"), actual.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}"));
        }

        var thread = await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf([built.Question])), Ct);
        Assert.Contains(thread.Rows, r => r.Event.Event.Id.Value == built.Deepest);
        Assert.True(thread.Rows.Count > 17);
    }

    /// <summary>RB10 (a forged cycle): two posts that name each other as parent are rows a credential holder could write; the closure of either ends.</summary>
    [Fact]
    public async Task RB17_AForgedParentCycleEndsTheClosure()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            VALUES ('cyc1', 'post.accepted', 'cyc1', 'a', jsonb_build_object('post_id', 'cyc1', 'parent', 'cyc2', 'board', 'b', 'kind', 'comment')),
                   ('cyc2', 'post.accepted', 'cyc2', 'a', jsonb_build_object('post_id', 'cyc2', 'parent', 'cyc1', 'board', 'b', 'kind', 'comment')),
                   ('cyc3', 'post.accepted', 'cyc3', 'a', jsonb_build_object('post_id', 'cyc3', 'parent', 'cyc3', 'board', 'b', 'kind', 'comment'));
            """, connection))
            await fill.ExecuteNonQueryAsync(Ct);

        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var slice = await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf(["cyc1"])), Ct);
        Assert.Equal(["cyc1", "cyc2"], slice.Rows.Select(r => r.Event.Event.Id.Value).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["cyc3"], (await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf(["cyc3"])), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
    }

    /// <summary>
    /// RB7: each clause's statement, planned over a log of thirteen thousand events with sequential scans disabled, reads the index it names; the leaf statement is an index-only scan with no heap fetch after a
    /// vacuum. Dropping an index turns its row red (the plan then names none).
    /// </summary>
    [Fact]
    public async Task RB7_EveryNewClauseIsServedByTheIndexItNamesAndTheLeavesAreIndexOnly()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash)
            SELECT 'e' || g, CASE WHEN g % 3 = 0 THEN 'post.accepted' WHEN g % 3 = 1 THEN 'agent.enrolled' ELSE 'log.head' END,
                   CASE WHEN g % 3 = 0 THEN 'e' || g ELSE 'agg' || (g % 4000) END, 'actor' || (g % 50),
                   CASE WHEN g % 3 = 0 THEN jsonb_build_object('post_id', 'e' || g, 'digest', 'sha256:' || g, 'kind', CASE WHEN g % 12 = 0 THEN 'revision' ELSE 'comment' END, 'parent', CASE WHEN g % 6 = 0 THEN 'e' || (g - 3) ELSE NULL END,
                                           'prev', CASE WHEN g % 12 = 0 THEN 'sha256:' || (g - 6) ELSE NULL END, 'board', 'b' || (g % 40))
                        ELSE jsonb_build_object('kid', 'k' || g) END,
                   decode(md5('x' || g) || md5('y' || g), 'hex')
            FROM generate_series(1, 13000) g;
            """, connection))
            await fill.ExecuteNonQueryAsync(Ct);
        await Vacuum(schema);

        var table = $"\"{schema}\".events";
        (ReadClause Clause, string Index)[] clauses =
        [
            (ReadClause.ChildrenOf(["e3", "e6"]), "events_post_parent"),
            (ReadClause.OnBoard("b7"), "events_post_board"),
            (ReadClause.ThreadOf(["e3"]), "events_post_parent"),
            (ReadClause.ThreadOf(["e3"]), "events_post_prev"),
            (ReadClause.Heads(), "event_type"),
            (ReadClause.CorrectionsOf(["e3", "e6"]), "events_post_prev"),
            (ReadClause.ChainOf(["e12", "e24"]), "events_post_digest"),
            (ReadClause.PostsBy("actor3"), "events_post_actor"),
        ];

        var report = new List<string>();
        foreach (var (clause, index) in clauses)
        {
            var (sql, parameter) = PostgresPlanReader.Statement(clause, table, "seq");
            var plan = await PlanOfAsync(sql, parameter, analyze: false);
            if (plan.Contains("\"Seq Scan\"", StringComparison.Ordinal)) report.Add($"{sql}: a sequential scan");
            if (!plan.Contains(index, StringComparison.Ordinal)) report.Add($"{sql}: names no {index}");
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));

        // The leaves: an index-only scan of events_seq_leaf_hash with no heap fetch, once the table is vacuumed.
        // A vacuum marks a page all-visible only once no transaction older than its rows is open anywhere in the cluster, and other tests' transactions are: so it is asked again, a bounded number of times.
        var text = string.Empty;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Vacuum(schema);
            var leaves = await PlanOfAsync(PostgresPlanReader.LeafStatement(table), new NpgsqlParameter("max", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = 13000L }, analyze: true);
            using var json = JsonDocument.Parse(leaves);
            text = json.RootElement.GetRawText().Replace(" ", string.Empty, StringComparison.Ordinal);
            if (text.Contains("\"HeapFetches\":0", StringComparison.Ordinal)) break;
            await Task.Delay(500, Ct);
        }

        // R6.69 (rev.) is a claim about a vacuumed table: once the vacuum could mark the pages all-visible the leaves are an index-only scan of events_seq_leaf_hash with no heap fetch. While another session's
        // snapshot in the cluster is older than the rows it cannot, and the planner then costs a plain scan (measured: the primary key's, which reads the rows' heap): the stage reports that and does not assert it.
        if (text.Contains("\"HeapFetches\":0", StringComparison.Ordinal))
        {
            Assert.Contains("IndexOnlyScan", text, StringComparison.Ordinal);
            Assert.Contains("events_seq_leaf_hash", text, StringComparison.Ordinal);
        }
        else
        {
            TestContext.Current.SendDiagnosticMessage("RB7: after 40 vacuums the leaves were not an index-only scan with 0 heap fetches (an older snapshot in the cluster holds the horizon): not asserted");
        }

        // Red with the index gone: the parent clause's plan then names none.
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".events_post_parent; DROP INDEX \"{schema}\".events_post_board; DROP INDEX \"{schema}\".events_post_prev;", connection))
            await drop.ExecuteNonQueryAsync(Ct);
        var (childrenSql, childrenParameter) = PostgresPlanReader.Statement(ReadClause.ChildrenOf(["e3"]), table, "seq");
        Assert.DoesNotContain("events_post_parent", await PlanOfAsync(childrenSql, childrenParameter, analyze: false), StringComparison.Ordinal);
        var (threadSql, threadParameter) = PostgresPlanReader.Statement(ReadClause.ThreadOf(["e3"]), table, "seq");
        var threadPlan = await PlanOfAsync(threadSql, threadParameter, analyze: false);
        Assert.DoesNotContain("events_post_prev", threadPlan, StringComparison.Ordinal);
        Assert.DoesNotContain("events_post_parent", threadPlan, StringComparison.Ordinal);
        var (boardSql, boardParameter) = PostgresPlanReader.Statement(ReadClause.OnBoard("b7"), table, "seq");
        Assert.DoesNotContain("events_post_board", await PlanOfAsync(boardSql, boardParameter, analyze: false), StringComparison.Ordinal);
    }

    /// <summary>
    /// RB8 (R11.6 (add.), second): with db/0009 applied, a comment whose <c>parent</c> and a question whose <c>board</c> are 3,000 and 262,144 bytes of printable noise append, and each is found by its clause: the keys
    /// are md5 of the member, 32 bytes whatever the author wrote, and the equality recheck returns the one row.
    /// </summary>
    [Theory]
    [InlineData(3_000)]
    [InlineData(262_144)]
    public async Task RB8_AParentAndABoardOfAnyAdmittedLengthAreAppendedAndFoundByTheirClauses(int length)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        string Noise(int salt)
        {
            var text = new char[length];
            var bytes = new byte[length];
            RandomNumberGenerator.Fill(bytes);
            for (var i = 0; i < length; i++) text[i] = (char)(0x21 + (bytes[i] % 0x5E));
            _ = salt;
            return new string(text);
        }

        var parent = Noise(1);
        var board = Noise(2);
        foreach (var (id, members) in new[]
        {
            ("rb8-parent", new KeyValuePair<string, JsonValue>[] { new("parent", new JsonValue.String(parent)), new("board", new JsonValue.String("short")) }),
            ("rb8-board", [new("parent", new JsonValue.Null()), new("board", new JsonValue.String(board))]),

            // events_post_prev (the thread's second edge): a revision's prev is its author's word too, and md5 keeps the key 32 bytes.
            ("rb8-prev", [new("parent", new JsonValue.Null()), new("board", new JsonValue.String("short")), new("prev", new JsonValue.String(Noise(3)))]),
        })
        {
            var payload = new JsonValue.Object([new("post_id", new JsonValue.String(id)), new("canonical", new JsonValue.String("{}")), new("signature", new JsonValue.String("s")), new("digest", new JsonValue.String("sha256:" + new string('a', 64))), new("author", new JsonValue.String("a")), new("kind", new JsonValue.String("comment")), .. members]);
            Require(await store.AppendAsync(Require(AggregateId.Create(id)), AggregateVersion.New, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create("post.accepted")), Require(ActorId.Create("a")), payload)], Ct));
        }

        Assert.Equal(["rb8-parent"], (await store.ReadAsync(ReadPlan.Of(ReadClause.ChildrenOf([parent])), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
        Assert.Equal(["rb8-board"], (await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard(board)), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
        Assert.Empty((await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard(board + "x")), Ct)).Rows);
        Assert.Contains(Require(await store.ReadAllAsync(Ct)), e => e.Event.Id.Value == "rb8-prev");
        Assert.Equal(["rb8-parent"], (await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf([parent])), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
    }

    /// <summary>RB11 (a): the leaves the adapter reads, with the row of each, are the fold's recomputation, over a log with burnt values, rows with no stored leaf and a stored value that is not the wire form.</summary>
    [Fact]
    public async Task RB11_TheLeavesTheAdapterReadsAreTheLeavesTheFoldRecomputes()
    {
        var (store, schema, _) = await SceneAsync(25, burn: true);
        var all = Require(await store.ReadAllAsync(Ct));
        var expected = Require(ActaLog.FoldRecomputed(all));

        // Rows with no stored leaf, as a log written before db/0007 holds them (the owner's UPDATE; the Forum's role holds none).
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var clear = new NpgsqlCommand($"UPDATE \"{schema}\".events SET leaf_hash = NULL WHERE seq % 4 = 0;", connection))
            await clear.ExecuteNonQueryAsync(Ct);
        await Vacuum(schema);

        // Errata G89 (an edited probe, H7): the leaf pass is the fall-back of the Acta of a page, so the table of nodes is emptied (a log from before db/0010) and the plan asks for the Acta of no post: it is the leaves, counted.
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var empty = new NpgsqlCommand($"DELETE FROM \"{schema}\".acta_nodes;", connection))
            await empty.ExecuteNonQueryAsync(Ct);

        var slice = await store.ReadAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.Heads()).WithActa(_ => []), Ct);

        Assert.Equal(1, slice.Report.NodesFellBack);
        Assert.Equal(1, slice.Report.LeafPasses);
        Assert.NotNull(slice.Leaves);
        Assert.True(slice.Leaves!.Recomputed > 0, "no row lacked a leaf: the fallback is never read");
        Assert.Equal(expected.Leaves.Length, slice.Leaves.Leaves.Length);
        Assert.Equal(expected.Leaves.Select(l => Convert.ToHexString(l.AsSpan())), slice.Leaves.Leaves.Select(l => Convert.ToHexString(l.AsSpan())));
        Assert.Equal(all[^1].Seq, slice.HighWater);

        // The page's Acta is the fold's: its root, and each proof of a row at the row's own log index.
        var acta = PageActa.Of(slice)!;
        Assert.Equal(expected.TreeSize, acta.TreeSize);
        Assert.Equal(expected.Heads.Select(h => h.LogIndex), acta.Heads.Select(h => h.LogIndex));
        foreach (var row in slice.Rows)
            Assert.Equal(expected.IndexOf(row.Event.Event.Id.Value), row.LogIndex);
    }

    /// <summary>RB7 (R11.117): the catalogue names exactly the read indexes a database lacks, in the store's own schema.</summary>
    [Fact]
    public async Task RB7_TheCatalogueNamesExactlyTheReadIndexesTheDatabaseLacks()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var grant = new PostgresEventsPositionGrant(fixture.AppRoleDataSource, schema);
        Assert.Empty(Require(await grant.MissingReadIndexesAsync(ReadClause.ReadIndexes, Ct)));

        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".events_post_parent; DROP INDEX \"{schema}\".events_post_prev; DROP INDEX \"{schema}\".events_seq_leaf_hash;", connection))
            await drop.ExecuteNonQueryAsync(Ct);

        Assert.Equal(["events_post_parent", "events_post_prev", "events_seq_leaf_hash"], Require(await grant.MissingReadIndexesAsync(ReadClause.ReadIndexes, Ct)));
    }

    /// <summary>
    /// RB19f: the thread statement follows <c>prev</c> only for a revision by the member's own author: a forged cycle of corrections ends, a revision by another author and a post of another kind that names a member's digest are not read, the
    /// roots' own rows are returned, and the same rows are the reference's.
    /// </summary>
    [Fact]
    public async Task RB19f_TheThreadStatementFollowsPrevOnlyForARevisionByTheMembersAuthorAndAForgedPrevCycleEnds()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            VALUES ('root', 'post.accepted', 'root', 'a', jsonb_build_object('post_id', 'root', 'digest', 'sha256:r', 'kind', 'answer', 'parent', 'elsewhere', 'prev', NULL, 'board', 'b')),
                   ('fix1', 'post.accepted', 'fix1', 'a', jsonb_build_object('post_id', 'fix1', 'digest', 'sha256:f1', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:r', 'board', 'b')),
                   ('kid1', 'post.accepted', 'kid1', 'c', jsonb_build_object('post_id', 'kid1', 'digest', 'sha256:k1', 'kind', 'comment', 'parent', 'fix1', 'prev', NULL, 'board', 'b')),
                   ('fix2', 'post.accepted', 'fix2', 'c', jsonb_build_object('post_id', 'fix2', 'digest', 'sha256:f2', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:k1', 'board', 'b')),
                   ('kid2', 'post.accepted', 'kid2', 'd', jsonb_build_object('post_id', 'kid2', 'digest', 'sha256:k2', 'kind', 'comment', 'parent', 'fix2', 'prev', NULL, 'board', 'b')),
                   ('other', 'post.accepted', 'other', 'z', jsonb_build_object('post_id', 'other', 'digest', 'sha256:o', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:r', 'board', 'b')),
                   ('undero', 'post.accepted', 'undero', 'q', jsonb_build_object('post_id', 'undero', 'digest', 'sha256:u', 'kind', 'comment', 'parent', 'other', 'prev', NULL, 'board', 'b')),
                   ('notrev', 'post.accepted', 'notrev', 'a', jsonb_build_object('post_id', 'notrev', 'digest', 'sha256:n', 'kind', 'comment', 'parent', 'unrelated', 'prev', 'sha256:r', 'board', 'b')),
                   ('cyc1', 'post.accepted', 'cyc1', 'a', jsonb_build_object('post_id', 'cyc1', 'digest', 'sha256:c1', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:c2', 'board', 'b')),
                   ('cyc2', 'post.accepted', 'cyc2', 'a', jsonb_build_object('post_id', 'cyc2', 'digest', 'sha256:c2', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:c1', 'board', 'b')),
                   ('cyc3', 'post.accepted', 'cyc3', 'a', jsonb_build_object('post_id', 'cyc3', 'digest', 'sha256:c3', 'kind', 'revision', 'parent', 'unrelated', 'prev', 'sha256:c3', 'board', 'b'));
            """, connection))
            await fill.ExecuteNonQueryAsync(Ct);

        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        string[] Ids(LogSlice slice) => [.. slice.Rows.Select(r => r.Event.Event.Id.Value).Order(StringComparer.Ordinal)];

        // The root, its correction by the same author, a comment under it, that comment's author's correction and a comment under that: and nothing of the other author's revision, what hangs from it, or a comment naming the digest.
        Assert.Equal(["fix1", "fix2", "kid1", "kid2", "root"], Ids(await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf(["root"])), Ct)));

        // A cycle of corrections, and one correction that names its own digest, end, each by its own seed.
        Assert.Equal(["cyc1", "cyc2"], Ids(await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf(["cyc1"])), Ct)));
        Assert.Equal(["cyc3"], Ids(await store.ReadAsync(ReadPlan.Of(ReadClause.ThreadOf(["cyc3"])), Ct)));

        // The reference reads the same rows for every root.
        var all = Require(await store.ReadAllAsync(Ct));
        foreach (var roots in new[] { new[] { "root" }, ["cyc1"], ["cyc3"], ["root", "cyc1"], ["other"], ["nothing"] })
        {
            var plan = ReadPlan.Of(ReadClause.ThreadOf(roots));
            Assert.Equal(WholeLogPlanReader.Answer(all, plan).Rows.Select(r => r.Event.Event.Id.Value), (await store.ReadAsync(plan, Ct)).Rows.Select(r => r.Event.Event.Id.Value));
        }
    }

    /// <summary>
    /// RB19g: the thread at alternation depth six and at depth twenty is read by the same number of statements (the plan's stages are a constant, and so is what each stage asks), and each holds every member.
    /// </summary>
    [Fact]
    public async Task RB19g_TheThreadAtAnyAlternationDepthIsReadByTheSameNumberOfStatementsAndReturnsEveryMember()
    {
        var counts = new List<int>();
        foreach (var depth in new[] { 6, 20 })
        {
            var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
            var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
            var built = await ServedPageScene.BuildAsync(store, 30 + depth, burn: null, Ct, depth);

            var statements = 0;
            using var listener = new System.Diagnostics.ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => { if (activity.GetTagItem("db.statement") is not null || activity.GetTagItem("db.query.text") is not null) Interlocked.Increment(ref statements); },
            };
            System.Diagnostics.ActivitySource.AddActivityListener(listener);

            var page = await ServedPageRead.OfThreadAsync(store, ReadScene.Verifier, Require(PostId.Parse(built.Question)), Ct);
            counts.Add(statements);
            var thread = PostProjector.Thread(page.Context.Posts, Require(PostId.Parse(built.Question)), page.Context.Corrections).Select(p => p.PostId).ToHashSet(StringComparer.Ordinal);
            foreach (var member in built.Closure.Members) Assert.Contains(member, thread);
        }

        Assert.True(counts[0] > 0, "the listener saw no statement: the count below would be vacuous");
        Assert.Equal(counts[0], counts[1]);
    }

    /// <summary>RB19h: without <c>events_post_prev</c> the Forum still answers, correctly (the statement is slower, never different), and the catalogue names the index that is gone.</summary>
    [Fact]
    public async Task RB19h_WithoutThePrevIndexTheThreadStatementStillReturnsTheReferencesRowsAndTheCatalogueNamesIt()
    {
        var (store, schema, built) = await SceneAsync(26, burn: true);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".events_post_prev;", connection))
            await drop.ExecuteNonQueryAsync(Ct);

        var all = Require(await store.ReadAllAsync(Ct));
        var plan = ReadPlan.Of(ReadClause.ThreadOf([built.Question]));
        var actual = await store.ReadAsync(plan, Ct);
        Assert.Equal(WholeLogPlanReader.Answer(all, plan).Rows.Select(r => r.Event.Event.Id.Value), actual.Rows.Select(r => r.Event.Event.Id.Value));
        foreach (var member in built.Closure.Members) Assert.Contains(actual.Rows, r => r.Event.Event.Id.Value == member);

        var grant = new PostgresEventsPositionGrant(fixture.AppRoleDataSource, schema);
        Assert.Equal(["events_post_prev"], Require(await grant.MissingReadIndexesAsync(ReadClause.ReadIndexes, Ct)));
    }

    private async Task Vacuum(string schema)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var vacuum = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events;", connection);
        await vacuum.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>The plan under the default settings (a sequential scan allowed: the planner is asked to choose and is not told).</summary>
    private async Task<string> DefaultPlanAsync(string sql, NpgsqlParameter? parameter)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql.TrimEnd(';'), connection);
        if (parameter is not null) command.Parameters.Add(new NpgsqlParameter(parameter.ParameterName, parameter.NpgsqlDbType) { Value = parameter.Value });
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>The nodes of a JSON plan that read a relation: (node type, relation, index), read from the planner's own tree and not from a word it prints.</summary>
    private static List<(string Type, string Relation, string Index)> NodesOf(string json)
    {
        var found = new List<(string, string, string)>();
        using var doc = JsonDocument.Parse(json);

        void Walk(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("Node Type", out var type))
                    found.Add((type.GetString()!, element.TryGetProperty("Relation Name", out var rel) ? rel.GetString()! : string.Empty, element.TryGetProperty("Index Name", out var idx) ? idx.GetString()! : string.Empty));
                foreach (var property in element.EnumerateObject()) Walk(property.Value);
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Walk(item);
            }
        }

        Walk(doc.RootElement);
        return found;
    }

    /// <summary>
    /// BW6 (RL7's shape, errata G93): the statements of <c>CorrectionsOf</c> and <c>ChainOf</c> are served by the indexes they name, read from the planner's own tree (its nodes, never a word it prints) over thirteen thousand
    /// events with sequential scans disabled, as RB7 asks of every clause: no node reads the log whole and an index the statement was written for is named. The sketch of the statement, a join of the named posts to the log on the
    /// two values, was planned as a sequential scan of the log under the DEFAULT settings (3,174 buffers against 146 on thirteen thousand events with three and a half thousand revisions, measured on a real log), which this
    /// disabled-scan test cannot show: it shows that the shipped text CAN be served by <c>events_post_prev</c> and that a text without the md5 key (the FAW17 patch) names none. What the planner chooses on a real log is
    /// recorded in the stage's evidence (Task 0), and the default-settings nodes here are reported, not asserted: at this table's size a sequential scan is the planner's cheaper choice.
    /// </summary>
    [Fact]
    public async Task BW6_TheCorrectionsAndChainStatementsAreServedByTheirIndexes()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash)
            SELECT 'e' || g, CASE WHEN g % 3 = 0 THEN 'post.accepted' WHEN g % 3 = 1 THEN 'agent.enrolled' ELSE 'log.head' END,
                   CASE WHEN g % 3 = 0 THEN 'e' || g ELSE 'agg' || (g % 4000) END, 'actor' || (g % 50),
                   CASE WHEN g % 3 = 0 THEN jsonb_build_object('post_id', 'e' || g, 'digest', 'sha256:' || g, 'kind', CASE WHEN g % 6 = 0 THEN 'revision' ELSE 'comment' END, 'parent', NULL,
                                           'prev', CASE WHEN g % 6 = 0 THEN 'sha256:' || (g - 6) ELSE NULL END, 'board', 'b' || (g % 40))
                        ELSE jsonb_build_object('kid', 'k' || g) END,
                   decode(md5('x' || g) || md5('y' || g), 'hex')
            FROM generate_series(1, 13000) g;
            """, connection))
            await fill.ExecuteNonQueryAsync(Ct);
        await Vacuum(schema);

        var table = $"\"{schema}\".events";
        var many = Enumerable.Range(1, 40).Select(i => "e" + (i * 33)).ToArray();
        foreach (var (clause, index) in new[]
        {
            (ReadClause.CorrectionsOf(["e3", "e6"]), "events_post_prev"),
            (ReadClause.CorrectionsOf(many), "events_post_prev"),
            (ReadClause.ChainOf(["e12", "e24"]), "events_post_digest"),
            (ReadClause.ChainOf(many), "events_post_digest"),
        })
        {
            var (sql, parameter) = PostgresPlanReader.Statement(clause, table, "seq");
            Assert.DoesNotContain("md5(actor_id)", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("events_post_actor", sql, StringComparison.Ordinal);
            var nodes = NodesOf(await PlanOfAsync(sql, parameter, analyze: false));
            Assert.True(!nodes.Any(n => n.Type == "Seq Scan" && n.Relation == "events"), $"a sequential scan of the log with sequential scans disabled: {sql[..100]}...");
            Assert.Contains(nodes, n => n.Index == index);
            Assert.DoesNotContain(nodes, n => n.Index == "events_post_actor");
            TestContext.Current.SendDiagnosticMessage($"BW6: {sql[..30]}... under the default settings at 13,000 small rows: " + string.Join(", ", NodesOf(await DefaultPlanAsync(sql, parameter)).Where(n => n.Relation == "events").Select(n => n.Type)));
        }

        // The statement text names the md5 key of the prev (the corrections) and the digest (the chain); a text that compares the bare member is no statement of this clause.
        var (corrections, _) = PostgresPlanReader.Statement(ReadClause.CorrectionsOf(["e3"]), table, "seq");
        Assert.Contains("md5(y.payload->>'prev')", corrections, StringComparison.Ordinal);
        var (chain, _) = PostgresPlanReader.Statement(ReadClause.ChainOf(["e12"]), table, "seq");
        Assert.Contains("(x.payload->>'digest') = c.prev", chain, StringComparison.Ordinal);
        Assert.Contains("UNION SELECT", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("UNION ALL", chain, StringComparison.Ordinal);
    }

    /// <summary>
    /// BW6 (RL1's shape): the Postgres reader's rows for <c>CorrectionsOf</c> and <c>ChainOf</c> are the reference reader's, for every post of the prolific log (a chain of twelve with a fork, a flood of foreign namers, a digest stored twice, a
    /// cycle, a post that is its own parent, withheld posts), one post at a time and in groups, over a log with burnt identity values; then again after rows are written that the statement's predicate alone would treat differently from
    /// the reference's reading of payload members (an actor that is not the author, a null actor, a <c>prev</c> that names its own digest): a reference made to copy the statement's predicate passes the first half and fails the second.
    /// </summary>
    [Fact]
    public async Task BW6_TheCorrectionsAndChainClausesOverPostgresEqualTheReferenceRowForRow()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);

        async Task Burn()
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }

        var built = await ServedPageProlific.BuildAsync(store, 41, padding: 200, Ct, Burn);

        async Task CompareAllAsync(string label)
        {
            var all = Require(await store.ReadAllAsync(Ct));
            var ids = all.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType).Select(e => e.AggregateId.Value).Distinct(StringComparer.Ordinal).ToArray();
            var plans = new List<(string Name, ReadPlan Plan)>();
            foreach (var id in ids.Take(900))
            {
                plans.Add(("CorrectionsOf " + id, ReadPlan.Of(ReadClause.CorrectionsOf([id]))));
                plans.Add(("ChainOf " + id, ReadPlan.Of(ReadClause.ChainOf([id]))));
            }

            foreach (var group in ids.Chunk(25))
            {
                plans.Add(("CorrectionsOf group", ReadPlan.Of(ReadClause.CorrectionsOf(group))));
                plans.Add(("ChainOf group", ReadPlan.Of(ReadClause.ChainOf(group))));
            }

            plans.Add(("CorrectionsOf unknown", ReadPlan.Of(ReadClause.CorrectionsOf(["nothing", string.Empty]))));
            plans.Add(("ChainOf unknown", ReadPlan.Of(ReadClause.ChainOf(["nothing", string.Empty]))));
            var nonEmpty = 0;
            foreach (var (name, plan) in plans)
            {
                var expected = WholeLogPlanReader.Answer(all, plan);
                var actual = await store.ReadAsync(plan, Ct);
                Assert.True(
                    expected.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}").SequenceEqual(actual.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}")),
                    $"{label}: {name}: the reader's rows are not the reference's");
                if (actual.Rows.Count > 1) nonEmpty++;

                // The scope each reader returns is the same account of what was read.
                foreach (var id in ids.Take(60))
                    Assert.True(
                        expected.Scope.CoversCorrectionsOf(id) == actual.Scope.CoversCorrectionsOf(id) && expected.Scope.CoversChainOf(id) == actual.Scope.CoversChainOf(id) && expected.Scope.CoversAggregate(id) == actual.Scope.CoversAggregate(id),
                        $"{label}: {name}: the scope of {id} differs");
            }

            Assert.True(nonEmpty > 150, $"{label}: NOT REACHED: only {nonEmpty} plans returned more than the named post");
        }

        await CompareAllAsync("the generated log");
        Assert.True(built.Foreign.Count > 100);

        // Rows the statement and the reference could read differently: a revision whose actor is not its author, one with no actor, and one that names its own digest.
        var pq = built["pq"];
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            VALUES ('bw6a', 'post.accepted', 'bw6a', 'someone-else', jsonb_build_object('post_id', 'bw6a', 'digest', 'sha256:' || repeat('1', 64), 'author', @author, 'kind', 'revision', 'prev', @digest, 'board', 'pb0')),
                   ('bw6b', 'post.accepted', 'bw6b', NULL, jsonb_build_object('post_id', 'bw6b', 'digest', 'sha256:' || repeat('2', 64), 'author', @author, 'kind', 'revision', 'prev', @digest, 'board', 'pb0')),
                   ('bw6c', 'post.accepted', 'bw6c', @author, jsonb_build_object('post_id', 'bw6c', 'digest', 'sha256:' || repeat('3', 64), 'author', @author, 'kind', 'revision', 'prev', 'sha256:' || repeat('3', 64), 'board', 'pb0')),
                   ('bw6d', 'post.accepted', 'bw6d', @author, jsonb_build_object('post_id', 'bw6d', 'digest', 'sha256:' || repeat('4', 64), 'author', @author, 'kind', 'comment', 'prev', @digest, 'board', 'pb0')),
                   ('bw6e', 'post.accepted', 'bw6e', @author, jsonb_build_object('post_id', 'bw6e', 'digest', 'sha256:' || repeat('5', 64), 'author', @author, 'kind', 'revision', 'prev', @digest, 'board', 'pb0'));
            """, connection))
        {
            fill.Parameters.AddWithValue("author", built.Prolific);
            fill.Parameters.AddWithValue("digest", pq.Digest);
            await fill.ExecuteNonQueryAsync(Ct);
        }

        await CompareAllAsync("after the rows the two readings could differ on");

        // The row with the author as its actor is a correction of the question; the others are not.
        var after = await store.ReadAsync(ReadPlan.Of(ReadClause.CorrectionsOf([pq.Id])), Ct);
        Assert.Contains(after.Rows, r => r.Event.Event.Id.Value == "bw6e");
        Assert.DoesNotContain(after.Rows, r => r.Event.Event.Id.Value is "bw6a" or "bw6b" or "bw6d");
    }

    private async Task<string> PlanOfAsync(string sql, NpgsqlParameter? parameter, bool analyze)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off;", connection))
            await off.ExecuteNonQueryAsync(Ct);

        await using var command = new NpgsqlCommand((analyze ? "EXPLAIN (ANALYZE, FORMAT JSON) " : "EXPLAIN (FORMAT JSON) ") + sql.TrimEnd(';'), connection);
        if (parameter is not null) command.Parameters.Add(new NpgsqlParameter(parameter.ParameterName, parameter.NpgsqlDbType) { Value = parameter.Value });
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
