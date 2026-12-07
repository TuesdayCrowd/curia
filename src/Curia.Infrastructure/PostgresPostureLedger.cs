using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Domain;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>
/// The Postgres half of the counted standing (errata G94, R11.125, db/0011): the ledger's coverage, the narrow questions the rule asks of the log (<see cref="PostgresPostureSource"/>), the rows and the cursor written in the append's
/// own transaction, and the key a moderation record is written with. Every statement runs on the append's connection and transaction, under the log's lock, so the rows, the cursor and the events are one act: a fault leaves none.
/// </summary>
internal static class PostgresPostureLedger
{
    /// <summary>
    /// Whether the ledger covers the log as it stands under the lock: the greatest cursor seq is the greatest <c>seq</c> of the log (both empty also covers). Read before the INSERT, as the node frontier is. An uncovered log is appended to as
    /// it always was and written no ledger row: a row over a gap is a wrong total, and only <c>backfill-posture</c> fills the table.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema computed once in the store's constructor; no value is concatenated.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<bool> CoversAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT COALESCE((SELECT max(seq) FROM {schema}.agent_posture_cursor), 0) = COALESCE((SELECT max(seq) FROM {schema}.events WHERE seq > 0), 0);", connection, transaction);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>The rows and the cursor of one append: no <c>ON CONFLICT</c>, so a row the table holds that the log does not account for fails the append, loudly.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema computed once in the store's constructor; no value is concatenated.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, IReadOnlyList<PostureRow> rows, long lastSeq, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            await using var insert = new NpgsqlCommand(
                $"INSERT INTO {schema}.agent_posture (agent_id, seq, cause, questions_asked, accepted_answers) VALUES (@a, @s, @c, @q, @n);", connection, transaction);
            insert.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = row.AgentId });
            insert.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Bigint) { Value = row.Seq });
            insert.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Smallint) { Value = (short)row.Cause });
            insert.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Integer) { Value = row.QuestionsAsked });
            insert.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Integer) { Value = row.AcceptedAnswers });
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var cursor = new NpgsqlCommand($"INSERT INTO {schema}.agent_posture_cursor (seq) VALUES (@s);", connection, transaction);
        cursor.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Bigint) { Value = lastSeq });
        await cursor.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The key a moderation record is written with (errata G94, Q-E): the database's own <c>md5</c> of the <c>actor_id</c> of the ROOT ROW of the stream the record lands in, when that row is the stream's first event and a post; NULL
    /// for a stream with no root. The hash is made by the database from a column, never by this process and never from the payload or the record's <c>post_id</c>: a record is honoured only in the stream of the post it names (R10.60),
    /// so the stream is the only key. A stream with no row yet takes its root from the first event of the batch, which will be the stream's first row.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted table computed once in the store's constructor; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<string?> ModerationKeyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, AggregateId aggregate, IReadOnlyList<DomainEvent> events, CancellationToken cancellationToken)
    {
        await using (var root = new NpgsqlCommand(
            $"SELECT CASE WHEN event_type = '{PostProjector.PostAcceptedType}' THEN md5(actor_id) END FROM {table} WHERE aggregate_id = @agg AND seq > 0 ORDER BY seq LIMIT 1;", connection, transaction))
        {
            root.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = aggregate.Value });
            await using var read = await root.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await read.ReadAsync(cancellationToken).ConfigureAwait(false)) return await read.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false) ? null : await read.GetFieldValueAsync<string>(0, cancellationToken).ConfigureAwait(false);
        }

        // The stream has no row: its first row will be this batch's first event.
        if (events[0].Type.Value != PostProjector.PostAcceptedType || events[0].Actor is not { } actor) return null;
        await using var made = new NpgsqlCommand("SELECT md5(@a);", connection, transaction);
        made.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = actor.Value });
        return (string?)await made.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The questions the ledger's rule asks of the log, answered on the append's own connection and transaction (<see cref="IPostureSource"/>).</summary>
internal sealed class PostgresPostureSource(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema) : IPostureSource
{
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema computed once in the store's constructor; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    public async Task<(int QuestionsAsked, int AcceptedAnswers)> TotalsAsync(string agentId, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand($"SELECT questions_asked, accepted_answers FROM {schema}.agent_posture WHERE agent_id = @a ORDER BY seq DESC LIMIT 1;", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = agentId });
        await using var read = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await read.ReadAsync(cancellationToken).ConfigureAwait(false) ? (read.GetInt32(0), read.GetInt32(1)) : (0, 0);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema computed once in the store's constructor; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    public async Task<string?> StandingAnswerBeforeAsync(string rootAggregate, string threadRoot, long beforeSeq, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT payload->>'answer_id' FROM {schema}.events WHERE aggregate_id = @agg AND seq > 0 AND seq < @s AND event_type = '{AcceptanceProjector.AnswerAcceptedType}' AND payload->>'thread_root' = @t AND payload->>'answer_id' IS NOT NULL ORDER BY seq DESC LIMIT 1;", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("agg", NpgsqlDbType.Text) { Value = rootAggregate });
        command.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Bigint) { Value = beforeSeq });
        command.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Text) { Value = threadRoot });
        return (string?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is { } answer ? answer : null;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema computed once in the store's constructor; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    public async Task<string?> AuthorOfPostAsync(string postId, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT payload->>'author' FROM {schema}.events WHERE aggregate_id = @id AND seq > 0 AND event_type = '{PostProjector.PostAcceptedType}' ORDER BY seq LIMIT 1;", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Text) { Value = postId });
        return (string?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is { } author ? author : null;
    }
}
