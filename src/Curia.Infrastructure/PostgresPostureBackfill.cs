using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.Domain;
using Curia.Domain.Primitives;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>What <see cref="PostgresPostureBackfill"/> did: the events it replayed, the ledger rows it wrote and the cursor it ended at.</summary>
public sealed record PostureBackfillReport(long Events, long Rows, long Cursor);

/// <summary>
/// Errata G94, R11.125: fills the counted-standing ledger (<c>agent_posture</c> and its cursor, db/0011) for the log appended before it existed, by replaying the log forward <b>through the same rule the append uses</b>
/// (<see cref="PostureLedger"/>), so the backfill and the append are one code path. It needs no key material and no verifier (the rule checks no signature) and runs with the Forum's own role (INSERT and SELECT).
/// Each batch is its own transaction <b>under the log's advisory lock</b> and resumes from the cursor; a Forum may run throughout: an append between batches sees an uncovered ledger and writes no row, and the next batch
/// replays it. A row the table holds that the log does not account for stops the run (no <c>ON CONFLICT</c>): it is reported, never healed.
/// </summary>
public sealed class PostgresPostureBackfill : IAsyncDisposable
{
    private const int BatchSize = 500;

    private readonly NpgsqlDataSource _dataSource;
    private readonly string _schema;
    private readonly string _quotedSchema;
    private readonly bool _ownsDataSource;

    public PostgresPostureBackfill(NpgsqlDataSource dataSource, string schema = "public")
        : this(dataSource, schema, ownsDataSource: false)
    {
    }

    private PostgresPostureBackfill(NpgsqlDataSource dataSource, string schema, bool ownsDataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _dataSource = dataSource;
        _schema = schema;
        _quotedSchema = SqlIdentifier.Quote(schema);
        _ownsDataSource = ownsDataSource;
    }

    /// <summary>A backfill over its own connection pool, for a composition root that holds no Npgsql type (CS-7). Dispose it.</summary>
    public static PostgresPostureBackfill ForConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new PostgresPostureBackfill(NpgsqlDataSource.Create(connectionString), "public", ownsDataSource: true);
    }

    public ValueTask DisposeAsync() => _ownsDataSource ? _dataSource.DisposeAsync() : ValueTask.CompletedTask;

    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema, built once from a quoted identifier; every value is a bound parameter.")]
    public async Task<Result<PostureBackfillReport>> RunAsync(CancellationToken cancellationToken = default)
    {
        long replayed = 0, written = 0, cursor = 0;
        while (true)
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@lockkey, 0));", connection, transaction))
            {
                gate.Parameters.Add(new NpgsqlParameter("lockkey", NpgsqlDbType.Text) { Value = PostgresEventStore.SerializationLockKey(_schema) });
                await gate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var held = new NpgsqlCommand($"SELECT COALESCE(max(seq), 0) FROM {_quotedSchema}.agent_posture_cursor;", connection, transaction))
                cursor = (long)(await held.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

            var batch = new List<AppendedEvent>(BatchSize);
            await using (var read = new NpgsqlCommand(
                $"SELECT {PostgresEventStore.SelectColumns} FROM {_quotedSchema}.events WHERE {PostgresEventStore.InTheLog} AND seq > @after ORDER BY seq LIMIT @limit;", connection, transaction))
            {
                read.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Bigint) { Value = cursor });
                read.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = BatchSize });
                await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    batch.Add(PostgresEventStore.MapRow(reader));
            }

            if (batch.Count == 0)
                return Result<PostureBackfillReport>.Ok(new PostureBackfillReport(replayed, written, cursor));

            try
            {
                var rows = await PostureLedger.RowsForAsync(batch, new PostgresPostureSource(connection, transaction, _quotedSchema), cancellationToken).ConfigureAwait(false);
                await PostgresPostureLedger.WriteAsync(connection, transaction, _quotedSchema, rows, batch[^1].Seq.Value, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                replayed += batch.Count;
                written += rows.Count;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Result<PostureBackfillReport>.Fail(new Error(
                    "curia/backfill/ledger-conflict",
                    "A ledger row the log does not account for was found",
                    $"The batch after seq {cursor.ToString(System.Globalization.CultureInfo.InvariantCulture)} conflicts with a stored ledger row; nothing of it was written. The ledger is never repaired by this tool: lifecycle-audit reports it."));
            }
        }
    }
}
