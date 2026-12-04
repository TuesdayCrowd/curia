using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Application.Reads;
using Npgsql;
using NpgsqlTypes;

namespace Curia.Infrastructure;

/// <summary>
/// The Postgres answer to a docs clause (errata G88, R9.81, R11.119): the statements over <c>search_docs</c> and <c>search_terms</c> that run in the plan's own transaction, so the docs and the event rows
/// they name are one snapshot. <b>A statement here never decides moderation</b>: it partitions the docs into those no moderation record names (nor any twin of one, which travel together) and those one does, and
/// the application decides the second kind from the plan's own moderation rows. Every statement names its index (the tests read the planner's own plan for each): the postings by <c>search_terms_pkey</c>, the docs by
/// <c>search_docs_pkey</c>, the filters by the board, author and digest indexes (md5 of the board and the author with an equality recheck, <c>db/0008</c>) and the GIN over the folded tags.
/// </summary>
internal static class PostgresDocsReader
{
    private const string Columns = "d.seq, d.post_id, d.digest, d.board, d.kind, d.author, d.tags_folded";

    /// <summary>
    /// Whether a doc whose digest is <paramref name="digest"/> is on the named side (SB1, amendment 3): some doc of that digest is a post a <c>moderation.applied</c> row names (twins travel together), asked of the log
    /// by a correlated probe of <c>events_moderation_subject</c> and never from a list of the ids moderation names, so what it reads does not grow with the number of records. <c>pbound</c> is the plan's bound and
    /// never the request's. Every statement keeps the literal event type so the partial index is usable.
    /// </summary>
    internal static string Named(string docs, string events, string digest, bool planBounded) =>
        $"EXISTS (SELECT 1 FROM {docs} t WHERE t.index_version = @v AND t.digest = {digest} AND EXISTS (SELECT 1 FROM {events} m WHERE m.aggregate_id = t.post_id AND m.event_type = 'moderation.applied' AND m.seq > 0{(planBounded ? " AND m.seq <= @pbound" : string.Empty)}))";

    private static NpgsqlParameter? PlanBound(long? planBound) => planBound is { } b ? Param("pbound", NpgsqlDbType.Bigint, b) : null;

