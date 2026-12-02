using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Search;

namespace Curia.Application.Reads;

/// <summary>
/// What the inbox decides from, read for one request (errata G87, seventh part, R9.84, R11.122): the questions of the index no acceptance resolves, counted as the reader's own, the ones it answered and the open ones, the page of
/// the open ones, and the rows its hits are rendered from, in <b>one</b> read plan of <see cref="ReadPlan.SearchPlanStages"/> stages and one snapshot. The reader's own authorization is not here: it is the agent's own read set
/// (<see cref="AgentRead"/>, class A, read before this plan), and the posts it answered (<c>answered</c>) are that read's own rows.
///
/// <para>The serving filter, the ranking context, the page cut and the render are the whole-log route's own functions: <see cref="SearchRead.ServableOf"/>, <see cref="SearchRead.ContextOf"/>, <see cref="LexicalSearch.Search"/> and
/// <see cref="LexicalSearch.NextCursor"/> over the candidates, <see cref="SearchRead.RenderThird"/> and <see cref="SearchRead.RenderContextOf"/> (the stages search renders its page with). A statement over the index never
/// decides moderation (R11.119): the docs a record names come back whole and each is decided from the plan's own moderation rows.</para>
///
/// <para><b>The counts are counts and not filters</b> (R10.101): <see cref="Matching"/>, <see cref="Mine"/> and <see cref="AnsweredCount"/> are over every question the request's <c>board</c> and <c>tags</c> select, whatever the cursor.
/// A question that a post the plan did not read the stream of would decide throws <see cref="OutOfScopeException"/>. Nothing is carried to the next request.</para>
/// </summary>
public sealed class InboxRead
{
    private readonly LifecycleVerifier _verifier;
    private readonly SearchIndexRules _rules;
    private readonly AgentId _reader;
    private ImmutableHashSet<long> _answeredNamed = [];
    private readonly string? _board;
    private readonly ImmutableArray<string> _tags;
    private readonly SearchCursor? _cursor;
    private readonly int _limit;

    private ReadClause? _docs;
    private SearchRead.RankContext? _ranking;
    private ImmutableArray<SearchHit> _hits = [];
    private ImmutableHashSet<string> _pageIds = [];
    private LogSlice? _slice;
    private SearchRead.RenderContext? _render;

    private InboxRead(LifecycleVerifier verifier, SearchIndexRules rules, AgentId reader, string? board, ImmutableArray<string> tags, SearchCursor? cursor, int limit)
    {
        _verifier = verifier;
        _rules = rules;
        _reader = reader;
        _board = board;
        _tags = tags;
        _cursor = cursor;
        _limit = limit;
    }

    /// <summary>The rows, with their log indices, and what was read for.</summary>
    public LogSlice Slice => _slice ?? throw new InvalidOperationException("The read has not run.");

    /// <summary>
    /// Errata G94, fourth part (R9.89): whether the three counts are stated: the named docs of the questions the request counts number at most <see cref="CountedReads.NamedDocCountCeiling"/>. When they do not, the count loop does not run
    /// at all (it decides every named doc, and a named doc outside the page's window was not read), <see cref="Matching"/>, <see cref="Mine"/> and <see cref="AnsweredCount"/> are null and the page is the exact one all the same.
    /// </summary>
    public bool CountsStated { get; private set; }

    /// <summary>R9.39: how many open questions match the request's filters, before the personal exclusions; null when <see cref="CountsStated"/> is false.</summary>
    public int? Matching { get; private set; }

    /// <summary>How many of <see cref="Matching"/> the reader asked itself; null when the counts are not stated.</summary>
    public int? Mine { get; private set; }

    /// <summary>How many of <see cref="Matching"/> (not its own) the reader has already answered; null when the counts are not stated.</summary>
    public int? AnsweredCount { get; private set; }

    /// <summary>The page: open questions after the personal exclusions, oldest first, after the cursor, at most the limit.</summary>
    public ImmutableArray<SearchHit> Hits => _hits;

    /// <summary>The cursor for the next page, or null where the page was the last.</summary>
    public SearchCursor? Next { get; private set; }

