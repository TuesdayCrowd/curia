using System.Collections.Immutable;
using Curia.Application.Projections;
using Curia.Domain;
using Curia.Domain.Search;

namespace Curia.Application.Reads;

/// <summary>
/// What an aggregate docs clause asks beyond the docs' own filters (errata G87, seventh part, R9.83, R9.84, R11.122; errata G92, R11.113 (rev. 6)): a closed list of three shapes, so a route cannot name a third and a third breaks every reader (CS-11 by type).
/// An aggregate is read from the same <c>search_docs</c> rows, in the same plan snapshot, under the same partition as every docs clause: the docs no moderation record names (nor any twin of one) are <b>unnamed</b>, served by
/// construction, and come back as a count; the docs one does name come back whole, <b>named</b>, and the application decides each from the plan's own moderation rows. A statement never decides moderation (R11.119).
/// </summary>
public abstract record DocsAggregateRequest;

/// <summary>
/// The list of boards (<c>GET /v1/boards</c>, R9.58): the discussion docs of each board, counted. The board named by the docs' filter, if any, restricts it. The latest instant of an unnamed board is the greatest
/// <c>server_ts</c> of its docs' event rows, read in the statement (the docs hold no instant: errata G88, non-property).
/// </summary>
public sealed record BoardTallyRequest : DocsAggregateRequest;

/// <summary>
/// The inbox's questions (<c>GET /v1/inbox</c>, R10.101): the docs of kind <c>question</c> under the docs' filter that no <c>answer.accepted</c> row resolves, counted as <c>own</c> (by <paramref name="Reader"/>), <c>answered</c> (a question
/// in <paramref name="Answered"/>, the posts the reader answered, which are not its own) and <c>open</c>, and the first <paramref name="Limit"/> open ones after <paramref name="After"/> in <c>seq</c> order.
/// </summary>
public sealed record InboxTallyRequest(string Reader, ImmutableArray<string> Answered, long After, int Limit) : DocsAggregateRequest;

/// <summary>
/// A board's page (<c>GET /v1/boards/{board}/posts</c>, errata G92, R9.85): the discussion docs of the board named by the docs' filter, under the docs' <c>Bound</c>. The unnamed ones come back as the first <paramref name="Limit"/> + 1
/// with <c>seq</c> after <paramref name="After"/>, in <c>seq</c> order (the one more is only to know that another follows); the named ones come back whole, whatever <paramref name="After"/> says, because the application
/// decides each from the plan's own moderation rows and merges those that are served by <c>seq</c>. There is no count: the page does not state how many posts the board holds (the count's cost, measured, was over the rule).
/// </summary>
public sealed record BoardPageRequest(long After, int Limit) : DocsAggregateRequest;

/// <summary>What an aggregate docs clause returned; the shape matches the request.</summary>
public abstract record DocsAggregateResult;

/// <summary>One board's unnamed docs: how many, by how many authors, and the latest instant of any.</summary>
public sealed record BoardCount(string Board, int Posts, int Authors, DateTimeOffset Latest);

/// <summary>
/// The unnamed docs of each board, ordinally by board, and, for the named docs (<see cref="DocsResult.Named"/>), which of them have an author with an unnamed doc on the same board (the seqs): so that a named doc that is served
/// adds its author to the board's authors only when no unnamed doc already did.
/// </summary>
public sealed record BoardTallyResult(ImmutableArray<BoardCount> Unnamed, ImmutableHashSet<long> AuthorSeen) : DocsAggregateResult;

/// <summary>A board's page: the page is <see cref="DocsResult.Unnamed"/> and the named docs are <see cref="DocsResult.Named"/>; the aggregate carries nothing more.</summary>
public sealed record BoardPageResult : DocsAggregateResult;

/// <summary>The inbox's counts of the unnamed docs; the page is <see cref="DocsResult.Unnamed"/> and the named docs are <see cref="DocsResult.Named"/> (every one that no acceptance resolves).</summary>
public sealed record InboxTallyResult(int Own, int Answered, int Open) : DocsAggregateResult;

/// <summary>The reference semantics of the aggregate docs clauses, computed from the log's own rows: what the Postgres statements are held to.</summary>
internal static class DocsAggregate
{
    private static ScoredDoc Plain(IndexedPost post) => new(new DocRow(post.Seq, post.PostId, post.Digest, post.Board, post.Kind, post.Author, post.TagsFolded), 0, 0, 0, 0);

    internal static DocsResult Run(IReadOnlyList<AppendedEvent> log, DocsRequest request, IReadOnlyList<IndexedPost> matching, HashSet<string> namedDigests)
    {
        var aggregate = request.Aggregate!;

        // The inbox lists questions (the partition is over every doc's digest, as the statement's is; the kind is the statement's own predicate).
        if (aggregate is InboxTallyRequest) matching = [.. matching.Where(p => string.Equals(p.Kind, "question", StringComparison.Ordinal))];
        var unnamed = matching.Where(p => !namedDigests.Contains(p.Digest)).ToList();
        var named = matching.Where(p => namedDigests.Contains(p.Digest)).OrderBy(p => p.Seq).ToList();

        switch (aggregate)
        {
            case BoardTallyRequest:
            {
                var instants = log.ToDictionary(r => r.Seq.Value, r => r.ServerTimestamp.Value);
                var counts = unnamed
                    .GroupBy(p => p.Board, StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new BoardCount(g.Key, g.Count(), g.Select(p => p.Author).Distinct(StringComparer.Ordinal).Count(), g.Max(p => instants[p.Seq])))
                    .ToImmutableArray();
                var pairs = new HashSet<(string, string)>(unnamed.Select(p => (p.Board, p.Author)));
                var seen = named.Where(p => pairs.Contains((p.Board, p.Author))).Select(p => p.Seq).ToImmutableHashSet();
                return new DocsResult([], [.. named.Select(Plain)], false, new BoardTallyResult(counts, seen));
            }

            case InboxTallyRequest inbox:
            {
                var resolved = AcceptanceProjector.Fold(log).Keys.ToHashSet(StringComparer.Ordinal);
                var open = unnamed.Where(p => !resolved.Contains(p.PostId)).ToList();
                var answered = inbox.Answered.ToHashSet(StringComparer.Ordinal);
                var own = open.Count(p => string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal));
                var answeredCount = open.Count(p => !string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal) && answered.Contains(p.PostId));
                var page = open
                    .Where(p => !string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal) && !answered.Contains(p.PostId) && p.Seq > inbox.After)
                    .OrderBy(p => p.Seq)
                    .Take(inbox.Limit)
                    .Select(Plain)
                    .ToImmutableArray();
                var openCount = open.Count - own - answeredCount;
                return new DocsResult(page, [.. named.Where(p => !resolved.Contains(p.PostId)).Select(Plain)], false, new InboxTallyResult(own, answeredCount, openCount));
            }

            case BoardPageRequest paged:
            {
                // The board's discussion docs under the bound (the filter and the bound are the matching list's): the first Limit + 1 unnamed after the cursor's position, and every named one.
                var page = unnamed.Where(p => p.Seq > paged.After).OrderBy(p => p.Seq).Take(paged.Limit + 1).Select(Plain).ToImmutableArray();
                return new DocsResult(page, [.. named.Select(Plain)], false, new BoardPageResult());
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(request), aggregate, "Not an aggregate docs request this build names");
        }
    }
}
