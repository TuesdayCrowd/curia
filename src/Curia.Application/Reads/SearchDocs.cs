using System.Collections.Immutable;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Search;

namespace Curia.Application.Reads;

/// <summary>The filters of R9.6 as a statement over the index's docs: what <see cref="LexicalSearch.Matches"/> asks of a post, the tags as the keys the index stores them under.</summary>
/// <param name="Board">Exactly as written, or null.</param>
/// <param name="KindWires">The wire names of the kinds, any of; empty is no criterion.</param>
/// <param name="TagKeys">Every named tag as <see cref="SearchIndex.Key"/> of its fold, distinct; the post must hold all of them.</param>
/// <param name="Author">Exactly as written, or null.</param>
public sealed record DocFilter(string? Board, ImmutableArray<string> KindWires, ImmutableArray<string> TagKeys, string? Author);

/// <summary>A query term as the keyword statement reads it: the key of the title and body arms, or of the tag arm, and how many times the query repeats it.</summary>
public sealed record TermWeight(string Key, int Multiplicity);

/// <summary>The terms of a keyword statement: the title and body arms read <see cref="TitleAndBody"/> and the tag arm reads <see cref="Tags"/> (a folded tag's key differs from the token's for some scalars).</summary>
public sealed record ScoreTerms(ImmutableArray<TermWeight> TitleAndBody, ImmutableArray<TermWeight> Tags);

/// <summary>
/// What a docs clause asks (errata G88, R9.81, R11.119): a keyword statement (<see cref="Terms"/> set), a listing (no terms, seq order, <see cref="Ranked"/>) or a plain read of docs (<see cref="Ranked"/> false),
/// with the filters, an optional <see cref="Bound"/> (<c>seq</c> at most) and optional <see cref="Digests"/> (any of). <see cref="Rules"/> is the reference reader's tag fold and the index version: the Postgres reader reads the version only.
/// When <see cref="Aggregate"/> is set the clause is one of the aggregate shapes of errata G87 (seventh part, R11.122): the same docs, the same filters and the same partition into the docs no moderation record names and those one does,
/// answered as counts and a page and not as every doc (<see cref="DocsAggregate"/>).
/// </summary>
public sealed record DocsRequest(
    DocFilter Filter,
    ScoreTerms? Terms,
    bool Ranked,
    ImmutableArray<string>? Digests,
    long? Bound,
    int? PlainLimit,
    SearchIndexRules Rules,
    DocsAggregateRequest? Aggregate = null);

/// <summary>One row of <c>search_docs</c>: no text, no instant, no <c>possible_duplicate</c>.</summary>
public sealed record DocRow(long Seq, string PostId, string Digest, string Board, string Kind, string Author, ImmutableArray<string> TagsFolded);

/// <summary>A doc with the counts its terms scored: the explanation of R9.8 and the score (5 title, 3 tag, 1 body), all counted with the query's repeats.</summary>
public sealed record ScoredDoc(DocRow Doc, int TitleMatches, int BodyMatches, int TagMatches, int Score);

/// <summary>
/// What a docs clause returned. <see cref="Unnamed"/> are docs no moderation record names (nor any twin of them), served by construction; <see cref="Named"/> are every doc a record or a twin names, which the caller decides
/// from the plan's own moderation rows. For a ranked request <see cref="Unnamed"/> holds at most <see cref="DocsPartition.Depth"/> docs of distinct digests, in the ranking's order; <see cref="SecondPass"/> says the exact
/// statement was needed (more than half of the fetched rows were twins of an earlier row).
/// </summary>
public sealed record DocsResult(ImmutableArray<ScoredDoc> Unnamed, ImmutableArray<ScoredDoc> Named, bool SecondPass, DocsAggregateResult? Aggregate = null);

/// <summary>The rules every adapter applies to what a docs statement fetched, so the reference and the database cannot differ about when a list is complete.</summary>
public static class DocsPartition
{
    /// <summary>How many distinct digests a ranked candidate list holds: the channel's depth (<see cref="HybridRanking.CandidateDepth"/>).</summary>
    public const int Depth = HybridRanking.CandidateDepth;

    /// <summary>
    /// How many unnamed rows the first statement fetches: twice the depth, so that a digest stored twice (a log from before R8.78) costs a second statement only when more than half of the fetched rows are twins.
    /// </summary>
    public const int UnnamedFetch = 2 * Depth;

    /// <summary>Walks <paramref name="fetched"/> keeping the first of each digest, in order.</summary>
    public static ImmutableArray<ScoredDoc> FirstOfEachDigest(IEnumerable<ScoredDoc> fetched)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. fetched.Where(d => seen.Add(d.Doc.Digest))];
    }

    /// <summary>
    /// Whether the unnamed rows fetched in order are enough to give the first <see cref="Depth"/> distinct digests: they hold that many, or the statement ran out of rows. Twins have one score and one verdict, so in
    /// the ranking's order the first occurrence of a digest is its lowest <c>seq</c>.
    /// </summary>
    public static bool IsComplete(ImmutableArray<ScoredDoc> fetched) => fetched.Length < UnnamedFetch || FirstOfEachDigest(fetched).Length >= Depth;

    /// <summary>
    /// The named docs that rank strictly before <paramref name="cut"/> in <c>(score desc, seq asc)</c> order, or all of them when there is no cut (amendment 3, C5). <paramref name="cut"/> is the last row the unnamed side
    /// returned when that side is full: the <see cref="UnnamedFetch"/>-th row of a complete first statement, the <see cref="Depth"/>-th distinct digest's first row of the exact one. A named doc ranking after it has, before it,
    /// at least <see cref="Depth"/> served docs of distinct digests, none of its digest (twins are wholly named or wholly unnamed), so it cannot enter the channel's first <see cref="Depth"/>.
    /// </summary>
    public static ImmutableArray<ScoredDoc> NamedBefore(IEnumerable<ScoredDoc> named, ScoredDoc? cut) =>
        [.. cut is null ? named : named.Where(d => d.Score > cut.Score || (d.Score == cut.Score && d.Doc.Seq < cut.Doc.Seq))];

    /// <summary>The unnamed side of a ranked request from the rows its first statement fetched, or null when the exact second statement is needed.</summary>
    public static ImmutableArray<ScoredDoc>? Finish(ImmutableArray<ScoredDoc> fetched) =>
        IsComplete(fetched) ? [.. FirstOfEachDigest(fetched).Take(Depth)] : null;
}