    /// <summary>The standing of each author the ranking read.</summary>
    public ImmutableDictionary<string, AgentStanding> Standings => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Standings;

    /// <summary>R8.57's levels, the ones the page's hits are rendered with.</summary>
    public VerificationFold Verification => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Verification;

    /// <summary>R6.57's marks.</summary>
    public DisputedPosts Disputed => (_ranking ?? throw new InvalidOperationException("The read has not run.")).Disputed;

    /// <summary>R9.32's successors of the page's hits.</summary>
    public CorrectionIndex Corrections => (_render ?? throw new InvalidOperationException("The read has not run.")).Corrections;

    /// <summary>R9.36's accepted answers and the counts beside them, for the page's hits.</summary>
    public AcceptedAnswerIndex Accepted => (_render ?? throw new InvalidOperationException("The read has not run.")).Accepted;

    /// <summary>R6.18's proofs of the plan's own snapshot; null where the whole-log fold fails.</summary>
    public IActaView? Acta => (_render ?? throw new InvalidOperationException("The read has not run.")).Acta;

    /// <summary>R10.36's serving filter by post id.</summary>
    public Func<string, bool> Servable => (_render ?? throw new InvalidOperationException("The read has not run.")).Servable;

    /// <summary>The view of a hit's post for the response. A post the page was not read for throws <see cref="OutOfScopeException"/>: its corrections, answers and acceptance were not read, and "none" would be said of them.</summary>
    public PostView ViewOf(string postId)
    {
        if (!_pageIds.Contains(postId)) throw new OutOfScopeException("a post that is not on the page");
        return (_render ?? throw new InvalidOperationException("The read has not run.")).Posts.First(p => string.Equals(p.PostId, postId, StringComparison.Ordinal));
    }

    /// <summary>
    /// R9.55, R9.82: the filters the request named that no served post bears (the inbox's <c>board</c> alone), judged on the log as it stands from the docs of the snapshot: the same probe search uses.
    /// </summary>
    public ImmutableArray<string> Unmatched() =>
        _board is not null && !SearchRead.BoardBearsServed(Slice, _board, Servable) ? ["board"] : [];

    /// <summary>
    /// Reads what the inbox decides from. The questions the reader has answered are the statement's own anti-join over its answers by their parent (errata G94, B5.3), not a list the caller reads; <paramref name="board"/> and
    /// <paramref name="tags"/> are the request's filters as the route read them (tags NFC-normalized, case folded by the index's rules here).
    /// </summary>
    public static async Task<InboxRead> ReadAsync(
        IPositionedEventReader reader,
        LifecycleVerifier verifier,
        SearchIndexRules rules,
        AgentId subject,
        string? board,
        ImmutableArray<string> tags,
        SearchCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(subject);

        var read = new InboxRead(verifier, rules, subject, board, tags, cursor, Math.Clamp(limit, 1, LexicalSearch.MaximumLimit));
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var mayServe = new HashSet<string>(StringComparer.Ordinal);

        var plan = ReadPlan.StagedWithView(
            read.First,
            read.Second,
            SearchRead.SignalAuthors,
            view => read.Fourth(view, streamed),
            view => SearchRead.RenderThird(view, streamed, mayServe, read._pageIds)).WithActa(_ => [.. read._pageIds]);

        var slice = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        read.Finish(slice);
        return read;
    }

    private IReadOnlyList<ReadClause> First(StageView view)
    {
        // R9.38: a cursor of the inbox's own listing is a position in score then seq with every score zero; a score above zero precedes every post, and so starts from the first.
        var after = _cursor is { } c && c.AfterScore <= 0 ? c.AfterSequence : 0;
        var tagKeys = _tags.Select(t => SearchIndex.Key(_rules.Fold.Fold(t))).Distinct(StringComparer.Ordinal).ToImmutableArray();
        _docs = ReadClause.InboxDocs(_rules, _board, tagKeys, _reader.Value, after, _limit);
        return [ReadClause.Keys(), ReadClause.Heads(), _docs];
    }

