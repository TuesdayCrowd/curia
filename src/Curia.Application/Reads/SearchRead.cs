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
using Curia.Domain.Search;

namespace Curia.Application.Reads;

/// <summary>
/// What a search decides from, read for one request (errata G88, R9.81, R11.119; amendments 1 to 3): the docs of the index and the event rows they name, in <b>one</b> read plan of <see cref="ReadPlan.SearchPlanStages"/>
/// stages and one snapshot, and the existing folds run over exactly those rows. It writes no second implementation of any fold: the levels are <see cref="VerificationProjector"/>'s, the dispute mark is
/// <see cref="DisputedPosts"/>'s, the standing is <see cref="VerifiedLog.StandingOf"/>, the ranking is <see cref="HybridSearch.Rank"/> (the base's tail, unchanged), and a hit is rendered from the
/// <see cref="CorrectionIndex"/> and <see cref="AcceptedAnswerIndex"/> over the rows the page was read for.
///
/// <para><b>A statement over the index never decides moderation (R11.119).</b> The docs a moderation record names, and the docs of any digest such a doc bears (twins travel together), come back whole as the
/// <i>named</i> side, and the application decides each from the plan's own moderation rows (<c>Aggregates</c> of the subjects, stage 2); every other doc is served by construction and comes back limited.</para>
///
/// <para><b>It decides from what was read and says so when it cannot.</b> A question about a post the page was not read for (<see cref="OutOfScopeException"/>) is a fault of the Forum and a <c>500</c>, never
/// an answer of "none". Nothing is carried to the next request: no field of this class is static.</para>
///
/// <para><b>The stages.</b> 1: the published keys, the heads, the moderation subjects and the docs (keyword or listing, the vector neighbours', each named filter's probe), whose event rows are read with them. 2: the
/// moderation streams of the subjects, the authors' lifecycles and the signals on the candidates' digests. 3: the lifecycles of the signals' authors: ranking is decidable. 4: ranking runs, and the page's render
/// context is read for its hits only (<see cref="ServedPageRead"/>'s second stage over the page's seeds). 5: what that named (the third stage, without the answers' authors: a hit states how many answers a question
/// has and never lists them).</para>
/// </summary>
public sealed class SearchRead
{
    private readonly LifecycleVerifier _verifier;
    private readonly HybridSearch _search;
    private readonly SearchIndexRules _rules;
    private readonly PreparedSearch _prepared;
    private readonly string? _boardWire;
    private readonly string? _authorWire;

    private ReadClause? _keyword;
    private ReadClause? _vector;
    private ReadClause? _authorProbe;
    private Result<SearchPage>? _page;
    private Ranking? _ranking;
    private ImmutableHashSet<string> _pageIds = [];

    private LogSlice? _slice;
    private VerifiedLog? _verified;
    private ImmutableArray<PostView> _posts;
    private CorrectionIndex? _corrections;
    private AcceptedAnswerIndex? _accepted;
    private PageActa? _acta;
    private Func<string, bool>? _servable;

    private SearchRead(LifecycleVerifier verifier, HybridSearch search, SearchIndexRules rules, PreparedSearch prepared, string? boardWire, string? authorWire)
    {
        _verifier = verifier;
        _search = search;
        _rules = rules;
        _prepared = prepared;
        _boardWire = boardWire;
        _authorWire = authorWire;
    }

    /// <summary>The snapshot's own end of the log: R9.7's corpus bound of a first page.</summary>
    public long HighWater => Slice.HighWater.Value;

    /// <summary>The rows, with their log indices, and what was read for.</summary>
    public LogSlice Slice => _slice ?? throw new InvalidOperationException("The read has not run.");

    /// <summary>R6.18's proofs of the plan's own snapshot; null where the whole-log fold would fail.</summary>
    public IActaView? Acta => _acta;

    /// <summary>The standing of each author the ranking read.</summary>
    public ImmutableDictionary<string, AgentStanding> Standings => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Standings;

    /// <summary>R8.57's levels, the ones that ranked the page.</summary>
    public VerificationFold Verification => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Verification;

    /// <summary>R6.57's marks, the ones that ranked the page.</summary>
    public DisputedPosts Disputed => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Disputed;

    /// <summary>R9.32's successors of the page's hits.</summary>
    public CorrectionIndex Corrections => _corrections ?? throw new InvalidOperationException("The read has not run.");

