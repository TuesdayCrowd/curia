using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests;
using Curia.Application.Tests.Reads;
using Curia.Domain.Search;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// The class C reads over the database (errata G87, seventh part, R9.83, R9.84, R11.122): RL1's third way (the plan over Postgres, whose index rows the real append wrote, held to the oracle over the same log, with identity values
/// burnt between appends and a clock the scene moves backwards once), the aggregate clauses held to the reference reader row for row (RL1c), the planner's own plan of each statement (RL7, rule PC) and the query side at the
/// maxima (RL8, H4).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ClassCReadsPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Filler = 12_000;

    private async Task<(PostgresEventStore Store, ClassCBuilt Built, SearchSceneBuilt Search, string Schema)> SceneAsync(int seed, int filler = 0)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var clock = new SteppingClock();
        var store = new PostgresEventStore(fixture.AppRoleDataSource, clock, fixture.PermissiveLifecycleGate(), schema);

        async Task Burn()
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }

        var search = await SearchScene.BuildAsync(store, seed, burn: null, Ct, namedLarge: 20, twinHeavy: 24);
        var built = await ClassCScene.ExtendAsync(store, search, clock, seed, Burn, Ct);

        if (filler > 0)
        {
            // Filler: posts the planner sees as a log of this size (rows only: a plan reads statistics and indexes, not meaning): questions on eight boards by 400 authors, and one in a hundred accepted (about one row in a hundred of the log is an acceptance).
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using (var fill = new NpgsqlCommand(
                $$"""
                CREATE INDEX ON "{{schema}}".events (aggregate_id, seq);   -- db/0001's two indexes, which the fixture's re-typed events table lacks and a deployment has
                CREATE INDEX ON "{{schema}}".events (event_type, seq);
                INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
                SELECT 'f' || g, 'post.accepted', 'f' || g, 'filler-author-' || (g % 400),
                       jsonb_build_object('post_id', 'f' || g, 'digest', 'sha256:f' || md5(g::text) || md5((g + 1)::text), 'board', 'board' || (g % 8), 'kind', 'question', 'canonical', '{}')
                FROM generate_series(1, {{filler}}) g;
                INSERT INTO "{{schema}}".search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated)
                SELECT e.seq, 1, e.event_id, e.payload->>'digest', e.payload->>'board', 'question', e.actor_id, ARRAY['tag' || (e.seq % 60)], false
                FROM "{{schema}}".events e WHERE e.event_id LIKE 'f%';
                INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
                SELECT 'fa' || g, 'answer.accepted', 'f' || g, 'filler-author-' || (g % 400), jsonb_build_object('thread_root', 'f' || g, 'answer_id', 'x' || g, 'accepted_by', 'filler')
                FROM generate_series(1, {{filler}}, 100) g;
                """, connection))
                await fill.ExecuteNonQueryAsync(Ct);

            await using var analyze = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events, \"{schema}\".search_docs;", connection);
            await analyze.ExecuteNonQueryAsync(Ct);
        }

        return (store, built, search, schema);
    }

    /// <summary>RL1: the list of boards over the database equals the whole-log list at every bound and board.</summary>
    [Fact]
    public async Task RL1_TheListOfBoardsOverPostgresEqualsTheWholeLogListAtEveryBound()
    {
        var (store, built, _, _) = await SceneAsync(1);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        Assert.Empty(ClassCManifest.Missing(all, built.Reader));
        Assert.True(all[^1].Seq.Value > all.Count, "the scene burnt no identity value");

        var tally = new ClassCTally();
        var differences = await ClassCEquivalence.BoardDifferencesAsync(store, store, ClassCEquivalenceTests.BoardSpecsOf(all), Ct, "postgres ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Reads > 100 && tally.Boards > 2000 && tally.Bounded > 60, $"the run compared too little: {tally.Reads} reads, {tally.Boards} board rows, {tally.Bounded} below the newest bound");
    }

    /// <summary>RL1: the inbox over the database equals the whole-log inbox through every page, for every reader, board, tag set and limit, across what lands between two pages.</summary>
    [Fact]
    public async Task RL1_TheInboxOverPostgresEqualsTheWholeLogInboxThroughEveryPage()
    {
        var (store, built, _, _) = await SceneAsync(1);
        Assert.Empty(ClassCManifest.Missing((await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type)), built.Reader));

        var tally = new ClassCTally();
        var differences = await ClassCEquivalence.InboxDifferencesAsync(store, store, ClassCEquivalenceTests.InboxSpecsOf(built), Ct, "postgres ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Pages > 250 && tally.Hits > 600 && tally.Cursors > 25 && tally.Unmatched > 5 && tally.Counted > 2000 && tally.Disputed > 0, $"the run compared too little: {tally.Pages} pages, {tally.Hits} hits, {tally.Cursors} cursors, {tally.Unmatched} unmatched, {tally.Counted} counted, {tally.Disputed} disputed");
    }

    /// <summary>
    /// RL1c: the aggregate clauses answer as the reference reader answers them, row for row: the counts, the named docs, the page and the rows of the slice, for a board filter, a bound and a reader, over a log with burnt identity values.
    /// What is held here is the SQL; the folds above it are held by RL1.
    /// </summary>
    [Fact]
    public async Task RL1c_TheAggregateClausesOverPostgresEqualTheReferenceReaderRowForRow()
    {
        var (store, built, _, _) = await SceneAsync(1);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var rules = SearchEquivalence.Rules;
        var compared = 0;

        async Task SameAsync(ReadPlan plan, ReadClause clause, string name)
        {
            var expected = WholeLogPlanReader.Answer(all, plan);
            var actual = await ((IPositionedEventReader)store).ReadAsync(plan, Ct);
            var (e, a) = (expected.DocsOf(clause), actual.DocsOf(clause));
            Assert.Equal(e.Unnamed.Select(d => d.Doc.Seq), a.Unnamed.Select(d => d.Doc.Seq));
            Assert.Equal(e.Named.Select(d => d.Doc.Seq), a.Named.Select(d => d.Doc.Seq));
            Assert.Equal(expected.Rows.Select(r => (r.LogIndex, r.Event.Seq.Value)), actual.Rows.Select(r => (r.LogIndex, r.Event.Seq.Value)));
            Assert.Equal(expected.HighWater, actual.HighWater);
            Assert.Equal(expected.Newest, actual.Newest);
            switch (e.Aggregate)
            {
                case BoardTallyResult t:
                    var u = (BoardTallyResult)a.Aggregate!;
                    Assert.Equal(t.Unnamed, u.Unnamed);
                    Assert.Equal(t.AuthorSeen.Order(), u.AuthorSeen.Order());
                    break;
                case InboxTallyResult i:
                    var inbox = (InboxTallyResult)a.Aggregate!;
                    Assert.Equal((i.Own, i.Answered, i.Open), (inbox.Own, inbox.Answered, inbox.Open));
                    Assert.Equal(i.AnsweredNamedSeqs.Order(), inbox.AnsweredNamedSeqs.Order());
                    break;
                case BoardPageResult:
                    Assert.IsType<BoardPageResult>(a.Aggregate);
                    break;
                default:
                    Assert.Fail(name + ": no aggregate");
                    break;
            }

            compared++;
        }

        foreach (var bound in new long?[] { null, all[all.Count / 4].Seq.Value, all[all.Count / 2].Seq.Value, all[^1].Seq.Value - 5 })
            foreach (var board in new string?[] { null, "alpha", "mb-003", "lw", "ntb", "cr", "nosuch" })
            {
                var clause = ReadClause.BoardTally(rules, board);
                var plan = ReadPlan.Staged(_ => [ReadClause.Keys(), ReadClause.ModerationSubjects(), clause]);
                await SameAsync(bound is { } b ? plan.AsOf(b) : plan, clause, $"boards {board} as of {bound}");
            }

        foreach (var board in new string?[] { null, "ib", "ibmany", "ibnamed", "ibtags", "nosuch" })
            foreach (var tag in new[] { Array.Empty<string>(), ["rust"], ["go"] })
                foreach (var (after, limit) in new[] { (0L, 25), (0L, 3), (all[all.Count / 2].Seq.Value, 7) })
                {
                    var tagKeys = tag.Select(t => SearchIndex.Key(rules.Fold.Fold(t))).ToImmutableArray();
                    var clause = ReadClause.InboxDocs(rules, board, tagKeys, built.Reader, after, limit);
                    await SameAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.ModerationSubjects(), clause), clause, $"inbox {board} {string.Join('+', tag)} after {after} limit {limit}");
                }

        // The board's page (errata G92): the first limit + 1 unnamed docs after the cursor's position, in seq order, and every named one, for each board, bound, position and limit (a statement that lists comments the
        // reference does not, drops its LIMIT or its order, or reads another bound is told from the reference here: BoardPagePostgresTests holds the folds above it).
        foreach (var bound in new long?[] { null, all[all.Count / 2].Seq.Value })
            foreach (var board in new[] { "alpha", "mb-003", "lw", "ntb", "cr", "ib", "ibmany", "ibnamed", "nosuch" })
                foreach (var (after, limit) in new[] { (0L, 2), (0L, 25), (all[all.Count / 3].Seq.Value, 3) })
                {
                    var clause = ReadClause.BoardPageDocs(rules, board, bound, after, limit);
                    await SameAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.ModerationSubjects(), clause), clause, $"page {board} as of {bound} after {after} limit {limit}");
                }

        Assert.True(compared >= 28 + 54 + 54, $"the run compared {compared} clauses");
    }

    private async Task<string> PlanAsync(string schema, string sql, IEnumerable<NpgsqlParameter> parameters, bool seqScan)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        if (!seqScan)
            await using (var off = new NpgsqlCommand("SET enable_seqscan = off;", connection))
                await off.ExecuteNonQueryAsync(Ct);

        await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql, connection);
        foreach (var p in parameters) command.Parameters.Add(new NpgsqlParameter(p.ParameterName, p.NpgsqlDbType) { Value = p.Value });
        _ = schema;
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static bool Scans(string plan, string relation) =>
        Regex.IsMatch(plan, "\"Node Type\": \"Seq Scan\"[^{}]*\"Relation Name\": \"" + relation + "\"");

    /// <summary>
    /// RL7 (rule PC): each aggregate statement names the index it was written for, read from the planner's own plan at the log's size, and under the default settings the inbox's statements never scan the log: the acceptances are read
    /// by the type index and the docs by their own table (a sequential pass over the narrow table is the planner's choice and is bounded by it). The boards' tally reads the instants of the docs' event rows, which the docs do not hold,
    /// and the planner joins them with a pass over <c>events</c> at this size: <i>recorded, not asserted away</i> (the report names it; errata G87, seventh part, non-property).
    /// </summary>
    [Fact]
    public async Task RL7_EveryAggregateStatementNamesItsIndexAndTheInboxNeverScansTheLog()
    {
        var (_, built, _, schema) = await SceneAsync(1, Filler);
        var prefix = $"\"{schema}\".";
        var rules = SearchEquivalence.Rules;
        var report = new List<string>();

        DocsRequest Boards(string? board) => ((DocsRequest)ReadClause.BoardTally(rules, board).AsDocs()!);
        DocsRequest Inbox(string? board, ImmutableArray<string> tags) => ReadClause.InboxDocs(rules, board, tags, built.Reader, 0, 25).AsDocs()!;

        (string Name, DocsRequest Request, string[] Indexes, bool Log)[] statements =
        [
            ("boards", Boards(null), ["search_docs_pkey", "events_pkey"], true),
            ("boards, one board", Boards("board3"), ["search_docs_board"], true),
            ("inbox", Inbox(null, []), ["search_docs_pkey"], false),
            ("inbox, board", Inbox("board3", []), ["search_docs_board"], false),
            ("inbox, tags", Inbox(null, ["tag7"]), ["search_docs_tags_folded"], false),
            ("board page", ReadClause.BoardPageDocs(rules, "board3", null, 0, 25).AsDocs()!, ["search_docs_board", "search_docs_pkey"], false),
        ];

        foreach (var (name, request, indexes, readsLog) in statements)
        {
            var statements2 = PostgresDocsReader.AggregateStatements(prefix, request, null) ?? throw new InvalidOperationException(name);
            if (name == "board page" && !statements2.Counts.Contains("ORDER BY d.seq LIMIT @lim", StringComparison.Ordinal))
                report.Add("board page: the page statement is not ordered by seq and limited to limit + 1 in the statement itself (an order the planner happens to give is not an order)");

            foreach (var (part, sql) in new[] { ("counts", statements2.Counts), ("named", statements2.Named) })
            {
                var off = await PlanAsync(schema, sql, statements2.Parameters, seqScan: false);
                var on = await PlanAsync(schema, sql, statements2.Parameters, seqScan: true);
                if (part == "counts" && !indexes.Any(i => off.Contains(i, StringComparison.Ordinal)))
                    report.Add($"{name} {part}: with sequential scans off the plan names none of {string.Join(", ", indexes)}");

                if (!readsLog && Scans(on, "events"))
                    report.Add($"{name} {part}: a sequential scan of events under the default settings: ");

                if (Scans(on, "events") && readsLog)
                    TestContext.Current.SendDiagnosticMessage($"RL7: {name} {part} passes over events under the default settings at {Filler} filler posts (the docs hold no instant)");
            }
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
    }

    /// <summary>
    /// RL8 (H4): the query side is total and bounded at the maxima. A board, a tag key and a reader of 3,000 and of 262,144 bytes, and an answered list holding one, are answered as the reference answers them (no doc bears them: nothing is counted,
    /// nothing is listed) with no 54000, through both aggregates, as the route asks them.
    /// </summary>
    [Theory]
    [InlineData(3_000)]
    [InlineData(262_144)]
    public async Task RL8_TheQuerySideIsTotalAndBoundedForALongValue(int length)
    {
        var (store, built, _, _) = await SceneAsync(1);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var rules = SearchEquivalence.Rules;
        var @long = new string('b', length);

        var boards = await BoardsRead.ReadAsync(store, ReadScene.Verifier, rules, null, @long, null, 100, Ct);
        Assert.Empty(boards.Rows);

        var agent = Curia.Domain.Primitives.Boundary.AgentId.Parse(built.Reader).Match(v => v, e => throw new InvalidOperationException(e.Type));
        foreach (var (board, tags) in new (string?, string[])[] { (@long, []), (null, [@long]), ("ib", [@long]) })
        {
            var read = await InboxRead.ReadAsync(store, ReadScene.Verifier, rules, agent, board, [.. tags], null, 25, Ct);
            Assert.Empty(read.Hits);
            Assert.Equal(0, read.Matching);
            Assert.Equal(board == @long ? ["board"] : [], read.Unmatched());
        }

        // a board name that bears a post is found at its own length: a stored board is read as it is stored, whatever its length (the equivalence is RL1's)
        var listed = await BoardsRead.ReadAsync(store, ReadScene.Verifier, rules, null, null, null, 100, Ct);
        Assert.True(listed.CountsStated ? !listed.Rows.IsEmpty : !listed.Names.IsEmpty, "the list of boards is empty");
        Assert.NotEmpty(all);
    }
}