    private IEnumerable<DocRow> Candidates(LogSlice partial)
    {
        var result = partial.DocsOf(_docs ?? throw new InvalidOperationException("The first stage did not run."));
        return result.Unnamed.Concat(result.Named).Select(d => d.Doc);
    }

    private IReadOnlyList<ReadClause> Second(StageView view)
    {
        var partial = view.Partial;
        var docs = Candidates(partial).ToArray();

        // The streams of every named, unresolved question the filters select: the counts need each of them decided (R10.101: a count is over every question the filters select, whatever the cursor), so none is left out (amendment 3, F3).
        var named = partial.DocsOf(_docs ?? throw new InvalidOperationException("The first stage did not run.")).Named.Select(d => d.Doc.PostId);

        return
        [
            // The moderation streams of the named docs: what decides the named side.
            ReadClause.Aggregates(named),

            // The lifecycle (and so the standing and the dispute mark) of every candidate's author, and the votes and verifications on every candidate's digest (R8.57).
            ReadClause.Aggregates(docs.Select(d => d.Author)),
            ReadClause.SignalsOn(docs.Select(d => d.Digest)),

            // R9.55, R9.58: a board is judged by the board the stored payload names: the first served discussion post of it that no record names (the clause of board_new) and, only when there is none, the streams of its posts.
            .. _board is null ? Array.Empty<ReadClause>() : [ReadClause.BoardDiscussionOutside(_board, 1), ReadClause.BoardDiscussionStreams(_board)],
        ];
    }

    private IReadOnlyList<ReadClause> Fourth(StageView view, HashSet<string> streamed)
    {
        var partial = view.Partial;
        var context = SearchRead.ContextOf(_verifier, partial);
        _ranking = context;

        // The page: the open questions, the unnamed page and the named ones moderation serves, in seq order, cut by the listing's own paging (the cursor's position and the limit).
        var result = partial.DocsOf(_docs!);
        _answeredNamed = ((InboxTallyResult)(result.Aggregate ?? throw new InvalidOperationException("The docs clause of the inbox did not answer a tally."))).AnsweredNamedSeqs;
        var candidates = result.Unnamed.Concat(result.Named.Where(d => IsOpen(d.Doc) && context.Servable(d.Doc.PostId)))
            .Select(d => d.Doc)
            .OrderBy(d => d.Seq)
            .Select(d => context.BySeq.TryGetValue(d.Seq, out var row) && SearchProjector.TryRead(row) is { } post ? post : throw new OutOfScopeException("the event row of a doc the index named"))
            .ToImmutableArray();

        _hits = LexicalSearch.Search(candidates, new LexicalQuery(Cursor: _cursor, Limit: _limit));
        Next = LexicalSearch.NextCursor(_hits, _limit);
        _pageIds = [.. _hits.Select(h => h.Post.PostId)];

        return ServedPageRead.Second([.. view.Rows.Select(r => r.Event)], streamed, p => _pageIds.Contains(p.PostId));
    }

    private bool IsOwn(DocRow doc) => string.Equals(doc.Author, _reader.Value, StringComparison.Ordinal);

    private bool IsOpen(DocRow doc) => !IsOwn(doc) && !_answeredNamed.Contains(doc.Seq);

    private void Finish(LogSlice slice)
    {
        _slice = slice;
        _render = SearchRead.RenderContextOf(_verifier, slice, _pageIds);

        // The counts: the unnamed docs as the index counted them, and each named doc that moderation serves as its category says (R9.39: counted from the corpus the filters select, whatever the page).
        var result = slice.DocsOf(_docs!);
        var counts = (InboxTallyResult)(result.Aggregate ?? throw new InvalidOperationException("The docs clause of the inbox did not answer a tally."));
        CountsStated = counts.CountsStated;
        if (!counts.CountsStated) return;

        int own = counts.Own, answered = counts.Answered, open = counts.Open;
        foreach (var named in result.Named)
        {
            if (!_render.Servable(named.Doc.PostId)) continue;
            if (IsOwn(named.Doc)) own++;
            else if (_answeredNamed.Contains(named.Doc.Seq)) answered++;
            else open++;
        }

        Mine = own;
        AnsweredCount = answered;
        Matching = own + answered + open;
    }
}