    /// <summary>R9.36's accepted answers and the counts beside them, for the page's hits.</summary>
    public AcceptedAnswerIndex Accepted => _accepted ?? throw new InvalidOperationException("The read has not run.");

    /// <summary>R10.36's serving filter by post id, decided by the partition: a post no moderation record names is served, and a named one as the verifier says.</summary>
    public Func<string, bool> Servable => _servable ?? throw new InvalidOperationException("The read has not run.");

    /// <summary>The page ranking made (the same value every time it is asked): <see cref="HybridSearch.Search"/> returns it.</summary>
    internal Result<SearchPage> PageFor(PreparedSearch prepared)
    {
        if (!ReferenceEquals(prepared, _prepared)) throw new InvalidOperationException("This read was made for another search.");
        return _page ?? throw new InvalidOperationException("The read has not run.");
    }

    /// <summary>
    /// The view of a hit's post for the response (<c>ToResponse</c>'s first parameter). A post the page was not read for throws <see cref="OutOfScopeException"/>: its corrections, answers and acceptance were not read, and
    /// "none" would be said of them.
    /// </summary>
    public PostView ViewOf(string postId)
    {
        if (!_pageIds.Contains(postId)) throw new OutOfScopeException("a post that is not on the page");
        return _posts.First(p => string.Equals(p.PostId, postId, StringComparison.Ordinal));
    }

    /// <summary>
    /// The names of the filters the request named that no served post bears (R9.55, R9.82): judged on each alone, on the log as it stands, from the docs of the index in this snapshot. A filter whose probe was not read
    /// throws <see cref="OutOfScopeException"/>.
    /// </summary>
    public ImmutableArray<string> Unmatched()
    {
        var servable = _servable ?? throw new InvalidOperationException("The read has not run.");
        var unmatched = ImmutableArray.CreateBuilder<string>(2);
        if (_boardWire is not null && !BoardBears(_boardWire, servable)) unmatched.Add("board");
        if (_authorWire is not null && !Bears(_authorProbe, servable)) unmatched.Add("author");
        return unmatched.ToImmutable();
    }

    /// <summary>
    /// Whether a served discussion post is on the board the stored payloads name: the first one outside the moderated posts (the clause's rows) or one a record names that the verifier still serves (the rows of that post's
    /// own stream). A read that did not ask for the board's posts or the subjects throws <see cref="OutOfScopeException"/>.
    /// </summary>
    private bool BoardBears(string board, Func<string, bool> servable) => BoardBearsServed(Slice, board, servable);

    /// <summary>
    /// Whether a served discussion post is on <paramref name="board"/> as the stored payloads name it, in <paramref name="slice"/>: the first one outside the moderated posts (the clause's rows) or one a record names that the
    /// verifier still serves (the rows of that post's own stream). One definition for search's <c>unmatched_filters</c> and the inbox's. A read that did not ask for the board's posts or the subjects throws <see cref="OutOfScopeException"/>.
    /// </summary>
    internal static bool BoardBearsServed(LogSlice slice, string board, Func<string, bool> servable)
    {
        if (!slice.Scope.CoversBoardDiscussion(board) || !slice.Scope.CoversModerationSubjects)
            throw new OutOfScopeException("the discussion posts of the board named");

        return PostsOf(slice.Rows).Any(p =>
            string.Equals(p.Board, board, StringComparison.Ordinal) && PostKinds.TryParse(p.Kind, out var kind) && PostKinds.IsDiscussion(kind) && servable(p.PostId));
    }

    private bool Bears(ReadClause? probe, Func<string, bool> servable)
    {
        if (probe is null) throw new OutOfScopeException("a filter whose docs were not read");
        var result = Slice.DocsOf(probe);
        return !result.Unnamed.IsEmpty || result.Named.Any(d => servable(d.Doc.PostId));
    }

    /// <summary>Reads what the search decides from, in one plan, and ranks (stage 4).</summary>
    public static async Task<SearchRead> ReadAsync(
        IPositionedEventReader reader,
        LifecycleVerifier verifier,
        HybridSearch search,
        SearchIndexRules rules,
        PreparedSearch prepared,
        string? boardWire,
        string? authorWire,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(prepared);

        var read = new SearchRead(verifier, search, rules, prepared, boardWire, authorWire);
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var mayServe = new HashSet<string>(StringComparer.Ordinal);

        var plan = ReadPlan.StagedWithView(
            read.First,
            read.Second,
            read.Third,
            view => read.Fourth(view, streamed),
            view => read.Fifth(view, streamed, mayServe)).WithActa(_ => [.. read._pageIds]);

        var slice = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        read.Finish(slice);
        return read;
    }

