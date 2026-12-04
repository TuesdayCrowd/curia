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

    /// <summary>Runs <paramref name="request"/> in the plan's transaction: the first statement and, only when the rows it fetched cannot give <see cref="DocsPartition.Depth"/> distinct digests, the exact second one.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the schema prefix computed once in the store's constructor and constants of this file; every value is a bound parameter.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<DocsResult> RunAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string prefix, DocsRequest request, IReadOnlyList<string> subjects, CancellationToken cancellationToken)
    {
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

    /// <summary>The ids of every <c>moderation.applied</c> row (<c>ModerationSubjects</c>' own statement), read in the plan's transaction.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The only interpolated text is the table name computed once in the store's constructor.")]
    [SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "`await using`'s compiler-generated DisposeAsync awaits have no call site to attach one to.")]
    internal static async Task<string[]> SubjectsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT aggregate_id FROM {table} WHERE seq > 0 AND event_type = 'moderation.applied';", connection, transaction);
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
