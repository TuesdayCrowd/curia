using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Domain.Primitives;
using Npgsql;

namespace Curia.Infrastructure;

/// <summary><see cref="IEventsPositionGrant"/> over the catalogue: <c>has_column_privilege</c> of the connected role on the store's own <c>events.seq</c> (errata G69).</summary>
public sealed class PostgresEventsPositionGrant : IEventsPositionGrant
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly string _qualifiedTable;
    private readonly string _quotedSchema;

    public PostgresEventsPositionGrant(NpgsqlDataSource dataSource, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _dataSource = dataSource;
        _quotedSchema = SqlIdentifier.Quote(schema);
        _qualifiedTable = _quotedSchema + ".events";
    }

    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    public async Task<Result<bool>> RoleCanNameSeqAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT has_column_privilege(current_user, @table::regclass, 'seq', 'INSERT');", connection);
            command.Parameters.AddWithValue("table", _qualifiedTable);
            return Result<bool>.Ok((bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            // The cause is the type name and the SQLSTATE, never a message (R11.71).
            return Result<bool>.Fail(new Error("curia/store/unavailable", "The store could not be asked", PostgresStoreFaults.Cause(e)));
        }
    }

    private static string Writable(string column) =>
        $"(CASE WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = @table::regclass AND attname = '{column}' AND NOT attisdropped) " +
        $"THEN has_column_privilege(current_user, @table::regclass, '{column}', 'INSERT') ELSE false END)";

    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only concatenated text is Writable's two column names, string literals of this file; the table is a bound parameter.")]
    public async Task<Result<bool>> RoleCanWriteLeafAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            // Each column is looked up first and its privilege asked only where it exists: has_column_privilege raises on a column that is not there, and "not there" is the answer.
            // Both columns db/0007 adds are written by every append (the leaf, and the signal target of a vote or verification, R11.6 (add.)). db/0011's key column is PostureStartCheck's (errata G99).
            await using var command = new NpgsqlCommand(
                "SELECT " + Writable("leaf_hash") + " AND " + Writable("signal_target") + ";",
                connection);
            command.Parameters.AddWithValue("table", _qualifiedTable);
            return Result<bool>.Ok((bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            return Result<bool>.Fail(new Error("curia/store/unavailable", "The store could not be asked", PostgresStoreFaults.Cause(e)));
        }
    }

    /// <summary>The indexes of <paramref name="indexes"/> the catalogue does not hold, in the store's own schema (errata G87, fifth part, R11.117).</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    public async Task<Result<IReadOnlyList<string>>> MissingReadIndexesAsync(IReadOnlyList<string> indexes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexes);

        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT n FROM unnest(@names) AS n WHERE to_regclass(@schema || '.' || quote_ident(n)) IS NULL ORDER BY n;", connection);
            command.Parameters.Add(new NpgsqlParameter("names", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = indexes.ToArray() });
            command.Parameters.Add(new NpgsqlParameter("schema", NpgsqlTypes.NpgsqlDbType.Text) { Value = _quotedSchema });
            var missing = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                missing.Add(reader.GetString(0));

            return Result<IReadOnlyList<string>>.Ok(missing);
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            return Result<IReadOnlyList<string>>.Fail(new Error("curia/store/unavailable", "The store could not be asked", PostgresStoreFaults.Cause(e)));
        }
    }

    /// <summary>Errata G89, R11.120: the connected role's standing on <c>acta_nodes</c>, asked of the catalogue (never of a row).</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    public async Task<Result<ActaNodesGrant>> ActaNodesGrantAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT to_regclass(@table) IS NOT NULL, " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@table), 'SELECT') AND has_table_privilege(current_user, to_regclass(@table), 'INSERT'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@table), 'UPDATE'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@table), 'DELETE'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@table), 'TRUNCATE'), false);", connection);
            command.Parameters.AddWithValue("table", _quotedSchema + ".acta_nodes");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            var extra = new List<string>(3);
            if (reader.GetBoolean(2)) extra.Add("UPDATE");
            if (reader.GetBoolean(3)) extra.Add("DELETE");
            if (reader.GetBoolean(4)) extra.Add("TRUNCATE");
            return Result<ActaNodesGrant>.Ok(new ActaNodesGrant(reader.GetBoolean(0), reader.GetBoolean(1), extra));
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            return Result<ActaNodesGrant>.Fail(new Error("curia/store/unavailable", "The store could not be asked", PostgresStoreFaults.Cause(e)));
        }
    }

    /// <summary>Errata G94, R11.126: the connected role's standing on the counted standing's tables and column, asked of the catalogue, and the two lags, counted by the two partial indexes' own predicates.</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema, built once from a quoted identifier; every other value is a literal of this file.")]
    public async Task<Result<PostureStanding>> PostureStandingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT to_regclass(@ledger) IS NOT NULL AND to_regclass(@cursor) IS NOT NULL, " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@ledger), 'SELECT') AND has_table_privilege(current_user, to_regclass(@ledger), 'INSERT') " +
                "AND has_table_privilege(current_user, to_regclass(@cursor), 'SELECT') AND has_table_privilege(current_user, to_regclass(@cursor), 'INSERT'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@ledger), 'UPDATE') OR has_table_privilege(current_user, to_regclass(@cursor), 'UPDATE'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@ledger), 'DELETE') OR has_table_privilege(current_user, to_regclass(@cursor), 'DELETE'), false), " +
                "COALESCE(has_table_privilege(current_user, to_regclass(@ledger), 'TRUNCATE') OR has_table_privilege(current_user, to_regclass(@cursor), 'TRUNCATE'), false), " +
                "(CASE WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = @table::regclass AND attname = 'moderated_author_md5' AND NOT attisdropped) " +
                "THEN has_column_privilege(current_user, @table::regclass, 'moderated_author_md5', 'UPDATE') ELSE false END), " +
                "current_setting('server_encoding') = 'UTF8', " +
                Writable("moderated_author_md5") + ";", connection);
            command.Parameters.AddWithValue("ledger", _quotedSchema + ".agent_posture");
            command.Parameters.AddWithValue("cursor", _quotedSchema + ".agent_posture_cursor");
            command.Parameters.AddWithValue("table", _qualifiedTable);
            bool exists, canUse, utf8, keyWritable;
            var extra = new List<string>(4);
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                exists = reader.GetBoolean(0);
                canUse = reader.GetBoolean(1);
                if (reader.GetBoolean(2)) extra.Add("UPDATE");
                if (reader.GetBoolean(3)) extra.Add("DELETE");
                if (reader.GetBoolean(4)) extra.Add("TRUNCATE");
                if (reader.GetBoolean(5)) extra.Add("UPDATE on events.moderated_author_md5");
                utf8 = reader.GetBoolean(6);
                keyWritable = reader.GetBoolean(7);
            }

            if (!exists || !canUse) return Result<PostureStanding>.Ok(new PostureStanding(exists, canUse, extra, 0, 0, utf8, keyWritable));

            await using var lag = new NpgsqlCommand(
                $"SELECT (SELECT count(*) FROM {_qualifiedTable} WHERE seq > (SELECT COALESCE(max(seq), 0) FROM {_quotedSchema}.agent_posture_cursor)), " +
                $"(SELECT count(*) FROM {_qualifiedTable} m WHERE m.event_type = 'moderation.applied' AND m.moderated_author_md5 IS NULL AND m.seq > 0 " +
                $"AND (SELECT r.event_type = 'post.accepted' AND r.actor_id IS NOT NULL FROM {_qualifiedTable} r WHERE r.aggregate_id = m.aggregate_id AND r.seq > 0 ORDER BY r.seq LIMIT 1));", connection);
            await using var counted = await lag.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await counted.ReadAsync(cancellationToken).ConfigureAwait(false);
            return Result<PostureStanding>.Ok(new PostureStanding(true, true, extra, counted.GetInt64(0), counted.GetInt64(1), utf8, keyWritable));
        }
        catch (Exception e) when (e is not OperationCanceledException && PostgresStoreFaults.Is(e))
        {
            return Result<PostureStanding>.Fail(new Error("curia/store/unavailable", "The store could not be asked", PostgresStoreFaults.Cause(e)));
        }
    }
}
