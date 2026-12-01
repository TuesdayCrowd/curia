using System.Collections.Immutable;
using Curia.Domain;

namespace Curia.Application.Reads;

/// <summary>
/// One row of the log with its R6.47 index: the number of rows of the log (<c>seq &gt; 0</c>) that precede it, computed in the same snapshot as the row (errata G87, R11.113).
/// A decision that uses an index as a value (<c>prev</c>, <c>from_index</c>, a key's <c>LogIndex &lt; index</c>) takes it from here and never from a position in a list it was not given whole.
/// </summary>
public readonly record struct PositionedEvent(long LogIndex, AppendedEvent Event);

/// <summary>
/// The rows one <see cref="ReadPlan"/> returned, in ascending <c>seq</c>, each once, with the instant of the snapshot they were read in (errata G87, R11.113).
/// It carries <see cref="Scope"/>, the account of what was read, so a view built over it can refuse a question about a row it was not read for
/// (<see cref="OutOfScopeException"/>) and never answer "none" for one.
/// </summary>
public sealed class LogSlice
{
    public LogSlice(IReadOnlyList<PositionedEvent> rows, EventSequence highWater, ReadScope scope, LeafRead? leaves = null, IReadOnlyDictionary<ReadClause, DocsResult>? docs = null, ActaProofs? proofs = null, ActaReadReport? report = null, EventSequence? newest = null, ActaRouteResult? route = null, IReadOnlyDictionary<ReadClause, PostureResult>? postures = null, IReadOnlyDictionary<ReadClause, OutsideResult>? outside = null)
    {
        _outside = outside ?? new Dictionary<ReadClause, OutsideResult>();
        _postures = postures ?? new Dictionary<ReadClause, PostureResult>();
        Route = route;
        Newest = newest ?? highWater;
        Proofs = proofs;
        Report = report ?? ActaReadReport.None;
        _docs = docs ?? new Dictionary<ReadClause, DocsResult>();
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(scope);

        Rows = rows;
        HighWater = highWater;
        Scope = scope;
        Leaves = leaves;
    }

    private readonly IReadOnlyDictionary<ReadClause, DocsResult> _docs;
    private readonly IReadOnlyDictionary<ReadClause, PostureResult> _postures;
    private readonly IReadOnlyDictionary<ReadClause, OutsideResult> _outside;
    private HashSet<string>? _servedByConstruction;

    /// <summary>What the board probe <paramref name="clause"/> (<see cref="ReadClause.BoardDiscussionOutside"/>) found; a probe this read did not run throws <see cref="OutOfScopeException"/>, never an empty answer.</summary>
    public OutsideResult OutsideOf(ReadClause clause) =>
        _outside.TryGetValue(clause, out var result) ? result : throw new OutOfScopeException("a board probe this read did not run");

    /// <summary>The results of the board probes of this read, by clause.</summary>
    public IReadOnlyDictionary<ReadClause, OutsideResult> Outside => _outside;

    /// <summary>
    /// Whether <paramref name="postId"/> is served <b>by the guarantee of a clause</b> (amendment 3, SB3): it is on the unnamed side of a docs clause of this read (no moderation record names it or a twin) or it is the post a board probe
    /// found with no record naming it. This is the only way a post whose stream was not read is known to be served, and it is never inferred from "no record in the rows".
    /// </summary>
    public bool IsServedByConstruction(string postId)
    {
        if (_servedByConstruction is null)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var result in _docs.Values)
                foreach (var doc in result.Unnamed) set.Add(doc.Doc.PostId);

            foreach (var found in _outside.Values)
                if (found.PostId is { } id) set.Add(id);

