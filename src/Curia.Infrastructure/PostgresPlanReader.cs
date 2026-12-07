using System.Collections.Immutable;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Canon.Acta;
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
    internal static (string Sql, NpgsqlParameter? Parameter) Statement(ReadClause clause, string table, string columns, bool bounded = false)
    {
        ArgumentNullException.ThrowIfNull(clause);

        // A plan read as of a bound (R11.122) adds `seq <= @bound` to every statement it makes. The thread closure's recursion has no bound in its edges, so a plan with one is refused: only the plans of the class C list are read as of a bound.
        if (bounded && clause.Match(_ => false, () => false, _ => false, _ => false, (_, _) => false, _ => false, () => false, _ => false, roots => true, () => false, _ => true, _ => true, (_, _) => false, _ => false))
            throw new InvalidOperationException("A plan read as of a bound names no thread closure, no corrections and no chain.");

        string[] keyTypes = [LogEntries.KeyType, LogEntries.DeclarationKeyType, LogEntries.OperatorKeyType];
        var select = $"SELECT {columns} FROM {table} WHERE seq > 0{(bounded ? " AND seq <= @bound" : string.Empty)} AND ";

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

                // db/0011 (errata G94): the moderation records keyed to the actor's posts by the database's own md5 of the stream root's author (written at append), and the ones no key was written for.
                // The key is md5 text of 32 bytes, so no equality recheck exists to make here: the caller decides only the streams whose root row is the actor's, and a collision costs a stream read and never a decision.
                ReadClause.PayloadMember.ModeratedAuthor => (
                    $"{select}event_type = '{FlagProjector.ModerationAppliedType}' AND (moderated_author_md5 = md5((@p)[1]) OR moderated_author_md5 IS NULL);",
                    Array("p", Storable(values))),
                ReadClause.PayloadMember.FindingAuthor => (
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND payload->>'kind' = 'finding' AND md5(actor_id) = md5((@p)[1]) AND actor_id = (@p)[1];",
                    Array("p", Storable(values))),
                // Errata G108 (R9.92): one window of an actor's posts, newest first, by events_post_actor's ordered scan. The equality recheck is OUTSIDE the LIMIT: inside it the planner chooses a bitmap scan of the author's
                // whole history (1,016 buffers at 1,000 posts, Task 0c) and outside it the ordered index scan (29), so a collision of the md5 key costs a short window and never a read of the history. The kinds and the
                // board are filters on the ordered scan, and so read the author's range when few of its posts match (a stated non-property). Every value is made by the caller as a number or a wire name.
                ReadClause.PayloadMember.OwnPosts => (
                    $"SELECT {columns} FROM (SELECT {columns} FROM {table} WHERE seq > 0 AND event_type = '{PostProjector.PostAcceptedType}' AND md5(actor_id) = md5((@p)[1]) "
                    + "AND seq < ((@p)[2])::bigint AND seq <= ((@p)[3])::bigint AND NOT (payload->>'kind' = ANY(string_to_array((@p)[5], ','))) AND ((@p)[6] = '' OR payload->>'board' = (@p)[6]) "
                    + $"ORDER BY seq DESC LIMIT ((@p)[4])::int) w WHERE w.actor_id = (@p)[1] ORDER BY w.seq DESC;",
                    Array("p", OwnPostsParameters(values))),
                ReadClause.PayloadMember.QuestionAuthor => (
                    $"{select}event_type = '{PostProjector.PostAcceptedType}' AND payload->>'kind' = 'question' AND md5(actor_id) = md5((@p)[1]) AND actor_id = (@p)[1] ORDER BY seq LIMIT {int.Parse(values[1], System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture)};",
                    Array("p", Storable([values[0]]))),
                // SB5 (amendment 3): the complete streams of every discussion post of the board, and only when the board holds no discussion post that no moderation record names (the guard is one uncorrelated probe, evaluated once).
                // When it fails the statement returns nothing; when it holds every discussion post of the board is a post a record names, so the IN list is exactly the moderated posts.
                ReadClause.PayloadMember.BoardStreams => (
                    // A LATERAL join (one probe of the stream's key per post, a nested loop whatever the planner thinks the board holds; OFFSET 0 keeps the planner from pulling the subquery up into a hash join over the whole log) and not an IN list.
                    $"SELECT x.* FROM {table} e CROSS JOIN LATERAL (SELECT {columns} FROM {table} s WHERE s.aggregate_id = e.aggregate_id AND s.seq > 0{(bounded ? " AND s.seq <= @bound" : string.Empty)} OFFSET 0) x "
                    + $"WHERE e.seq > 0{(bounded ? " AND e.seq <= @bound" : string.Empty)} AND e.event_type = '{PostProjector.PostAcceptedType}' AND md5(e.payload->>'board') = md5((@p)[1]) AND e.payload->>'board' = (@p)[1] AND e.payload->>'kind' IN ({DiscussionKinds}) "
                    + $"AND NOT EXISTS (SELECT 1 FROM {table} o WHERE o.seq > 0{(bounded ? " AND o.seq <= @bound" : string.Empty)} AND o.event_type = '{PostProjector.PostAcceptedType}' AND md5(o.payload->>'board') = md5((@p)[1]) AND o.payload->>'board' = (@p)[1] AND o.payload->>'kind' IN ({DiscussionKinds}) AND {NoRecordNames("o.aggregate_id", table, bounded)});",
                    Array("p", Storable(values))),
                ReadClause.PayloadMember.Ledger or ReadClause.PayloadMember.PostWindow or ReadClause.PayloadMember.AcceptWindow =>
                    throw new InvalidOperationException("The ledger and the windows are answered by their own statements, not by a row statement."),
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
            ids => (
                // The corrections of the named posts (errata G93): the posts of kind revision, by the named post's actor, whose prev is the named post's digest, one hop, and the whole stream of each, with the named posts' own rows (not their streams: those are the seeds' own, read by Aggregates).
                // The digests are made by the database as the md5 key of events_post_prev and compared by equality after it (a collision costs a row fetched and discarded). The key list is an initplan of unknown length, as the
                // md5 arms above: written as a join on the two values, the planner's estimate chose a sequential scan of the log (3,174 buffers against 146, measured on 13,000 events with 3,500 revisions).
                $"WITH o AS MATERIALIZED (SELECT payload->>'digest' AS d, actor_id AS a, aggregate_id AS aid FROM {table} WHERE seq > 0 AND event_type = '{PostProjector.PostAcceptedType}' AND aggregate_id = ANY(@p)), "
                + $"c AS MATERIALIZED (SELECT y.aggregate_id AS aid FROM {table} y WHERE y.seq > 0 AND y.event_type = '{PostProjector.PostAcceptedType}' AND y.payload->>'prev' IS NOT NULL "
                + $"AND md5(y.payload->>'prev') = ANY(ARRAY(SELECT md5(d) FROM o WHERE d IS NOT NULL)) AND y.payload->>'kind' = '{PostKinds.Wire(PostKind.Revision)}' AND EXISTS (SELECT 1 FROM o WHERE o.d = y.payload->>'prev' AND o.a = y.actor_id)) "
                + $"SELECT {columns} FROM {table} WHERE seq > 0 AND (aggregate_id = ANY(ARRAY(SELECT aid FROM c)) OR (event_type = '{PostProjector.PostAcceptedType}' AND aggregate_id = ANY(@p)));",
                Array("p", Storable(ids))),
            ids => (
                // The correction chain of the named posts (errata G93): one recursive statement, a UNION so that a prev cycle ends, over events_post_digest (the digest is server-made and 71 bytes: total and bounded, no md5 key).
                // From each post reached whose kind is revision, the posts whose digest is its prev and whose actor is its actor; then every stream of every post reached.
                $"WITH RECURSIVE chain(aid, prev, author, kind) AS (SELECT r.aggregate_id, r.payload->>'prev', r.actor_id, r.payload->>'kind' FROM {table} r WHERE r.seq > 0 AND r.event_type = '{PostProjector.PostAcceptedType}' AND r.aggregate_id = ANY(@p) "
                + $"UNION SELECT x.aggregate_id, x.payload->>'prev', x.actor_id, x.payload->>'kind' FROM chain c JOIN {table} x ON x.seq > 0 AND x.event_type = '{PostProjector.PostAcceptedType}' AND (x.payload->>'digest') = c.prev AND x.actor_id = c.author "
                + $"WHERE c.kind = '{PostKinds.Wire(PostKind.Revision)}' AND c.prev IS NOT NULL) "
                + $"SELECT {columns} FROM {table} WHERE seq > 0 AND aggregate_id = ANY(ARRAY(SELECT aid FROM chain));",
                Array("p", Storable(ids))),
            (board, limit) => (
                // The first `limit` discussion posts of the board that no moderation record names, in seq order, by events_post_board (md5 of the board, then seq) with an equality recheck, and for each candidate one probe of
                // events_moderation_subject (SB4): no list of the posts a record names is read or sent, so the cost is the board's moderated posts that precede the first unmoderated one and not the number of records. The kinds and the limit are constants of this text.
                $"{select}event_type = '{PostProjector.PostAcceptedType}' AND md5(payload->>'board') = md5((@p)[1]) AND payload->>'board' = (@p)[1] AND payload->>'kind' IN ({DiscussionKinds}) AND {NoRecordNames($"{table}.aggregate_id", table, bounded)} ORDER BY seq LIMIT {limit.ToString(System.Globalization.CultureInfo.InvariantCulture)};",
                Array("p", Storable([board]))),
            _ => throw new InvalidOperationException("A docs clause is run by PostgresDocsReader, not by a statement of this table."));
    }

    /// <summary>
    /// The parameters of <see cref="ReadClause.PayloadMember.OwnPosts"/>'s statement: the clause's kinds are the ones selected, and the statement is told the ones it leaves out (every other kind of the closed enumeration). The planner
    /// estimates a positive match of an unindexed expression at a few in a thousand, so a window asked for by the kinds the page holds is costed as a long walk of the author's range and given a bitmap scan of the
    /// author's whole history (measured, 514 buffers at 1,000 posts with 26 asked for); asked for as what it leaves out the filter is costed as passing nearly every row and the ordered scan is chosen (R9.92, Task 0c).
    /// </summary>
    private static string[] OwnPostsParameters(IReadOnlyList<string> values)
    {
        var selected = values[4].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var left = Enum.GetValues<PostKind>().Select(PostKinds.Wire).Where(k => !selected.Contains(k));
        return [values[0], values[1], values[2], values[3], string.Join(',', left), values[5]];
    }

    /// <summary>No <c>moderation.applied</c> row of the log (at or before the plan's bound, when it has one) names the aggregate <paramref name="aggregate"/>: one probe of <c>events_moderation_subject</c>.</summary>
    private static string NoRecordNames(string aggregate, string table, bool bounded) =>
        $"NOT EXISTS (SELECT 1 FROM {table} m WHERE m.aggregate_id = {aggregate} AND m.event_type = '{FlagProjector.ModerationAppliedType}' AND m.seq > 0{(bounded ? " AND m.seq <= @bound" : string.Empty)})";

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
    internal static async Task<LogSlice> ReadAsync(NpgsqlDataSource dataSource, string table, ReadPlan plan, ActaNodeDiagnostics? diagnostics, CancellationToken cancellationToken)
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
            long newestSeq;
            var bound = plan.Bound;
            await using (var high = new NpgsqlCommand(
                bound is null
                    ? $"SELECT COALESCE(max(seq), 0), COALESCE(max(seq), 0) FROM {table} WHERE seq > 0;"
                    : $"SELECT COALESCE(max(seq) FILTER (WHERE seq <= @bound), 0), COALESCE(max(seq), 0) FROM {table} WHERE seq > 0;",
                connection, transaction))
            {
                if (bound is { } limit) high.Parameters.Add(new NpgsqlParameter("bound", NpgsqlDbType.Bigint) { Value = limit });
                await using var highRead = await high.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await highRead.ReadAsync(cancellationToken).ConfigureAwait(false);
                highWater = highRead.GetInt64(0);
                newestSeq = highRead.GetInt64(1);
            }

            var chosen = new SortedDictionary<long, AppendedEvent>();
            var scope = new ScopeBuilder();
            var docs = new Dictionary<ReadClause, DocsResult>();
            var postures = new Dictionary<ReadClause, PostureResult>();
            var prefix = table[..^".events".Length] + ".";
            var outside = new Dictionary<ReadClause, OutsideResult>();

            async Task TakeAsync(ReadClause clause)
            {
                scope.Note(clause);
                if (clause.AsDocs() is { } request)
                {
                    // R11.119: the docs and the event rows they name are one snapshot, and the statement never decides moderation: it partitions the docs by asking the log in the same transaction (amendment 3, SB1), and is given the plan's bound
                    // for the moderation records it asks about, never the request's.
                    var planBound = bound;
                    if (bound is { } limit) request = request with { Bound = Math.Min(request.Bound ?? long.MaxValue, limit) };
                    var result = await PostgresDocsReader.RunAsync(connection, transaction, prefix, request, planBound, cancellationToken).ConfigureAwait(false);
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

                if (clause.AsPayload() is { } side && ReadClause.IsPostureSide(side.Member))
                {
                    postures[clause] = await RunPostureSideAsync(connection, transaction, table, prefix, side.Member, side.Values, highWater, cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (IsEmpty(clause))
                {
                    if (clause.AsBoardOutside() is not null) outside[clause] = new OutsideResult(null);
                    return;
                }

                var (sql, parameter) = Statement(clause, table, PostgresEventStore.SelectColumns, bound is not null);
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                if (parameter is not null) command.Parameters.Add(parameter);
                if (bound is { } rowBound) command.Parameters.Add(new NpgsqlParameter("bound", NpgsqlDbType.Bigint) { Value = rowBound });
                if (sql.Contains("@types", StringComparison.Ordinal)) command.Parameters.Add(Array("types", LifecycleTypes));

                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                string? firstOutside = null;
                var streams = clause.AsPayload() is { Member: ReadClause.PayloadMember.BoardStreams } ? new HashSet<string>(StringComparer.Ordinal) : null;
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var row = PostgresEventStore.MapRow(reader);
                    chosen[row.Seq.Value] = row;
                    firstOutside ??= row.AggregateId.Value;
                    streams?.Add(row.AggregateId.Value);
                }

                if (streams is not null) scope.NoteStreams(streams);

                // The board probe's own answer (SB3): the post no record names that the statement found, or none. It is the only fact a post of that board is served by construction.
                if (clause.AsBoardOutside() is not null) outside[clause] = new OutsideResult(firstOutside);
            }

            // Errata G89: the Acta of a page is read from the stored nodes of the plan's own snapshot. A log index (a rank) is looked up in acta_nodes one statement per call, for the rows not yet ranked; the nodes the
            // proofs name are read in one statement; and the leaf pass of before this stage is the fall-back for everything the nodes cannot answer, in the same transaction, counted and said.
            var nodesTable = prefix + "acta_nodes";
            var ranks = new Dictionary<long, long>();
            long? treeSize = null;
            var positionStatements = 0;
            var positionKeys = 0;
            var nodeStatements = 0;
            var leafPasses = 0;
            var keysRead = 0;
            string? fellBack = null;
            LeafRead? leafRead = null;
            Dictionary<long, long>? leafRanks = null;

            // An Acta route's plan (errata G91, R6.73) abandons the nodes and reads no leaf pass: its handler discards the slice and runs the whole-log handler it keeps, so a leaf pass here would be an O(n) read thrown away.
            var abandoned = false;

            async Task FallBackAsync(string reason)
            {
                if (leafRanks is not null || abandoned) return;
                fellBack = reason;
                diagnostics?.Report(ActaNodeNoticeKind.FellBack, reason);
                if (plan.WantsActaRoute)
                {
                    abandoned = true;
                    return;
                }

                var (read, seqs) = await ReadLeavesAsync(connection, transaction, table, highWater, cancellationToken).ConfigureAwait(false);
                leafRead = read;
                leafRanks = new Dictionary<long, long>(seqs.Length);
                for (var i = 0; i < seqs.Length; i++) leafRanks[seqs[i]] = i;
                leafPasses++;
            }

            // Ranks the rows chosen so far that are not ranked yet (and, the first time, the log's last row, whose rank is the tree size less one): one statement, or the leaf pass when the table cannot say.
            async Task EnsureRanksAsync()
            {
                if (leafRanks is not null || abandoned) return;
                var wanted = chosen.Keys.Where(seq => !ranks.ContainsKey(seq)).ToList();
                var needHighWater = treeSize is null && highWater > 0;
                if (needHighWater && !chosen.ContainsKey(highWater)) wanted.Add(highWater);
                if (treeSize is null && highWater == 0) treeSize = 0;
                if (wanted.Count == 0) return;

                await using var command = new NpgsqlCommand($"SELECT idx, seq FROM {nodesTable} WHERE level = 0 AND seq = ANY(@seqs);", connection, transaction);
                command.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = wanted.ToArray() });
                positionStatements++;
                positionKeys += wanted.Count;
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        ranks[reader.GetInt64(1)] = reader.GetInt64(0);
                }

                if (wanted.Any(seq => !ranks.ContainsKey(seq)))
                {
                    await FallBackAsync(needHighWater && !ranks.ContainsKey(highWater) ? "not-covered" : "position-missing").ConfigureAwait(false);
                    return;
                }

                if (needHighWater) treeSize = ranks[highWater] + 1;
            }

            long RankOf(long seq) => leafRanks is not null ? leafRanks[seq] : ranks[seq];
            IReadOnlyList<PositionedEvent> Positions() => [.. chosen.Values.Select(r => new PositionedEvent(RankOf(r.Seq.Value), r))];

            var snapshotEnd = EventSequence.From(highWater).Match(v => v, e => throw new InvalidOperationException($"Corrupt events.seq: {e.Title}"));

            if (!plan.ViewStages.IsEmpty)
            {
                // The search plan (errata G88, R11.113 (rev. 3)): a stage decides from the rows' indices and the docs, so each row chosen is ranked before the next stage runs, and each stage is handed what the stages before it read.
                if (!plan.WantsActa) throw new InvalidOperationException("A view plan asks for the Acta: the indices of its rows are decided before its last stage.");

                foreach (var stage in plan.ViewStages)
                {
                    await EnsureRanksAsync().ConfigureAwait(false);
                    var partial = new LogSlice(Positions(), snapshotEnd, scope.Build(chosen.Values), null, new Dictionary<ReadClause, DocsResult>(docs), outside: new Dictionary<ReadClause, OutsideResult>(outside));
                    foreach (var clause in stage(new StageView(partial)))
                        await TakeAsync(clause).ConfigureAwait(false);
                }
            }
            else
            {
                foreach (var stage in plan.Stages)
                    foreach (var clause in stage([.. chosen.Values]))
                        await TakeAsync(clause).ConfigureAwait(false);
            }

            if (plan.WantsActaRoute)
            {
                // errata G91, R6.73: an Acta route. The heads and keys are chosen; the rows are ranked (and the log's last row, for the tree size); the route says what it needs of the nodes from them; the row of each rank asked is fetched
                // here, in this snapshot, by the node table's rank and the row's primary key; the nodes are read in one statement and checked. Any reason to doubt abandons the read, counted, and the route serves today's answer.
                await EnsureRanksAsync().ConfigureAwait(false);
                if (diagnostics?.Between is { } afterPositions) await afterPositions("after-positions").ConfigureAwait(false);
                ActaRouteResult? route = null;
                var recomputedForRoute = 0;
                if (!abandoned)
                {
                    var asked = plan.ActaRoute!(Positions(), treeSize!.Value);
                    var wantedRanks = asked.RowRanks.Where(r => r >= 0 && r < treeSize!.Value).Distinct().ToArray();
                    if (wantedRanks.Length > 0)
                    {
                        var rankSeqs = new Dictionary<long, long>();
                        await using (var rankCommand = new NpgsqlCommand(RankStatement(nodesTable), connection, transaction))
                        {
                            rankCommand.Parameters.Add(new NpgsqlParameter("ranks", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = wantedRanks });
                            positionStatements++;
                            positionKeys += wantedRanks.Length;
                            await using var rankReader = await rankCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                            while (await rankReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                                rankSeqs[rankReader.GetInt64(0)] = rankReader.GetInt64(1);
                        }

                        if (rankSeqs.Count != wantedRanks.Length) await FallBackAsync("position-missing").ConfigureAwait(false);
                        else
                        {
                            await using var rowCommand = new NpgsqlCommand(RowStatement(table), connection, transaction);
                            rowCommand.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rankSeqs.Values.ToArray() });
                            await using var rowReader = await rowCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                            while (await rowReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            {
                                var rankRow = PostgresEventStore.MapRow(rowReader);
                                chosen[rankRow.Seq.Value] = rankRow;
                                ranks[rankRow.Seq.Value] = rankSeqs.First(kv => kv.Value == rankRow.Seq.Value).Key;
                            }

                            if (rankSeqs.Values.Any(seq => !chosen.ContainsKey(seq))) await FallBackAsync("position-missing").ConfigureAwait(false);
                        }
                    }

                    if (diagnostics?.Between is { } afterRows) await afterRows("after-rows").ConfigureAwait(false);

                    if (!abandoned)
                    {
                        var request = ActaNodeRequest.ForAsk(Positions(), treeSize!.Value, asked);
                        if (request is null || request.Keys.Count == 0)
                        {
                            // A head row the fold cannot read (the route fails with the fold's own error before it serves anything), or nothing to prove: no node is read.
                            route = ActaRouteResult.Of(treeSize!.Value);
                        }
                        else
                        {
                            var fetched = await ReadNodesAsync(connection, transaction, nodesTable, table, request.Keys, cancellationToken).ConfigureAwait(false);
                            nodeStatements++;
                            keysRead = request.Keys.Count;
                            if (diagnostics?.Between is { } afterNodes) await afterNodes("after-nodes").ConfigureAwait(false);
                            var assembly = request.Assemble(fetched);
                            recomputedForRoute = assembly.LeavesRecomputed;
                            if (assembly.Route is { } assembledRoute) route = assembledRoute;
                            else
                            {
                                if (assembly.FailedBecause == "check-failed:head-root") diagnostics?.Report(ActaNodeNoticeKind.HeadDisagrees, "head-root");
                                await FallBackAsync(assembly.FailedBecause ?? "node-missing").ConfigureAwait(false);
                            }
                        }
                    }
                }

                var routeRows = abandoned ? [] : Positions();
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new LogSlice(routeRows, snapshotEnd, scope.Build(chosen.Values), null, docs, null, new ActaReadReport
                {
                    PositionStatements = positionStatements,
                    PositionKeys = positionKeys,
                    RowsRanked = chosen.Count,
                    NodeStatements = nodeStatements,
                    LeafPasses = 0,
                    NodesFellBack = abandoned ? 1 : 0,
                    FallbackReason = fellBack,
                    KeysRead = keysRead,
                    ProofsServed = route?.Proofs.Count ?? 0,
                    LeavesRecomputed = recomputedForRoute,
                }, route: abandoned ? null : route, outside: outside);
            }

            if (!plan.WantsActa)
            {
                var plain = await Positioned(chosen.Values, connection, transaction, table, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new LogSlice(plain, snapshotEnd, scope.Build(chosen.Values), null, docs, newest: EventSequence.From(newestSeq).Match(v => v, e => throw new InvalidOperationException($"Corrupt events.seq: {e.Title}")), postures: postures, outside: outside);
            }

            await EnsureRanksAsync().ConfigureAwait(false);
            ActaProofs? proofs = null;
            var recomputed = 0;
            if (leafRanks is null)
            {
                var positioned = Positions();
                var partial = new LogSlice(positioned, snapshotEnd, scope.Build(chosen.Values), null, docs, outside: outside);
                var request = ActaNodeRequest.For(positioned, treeSize!.Value, plan.ActaRendered!(partial));
                if (request is null || request.Keys.Count == 0)
                {
                    // A head row the fold cannot read (the page carries no proof, PageActa.Of says so), or nothing to prove: no node is read.
                    proofs = new ActaProofs(treeSize.Value, ImmutableDictionary<(long, long), InclusionProof>.Empty);
                }
                else
                {
                    var fetched = await ReadNodesAsync(connection, transaction, nodesTable, table, request.Keys, cancellationToken).ConfigureAwait(false);
                    nodeStatements++;
                    keysRead = request.Keys.Count;
                    var assembly = request.Assemble(fetched);
                    recomputed = assembly.LeavesRecomputed;
                    if (assembly.Proofs is { } assembled) proofs = assembled;
                    else
                    {
                        if (assembly.FailedBecause == "check-failed:head-root") diagnostics?.Report(ActaNodeNoticeKind.HeadDisagrees, "head-root");
                        await FallBackAsync(assembly.FailedBecause ?? "node-missing").ConfigureAwait(false);
                    }
                }
            }

            if (leafRanks is not null)
            {
                // The fall-back: the leaf pass answers as before G89, and the rows' indices are its own.
                var rows = Positions();
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new LogSlice(rows, snapshotEnd, scope.Build(chosen.Values), leafRead, docs, null, new ActaReadReport
                {
                    PositionStatements = positionStatements,
                    PositionKeys = positionKeys,
                    RowsRanked = chosen.Count,
                    NodeStatements = nodeStatements,
                    LeafPasses = leafPasses,
                    NodesFellBack = 1,
                    FallbackReason = fellBack,
                    KeysRead = keysRead,
                    LeavesRecomputed = leafRead?.Recomputed ?? 0,
                }, outside: outside);
            }

            var final = Positions();
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new LogSlice(final, snapshotEnd, scope.Build(chosen.Values), null, docs, proofs, new ActaReadReport
            {
                PositionStatements = positionStatements,
                PositionKeys = positionKeys,
                RowsRanked = chosen.Count,
                NodeStatements = nodeStatements,
                LeafPasses = 0,
                KeysRead = keysRead,
                ProofsServed = proofs!.Proofs.Count,
                LeavesRecomputed = recomputed,
            }, outside: outside);
        }
        catch (Exception e) when (PostgresStoreFaults.IsStoreFault(e, cancellationToken))
        {
            // R11.71: a fault of the store is thrown, never returned as an empty slice.
            throw PostgresStoreFaults.Unreadable(e);
        }
    }

    /// <summary>
    /// The perfect nodes <paramref name="keys"/> name, in one statement over the primary key (index-only on <c>acta_nodes_pkey</c>), with, for a leaf, the row's <c>seq</c> and the column <c>events.leaf_hash</c> read beside it
    /// (index-only on <c>events_seq_leaf_hash</c>): the checks of R6.71 need both. A key the table does not hold is absent from the answer and never invented.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table names computed once in the store's constructor.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<Dictionary<(int Level, long Index), StoredNode>> ReadNodesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string nodesTable, string eventsTable, IReadOnlyList<(int Level, long Index)> keys, CancellationToken cancellationToken)
    {
        // The planner prices a random page as an expensive one and, for a few hundred keys over a table of tens of thousands of rows, chose a hash join over a sequential scan of the whole table (measured at 25,000 events: 4.8 ms,
        // against 0.4 ms by the primary key). The statement is made for the index and the table grows with the log, so this transaction's last statement says so (SET LOCAL ends with it); it changes no result.
        await using var command = new NpgsqlCommand("SET LOCAL enable_seqscan = off; " + NodeStatement(nodesTable, eventsTable), connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("levels", NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = keys.Select(k => (short)k.Level).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("idxs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = keys.Select(k => k.Index).ToArray() });

        var fetched = new Dictionary<(int, long), StoredNode>(keys.Count);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        // The SET answers no row and may or may not be a result set of its own; the rows are the SELECT's, wherever the reader finds them.
        do
        {
            while (reader.FieldCount == 5 && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var hash = await reader.GetFieldValueAsync<byte[]>(2, cancellationToken).ConfigureAwait(false);
                long? seq = await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt64(3);
                ImmutableArray<byte>? column = null;
                if (!await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false))
                {
                    var bytes = await reader.GetFieldValueAsync<byte[]>(4, cancellationToken).ConfigureAwait(false);
                    if (bytes.Length == MerkleTree.HashLength) column = [.. bytes];
                }

                fetched[(reader.GetInt16(0), reader.GetInt64(1))] = new StoredNode([.. hash], seq, column);
            }
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

        return fetched;
    }

    /// <summary>The statement the nodes are read by (errata G89): the keys joined to the primary key, and each leaf's column read beside it by <c>events_seq_leaf_hash</c>. The tests read the planner's plan for it.</summary>
    internal static string NodeStatement(string nodesTable, string eventsTable) =>
        $"SELECT n.level, n.idx, n.hash, n.seq, e.leaf_hash FROM unnest(@levels, @idxs) AS k(level, idx) JOIN {nodesTable} n ON n.level = k.level AND n.idx = k.idx LEFT JOIN {eventsTable} e ON n.level = 0 AND e.seq = n.seq AND e.seq > 0;";

    /// <summary>An Acta route's rank to its <c>seq</c> (errata G91): one lookup by the primary key of <c>acta_nodes</c> at level 0. The tests read the planner's plan for it.</summary>
    internal static string RankStatement(string nodesTable) => $"SELECT idx, seq FROM {nodesTable} WHERE level = 0 AND idx = ANY(@ranks);";

    /// <summary>An Acta route's row by its <c>seq</c> (errata G91): <c>events</c>' primary key. The tests read the planner's plan for it.</summary>
    internal static string RowStatement(string table) => $"SELECT {PostgresEventStore.SelectColumns} FROM {table} WHERE seq > 0 AND seq = ANY(@seqs);";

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


    /// <summary>
    /// The ledger and the windows (errata G94, R11.125), each by one statement in the plan's own transaction. The ledger covers the log when the greatest cursor seq is the snapshot's greatest <c>seq</c> (both empty also covers); it is
    /// then the agent's latest row by the primary key (index-only). A window is the stored instants of the actor's rows after the bound, by the actor-and-instant index, with md5 of the actor and an equality recheck; no payload is read.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the schema prefix computed once from the store's constructor and constants of this file; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    private static async Task<PostureResult> RunPostureSideAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string prefix, ReadClause.PayloadMember member, IReadOnlyList<string> values, long highWater, CancellationToken cancellationToken)
    {
        var actor = values[0];
        if (Storable([actor]).Length == 0)
        {
            // An identifier no row can hold has no row: the answer is the empty one, and the ledger (which covers the log for it) says so.
            return member == ReadClause.PayloadMember.Ledger ? new PostureResult(true) : new PostureResult(true, Instants: []);
        }

        if (member == ReadClause.PayloadMember.Ledger)
        {
            long? cursor;
            await using (var cursorCommand = new NpgsqlCommand($"SELECT max(seq) FROM {prefix}agent_posture_cursor;", connection, transaction))
            {
                var scalar = await cursorCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                cursor = scalar is long value ? value : null;
            }

            if ((cursor ?? 0) != highWater) return new PostureResult(false);

            await using var latest = new NpgsqlCommand(LedgerStatement(prefix), connection, transaction);
            latest.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = actor });
            await using var row = await latest.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await row.ReadAsync(cancellationToken).ConfigureAwait(false) ? new PostureResult(true, row.GetInt32(0), row.GetInt32(1)) : new PostureResult(true);
        }

        var type = member == ReadClause.PayloadMember.PostWindow ? PostProjector.PostAcceptedType : AcceptanceProjector.AnswerAcceptedType;
        await using var window = new NpgsqlCommand(WindowStatement(table, type), connection, transaction);
        window.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = actor });
        window.Parameters.Add(new NpgsqlParameter("since", NpgsqlDbType.TimestampTz) { Value = ReadClause.SinceOf(values) });
        var instants = ImmutableArray.CreateBuilder<DateTimeOffset>();
        await using var instantsRead = await window.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await instantsRead.ReadAsync(cancellationToken).ConfigureAwait(false))
            instants.Add(await instantsRead.GetFieldValueAsync<DateTimeOffset>(0, cancellationToken).ConfigureAwait(false));

        return new PostureResult(true, Instants: instants.ToImmutable());
    }

    /// <summary>The agent's latest ledger row, by the ledger's primary key (errata G94): the statement <see cref="RunPostureSideAsync"/> runs, named so a plan probe reads the text the Forum runs.</summary>
    internal static string LedgerStatement(string prefix) => $"SELECT questions_asked, accepted_answers FROM {prefix}agent_posture WHERE agent_id = @a ORDER BY seq DESC LIMIT 1;";

    /// <summary>The stored instants of an actor's rows of one type after a bound (errata G94): the statement <see cref="RunPostureSideAsync"/> runs, named for the same reason.</summary>
    internal static string WindowStatement(string table, string type) =>
        $"SELECT server_ts FROM {table} WHERE seq > 0 AND event_type = '{type}' AND md5(actor_id) = md5(@a) AND actor_id = @a AND server_ts > @since ORDER BY server_ts;";

    private static bool IsEmpty(ReadClause clause) => clause.Match(
        ids => ids.Count == 0,
        () => false,
        actors => actors.Count == 0,
        _ => false,
        (member, values) => member is ReadClause.PayloadMember.Parent or ReadClause.PayloadMember.Board or ReadClause.PayloadMember.Prev or ReadClause.PayloadMember.ModeratedAuthor or ReadClause.PayloadMember.QuestionAuthor or ReadClause.PayloadMember.FindingAuthor or ReadClause.PayloadMember.OwnPosts or ReadClause.PayloadMember.BoardStreams ? Storable(values.Take(1)).Length == 0 : values.Count == 0,
        ids => ids.Count == 0,
        () => false,
        _ => false,
        roots => Storable(roots).Length == 0,
        () => false,
        ids => Storable(ids).Length == 0,
        ids => Storable(ids).Length == 0,
        (board, _) => Storable([board]).Length == 0,
        _ => false);

    private static NpgsqlParameter Text(string name, string value) => new(name, NpgsqlDbType.Text) { Value = value };

    private static NpgsqlParameter Array(string name, IEnumerable<string> values) => new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
