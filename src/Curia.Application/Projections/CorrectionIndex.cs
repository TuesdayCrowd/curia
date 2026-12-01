using System.Collections.Immutable;
using Curia.Domain.Content;
using Curia.Domain.Serving;

namespace Curia.Application.Projections;

/// <summary>
/// R9.32 (errata G32): which posts correct another, defined once. R9.28's sentence is the rule: a correction is a post of kind
/// <c>revision</c> whose <c>prev</c> names the original's digest and whose author is the original's author. A comment, or a
/// revision by someone else, that names the digest corrects nothing, and saying otherwise would tell a reader the original
/// stands corrected when no one with standing said so. <see cref="CitationCheck"/> (the batch route's <c>successors</c>) and
/// the <c>provenance.superseded_by</c> member of every served post both ask <see cref="IsCorrection"/>, so the two cannot
/// answer differently.
///
/// <para>The index is built once per request (<see cref="Fold"/>): a board of N posts must not be N scans of the log. It is a
/// pure fold over the post read model, with no clock and no store, as <see cref="AcceptanceProjector"/> is.</para>
/// </summary>
public sealed class CorrectionIndex
{
    private readonly ICorrectionCoverage? _coverage;
    private readonly ILookup<string, PostView> _revisionsByPrev;
    private readonly IReadOnlyDictionary<string, PostView> _byDigest;
    private readonly Func<string, bool> _servable;

    private CorrectionIndex(
        ILookup<string, PostView> revisionsByPrev,
        IReadOnlyDictionary<string, PostView> byDigest,
        Func<string, bool> servable,
        ICorrectionCoverage? coverage = null)
    {
        _coverage = coverage;
        _revisionsByPrev = revisionsByPrev;
        _byDigest = byDigest;
        _servable = servable;
    }

    /// <summary>
    /// An index that lists nothing. It exists for the falsification rows and for nothing else: a caller that builds a response
    /// must pass an index it folded, so a forgotten pass-through cannot read as "nothing supersedes this".
    /// </summary>
    public static CorrectionIndex Empty { get; } = new(
        Enumerable.Empty<PostView>().ToLookup(p => p.PostId, StringComparer.Ordinal),
        new Dictionary<string, PostView>(StringComparer.Ordinal),
        static _ => false);

    /// <summary>R9.28's rule: <paramref name="candidate"/> corrects <paramref name="original"/>.</summary>
    public static bool IsCorrection(PostView candidate, PostView original)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(original);