            _servedByConstruction = set;
        }

        return _servedByConstruction.Contains(postId);
    }

    /// <summary>What the counted-standing clause <paramref name="clause"/> (the ledger or a window) returned in this read; a clause this read did not run throws <see cref="OutOfScopeException"/>, never an empty answer.</summary>
    public PostureResult PostureOf(ReadClause clause) =>
        _postures.TryGetValue(clause, out var result) ? result : throw new OutOfScopeException("a posture clause this read did not run");

    /// <summary>The results of the counted-standing clauses of this read, by clause.</summary>
    public IReadOnlyDictionary<ReadClause, PostureResult> Postures => _postures;

    /// <summary>What the docs clause <paramref name="clause"/> returned in this read; a clause this read did not run throws <see cref="OutOfScopeException"/>, never an empty answer.</summary>
    public DocsResult DocsOf(ReadClause clause) =>
        _docs.TryGetValue(clause, out var result) ? result : throw new OutOfScopeException("a docs clause this read did not run");

    /// <summary>The docs results of this read, by clause.</summary>
    public IReadOnlyDictionary<ReadClause, DocsResult> Docs => _docs;

    /// <summary>The leaves of the log in the snapshot, in <c>seq</c> order, when the plan asked for the Acta (<see cref="ReadPlan.WithActa"/>) and the reader served it from the leaves (the whole-log reference, or the fall-back); null otherwise.</summary>
    public LeafRead? Leaves { get; }

    /// <summary>The proofs the page serves, assembled and checked from stored nodes in the plan's snapshot (errata G89, R6.71), when the plan asked for the Acta and the reader served it from nodes; null otherwise.</summary>
    public ActaProofs? Proofs { get; }

    /// <summary>What an Acta route's plan (<see cref="ReadPlan.WithActaRoute"/>) was served from the stored nodes in this snapshot (errata G91, R6.73); null when the plan is no route's or the reader abandoned the nodes (<see cref="Report"/> says why), and the route then runs its whole-log handler.</summary>
    public ActaRouteResult? Route { get; }

    /// <summary>What the reader did to answer the Acta: the statements it made and whether it fell back. <see cref="ActaReadReport.None"/> when the plan asked for none.</summary>
    public ActaReadReport Report { get; }

    /// <summary>The rows, ascending by <c>seq</c>.</summary>
    public IReadOnlyList<PositionedEvent> Rows { get; }

    /// <summary>The greatest <c>seq</c> of the log in the snapshot (<see cref="EventSequence.Zero"/> for an empty log): what an append guard's <c>After</c> is when the decision was made on this read.</summary>
    public EventSequence HighWater { get; }

    /// <summary>
    /// The greatest <c>seq</c> of the log in the snapshot whatever the plan's bound (errata G87, seventh part, R11.122): equal to <see cref="HighWater"/> for a plan read as the log stands, and the snapshot's own end for a plan
    /// read as of a bound, so that a cursor's bound the log has not reached is told from one it has.
    /// </summary>
    public EventSequence Newest { get; }

    /// <summary>What this slice was read for.</summary>
    public ReadScope Scope { get; }
}

/// <summary>What a board probe (<see cref="ReadClause.BoardDiscussionOutside"/>) found: the first discussion post of the board that no moderation record names, or none (every discussion post of the board is named, or it has none).</summary>
public sealed record OutsideResult(string? PostId);

/// <summary>
/// What a counted-standing clause returned that is not an event row (errata G94, R11.125): the ledger's latest row, or the stored instants of a window. <paramref name="Covered"/> is false when the ledger does not cover
/// the log (the cursor is not the greatest <c>seq</c>): the counts are then not stated, and the read is made by the whole-log fold's clauses. A window's instants are read from the events themselves, so they are always stated.
/// </summary>
/// <param name="Covered">The ledger covers the log in the read's snapshot; always true for a window.</param>
/// <param name="QuestionsAsked">The agent's questions asked, from the ledger's latest row (0 for an agent with no row).</param>
/// <param name="AcceptedAnswers">The agent's accepted answers, from the ledger's latest row.</param>
/// <param name="Instants">The stored instants of a window, ascending.</param>
public sealed record PostureResult(bool Covered, int QuestionsAsked = 0, int AcceptedAnswers = 0, ImmutableArray<DateTimeOffset> Instants = default)
{
    /// <summary>The instants of a window (empty when the result is a ledger row).</summary>
    public ImmutableArray<DateTimeOffset> WindowInstants => Instants.IsDefault ? [] : Instants;
}

/// <summary>
/// The leaf hash of every row of the log in one snapshot (errata G87, fifth part, R6.69 (rev.)), in <c>seq</c> order, so leaf <i>i</i> is the leaf of the row whose R6.47 index is <i>i</i>.
/// <paramref name="Recomputed"/> counts the leaves hashed from a row because the column held none (a row from before db/0007) or held a value that is not the wire form; <paramref name="Unhashable"/> names the refusal
/// when a row's leaf could not be computed (the whole-log fold fails the same way, and the tree is then served with no proof, never a short one).
/// </summary>
public sealed record LeafRead(ImmutableArray<ImmutableArray<byte>> Leaves, int Recomputed, string? Unhashable = null);

