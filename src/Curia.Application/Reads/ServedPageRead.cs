using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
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
/// <para><b>The stages.</b> Stage 1 finds the seed posts by what names them (an id, digests, a thread's closure, a board). Stage 2 reads, for the posts so far: their own streams (moderation, and for a question its
/// acceptances), the corrections of each (<see cref="ReadClause.CorrectionsOf"/>, with their streams, and of the question an answer is attached to), the chain of each revision back to its root
/// (<see cref="ReadClause.ChainOf"/>), the signals on them, the answers to each question and the parent an answer is attached to. Stage 3 reads what those named: the stream of every post not yet read whole, each author's
/// lifecycle, the thread an answer or a correction chain belongs to, the corrections of the accepted answers and of the originals a revision is a fork of. <b>No clause names an author's posts</b> (errata G93): a
/// page is decided from the rows of the posts it serves, and what its authors wrote elsewhere is read by no page.</para>
/// </summary>
public sealed class ServedPageRead
{
    private readonly Folds _folds;
    private readonly Lazy<ServedContext> _context;
    private readonly Lazy<PageActa?> _acta;
    private readonly Lazy<RenderedSet> _rendered;

    private ServedPageRead(LogSlice slice, Folds folds, bool hasActa, Func<ServedContext, RenderedSet> render)
    {
        _folds = folds;
        Slice = slice;
        Verified = folds.Verified;
        HasActa = hasActa;
        _acta = new Lazy<PageActa?>(() => hasActa ? PageActa.Of(slice) : null);
        _context = new Lazy<ServedContext>(() => folds.Context with { Acta = Acta });
        _rendered = new Lazy<RenderedSet>(() => render(folds.Context));
    }

    /// <summary>
    /// The folds a page is decided from, over one slice's rows (the slice the acta stage ran over, or the final one): the posts, and the context without its Acta. Built once, and reused for the final slice when the
    /// reader ran the acta stage, so a page does not verify and fold its rows twice.
    /// </summary>
    private sealed class Folds
    {
        private readonly Lazy<ImmutableArray<PostView>> _posts;
        private readonly Lazy<ServedContext> _context;

        public Folds(LogSlice slice, VerifiedLog verified, IReadOnlySet<string> mayServe)
        {
            Slice = slice;
            Verified = verified;
            _posts = new Lazy<ImmutableArray<PostView>>(() => PostProjector.Fold([.. slice.Rows.Select(r => r.Event)]));
            _context = new Lazy<ServedContext>(() => BuildContext(slice, verified, _posts.Value, mayServe));
        }

        public LogSlice Slice { get; }

        public VerifiedLog Verified { get; }

        public ImmutableArray<PostView> Posts => _posts.Value;

        /// <summary>The folds over these rows, with no Acta.</summary>
        public ServedContext Context => _context.Value;
    }

    /// <summary>The rows, with their log indices and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The log over the rows: decides what the read was made for.</summary>
    public VerifiedLog Verified { get; }

    /// <summary>The Acta of the page (R6.18), from the stored nodes of the plan's own snapshot, or its stored leaves where they could not be served; null where the whole-log fold would fail, and where the read asked for none (<see cref="HasActa"/> false).</summary>
    public PageActa? Acta => _acta.Value;

    /// <summary>Whether the read asked for the leaves (the serving routes do; an acceptance's target resolution does not).</summary>
    public bool HasActa { get; }

    /// <summary>Every post row the read holds, in <c>seq</c> order: the seeds, their corrections and chains, their answers, their signals, and what those named.</summary>
    public ImmutableArray<PostView> Posts => _folds.Posts;

    /// <summary>
    /// The posts the response renders, in render order, and the only posts it serves a proof for (errata G89, ruling 1): one function of the page's folds, run in the plan's own transaction to say which proofs to read and
    /// again, here, to say what the route renders, so the two cannot differ. A route iterates this and never re-derives the set with a <c>Where</c> of its own.
    /// </summary>
    public ImmutableArray<PostView> Rendered => _rendered.Value.Posts;