    /// <summary>The statement for <paramref name="request"/> and the parameters it binds; null when the request names a value no doc can hold (it matches nothing, so no statement is run). <paramref name="exact"/> is the second statement of a ranked request.</summary>
    internal static (string Sql, List<NpgsqlParameter> Parameters)? Statement(string prefix, DocsRequest request, long? planBound, bool exact)
    {
        ArgumentNullException.ThrowIfNull(request);

        var docs = prefix + "search_docs";
        var terms = prefix + "search_terms";
        var events = prefix + "events";
        var parameters = new List<NpgsqlParameter> { Param("v", NpgsqlDbType.Smallint, request.Rules.Version) };
        if (PlanBound(planBound) is { } pb) parameters.Add(pb);
        if (Filter(request, parameters) is not { } filter) return null;

        var bounded = planBound is not null;
        string IsNamed(string alias) => Named(docs, events, alias + ".digest", bounded);
        var fetch = DocsPartition.UnnamedFetch.ToString(CultureInfo.InvariantCulture);
        var depth = DocsPartition.Depth.ToString(CultureInfo.InvariantCulture);

        string cte;
        const string select = "seq, post_id, digest, board, kind, author, tags_folded, ttl, bdy, tag, score";
        if (request.Terms is { } score)
        {
            if (score.TitleAndBody.IsEmpty && score.Tags.IsEmpty) return null;
            parameters.Add(Array("tk", score.TitleAndBody.Select(t => t.Key)));
            parameters.Add(new NpgsqlParameter("tm", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = score.TitleAndBody.Select(t => t.Multiplicity).ToArray() });
            parameters.Add(Array("gk", score.Tags.Select(t => t.Key)));
            parameters.Add(new NpgsqlParameter("gm", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = score.Tags.Select(t => t.Multiplicity).ToArray() });
            parameters.Add(Array("allkeys", score.TitleAndBody.Select(t => t.Key).Concat(score.Tags.Select(t => t.Key)).Distinct(StringComparer.Ordinal)));

            // The postings of the terms once (MATERIALIZED); each arm reads its own columns and its own key map, so a tag 2024 and the token 2024, which share one row, are not counted twice.
            cte =
                "WITH hits AS MATERIALIZED (SELECT t.seq, COALESCE(tw.mult, 0)::bigint * t.title_tf AS ttl, COALESCE(tw.mult, 0)::bigint * t.body_tf AS bdy, COALESCE(gw.mult, 0)::bigint * t.tag_tf AS tag "
                + $"FROM {terms} t LEFT JOIN unnest(@tk, @tm) AS tw(key, mult) ON tw.key = t.term LEFT JOIN unnest(@gk, @gm) AS gw(key, mult) ON gw.key = t.term WHERE t.index_version = @v AND t.term = ANY(@allkeys)), "
                + "scored AS MATERIALIZED (SELECT seq, sum(ttl)::bigint AS ttl, sum(bdy)::bigint AS bdy, sum(tag)::bigint AS tag FROM hits GROUP BY seq), "
                + $"docs AS MATERIALIZED (SELECT {Columns}, s.ttl, s.bdy, s.tag, (5 * s.ttl + 3 * s.tag + s.bdy) AS score FROM scored s JOIN {docs} d ON d.seq = s.seq AND d.index_version = @v "
                + $"WHERE true{filter} AND (5 * s.ttl + 3 * s.tag + s.bdy) > 0)";
        }
        else
        {
            cte = $"WITH docs AS MATERIALIZED (SELECT {Columns}, 0::bigint AS ttl, 0::bigint AS bdy, 0::bigint AS tag, 0::bigint AS score FROM {docs} d WHERE d.index_version = @v{filter})";
        }

        if (!request.Ranked)
        {
            // A plain read: the digests a vector channel asked for (at most CandidateDepth of them: every named doc of them is returned) or an existence probe (PlainLimit), whose named side is returned only when no unnamed doc matches.
            var limit = request.PlainLimit is { } plain ? " LIMIT " + plain.ToString(CultureInfo.InvariantCulture) : string.Empty;
            var only = request.PlainLimit is null ? string.Empty : " AND NOT EXISTS (SELECT 1 FROM docs u WHERE NOT " + IsNamed("u") + ")";
            return ($"{cte} (SELECT 0 AS side, {select} FROM docs x WHERE NOT {IsNamed("x")} ORDER BY seq{limit}) UNION ALL (SELECT 1 AS side, {select} FROM docs x WHERE {IsNamed("x")}{only})", parameters);
        }

        // A ranked request: the first UnnamedFetch unnamed rows by (score desc, seq asc), and the named docs that rank strictly before the last of them (the cut) when the statement returned that many; with fewer there is no cut.
        // The exact statement returns the first Depth distinct digests and cuts at the last of them.
        const string order = "score DESC, seq";
        string NamedCut(string cut) =>
            $"(SELECT 1 AS side, {select} FROM docs x WHERE {IsNamed("x")} AND (NOT EXISTS (SELECT 1 FROM {cut}) OR x.score > (SELECT score FROM {cut}) OR (x.score = (SELECT score FROM {cut}) AND x.seq < (SELECT seq FROM {cut}))))";

        if (exact)
        {
            return ($"{cte}, firsts AS MATERIALIZED (SELECT DISTINCT ON (digest) {select} FROM docs x WHERE NOT {IsNamed("x")} ORDER BY digest, seq), "
                + $"ranked AS MATERIALIZED (SELECT {select} FROM firsts ORDER BY {order} LIMIT {depth}), "
                + $"cut AS MATERIALIZED (SELECT score, seq FROM ranked ORDER BY {order} OFFSET {DocsPartition.Depth - 1} LIMIT 1) "
                + $"(SELECT 0 AS side, {select} FROM ranked ORDER BY {order}) UNION ALL {NamedCut("cut")}", parameters);
        }

        return ($"{cte}, un AS MATERIALIZED (SELECT {select} FROM docs x WHERE NOT {IsNamed("x")} ORDER BY {order} LIMIT {fetch}), "
            + $"cut AS MATERIALIZED (SELECT score, seq FROM un ORDER BY {order} OFFSET {DocsPartition.UnnamedFetch - 1} LIMIT 1) "
            + $"(SELECT 0 AS side, {select} FROM un ORDER BY {order}) UNION ALL {NamedCut("cut")}", parameters);
    }