    private DocFilter FilterOf()
    {
        var q = _prepared.Query;
        var kinds = q.Kinds.IsDefault ? [] : q.Kinds.Select(PostKinds.Wire).Distinct(StringComparer.Ordinal).ToImmutableArray();
        var tags = q.Tags.IsDefault ? [] : q.Tags.Select(t => SearchIndex.Key(_rules.Fold.Fold(t))).Distinct(StringComparer.Ordinal).ToImmutableArray();
        return new DocFilter(q.Board?.Value, kinds, tags, q.Author?.Value);
    }

    private ScoreTerms ScoreOf(QueryTerms terms)
    {
        ImmutableArray<TermWeight> Weights(Func<string, string> key) =>
            [.. terms.Terms.GroupBy(key, StringComparer.Ordinal).Select(g => new TermWeight(g.Key, g.Count()))];

        return new ScoreTerms(Weights(SearchIndex.Key), Weights(t => SearchIndex.Key(_rules.Fold.Fold(t))));
    }

    private List<ReadClause> First(StageView view)
    {
        var q = _prepared.Query;
        var clauses = new List<ReadClause> { ReadClause.Keys(), ReadClause.Heads(), ReadClause.ModerationSubjects() };
        var bound = q.Cursor?.CorpusBound;
        var filter = FilterOf();

        // R9.72: a text of only listed words lists no post; a listing is a text with no token.
        var terms = LexicalSearch.SearchTerms(q.Text);
        if (!(terms.HadToken && terms.Terms.IsEmpty))
        {
            _keyword = ReadClause.ScoredDocs(new DocsRequest(filter, terms.HadToken ? ScoreOf(terms) : null, Ranked: true, Digests: null, bound, PlainLimit: null, _rules));
            clauses.Add(_keyword);
        }

        var digests = NeighbourDigests();
        if (!digests.IsEmpty)
        {
            _vector = ReadClause.IndexedDocs(new DocsRequest(filter, null, Ranked: false, digests, bound, PlainLimit: null, _rules));
            clauses.Add(_vector);
        }

        // R9.55, R9.82: each named filter alone, on the current log (no bound), one unnamed doc is proof enough and every named one is read.
        if (_authorWire is not null)
        {
            _authorProbe = ReadClause.IndexedDocs(new DocsRequest(new DocFilter(null, [], [], _authorWire), null, Ranked: false, null, null, PlainLimit: 1, _rules));
            clauses.Add(_authorProbe);
        }

        return clauses;
    }

    /// <summary>The digests of the neighbours at or above the cosine line, in the index's order: nearest first, nothing after the line is closer.</summary>
    private ImmutableArray<string> NeighbourDigests()
    {
        var digests = new List<string>();
        foreach (var match in _prepared.Neighbours)
        {
            if (1.0 - match.Distance < _search.MinimumCosine) break;
            digests.Add(match.Digest);
        }

        return [.. digests.Distinct(StringComparer.Ordinal)];
    }

    private IEnumerable<DocRow> CandidateDocs(LogSlice partial)
    {
        foreach (var clause in new[] { _keyword, _vector })
        {
            if (clause is null) continue;
            var result = partial.DocsOf(clause);
            foreach (var d in result.Unnamed.Concat(result.Named)) yield return d.Doc;
        }
    }

    private IReadOnlyList<ReadClause> Second(StageView view)
    {
        var partial = view.Partial;
        var docs = CandidateDocs(partial).ToArray();
        var subjects = partial.Rows.Where(r => r.Event.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.Event.AggregateId.Value).ToArray();

        return
        [
            // The moderation streams of every post a record names: what decides the named side.
            ReadClause.Aggregates(subjects),

            // The lifecycle (and so the standing and the dispute mark) of every candidate's author.
            ReadClause.Aggregates(docs.Select(d => d.Author)),

            // The votes and verifications on every candidate's digest (R8.57).
            ReadClause.SignalsOn(docs.Select(d => d.Digest)),

            // R9.55, R9.58: a board is judged by the board the stored payload names, as the list of boards and the per-board listing judge it (a payload that differs from its canonical form is read as it is stored: LOB45),
            // so the probe is the first served discussion post of that payload board outside the moderated posts (the clause of board_new), and the posts a record names are in the rows of their own streams, above.
            .. _boardWire is null ? Array.Empty<ReadClause>() : [ReadClause.BoardDiscussionOutside(_boardWire, subjects.Distinct(StringComparer.Ordinal).ToArray(), 1)],
        ];
    }