    /// <summary>The batch route's states, one per digest asked, in the order asked; empty for any other page.</summary>
    public ImmutableArray<CitationState> Citations => _rendered.Value.Citations;

    /// <summary>What the reader did to answer the Acta (the statements it made, whether it fell back): the report of the plan's own read.</summary>
    public ActaReadReport ActaReport => Slice.Report;

    /// <summary>The folds a response is built from, over <see cref="Posts"/>.</summary>
    public ServedContext Context => _context.Value;

    /// <summary>The log index of a post's row (R6.47), from the snapshot it was read in; null for a post the read does not hold.</summary>
    public long? PositionOf(string postId) => Verified.PositionOf(postId);

    /// <summary>Whether a served candidate remains beyond the last post rendered: a board's page names a next page (errata G92); false for every other route.</summary>
    public bool More => _rendered.Value.More;

    /// <summary>The <c>seq</c> of the <c>post.accepted</c> row of a post the read holds: what a board's cursor continues after. A post the read does not hold is a fault of the Forum (<see cref="OutOfScopeException"/>), never a cursor at the wrong place.</summary>
    public long SeqOf(PostView post)
    {
        ArgumentNullException.ThrowIfNull(post);
        foreach (var row in Slice.Rows)
            if (row.Event.Event.Type.Value == PostProjector.PostAcceptedType && string.Equals(row.Event.AggregateId.Value, post.PostId, StringComparison.Ordinal))
                return row.Event.Seq.Value;

        throw new OutOfScopeException("the event row of a post the page rendered");
    }