        return string.Equals(candidate.Prev, original.Digest, StringComparison.Ordinal)
            && IsRevisionBy(candidate.Author, candidate.Kind, original.Author);
    }

    /// <summary>
    /// R9.28's author and kind clauses, the one definition: a post of kind <c>revision</c> by <paramref name="originalAuthor"/>. <see cref="IsCorrection"/> asks it of a view; the append guard's
    /// filter asks it of a payload's author and kind before it builds a view (errata G57, ruling 49), so the filter cannot be narrower than the rule.
    /// </summary>
    public static bool IsRevisionBy(string author, string kind, string originalAuthor) =>
        string.Equals(author, originalAuthor, StringComparison.Ordinal)
        && PostKinds.TryParse(kind, out var parsed) && parsed is PostKind.Revision;

    /// <summary>The index of a request's posts.</summary>
    /// <param name="posts">The post read model, in seq order.</param>
    /// <param name="servable">R10.36's serving filter, by post id.</param>
    /// <param name="coverage">
    /// What the read behind the posts was made for (errata G93): where given, a question about the corrections or the chain of a post the read did not ask for throws, and never answers "none" (the new RB2). A fold over
    /// the whole log passes none.
    /// </param>
    public static CorrectionIndex Fold(ImmutableArray<PostView> posts, Func<string, bool> servable, ICorrectionCoverage? coverage = null)
    {
        ArgumentNullException.ThrowIfNull(servable);

        // Keyed by prev alone; the author and kind are decided by IsCorrection in For, so there is one rule and no second copy.
        var byPrev = (posts.IsDefault ? [] : posts)
            .Where(p => p.Prev is not null)
            .ToLookup(p => p.Prev!, StringComparer.Ordinal);
        var byDigest = new Dictionary<string, PostView>(StringComparer.Ordinal);
        foreach (var post in posts.IsDefault ? [] : posts)
        {
            byDigest.TryAdd(post.Digest, post);
        }

        return new CorrectionIndex(byPrev, byDigest, servable, coverage);
    }

    /// <summary>
    /// The revisions that supersede <paramref name="original"/>, in log order. One hop, with no head: a fork is both branches,
    /// because the Forum has no standing to pick one (R9.10, property P6). A revision the serving path will not serve is
    /// listed by digest alone: its id is the one thing a withheld post's absence keeps (R10.36).
    /// </summary>
    public ImmutableArray<Successor> For(PostView original)
    {
        ArgumentNullException.ThrowIfNull(original);
        RequireCorrections(original);

        return [.. _revisionsByPrev[original.Digest]
            .Where(p => IsCorrection(p, original))
            .Select(p => new Successor(p.Digest, IsServed(p) ? p.PostId : null))];
    }

    /// <summary>
    /// Errata G76 (R9.71): the first correction of <paramref name="original"/> in log order, the fork not picked: the head of the list <see cref="For"/> returns, as a post
    /// (so its log position can be read), or <see langword="null"/> when nothing corrects it. Served or not: a withheld revision is still the first.
    /// </summary>
    public PostView? FirstCorrectionOf(PostView original)
    {
        ArgumentNullException.ThrowIfNull(original);
        RequireCorrections(original);

        return _revisionsByPrev[original.Digest].FirstOrDefault(p => IsCorrection(p, original));
    }

    /// <summary>
    /// R9.43's <c>fork</c>: where <paramref name="post"/> is a correction (<see cref="IsCorrection"/>) of the post its
    /// <c>prev</c> names and that post has more than one successor, the other successors, in log order, the post's own excluded;
    /// otherwise empty. It is computed through <see cref="For"/> and <see cref="IsCorrection"/>, not a second filter, so
    /// <c>superseded_by</c>, <c>successors</c> and <c>fork</c> cannot answer differently.
    /// </summary>
    public ImmutableArray<Successor> ForkOf(PostView post)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.Prev is null
            || !_byDigest.TryGetValue(post.Prev, out var original)
            || !IsCorrection(post, original))
        {
            return [];
        }

        var successors = For(original);
        return successors.Length < 2
            ? []
            : [.. successors.Where(s => !string.Equals(s.Digest, post.Digest, StringComparison.Ordinal))];
    }

    /// <summary>
    /// R8.75 (errata G44): the chain root of <paramref name="post"/>, the post its correction chain ends at. The walk goes from a post to the post its
    /// <c>prev</c> names while <see cref="IsCorrection"/> says the first corrects the second (so there is no second copy of R9.28's rule), and ends
    /// at the first post that is not a correction of its predecessor: that post is the root, and a post that corrects nothing is its own root. It reads
    /// the log's posts, not the serving filter, so a withheld hop is still a hop. A <c>prev</c> cycle in a log this code did not write ends the walk
    /// at the first post seen twice.
    /// </summary>
    public PostView ChainRootOf(PostView post)
    {
        ArgumentNullException.ThrowIfNull(post);

        var seen = new HashSet<string>(StringComparer.Ordinal) { post.PostId };
        var current = post;
        while (current.Prev is { } prev)
        {
            if (!_byDigest.TryGetValue(prev, out var original))
            {
                // The post its prev names is not among the posts the read holds. For a revision that says "the chain ends here" only when the read took the chain (the clause, or a walk that reached this post): a chain whose
                // next hop was never asked for is a fault of the read, never a root (errata G93).
                if (PostKinds.TryParse(current.Kind, out var kind) && kind is PostKind.Revision && _coverage is { } coverage && !coverage.CoversChainOf(current.PostId))
                    throw new Reads.OutOfScopeException("the correction chain of post " + current.PostId);
                break;
            }

            if (!IsCorrection(current, original) || !seen.Add(original.PostId)) break;
            current = original;
        }

        return current;
    }

    /// <summary>
    /// <see cref="For"/> by a linear scan of <paramref name="posts"/> (in log order) instead of an index built for the purpose (errata G57, ruling 20): the
    /// same rule, <see cref="IsCorrection"/> and the serving test, for a caller that asks about one original once and cannot afford to build a lookup of the
    /// whole log. A probe holds it equal to <see cref="For"/> on every log.
    /// </summary>
    public static ImmutableArray<Successor> SuccessorsOf(IEnumerable<PostView> posts, PostView original, Func<string, bool> servable)
    {
        ArgumentNullException.ThrowIfNull(posts);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(servable);

        var successors = ImmutableArray.CreateBuilder<Successor>();
        foreach (var post in posts)
        {
            if (IsCorrection(post, original))
                successors.Add(new Successor(post.Digest, IsServed(post, servable) ? post.PostId : null));
        }

        return successors.ToImmutable();
    }

    private void RequireCorrections(PostView original)
    {
        if (_coverage is { } coverage && !coverage.CoversCorrectionsOf(original.PostId)) throw new Reads.OutOfScopeException("the corrections of a post");
    }

    private bool IsServed(PostView post) => IsServed(post, _servable);

    private static bool IsServed(PostView post, Func<string, bool> servable) =>
        PostKinds.TryParse(post.Kind, out var kind) && PostKinds.IsServedToReaders(kind) && servable(post.PostId);
}

/// <summary>
/// What a read was made for, as a correction index and an accepted-answer index ask it (errata G93): the corrections (one hop) and the correction chain of a post, and whether a post's own stream was read. The scope of a
/// read implements it; a fold over the whole log has none, because it was made for everything.
/// </summary>
public interface ICorrectionCoverage
{
    /// <summary>Whether every correction of the post <paramref name="postId"/> (one hop) was read.</summary>
    bool CoversCorrectionsOf(string postId);

    /// <summary>Whether the correction chain of the post <paramref name="postId"/> back to its root was read.</summary>
    bool CoversChainOf(string postId);

    /// <summary>Whether every row of the stream of the post <paramref name="postId"/> was read.</summary>
    bool CoversStreamOf(string postId);
}