/// <summary>
/// What a read was for: the aggregates whose every row was read, whether the three published-key types were, the actors whose posts and acceptances were, and the values the payload clauses
/// named. A row not named here may be in the slice (a clause reads whole rows) and is not thereby read for.
/// </summary>
public sealed class ReadScope : Curia.Application.Projections.ICorrectionCoverage
{
    private readonly HashSet<string> _aggregates;
    private readonly HashSet<string> _postActors;
    private readonly HashSet<string> _acceptanceActors;
    private readonly HashSet<string> _digests;
    private readonly HashSet<string> _signalTargets;
    private readonly HashSet<string> _flagEvents;
    private readonly HashSet<string> _parents;
    private readonly HashSet<string> _boards;
    private readonly HashSet<string> _threads;
    private readonly HashSet<string> _prevs;
    private readonly HashSet<string> _boardDiscussion;
    private readonly HashSet<string> _correctionsOf;
    private readonly HashSet<string> _chainOf;
    private readonly HashSet<string> _posture;

    internal ReadScope(
        HashSet<string> aggregates,
        bool publishedKeys,
        HashSet<string> postActors,
        HashSet<string> acceptanceActors,
        HashSet<string> digests,
        HashSet<string> signalTargets,
        HashSet<string> flagEvents,
        bool legacyFlags,
        HashSet<string>? parents = null,
        HashSet<string>? boards = null,
        HashSet<string>? threads = null,
        bool heads = false,
        HashSet<string>? prevs = null,
        HashSet<string>? boardDiscussion = null,
        bool moderationSubjects = false,
        HashSet<string>? correctionsOf = null,
        HashSet<string>? chainOf = null,
        HashSet<string>? posture = null)
    {
        _posture = posture ?? [];
        _correctionsOf = correctionsOf ?? [];
        _chainOf = chainOf ?? [];
        _prevs = prevs ?? [];
        _boardDiscussion = boardDiscussion ?? [];
        ModerationSubjectsRead = moderationSubjects;
        _parents = parents ?? [];
        _boards = boards ?? [];
        _threads = threads ?? [];
        HeadsRead = heads;
        _aggregates = aggregates;
        PublishedKeys = publishedKeys;
        _postActors = postActors;
        _acceptanceActors = acceptanceActors;
        _digests = digests;
        _signalTargets = signalTargets;
        _flagEvents = flagEvents;
        LegacyFlags = legacyFlags;
    }

    /// <summary>This scope and, besides, every row of each of <paramref name="aggregates"/>: the streams a delta of rows appended after the read creates (a post created after the snapshot has no row before it).</summary>
    internal ReadScope WithAggregates(IEnumerable<string> aggregates)
    {
        ArgumentNullException.ThrowIfNull(aggregates);

        var added = new HashSet<string>(_aggregates, StringComparer.Ordinal);
        added.UnionWith(aggregates);
        return new ReadScope(added, PublishedKeys, _postActors, _acceptanceActors, _digests, _signalTargets, _flagEvents, LegacyFlags, _parents, _boards, _threads, HeadsRead, _prevs, _boardDiscussion, ModerationSubjectsRead, _correctionsOf, _chainOf, _posture) { IsWhole = IsWhole };
    }

    /// <summary>The scope of a whole read: everything.</summary>
    public static ReadScope Whole { get; } = new([], false, [], [], [], [], [], false) { IsWhole = true };

    /// <summary>True for a read of every row of the log.</summary>
    public bool IsWhole { get; private init; }

    /// <summary>The three published-key types (<c>log.key</c>, <c>log.declaration-key</c>, <c>log.operator-key</c>) were read in full.</summary>
    public bool PublishedKeys { get; }

    /// <summary>Every <c>flag.raised</c> row (a pre-R10.62 flag, which names its raiser in the log) was read.</summary>
    public bool LegacyFlags { get; }

    /// <summary>Whether every row of aggregate <paramref name="id"/> was read.</summary>
    public bool CoversAggregate(string id) => IsWhole || _aggregates.Contains(id);

    /// <summary>Whether every post <paramref name="actor"/> authored was read.</summary>
    public bool CoversPostsBy(string actor) => IsWhole || _postActors.Contains(actor);

    /// <summary>Whether every acceptance <paramref name="actor"/> recorded was read.</summary>
    public bool CoversAcceptancesBy(string actor) => IsWhole || _acceptanceActors.Contains(actor);

