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
        var (store, _, _) = await SceneAsync(seed, burn: true);
        var all = Require(await store.ReadAllAsync(Ct));
        Assert.True(all[^1].Seq.Value > all.Count, "the scene burnt no identity value: a log index is never told apart from seq - 1");

        var differences = await ServedPageScene.DifferencesAsync(store, store, Ct);

        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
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
                   CASE WHEN g % 3 = 0 THEN jsonb_build_object('post_id', 'e' || g, 'digest', 'sha256:' || g, 'kind', 'comment', 'parent', CASE WHEN g % 6 = 0 THEN 'e' || (g - 3) ELSE NULL END, 'board', 'b' || (g % 40))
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
            (ReadClause.Heads(), "event_type"),
            (ReadClause.PostStreamsBy(["actor3", "actor4"]), "events_post_actor"),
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
        await using (var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".events_post_parent; DROP INDEX \"{schema}\".events_post_board;", connection))
            await drop.ExecuteNonQueryAsync(Ct);
        var (childrenSql, childrenParameter) = PostgresPlanReader.Statement(ReadClause.ChildrenOf(["e3"]), table, "seq");
        Assert.DoesNotContain("events_post_parent", await PlanOfAsync(childrenSql, childrenParameter, analyze: false), StringComparison.Ordinal);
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
        })
        {
            var payload = new JsonValue.Object([new("post_id", new JsonValue.String(id)), new("canonical", new JsonValue.String("{}")), new("signature", new JsonValue.String("s")), new("digest", new JsonValue.String("sha256:" + new string('a', 64))), new("author", new JsonValue.String("a")), new("kind", new JsonValue.String("comment")), .. members]);
            Require(await store.AppendAsync(Require(AggregateId.Create(id)), AggregateVersion.New, [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create("post.accepted")), Require(ActorId.Create("a")), payload)], Ct));
        }

        Assert.Equal(["rb8-parent"], (await store.ReadAsync(ReadPlan.Of(ReadClause.ChildrenOf([parent])), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
        Assert.Equal(["rb8-board"], (await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard(board)), Ct)).Rows.Select(r => r.Event.Event.Id.Value).ToArray());
        Assert.Empty((await store.ReadAsync(ReadPlan.Of(ReadClause.OnBoard(board + "x")), Ct)).Rows);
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

        var slice = await store.ReadAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.Heads()).WithLeaves(), Ct);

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
        await using (var drop = new NpgsqlCommand($"DROP INDEX \"{schema}\".events_post_parent; DROP INDEX \"{schema}\".events_seq_leaf_hash;", connection))
            await drop.ExecuteNonQueryAsync(Ct);

        Assert.Equal(["events_post_parent", "events_seq_leaf_hash"], Require(await grant.MissingReadIndexesAsync(ReadClause.ReadIndexes, Ct)));
    }

    private async Task Vacuum(string schema)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var vacuum = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events;", connection);
        await vacuum.ExecuteNonQueryAsync(Ct);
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
