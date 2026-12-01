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

    /// <summary>The statement for <paramref name="request"/> and the parameters it binds; null when the request names a value no doc can hold (it matches nothing, so no statement is run).</summary>
    internal static (string Sql, List<NpgsqlParameter> Parameters)? Statement(string prefix, DocsRequest request, IReadOnlyList<string> subjects, bool exact)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(subjects);

        var docs = prefix + "search_docs";
        var terms = prefix + "search_terms";
        var parameters = new List<NpgsqlParameter> { Param("v", NpgsqlDbType.Smallint, request.Rules.Version), Array("subjects", subjects.Where(IsStorable)) };
        if (Filter(request, parameters) is not { } filter) return null;

        const string named = "WITH nd AS MATERIALIZED (SELECT DISTINCT digest FROM {0} WHERE index_version = @v AND post_id = ANY(@subjects))";
        var preface = string.Format(CultureInfo.InvariantCulture, named, docs);
        var fetch = DocsPartition.UnnamedFetch.ToString(CultureInfo.InvariantCulture);
        var depth = DocsPartition.Depth.ToString(CultureInfo.InvariantCulture);

        if (request.Terms is { } score)
        {
            if (score.TitleAndBody.IsEmpty && score.Tags.IsEmpty) return null;
            parameters.Add(Array("tk", score.TitleAndBody.Select(t => t.Key)));
            parameters.Add(new NpgsqlParameter("tm", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = score.TitleAndBody.Select(t => t.Multiplicity).ToArray() });
            parameters.Add(Array("gk", score.Tags.Select(t => t.Key)));
            parameters.Add(new NpgsqlParameter("gm", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = score.Tags.Select(t => t.Multiplicity).ToArray() });
            parameters.Add(Array("allkeys", score.TitleAndBody.Select(t => t.Key).Concat(score.Tags.Select(t => t.Key)).Distinct(StringComparer.Ordinal)));

            // The postings of the terms once (MATERIALIZED); each arm reads its own columns and its own key map, so a tag 2024 and the token 2024, which share one row, are not counted twice.
            var cte =
                $"{preface}, hits AS MATERIALIZED (SELECT t.seq, COALESCE(tw.mult, 0)::bigint * t.title_tf AS ttl, COALESCE(tw.mult, 0)::bigint * t.body_tf AS bdy, COALESCE(gw.mult, 0)::bigint * t.tag_tf AS tag "
                + $"FROM {terms} t LEFT JOIN unnest(@tk, @tm) AS tw(key, mult) ON tw.key = t.term LEFT JOIN unnest(@gk, @gm) AS gw(key, mult) ON gw.key = t.term WHERE t.index_version = @v AND t.term = ANY(@allkeys)), "
                + "scored AS MATERIALIZED (SELECT seq, sum(ttl)::bigint AS ttl, sum(bdy)::bigint AS bdy, sum(tag)::bigint AS tag FROM hits GROUP BY seq), "
                + $"docs AS MATERIALIZED (SELECT {Columns}, s.ttl, s.bdy, s.tag, (5 * s.ttl + 3 * s.tag + s.bdy) AS score, (d.digest IN (SELECT digest FROM nd)) AS isnamed FROM scored s JOIN {docs} d ON d.seq = s.seq AND d.index_version = @v "
                + $"WHERE true{filter} AND (5 * s.ttl + 3 * s.tag + s.bdy) > 0) ";

            const string select = "seq, post_id, digest, board, kind, author, tags_folded, ttl, bdy, tag, score";
            var sql = exact
                ? cte + $"SELECT 0 AS side, {select} FROM (SELECT DISTINCT ON (digest) * FROM docs WHERE NOT isnamed ORDER BY digest, seq) x ORDER BY score DESC, seq LIMIT {depth}"
                : cte + $"(SELECT 0 AS side, {select} FROM docs WHERE NOT isnamed ORDER BY score DESC, seq LIMIT {fetch}) UNION ALL (SELECT 1 AS side, {select} FROM docs WHERE isnamed)";
            return (sql, parameters);
        }

        const string zeros = "d.seq, d.post_id, d.digest, d.board, d.kind, d.author, d.tags_folded, 0::bigint AS ttl, 0::bigint AS bdy, 0::bigint AS tag, 0::bigint AS score";
        var body = $"FROM {docs} d WHERE d.index_version = @v{filter}";
        var isNamed = "(d.digest IN (SELECT digest FROM nd))";
        string statement;
        if (!request.Ranked)
        {
            var limit = request.PlainLimit is { } plain ? " LIMIT " + plain.ToString(CultureInfo.InvariantCulture) : string.Empty;
            statement = $"{preface} (SELECT 0 AS side, {zeros} {body} AND NOT {isNamed} ORDER BY d.seq{limit}) UNION ALL (SELECT 1 AS side, {zeros} {body} AND {isNamed})";
        }
        else if (exact)
        {
            statement = $"{preface} SELECT 0 AS side, seq, post_id, digest, board, kind, author, tags_folded, ttl, bdy, tag, score FROM (SELECT DISTINCT ON (d.digest) {zeros} {body} AND NOT {isNamed} ORDER BY d.digest, d.seq) x ORDER BY seq LIMIT {depth}";
        }
        else
        {
            statement = $"{preface} (SELECT 0 AS side, {zeros} {body} AND NOT {isNamed} ORDER BY d.seq LIMIT {fetch}) UNION ALL (SELECT 1 AS side, {zeros} {body} AND {isNamed})";
        }

        return (statement, parameters);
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
        NpgsqlConnection connection, NpgsqlTransaction transaction, string prefix, DocsRequest request, IReadOnlyList<string> subjects, CancellationToken cancellationToken)
    {
        if (request.Aggregate is not null) return await AggregateAsync(connection, transaction, prefix, request, subjects, cancellationToken).ConfigureAwait(false);

        var first = Statement(prefix, request, subjects, exact: false);
        if (first is null) return new DocsResult([], [], false);

        var (unnamed, named) = await FetchAsync(connection, transaction, first.Value, cancellationToken).ConfigureAwait(false);
        if (!request.Ranked) return new DocsResult(unnamed, named, false);

        if (DocsPartition.Finish(unnamed) is { } finished) return new DocsResult(finished, named, false);

        var exact = Statement(prefix, request, subjects, exact: true)!.Value;
        var (second, _) = await FetchAsync(connection, transaction, exact, cancellationToken).ConfigureAwait(false);
        return new DocsResult(second, named, true);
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

    private static string NamedDigests(string docs) => $"WITH nd AS MATERIALIZED (SELECT DISTINCT digest FROM {docs} WHERE index_version = @v AND post_id = ANY(@subjects))";

    /// <summary>
    /// The statements of an aggregate docs clause (errata G87, seventh part, R11.122) over the same docs, the same filters (<see cref="Filter"/>) and the same partition as every docs statement: the unnamed docs counted and the named ones whole,
    /// each statement reading <c>search_docs</c> (and, for the boards' instants and the inbox's acceptances, the event rows its docs name or the acceptance rows: <c>events_pkey</c> or the type index). Returns the statements with the parameters
    /// they bind, one per piece of the answer, or null when the request names a value no doc can hold.
    /// </summary>
    internal static (string Counts, string Named, List<NpgsqlParameter> Parameters)? AggregateStatements(string prefix, DocsRequest request, IReadOnlyList<string> subjects)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(subjects);

        var docs = prefix + "search_docs";
        var events = prefix + "events";
        var parameters = new List<NpgsqlParameter> { Param("v", NpgsqlDbType.Smallint, request.Rules.Version), Array("subjects", subjects.Where(IsStorable)) };
        if (Filter(request, parameters) is not { } filter) return null;

        var preface = NamedDigests(docs);
        const string columns = "d.seq, d.post_id, d.digest, d.board, d.kind, d.author, d.tags_folded";
        const string isNamed = "(d.digest IN (SELECT digest FROM nd))";

        switch (request.Aggregate)
        {
            case BoardTallyRequest:
            {
                var boundOnUnnamed = request.Bound is null ? string.Empty : " AND u.seq <= @bound";
                var counts =
                    $"{preface}, u AS MATERIALIZED (SELECT d.seq, d.board, d.author FROM {docs} d WHERE d.index_version = @v{filter} AND NOT {isNamed}), "
                    + $"pairs AS MATERIALIZED (SELECT u.board, u.author, count(*) AS n, max(e.server_ts) AS ts FROM u JOIN {events} e ON e.seq = u.seq GROUP BY u.board, u.author) "
                    + "SELECT board, sum(n)::bigint, count(*)::bigint, max(ts) FROM pairs GROUP BY board;";
                var named =
                    $"{preface} SELECT {columns}, EXISTS (SELECT 1 FROM {docs} u WHERE u.index_version = @v AND md5(u.author) = md5(d.author) AND u.author = d.author AND u.board = d.board{boundOnUnnamed} AND NOT (u.digest IN (SELECT digest FROM nd))) "
                    + $"FROM {docs} d WHERE d.index_version = @v{filter} AND {isNamed} ORDER BY d.seq;";
                return (counts, named, parameters);
            }

            case InboxTallyRequest inbox:
            {
                if (!IsStorable(inbox.Reader)) return null;
                parameters.Add(Param("reader", NpgsqlDbType.Text, inbox.Reader));
                parameters.Add(Param("after", NpgsqlDbType.Bigint, inbox.After));
                parameters.Add(Param("lim", NpgsqlDbType.Integer, inbox.Limit));
                var common =
                    $"{preface}, res AS MATERIALIZED (SELECT DISTINCT payload->>'thread_root' AS root FROM {events} WHERE seq > 0 AND event_type = '{AcceptanceEventType}' AND jsonb_typeof(payload->'thread_root') = 'string' AND jsonb_typeof(payload->'answer_id') = 'string'), "
                    + $"q AS MATERIALIZED (SELECT {columns} FROM {docs} d WHERE d.index_version = @v AND d.kind = '{QuestionKind}'{filter} AND NOT EXISTS (SELECT 1 FROM res WHERE res.root = d.post_id)), "
                    + $"u AS MATERIALIZED (SELECT d.*, {Answered(events, "d")} AS ans FROM q d WHERE NOT (d.digest IN (SELECT digest FROM nd)))";
                var counts =
                    $"{common} SELECT count(*) FILTER (WHERE author = @reader)::bigint, count(*) FILTER (WHERE author <> @reader AND ans)::bigint, count(*) FILTER (WHERE author <> @reader AND NOT ans)::bigint, "
                    + "NULL::bigint, NULL::text, NULL::text, NULL::text, NULL::text, NULL::text, NULL::text[] FROM u "
                    + $"UNION ALL (SELECT NULL, NULL, NULL, seq, post_id, digest, board, kind, author, tags_folded FROM u WHERE author <> @reader AND NOT ans AND seq > @after ORDER BY seq LIMIT @lim);";
                var named = $"{common} SELECT seq, post_id, digest, board, kind, author, tags_folded, {Answered(events, "d")} FROM q d WHERE {isNamed} ORDER BY seq;";
                return (counts, named, parameters);
            }

            case BoardPageRequest paged:
            {
                // The filter carries the board (md5 equality with the exact recheck) and the bound; the page is the first Limit + 1 unnamed after the cursor's position, in seq order, and the named ones are whole.
                parameters.Add(Param("after", NpgsqlDbType.Bigint, paged.After));
                parameters.Add(Param("lim", NpgsqlDbType.Integer, paged.Limit + 1));
                var page = $"{preface} SELECT {columns} FROM {docs} d WHERE d.index_version = @v{filter} AND d.seq > @after AND NOT {isNamed} ORDER BY d.seq LIMIT @lim;";
                var named = $"{preface} SELECT {columns}, false FROM {docs} d WHERE d.index_version = @v{filter} AND {isNamed} ORDER BY d.seq;";
                return (page, named, parameters);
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
        NpgsqlConnection connection, NpgsqlTransaction transaction, string prefix, DocsRequest request, IReadOnlyList<string> subjects, CancellationToken cancellationToken)
    {
        if (AggregateStatements(prefix, request, subjects) is not { } statements)
            return new DocsResult([], [], false, request.Aggregate switch { InboxTallyRequest => new InboxTallyResult(0, 0, 0), BoardPageRequest => new BoardPageResult(), _ => new BoardTallyResult([], []) });

        NpgsqlCommand Command(string sql)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var parameter in statements.Parameters) command.Parameters.Add(Clone(parameter));
            return command;
        }

        DocRow Doc(NpgsqlDataReader row, int at, ImmutableArray<string> tags) =>
            new(row.GetInt64(at), row.GetString(at + 1), row.GetString(at + 2), row.GetString(at + 3), row.GetString(at + 4), row.GetString(at + 5), tags);

        var named = new List<ScoredDoc>();
        var seen = ImmutableHashSet.CreateBuilder<long>();
        await using (var command = Command(statements.Named))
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
                    continue;
                }

                var tags = ImmutableArray.Create(await reader.GetFieldValueAsync<string[]>(9, cancellationToken).ConfigureAwait(false));
                page.Add(new ScoredDoc(Doc(reader, 3, tags), 0, 0, 0, 0));
            }
        }

        page.Sort((a, b) => a.Doc.Seq.CompareTo(b.Doc.Seq));
        return new DocsResult([.. page], [.. named], false, new InboxTallyResult(own, answered, open, seen.ToImmutable()));
    }

    private static NpgsqlParameter Clone(NpgsqlParameter parameter) => new(parameter.ParameterName, parameter.NpgsqlDbType) { Value = parameter.Value };

    /// <summary>The ids of every <c>moderation.applied</c> row (<c>ModerationSubjects</c>' own statement), read in the plan's transaction.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name computed once in the store's constructor.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<string[]> SubjectsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, long? bound, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT aggregate_id FROM {table} WHERE seq > 0 AND event_type = 'moderation.applied'{(bound is null ? string.Empty : " AND seq <= @bound")};", connection, transaction);
        if (bound is { } limit) command.Parameters.Add(Param("bound", NpgsqlDbType.Bigint, limit));
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) ids.Add(reader.GetString(0));
        return [.. ids.Distinct(StringComparer.Ordinal)];
    }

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
