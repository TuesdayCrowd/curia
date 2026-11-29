using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Acta;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>What <see cref="PostgresActaNodeBackfill"/> did: nodes it inserted, nodes it found already held and equal, the first node it found that differs (it stops there) and how many nodes the log's tree still lacks.</summary>
public sealed record NodeBackfillReport(long Inserted, long AlreadyHeld, (int Level, long Index)? FirstDiffering, long Absent);

/// <summary>Errata G89: reads <c>acta_nodes</c> whole, for the audit, <c>lifecycle-audit</c>, <c>sign-head</c> and readiness. Select only.</summary>
public sealed class PostgresActaNodeStore(NpgsqlDataSource dataSource, string schema = "public") : IActaNodeStore
{
    private readonly string _table = SqlIdentifier.Quote(schema) + ".acta_nodes";

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name, built once from a quoted identifier.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    public async Task<Result<IReadOnlyList<StoredNodeRow>>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var rows = new List<StoredNodeRow>();
            await using var command = dataSource.CreateCommand($"SELECT level, idx, hash, seq FROM {_table};");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                long? seq = await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt64(3);
                rows.Add(new StoredNodeRow(reader.GetInt16(0), reader.GetInt64(1), [.. await reader.GetFieldValueAsync<byte[]>(2, cancellationToken).ConfigureAwait(false)], seq));
            }

            return Result<IReadOnlyList<StoredNodeRow>>.Ok(rows);
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            // R11.71: a fault of the store is thrown and never returned as an empty table; the operator and the start check word it as they word the log's.
            throw PostgresStoreFaults.Unreadable(e);
        }
    }
}

/// <summary>
/// R11.121, db/0010: fills <c>acta_nodes</c> where it lacks nodes, from leaves hashed from the rows (never the stored column), with the operator's ordinary role (INSERT and SELECT: no owner is needed). It derives the whole expected
/// set by <see cref="MerkleNodes.All"/>, stops at the first stored node that differs from it and reports that node (<b>it overwrites nothing</b>: <c>ON CONFLICT DO NOTHING</c> on a table the role cannot update), and
/// inserts the absent nodes in index order in batches, each its own transaction under the log's advisory lock, so it is safe beside a Forum that is appending. Idempotent; run it again until it reports 0 absent.
/// </summary>
public sealed class PostgresActaNodeBackfill : IAsyncDisposable
{
    private const int BatchSize = 1000;

    private readonly NpgsqlDataSource _dataSource;
    private readonly string _schema;
    private readonly string _events;
    private readonly string _nodes;
    private readonly bool _ownsDataSource;

    public PostgresActaNodeBackfill(NpgsqlDataSource dataSource, string schema = "public")
        : this(dataSource, schema, ownsDataSource: false)
    {
    }

    private PostgresActaNodeBackfill(NpgsqlDataSource dataSource, string schema, bool ownsDataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _dataSource = dataSource;
        _schema = schema;
        _events = SqlIdentifier.Quote(schema) + ".events";
        _nodes = SqlIdentifier.Quote(schema) + ".acta_nodes";
        _ownsDataSource = ownsDataSource;
    }

