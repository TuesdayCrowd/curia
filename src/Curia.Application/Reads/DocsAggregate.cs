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
/// <param name="Ceiling">The most named docs the list may have to decide for its counts to be stated (errata G94, fourth part, R9.90); above it the list is by name and counts nothing.</param>
/// <param name="NameAfter">The last board name of the previous page, in code-point order, for the not-stated mode (null for a first page; the stated mode reads none).</param>
/// <param name="Limit">The page size, for the not-stated mode's window.</param>
public sealed record BoardTallyRequest(int Ceiling, string? NameAfter, int Limit) : DocsAggregateRequest;

/// <summary>
/// The inbox's questions (<c>GET /v1/inbox</c>, R10.101): the docs of kind <c>question</c> under the docs' filter that no <c>answer.accepted</c> row resolves, counted as <c>own</c> (by <paramref name="Reader"/>), <c>answered</c> (a question
/// the reader has an answer to, which is not its own: the statement's anti-join over the reader's answers by their parent, errata G94, B5.3) and <c>open</c>, and the first <paramref name="Limit"/> open ones after <paramref name="After"/> in <c>seq</c> order.
/// </summary>
/// <param name="Ceiling">The most named docs of the questions the request counts for its three counts to be stated (errata G94, fourth part, R9.89); above it the statement returns only the named docs of the page's window.</param>
public sealed record InboxTallyRequest(string Reader, long After, int Limit, int Ceiling) : DocsAggregateRequest;

/// <summary>
/// A board's page (<c>GET /v1/boards/{board}/posts</c>, errata G92, R9.85): the discussion docs of the board named by the docs' filter, under the docs' <c>Bound</c>. The unnamed ones come back as the first <paramref name="Limit"/> + 1
/// with <c>seq</c> after <paramref name="After"/>, in <c>seq</c> order (the one more is only to know that another follows); the named ones come back whole, whatever <paramref name="After"/> says, because the application
/// decides each from the plan's own moderation rows and merges those that are served by <c>seq</c>; since errata G94 (fourth part) only the named ones in the page's window, <c>after &lt; seq &lt;= cut</c>, where <c>cut</c> is the <c>seq</c> of the last unnamed row when the statement returned that many (a named doc past it has <paramref name="Limit"/> + 1 unnamed docs before it, so it is on no page and decides nothing). There is no count: the page does not state how many posts the board holds (the count's cost, measured, was over the rule).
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
/// <param name="Unnamed">The counts of the unnamed docs by board (the stated mode); empty when the counts are not stated.</param>
/// <param name="AuthorSeen">The seqs of the named docs whose author has an unnamed doc on the board (the stated mode).</param>
/// <param name="CountsStated">False when the named discussion docs under the filter number more than the request's ceiling: the list is then by name, and <see cref="Named"/> of the result holds only the docs of wholly-named boards in the page's window.</param>
/// <param name="UnnamedBoards">The not-stated mode: the first Limit + 1 boards with an unnamed doc after the name cursor, in code-point order (each is listed with no decision).</param>
public sealed record BoardTallyResult(ImmutableArray<BoardCount> Unnamed, ImmutableHashSet<long> AuthorSeen, bool CountsStated = true, ImmutableArray<string> UnnamedBoards = default) : DocsAggregateResult
{
    /// <summary>The boards with an unnamed doc in the page's window (empty in the stated mode).</summary>
    public ImmutableArray<string> UnnamedBoardNames => UnnamedBoards.IsDefault ? [] : UnnamedBoards;
}

/// <summary>A board's page: the page is <see cref="DocsResult.Unnamed"/> and the named docs are <see cref="DocsResult.Named"/>; the aggregate carries nothing more.</summary>
public sealed record BoardPageResult : DocsAggregateResult;