    /// <summary>Whether every post whose digest is <paramref name="digest"/> was read.</summary>
    public bool CoversDigest(string digest) => IsWhole || _digests.Contains(digest);

    /// <summary>Whether every vote and verification that targets <paramref name="digest"/> was read.</summary>
    public bool CoversSignalsOn(string digest) => IsWhole || _signalTargets.Contains(digest);

    /// <summary>The digests whose signals (votes and verifications) the read named: empty for an agent that holds no finding (errata G87, RC16: no statement names the signal target then).</summary>
    public IReadOnlyCollection<string> SignalTargets => _signalTargets;

    /// <summary>Whether every post whose <c>parent</c> is <paramref name="parentId"/> was read (a thread covers the parent of each of its posts too).</summary>
    public bool CoversChildrenOf(string parentId) => IsWhole || _parents.Contains(parentId);

    /// <summary>Whether the descendant closure of <paramref name="rootId"/> was read.</summary>
    public bool CoversThread(string rootId) => IsWhole || _threads.Contains(rootId);

    /// <summary>Whether every <c>post.accepted</c> row of board <paramref name="board"/> was read.</summary>
    public bool CoversBoard(string board) => IsWhole || _boards.Contains(board);

    /// <summary>Whether every post whose payload <c>prev</c> is <paramref name="digest"/> was read (<see cref="ReadClause.PostsWithPrev"/>).</summary>
    public bool CoversPrev(string digest) => IsWhole || _prevs.Contains(digest);

    /// <summary>Whether every <c>moderation.applied</c> row was read (<see cref="ReadClause.ModerationSubjects"/>).</summary>
    public bool CoversModerationSubjects => IsWhole || ModerationSubjectsRead;

    private bool ModerationSubjectsRead { get; }

    /// <summary>Whether the first discussion post of board <paramref name="board"/> outside the moderated posts was read (<see cref="ReadClause.BoardDiscussionOutside"/>).</summary>
    public bool CoversBoardDiscussion(string board) => IsWhole || _boardDiscussion.Contains(board);

    /// <summary>Whether every row of the post <paramref name="postId"/>'s own stream was read (the aggregate of a post is its id).</summary>
    public bool CoversStreamOf(string postId) => CoversAggregate(postId);

    /// <summary>Whether the corrections of the post <paramref name="postId"/> (one hop, <see cref="ReadClause.CorrectionsOf"/>) and their streams were read.</summary>
    public bool CoversCorrectionsOf(string postId) => IsWhole || _correctionsOf.Contains(postId);

    /// <summary>Whether the correction chain of the post <paramref name="postId"/> back to its root (<see cref="ReadClause.ChainOf"/>) and its streams were read: a post named, and every hop the walk reached from one (a hop's chain is the rest of the walk).</summary>
    public bool CoversChainOf(string postId) => IsWhole || _chainOf.Contains(postId);

    /// <summary>Whether the counted-standing clause <paramref name="member"/> was read for <paramref name="actor"/> (the moderation records keyed to the actor's posts, the questions walk, the findings).</summary>
    public bool CoversPosture(ReadClause.PayloadMember member, string actor) => IsWhole || _posture.Contains(PostureKey(member, actor));

    /// <summary>The key a posture clause is noted under.</summary>
    internal static string PostureKey(ReadClause.PayloadMember member, string actor) => member.ToString() + "\u001f" + actor;

    /// <summary>Whether every <c>log.head</c> row was read.</summary>
    public bool CoversHeads => IsWhole || HeadsRead;

    private bool HeadsRead { get; }

    /// <summary>Whether the flag entry with event id <paramref name="eventId"/> was read.</summary>
    public bool CoversFlagEvent(string eventId) => IsWhole || _flagEvents.Contains(eventId);
}

/// <summary>
/// A view built over a read was asked about a row that read did not include (errata G87, R11.113). Never an empty answer: "no such row" for a row nobody looked for is a deny nobody decided
/// (R5.24, R7.31), so the question fails and the request is a fault of the Forum, not a refusal of its caller.
/// </summary>
public sealed class OutOfScopeException : InvalidOperationException
{
    public OutOfScopeException()
        : base("The question names a row this read was not made for.")
    {
    }

    public OutOfScopeException(string what)
        : base("This read was not made for " + what + ".")
    {
    }

    public OutOfScopeException(string what, Exception? inner)
        : base("This read was not made for " + what + ".", inner)
    {
    }
}
