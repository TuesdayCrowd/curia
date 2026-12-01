using System.Data;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Domain.Primitives;
using Npgsql;

namespace Curia.Infrastructure;

/// <summary>
/// Errata G94, R11.125, R11.126: reads the counted standing's two stored facts for the audit, <c>lifecycle-audit</c> and <c>sign-head</c>, in one read-only snapshot: the ledger whole, the cursor's greatest seq, and every moderation row's
/// key column against <c>md5(actor_id)</c> of the root row of its stream, recomputed here by a statement that is not the append's (the append asks for a stream's first row by <c>LIMIT 1</c>; this joins every moderation row to its stream's
/// first row by a lateral). Select only.
/// </summary>
public sealed class PostgresPostureAuditStore(NpgsqlDataSource dataSource, string schema = "public") : IPostureAuditStore
{
    private readonly string _schema = SqlIdentifier.Quote(schema);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema, built once from a quoted identifier.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    public async Task<Result<PostureStoreRead>> ReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);

            var rows = new List<PostureRow>();
            await using (var ledger = new NpgsqlCommand($"SELECT agent_id, seq, cause, questions_asked, accepted_answers FROM {_schema}.agent_posture;", connection, transaction))
            await using (var reader = await ledger.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    rows.Add(new PostureRow(reader.GetString(0), reader.GetInt64(1), reader.GetInt16(2), reader.GetInt32(3), reader.GetInt32(4)));
            }

            long cursor;
            await using (var held = new NpgsqlCommand($"SELECT COALESCE(max(seq), 0) FROM {_schema}.agent_posture_cursor;", connection, transaction))
                cursor = (long)(await held.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

            var mismatched = new List<long>();
            var keyedRootless = new List<long>();
            long unbackfilled = 0;
            var postsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            await using (var moderation = new NpgsqlCommand(
                "SELECT m.seq, m.aggregate_id, m.moderated_author_md5, root.is_post, root.actor_id, md5(root.actor_id) " +
                $"FROM {_schema}.events m LEFT JOIN LATERAL (SELECT r.event_type = '{PostProjector.PostAcceptedType}' AND r.actor_id IS NOT NULL AS is_post, r.actor_id FROM {_schema}.events r " +
                "WHERE r.aggregate_id = m.aggregate_id AND r.seq > 0 ORDER BY r.seq LIMIT 1) root ON true " +
                $"WHERE m.event_type = '{FlagProjector.ModerationAppliedType}' AND m.seq > 0 ORDER BY m.seq;", connection, transaction))
            await using (var reader = await moderation.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var seq = reader.GetInt64(0);
                    var stored = await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(2);
                    var rooted = !await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) && reader.GetBoolean(3);
                    if (!rooted)
                    {
                        if (stored is not null) keyedRootless.Add(seq);
                        continue;
                    }

                    var expected = reader.GetString(5);
                    if (stored is null) unbackfilled++;
                    else if (!string.Equals(stored, expected, StringComparison.Ordinal)) mismatched.Add(seq);

                    var agent = reader.GetString(4);
                    if (!postsOf.TryGetValue(agent, out var posts)) postsOf[agent] = posts = new HashSet<string>(StringComparer.Ordinal);
                    posts.Add(reader.GetString(1));
                }
            }

            var most = postsOf.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal).FirstOrDefault();
            return Result<PostureStoreRead>.Ok(new PostureStoreRead(rows, cursor, new ModerationKeyRead(mismatched, keyedRootless, unbackfilled, most.Key is null ? 0 : most.Value.Count, most.Key)));
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            throw PostgresStoreFaults.Unreadable(e);
        }
    }
}