    /// <summary>
    /// The predicate of <paramref name="request"/>'s bound, digests and filters over a docs row <c>d</c> (each as <c>" AND ..."</c>), binding its parameters; null when the request names a value no doc can hold, so that it matches nothing and no
    /// statement is run. Shared by every statement over the docs, so the filters have one SQL definition.
    /// </summary>
    private static string? Filter(DocsRequest request, List<NpgsqlParameter> parameters)
    {
        var filter = new StringBuilder();

        void And(string text) => filter.Append(" AND ").Append(text);

        if (request.Bound is { } bound)
        {
            parameters.Add(Param("bound", NpgsqlDbType.Bigint, bound));
            And("d.seq <= @bound");
        }

        if (request.Digests is { } digests)
        {
            var storable = digests.Where(IsStorable).ToArray();
            if (storable.Length == 0) return null;
            parameters.Add(Array("digests", storable));
            And("d.digest = ANY(@digests)");
        }

        var f = request.Filter;
        if (f.Board is { } board)
        {
            if (!IsStorable(board)) return null;
            parameters.Add(Param("board", NpgsqlDbType.Text, board));
            And("md5(d.board) = md5(@board) AND d.board = @board");
        }

        if (f.Author is { } author)
        {
            if (!IsStorable(author)) return null;
            parameters.Add(Param("author", NpgsqlDbType.Text, author));
            And("md5(d.author) = md5(@author) AND d.author = @author");
        }

        if (!f.KindWires.IsEmpty)
        {
            parameters.Add(Array("kinds", f.KindWires));
            And("d.kind = ANY(@kinds)");
        }

        if (!f.TagKeys.IsEmpty)
        {
            if (!f.TagKeys.All(IsStorable)) return null;
            parameters.Add(Array("tagkeys", f.TagKeys));
            And("d.tags_folded @> @tagkeys");
        }

        return filter.ToString();
    }

    /// <summary>Runs <paramref name="request"/> in the plan's transaction: the first statement and, only when the rows it fetched cannot give <see cref="DocsPartition.Depth"/> distinct digests, the exact second one.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the schema prefix computed once in the store's constructor and constants of this file; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<DocsResult> RunAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string prefix, DocsRequest request, long? planBound, CancellationToken cancellationToken)
    {
        if (request.Aggregate is not null) return await AggregateAsync(connection, transaction, prefix, request, planBound, cancellationToken).ConfigureAwait(false);

        var first = Statement(prefix, request, planBound, exact: false);
        if (first is null) return new DocsResult([], [], false);

        var (unnamed, named) = await FetchAsync(connection, transaction, first.Value, cancellationToken).ConfigureAwait(false);
        if (!request.Ranked) return new DocsResult(unnamed, named, false);

        if (DocsPartition.Finish(unnamed) is { } finished) return new DocsResult(finished, named, false);

        // The first statement's named side was cut at its own last unnamed row, which is earlier than the Depth-th distinct digest's: the exact statement returns both sides, the named one cut at the right row.
        var exact = Statement(prefix, request, planBound, exact: true)!.Value;
        var (second, secondNamed) = await FetchAsync(connection, transaction, exact, cancellationToken).ConfigureAwait(false);
        return new DocsResult(second, secondNamed, true);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statement text is built by Statement from constants and the schema prefix; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    private static async Task<(ImmutableArray<ScoredDoc> Unnamed, ImmutableArray<ScoredDoc> Named)> FetchAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, (string Sql, List<NpgsqlParameter> Parameters) statement, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(statement.Sql, connection, transaction);
        foreach (var parameter in statement.Parameters) command.Parameters.Add(parameter);

        var unnamed = new List<ScoredDoc>();
        var named = new List<ScoredDoc>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var doc = new DocRow(
                reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                [.. await reader.GetFieldValueAsync<string[]>(7, cancellationToken).ConfigureAwait(false)]);
            var scored = new ScoredDoc(doc, checked((int)reader.GetInt64(8)), checked((int)reader.GetInt64(9)), checked((int)reader.GetInt64(10)), checked((int)reader.GetInt64(11)));
            (reader.GetInt32(0) == 0 ? unnamed : named).Add(scored);
        }

