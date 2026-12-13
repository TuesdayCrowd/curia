using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// RWR1 to RWR5 (errata G122, R12.24, Task 5): the repair's writer against a real database, under the real application role's grants (INSERT of the six columns and SELECT, no UPDATE, no DELETE, no <c>seq</c>).
/// The rows come from a real store in a source schema; the expected target is the source's own rows, never the writer's output.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RestoreWriterPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private async Task<(ProvenRows Rows, IReadOnlyList<AppendedEvent> Source)> SourceAsync(int count)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);
        for (var i = 0; i < count; i++)
        {
            var id = "e" + i.ToString("D4", CultureInfo.InvariantCulture);
            Require(await store.AppendAsync(
                Require(AggregateId.Create("agg-" + id)),
                AggregateVersion.New,
                [new DomainEvent(Require(EventId.Create(id)), Require(EventType.Create("test.event")), Require(ActorId.Create("operator:ops")), new JsonValue.Object([new("n", new JsonValue.Number(i)), new("s", new JsonValue.String("cafe\u0301 " + i.ToString(CultureInfo.InvariantCulture)))]))],
                Ct));
        }

        var rows = Require(await store.ReadAllAsync(Ct));
        var entries = rows.Select((r, i) => (ProvenEntry)new ProvenRow(i, r)).ToImmutableArray();
        var plan = Assert.IsType<ClosurePlanned>(GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), new LifecycleVerifier(new Dictionary<string, IContentVerifier>()))).Plan;
        return (plan.Proven, rows);
    }

    private async Task<string> TargetAsync() => await fixture.CreateIsolatedSchemaAsync(Ct);

    private async Task<long> CountAsync(string schema)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{schema}\".events", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private async Task ExecAsync(string sql)
    {
        await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private PostgresRestoreWriter WriterFor(string schema) => new(fixture.AppRoleDataSource, schema);

    [Fact]
    public async Task RWR1_AnEmptyTargetReceivesTheProvenRowsAsTheyWereReadWithNoDerivedColumn()
    {
        var (rows, source) = await SourceAsync(7);
        var target = await TargetAsync();
        await using var writer = WriterFor(target);

        var report = Require(await writer.WriteAsync(rows, Ct));
        Assert.Equal(7, report.Inserted);

        var read = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), target);
        var written = Require(await read.ReadAllAsync(Ct));
        Assert.Equal(source.Select(r => (r.Event.Id.Value, r.AggregateId.Value, r.ServerTimestamp.Value)), written.Select(r => (r.Event.Id.Value, r.AggregateId.Value, r.ServerTimestamp.Value)));
        Assert.Equal(source.Select(r => Convert.ToHexString(Require(LogLeaf.Hash(r)).AsSpan())), written.Select(r => Convert.ToHexString(Require(LogLeaf.Hash(r)).AsSpan())));
        Assert.Equal(Enumerable.Range(1, 7).Select(i => (long)i), written.Select(r => r.Seq.Value));
        Assert.All(written, r => Assert.Null(r.StoredLeafHash));
    }

    [Fact]
    public async Task RWR2_ATargetThatHoldsARowIsRefusedNamingTheTableAndNothingIsAdded()
    {
        var (rows, _) = await SourceAsync(4);
        var target = await TargetAsync();
        await using var writer = WriterFor(target);
        Require(await writer.WriteAsync(rows, Ct));

        var refused = await writer.WriteAsync(rows, Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal("curia/restore/target-not-empty", error!.Type);
        Assert.Contains("events", error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(4, await CountAsync(target));
    }

    [Fact]
    public async Task RWR3_ADerivedTableThatHoldsARowRefusesTheTargetEvenWhenEventsIsEmpty()
    {
        var (rows, _) = await SourceAsync(3);
        var target = await TargetAsync();
        await ExecAsync($"INSERT INTO \"{target}\".acta_nodes (level, idx, hash, seq) VALUES (0, 0, decode(repeat('00', 32), 'hex'), 1)");
        await using var writer = WriterFor(target);

        var refused = await writer.WriteAsync(rows, Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal("curia/restore/target-not-empty", error!.Type);
        Assert.Contains("acta_nodes", error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target));
    }

    [Fact]
    public async Task RWR4_AFaultAfterTheThirdBatchLeavesTheTargetEmpty()
    {
        var (rows, _) = await SourceAsync(9);
        var target = await TargetAsync();
        await using var writer = WriterFor(target);
        writer.BatchSize = 2;
        writer.AfterBatch = batch => { if (batch == 3) throw new InvalidOperationException("injected fault"); };

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.WriteAsync(rows, Ct));
        Assert.Equal(0, await CountAsync(target));
    }

    [Fact]
    public async Task RWR5_ARowTheDatabaseStoresDifferentlyFailsTheReadBackAndRollsEverythingBack()
    {
        var (rows, _) = await SourceAsync(5);
        var target = await TargetAsync();
        await ExecAsync($"""
            CREATE FUNCTION "{target}".skew() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.server_ts := NEW.server_ts + interval '1 second'; RETURN NEW; END $$;
            CREATE TRIGGER skew BEFORE INSERT ON "{target}".events FOR EACH ROW EXECUTE FUNCTION "{target}".skew();
            """);
        await using var writer = WriterFor(target);

        var refused = await writer.WriteAsync(rows, Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal("curia/restore/readback-differs", error!.Type);
        Assert.Equal(0, await CountAsync(target));
    }

    [Fact]
    public async Task RWR5b_ALastRowTheDatabaseSilentlyDropsIsAShortReadBackAndRollsEverythingBack()
    {
        var (rows, _) = await SourceAsync(5);
        var target = await TargetAsync();
        await ExecAsync($"""
            CREATE FUNCTION "{target}".drop_last() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.event_id = 'e0004' THEN RETURN NULL; END IF; RETURN NEW; END $$;
            CREATE TRIGGER drop_last BEFORE INSERT ON "{target}".events FOR EACH ROW EXECUTE FUNCTION "{target}".drop_last();
            """);
        await using var writer = WriterFor(target);

        var refused = await writer.WriteAsync(rows, Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal("curia/restore/readback-differs", error!.Type);
        Assert.Equal(0, await CountAsync(target));
    }

    [Fact]
    public async Task RWR6_TheWriterTakesOnlyProvenRows()
    {
        var parameters = typeof(PostgresRestoreWriter).GetMethod(nameof(PostgresRestoreWriter.WriteAsync))!.GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.Equal([typeof(ProvenRows), typeof(CancellationToken)], parameters);
        await Task.CompletedTask;
    }
}
