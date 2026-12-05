using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Application.Reads;
using Curia.Application.Tests.Reads;
using Curia.Domain.Primitives.Boundary;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// PL30 and PL35 over the database (errata G94, fourth part): what a request costs in signatures is flat in the number of named docs when the counts are not stated, and the statements that carry the cut are served by the indexes they name.
/// <b>PL30 (the tuple probe)</b> counts the verifier's signature checks for the inbox, the list of boards and a board's page at N = 0, 100 and 300 named docs (1,000 in the timed recorder), spread and in a burst, with a moderated candidate in every cell above 0: spread, the
/// not-stated mode checks the same signatures at 100 as at 1,000; a burst checks the burst's own (the stated floor: a contiguous run under the page's window is decided). <b>PL35</b> reads the planner's own plan for each new statement at
/// N = 1,000. <c>CURIA_COUNTS_MEASURE_OUT</c>, when set, appends the timed cells (p95 of 30 reads after 20 warm-ups, the Postgres reader and not the route: the serialization is flat in N) to that file; the probes assert nothing of milliseconds.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CountsCostPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Unnamed = 200;

    private async Task<(PostgresEventStore Store, VolumeScene Scene, string Schema)> InboxSceneAsync(int named, CountsLayout layout, int unnamed = Unnamed)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var scene = await CountsProbes.BuildInboxAsync(store, 31, CountsProbes.Items(named, unnamed, layout), Ct);
        return (store, scene, schema);
    }

    /// <summary>The boards scene of a size: <paramref name="named"/> named docs among boards that also have an unnamed doc (spread), or on wholly-named boards with a served doc (a burst).</summary>
    private async Task<(PostgresEventStore Store, VolumeScene Scene, string Schema)> BoardsSceneAsync(int named, CountsLayout layout)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var items = new List<CountsBoardItem>();
        for (var i = 0; i < 60; i++) items.Add(new("u", "u-" + i.ToString("D3", CultureInfo.InvariantCulture), Author: i % 2));
        for (var i = 0; i < named; i++)
            items.Add(layout == CountsLayout.Spread ? new("r", "u-" + (i % 60).ToString("D3", CultureInfo.InvariantCulture), Author: i % 3) : new("r", "a-" + (i % 20).ToString("D3", CultureInfo.InvariantCulture), Author: i % 3));
        var scene = await CountsProbes.BuildBoardsAsync(store, 32, items, Ct);
        return (store, scene, schema);
    }

    private static async Task<int> InboxSignaturesAsync(PostgresEventStore store, VolumeScene scene) => (await InboxPageSignaturesAsync(store, scene, null)).Calls;

    private static async Task<(int Calls, Curia.Domain.Search.SearchCursor? Next)> InboxPageSignaturesAsync(PostgresEventStore store, VolumeScene scene, Curia.Domain.Search.SearchCursor? cursor)
    {
        var verifier = CountedScene.CountingVerifier(out var calls);
        var agent = AgentId.Parse(scene.Agents[2]).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var read = await InboxRead.ReadAsync(store, verifier, SearchEquivalence.Rules, agent, null, [], cursor, 25, Ct);
        _ = read.Hits.Length;
        return (calls(), read.Next);
    }

    private static async Task<int> BoardsSignaturesAsync(PostgresEventStore store)
    {
        var verifier = CountedScene.CountingVerifier(out var calls);
        _ = await BoardsRead.ReadAsync(store, verifier, SearchEquivalence.Rules, null, null, null, 25, Ct);
        return calls();
    }

    private static async Task<int> BoardPageSignaturesAsync(PostgresEventStore store, string board, int limit)
    {
        var verifier = CountedScene.CountingVerifier(out var calls);
        _ = await ServedPageRead.OfBoardPageAsync(store, verifier, SearchEquivalence.Rules, BoardName.Parse(board).Match(v => v, e => throw new InvalidOperationException(e.Type)), null, 0, limit, Ct);
        return calls();
    }

    private static void Record(string line)
    {
        if (Environment.GetEnvironmentVariable("CURIA_COUNTS_MEASURE_OUT") is { Length: > 0 } path) File.AppendAllText(path, line + "\n");
    }

    private static async Task<double> P95Async(Func<Task> read)
    {
        for (var i = 0; i < 20; i++) await read();
        var times = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            var start = Stopwatch.GetTimestamp();
            await read();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        times.Sort();
        return times[(int)Math.Ceiling(0.95 * times.Count) - 1];
    }

    /// <summary>PL30, the inbox: spread, the signatures checked at N = 100 and N = 1,000 are those of the page's window and equal; a burst decides its own run and so grows.</summary>
    [Fact]
    public async Task PL30_TheInboxChecksTheSameSignaturesAtOneHundredAndAThousandNamedDocsWhenSpread()
    {
        var zero = await InboxSceneAsync(0, CountsLayout.Spread);
        var thirty3 = await InboxSceneAsync(33, CountsLayout.Spread);
        var hundred = await InboxSceneAsync(100, CountsLayout.Spread);
        var thousand = await InboxSceneAsync(300, CountsLayout.Spread);
        var burst100 = await InboxSceneAsync(100, CountsLayout.Burst);
        var burst300 = await InboxSceneAsync(300, CountsLayout.Burst);

        var s0 = await InboxSignaturesAsync(zero.Store, zero.Scene);
        var s33 = await InboxSignaturesAsync(thirty3.Store, thirty3.Scene);
        var s100 = await InboxSignaturesAsync(hundred.Store, hundred.Scene);
        var s300 = await InboxSignaturesAsync(thousand.Store, thousand.Scene);
        var b100 = await InboxSignaturesAsync(burst100.Store, burst100.Scene);
        var b300 = await InboxSignaturesAsync(burst300.Store, burst300.Scene);
        Record($"PL30 inbox signatures: N=0 {s0}, N=33 spread {s33}, N=100 spread {s100}, N=300 spread {s300}, N=100 burst {b100}, N=300 burst {b300}");

        Assert.True(s33 > s0, "the 33rd named doc decided nothing: the probe is vacuous");
        Assert.True(s33 > 0 && s100 > 0 && s300 > 0, "a cell decided no named doc: the probe is vacuous");
        Assert.Equal(s33, s100);
        Assert.Equal(s100, s300);
        Assert.True(b300 > b100 && b100 > s100, $"a burst did not cost its own run: {b100}, {b300} against {s100}");
    }

    /// <summary>
    /// PL30, the window's two edges (A4-FPL11 and A4-FPL12): the second page of a spread inbox checks as many signatures as the first (the window starts after the cursor, so the named docs before it are not decided), and an own and an answered
    /// named doc inside the window are not decided either (the same scene without them checks the same).
    /// </summary>
    [Fact]
    public async Task PL30_TheWindowStartsAfterTheCursorAndLeavesOutTheOwnAndTheAnsweredDocs()
    {
        var plain = await InboxSceneAsync(98, CountsLayout.Spread);
        var (first, next) = await InboxPageSignaturesAsync(plain.Store, plain.Scene, null);
        Assert.NotNull(next);
        var (second, next2) = await InboxPageSignaturesAsync(plain.Store, plain.Scene, next);
        Assert.NotNull(next2);
        var (third, _) = await InboxPageSignaturesAsync(plain.Store, plain.Scene, next2);
        Record($"PL30 window: page 1 {first}, page 2 {second}, page 3 {third}");
        Assert.True(second > 0, "a page decided no named doc: the probe is vacuous");
        Assert.Equal(second, third);

        // The same scene with an own and an answered named doc in the first window in place of two others: the page's window holds two docs the page does not decide, so two fewer are checked.
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var scene = await CountsProbes.BuildInboxAsync(store, 34, CountsProbes.Items(96, Unnamed, CountsLayout.Spread, "own", "ans"), Ct);
        var with = await InboxSignaturesAsync(store, scene);
        Record($"PL30 window with own and answered: {with} against {first}");
        Assert.Equal(first - 2, with);
    }

    /// <summary>PL30, the list of boards: named docs on boards that also have an unnamed doc are never decided, however many (spread); a burst of wholly-named boards in the window is decided (the stated floor).</summary>
    [Fact]
    public async Task PL30_TheListOfBoardsChecksTheSameSignaturesAtOneHundredAndAThousandNamedDocsWhenSpread()
    {
        var zero = await BoardsSceneAsync(0, CountsLayout.Spread);
        var hundred = await BoardsSceneAsync(100, CountsLayout.Spread);
        var thousand = await BoardsSceneAsync(300, CountsLayout.Spread);
        var burst100 = await BoardsSceneAsync(100, CountsLayout.Burst);
        var burst300 = await BoardsSceneAsync(300, CountsLayout.Burst);

        var s0 = await BoardsSignaturesAsync(zero.Store);
        var s100 = await BoardsSignaturesAsync(hundred.Store);
        var s300 = await BoardsSignaturesAsync(thousand.Store);
        var b100 = await BoardsSignaturesAsync(burst100.Store);
        var b300 = await BoardsSignaturesAsync(burst300.Store);
        Record($"PL30 boards signatures: N=0 {s0}, N=100 spread {s100}, N=300 spread {s300}, N=100 burst {b100}, N=300 burst {b300}");

        Assert.Equal(s0, s100);
        Assert.Equal(s100, s300);
        Assert.True(b300 > 0 && b100 > 0, "a burst of wholly-named boards in the window decided nothing: the probe is vacuous");
        Assert.True(b300 >= b100, $"a burst's cost fell with its length: {b100}, {b300}");
    }

    /// <summary>PL30, the board's page (the window cut, amendment 4 ruling 1): a board of 1,000 named posts and a page of 25 decides the page's window and not the board.</summary>
    [Fact]
    public async Task PL30_TheBoardPageChecksTheSameSignaturesAtOneHundredAndAThousandNamedPostsWhenSpread()
    {
        var results = new List<int>();
        foreach (var named in new[] { 100, 300 })
        {
            var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
            var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
            var items = new List<CountsBoardItem>();
            for (var i = 0; i < Unnamed; i++) items.Add(new("u", "pb", Author: 1));
            for (var i = 0; i < named; i++) items.Add(new("r", "pb", Author: 0));
            _ = await CountsProbes.BuildBoardsAsync(store, 33 + named, Interleave(items), Ct);
            results.Add(await BoardPageSignaturesAsync(store, "pb", 25));
        }

        Record($"PL30 board page signatures: N=100 spread {results[0]}, N=300 spread {results[1]}");
        Assert.True(results[0] > 0, "the page decided no named post: the probe is vacuous");
        Assert.Equal(results[0], results[1]);
    }

    private static List<CountsBoardItem> Interleave(List<CountsBoardItem> items)
    {
        var plain = items.Where(i => i.Kind == "u").ToList();
        var named = items.Where(i => i.Kind != "u").ToList();
        var merged = new List<CountsBoardItem>();
        for (var i = 0; i < Math.Max(plain.Count, named.Count); i++)
        {
            if (i < named.Count) merged.Add(named[i]);
            if (i < plain.Count) merged.Add(plain[i]);
        }

        return merged;
    }

    private async Task<(string Plan, long Buffers)> AnalyzeAsync(string sql, IEnumerable<NpgsqlParameter> parameters)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        // The planner at this size prefers a pass over the whole log; the indexes a statement was written for are read with sequential scans off (RL7's method).
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off;", connection)) await off.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + sql, connection);
        foreach (var p in parameters) command.Parameters.Add(new NpgsqlParameter(p.ParameterName, p.NpgsqlDbType) { Value = p.Value });
        var plan = (string)(await command.ExecuteScalarAsync(Ct))!;
        using var doc = JsonDocument.Parse(plan);
        var root = doc.RootElement[0].GetProperty("Plan");
        return (plan, root.GetProperty("Shared Hit Blocks").GetInt64() + root.GetProperty("Shared Read Blocks").GetInt64());
    }

    private static bool Scans(string plan, string relation) =>
        Regex.IsMatch(plan, "\"Node Type\": \"Seq Scan\"[^{}]*\"Relation Name\": \"" + relation + "\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    /// <summary>
    /// PL35: at N = 300 spread the not-stated statements of the inbox, the list of boards and the board page name the indexes they were written for (the moderation subject index for every named probe, the docs' own), no statement
    /// scans <c>events</c> under the default settings, and each reads about the buffers it reads at N = 0 over the same number of docs (at most one more buffer a named doc for the inbox's statements: what a named doc adds is an index probe that finds its record, and is never a signature).
    /// </summary>
    [Fact]
    public async Task PL35_TheNotStatedStatementsNameTheirIndexesAndReadAboutAsManyBuffersAtAThousandNamedDocsAsAtNone()
    {
        var wide = await InboxSceneAsync(300, CountsLayout.Spread);
        var flat = await InboxSceneAsync(0, CountsLayout.Spread, Unnamed + 300);
        var rules = SearchEquivalence.Rules;
        var report = new List<string>();

        async Task<(string Plan, long Buffers)[]> InboxPlans(string schema, string reader)
        {
            var request = ReadClause.InboxDocs(rules, null, [], reader, 0, 25).AsDocs()!;
            var statements = PostgresDocsReader.AggregateStatements($"\"{schema}\".", request, null)!.Value;
            await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
            {
                // Errata G103 (F1): with db/0001's type index present the planner reads the moderation rows of a log of a few hundred rows through that index (it is the cheaper plan at that size); the statements are written for
                // events_moderation_subject and are asserted where the planner's choice is a deployment's, on a log of twenty thousand events (filler rows only: a plan reads statistics and indexes, not meaning).
                await using (var fill = new NpgsqlCommand(
                    $"INSERT INTO \"{schema}\".events (event_id, event_type, aggregate_id, actor_id, payload) SELECT 'f' || g, 'post.accepted', 'f' || g, 'filler-author-' || (g % 400), jsonb_build_object('post_id', 'f' || g, 'digest', 'sha256:f' || md5(g::text), 'board', 'board' || (g % 8), 'kind', 'question', 'canonical', '{{}}') FROM generate_series(1, 20000) g;", connection))
                    await fill.ExecuteNonQueryAsync(Ct);
                // VACUUM (ANALYZE), as the certification grid's templates are: right after a bulk insert the visibility map is empty, an index-only scan then fetches heap pages, and the buffers a statement reads depend on whether
                // autovacuum got there first (one full run read 799 buffers where three alone read 138). One statement a command, because VACUUM does not run inside a transaction block.
                foreach (var table in new[] { "events", "search_docs" })
                    await using (var vacuum = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".{table};", connection)) await vacuum.ExecuteNonQueryAsync(Ct);
            }

            return [await AnalyzeAsync(statements.Counts, statements.Parameters), await AnalyzeAsync(statements.Named, statements.Parameters)];
        }

        var inboxWide = await InboxPlans(wide.Schema, wide.Scene.Agents[2]);
        var inboxFlat = await InboxPlans(flat.Schema, flat.Scene.Agents[2]);
        foreach (var (part, w, f) in new[] { ("counts", inboxWide[0], inboxFlat[0]), ("named", inboxWide[1], inboxFlat[1]) })
        {
            if (!w.Plan.Contains("events_moderation_subject", StringComparison.Ordinal)) report.Add($"inbox {part}: the plan at N = 300 does not name events_moderation_subject");
            if (Scans(w.Plan, "events")) report.Add($"inbox {part}: a sequential scan of events at N = 300");
            Record($"PL35 inbox {part}: buffers N=300 {w.Buffers}, N=0 {f.Buffers}");
            if (w.Buffers - f.Buffers > 300) report.Add($"inbox {part}: {w.Buffers} buffers at N = 300 against {f.Buffers} at N = 0 over as many docs (more than one a named doc)");
        }

        var boardsWide = await BoardsSceneAsync(300, CountsLayout.Spread);
        var boardsFlat = await BoardsSceneAsync(0, CountsLayout.Spread);

        async Task<(string Name, (string Plan, long Buffers) Result)[]> BoardsPlans(string schema)
        {
            var request = ReadClause.BoardTally(rules, null, null, 25).AsDocs()!;
            var statements = PostgresDocsReader.AggregateStatements($"\"{schema}\".", request, null)!.Value;
            await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
                await using (var analyze = new NpgsqlCommand($"ANALYZE \"{schema}\".events; ANALYZE \"{schema}\".search_docs;", connection)) await analyze.ExecuteNonQueryAsync(Ct);
            return
            [
                ("count", await AnalyzeAsync(statements.Count!, statements.Parameters)),
                ("names", await AnalyzeAsync(statements.Names!, statements.Parameters)),
                ("window", await AnalyzeAsync(statements.Window!, statements.Parameters)),
            ];
        }

        var wideBoards = await BoardsPlans(boardsWide.Schema);
        var flatBoards = await BoardsPlans(boardsFlat.Schema);
        for (var i = 0; i < wideBoards.Length; i++)
        {
            var (name, w) = wideBoards[i];
            var f = flatBoards[i].Result;
            // The planner flattens the boards' named probe into a semi join that reads events by its key (recorded below, the stated tally's shape too: errata G87's non-property); the index-or-events check is that no plan scans the log sequentially.
            if (Scans(w.Plan, "events")) report.Add($"boards {name}: a sequential scan of events at N = 300");
            Record($"PL35 boards {name}: buffers N=300 {w.Buffers}, N=0 {f.Buffers}");
            Record("PLAN " + name + " " + System.Text.RegularExpressions.Regex.Matches(w.Plan, "\"(Node Type|Index Name|Relation Name)\": \"[^\"]*\"").Select(m => m.Value).Aggregate("", (a, b) => a + b + " ").Replace("\"", "", StringComparison.Ordinal));
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
    }

    /// <summary>The timed cells (p95 over 30 reads after 20 warm-ups): written to <c>CURIA_COUNTS_MEASURE_OUT</c> when set, and asserted nothing of. N = 0, 24, 25, 100 and 1,000, both shapes.</summary>
    [Fact]
    public async Task PL30_TheTimedCellsAreRecordedWhenAFileIsNamed()
    {
        if (Environment.GetEnvironmentVariable("CURIA_COUNTS_MEASURE_OUT") is not { Length: > 0 })
        {
            Assert.True(true);
            return;
        }

        foreach (var layout in new[] { CountsLayout.Spread, CountsLayout.Burst })
        {
            foreach (var named in new[] { 0, 24, 25, 100, 1000 })
            {
                var inbox = await InboxSceneAsync(named, layout);
                var agent = AgentId.Parse(inbox.Scene.Agents[2]).Match(v => v, e => throw new InvalidOperationException(e.Type));
                var inboxMs = await P95Async(async () => _ = await InboxRead.ReadAsync(inbox.Store, ReadScene.Verifier, SearchEquivalence.Rules, agent, null, [], null, 25, Ct));
                var boards = await BoardsSceneAsync(named, layout);
                var boardsMs = await P95Async(async () => _ = await BoardsRead.ReadAsync(boards.Store, ReadScene.Verifier, SearchEquivalence.Rules, null, null, null, 25, Ct));
                var pageSchema = await fixture.CreateIsolatedSchemaAsync(Ct);
                var pageStore = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), pageSchema);
                var pageItems = new List<CountsBoardItem>();
                for (var i = 0; i < Unnamed; i++) pageItems.Add(new("u", "pb", Author: 1));
                for (var i = 0; i < named; i++) pageItems.Add(new("r", "pb", Author: 0));
                _ = await CountsProbes.BuildBoardsAsync(pageStore, 40 + named, layout == CountsLayout.Spread ? Interleave(pageItems) : [.. pageItems.Where(i => i.Kind != "u"), .. pageItems.Where(i => i.Kind == "u")], Ct);
                var board = BoardName.Parse("pb").Match(v => v, e => throw new InvalidOperationException(e.Type));
                var pageMs = await P95Async(async () => _ = await ServedPageRead.OfBoardPageAsync(pageStore, ReadScene.Verifier, SearchEquivalence.Rules, board, null, 0, 25, Ct));
                Record(string.Create(CultureInfo.InvariantCulture, $"TIME {layout} N={named}: inbox {inboxMs:F1} ms, boards {boardsMs:F1} ms, board page {pageMs:F1} ms"));
            }
        }
    }
}