    /// <summary>The page for the post <paramref name="postId"/>: its row and stream, its author's lifecycle, its corrections and chain, its signals, its answers when it is a question, and what each names. It renders the post when it is served.</summary>
    public static Task<ServedPageRead> OfPostAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId postId, bool withActa, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(postId);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([postId.Value]), ReadClause.Keys()], withActa, ctx => RenderedSet.Of(Rendering.Post(ctx, postId.Value)), cancellationToken);
    }

    /// <summary>
    /// The page of the duplicate refusal's thread (errata G87, sixth part, R9.80): the canonical question's page as <see cref="OfPostAsync"/> reads it, rendering the answers the Forum serves it and not the question.
    /// </summary>
    public static Task<ServedPageRead> OfQuestionAnswersAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId question, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);

        // The refusal renders the answers, each with its provenance envelope, so the answers are seeds: read with the question in stage 1 (the clause is keyed by the question's id, known before anything is read), so that their signals,
        // streams and corrections are asked in stage 2 and what those name in stage 3. Read in stage 2 as the page of a question reads its answers, an answer's level was decided from signals nobody read (errata G93, the brief's lead 1).
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([question.Value]), ReadClause.Keys(), ReadClause.ChildrenOf([question.Value])], withActa: true, ctx => RenderedSet.Of(Rendering.AnswersOf(ctx, question.Value)), cancellationToken);
    }

    /// <summary>The page for the posts whose digest is one of <paramref name="digests"/> (the batch route): it renders each post a digest resolves to.</summary>
    public static Task<ServedPageRead> OfDigestsAsync(IPositionedEventReader reader, LifecycleVerifier verifier, IEnumerable<string?> digests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(digests);
        var asked = digests.ToArray();
        var wanted = asked.OfType<string>().Where(CitationCheck.IsDigest).ToArray();
        return ReadAsync(reader, verifier, _ => [ReadClause.PostsWithDigest(wanted), ReadClause.Keys()], withActa: true, ctx => Rendering.Digests(ctx, asked), cancellationToken);
    }

    /// <summary>The page for the thread rooted at <paramref name="root"/>: its thread closure (<see cref="ReadClause.ThreadOf"/>: <c>parent</c> and, for a correction of a member, <c>prev</c>, to any depth), and what each names. It renders the thread's served discussion posts.</summary>
    public static Task<ServedPageRead> OfThreadAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([root.Value]), ReadClause.Keys(), ReadClause.ThreadOf([root.Value])], withActa: true, ctx => RenderedSet.Of(Rendering.Thread(ctx, root)), cancellationToken);
    }

    /// <summary>
    /// A page of the board <paramref name="board"/>, exactly as written (errata G92, R9.85, R11.113 (rev. 6); a name no post can bear, R11.34's rule, is no <see cref="BoardName"/> and names no page): the first
    /// <paramref name="limit"/> served discussion posts of the board with <c>after &lt; seq &lt;= bound</c>, in <c>seq</c> order. The docs index chooses the candidates in stage 1 (the first <paramref name="limit"/> + 1 it
    /// does not name for moderation, and every one it does); stage 2 reads the candidates' streams, corrections and chains, the signals and the answers; stage 3 what those named. <paramref name="bound"/> null is a first
    /// page (the log as it stands). The bound fixes which posts are candidates and nothing else: moderation, key lifecycle, standing and acceptance are the log as it stands at this read (a cursor is stateless and can be kept, so a
    /// continuation pinned to the first page's moderation would serve a withheld post to whoever holds it).
    /// </summary>
    public static Task<ServedPageRead> OfBoardPageAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, SearchIndexRules rules, BoardName board, long? bound, long after, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // The posts this page is made for, named by stage 2 from the rows stage 1's docs clause returned (the only post rows the read holds then): the candidates after the cursor's position.
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        return ReadAsync(
            reader, verifier, _ => [ReadClause.BoardPageDocs(rules, board.Value, bound, after, limit), ReadClause.Keys()], withActa: true, ctx => Rendering.BoardPage(ctx, board.Value, candidates, limit), cancellationToken, candidates, after);
    }

    /// <summary>
    /// One window of the caller's own posts (errata G108, R9.92): <paramref name="window"/> (built by <c>AgentRead</c> and nowhere else) names the candidates in stage 1; stage 2 reads their streams, corrections, chains, signals and
    /// answers and, for every candidate that is not a question, the posts that name it as parent (its comments); stage 3 reads what those named, including the stream and author of each such child, so that whether a
    /// reply is served is decided from rows that were read. It renders the served candidates, newest first; <paramref name="rows"/> receives each candidate's post id and <c>seq</c> in the order stage 1 returned them.
    /// </summary>
    public static Task<ServedPageRead> OfOwnWindowAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, ReadClause window, ICollection<(string PostId, long Seq)> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(rows);

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        return ReadAsync(
            reader, verifier, _ => [window, ReadClause.Keys()], withActa: true, ctx => RenderedSet.Of(Rendering.OwnWindow(ctx, candidates)), cancellationToken, candidates, 0, rows);
    }

    /// <summary>The target resolution of an acceptance (the answer, its correction chain, its thread's root and the acceptance that stands): no Acta is read, the response carries no proof, and nothing is rendered.</summary>
    public static Task<ServedPageRead> OfAnswerAsync(IPositionedEventReader reader, LifecycleVerifier verifier, PostId answer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return ReadAsync(reader, verifier, _ => [ReadClause.Aggregates([answer.Value]), ReadClause.Keys()], withActa: false, _ => RenderedSet.Empty, cancellationToken);
    }

    private static async Task<ServedPageRead> ReadAsync(
        IPositionedEventReader reader,
        LifecycleVerifier verifier,
        Func<IReadOnlyList<AppendedEvent>, IReadOnlyList<ReadClause>> first,
        bool withActa,
        Func<ServedContext, RenderedSet> render,
        CancellationToken cancellationToken,
        HashSet<string>? candidates = null,
        long after = 0,
        ICollection<(string PostId, long Seq)>? ownWindow = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);

        // The posts whose own streams stage 2 reads, remembered for stage 3: this plan is made for this one request and its stages run once, in order.
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var mayServe = new HashSet<string>(StringComparer.Ordinal);
        // A page of a board (errata G92) is made for its candidates alone: stage 2 reads the candidates' streams, corrections, chains, signals and answers. Stage 3 also decides the answers a candidate question lists (the question states how many it
        // serves, R9.69), so its seed holds the answers to a candidate question as well: their own streams and their authors' lifecycles are read. Every other route is made for every post
        // the first stage read.
        var questions = new HashSet<string>(StringComparer.Ordinal);
        // The caller's own window states, for each answer in it, how many answers the question has (errata G133): the question of every window answer, whose served answers stage 2 reads and stage 3 decides.
        var siblingParents = new HashSet<string>(StringComparer.Ordinal);
        Func<PostView, bool>? secondSeed = candidates is null ? null : p => candidates.Contains(p.PostId);
        // The caller's own window (errata G108): the posts that name a candidate as parent are read whole, of any candidate kind and not of a question alone, because a reply is a comment on the post.
        Func<PostView, bool>? thirdSeed = candidates is null ? null : ownWindow is not null
            ? p => candidates.Contains(p.PostId) || (p.Parent is not null && (candidates.Contains(p.Parent) || siblingParents.Contains(p.Parent)))
            : p => candidates.Contains(p.PostId) || (p.Parent is not null && questions.Contains(p.Parent));
        IReadOnlyList<ReadClause> SecondStage(IReadOnlyList<AppendedEvent> rows)
        {
            if (ownWindow is not null)
            {
                foreach (var r in rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType)) ownWindow.Add((r.AggregateId.Value, r.Seq.Value));
                var window = PostsOf(rows);
                candidates!.UnionWith(window.Select(p => p.PostId));
                siblingParents.UnionWith(window.Where(p => IsKind(p, PostKind.Answer) && p.Parent is not null).Select(p => p.Parent!));
                return [.. Second(rows, streamed, secondSeed), ReadClause.ChildrenOf(window.Where(p => !IsKind(p, PostKind.Question)).Select(p => p.PostId).Concat(siblingParents))];
            }

            if (candidates is not null)
            {
                var afterSeq = rows.Where(r => r.Seq.Value > after).Select(r => r.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
                var named = PostsOf(rows).Where(p => afterSeq.Contains(p.PostId)).ToArray();
                candidates.UnionWith(named.Select(p => p.PostId));
                questions.UnionWith(named.Where(p => IsKind(p, PostKind.Question)).Select(p => p.PostId));
            }

            return Second(rows, streamed, secondSeed);
        }

        var plan = ReadPlan.Staged(rows => [.. first(rows), .. (withActa ? [ReadClause.Heads()] : Array.Empty<ReadClause>())], SecondStage, rows => Third(rows, streamed, mayServe, thirdSeed, coverContextAuthors: candidates is not null));

        // The acta stage (errata G89, ruling 1): the reader hands the rows of every stage, each with its log index, to this function inside the plan's transaction; it folds them as the page will and names the posts the
        // response renders, so the proofs read are exactly the proofs served. The folds are kept and reused for the final slice (the rows are the same), so a page does not verify its rows twice.
        Folds? actaFolds = null;
        if (withActa)
            plan = plan.WithActa(partial =>
            {
                var folds = new Folds(partial, verifier.OfSlice(partial), mayServe);
                actaFolds = folds;
                return [.. render(folds.Context).Posts.Select(p => p.PostId)];
            });

        var slice = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        var folds = actaFolds is { } kept && kept.Slice.Rows.Count == slice.Rows.Count ? kept : new Folds(slice, verifier.OfSlice(slice), mayServe);
        return new ServedPageRead(slice, folds, withActa, render);
    }

    private static ImmutableArray<PostView> PostsOf(IReadOnlyList<AppendedEvent> rows) =>
        PostProjector.Fold([.. rows.Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType)]);

    private static bool IsKind(PostView post, PostKind kind) => PostKinds.TryParse(post.Kind, out var parsed) && parsed == kind;

    /// <summary>
    /// Stage 2. <paramref name="seed"/> is the search route's (errata G88, amendment 1): the posts the render context is made for, a page's hits and not the four hundred candidates ranking read. Absent, every post
    /// the earlier stage returned is a seed, as every other route reads it, byte for byte. <paramref name="streamed"/> receives the id of every post whose own stream this stage reads.
    /// </summary>
    internal static IReadOnlyList<ReadClause> Second(IReadOnlyList<AppendedEvent> rows, HashSet<string> streamed, Func<PostView, bool>? seed = null)
    {
        var posts = PostsOf(rows);
        if (seed is not null) posts = [.. posts.Where(seed)];
        var answerParents = posts.Where(p => IsKind(p, PostKind.Answer) && p.Parent is not null).Select(p => p.Parent!).ToArray();
        streamed.UnionWith(posts.Select(p => p.PostId));
        streamed.UnionWith(answerParents);
        return
        [
            // The seeds' own streams: the moderation of each (R10.36), and for a question the acceptances in it (R9.36).
            ReadClause.Aggregates(posts.Select(p => p.PostId)),

            // The stream of the thread an answer is attached to (its acceptance, R8.68). The authors' own streams (lifecycle, standing) are read in stage 3 with every other author the read found.
            ReadClause.Aggregates(answerParents),

            // The votes and verifications that target any of these digests (R8.57), and the answers to each question (R9.69).
            ReadClause.SignalsOn(posts.Select(p => p.Digest)),
            ReadClause.ChildrenOf(posts.Where(p => IsKind(p, PostKind.Question)).Select(p => p.PostId)),

            // The corrections of each seed and of the question an answer is attached to, one hop, with their streams: superseded_by (R9.28, R9.32) and whether the question was revised before the answer (R9.71).
            ReadClause.CorrectionsOf(posts.Select(p => p.PostId).Concat(answerParents)),

            // The chain of each revision back to its root, with its streams: revises (R9.70), the thread an accepted flag is decided in (R9.46) and where a revision is placed in a thread (R8.75, R9.48).
            ReadClause.ChainOf(posts.Where(p => IsKind(p, PostKind.Revision)).Select(p => p.PostId)),
        ];
    }

    /// <summary>
    /// Stage 3. For the search route (errata G88, amendment 2, c1), <paramref name="seed"/> limits what the stage names to the posts the page was read for.
    /// </summary>
    internal static IReadOnlyList<ReadClause> Third(IReadOnlyList<AppendedEvent> rows, HashSet<string> streamed, HashSet<string> mayServe, Func<PostView, bool>? seed = null, bool coverContextAuthors = false)
    {
        var everything = PostsOf(rows);
        var posts = seed is null ? everything : [.. everything.Where(seed)];
        mayServe.UnionWith(posts.Select(p => p.PostId));
        var corrections = CorrectionIndex.Fold(everything, static _ => true);
        var byId = everything.GroupBy(p => p.PostId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var byDigest = new Dictionary<string, PostView>(StringComparer.Ordinal);
        foreach (var post in everything) byDigest.TryAdd(post.Digest, post);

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

        // A page of a board (errata G92) is made for a few of the board's posts, so the question an answer is attached to, and the actor of an acceptance, may be by an author none of the page's seeds is: their lifecycle
        // is read too, or their posts (the question's revisions, R9.71) would be left out of the folds as uncovered and "not revised" said of a question that was.
        // The same for the votes and verifications on the page's digests (R8.57): each caster's standing, and the signal's own moderation, decide the level the page states.
        var signals = coverContextAuthors ? everything.Where(p => PostKinds.TryParse(p.Kind, out var k) && !PostKinds.IsDiscussion(k)).ToArray() : [];
        var authors = posts.Select(p => p.Author).Concat(coverContextAuthors ? questionAuthors.Concat(acceptanceActors).Concat(signals.Select(p => p.Author)) : []).Distinct(StringComparer.Ordinal).ToArray();

        // The originals the revisions among the seeds (the posts stage 2 read the streams of) correct, those stage 2 did not ask the corrections of: the post a revision names as its predecessor is read by its chain, and its successors decide the fork the revision is one branch of (R9.43).
        var originals = everything
            .Where(p => streamed.Contains(p.PostId) && IsKind(p, PostKind.Revision) && p.Prev is not null && byDigest.TryGetValue(p.Prev, out var original) && CorrectionIndex.IsCorrection(p, original))
            .Select(p => byDigest[p.Prev!].PostId)
            .Where(id => !streamed.Contains(id));

        // The posts stage 2's clauses read whole, each with its stream, and that stage 3 therefore asks nothing of: the corrections of a seed (a revision by its author naming its digest) and the chain of a revision among them.
        // They are named here by the same rule the clauses read by, so that a clause that left a stream out is a page that says so (FAW3, FAW5) and not a page another request of this stage happened to complete.
        var readByClauses = new HashSet<string>(StringComparer.Ordinal);
        var asked = everything.Where(p => streamed.Contains(p.PostId)).Select(p => (p.Digest, p.Author)).ToHashSet();
        foreach (var p in everything)
            if (IsKind(p, PostKind.Revision) && p.Prev is { } prev && asked.Contains((prev, p.Author))) readByClauses.Add(p.PostId);

        foreach (var seed0 in everything.Where(p => streamed.Contains(p.PostId) && IsKind(p, PostKind.Revision)))
        {
            var current = seed0;
            while (current.Prev is { } prev && byDigest.TryGetValue(prev, out var next) && CorrectionIndex.IsCorrection(current, next) && readByClauses.Add(next.PostId))
                current = next;
        }

        return
        [
            // Every post the read holds only in part, whole: the stream of each post stage 2 did not read (the signals and the answers), and each author's lifecycle, the threads, and the answers an acceptance names.
            ReadClause.Aggregates(posts.Where(p => !streamed.Contains(p.PostId) && !readByClauses.Contains(p.PostId)).Select(p => p.PostId).Concat(signals.Select(p => p.PostId)).Concat(authors).Concat(threadRoots).Concat(acceptedAnswers.Values.Select(a => a.AnswerId))),

            // The corrections of what stage 2's rows named: the accepted answers (R9.41: the member lists the answer's corrections), the originals of the seeds' revisions (R9.43) (the answers a page renders are seeds, so their corrections were asked in stage 2).
            ReadClause.CorrectionsOf(acceptedAnswers.Values.Select(a => a.AnswerId).Concat(originals)),

            // The chain of each accepted answer back to its root: an accepted revision is a post of the page's context, and where a thread is placed (R8.75, R9.48) every revision the read holds is asked its chain root.
            ReadClause.ChainOf(acceptedAnswers.Values.Select(a => a.AnswerId)),
        ];
    }

    /// <summary>
    /// Whether the read holds the post's own stream and its author's stream whole: what the folds ask of a post (its moderation, its author's standing and lifecycle). Every post the first two stages held
    /// is covered by construction (stage 2 reads each seed's author and its posts' streams, stage 3 each author's lifecycle and the streams of the posts of authors stage 2 did not read). The posts that
    /// <b>may</b> be uncovered are the ones stage 3 itself named and no earlier stage held: the question an answer's chain root was attached to (<c>threadRoots</c>) and an accepted answer's row. They are
    /// context only (nothing a response serves asks a fold about them), and are left out of the folds rather than decided from a stream nobody read.
    /// </summary>
    private static bool Covered(LogSlice slice, PostView post) => slice.Scope.CoversAggregate(post.PostId) && slice.Scope.CoversAggregate(post.Author);

    private static ServedContext BuildContext(LogSlice slice, VerifiedLog verified, ImmutableArray<PostView> all, IReadOnlySet<string> mayServe)
    {
        // A post a response can serve that the folds cannot decide from is a fault of this read and a 500, never a post dropped from the answer: "the post is not revised", "no answers" and "not accepted" would be said of it
        // with nothing to show the page is short (RB2's rule). Only a post stage 3 alone named may be uncovered, and it is dropped.
        foreach (var post in all)
            if (!Covered(slice, post) && mayServe.Contains(post.PostId))
                throw new OutOfScopeException("the stream or the author of a post the page may serve");

        var posts = ImmutableArray.CreateRange(all.Where(p => Covered(slice, p)));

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
            CorrectionIndex.Fold(posts, Servable, slice.Scope),
            AcceptedAnswerIndex.Fold([.. slice.Rows.Select(r => r.Event)], posts, Servable, slice.Scope),
            null);
    }
}

