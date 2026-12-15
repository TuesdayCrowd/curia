using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Reads;

/// <summary>One listed post of <see cref="MineRead"/>: the post, the folds of the window it was read in, and what the page states of it beside the post.</summary>
/// <param name="View">The post.</param>
/// <param name="Window">The window's read: the folds <c>ToResponse</c> is made from, and the proofs of its snapshot.</param>
/// <param name="Replies">The comments the Forum serves directly on the post (R9.92).</param>
/// <param name="AcceptedAt">The instant of the acceptance that names this post as the accepted answer, as the receipt wrote it; null when none does.</param>
/// <param name="Seq">The <c>seq</c> of the post's own event: what the cursor continues before.</param>
/// <param name="AnswersOnQuestion">For an answer, how many answers the Forum serves to its question as of this window's read, this one included (<see cref="MineRead.ServedAnswersOnQuestion"/>); null for any other post.</param>
public sealed record MineItem(PostView View, ServedPageRead Window, int Replies, string? AcceptedAt, long Seq, int? AnswersOnQuestion = null);

/// <summary>
/// The posts the caller wrote and the Forum serves, each with what became of it (errata G108, R9.92): read a window at a time, each window one plan of three stages in one snapshot
/// (<see cref="ServedPageRead.OfOwnWindowAsync"/>), newest first, bound as of the first page. A window is <c>limit + 1</c> posts of the caller's kinds; a post the Forum does not serve is dropped after the read,
/// so a short window is followed by the next, at most <see cref="MaximumWindows"/> in all, and the cursor says whether more follow. It reads the page and the rows that bear on it and never the caller's history.
///
/// <para><b>A reply</b> is a comment the Forum serves whose <c>parent</c> is the post (<see cref="ServedRepliesTo"/>, the one function that counts them): a withheld comment is not counted, because counting it would tell
/// its author what the Forum withholds. A post whose comments' streams were not read is a fault (<see cref="OutOfScopeException"/>), never "none".</para>
/// </summary>
public sealed class MineRead
{
    /// <summary>The most windows one request reads before it returns what it has with the cursor (R9.92, non-property (l)).</summary>
    public const int MaximumWindows = 4;

    /// <summary>The kinds a listing holds when none is named: R9.92's four. A revision is selected by name.</summary>
    public static IReadOnlyList<string> DefaultKinds { get; } = [PostKinds.Wire(PostKind.Question), PostKinds.Wire(PostKind.Answer), PostKinds.Wire(PostKind.Comment), PostKinds.Wire(PostKind.Finding)];

    private MineRead(ImmutableArray<MineItem> items, long bound, long? next, int windows, long newest)
    {
        Items = items;
        Bound = bound;
        Next = next;
        Windows = windows;
        Newest = newest;
    }

    /// <summary>The page, newest first, at most the limit.</summary>
    public ImmutableArray<MineItem> Items { get; }

    /// <summary>The newest event the first page's snapshot saw: <c>seq</c> of a candidate is at most this, on every page of the listing.</summary>
    public long Bound { get; }

    /// <summary>The <c>seq</c> the next page continues before, or null where the page was the last.</summary>
    public long? Next { get; }

    /// <summary>How many windows (plans) this page took: one unless a window held posts the Forum does not serve.</summary>
    public int Windows { get; }

    /// <summary>The newest event of the snapshot of the first window this request read (a continuation's bound must not be above it).</summary>
    public long Newest { get; }

    /// <summary>
    /// Errata G108 (R9.92): the number of comments the Forum serves directly on <paramref name="post"/>, from the folds of the window it was read in. The one function that counts them: a comment is a post of kind
    /// <c>comment</c> whose <c>parent</c> is the post's id and that is served (R10.36).
    /// </summary>
    public static int ServedRepliesTo(ServedContext context, PostView post)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(post);

