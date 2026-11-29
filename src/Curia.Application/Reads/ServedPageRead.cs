using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Reads;

/// <summary>
/// What a response that serves posts decides from, read for one request (errata G87, fifth part, R9.73, R11.113 (rev.)): the rows of the posts it serves and the rows their standing depends on, taken
/// in <b>one</b> read plan of three stages in one snapshot, and the existing folds run over exactly those rows. It writes no second implementation of any fold: <see cref="PostProjector"/>,
/// <see cref="CorrectionIndex"/>, <see cref="AcceptedAnswerIndex"/>, <see cref="VerificationProjector"/> and <see cref="DisputedPosts"/> are run over the slice's posts, the standing of each author and caster
/// is <see cref="VerifiedLog.StandingOf"/>, and a post is served as <see cref="VerifiedLog.ModerationOf"/> says. It never asks the verifier for every agent's standing, every post's moderation or the whole log.
///
/// <para><b>It decides from what was read and says so when it cannot.</b> Every post the slice holds has its own stream and its author's stream read whole; a post that has not fails the read
/// (<see cref="OutOfScopeException"/>, a fault of the Forum and a <c>500</c>), never a page that is silently short. Nothing is carried to the next request.</para>
///
/// <para><b>The stages.</b> Stage 1 finds the seed posts by what names them (an id, digests, a thread's closure, a board). Stage 2 reads, for the posts so far: their authors and the
/// authors' posts with each post's stream (<see cref="ReadClause.PostStreamsBy"/>: corrections, successors, moderation, acceptances), the signals on them, the answers to each question, and the
/// parent an answer is attached to. Stage 3 reads what those named: the stream of every post and author not yet read whole, the thread an answer or a correction chain belongs to, and the posts of the
/// authors an acceptance or a question's revision turns on.</para>
/// </summary>
public sealed class ServedPageRead
{
    private readonly Lazy<ImmutableArray<PostView>> _posts;
    private readonly Lazy<ServedContext> _context;
    private readonly Lazy<PageActa?> _acta;

    // The ids of the posts the first two stages held: every post a response can serve is among them (stage 3 names context only), so one of them that the folds cannot decide from is a fault, never a drop.
    private readonly IReadOnlySet<string> _mayServe;

    private ServedPageRead(LogSlice slice, VerifiedLog verified, bool hasActa, IReadOnlySet<string> servable)
    {
        _mayServe = servable;
        Slice = slice;
        Verified = verified;
        HasActa = hasActa;
        _acta = new Lazy<PageActa?>(() => hasActa ? PageActa.Of(slice) : null);
        _posts = new Lazy<ImmutableArray<PostView>>(() => PostProjector.Fold([.. slice.Rows.Select(r => r.Event)]));
        _context = new Lazy<ServedContext>(BuildContext);
    }

    /// <summary>The rows, with their log indices and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The log over the rows: decides what the read was made for.</summary>
    public VerifiedLog Verified { get; }

    /// <summary>The Acta of the page (R6.18), from the stored leaves of the plan's own snapshot; null where the whole-log fold would fail, and where the read asked for none (<see cref="HasActa"/> false).</summary>
    public PageActa? Acta => _acta.Value;

    /// <summary>Whether the read asked for the leaves (the serving routes do; an acceptance's target resolution does not).</summary>
    public bool HasActa { get; }

    /// <summary>Every post row the read holds, in <c>seq</c> order: the seeds, their authors' posts, their answers, their signals, and what those named.</summary>
    public ImmutableArray<PostView> Posts => _posts.Value;

    /// <summary>The folds a response is built from, over <see cref="Posts"/>.</summary>
    public ServedContext Context => _context.Value;

    /// <summary>The log index of a post's row (R6.47), from the snapshot it was read in; null for a post the read does not hold.</summary>
    public long? PositionOf(string postId) => Verified.PositionOf(postId);