    /// <summary>A backfill over its own connection pool, for a composition root that holds no Npgsql type (CS-7). Dispose it.</summary>
    public static PostgresActaNodeBackfill ForConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new PostgresActaNodeBackfill(NpgsqlDataSource.Create(connectionString), "public", ownsDataSource: true);
    }

    public ValueTask DisposeAsync() => _ownsDataSource ? _dataSource.DisposeAsync() : ValueTask.CompletedTask;

    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is table names built once from quoted identifiers; every value is a bound parameter.")]
    public async Task<Result<NodeBackfillReport>> RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var log = await ReadLogAsync(cancellationToken).ConfigureAwait(false);
            if (!(await new PostgresActaNodeStore(_dataSource, _schema).ReadAllAsync(cancellationToken).ConfigureAwait(false)).TryGetValue(out var stored, out var nodesError))
                return Result<NodeBackfillReport>.Fail(nodesError!);

            var leaves = ImmutableArray.CreateBuilder<ImmutableArray<byte>>(log.Count);
            for (var i = 0; i < log.Count; i++)
            {
                // From the row, never the stored column: a planted stored leaf must not reach a node.
                if (!LogLeaf.Hash(log[i]).TryGetValue(out var hashed, out var error))
                    return Result<NodeBackfillReport>.Fail(ActaErrors.LeafUncomputable(i, error!));
                leaves.Add(hashed);
            }

            var expected = MerkleNodes.All(leaves.MoveToImmutable());
            var held = stored!.ToDictionary(r => (r.Level, r.Index), r => r);
            var absent = new List<PerfectNode>();
            long alreadyHeld = 0;
            foreach (var node in expected)
            {
                if (!held.TryGetValue((node.Level, node.Index), out var row)) { absent.Add(node); continue; }
                var seqOk = node.Level == 0 ? row.Seq == log[(int)node.Index].Seq.Value : row.Seq is null;
                if (!row.Hash.AsSpan().SequenceEqual(node.Hash.AsSpan()) || !seqOk)
                    return Result<NodeBackfillReport>.Ok(new NodeBackfillReport(0, alreadyHeld, (node.Level, node.Index), absent.Count));
                alreadyHeld++;
            }

            // In leaf order: a node follows the leaf that completed it, so a partly written run is always a prefix of the log's tree.
            absent.Sort(static (a, b) => (a.Index << a.Level, a.Level).CompareTo((b.Index << b.Level, b.Level)));
            long inserted = 0;
            for (var at = 0; at < absent.Count; at += BatchSize)
            {
                var batch = absent.Skip(at).Take(BatchSize).ToArray();
                await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@lockkey, 0));", connection, transaction))
                {
                    lockCommand.Parameters.Add(new NpgsqlParameter("lockkey", NpgsqlDbType.Text) { Value = PostgresEventStore.SerializationLockKey(_schema) });
                    await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using var insert = new NpgsqlCommand(
                    $"INSERT INTO {_nodes} (level, idx, hash, seq) SELECT n.level, n.idx, n.hash, n.seq FROM unnest(@levels, @indices, @hashes, @seqs) AS n(level, idx, hash, seq) ON CONFLICT (level, idx) DO NOTHING;", connection, transaction);
                insert.Parameters.Add(new NpgsqlParameter("levels", NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = batch.Select(n => (short)n.Level).ToArray() });
                insert.Parameters.Add(new NpgsqlParameter("indices", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = batch.Select(n => n.Index).ToArray() });
                insert.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = batch.Select(n => (byte[])[.. n.Hash]).ToArray() });
                insert.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = batch.Select(n => n.Level == 0 ? (long?)log[(int)n.Index].Seq.Value : null).ToArray() });
                inserted += await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            // What the tree still lacks now: the log may have grown while this ran (an append that found the table not covering the log wrote no node).
            long logNow, nodesNow;
            await using (var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                await using (var count = new NpgsqlCommand($"SELECT count(*) FROM {_events} WHERE seq > 0;", connection))
                    logNow = (long)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
                await using (var count = new NpgsqlCommand($"SELECT count(*) FROM {_nodes};", connection))
                    nodesNow = (long)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }

            return Result<NodeBackfillReport>.Ok(new NodeBackfillReport(inserted, alreadyHeld, null, Math.Max(0, MerkleNodes.Count(logNow) - nodesNow)));
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            throw PostgresStoreFaults.Unreadable(e);
        }
    }

    /// <summary>The rows of the log in <c>seq</c> order, read in batches over the primary key (the backfill is an operator's verb and holds the whole log in memory by design, as the audit does).</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is table names built once from quoted identifiers; every value is a bound parameter.")]
    private async Task<List<AppendedEvent>> ReadLogAsync(CancellationToken cancellationToken)
    {
        var log = new List<AppendedEvent>();
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        long after = 0;
        while (true)
        {
            var before = log.Count;
            await using var command = new NpgsqlCommand($"SELECT {PostgresEventStore.SelectColumns} FROM {_events} WHERE {PostgresEventStore.InTheLog} AND seq > @after ORDER BY seq LIMIT 5000;", connection);
            command.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Bigint) { Value = after });
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    log.Add(PostgresEventStore.MapRow(reader));
            if (log.Count == before) return log;
            after = log[^1].Seq.Value;
        }
    }
}