/// <summary>What a page renders: the posts, in render order, and for the batch route the state of each digest asked.</summary>
/// <param name="Posts">The posts rendered, in order.</param>
/// <param name="Citations">The batch route's states.</param>
/// <param name="More">Whether a served candidate remains beyond the last post rendered (a board's page, errata G92); false for every other page.</param>
public sealed record RenderedSet(ImmutableArray<PostView> Posts, ImmutableArray<CitationState> Citations, bool More = false)
{
    public static RenderedSet Empty { get; } = new([], []);

    public static RenderedSet Of(IEnumerable<PostView> posts) => new([.. posts], []);
}

/// <summary>
/// The set of posts each route renders (errata G89, ruling 1), one function per route kind over the page's folds. The route iterates what <see cref="ServedPageRead.Rendered"/> returns from these, and the plan's acta
/// stage reads the proofs of exactly these posts: a rendered post this set does not name has no proof held, and asking for one is <see cref="OutOfScopeException"/>.
/// </summary>
public static class Rendering
{
    private static bool ServedToReaders(PostView p) => PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsServedToReaders(kind);

    private static bool Discussion(PostView p) => PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsDiscussion(kind);

    /// <summary>The post <paramref name="postId"/>, when it is served and a kind readers are served (a vote is never served before its epoch is sealed, R8.55).</summary>
    public static IEnumerable<PostView> Post(ServedContext ctx, string postId)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Posts.Where(p => p.PostId == postId && ctx.Servable(p.PostId) && ServedToReaders(p)).Take(1);
    }

    /// <summary>The answers the Forum serves the question <paramref name="questionId"/> (R9.69): the duplicate refusal's thread.</summary>
    public static IEnumerable<PostView> AnswersOf(ServedContext ctx, string questionId)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var question = ctx.Posts.FirstOrDefault(v => string.Equals(v.PostId, questionId, StringComparison.Ordinal));
        return question is null ? [] : ctx.Accepted.ServedAnswersOf(question);
    }

    /// <summary>The state of each digest asked and the post each resolves to (R9.10): one state per element, in the order asked.</summary>
    public static RenderedSet Digests(ServedContext ctx, IReadOnlyList<string?> asked)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(asked);
        var states = ImmutableArray.CreateRange(asked.Select(d => CitationCheck.Resolve(d, ctx.Posts, ctx.Servable)));
        return new RenderedSet([.. states.Select(s => s.Post).OfType<PostView>()], states);
    }

    /// <summary>The thread rooted at <paramref name="root"/>, served discussion posts only (R9.46, R9.48).</summary>
    public static IEnumerable<PostView> Thread(ServedContext ctx, PostId root)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return PostProjector.Thread(ctx.Posts, root, ctx.Corrections).Where(p => ctx.Servable(p.PostId) && Discussion(p));
    }

    /// <summary>
    /// The served posts of the caller's own window (errata G108, R9.92), newest first by the order the log holds them: every candidate the window's statement named that the Forum serves (R10.36) and is a kind readers are served. The
    /// one function the acta stage and the route both use, so the proofs read are the proofs served.
    /// </summary>
    public static IEnumerable<PostView> OwnWindow(ServedContext ctx, IReadOnlySet<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(candidates);

        return ctx.Posts.Where(p => candidates.Contains(p.PostId) && ctx.Servable(p.PostId) && ServedToReaders(p)).Reverse();
    }

    /// <summary>
    /// The first <paramref name="limit"/> served discussion posts of the board <paramref name="board"/> among <paramref name="candidates"/> (errata G92, R9.85), in <c>seq</c> order, and whether another served candidate follows.
    /// The candidates are the first <c>limit + 1</c> posts the index does not name for moderation and every one it does, after the cursor's position, so a candidate that moderation withholds vanishes from the merge and the
    /// page is topped up from the rest. It is the one function the acta stage and the route both use.
    /// </summary>
    public static RenderedSet BoardPage(ServedContext ctx, string board, IReadOnlySet<string> candidates, int limit)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(candidates);

        var served = ctx.Posts.Where(p => candidates.Contains(p.PostId) && p.Board == board && ctx.Servable(p.PostId) && Discussion(p)).Take(limit + 1).ToArray();
        return new RenderedSet([.. served.Take(limit)], [], served.Length > limit);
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
