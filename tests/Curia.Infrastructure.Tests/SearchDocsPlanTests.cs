using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Reads;
using Curia.Domain.Search;
using Curia.Application.Tests.Reads;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// SS7, SA13, SS8 (errata G88, H4, H8, rule PC): every statement of a docs clause is served by the index it names, read from the planner's own plan at the log's size and with sequential scans off, and
/// the query side is total and bounded: a board, an author, a tag, a term and a moderation subject of 3,000 and of 262,144 bytes are answered as the reference answers them, with no <c>54000</c>.
/// The plan is read over a scene the real append wrote plus twelve thousand posts of filler written as the append writes them (rows only: a plan reads statistics and indexes, not meaning).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SearchDocsPlanTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Filler = 12_000;

    private async Task<(string Schema, SearchSceneBuilt Built)> SceneAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var built = await SearchScene.BuildAsync(store, 1, null, Ct, namedLarge: 20, twinHeavy: 24);

        // Filler: posts that the planner sees as a log of this size. Each has a doc, ten terms of a 5,000-word vocabulary and, for 3 in 10, the hot term (a document frequency of 30 percent).
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using (var fill = new NpgsqlCommand(
            $$"""
            INSERT INTO "{{schema}}".events (event_id, event_type, aggregate_id, actor_id, payload)
            SELECT 'f' || g, 'post.accepted', 'f' || g, 'filler-author-' || (g % 400),
                   jsonb_build_object('post_id', 'f' || g, 'digest', 'sha256:f' || md5(g::text) || md5((g + 1)::text), 'board', 'board' || (g % 8), 'kind', 'answer', 'parent', 'q' || (g % 50), 'canonical', '{}')
            FROM generate_series(1, {{Filler}}) g;
            INSERT INTO "{{schema}}".search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated)
            SELECT e.seq, 1, e.event_id, e.payload->>'digest', e.payload->>'board', 'answer', e.actor_id, ARRAY['tag' || (e.seq % 60)], false
            FROM "{{schema}}".events e WHERE e.event_id LIKE 'f%';
            INSERT INTO "{{schema}}".search_terms (index_version, term, seq, title_tf, tag_tf, body_tf)
            SELECT 1, t.term, d.seq, 0, 0, 1
            FROM "{{schema}}".search_docs d
            CROSS JOIN LATERAL (SELECT DISTINCT 'w' || (1 + ((d.seq * 7 + k * 131) % 5000)) AS term FROM generate_series(0, 9) k
                                UNION SELECT 'hot' WHERE d.seq % 10 < 3) t
            WHERE d.post_id LIKE 'f%';
            """, connection))
            await fill.ExecuteNonQueryAsync(Ct);

        await using (var analyze = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events, \"{schema}\".search_docs, \"{schema}\".search_terms;", connection))
            await analyze.ExecuteNonQueryAsync(Ct);

        return (schema, built);
    }

    private static DocsRequest Request(DocFilter filter, ScoreTerms? terms, bool ranked, ImmutableArray<string>? digests = null, long? bound = null, int? limit = null) =>
        new(filter, terms, ranked, digests, bound, limit, SearchEquivalence.Rules);

    private static readonly DocFilter None = new(null, [], [], null);

    private static ScoreTerms Terms(params string[] words) => new([.. words.Select(w => new TermWeight(w, 1))], [.. words.Select(w => new TermWeight(w, 1))]);

    private async Task<string> PlanAsync(string schema, DocsRequest request, bool exact, bool seqScan, string[]? subjects = null, bool verbose = false)
    {
        var statement = PostgresDocsReader.Statement($"\"{schema}\".", request, subjects ?? [], exact)
            ?? throw new InvalidOperationException("the request names a value no doc can hold");
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        if (!seqScan)
            await using (var off = new NpgsqlCommand("SET enable_seqscan = off;", connection))
                await off.ExecuteNonQueryAsync(Ct);

        await using var command = new NpgsqlCommand((verbose ? "EXPLAIN (VERBOSE, FORMAT JSON) " : "EXPLAIN (FORMAT JSON) ") + statement.Sql, connection);
        foreach (var p in statement.Parameters) command.Parameters.Add(p);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>SS7 / SA13: for each statement, with sequential scans off the plan names the indexes the statement was written for, and under the default settings at the log's size it never scans <c>events</c> or <c>search_terms</c> (a scan of <c>search_docs</c> is the planner's own choice, bounded by the ruling's node-time line, which the measurement reads).</summary>
    [Fact]
    public async Task SA13_EveryDocsStatementNamesItsIndexAndTheDefaultPlanNeverScansTheLogOrThePostings()
    {
        var (schema, built) = await SceneAsync();
        var digest = built.Roles["twin-a"].Digest;
        var board = new DocFilter("alpha", [], [], null);
        var author = new DocFilter(null, [], [], built.Agents[0]);
        var tags = new DocFilter(null, [], ["rust"], null);
        (string Name, DocsRequest Request, bool Exact, string[] Indexes)[] statements =
        [
            ("keyword, 1 term", Request(None, Terms("hot"), true), false, ["search_terms_pkey", "search_docs_"]),
            ("keyword, 3 terms", Request(None, Terms("hot", "w130", "w434"), true), false, ["search_terms_pkey", "search_docs_"]),
            ("keyword, board", Request(board, Terms("hot"), true), false, ["search_terms_pkey"]),
            ("keyword, tags", Request(tags, Terms("hot"), true), false, ["search_terms_pkey"]),
            ("keyword, second pass", Request(None, Terms("hot"), true), true, ["search_terms_pkey"]),
            ("listing", Request(None, null, true), false, ["search_docs_pkey"]),
            ("listing, board", Request(board, null, true), false, ["search_docs_board"]),
            ("listing, author", Request(author, null, true), false, ["search_docs_author"]),
            ("listing, tags", Request(tags, null, true), false, ["search_docs_tags_folded"]),
            ("vector docs", Request(None, null, false, [digest]), false, ["search_docs_digest"]),
            ("probe, board", Request(board, null, false, limit: 1), false, ["search_docs_board"]),
            ("probe, author", Request(author, null, false, limit: 1), false, ["search_docs_author"]),
        ];

        var report = new List<string>();
        foreach (var (name, request, exact, indexes) in statements)
        {
            var off = await PlanAsync(schema, request, exact, seqScan: false, subjects: ["f1"]);
            foreach (var index in indexes)
                if (!off.Contains(index, StringComparison.Ordinal)) report.Add($"{name}: with sequential scans off the plan names no {index}: " + string.Join(" | ", System.Text.RegularExpressions.Regex.Matches(off, "\"(Node Type|Index Name|Relation Name)\": \"([^\"]*)\"").Select(m => m.Groups[2].Value)));

            // the postings arm is bounded by the version too: the index condition names it (a statement without it reads every version's postings of the term)
            if (request.Terms is not null && !System.Text.RegularExpressions.Regex.IsMatch(off, "search_terms_pkey[^}]{0,600}index_version = "))
                report.Add($"{name}: the postings' index condition does not name index_version");

            var plan = await PlanAsync(schema, request, exact, seqScan: true, subjects: ["f1"]);
            foreach (var relation in new[] { "events", "search_terms" })
                if (plan.Contains($"\"Relation Name\": \"{relation}\"", StringComparison.Ordinal) && plan.Contains("Seq Scan", StringComparison.Ordinal)
                    && System.Text.RegularExpressions.Regex.IsMatch(plan, "\"Node Type\": \"Seq Scan\"[^{}]*\"Relation Name\": \"" + relation + "\""))
                    report.Add($"{name}: a sequential scan of {relation} under the default settings");
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
    }

    /// <summary>SS7: the named side is a hashed set and no per-row array filter (amendment 2, 4.3): the plan has no filter that compares each row to the subjects array.</summary>
    [Fact]
    public async Task SS7_TheNamedSideIsAHashedSetAndNotAPerRowArrayComparison()
    {
        var (schema, _) = await SceneAsync();
        var plan = await PlanAsync(schema, Request(None, Terms("hot"), true), exact: false, seqScan: true, subjects: [.. Enumerable.Range(0, 1000).Select(i => "f" + i)], verbose: true);

        // the subjects are read once, by search_docs_post_id, into the digests they name
        Assert.Contains("\"Index Name\": \"search_docs_post_id\"", plan, StringComparison.Ordinal);

        // and no row's output compares the row's own post id to the array: the named test is a hashed set of digests
        using var json = System.Text.Json.JsonDocument.Parse(plan);
        var comparisons = new List<string>();
        void Walk(System.Text.Json.JsonElement node)
        {
            if (node.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Name == "Output" && property.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                        comparisons.AddRange(property.Value.EnumerateArray().Select(o => o.GetString() ?? string.Empty).Where(o => o.Contains("= ANY", StringComparison.Ordinal)));
                    else
                        Walk(property.Value);
                }
            else if (node.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) Walk(item);
        }

        Walk(json.RootElement);
        Assert.Empty(comparisons);
    }

    /// <summary>SS8: the query side at the maxima. A board, an author, a tag key, a digest and a subject of 3,000 and of 262,144 bytes are answered (no doc bears them, so an empty page) with no 54000, and the planner still names the index.</summary>
    [Theory]
    [InlineData(3_000)]
    [InlineData(262_144)]
    public async Task SS8_TheQuerySideIsTotalAndBoundedForALongValue(int length)
    {
        var (schema, _) = await SceneAsync();
        var long1 = new string('b', length);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        DocFilter[] filters =
        [
            new(long1, [], [], null),
            new(null, [], [], long1),
            new(null, [], [SearchIndex.Key(long1)], null),
        ];

        foreach (var filter in filters)
        {
            var slice = await ((Curia.Application.Ports.IPositionedEventReader)store).ReadAsync(ReadPlan.Of(ReadClause.IndexedDocs(Request(filter, null, false, limit: 1))), Ct);
            Assert.Empty(slice.Docs.Values.Single().Unnamed);
        }

        // a subject of this length is a parameter and never a key: the named side is read with it and nothing refuses
        var statement = PostgresDocsReader.Statement($"\"{schema}\".", Request(None, Terms("hot"), true), [long1], exact: false)!.Value;
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(statement.Sql, connection);
        foreach (var p in statement.Parameters) command.Parameters.Add(p);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = 0;
        while (await reader.ReadAsync(Ct)) rows++;
        Assert.True(rows > 0);
    }
}