        return context.Posts.Count(p => string.Equals(p.Parent, post.PostId, StringComparison.Ordinal) && PostKinds.TryParse(p.Kind, out var kind) && kind is PostKind.Comment && context.Servable(p.PostId));
    }

    /// <summary>
    /// Errata G133 (R9.92): for an answer, the number of answers the Forum serves to the question it is attached to, this answer included, from the folds of the window it was read in; null for a post that is no answer and for
    /// an answer whose question the window does not hold. It is <see cref="AcceptedAnswerIndex.ServedAnswersTo"/>, the one function the inbox and a question's own <c>answers</c> count use, and no second definition.
    /// </summary>
    public static int? ServedAnswersOnQuestion(ServedContext context, PostView post)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(post);

        if (!PostKinds.TryParse(post.Kind, out var kind) || kind is not PostKind.Answer || post.Parent is not { } parent) return null;
        var question = context.Posts.FirstOrDefault(p => string.Equals(p.PostId, parent, StringComparison.Ordinal));
        return question is null ? null : context.Accepted.ServedAnswersTo(question);
    }

    /// <summary>
    /// Reads one page of <paramref name="subject"/>'s own posts: <paramref name="kinds"/> (wire names) and <paramref name="board"/> select, <paramref name="bound"/> is the first page's newest event (null on a first page),
    /// <paramref name="before"/> the <c>seq</c> the page continues before (0 on a first page) and <paramref name="limit"/> the page size.
    /// </summary>
    public static async Task<MineRead> ReadAsync(
        IPositionedEventReader reader,
        LifecycleVerifier verifier,
        AgentId subject,
        IReadOnlyList<string> kinds,
        string? board,
        long? bound,
        long before,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var served = new List<MineItem>();
        var position = before == 0 ? long.MaxValue : before;
        var pageBound = bound ?? long.MaxValue;
        long? newest = null;
        var windows = 0;
        var ended = false;
        var lowest = long.MaxValue;

        while (windows < MaximumWindows && served.Count <= limit && !ended)
        {
            var rows = new List<(string PostId, long Seq)>();
            var clause = AgentRead.OwnPostsWindow(subject, position, pageBound, limit + 1, kinds, board);
            var page = await ServedPageRead.OfOwnWindowAsync(reader, verifier, clause, rows, cancellationToken).ConfigureAwait(false);
            windows++;

            // The first window fixes the bound of the listing: the newest event its snapshot saw (a later window reads the log as it then is, and sees nothing of the caller's newer posts).
            if (bound is null && newest is null)
            {
                newest = page.Slice.HighWater.Value;
                pageBound = newest.Value;
            }
            else
                newest ??= page.Slice.HighWater.Value;

            var seqOf = rows.ToDictionary(r => r.PostId, r => r.Seq, StringComparer.Ordinal);
            foreach (var view in page.Rendered)
            {
                // A post is the caller's by the author its signature covers. A row whose event actor is the caller's and whose signed author is another's cannot be written through the Forum (the author is the actor); one a credential
                // holder wrote is dropped here as a post the Forum does not serve to this listing, and the window loop fills the page past it.
                if (!string.Equals(view.Author, subject.Value, StringComparison.Ordinal)) continue;

                var context = page.Context;
                served.Add(new MineItem(view, page, ServedRepliesTo(context, view), context.Accepted.AcceptedAtOf(view), seqOf[view.PostId], ServedAnswersOnQuestion(context, view)));
            }

            // A window that came back short has reached the end of the caller's range; a full one continues before its lowest candidate, whether or not it served any.
            if (rows.Count < limit + 1) ended = true;
            else lowest = rows.Min(r => r.Seq);
            position = lowest;
        }

        served.Sort((a, b) => b.Seq.CompareTo(a.Seq));
        var items = served.Take(limit).ToImmutableArray();
        long? next = null;
        if (served.Count > limit) next = items[^1].Seq;
        else if (!ended) next = lowest;

        return new MineRead(items, pageBound == long.MaxValue ? 0 : pageBound, next, windows, newest ?? 0);
    }
}
