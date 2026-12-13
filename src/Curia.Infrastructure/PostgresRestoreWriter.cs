using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Projections;
using Curia.Canon.Canonical;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>What <see cref="PostgresRestoreWriter"/> wrote: how many rows, in the log's order.</summary>
public sealed record RestoreWriteReport(long Inserted);

/// <summary>
/// Errata G122, R12.24: the repair's one writer. It takes <see cref="ProvenRows"/> and nothing else, refuses a target that holds anything (naming the table), and writes by <c>INSERT</c> alone, in index
/// order, in one transaction that it reads back and compares leaf by leaf with the rows it was given before it commits. It writes six columns: never <c>seq</c> (the identity assigns every position, R11.6 (add.)),
/// never <c>leaf_hash</c>, <c>signal_target</c> or <c>moderated_author_md5</c> (derived, left NULL for the backfills) and no derived table. Payloads are rendered by the rule the append uses (pure RFC 8785, no
/// Unicode normalization) so a stored payload canonicalizes to what was read. It has no statement but <c>INSERT</c> and <c>SELECT</c> (<c>RestoreWriterFenceTests</c>) and the application role could not issue another.
/// </summary>
public sealed class PostgresRestoreWriter : IAsyncDisposable
{
    private static readonly string[] Tables = ["events", "acta_nodes", "agent_posture", "agent_posture_cursor", "search_docs", "search_terms", "post_embeddings"];

    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;
    private readonly string _quotedSchema;

    public PostgresRestoreWriter(NpgsqlDataSource dataSource, string schema = "public")
        : this(dataSource, schema, ownsDataSource: false)
    {
    }

    private PostgresRestoreWriter(NpgsqlDataSource dataSource, string schema, bool ownsDataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _dataSource = dataSource;
        _quotedSchema = SqlIdentifier.Quote(schema);
        _ownsDataSource = ownsDataSource;
    }

    /// <summary>A writer over its own connection pool, for a composition root that holds no Npgsql type (CS-7). Dispose it.</summary>
    public static PostgresRestoreWriter ForConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new PostgresRestoreWriter(NpgsqlDataSource.Create(connectionString), "public", ownsDataSource: true);
    }

    /// <summary>A probe's seam: called after each batch is inserted, before the read-back, with the batch's number from 1.</summary>
    internal Action<int>? AfterBatch { get; set; }

    internal int BatchSize { get; set; } = 500;

    public ValueTask DisposeAsync() => _ownsDataSource ? _dataSource.DisposeAsync() : ValueTask.CompletedTask;

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is _quotedSchema, quoted once by SqlIdentifier from the schema name the composition root passed, and fixed table names.")]
    public async Task<Result<RestoreWriteReport>> WriteAsync(ProvenRows rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var expected = new List<byte[]>(rows.Rows.Length);
        foreach (var row in rows.Rows)
        {
            if (!LogLeaf.Hash(row).TryGetValue(out var leaf, out _))
                return Result<RestoreWriteReport>.Fail(new Error("curia/restore/leaf-uncomputable", "A proven row has no computable leaf"));
            expected.Add(leaf.ToArray());
        }

        var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var connectionScope = connection.ConfigureAwait(false);
        var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var transactionScope = transaction.ConfigureAwait(false);

        foreach (var table in Tables)
        {
            var present = table == "events";
            if (!present)
            {
                var exists = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection, transaction);
                await using var __e = exists.ConfigureAwait(false);
                exists.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = _quotedSchema + "." + SqlIdentifier.Quote(table) });
                present = (bool)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }

            if (!present) continue;
            var held = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {_quotedSchema}.{SqlIdentifier.Quote(table)})", connection, transaction);
            await using var __h = held.ConfigureAwait(false);
            if ((bool)(await held.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
                return Result<RestoreWriteReport>.Fail(new Error("curia/restore/target-not-empty", "The target is not empty", table));
        }

        var batch = 0;
        for (var offset = 0; offset < rows.Rows.Length; offset += BatchSize)
        {
            var slice = rows.Rows.Skip(offset).Take(BatchSize).ToArray();
            var sql = new StringBuilder($"INSERT INTO {_quotedSchema}.events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES ");
            var insert = new NpgsqlCommand { Connection = connection, Transaction = transaction };
            await using var __i = insert.ConfigureAwait(false);
            for (var i = 0; i < slice.Length; i++)
            {
                if (i > 0) sql.Append(", ");
                var n = i.ToString(CultureInfo.InvariantCulture);
                sql.Append("(@id").Append(n).Append(", @type").Append(n).Append(", @agg").Append(n).Append(", @actor").Append(n).Append(", @payload").Append(n).Append(", @ts").Append(n).Append(')');
                var ev = slice[i];
                if (!CanonicalJson.Canonicalize(ev.Event.Payload).TryGetValue(out var bytes, out _))
                    return Result<RestoreWriteReport>.Fail(new Error("curia/restore/payload-uncanonicalizable", "A proven row's payload cannot be rendered"));
                insert.Parameters.Add(new NpgsqlParameter("id" + n, NpgsqlDbType.Text) { Value = ev.Event.Id.Value });
                insert.Parameters.Add(new NpgsqlParameter("type" + n, NpgsqlDbType.Text) { Value = ev.Event.Type.Value });
                insert.Parameters.Add(new NpgsqlParameter("agg" + n, NpgsqlDbType.Text) { Value = ev.AggregateId.Value });
                insert.Parameters.Add(new NpgsqlParameter("actor" + n, NpgsqlDbType.Text) { Value = ev.Event.Actor is { } actor ? actor.Value : DBNull.Value });
                insert.Parameters.Add(new NpgsqlParameter("payload" + n, NpgsqlDbType.Jsonb) { Value = Encoding.UTF8.GetString(bytes.Span) });
                insert.Parameters.Add(new NpgsqlParameter("ts" + n, NpgsqlDbType.TimestampTz) { Value = ev.ServerTimestamp.Value });
            }

            insert.CommandText = sql.ToString();
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            AfterBatch?.Invoke(++batch);
        }

        // Read the target back inside the same transaction and compare every leaf, recomputed from the row, with the leaf of the row that was given: a difference rolls everything back.
        var back = 0;
        var read = new NpgsqlCommand($"SELECT {PostgresEventStore.SelectColumns} FROM {_quotedSchema}.events ORDER BY seq", connection, transaction);
        await using (read.ConfigureAwait(false))
        {
            var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var __r = reader.ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var row = PostgresEventStore.MapRow(reader);
                if (back >= expected.Count || !LogLeaf.Hash(row).TryGetValue(out var leaf, out _) || !leaf.AsSpan().SequenceEqual(expected[back]))
                    return Result<RestoreWriteReport>.Fail(new Error("curia/restore/readback-differs", "The target read back differently from what was written"));
                back++;
            }
        }

        if (back != expected.Count)
            return Result<RestoreWriteReport>.Fail(new Error("curia/restore/readback-differs", "The target read back differently from what was written"));

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Result<RestoreWriteReport>.Ok(new RestoreWriteReport(back));
    }
}