    internal static ImmutableArray<PostView> PostsOf(IEnumerable<PositionedEvent> rows) =>
        PostProjector.Fold([.. rows.Select(r => r.Event).Where(r => r.Event.Type.Value == PostProjector.PostAcceptedType)]);

    private IReadOnlyList<ReadClause> Third(StageView view) => SignalAuthors(view);

    /// <summary>The third stage of a ranked read: the signals' authors, whose standing and dispute mark ranking asks (a disputed signal carries no weight). Shared by search and the inbox.</summary>
    internal static IReadOnlyList<ReadClause> SignalAuthors(StageView view)
    {
        var signalAuthors = PostsOf(view.Rows)
            .Where(p => PostKinds.TryParse(p.Kind, out var kind) && PostKinds.RequiresTarget(kind))
            .Select(p => p.Author);
        return [ReadClause.Aggregates(signalAuthors)];
    }

    internal static bool IsKind(PostView post, PostKind kind) => PostKinds.TryParse(post.Kind, out var parsed) && parsed == kind;

    private IReadOnlyList<ReadClause> Fourth(StageView view, HashSet<string> streamed)
    {
        var ranking = Rank(view.Partial);
        _ranking = ranking;
        _page = ranking.Page;

        // The page's own render context: its hits' authors' posts with their streams, the answers of its questions and the parents of its answers.
        var hits = ranking.Page.TryGetValue(out var page, out _) ? page!.Results.Select(r => r.Post.PostId).ToImmutableHashSet(StringComparer.Ordinal) : [];
        _pageIds = hits;
        return ServedPageRead.Second([.. view.Rows.Select(r => r.Event)], streamed, p => hits.Contains(p.PostId));
    }

    private IReadOnlyList<ReadClause> Fifth(StageView view, HashSet<string> streamed, HashSet<string> mayServe) => RenderThird(view, streamed, mayServe, _pageIds);

