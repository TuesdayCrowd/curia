using System.Collections.Immutable;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>
/// The Postgres answer to a <see cref="ReadPlan"/> (errata G87, R11.113): every stage of the plan in one <c>REPEATABLE READ, READ ONLY</c> transaction, so a row appended between stage 1 and stage 3 is in
/// none of them; one statement per clause, each served by the index its clause names (the tests read the planner's own plan for each); and every returned row's R6.47 index (the count of rows with
/// <c>seq &gt; 0</c> before it) computed in that snapshot by one pass over the primary key, whatever the number of rows, so an identity value burnt by a rolled-back insert leaves a gap in <c>seq</c>
/// and none in the index. A fault of the store is thrown as <see cref="LogUnreadableException"/> (R11.71), never returned as an empty slice.
/// </summary>
internal static class PostgresPlanReader
{
    /// <summary>
    /// The statement for <paramref name="clause"/> over <paramref name="table"/>: its text and its one parameter. The text names the clause's index by construction and reads no row it was not asked for;
    /// it is public to the tests so that the planner's choice for each can be read.
    /// </summary>
    internal static (string Sql, NpgsqlParameter? Parameter) Statement(ReadClause clause, string table, string columns)
    {
        ArgumentNullException.ThrowIfNull(clause);

        string[] keyTypes = [LogEntries.KeyType, LogEntries.DeclarationKeyType, LogEntries.OperatorKeyType];
        var select = $"SELECT {columns} FROM {table} WHERE seq > 0 AND ";

        return clause.Match<(string, NpgsqlParameter?)>(
            ids => ($"{select}aggregate_id = ANY(@p);", Array("p", ids)),
            () => ($"{select}event_type = ANY(@p);", Array("p", keyTypes)),
            actors => ($"{select}event_type = '{PostProjector.PostAcceptedType}' AND {ActorIn};", Array("p", Storable(actors))),
            actor => ($"{select}event_type = '{AcceptanceProjector.AnswerAcceptedType}' AND actor_id = @p;", Text("p", actor)),
            (member, values) => member switch
            {
                // The list is an initplan of unknown length (as the md5 arms below), so the planner does not estimate a thousand rows per digest and choose a sequential scan of the log (SA12, S2 amendment 3 ruling 3).
                // The digest is server-made and 71 bytes: total and bounded, so no md5 key and no recheck.
                ReadClause.PayloadMember.Digest => ($"{select}event_type = '{PostProjector.PostAcceptedType}' AND (payload->>'digest') = ANY(ARRAY(SELECT v FROM unnest(@p) v));", Array("p", Storable(values))),

                // db/0009 (R11.6 (add.), second): the key is md5 of the member, bounded whatever the author wrote; the second term is the recheck, so a collision costs a row fetched and discarded.
                // The hashes are made by the database (md5 of the same text, in the database's own encoding) and never by this process.
                ReadClause.PayloadMember.Parent => (
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND payload->>'parent' IS NOT NULL AND md5(payload->>'parent') = ANY(ARRAY(SELECT md5(v) FROM unnest(@p) v)) AND payload->>'parent' = ANY(@p);",
                    Array("p", Storable(values))),
                ReadClause.PayloadMember.Board => (
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND md5(payload->>'board') = ANY(ARRAY(SELECT md5(v) FROM unnest(@p) v)) AND payload->>'board' = ANY(@p);",
                    Array("p", Storable(values))),
                ReadClause.PayloadMember.Prev => (
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND payload->>'prev' IS NOT NULL AND md5(payload->>'prev') = ANY(ARRAY(SELECT md5(v) FROM unnest(@p) v)) AND payload->>'prev' = ANY(@p);",
                    Array("p", Storable(values))),
                ReadClause.PayloadMember.SignalTarget => (
                    // R11.6 (add.): the column the append wrote from the signed envelope, never SQL over the canonical text; the partial index's predicate is implied by the equality.
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND signal_target = ANY(@p);",
                    Array("p", values)),
                _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Not a payload member"),
            },
            ids => ($"{select}event_id = ANY(@p);", Array("p", ids)),
            () => ($"{select}event_type = '{FlagProjector.FlagRaisedType}';", null),
            kid => ($"{select}event_type = ANY(@types) AND payload->>'kid' = @p;", Text("p", kid)),
            roots => (
                // The thread closure (errata G87, fifth part, change A) as ONE statement over both relations the thread fold places by: the roots themselves (an id the log holds no post of still has the posts that name it as parent) and the roots' own post rows (by aggregate, for their digest and author), then every post whose parent is a
                // member's post id (events_post_parent) and every revision by the same actor whose prev is a member's digest (events_post_prev), each by md5 with an equality recheck. Postgres allows the recursive
                // reference once, so the two edges are one LATERAL over a UNION ALL. UNION (not UNION ALL) of the recursion is set semantics: a cycle in either relation, in a log a credential holder forged, ends.
                $"WITH RECURSIVE thread(seq, pid, digest, author) AS (SELECT NULL::bigint, v, NULL::text, NULL::text FROM unnest(@p) v UNION SELECT r.seq, r.payload->>'post_id', r.payload->>'digest', r.actor_id FROM {table} r WHERE r.seq > 0 AND r.event_type = '{PostProjector.PostAcceptedType}' AND r.aggregate_id = ANY(@p) "
                + "UNION SELECT c.seq, c.pid, c.digest, c.author FROM thread t CROSS JOIN LATERAL ("
                + $"SELECT x.seq, x.payload->>'post_id' AS pid, x.payload->>'digest' AS digest, x.actor_id AS author FROM {table} x WHERE x.seq > 0 AND x.event_type = '{PostProjector.PostAcceptedType}' AND x.payload->>'parent' IS NOT NULL "
                + "AND md5(x.payload->>'parent') = md5(t.pid) AND x.payload->>'parent' = t.pid "
                + "UNION ALL "
                + $"SELECT x.seq, x.payload->>'post_id', x.payload->>'digest', x.actor_id FROM {table} x WHERE x.seq > 0 AND x.event_type = '{PostProjector.PostAcceptedType}' AND x.payload->>'prev' IS NOT NULL "
                + $"AND md5(x.payload->>'prev') = md5(t.digest) AND x.payload->>'prev' = t.digest AND x.payload->>'kind' = '{PostKinds.Wire(PostKind.Revision)}' AND x.actor_id = t.author) c) "
                + $"SELECT {columns} FROM {table} WHERE seq > 0 AND seq = ANY(ARRAY(SELECT seq FROM thread));",
                Array("p", Storable(roots))),
            () => ($"{select}event_type = '{LogEntries.HeadType}';", null),
            actors => (
                $"{select}aggregate_id IN (SELECT aggregate_id FROM {table} WHERE seq > 0 AND event_type = '{PostProjector.PostAcceptedType}' AND {ActorIn});",
                Array("p", Storable(actors))),
            () => ($"{select}event_type = '{FlagProjector.ModerationAppliedType}';", null),
            (board, subjects, limit) => (
                // The first `limit` discussion posts of the board that no moderation record names, in seq order, by events_post_board (md5 of the board, then seq) with an equality recheck: one array holds the board
                // (element 1) and the subjects (the rest), so the clause is one parameter like every other, and the limit and the kinds are constants of this text.
                $"{select}event_type = '{PostProjector.PostAcceptedType}' AND md5(payload->>'board') = md5((@p)[1]) AND payload->>'board' = (@p)[1] AND payload->>'kind' IN ({DiscussionKinds}) AND NOT (aggregate_id = ANY((@p)[2:])) ORDER BY seq LIMIT {limit.ToString(System.Globalization.CultureInfo.InvariantCulture)};",
                Array("p", Storable([board, .. subjects]))),
            _ => throw new InvalidOperationException("A docs clause is run by PostgresDocsReader, not by a statement of this table."));
    }

