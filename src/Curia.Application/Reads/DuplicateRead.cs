using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Search;

namespace Curia.Application.Reads;

/// <summary>
/// What the near-duplicate check and R8.88's <c>board_new</c> decide from, read after the check's waits (errata G87, sixth part, R8.94, R9.65): the posts of the vector index's prepared neighbours, the streams that decide whether
/// each is served, and for a question or a finding the first discussion post of its board that no moderation record names with the streams of the posts one does. Two stages, in one snapshot, and no row of any post the neighbours
/// or the board's own rows do not name.
///
/// <para><see cref="Corpus"/> is the servable discussion posts that bear a neighbour's digest, folded by <see cref="SearchProjector.FoldServable"/> (the loop <see cref="SearchProjector.FoldHonoured"/> runs): the check's
/// verdict is a function of the neighbours' posts alone, so <see cref="DuplicateAssessment.CandidatesConsidered"/> counts the resolved candidates and not the board's (a number nobody serves). <see cref="BoardNew"/> is true exactly when no
/// served discussion post is on the board: a discussion post outside the moderation records is served (it has none), and one a record names is served as the verifier says after honouring it.</para>
/// </summary>
public sealed class DuplicateRead
{
    private DuplicateRead(LogSlice slice, VerifiedLog verified, PreparedDuplicate prepared, bool boardNewAsked)
    {
        Slice = slice;
        Verified = verified;

        var neighbours = prepared.Neighbours.Select(n => n.Digest).ToHashSet(StringComparer.Ordinal);
        var rows = slice.Rows.Select(r => r.Event).ToArray();
        Corpus = SearchProjector.FoldServable(
            [.. rows.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType && PayloadDigest(e) is { } d && neighbours.Contains(d))],
            postId => verified.ModerationOf(postId) is not { } state || state.MayServe);

        if (boardNewAsked)
        {
            if (!slice.Scope.CoversBoardDiscussion(prepared.Board) || !slice.Scope.CoversModerationSubjects)
                throw new OutOfScopeException("the discussion posts of board " + prepared.Board);

            // A served discussion post of the board: one no moderation record names (it has none, so it is served), or one a record names that the verifier says is still served.
            var subjects = rows.Where(e => e.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(e => e.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
            BoardNew = !rows.Any(e =>
                SearchProjector.TryRead(e) is { } post
                && string.Equals(post.Board, prepared.Board, StringComparison.Ordinal)
                && (!subjects.Contains(e.AggregateId.Value) || verified.ModerationOf(post.PostId) is not { } state || state.MayServe));
        }
    }

    /// <summary>The rows, with their log indices and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The log over the rows: decides which moderation records are honoured.</summary>
    public VerifiedLog Verified { get; }

    /// <summary>The candidates of the check: the servable discussion posts that bear a prepared neighbour's digest, in <c>seq</c> order.</summary>
    public ImmutableArray<SearchablePost> Corpus { get; }

    /// <summary>R8.88: true when no served discussion post is on the board; null where the read was not asked for it (only a question and a finding report it).</summary>
    public bool? BoardNew { get; }

    /// <summary>The read for the near-duplicate check of <paramref name="prepared"/>, and for <c>board_new</c> when <paramref name="boardNewAsked"/>.</summary>
    public static async Task<DuplicateRead> ReadAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, PreparedDuplicate prepared, bool boardNewAsked, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(prepared);

        var digests = prepared.Neighbours.Select(n => n.Digest).Distinct(StringComparer.Ordinal).ToArray();
        var board = prepared.Board;

        IReadOnlyList<ReadClause> First(IReadOnlyList<AppendedEvent> _) =>
            boardNewAsked ? [ReadClause.Keys(), ReadClause.PostsWithDigest(digests), ReadClause.ModerationSubjects()] : [ReadClause.Keys(), ReadClause.PostsWithDigest(digests)];

        IReadOnlyList<ReadClause> Second(IReadOnlyList<AppendedEvent> rows)
        {
            var named = rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType).Select(r => r.AggregateId.Value);
            var subjects = rows.Where(r => r.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.AggregateId.Value).Distinct(StringComparer.Ordinal).ToArray();
            return boardNewAsked
                ? [ReadClause.Aggregates(named.Concat(subjects)), ReadClause.BoardDiscussionOutside(board, subjects, 1)]
                : [ReadClause.Aggregates(named)];
        }

        var slice = await reader.ReadAsync(ReadPlan.Staged(First, Second), cancellationToken).ConfigureAwait(false);
        return new DuplicateRead(slice, verifier.OfSlice(slice), prepared, boardNewAsked);
    }

    private static string? PayloadDigest(AppendedEvent e) =>
        e.Event.Payload is Curia.Canon.Json.JsonValue.Object o && o.Members.FirstOrDefault(m => m.Key == "digest").Value is Curia.Canon.Json.JsonValue.String s ? s.Value : null;
}