/// <summary>
/// The reference semantics of a docs clause (errata G88, R9.81): computed from the log's own rows with <see cref="SearchIndexRules.Index"/>, the one function that decides a row, and never from a table. It is what
/// the Postgres statements are held to, and the answer of the in-memory adapter.
/// </summary>
public static class DocsReference
{
    /// <summary>The aggregate ids of every <c>moderation.applied</c> row of <paramref name="log"/>.</summary>
    public static HashSet<string> ModerationSubjects(IReadOnlyList<AppendedEvent> log) =>
        new(log.Where(r => r.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.AggregateId.Value), StringComparer.Ordinal);

    /// <summary>Answers <paramref name="request"/> over <paramref name="log"/> (the whole log, from its start).</summary>
    public static DocsResult Run(IReadOnlyList<AppendedEvent> log, DocsRequest request)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(request);

        var subjects = ModerationSubjects(log);
        var indexed = new List<IndexedPost>();
        foreach (var row in log)
            if (request.Rules.Index(row) is { } post) indexed.Add(post);

        // Twins travel together: a doc is on the named side when its post is named or any doc of its digest is.
        var namedDigests = new HashSet<string>(indexed.Where(d => subjects.Contains(d.PostId)).Select(d => d.Digest), StringComparer.Ordinal);

        if (request.Aggregate is not null)
            return DocsAggregate.Run(log, request, [.. indexed.Where(p => Matches(p, request))], namedDigests);

        var scored = new List<ScoredDoc>();
        foreach (var post in indexed)
        {
            if (!Matches(post, request)) continue;

            var doc = new DocRow(post.Seq, post.PostId, post.Digest, post.Board, post.Kind, post.Author, post.TagsFolded);
            if (request.Terms is { } terms)
            {
                var byKey = post.Terms.ToDictionary(t => t.Key, StringComparer.Ordinal);
                long title = 0, body = 0, tag = 0;
                foreach (var t in terms.TitleAndBody)
                    if (byKey.TryGetValue(t.Key, out var row))
                    {
                        title += (long)t.Multiplicity * row.TitleTf;
                        body += (long)t.Multiplicity * row.BodyTf;
                    }

                foreach (var t in terms.Tags)
                    if (byKey.TryGetValue(t.Key, out var row))
                        tag += (long)t.Multiplicity * row.TagTf;

                var score = (5 * title) + (3 * tag) + body;
                if (score == 0) continue;

                scored.Add(new ScoredDoc(doc, checked((int)title), checked((int)body), checked((int)tag), checked((int)score)));
            }
            else
            {
                scored.Add(new ScoredDoc(doc, 0, 0, 0, 0));
            }
        }

        var ordered = scored.OrderByDescending(d => d.Score).ThenBy(d => d.Doc.Seq).ToList();
        var named = ordered.Where(d => namedDigests.Contains(d.Doc.Digest)).OrderBy(d => d.Doc.Seq).ToImmutableArray();
        var unnamed = ordered.Where(d => !namedDigests.Contains(d.Doc.Digest)).ToList();

        if (!request.Ranked)
        {
            // An existence probe (a plain limit) returns its named side only when no unnamed doc matches: one unnamed doc is proof enough.
            var probed = request.PlainLimit is not null && unnamed.Count > 0 ? ImmutableArray<ScoredDoc>.Empty : named;
            return new DocsResult([.. unnamed.OrderBy(d => d.Doc.Seq).Take(request.PlainLimit ?? int.MaxValue)], probed, false);
        }

        var fetched = unnamed.Take(DocsPartition.UnnamedFetch).ToImmutableArray();
        if (DocsPartition.Finish(fetched) is { } finished)
            return new DocsResult(finished, DocsPartition.NamedBefore(named, fetched.Length == DocsPartition.UnnamedFetch ? fetched[^1] : null), false);

        var distinct = DocsPartition.FirstOfEachDigest(unnamed).Take(DocsPartition.Depth).ToImmutableArray();
        return new DocsResult(distinct, DocsPartition.NamedBefore(named, distinct.Length == DocsPartition.Depth ? distinct[^1] : null), true);
    }

    private static bool Matches(IndexedPost post, DocsRequest request)
    {
        var filter = request.Filter;
        if (request.Bound is { } bound && post.Seq > bound) return false;
        if (request.Digests is { } digests && !digests.Contains(post.Digest, StringComparer.Ordinal)) return false;
        if (filter.Board is { } board && !string.Equals(post.Board, board, StringComparison.Ordinal)) return false;
        if (filter.Author is { } author && !string.Equals(post.Author, author, StringComparison.Ordinal)) return false;
        if (!filter.KindWires.IsEmpty && !filter.KindWires.Contains(post.Kind, StringComparer.Ordinal)) return false;
        return filter.TagKeys.All(k => post.TagsFolded.Contains(k, StringComparer.Ordinal));
    }
}