    /// <summary>The wire names of the discussion kinds, as the quoted list a statement filters <c>payload-&gt;&gt;'kind'</c> by.</summary>
    private static readonly string DiscussionKinds = string.Join(", ", Enum.GetValues<PostKind>().Where(PostKinds.IsDiscussion).Select(k => "'" + PostKinds.Wire(k) + "'"));

    /// <summary>The actor predicate of the posts of a list of actors: md5 of the column (db/0009's <c>events_post_actor</c>, bounded whatever the author wrote) with an equality recheck.</summary>
    private const string ActorIn = "md5(actor_id) = ANY(ARRAY(SELECT md5(v) FROM unnest(@p) v)) AND actor_id = ANY(@p)";

    /// <summary>The values a <c>jsonb</c> member could hold and a <c>text</c> parameter can carry: one with U+0000 or an unpaired surrogate matches no row, because no row can hold it.</summary>
    private static string[] Storable(IEnumerable<string> values) =>
        [.. values.Where(v => !v.Contains('\0', StringComparison.Ordinal) && IsWellFormed(v))];

    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            else if (char.IsSurrogate(value[i])) return false;
        }

        return true;
    }

    /// <summary>The lifecycle types the kid clause's statement binds as <c>@types</c>.</summary>
    internal static readonly string[] LifecycleTypes = [AgentStandingProjector.EnrolledType, AgentStandingProjector.KeyBoundType, LifecycleAppendGuard.KeyRetiredType];

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name, computed once from the schema in the store's constructor, and the clause text of Statement: constants. Every caller-supplied value is a parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<LogSlice> ReadAsync(NpgsqlDataSource dataSource, string table, ReadPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
            await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY;", connection, transaction))
                await readOnly.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // The snapshot's own end of the log: what an append guard's After is when the decision is made on this read.
            long highWater;
            await using (var high = new NpgsqlCommand($"SELECT COALESCE(max(seq), 0) FROM {table} WHERE seq > 0;", connection, transaction))
                highWater = (long)(await high.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);

            var chosen = new SortedDictionary<long, AppendedEvent>();
            var scope = new ScopeBuilder();
            var docs = new Dictionary<ReadClause, DocsResult>();
            var prefix = table[..^".events".Length] + ".";
            string[]? subjects = null;

            async Task TakeAsync(ReadClause clause)
            {
                scope.Note(clause);
                if (clause.AsDocs() is { } request)
                {
                    // R11.119: the docs and the event rows they name are one snapshot, and the statement never decides moderation: it is handed the ids moderation names, read here in the same transaction.
                    subjects ??= await PostgresDocsReader.SubjectsAsync(connection, transaction, table, cancellationToken).ConfigureAwait(false);
                    var result = await PostgresDocsReader.RunAsync(connection, transaction, prefix, request, subjects, cancellationToken).ConfigureAwait(false);
                    docs[clause] = result;
                    var seqs = result.Unnamed.Concat(result.Named).Select(d => d.Doc.Seq).Distinct().ToArray();
                    if (seqs.Length == 0) return;

                    await using var byKey = new NpgsqlCommand($"SELECT {PostgresEventStore.SelectColumns} FROM {table} WHERE seq > 0 AND seq = ANY(@seqs);", connection, transaction);
                    byKey.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = seqs });
                    await using var rowsRead = await byKey.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await rowsRead.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var docRow = PostgresEventStore.MapRow(rowsRead);
                        chosen[docRow.Seq.Value] = docRow;
                    }

                    return;
                }

                if (IsEmpty(clause)) return;

                var (sql, parameter) = Statement(clause, table, PostgresEventStore.SelectColumns);
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                if (parameter is not null) command.Parameters.Add(parameter);
                if (sql.Contains("@types", StringComparison.Ordinal)) command.Parameters.Add(Array("types", LifecycleTypes));

                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var row = PostgresEventStore.MapRow(reader);
                    chosen[row.Seq.Value] = row;
                }
            }

            if (!plan.ViewStages.IsEmpty)
            {
                // The search plan (errata G88, R11.113 (rev. 3)): a stage decides from the rows' indices and the docs, so the leaves, which carry every index, are read first, in the same snapshot, and each stage is
                // handed what the stages before it read.
                if (!plan.Leaves) throw new InvalidOperationException("A view plan asks for the leaves: the indices of its rows are decided before its last stage.");

                var (earlyLeaves, earlySeqs) = await ReadLeavesAsync(connection, transaction, table, highWater, cancellationToken).ConfigureAwait(false);
                var early = new Dictionary<long, long>(earlySeqs.Length);
                for (var i = 0; i < earlySeqs.Length; i++) early[earlySeqs[i]] = i;

                var snapshotEnd = EventSequence.From(highWater).Match(v => v, e => throw new InvalidOperationException($"Corrupt events.seq: {e.Title}"));
                foreach (var stage in plan.ViewStages)
                {
                    var partial = new LogSlice([.. chosen.Values.Select(r => new PositionedEvent(early[r.Seq.Value], r))], snapshotEnd, scope.Build(chosen.Values), null, new Dictionary<ReadClause, DocsResult>(docs));
                    foreach (var clause in stage(new StageView(partial)))
                        await TakeAsync(clause).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new LogSlice([.. chosen.Values.Select(r => new PositionedEvent(early[r.Seq.Value], r))], snapshotEnd, scope.Build(chosen.Values), earlyLeaves, docs);
            }

            foreach (var stage in plan.Stages)
                foreach (var clause in stage([.. chosen.Values]))
                    await TakeAsync(clause).ConfigureAwait(false);

            LeafRead? leaves = null;
            IReadOnlyList<PositionedEvent> rows;
            if (plan.Leaves)
            {
                // One index-only pass over events_seq_leaf_hash gives every leaf in seq order, and the row's R6.47 index is its place in that very list, in this very snapshot: the window pass over
                // the primary key that every other read makes is not made again.
                var (read, seqs) = await ReadLeavesAsync(connection, transaction, table, highWater, cancellationToken).ConfigureAwait(false);
                leaves = read;
                var place = new Dictionary<long, long>(seqs.Length);
                for (var i = 0; i < seqs.Length; i++) place[seqs[i]] = i;
                rows = [.. chosen.Values.Select(r => new PositionedEvent(place[r.Seq.Value], r))];
            }
            else
            {
                rows = await Positioned(chosen.Values, connection, transaction, table, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new LogSlice(rows, EventSequence.From(highWater).Match(v => v, e => throw new InvalidOperationException($"Corrupt events.seq: {e.Title}")), scope.Build(chosen.Values), leaves, docs);
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            // R11.71: a fault of the store is thrown, never returned as an empty slice.
            throw PostgresStoreFaults.Unreadable(e);
        }
    }

    /// <summary>The statement the leaves are read by: index-only over <c>events_seq_leaf_hash</c> (db/0007), which the planner's own plan is read for.</summary>
    internal static string LeafStatement(string table) => $"SELECT seq, leaf_hash FROM {table} WHERE seq > 0 AND seq <= @max ORDER BY seq;";

    /// <summary>
    /// The leaf of every row of the log up to <paramref name="highWater"/> in <c>seq</c> order, read from <c>events_seq_leaf_hash</c> without the heap, and the <c>seq</c> of each. A row whose column is
    /// NULL (older than db/0007) is read whole by its primary key and hashed, and counted.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name computed once in the store's constructor.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    private static async Task<(LeafRead Leaves, long[] Seqs)> ReadLeavesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, long highWater, CancellationToken cancellationToken)
    {
        var leaves = new List<ImmutableArray<byte>?>();
        var seqs = new List<long>();
        await using (var command = new NpgsqlCommand(LeafStatement(table), connection, transaction))
        {
            command.Parameters.Add(new NpgsqlParameter("max", NpgsqlDbType.Bigint) { Value = highWater });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                seqs.Add(reader.GetInt64(0));
                leaves.Add(await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : [.. await reader.GetFieldValueAsync<byte[]>(1, cancellationToken).ConfigureAwait(false)]);
            }
        }

        var recomputed = 0;
        var missing = Enumerable.Range(0, leaves.Count).Where(i => leaves[i] is null || leaves[i]!.Value.Length != 32).Select(i => seqs[i]).ToArray();
        if (missing.Length > 0)
        {
            await using var command = new NpgsqlCommand($"SELECT {PostgresEventStore.SelectColumns} FROM {table} WHERE seq = ANY(@seqs);", connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = missing });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var slot = new Dictionary<long, int>();
            for (var i = 0; i < seqs.Count; i++) slot[seqs[i]] = i;
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var row = PostgresEventStore.MapRow(reader);
                if (!LogLeaf.Hash(row).TryGetValue(out var hashed, out var failure))
                    return (new LeafRead([], recomputed, failure!.Type), [.. seqs]);

                leaves[slot[row.Seq.Value]] = hashed;
                recomputed++;
            }
        }

        return (new LeafRead([.. leaves.Select(l => l!.Value)], recomputed), [.. seqs]);
    }

    /// <summary>The rows with their R6.47 indices: one window over the primary key up to the greatest <c>seq</c> chosen, filtered to the chosen rows.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name computed once in the store's constructor.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    private static async Task<IReadOnlyList<PositionedEvent>> Positioned(
        IEnumerable<AppendedEvent> chosen, NpgsqlConnection connection, NpgsqlTransaction transaction, string table, CancellationToken cancellationToken)
    {
        var rows = chosen.ToArray();
        if (rows.Length == 0) return [];

        await using var command = new NpgsqlCommand(
            $"SELECT seq, idx FROM (SELECT seq, (row_number() OVER (ORDER BY seq)) - 1 AS idx FROM {table} WHERE seq > 0 AND seq <= @max) r WHERE seq = ANY(@seqs);", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("max", NpgsqlDbType.Bigint) { Value = rows[^1].Seq.Value });
        command.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rows.Select(r => r.Seq.Value).ToArray() });

        var index = new Dictionary<long, long>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            index[reader.GetInt64(0)] = reader.GetInt64(1);

        return [.. rows.Select(r => new PositionedEvent(index[r.Seq.Value], r))];
    }

    private static bool IsEmpty(ReadClause clause) => clause.Match(
        ids => ids.Count == 0,
        () => false,
        actors => actors.Count == 0,
        _ => false,
        (member, values) => member is ReadClause.PayloadMember.Parent or ReadClause.PayloadMember.Board or ReadClause.PayloadMember.Prev ? Storable(values).Length == 0 : values.Count == 0,
        ids => ids.Count == 0,
        () => false,
        _ => false,
        roots => Storable(roots).Length == 0,
        () => false,
        actors => actors.Count == 0,
        () => false,
        (board, _, _) => Storable([board]).Length == 0,
        _ => false);

    private static NpgsqlParameter Text(string name, string value) => new(name, NpgsqlDbType.Text) { Value = value };

    private static NpgsqlParameter Array(string name, IEnumerable<string> values) => new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
