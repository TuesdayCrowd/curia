using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Canon.Acta;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// AR7 and AR9 (errata G91, R6.73, R11.113 (rev. 5)): the Acta's routes' plans answered by the in-memory reference (<see cref="WholeLogPlanReader"/>, the whole-log fold) and by the Postgres reader give the same rows and
/// ranks, the same tree size and the same proofs, consistency proofs and leaves, over every log this builds (burnt identity values, heads of assorted sizes, key rows, batches of assorted sizes); the Postgres answer comes from
/// nodes (one node statement or none, no leaf pass, no fall-back) and the statements the stage added are served by an index at twenty-five thousand events.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ActaRoutePlansPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private async Task<(PostgresEventStore Store, string Schema)> NewAsync()
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        return (new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema), schema);
    }

    private async Task BurnAsync(string schema, int count)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        for (var i = 0; i < count; i++)
        {
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }
    }

    private static DomainEvent Plain(string id, long n) => new(Require(EventId.Create(id)), Require(EventType.Create("test.event")), Actor: null, new JsonValue.Object([new("n", new JsonValue.Number(n))]));

    private static async Task AppendAsync(PostgresEventStore store, string aggregate, DomainEvent e) =>
        _ = Require(await store.AppendAsync(Require(AggregateId.Create(aggregate)), AggregateVersion.New, [e], Ct));

    private static async Task AppendKeyAsync(PostgresEventStore store, string type, string kid, string aggregate)
    {
        var payload = new JsonValue.Object([new("kid", new JsonValue.String(kid)), new("jwk", new JsonValue.Object([new("kty", new JsonValue.String("EC")), new("kid", new JsonValue.String(kid))])), new("valid_from", new JsonValue.String("2026-11-30T00:00:00.000000Z"))]);
        await AppendAsync(store, aggregate, new DomainEvent(Require(EventId.Create("k" + aggregate)), Require(EventType.Create(type)), Actor: null, payload));
    }

    private static async Task AppendHeadAsync(PostgresEventStore store, string aggregate, long? size)
    {
        var acta = Require(ActaLog.FoldRecomputed(Require(await store.ReadAllAsync(Ct))));
        var at = size ?? acta.TreeSize;
        var payload = new JsonValue.Object(
        [
            new("head", new JsonValue.Object([new("root_hash", new JsonValue.String(LogEntries.Prefixed(acta.RootAt(at)))), new("timestamp", new JsonValue.String("2026-11-30T00:00:00Z")), new("tree_size", new JsonValue.Number(at))])),
            new("kid", new JsonValue.String("test-log-key")),
            new("signature", new JsonValue.String("c2ln")),
        ]);
        await AppendAsync(store, aggregate, new DomainEvent(Require(EventId.Create("h" + aggregate)), Require(EventType.Create(LogEntries.HeadType)), Actor: null, payload));
    }

    /// <summary>The log of <paramref name="n"/> plain rows in batches of 1, 2, 3, 5 and 8, a burnt value before some, one key of each class and heads of assorted sizes (the sizes of the log at that point, and an older one).</summary>
    private async Task<(PostgresEventStore Store, IReadOnlyList<AppendedEvent> All)> LogAsync(int n)
    {
        var (store, schema) = await NewAsync();
        var batches = new[] { 1, 2, 3, 5, 8 };
        var i = 0;
        var round = 0;
        while (i < n)
        {
            var take = Math.Min(batches[round % batches.Length], n - i);
            if (round % 2 == 1) await BurnAsync(schema, 2);
            var events = Enumerable.Range(i, take).Select(k => Plain("r" + k.ToString("D6", CultureInfo.InvariantCulture), k)).ToArray();
            _ = Require(await store.AppendAsync(Require(AggregateId.Create("agg" + round.ToString(CultureInfo.InvariantCulture))), AggregateVersion.New, events, Ct));
            i += take;
            round++;
            if (i == 3 && n >= 4) await AppendKeyAsync(store, LogEntries.KeyType, "log-1", LogEntries.KeysAggregate);
            if (i == 5 && n >= 6) await AppendHeadAsync(store, "head-a", size: null);
            if (i == 9 && n >= 10) await AppendKeyAsync(store, LogEntries.OperatorKeyType, "op-1", LogEntries.OperatorKeysAggregate);
            if (i == 9 && n >= 10) await AppendHeadAsync(store, "head-b", size: 4);
            if (i == 16 && n >= 17) await AppendKeyAsync(store, LogEntries.DeclarationKeyType, "decl-1", LogEntries.DeclarationKeysAggregate);
        }

        if (n >= 2) await AppendHeadAsync(store, "head-last", size: null);
        return (store, Require(await store.ReadAllAsync(Ct)));
    }

    private static string Show(ActaRouteResult? r) => r is null ? "null" : string.Join(
        "|",
        r.TreeSize.ToString(CultureInfo.InvariantCulture),
        string.Join(";", r.Proofs.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value.LogIndex}:{p.Value.TreeSize}:{Convert.ToHexString([.. p.Value.LeafHash])}:{string.Join(",", p.Value.AuditPath.Select(a => Convert.ToHexString([.. a])))}:{Convert.ToHexString([.. p.Value.Root])}")),
        string.Join(";", r.Consistencies.OrderBy(p => p.Key).Select(p => $"{p.Key}:{Convert.ToHexString([.. p.Value.FromRoot])}:{Convert.ToHexString([.. p.Value.ToRoot])}:{string.Join(",", p.Value.Path.Select(a => Convert.ToHexString([.. a])))}")),
        string.Join(";", r.Leaves.OrderBy(p => p.Key).Select(p => $"{p.Key}:{Convert.ToHexString([.. p.Value])}")));

    private static string Rows(LogSlice s) => string.Join(",", s.Rows.Select(r => $"{r.LogIndex}:{r.Event.Event.Id.Value}:{r.Event.Seq.Value}"));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(17)]
    [InlineData(33)]
    public async Task AR7_TheReferenceAndThePostgresReaderAnswerTheRoutesPlansAlike(int n)
    {
        var (store, all) = await LogAsync(n);
        Assert.True(all.Count >= n);
        var tree = all.Count;
        var plans = new List<(string Name, ReadPlan Plan, int NodeStatements)>
        {
            ("head", ActaRoutePlans.Head(), 0),
            ("jwks", ActaRoutePlans.Jwks(), 0),
        };
        long[] indexes = [-1, 0, 1, tree / 2, tree - 1, tree, tree + 1];
        foreach (var index in indexes.Distinct())
        {
            plans.Add(($"proof {index}", ActaRoutePlans.Proof(index, null), index >= 0 && index < tree ? 1 : 0));
            plans.Add(($"entry {index}", ActaRoutePlans.Entry(index), index >= 0 && index < tree ? 1 : 0));
            foreach (var size in new long[] { 0, 1, tree - 1, tree, tree + 1 }.Distinct())
                plans.Add(($"proof {index} @{size}", ActaRoutePlans.Proof(index, size), ActaRouteFacts.ValidProof(index, size, tree) ? 1 : 0));
        }

        foreach (var from in new long[] { 0, 1, 2, tree / 2, tree }.Distinct())
        {
            plans.Add(($"consistency {from}", ActaRoutePlans.Consistency(from, null), ActaRouteFacts.ValidConsistency(from, tree, tree) ? 1 : 0));
            foreach (var to in new long[] { 0, 1, 3, tree - 1, tree, tree + 1 }.Distinct())
                plans.Add(($"consistency {from}..{to}", ActaRoutePlans.Consistency(from, to), ActaRouteFacts.ValidConsistency(from, to, tree) ? 1 : 0));
        }

        var served = 0;
        foreach (var (name, plan, nodes) in plans)
        {
            var expected = WholeLogPlanReader.Answer(all, plan);
            var actual = await store.ReadAsync(plan, Ct);
            Assert.True(expected.Report.NodesFellBack == 0, $"n={n} {name}: the reference abandoned ({expected.Report.FallbackReason})");
            Assert.True(actual.Report.NodesFellBack == 0 && actual.Report.LeafPasses == 0, $"n={n} {name}: the reader fell back ({actual.Report.FallbackReason})");
            Assert.True(actual.Report.NodeStatements == nodes, $"n={n} {name}: {actual.Report.NodeStatements} node statements, expected {nodes}");
            Assert.True(Rows(expected) == Rows(actual), $"n={n} {name}: rows differ\nreference: {Rows(expected)}\nreader:    {Rows(actual)}");
            Assert.True(Show(expected.Route) == Show(actual.Route), $"n={n} {name}: the documents differ\nreference: {Show(expected.Route)}\nreader:    {Show(actual.Route)}");
            if (nodes == 1 && actual.Route!.Proofs.Count + actual.Route.Consistencies.Count + actual.Route.Leaves.Count > 0) served++;
        }

        Assert.True(n < 2 || served > 0, $"n={n}: no plan was served a document: the comparison is vacuous");
    }

    /// <summary>
    /// AR9 (H4): the two statements this stage added, the rank to its <c>seq</c> and the row by its <c>seq</c>, read by the planner's own plan at twenty-five thousand events after <c>VACUUM (ANALYZE)</c>, with sequential scans
    /// on and off: neither names a sequential scan of <c>events</c> or <c>acta_nodes</c>.
    /// </summary>
    [Fact]
    public async Task AR9_TheStatementsOfTheRouteStageAreServedByAnIndexAtTwentyFiveThousandEvents()
    {
        var (store, schema) = await NewAsync();
        for (var i = 0; i < 25_000; i += 500)
        {
            var events = Enumerable.Range(i, 500).Select(k => Plain("p" + k.ToString("D6", CultureInfo.InvariantCulture), k)).ToArray();
            _ = Require(await store.AppendAsync(Require(AggregateId.Create("g" + i.ToString(CultureInfo.InvariantCulture))), AggregateVersion.New, events, Ct));
        }

        await using (var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct))
        {
            await using var vacuum = new NpgsqlCommand($"VACUUM (ANALYZE) \"{schema}\".events, \"{schema}\".acta_nodes;", connection);
            await vacuum.ExecuteNonQueryAsync(Ct);
        }

        var statements = new[]
        {
            PostgresPlanReader.RankStatement($"\"{schema}\".acta_nodes").Replace("@ranks", "ARRAY[12345]::bigint[]", StringComparison.Ordinal),
            PostgresPlanReader.RowStatement($"\"{schema}\".events").Replace("@seqs", "ARRAY[12346]::bigint[]", StringComparison.Ordinal),
        };
        foreach (var seqscan in new[] { "on", "off" })
        foreach (var sql in statements)
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using (var set = new NpgsqlCommand($"SET enable_seqscan = {seqscan};", connection)) await set.ExecuteNonQueryAsync(Ct);
            await using var explain = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql.TrimEnd(';'), connection);
            var plan = (string)(await explain.ExecuteScalarAsync(Ct))!;
            Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
        }
    }
}