        // The statement orders the unnamed side; the named side is every doc, in seq order for the caller.
        named.Sort((a, b) => a.Doc.Seq.CompareTo(b.Doc.Seq));
        return ([.. unnamed], [.. named]);
    }

    /// <summary>
    /// The statements of an aggregate docs clause (errata G87, seventh part, R11.122) over the same docs, the same filters (<see cref="Filter"/>) and the same partition as every docs statement: the unnamed docs counted and the named ones whole,
    /// each statement reading <c>search_docs</c> (and, for the boards' instants and the inbox's acceptances, the event rows its docs name or the acceptance rows: <c>events_pkey</c> or the type index). Returns the statements with the parameters
    /// they bind, one per piece of the answer, or null when the request names a value no doc can hold.
    /// </summary>
    internal static (string Counts, string Named, List<NpgsqlParameter> Parameters, string? Count, string? Names, string? Window)? AggregateStatements(string prefix, DocsRequest request, long? planBound)
    {
        ArgumentNullException.ThrowIfNull(request);

        var docs = prefix + "search_docs";
        var events = prefix + "events";
        var parameters = new List<NpgsqlParameter> { Param("v", NpgsqlDbType.Smallint, request.Rules.Version) };
        if (PlanBound(planBound) is { } pb) parameters.Add(pb);
        if (Filter(request, parameters) is not { } filter) return null;

        var bounded = planBound is not null;
        string IsNamed(string alias) => Named(docs, events, alias + ".digest", bounded);
        const string columns = "d.seq, d.post_id, d.digest, d.board, d.kind, d.author, d.tags_folded";
        var isNamed = IsNamed("d");
        var preface = string.Empty;

        switch (request.Aggregate)
        {
            case BoardTallyRequest tally:
            {
                var boundOnUnnamed = request.Bound is null ? string.Empty : " AND u.seq <= @bound";
                parameters.Add(Param("ceiling", NpgsqlDbType.Integer, tally.Ceiling));
                parameters.Add(Param("lim", NpgsqlDbType.Integer, tally.Limit + 1));
                parameters.Add(Param("nameafter", NpgsqlDbType.Text, tally.NameAfter is null ? DBNull.Value : tally.NameAfter));
                parameters.Add(Param("cut", NpgsqlDbType.Text, DBNull.Value));
                var counts =
                    $"WITH u AS MATERIALIZED (SELECT d.seq, d.board, d.author FROM {docs} d WHERE d.index_version = @v{filter} AND NOT {isNamed}), "
                    + $"pairs AS MATERIALIZED (SELECT u.board, u.author, count(*) AS n, max(e.server_ts) AS ts FROM u JOIN {events} e ON e.seq = u.seq GROUP BY u.board, u.author) "
                    + "SELECT board, sum(n)::bigint, count(*)::bigint, max(ts) FROM pairs GROUP BY board;";
                var named =
                    $"{preface} SELECT {columns}, EXISTS (SELECT 1 FROM {docs} u WHERE u.index_version = @v AND md5(u.author) = md5(d.author) AND u.author = d.author AND u.board = d.board{boundOnUnnamed} AND NOT {IsNamed("u")}) "
                    + $"FROM {docs} d WHERE d.index_version = @v{filter} AND {isNamed} ORDER BY d.seq;";

                // Errata G94, fourth part (R9.90): how many named discussion docs the request would have to decide (N), asked first; and, when N is over the ceiling, the three statements of the not-stated mode: the boards with an unnamed doc
                // after the name cursor in code-point order (COLLATE "C", UTF-8 bytes in a UTF8 database), and the named docs of the boards with none, in the name window (after, cut].
                var count = $"SELECT count(*)::bigint FROM {docs} d WHERE d.index_version = @v{filter} AND {isNamed};";
                const string AfterName = "(@nameafter::text IS NULL OR d.board COLLATE \"C\" > @nameafter::text COLLATE \"C\")";
                var names =
                    $"SELECT d.board COLLATE \"C\" AS board FROM {docs} d WHERE d.index_version = @v{filter} AND {AfterName} AND NOT {isNamed} GROUP BY d.board COLLATE \"C\" ORDER BY 1 LIMIT @lim;";
                var window =
                    $"SELECT {columns}, false FROM {docs} d WHERE d.index_version = @v{filter} AND {AfterName} AND (@cut::text IS NULL OR d.board COLLATE \"C\" <= @cut::text COLLATE \"C\") AND {isNamed} "
                    + $"AND NOT EXISTS (SELECT 1 FROM {docs} u WHERE u.index_version = @v AND md5(u.board) = md5(d.board) AND u.board = d.board{boundOnUnnamed} AND NOT {IsNamed("u")}) ORDER BY d.seq;";
                return (counts, named, parameters, count, names, window);
            }

            case InboxTallyRequest inbox:
            {
                if (!IsStorable(inbox.Reader)) return null;
                parameters.Add(Param("reader", NpgsqlDbType.Text, inbox.Reader));
                parameters.Add(Param("after", NpgsqlDbType.Bigint, inbox.After));
                parameters.Add(Param("lim", NpgsqlDbType.Integer, inbox.Limit));
                parameters.Add(Param("ceiling", NpgsqlDbType.Integer, inbox.Ceiling));
                // nd is over the digests of q alone (the unresolved questions the filters select): a twin that is resolved is not in q and still names the digest, so the probe is by digest over every doc of it. O(Q) probes of events_moderation_subject, no term in the number of records.
                var common =
                    $"WITH res AS MATERIALIZED (SELECT DISTINCT payload->>'thread_root' AS root FROM {events} WHERE seq > 0 AND event_type = '{AcceptanceEventType}' AND jsonb_typeof(payload->'thread_root') = 'string' AND jsonb_typeof(payload->'answer_id') = 'string'), "
                    + $"q AS MATERIALIZED (SELECT {columns} FROM {docs} d WHERE d.index_version = @v AND d.kind = '{QuestionKind}'{filter} AND NOT EXISTS (SELECT 1 FROM res WHERE res.root = d.post_id)), "
                    + $"nd AS MATERIALIZED (SELECT qd.digest FROM (SELECT DISTINCT digest FROM q) qd WHERE {Named(docs, events, "qd.digest", bounded)}), "
                    + $"u AS MATERIALIZED (SELECT d.*, {Answered(events, "d")} AS ans FROM q d WHERE NOT (d.digest IN (SELECT digest FROM nd))), "
                    // Errata G94, fourth part (R9.89): N, the named docs of q, which the counts row reports and the named statement compares with the ceiling.
                    + "nc AS MATERIALIZED (SELECT count(*) AS n FROM q WHERE q.digest IN (SELECT digest FROM nd))";
                var counts =
                    $"{common} SELECT count(*) FILTER (WHERE author = @reader)::bigint, count(*) FILTER (WHERE author <> @reader AND ans)::bigint, count(*) FILTER (WHERE author <> @reader AND NOT ans)::bigint, "
                    + "NULL::bigint, NULL::text, NULL::text, NULL::text, NULL::text, NULL::text, NULL::text[], (SELECT n FROM nc) FROM u "
                    + $"UNION ALL (SELECT NULL, NULL, NULL, seq, post_id, digest, board, kind, author, tags_folded, NULL FROM u WHERE author <> @reader AND NOT ans AND seq > @after ORDER BY seq LIMIT @lim);";

                // Over the ceiling only the named docs of the page's window come back: after the cursor, not the reader's own, not answered, and no later than the last unnamed row when the page is full (a named doc past it has a full page of unnamed
                // docs before it). The window is decided in the statement, so the application never holds a named doc it will not decide (a count of 17 microseconds a row on the wire).
                var named =
                    $"{common}, pg AS MATERIALIZED (SELECT seq FROM u WHERE author <> @reader AND NOT ans AND seq > @after ORDER BY seq LIMIT @lim), "
                    + "cut AS MATERIALIZED (SELECT CASE WHEN count(*) = @lim THEN max(seq) END AS seq FROM pg) "
                    + $"SELECT seq, post_id, digest, board, kind, author, tags_folded, {Answered(events, "d")} FROM q d WHERE d.digest IN (SELECT digest FROM nd) "
                    + $"AND ((SELECT n FROM nc) <= @ceiling OR (d.seq > @after AND d.author <> @reader AND (d.seq <= (SELECT seq FROM cut) OR (SELECT seq FROM cut) IS NULL) AND NOT {Answered(events, "d")})) ORDER BY seq;";
                return (counts, named, parameters, null, null, null);
            }

            case BoardPageRequest paged:
            {
                // The filter carries the board (md5 equality with the exact recheck) and the bound; the page is the first Limit + 1 unnamed after the cursor's position, in seq order, and the named ones are whole.
                parameters.Add(Param("after", NpgsqlDbType.Bigint, paged.After));
                parameters.Add(Param("lim", NpgsqlDbType.Integer, paged.Limit + 1));
                var page = $"{preface} SELECT {columns} FROM {docs} d WHERE d.index_version = @v{filter} AND d.seq > @after AND NOT {isNamed} ORDER BY d.seq LIMIT @lim;";
                // Errata G94, fourth part: the named docs of the window, (after, cut], cut being the seq of the Limit + 1-th unnamed doc when there is one.
                var named =
                    $"WITH pg AS MATERIALIZED (SELECT d.seq FROM {docs} d WHERE d.index_version = @v{filter} AND d.seq > @after AND NOT {isNamed} ORDER BY d.seq LIMIT @lim), "
                    + "cut AS MATERIALIZED (SELECT CASE WHEN count(*) = @lim THEN max(seq) END AS seq FROM pg) "
                    + $"SELECT {columns}, false FROM {docs} d WHERE d.index_version = @v{filter} AND d.seq > @after AND {isNamed} AND (d.seq <= (SELECT seq FROM cut) OR (SELECT seq FROM cut) IS NULL) ORDER BY d.seq;";
                return (page, named, parameters, null, null, null);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.Aggregate, "Not an aggregate docs request this build names");
        }
    }

    /// <summary>
    /// Whether the reader has an answer to the question the row <paramref name="q"/> is (errata G94, B5.3): an anti-join over the reader's own answers by their parent, by <c>events_post_answer_parent</c> (md5 of the answer's author and of its
    /// parent, db/0011) with both equalities as the recheck. A revision of an answer is not an answer; a withheld answer is still an answer. What it reads is the answers to this one question, and nothing grows with the reader's answers.
    /// </summary>
    internal static string Answered(string events, string q) =>
        $"EXISTS (SELECT 1 FROM {events} a WHERE a.seq > 0 AND a.event_type = 'post.accepted' AND a.payload->>'kind' = 'answer' AND a.payload->>'parent' IS NOT NULL AND md5(a.actor_id) = md5(@reader) AND md5(a.payload->>'parent') = md5({q}.post_id) AND a.actor_id = @reader AND a.payload->>'parent' = {q}.post_id)";

    private const string AcceptanceEventType = "answer.accepted";
    private const string QuestionKind = "question";

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statement texts are built by AggregateStatements from constants and the schema prefix; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    private static async Task<DocsResult> AggregateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string prefix, DocsRequest request, long? planBound, CancellationToken cancellationToken)
    {
        if (AggregateStatements(prefix, request, planBound) is not { } statements)
            return new DocsResult([], [], false, request.Aggregate switch { InboxTallyRequest => new InboxTallyResult(0, 0, 0), BoardPageRequest => new BoardPageResult(), _ => new BoardTallyResult([], []) });

        string? cutName = null;
        NpgsqlCommand Command(string sql)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var parameter in statements.Parameters) command.Parameters.Add(Clone(parameter));
            if (cutName is not null && command.Parameters.Contains("cut")) command.Parameters["cut"].Value = cutName;
            return command;
        }

        DocRow Doc(NpgsqlDataReader row, int at, ImmutableArray<string> tags) =>
            new(row.GetInt64(at), row.GetString(at + 1), row.GetString(at + 2), row.GetString(at + 3), row.GetString(at + 4), row.GetString(at + 5), tags);

        // The list of boards asks first how many named docs it would have to decide (errata G94, fourth part): over the ceiling it is the not-stated mode and its own two statements run.
        var names = ImmutableArray<string>.Empty;
        var boardsStated = true;
        if (request.Aggregate is BoardTallyRequest tallied)
        {
            await using var counting = Command(statements.Count!);
            var total = (long)(await counting.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
            boardsStated = total <= tallied.Ceiling;
            if (!boardsStated)
            {
                var found = new List<string>();
                await using (var byName = Command(statements.Names!))
                await using (var rows = await byName.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false)) found.Add(rows.GetString(0));
                }

                names = [.. found];
                cutName = found.Count == tallied.Limit + 1 ? found[^1] : null;
            }
        }

        var named = new List<ScoredDoc>();
        var seen = ImmutableHashSet.CreateBuilder<long>();
        await using (var command = Command(boardsStated ? statements.Named : statements.Window!))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var tags = ImmutableArray.Create(await reader.GetFieldValueAsync<string[]>(6, cancellationToken).ConfigureAwait(false));
                var doc = Doc(reader, 0, tags);
                named.Add(new ScoredDoc(doc, 0, 0, 0, 0));
                if (reader.GetBoolean(7)) seen.Add(doc.Seq);
            }
        }

        if (request.Aggregate is BoardTallyRequest && !boardsStated)
            return new DocsResult([], [.. named], false, new BoardTallyResult([], [], false, names));

        if (request.Aggregate is BoardTallyRequest)
        {
            var boards = new List<BoardCount>();
            await using var command = Command(statements.Counts);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                boards.Add(new BoardCount(reader.GetString(0), checked((int)reader.GetInt64(1)), checked((int)reader.GetInt64(2)), await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken).ConfigureAwait(false)));

            boards.Sort((a, b) => string.CompareOrdinal(a.Board, b.Board));
            return new DocsResult([], [.. named], false, new BoardTallyResult([.. boards], seen.ToImmutable()));
        }

        if (request.Aggregate is BoardPageRequest)
        {
            var unnamed = new List<ScoredDoc>();
            await using var command = Command(statements.Counts);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var tags = ImmutableArray.Create(await reader.GetFieldValueAsync<string[]>(6, cancellationToken).ConfigureAwait(false));
                unnamed.Add(new ScoredDoc(Doc(reader, 0, tags), 0, 0, 0, 0));
            }

            return new DocsResult([.. unnamed], [.. named], false, new BoardPageResult());
        }

        int own = 0, answered = 0, open = 0;
        long namedCount = 0;
        var page = new List<ScoredDoc>();
        await using (var command = Command(statements.Counts))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
                {
                    own = checked((int)reader.GetInt64(0));
                    answered = checked((int)reader.GetInt64(1));
                    open = checked((int)reader.GetInt64(2));
                    namedCount = reader.GetInt64(10);
                    continue;
                }

                var tags = ImmutableArray.Create(await reader.GetFieldValueAsync<string[]>(9, cancellationToken).ConfigureAwait(false));
                page.Add(new ScoredDoc(Doc(reader, 3, tags), 0, 0, 0, 0));
            }
        }

        page.Sort((a, b) => a.Doc.Seq.CompareTo(b.Doc.Seq));
        return new DocsResult([.. page], [.. named], false, new InboxTallyResult(own, answered, open, seen.ToImmutable(), namedCount <= ((InboxTallyRequest)request.Aggregate!).Ceiling));
    }

    private static NpgsqlParameter Clone(NpgsqlParameter parameter) => new(parameter.ParameterName, parameter.NpgsqlDbType) { Value = parameter.Value };

    private static bool IsStorable(string value)
    {
        if (value.Contains('\0', StringComparison.Ordinal)) return false;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            else if (char.IsSurrogate(value[i])) return false;
        }

        return true;
    }

    private static NpgsqlParameter Param(string name, NpgsqlDbType type, object value) => new(name, type) { Value = value };

    private static NpgsqlParameter Array(string name, IEnumerable<string> values) => new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