    /// <summary>
    /// The third stage of a page's render (stage 5 of the search plan): what the page's hits are rendered from, and nothing more: the hits themselves, the correction chain each belongs to, and the answers of the questions among
    /// them. Shared by search and the inbox (errata G87, seventh part).
    /// </summary>
    internal static IReadOnlyList<ReadClause> RenderThird(StageView view, HashSet<string> streamed, HashSet<string> mayServe, ImmutableHashSet<string> pageIds)
    {
        var rows = view.Rows.Select(r => r.Event).ToArray();
        var posts = PostsOf(view.Rows);
        var onPage = posts.Where(p => pageIds.Contains(p.PostId)).ToArray();
        var pageAuthors = onPage.Select(p => p.Author).ToHashSet(StringComparer.Ordinal);
        var pageQuestions = onPage.Where(p => IsKind(p, PostKind.Question)).Select(p => p.PostId).ToHashSet(StringComparer.Ordinal);

        // What the page's hits are rendered from, and nothing more: the hits themselves, the correction chain each belongs to (a revision is a correction by the original's author, so the chain is among the hit's author's
        // posts, read in stage 4), and the answers of the questions among them. An answer of a page author that is no hit's chain and no answer to a hit is read by no hit, so what it names is not read.
        var authorPosts = posts.Where(p => pageAuthors.Contains(p.Author)).ToArray();
        var members = new HashSet<string>(onPage.Select(p => p.PostId), StringComparer.Ordinal);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var p in authorPosts)
            {
                if (members.Contains(p.PostId)) continue;
                var linked = authorPosts.Any(m => members.Contains(m.PostId) && string.Equals(m.Author, p.Author, StringComparison.Ordinal)
                    && ((p.Prev is not null && string.Equals(p.Prev, m.Digest, StringComparison.Ordinal)) || (m.Prev is not null && string.Equals(m.Prev, p.Digest, StringComparison.Ordinal))));
                if (linked) changed |= members.Add(p.PostId);
            }
        }

        // The question an answer hit is attached to is read for what the answer states of it (R9.71: whether its author revised it before or after the answer was posted), so its author's lifecycle and posts are read too.
        var answerQuestions = onPage.Where(p => IsKind(p, PostKind.Answer) && p.Parent is not null).Select(p => p.Parent!).ToHashSet(StringComparer.Ordinal);
        return ServedPageRead.Third(rows, streamed, mayServe, p => members.Contains(p.PostId) || answerQuestions.Contains(p.PostId) || (p.Parent is not null && pageQuestions.Contains(p.Parent)), readAnswerAuthors: false);
    }

    /// <summary>R10.36's serving filter by post id, decided by the partition: a post no moderation record names is served, and a named one as the verifier says.</summary>
    internal static Func<string, bool> ServableOf(VerifiedLog verified, HashSet<string> subjects) =>
        postId => !subjects.Contains(postId) || verified.ModerationOf(postId) is not { } state || state.MayServe;

    /// <summary>The aggregate ids of the moderation records among <paramref name="events"/>: the posts a record names, honoured or not (the second stage of the plans that read them).</summary>
    internal static IEnumerable<string> SubjectsOfEvents(IEnumerable<AppendedEvent> events) =>
        events.Where(r => r.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.AggregateId.Value);

    /// <summary>The aggregate ids of the moderation records among <paramref name="rows"/>: the posts a record names, honoured or not.</summary>
    internal static HashSet<string> SubjectsOf(IEnumerable<PositionedEvent> rows) =>
        new(rows.Where(r => r.Event.Event.Type.Value == FlagProjector.ModerationAppliedType).Select(r => r.Event.AggregateId.Value), StringComparer.Ordinal);

    private sealed record Ranking(
        Result<SearchPage> Page,
        ImmutableDictionary<string, AgentStanding> Standings,
        VerificationFold Verification,
        DisputedPosts Disputed,
        Func<string, bool> Servable);

    /// <summary>What ranking (and a page's render) is decided from, over the rows the first three stages read: one verifier, the serving filter by partition, and the folds of the standing, the dispute mark and the verification levels.</summary>
    internal sealed record RankContext(
        VerifiedLog Verified,
        Func<string, bool> Servable,
        ImmutableDictionary<string, AgentStanding> Standings,
        DisputedPosts Disputed,
        VerificationFold Verification,
        IReadOnlyDictionary<long, AppendedEvent> BySeq);

    /// <summary>
    /// The folds the ranking context runs over every post the read holds whose author's stream it read: the candidates and the signals, never a post a probe alone named. The one definition: search ranks with it and the inbox
    /// renders its page with it (errata G87, seventh part), so a hit's level, standing and dispute mark are the same function of the same rows on both routes.
    /// </summary>
    internal static RankContext ContextOf(LifecycleVerifier verifier, LogSlice partial)
    {
        var verified = verifier.OfSlice(partial);
        var subjects = SubjectsOf(partial.Rows);
        var servable = ServableOf(verified, subjects);
        var bySeq = partial.Rows.ToDictionary(r => r.Event.Seq.Value, r => r.Event);

        var posts = PostsOf(partial.Rows).Where(p => partial.Scope.CoversAggregate(p.Author)).ToImmutableArray();
        var standings = ImmutableDictionary.CreateBuilder<string, AgentStanding>(StringComparer.Ordinal);
        foreach (var author in posts.Select(p => p.Author).Distinct(StringComparer.Ordinal))
            if (AgentId.Parse(author).TryGetValue(out var agent, out _) && verified.StandingOf(agent!) is { } standing)
                standings[author] = standing;

        var built = standings.ToImmutable();
        var disputed = DisputedPosts.Fold(verified, posts);
        var verification = VerificationProjector.Fold(posts, built, servable, disputed);
        return new RankContext(verified, servable, built, disputed, verification, bySeq);
    }

    /// <summary>Ranks over what the first three stages read: the candidates of each channel and the folds of the same snapshot.</summary>
    private Ranking Rank(LogSlice partial)
    {
        var context = ContextOf(_verifier, partial);
        var servable = context.Servable;
        var bySeq = context.BySeq;
        var built = context.Standings;
        var disputed = context.Disputed;
        var verification = context.Verification;

        SearchablePost Searchable(DocRow doc)
        {
            if (!bySeq.TryGetValue(doc.Seq, out var row) || SearchProjector.TryRead(row) is not { } post)
                throw new OutOfScopeException("the event row of a doc the index named");

            return post with { Owner = built.TryGetValue(post.Author, out var s) ? s.OwnerId : null };
        }

        // The keyword channel: the unnamed side and the named docs moderation serves, best first, the first of each digest, at the channel's depth.
        var lexical = ImmutableArray<SearchHit>.Empty;
        if (_keyword is not null)
        {
            var result = partial.DocsOf(_keyword);
            var merged = result.Unnamed.Concat(result.Named.Where(d => servable(d.Doc.PostId)))
                .OrderByDescending(d => d.Score).ThenBy(d => d.Doc.Seq);
            lexical = [.. DocsPartition.FirstOfEachDigest(merged).Take(DocsPartition.Depth)
                .Select(d => new SearchHit(Searchable(d.Doc), d.Score, new RankExplanation(d.TitleMatches, d.BodyMatches, d.TagMatches, d.Score)))];
        }

        // The vector channel: the neighbours kept where they are in the served, filtered corpus, nearest first, at or above the cosine line; a digest resolves to its first served post.
        var vector = ImmutableArray<VectorHit>.Empty;
        if (_vector is not null)
        {
            var result = partial.DocsOf(_vector);
            var byDigest = new Dictionary<string, DocRow>(StringComparer.Ordinal);
            foreach (var d in result.Unnamed.Concat(result.Named.Where(n => servable(n.Doc.PostId))).OrderBy(d => d.Doc.Seq))
                byDigest.TryAdd(d.Doc.Digest, d.Doc);

            var hits = ImmutableArray.CreateBuilder<VectorHit>();
            foreach (var match in _prepared.Neighbours)
            {
                var cosine = 1.0 - match.Distance;
                if (cosine < _search.MinimumCosine) break;
                if (byDigest.TryGetValue(match.Digest, out var doc)) hits.Add(new VectorHit(Searchable(doc), cosine));
            }

            vector = hits.ToImmutable();
        }

        var page = _search.Rank(_prepared, new SearchCandidates(partial.HighWater.Value, lexical, vector, verification, disputed));
        return new Ranking(page, built, verification, disputed, servable);
    }

    /// <summary>What a page's hits are rendered from, over the rows the whole plan read (errata G87, seventh part: search and the inbox).</summary>
    internal sealed record RenderContext(
        VerifiedLog Verified, Func<string, bool> Servable, ImmutableArray<PostView> Posts, CorrectionIndex Corrections, AcceptedAnswerIndex Accepted, PageActa? Acta);

    /// <summary>
    /// Builds what a hit is rendered from: the render folds run over the posts whose own stream and author's stream were read, the page's and what they name; a candidate no hit needs is not among them. A page post
    /// the plan did not read the stream or the author of throws <see cref="OutOfScopeException"/>.
    /// </summary>
    internal static RenderContext RenderContextOf(LifecycleVerifier verifier, LogSlice slice, ImmutableHashSet<string> pageIds)
    {
        var verified = verifier.OfSlice(slice);
        var subjects = SubjectsOf(slice.Rows);
        var servable = ServableOf(verified, subjects);

        var covered = PostsOf(slice.Rows).Where(p => slice.Scope.CoversAggregate(p.PostId) && slice.Scope.CoversAggregate(p.Author)).ToImmutableArray();
        var posts = PostsOf(slice.Rows);
        foreach (var id in pageIds)
            if (!covered.Any(p => string.Equals(p.PostId, id, StringComparison.Ordinal)))
                throw new OutOfScopeException("the stream or the author of a post the page serves");

        return new RenderContext(
            verified,
            servable,
            posts,
            CorrectionIndex.Fold(covered, servable),
            AcceptedAnswerIndex.Fold([.. slice.Rows.Select(r => r.Event)], covered, servable),
            PageActa.Of(slice));
    }

    /// <summary>Builds what a hit is rendered from, over the rows the whole plan read.</summary>
    private void Finish(LogSlice slice)
    {
        _slice = slice;
        _ = _ranking ?? throw new InvalidOperationException("The ranking stage did not run.");
        var context = RenderContextOf(_verifier, slice, _pageIds);
        _verified = context.Verified;
        _servable = context.Servable;
        _posts = context.Posts;
        _corrections = context.Corrections;
        _accepted = context.Accepted;
        _acta = context.Acta;
    }
}