/// <summary>The inbox's counts of the unnamed docs; the page is <see cref="DocsResult.Unnamed"/> and the named docs are <see cref="DocsResult.Named"/> (every one that no acceptance resolves).</summary>
/// <param name="Own">Unnamed open questions the reader asked.</param>
/// <param name="Answered">Unnamed open questions of others the reader has an answer to.</param>
/// <param name="Open">Unnamed open questions of others the reader has not answered.</param>
/// <param name="AnsweredNamed">The seqs of the named docs the reader has an answer to: the application decides each named doc from its moderation, and says whether it is answered from this set.</param>
/// <param name="CountsStated">False when the named docs of the questions the request counts number more than its ceiling: <see cref="Own"/>, <see cref="Answered"/> and <see cref="Open"/> are then not a count of anything the response states, and the named docs are only those of the page's window.</param>
public sealed record InboxTallyResult(int Own, int Answered, int Open, ImmutableHashSet<long>? AnsweredNamed = null, bool CountsStated = true) : DocsAggregateResult
{
    /// <summary>The seqs of the named docs the reader answered (empty when none).</summary>
    public ImmutableHashSet<long> AnsweredNamedSeqs => AnsweredNamed ?? [];
}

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
            case BoardTallyRequest tally:
            {
                if (named.Count > tally.Ceiling)
                {
                    // Not stated (errata G94, fourth part, R9.90): the boards with an unnamed doc are listed with no decision; the named docs are those of the boards with none, in the name window the first Limit + 1 of them bound.
                    var withUnnamed = unnamed.Select(p => p.Board).ToHashSet(StringComparer.Ordinal);
                    var names = withUnnamed
                        .Where(b => tally.NameAfter is null || CountedReads.CompareCodePoints(b, tally.NameAfter) > 0)
                        .OrderBy(b => b, Comparer<string>.Create(CountedReads.CompareCodePoints))
                        .Take(tally.Limit + 1)
                        .ToImmutableArray();
                    var cutName = names.Length == tally.Limit + 1 ? names[^1] : null;
                    var window = named
                        .Where(p => !withUnnamed.Contains(p.Board)
                            && (tally.NameAfter is null || CountedReads.CompareCodePoints(p.Board, tally.NameAfter) > 0)
                            && (cutName is null || CountedReads.CompareCodePoints(p.Board, cutName) <= 0))
                        .Select(Plain);
                    return new DocsResult([], [.. window], false, new BoardTallyResult([], [], false, names));
                }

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
                // The questions the reader has an answer to: the parents of the answers it authored (the reference keeps the fold; the statement is an anti-join by the answers' parent).
                var answered = log
                    .Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType && string.Equals(r.Event.Actor?.Value, inbox.Reader, StringComparison.Ordinal)
                        && WholeLogPlanReader.PayloadText(r, "kind") == "answer")
                    .Select(r => WholeLogPlanReader.PayloadText(r, "parent"))
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                var own = open.Count(p => string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal));
                var answeredCount = open.Count(p => !string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal) && answered.Contains(p.PostId));
                var page = open
                    .Where(p => !string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal) && !answered.Contains(p.PostId) && p.Seq > inbox.After)
                    .OrderBy(p => p.Seq)
                    .Take(inbox.Limit)
                    .Select(Plain)
                    .ToImmutableArray();
                var openCount = open.Count - own - answeredCount;
                var openNamed = named.Where(p => !resolved.Contains(p.PostId)).ToList();
                if (openNamed.Count > inbox.Ceiling)
                {
                    // Not stated (errata G94, fourth part, R9.89): only the named docs the page can hold: after the cursor, not the reader's own, not answered, and no later than the last unnamed row when the page is full.
                    var cut = page.Length == inbox.Limit ? page[^1].Doc.Seq : long.MaxValue;
                    var window = openNamed.Where(p => p.Seq > inbox.After && p.Seq <= cut && !string.Equals(p.Author, inbox.Reader, StringComparison.Ordinal) && !answered.Contains(p.PostId)).ToList();
                    return new DocsResult(page, [.. window.Select(Plain)], false, new InboxTallyResult(own, answeredCount, openCount, [], false));
                }

                return new DocsResult(page, [.. openNamed.Select(Plain)], false, new InboxTallyResult(own, answeredCount, openCount, openNamed.Where(p => answered.Contains(p.PostId)).Select(p => p.Seq).ToImmutableHashSet()));
            }

            case BoardPageRequest paged:
            {
                // The board's discussion docs under the bound (the filter and the bound are the matching list's): the first Limit + 1 unnamed after the cursor's position, and every named one.
                var page = unnamed.Where(p => p.Seq > paged.After).OrderBy(p => p.Seq).Take(paged.Limit + 1).Select(Plain).ToImmutableArray();
                // Errata G94, fourth part: the named docs of the window only (a named doc past the last unnamed row of a full page has Limit + 1 unnamed docs before it).
                var cut = page.Length == paged.Limit + 1 ? page[^1].Doc.Seq : long.MaxValue;
                return new DocsResult(page, [.. named.Where(p => p.Seq > paged.After && p.Seq <= cut).Select(Plain)], false, new BoardPageResult());
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(request), aggregate, "Not an aggregate docs request this build names");
        }
    }
}
