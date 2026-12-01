using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Reads;
using Curia.Application.Tests.Reads;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// PL22 to PL28 over the database (errata G94, amendment 3): the three readers that decided every moderation record of the log decide only the named docs a request is about. The page of each equals the whole-log page for a scene whose
/// candidates are withheld, restored, unhonoured and twinned (PL23 to PL27), the signatures and rows of a request are the same at 0, 100 and 400 records on posts no request names (PL22, the tuple probe, with a withheld candidate
/// present), and every statement that asks the log which posts a record names names <c>events_moderation_subject</c> and reads nearly the same number of buffers at 400 records as at none (PL28).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class VolumeReadsPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(PostgresEventStore Store, VolumeScene Scene, string Schema)> NewAsync(int seed)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        return (store, await VolumeProbes.BuildAsync(store, seed, Ct), schema);
    }

    /// <summary>PL23 to PL27 over the database: the three readers equal the whole-log oracle at the page.</summary>
    [Fact]
    public async Task PL23_PL27_TheThreeReadersOverPostgresEqualTheWholeLogOracleAtThePage()
    {
        var (store, scene, _) = await NewAsync(11);
        var differences = await VolumeProbes.DifferencesAsync(store, store, scene, 11, Ct);
        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    /// <summary>PL24 over the database: the exact second statement's named side is cut at the 200th distinct digest, so the served named posts between the cuts are on the page the oracle gives.</summary>
    [Fact]
    public async Task PL24_TheTwinStormPageOverPostgresEqualsTheWholeLogPage()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        var scene = await VolumeScene.CreateAsync(store, 15, Ct);
        var specs = await VolumeProbes.BuildStormAsync(scene);
        var differences = await SearchEquivalence.DifferencesAsync(store, store, specs, Ct, "storm ");
        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
        var search = SearchEquivalence.SearcherOf(specs[0]);
        var prepared = (await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(specs[0], null), Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var read = await SearchRead.ReadAsync(store, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, Ct);
        var docs = Assert.Single(read.Slice.Docs.Values);
        Assert.True(docs.SecondPass && docs.Named.Length == 4, $"second pass {docs.SecondPass}, named {docs.Named.Length}");
    }

    /// <summary>PL25 and PL26 over the database.</summary>
    [Fact]
    public async Task PL25_PL26_TheBoardStreamsAndTheExistenceProbeOverPostgresAreGuarded()
    {
        var (store, scene, _) = await NewAsync(14);
        var found = await VolumeProbes.GuardsAsync(store, scene, Ct);
        Assert.True(found.Count == 0, string.Join("; ", found));
    }

    /// <summary>PL28 (the key): the named predicate asks the log by the stream's own key, the aggregate id, and never by a member of the record's payload; the partial index's literal is in the text.</summary>
    [Fact]
    public void PL28_TheNamedPredicateKeysTheRecordByItsStreamAndNamesTheType()
    {
        var text = PostgresDocsReader.Named("d", "e", "x.digest", planBounded: true);
        Assert.Contains("m.aggregate_id = t.post_id", text, StringComparison.Ordinal);
        Assert.Contains("m.event_type = 'moderation.applied'", text, StringComparison.Ordinal);
        Assert.DoesNotContain("payload", text, StringComparison.Ordinal);
        Assert.Contains("m.seq <= @pbound", text, StringComparison.Ordinal);
    }

    /// <summary>PL22, the tuple probe: a request's signatures and rows are the same at 0, 100 and 400 records on posts no request names, with a withheld candidate present.</summary>
    [Fact]
    public async Task PL22_TheSignaturesAndRowsOfARequestAreFlatInTheRecordsNoRequestNames()
    {
        var (store, scene, _) = await NewAsync(12);
        var parent = scene.Made.First(m => m.Kind == "question").Id;
        var zero = await VolumeProbes.CostsAsync(store, store, scene, Ct);
        Assert.True(zero.Search.Signatures > 0 && zero.Inbox.Signatures > 0 && zero.DuplicateBoard.Signatures > 0, "a probe whose moderated posts are never candidates is vacuous: " + zero);

        await scene.AddUnrelatedRecordsAsync(100, parent);
        var hundred = await VolumeProbes.CostsAsync(store, store, scene, Ct);
        Assert.True(VolumeProbes.FirstDifference(zero, hundred) is null, "moved at 100 records: " + VolumeProbes.FirstDifference(zero, hundred));

        await scene.AddUnrelatedRecordsAsync(300, parent);
        var four = await VolumeProbes.CostsAsync(store, store, scene, Ct);
        Assert.True(VolumeProbes.FirstDifference(zero, four) is null, "moved at 400 records: " + VolumeProbes.FirstDifference(zero, four));
    }

    private async Task<(string Plan, long Buffers)> AnalyzeAsync(string sql, IEnumerable<NpgsqlParameter> parameters, bool seqScan)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        if (!seqScan)
            await using (var off = new NpgsqlCommand("SET enable_seqscan = off;", connection))
                await off.ExecuteNonQueryAsync(Ct);

        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + sql.TrimEnd(';'), connection);
        foreach (var p in parameters) command.Parameters.Add(new NpgsqlParameter(p.ParameterName, p.NpgsqlDbType) { Value = p.Value });
        var plan = (string)(await command.ExecuteScalarAsync(Ct))!;
        using var json = System.Text.Json.JsonDocument.Parse(plan);
        var root = json.RootElement[0].GetProperty("Plan");
        var buffers = (root.TryGetProperty("Shared Hit Blocks", out var hit) ? hit.GetInt64() : 0) + (root.TryGetProperty("Shared Read Blocks", out var read) ? read.GetInt64() : 0);
        return (plan, buffers);
    }

    /// <summary>
    /// PL28: the statements that ask the log which posts a record names are planned with the index, and read about as many buffers at 400 records as at none. The board probe (SB4), the board's streams (SB5, the guard failing) and the
    /// vector, keyword and probe docs statements; the keyword statement may read one pass of the subject index (the planner's hashed fallback), so its line is looser.
    /// </summary>
    [Fact]
    public async Task PL28_TheStatementsAskTheLogByItsIndexAndReadNoMoreBuffersAtFourHundredRecords()
    {
        var (store, scene, schema) = await NewAsync(13);
        var parent = scene.Made.First(m => m.Kind == "question").Id;
        var table = $"\"{schema}\".events";
        var prefix = $"\"{schema}\".";

        (string Name, string Sql, List<NpgsqlParameter> Parameters, long Slack)[] Statements()
        {
            var rules = SearchEquivalence.Rules;
            DocsRequest Request(DocFilter filter, ScoreTerms? terms, bool ranked, System.Collections.Immutable.ImmutableArray<string>? digests = null, int? limit = null) => new(filter, terms, ranked, digests, null, limit, rules);
            var none = new DocFilter(null, [], [], null);
            var zebra = new ScoreTerms([new TermWeight("zebra", 1)], [new TermWeight("zebra", 1)]);
            var list = new List<(string, string, List<NpgsqlParameter>, long)>();
            foreach (var (name, request, slack) in new (string, DocsRequest, long)[]
            {
                ("keyword", Request(none, zebra, true), 2000),
                ("vector docs", Request(none, null, false, [scene.Made[0].Digest]), 50),
                ("probe, author", Request(new DocFilter(null, [], [], scene.Agents[0]), null, false, null, 1), 50),
            })
            {
                var statement = PostgresDocsReader.Statement(prefix, request, null, exact: false)!.Value;
                list.Add((name, statement.Sql, statement.Parameters, slack));
            }

            foreach (var (name, clause) in new (string, ReadClause)[] { ("board probe", ReadClause.BoardDiscussionOutside("wb", 1)), ("board streams", ReadClause.BoardDiscussionStreams("vb")) })
            {
                var (sql, parameter) = PostgresPlanReader.Statement(clause, table, "seq");
                list.Add((name, sql, parameter is null ? [] : [parameter], 50));
            }

            return [.. list];
        }

        var report = new List<string>();
        var baseline = new Dictionary<string, long>();
        foreach (var (name, sql, parameters, _) in Statements())
        {
            var (plan, buffers) = await AnalyzeAsync(sql, parameters, seqScan: false);
            baseline[name] = buffers;
            if (!plan.Contains("events_moderation_subject", StringComparison.Ordinal) && name is not "board streams") report.Add($"{name}: the plan names no events_moderation_subject");
        }

        await scene.AddUnrelatedRecordsAsync(400, parent);
        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        await using (var analyze = new NpgsqlCommand($"ANALYZE \"{schema}\".events; ANALYZE \"{schema}\".search_docs;", connection))
            await analyze.ExecuteNonQueryAsync(Ct);

        foreach (var (name, sql, parameters, slack) in Statements())
        {
            var (_, buffers) = await AnalyzeAsync(sql, parameters, seqScan: false);
            if (buffers > baseline[name] + slack) report.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: {buffers} buffers at 400 records against {baseline[name]} at none (slack {slack})"));
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
    }
}