    /// <summary>The page for the post <paramref name="postId"/>: its row and stream, its author's lifecycle and posts, its signals, its answers when it is a question, and what each names.</summary>
    public static Task<ServedPageRead> OfPostAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId postId, bool withActa, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(postId);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([postId.Value]), ReadClause.Keys()], withActa, cancellationToken);
    }

    /// <summary>The page for the posts whose digest is one of <paramref name="digests"/> (the batch route).</summary>
    public static Task<ServedPageRead> OfDigestsAsync(IPositionedEventReader reader, LifecycleVerifier verifier, IEnumerable<string?> digests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(digests);
        var wanted = digests.OfType<string>().Where(CitationCheck.IsDigest).ToArray();
        return ReadAsync(reader, verifier, _ => [ReadClause.PostsWithDigest(wanted), ReadClause.Keys()], withActa: true, cancellationToken);
    }

    /// <summary>The page for the thread rooted at <paramref name="root"/>: its thread closure (<see cref="ReadClause.ThreadOf"/>: <c>parent</c> and, for a correction of a member, <c>prev</c>, to any depth), and what each names.</summary>
    public static Task<ServedPageRead> OfThreadAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([root.Value]), ReadClause.Keys(), ReadClause.ThreadOf([root.Value])], withActa: true, cancellationToken);
    }

    /// <summary>The page for the posts of the board <paramref name="board"/>, exactly as written (a name no post can bear, R11.34's rule, is no <see cref="BoardName"/> and names no page).</summary>
    public static Task<ServedPageRead> OfBoardAsync(IPositionedEventReader reader, LifecycleVerifier verifier, BoardName board, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(board);
        return ReadAsync(reader, verifier, _ => [ReadClause.OnBoard(board.Value), ReadClause.Keys()], withActa: true, cancellationToken);
    }

    /// <summary>The target resolution of an acceptance (the answer, its correction chain, its thread's root and the acceptance that stands): no leaves are read, the response carries no proof.</summary>
    public static Task<ServedPageRead> OfAnswerAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId answer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([answer.Value]), ReadClause.Keys()], withActa: false, cancellationToken);
    }

    private static async Task<ServedPageRead> ReadAsync(
        IPositionedEventReader reader,
        LifecycleVerifier verifier,
        Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>> first,
        bool withActa,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);

        // The authors whose posts stage 2 reads with their streams, remembered for stage 3: this plan is made for this one request and its stages run once, in order.
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var mayServe = new HashSet<string>(StringComparer.Ordinal);
        var plan = ReadPlan.Staged(rows => [.. first(rows), .. (withActa ? [ReadClause.Heads()] : Array.Empty<ReadClause>())], rows => Second(rows, streamed), rows => Third(rows, streamed, mayServe));
        if (withActa) plan = plan.WithLeaves();

        var slice = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        var verified = verifier.OfSlice(slice);
        return new ServedPageRead(slice, verified, withActa, mayServe);
    }

    private static ImmutableArray<PostView> PostsOf(IReadOnlyList<AppendedEvent> rows) =>
        PostProjector.Fold([.. rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType)]);

    private static bool IsKind(PostView post, PostKind kind) => PostKinds.TryParse(post.Kind, out var parsed) && parsed == kind;

    /// <summary>
    /// Stage 2. <paramref name="seed"/> is the search route's (errata G88, amendment 1): the posts the render context is made for, a page's hits and not the four hundred candidates ranking read. Absent, every post
    /// the earlier stage returned is a seed, as every other route reads it, byte for byte.
    /// </summary>
    internal static IReadOnlyList<ReadClause> Second(IReadOnlyList<AppendedEvent> rows, HashSet<string> streamed, Func<PostView, bool>? seed = null)
    {
        var posts = PostsOf(rows);
        if (seed is not null) posts = [.. posts.Where(seed)];
        var authors = posts.Select(p => p.Author).Distinct(StringComparer.Ordinal).ToArray();
        streamed.UnionWith(authors);
        return
        [
            // The stream of the thread an answer is attached to (its acceptance, R8.68). The authors' own streams (lifecycle, standing) are read in stage 3 with every other author the read found.
            ReadClause.Aggregates(posts.Where(p => IsKind(p, PostKind.Answer) && p.Parent is not null).Select(p => p.Parent!)),

            // Every post of these authors, each with its own stream: the corrections and successors (R9.28), the moderation of each (R10.36), the acceptances in each question's stream (R9.36).
            ReadClause.PostStreamsBy(authors),

            // The votes and verifications that target any of these digests (R8.57), and the answers to each question (R9.69).
            ReadClause.SignalsOn(posts.Select(p => p.Digest)),
            ReadClause.ChildrenOf(posts.Where(p => IsKind(p, PostKind.Question)).Select(p => p.PostId)),
        ];
    }

    /// <summary>
    /// Stage 3. For the search route (errata G88, amendment 2, c1), <paramref name="seed"/> limits what the stage names to the posts the page was read for, and <paramref name="readAnswerAuthors"/> false leaves out the
    /// authors of the answers a question's page lists: a search hit states how many answers a question has and never lists them, so their corrections are no part of it. Every other route passes neither.
    /// </summary>
    internal static IReadOnlyList<ReadClause> Third(IReadOnlyList<AppendedEvent> rows, HashSet<string> streamed, HashSet<string> mayServe, Func<PostView, bool>? seed = null, bool readAnswerAuthors = true)
    {
        var everything = PostsOf(rows);
        var posts = seed is null ? everything : [.. everything.Where(seed)];
        mayServe.UnionWith(posts.Select(p => p.PostId));
        var corrections = CorrectionIndex.Fold(everything, static _ => true);
        var byId = everything.GroupBy(p => p.PostId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // The thread each post belongs to: an answer's parent, and for a correction chain that ends at an answer the answer's parent (R9.46).
        var threadRoots = posts
            .Select(p => corrections.ChainRootOf(p))
            .Where(root => IsKind(root, PostKind.Answer) && root.Parent is not null)
            .Select(root => root.Parent!);

        // An acceptance names an answer or a revision of one. Where the post it names was not read, the authors of the question's answers are read (the revision is theirs).
        var acceptedAnswers = AcceptanceProjector.FoldWithInstants([.. rows.Where(r => r.Event.Type.Value == AcceptanceProjector.AnswerAcceptedType)]);
        var acceptanceActors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root, standing) in acceptedAnswers)
        {
            if (byId.TryGetValue(standing.AnswerId, out var named)) acceptanceActors.Add(named.Author);
            else
                foreach (var answer in posts.Where(p => IsKind(p, PostKind.Answer) && string.Equals(p.Parent, root, StringComparison.Ordinal)))
                    acceptanceActors.Add(answer.Author);
        }

        // The author of a question an answer is attached to: the question's corrections decide whether it was revised before the answer (R9.71).
        var questionAuthors = posts
            .Where(p => IsKind(p, PostKind.Answer) && p.Parent is not null && byId.ContainsKey(p.Parent))
            .Select(p => byId[p.Parent!].Author);

        // The authors of the answers a question's page holds (stage 2 read them as the question's children): their posts are the corrections of each answer (R9.28), which the question's page lists beside it (R9.32), and the
        // duplicate refusal's thread is this page (errata G87, sixth part, R9.80). Read here, in the stage that learned who they are.
        var answerAuthors = readAnswerAuthors ? posts.Where(p => IsKind(p, PostKind.Answer)).Select(p => p.Author) : [];

        var authors = posts.Select(p => p.Author).Distinct(StringComparer.Ordinal).ToArray();
        return
        [
            // Every post and author the read holds only in part, whole: the stream of each post an author's own reads did not bring in, and each author's lifecycle.
            ReadClause.Aggregates(posts.Where(p => !streamed.Contains(p.Author)).Select(p => p.PostId).Concat(authors).Concat(threadRoots).Concat(acceptedAnswers.Values.Select(a => a.AnswerId))),
            ReadClause.PostStreamsBy(acceptanceActors.Concat(questionAuthors).Concat(answerAuthors).Where(a => !streamed.Contains(a))),
        ];
    }

    /// <summary>
    /// Whether the read holds the post's own stream and its author's stream whole: what the folds ask of a post (its moderation, its author's standing and lifecycle). Every post the first two stages held
    /// is covered by construction (stage 2 reads each seed's author and its posts' streams, stage 3 each author's lifecycle and the streams of the posts of authors stage 2 did not read). The posts that
    /// <b>may</b> be uncovered are the ones stage 3 itself named and no earlier stage held: the question an answer's chain root was attached to (<c>threadRoots</c>) and an accepted answer's row. They are
    /// context only (nothing a response serves asks a fold about them), and are left out of the folds rather than decided from a stream nobody read.
    /// </summary>
    private bool Covered(PostView post) => Slice.Scope.CoversAggregate(post.PostId) && Slice.Scope.CoversAggregate(post.Author);

    private ServedContext BuildContext()
    {
        // A post a response can serve that the folds cannot decide from is a fault of this read and a 500, never a post dropped from the answer: "the post is not revised", "no answers" and "not accepted" would be said of it
        // with nothing to show the page is short (RB2's rule). Only a post stage 3 alone named may be uncovered, and it is dropped.
        foreach (var post in Posts)
            if (!Covered(post) && _mayServe.Contains(post.PostId))
                throw new OutOfScopeException("the stream or the author of a post the page may serve");

        var posts = ImmutableArray.CreateRange(Posts.Where(Covered));
        var verified = Verified;

        // R10.36: a post no moderation record names is served; the records are the honoured ones of the post's own stream.
        bool Servable(string postId) => verified.ModerationOf(postId) is not { } state || state.MayServe;

        var standings = ImmutableDictionary.CreateBuilder<string, AgentStanding>(StringComparer.Ordinal);
        foreach (var author in posts.Select(p => p.Author).Distinct(StringComparer.Ordinal))
            if (AgentId.Parse(author).TryGetValue(out var agent, out _) && verified.StandingOf(agent!) is { } standing)
                standings[author] = standing;

        var built = standings.ToImmutable();
        var disputed = DisputedPosts.Fold(verified, posts);
        return new ServedContext(
            posts,
            Servable,
            built,
            disputed,
            VerificationProjector.Fold(posts, built, Servable, disputed),
            CorrectionIndex.Fold(posts, Servable),
            AcceptedAnswerIndex.Fold([.. Slice.Rows.Select(r => r.Event)], posts, Servable),
            Acta);
    }
}

/// <summary>The folds a served response is built from, each over the rows of one <see cref="ServedPageRead"/> (the parameters the serving boundary's <c>ToResponse</c> takes).</summary>
/// <param name="Posts">The post read model of the read's rows, in <c>seq</c> order.</param>
/// <param name="Servable">R10.36's serving filter by post id.</param>
/// <param name="Standings">The standing of each author of <paramref name="Posts"/>.</param>
/// <param name="Disputed">R6.57's marks.</param>
/// <param name="Verification">R8.57's levels.</param>
/// <param name="Corrections">R9.32's successors.</param>
/// <param name="Accepted">R9.36's accepted answers and the counts beside them.</param>
/// <param name="Acta">R6.18's proofs; null where the read took no leaves or the whole-log fold would have failed.</param>
public sealed record ServedContext(
    ImmutableArray<PostView> Posts,
    Func<string, bool> Servable,
    ImmutableDictionary<string, AgentStanding> Standings,
    DisputedPosts Disputed,
    VerificationFold Verification,
    CorrectionIndex Corrections,
    AcceptedAnswerIndex Accepted,
    IActaView? Acta);
