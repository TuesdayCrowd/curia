using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Acta;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>
/// The one writer of <c>acta_nodes</c> inside the append (errata G89, R6.70). The append calls <see cref="ReadFrontierAsync"/> after the guard and before the INSERT of the events, and
/// <see cref="WriteAsync"/> after it and before the commit, on its own connection and in its own transaction, under the log's lock. A node is written with no <c>ON CONFLICT</c>: a conflict is a row the
/// table holds that the log does not account for, and it fails the append loudly. Nothing here updates or deletes.
/// </summary>
internal static class ActaNodeWriter
{
    /// <summary>
    /// Where the table stands as the append finds it: the log's length as the table counts it, whether the table covers the log (its last leaf is the log's last row), and the stored peaks of that tree.
    /// </summary>
    internal sealed record Frontier(long Size, bool Covers, ImmutableArray<ImmutableArray<byte>> Peaks);

    /// <summary>The frontier, in one statement: the last level-0 row, the log's greatest <c>seq</c>, and the peaks of the tree of the size that last row makes (both by primary key).</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema name the caller built once; no value is concatenated.")]
    public static async Task<Frontier> ReadFrontierAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string quotedSchema, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"WITH last AS (SELECT idx, seq FROM {quotedSchema}.acta_nodes WHERE level = 0 ORDER BY idx DESC LIMIT 1) " +
            "SELECT COALESCE((SELECT idx + 1 FROM last), 0), (SELECT seq FROM last), " +
            $"(SELECT max(seq) FROM {quotedSchema}.events WHERE seq > 0), " +
            $"(SELECT array_agg(p.hash ORDER BY l.level DESC) FROM last CROSS JOIN generate_series(0, {MerkleNodes.MaxLevel}) AS l(level) " +
            $"JOIN {quotedSchema}.acta_nodes p ON p.level = l.level AND p.idx = ((last.idx + 1) >> l.level) - 1 WHERE (((last.idx + 1) >> l.level) & 1) = 1);",
            connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        var size = reader.GetInt64(0);
        long? lastSeq = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt64(1);
        long? highWater = await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt64(2);
        var peaks = await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false)
            ? []
            : (await reader.GetFieldValueAsync<byte[][]>(3, cancellationToken).ConfigureAwait(false)).Select(h => ImmutableArray.Create(h)).ToImmutableArray();

        // Coverage holds when the table and the log are both empty, or the table's last leaf is the log's last row. A table that stops short of the log has a gap, and a node over a gap is a wrong node.
        var covers = lastSeq is null ? highWater is null : lastSeq == highWater;
        if (covers && peaks.Length != MerkleNodes.PeakKeys(size).Count) covers = false;
        return new Frontier(size, covers, peaks);
    }

    /// <summary>The level-0 rows of the appended rows and every node they complete, in one <c>INSERT ... SELECT unnest</c>.</summary>
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Every awaited call carries ConfigureAwait(false); the analyzer flags the `await using` disposal.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the quoted schema name the caller built once; every value is a bound parameter.")]
    public static async Task WriteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string quotedSchema, Frontier frontier, IReadOnlyList<long> seqs, IReadOnlyList<ImmutableArray<byte>> leaves, CancellationToken cancellationToken)
    {
        var completed = MerkleNodes.Append(frontier.Size, frontier.Peaks, leaves);
        var count = seqs.Count + completed.Length;
        var levels = new short[count];
        var indices = new long[count];
        var hashes = new byte[count][];
        var rowSeqs = new long?[count];
        for (var j = 0; j < seqs.Count; j++)
        {
            levels[j] = 0;
            indices[j] = frontier.Size + j;
            hashes[j] = [.. leaves[j]];
            rowSeqs[j] = seqs[j];
        }

        for (var j = 0; j < completed.Length; j++)
        {
            var at = seqs.Count + j;
            levels[at] = (short)completed[j].Level;
            indices[at] = completed[j].Index;
            hashes[at] = [.. completed[j].Hash];
            rowSeqs[at] = null;
        }

        await using var command = new NpgsqlCommand(
            $"INSERT INTO {quotedSchema}.acta_nodes (level, idx, hash, seq) SELECT n.level, n.idx, n.hash, n.seq FROM unnest(@levels, @indices, @hashes, @seqs) AS n(level, idx, hash, seq);", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("levels", NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = levels });
        command.Parameters.Add(new NpgsqlParameter("indices", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = indices });
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rowSeqs });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
