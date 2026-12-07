using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Ingest;

/// <summary>
/// Errata G57, ruling 20: what a request's checks read from the log it decided on -- the posts, the moderation state, and the sequence of the last event of the
/// list they were folded from -- as a value a guard can be handed. The route folds its read once (lazily: a kind that checks nothing but a digest never pays for
/// the fold, and the fold is forced when <c>SubmissionGuard.For</c> builds the guard of a revision or a vote, which is outside the log's lock). The guard does not
/// extend these facts (ruling 49): it takes the read's candidates from them when it is built and reads only the moderation of the events appended since, with
/// <see cref="ServableAfter"/>; <see cref="Extend"/> is kept for LCB27, the probe that holds the projectors' unfiltered extension equal to the whole fold at every split; no code in <c>src/</c> calls it. <see cref="PostProjector.Fold"/> and <see cref="FlagProjector.Fold"/> are defined as the
/// extension of nothing, so the whole fold and the incremental one are one code path and a second implementation of "served" or of the order of actions cannot
/// exist (trap 96).
/// </summary>
public sealed class LogFacts
{
    private sealed record State(ImmutableArray<PostView> Posts, ImmutableDictionary<string, PostModeration> Moderation);

    private readonly Lazy<State> _state;
    private readonly VerifiedLog? _verified;

    // The two sources of a decision's rows. A whole list (the reference, and the tests): every question is asked of it as the projectors ask it. A slice (errata G87, sixth part): a question is answered only for a key the
    // read named, and asking about any other is an OutOfScopeException and never "none" (R11.118).
    private readonly IReadOnlyList<AppendedEvent>? _events;
    private readonly LogSlice? _slice;
    private readonly Lazy<ImmutableArray<PostView>>? _slicePosts;

    private LogFacts(EventSequence position, Lazy<State> state, VerifiedLog? verified = null, IReadOnlyList<AppendedEvent>? events = null)
    {
        Position = position;
        _state = state;
        _verified = verified;
        _events = events;
    }

    private LogFacts(LogSlice slice, VerifiedLog verified)
    {
        Position = slice.HighWater;
        _slice = slice;
        _verified = verified;
        _state = new Lazy<State>(() => throw new OutOfScopeException("every post and every post's moderation"));
        _slicePosts = new Lazy<ImmutableArray<PostView>>(() => PostProjector.Fold([.. slice.Rows.Select(r => r.Event)]), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>True for facts made over a read plan's slice: every accessor below answers only for a key the read was made for.</summary>
    public bool IsScoped => _slice is not null;

    /// <summary>The sequence of the last event of the list these facts were folded from; <see cref="EventSequence.Zero"/> for an empty list.</summary>
    public EventSequence Position { get; }

    /// <summary>The post read model of the list, in seq order. Forces the fold.</summary>
    public ImmutableArray<PostView> Posts => _state.Value.Posts;

    /// <summary>Per-post moderation state of the list. Forces the fold.</summary>
    public ImmutableDictionary<string, PostModeration> Moderation => _state.Value.Moderation;

    /// <summary>Whether the fold has been made (a probe reads it; nothing decides on it).</summary>
    public bool IsFolded => _state.IsValueCreated;

    /// <summary>
    /// R10.36's serving filter, by post id, over these facts: a post no moderation record names is servable (the projection's own answer for "nothing has been
    /// decided about this").
    /// </summary>
    public bool Servable(string postId) =>
        _slice is not null
            ? _verified!.ModerationOf(postId) is not { } sliced || sliced.MayServe
            : !Moderation.TryGetValue(postId, out var state) || state.MayServe;

    /// <summary>
    /// The first stored post (served or not) whose digest is <paramref name="digest"/>, in log order, as <see cref="PostProjector.FirstWithDigest"/> finds it: the one definition of "this digest is recorded" (R8.78).
    /// Over a slice, the read must have named the digest.
    /// </summary>
    public DigestMatch? RecordedDigest(string digest)
    {
        ArgumentNullException.ThrowIfNull(digest);

        if (_slice is null) return PostProjector.FirstWithDigest(Events, digest);
        if (!_slice.Scope.CoversDigest(digest)) throw new OutOfScopeException("the posts of digest " + digest);

        return PostProjector.FirstWithDigest([.. _slice.Rows.Select(r => r.Event)], digest);
    }

    /// <summary>Every post (served or not) whose digest is <paramref name="digest"/>, in log order. Over a slice, the read must have named the digest.</summary>
    public ImmutableArray<PostView> PostsWithDigest(string digest)
    {
        ArgumentNullException.ThrowIfNull(digest);
        if (_slice is not null && !_slice.Scope.CoversDigest(digest)) throw new OutOfScopeException("the posts of digest " + digest);

        return [.. AllPosts.Where(p => string.Equals(p.Digest, digest, StringComparison.Ordinal))];
    }

    /// <summary>Every post (served or not) whose <c>prev</c> is <paramref name="digest"/>, in log order. Over a slice, the read must have named the digest as a <c>prev</c>.</summary>
    public ImmutableArray<PostView> PostsWithPrev(string digest)
    {
        ArgumentNullException.ThrowIfNull(digest);
        if (_slice is not null && !_slice.Scope.CoversPrev(digest)) throw new OutOfScopeException("the posts whose prev is " + digest);

        return [.. AllPosts.Where(p => string.Equals(p.Prev, digest, StringComparison.Ordinal))];
    }

    /// <summary>Every post (served or not) that is a vote and names <paramref name="target"/>, in log order (<see cref="VerificationProjector.TargetOf"/>'s reading). Over a slice, the read must have named the signals on the target.</summary>
    public ImmutableArray<PostView> VotesNaming(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_slice is not null && !_slice.Scope.CoversSignalsOn(target)) throw new OutOfScopeException("the signals on " + target);

        return [.. AllPosts.Where(p => string.Equals(VerificationProjector.TargetOf(p), target, StringComparison.Ordinal))];
    }

    /// <summary>What the stream of the post <paramref name="postId"/> says of it: its kind and board (<see cref="ParentLookup.Decide"/>). Over a slice, the post's stream must have been read whole.</summary>
    public ParentFacts? PostOf(PostId postId)
    {
        ArgumentNullException.ThrowIfNull(postId);

        if (_slice is null) return ParentLookup.Decide(postId, Events.Where(e => string.Equals(e.AggregateId.Value, postId.Value, StringComparison.Ordinal)));
        if (!_slice.Scope.CoversAggregate(postId.Value)) throw new OutOfScopeException("the stream of post " + postId.Value);

        return ParentLookup.Decide(postId, _slice.Rows.Select(r => r.Event).Where(e => string.Equals(e.AggregateId.Value, postId.Value, StringComparison.Ordinal)));
    }

    /// <summary>The owner an attestation names for <paramref name="agent"/>, or null (R4.30, honoured acts only). Over a slice, the agent's stream must have been read whole.</summary>
    public string? OwnerOf(string agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        // An identifier no aggregate can be named by has no stream and so no owner, as the whole log's standings say of it.
        if (_slice is not null)
            return AgentId.Parse(agent).TryGetValue(out var parsed, out _) ? _verified!.StandingOf(parsed!)?.OwnerId : null;

        // Facts made with no verified log have no honoured acts to decide an owner from, and an unfiltered fold is the one thing production never runs (OAS12).
        var standings = (_verified ?? throw new InvalidOperationException("Facts made with no verified log decide no owner.")).Standings();
        return standings.TryGetValue(agent, out var standing) ? standing.OwnerId : null;
    }

    private IReadOnlyList<AppendedEvent> Events => _events ?? throw new InvalidOperationException("These facts were made with no event list: Extend produced them, and a decision is not asked of them.");

    private ImmutableArray<PostView> AllPosts => _slicePosts is not null ? _slicePosts.Value : Posts;

    /// <summary>
    /// Facts of a verified log (errata G70, R4.43, R6.67; Amendment 6, rulings 73 and 75): the posts are the log's, the moderation is the operator acts the Forum honours (<c>Moderation()</c>), and the position is
    /// the <b>whole</b> log's last sequence, not the honoured events': a skipped act at the tail would otherwise sit above the position and be read again as a delta. The one entry point production uses;
    /// <see cref="Of"/> is its unfiltered sibling, for the tests (OAS12 bans its production callers).
    /// </summary>
    public static LogFacts OfHonoured(VerifiedLog verified)
    {
        ArgumentNullException.ThrowIfNull(verified);

        var log = verified.Log;
        return new LogFacts(
            log.Count == 0 ? EventSequence.Zero : log[^1].Seq,
            new Lazy<State>(() => new State(PostProjector.Fold(log), verified.Moderation()), LazyThreadSafetyMode.ExecutionAndPublication),
            verified,
            log);
    }

    /// <summary>
    /// Facts of a read plan's slice (errata G87, sixth part): the position is the slice's own high-water mark (the snapshot's end of the log, never a row's <c>seq</c>), the posts and the moderation are decided from the rows
    /// the read was made for, and a question about any other key throws <see cref="OutOfScopeException"/>.
    /// </summary>
    public static LogFacts OfSlice(LogSlice slice, VerifiedLog verified)
    {
        ArgumentNullException.ThrowIfNull(slice);
        ArgumentNullException.ThrowIfNull(verified);

        return new LogFacts(slice, verified);
    }

    /// <summary>
    /// Facts of <paramref name="read"/>, folded when first needed and never again. The list is checked as the projectors check a list, and every operator-act row in it is read as a genuine one: production
    /// builds <see cref="OfHonoured"/> instead.
    /// </summary>
    public static LogFacts Of(IReadOnlyList<AppendedEvent> read)
    {
        ArgumentNullException.ThrowIfNull(read);

        return new LogFacts(
            read.Count == 0 ? EventSequence.Zero : read[^1].Seq,
            new Lazy<State>(() => new State(PostProjector.Fold(read), FlagProjector.Fold(read)), LazyThreadSafetyMode.ExecutionAndPublication),
            events: read);
    }

    /// <summary>
    /// These facts followed by <paramref name="delta"/>, the events appended after <see cref="Position"/>: the projectors' extension step over the delta only.
    /// Refuses (<see cref="ArgumentException"/>) a delta whose first event is not above <see cref="Position"/>, which is the check the projectors make of ascending
    /// order across the seam. An empty delta is these facts.
    /// </summary>
    public LogFacts Extend(IReadOnlyList<AppendedEvent> delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        if (delta.Count == 0) return this;
        if (_verified is not null)
            throw new InvalidOperationException("Facts built from a verified log are not extended: the guard asks ServableAfter, which decides the delta's operator acts over the verified log.");

        CheckAbovePosition(delta);

        var basis = _state.Value;
        var extended = new State(PostProjector.Extend(basis.Posts, delta), FlagProjector.Extend(basis.Moderation, delta));
        return new LogFacts(delta[^1].Seq, new Lazy<State>(() => extended));
    }

    /// <summary>
    /// R10.36's serving filter, by post id, over these facts followed by <paramref name="delta"/>: the moderation extended by the delta's records only (persistent, so no copy of
    /// the read's), and nothing of the posts (errata G57, ruling 31). The delta is held to the same rule as <see cref="Extend"/>.
    /// For facts of a verified log (<see cref="OfHonoured"/>), a delta that holds no <c>moderation.applied</c> event changes nothing (the common case, and it costs nothing); one that holds one is decided over the
    /// verified log of the read followed by the delta (errata G70, ruling 73): a skipped act in it is inert, a genuine one acts. The fold is total, so there is no delta it cannot decide and nothing to catch here;
    /// an exception is a defect and aborts the append.
    /// </summary>
    public Func<string, bool> ServableAfter(IReadOnlyList<AppendedEvent> delta)
    {
        ArgumentNullException.ThrowIfNull(delta);

        if (_slice is not null) return ServableAfterInSlice(delta);

        var moderation = Moderation;
        if (delta.Count > 0)
        {
            CheckAbovePosition(delta);
            if (_verified is null)
                moderation = FlagProjector.Extend(moderation, delta);
            else if (delta.Any(e => string.Equals(e.Event.Type.Value, FlagProjector.ModerationAppliedType, StringComparison.Ordinal)))
                moderation = _verified.Verifier.OfLog([.. _verified.Log, .. delta]).Moderation();
        }

        return postId => !moderation.TryGetValue(postId, out var state) || state.MayServe;
    }

    /// <summary>
    /// <see cref="ServableAfter"/> over a slice: a delta without a moderation record changes nothing; one with one is decided over the slice's rows followed by the delta's rows the read can decide (the published keys, which a
    /// record's statement is verified against, and the rows of a stream the read holds whole), each with a log index above every row of the slice. A row of a stream the read does not hold is no row of any post this
    /// guard asks about, and an operator act is decided by its own statement and the keys published before it, so leaving it out decides every covered post as the whole log does.
    /// </summary>
    private Func<string, bool> ServableAfterInSlice(IReadOnlyList<AppendedEvent> delta)
    {
        var verified = _verified!;
        if (delta.Count == 0) return postId => verified.ModerationOf(postId) is not { } state || state.MayServe;

        CheckAbovePosition(delta);

        // A post created after the read has no row before the delta, so its standing is the delta's alone: served, unless a record of the delta names it. A post the read holds is decided as the read held it, followed by the delta.
        var created = delta.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType).Select(e => e.AggregateId.Value).ToHashSet(StringComparer.Ordinal);
        if (delta.Any(e => string.Equals(e.Event.Type.Value, FlagProjector.ModerationAppliedType, StringComparison.Ordinal)))
        {
            var slice = _slice!;
            var scope = slice.Scope.WithAggregates(created);
            var next = slice.Rows.Count == 0 ? 0 : slice.Rows[^1].LogIndex + 1;
            var added = delta
                .Where(e => scope.CoversAggregate(e.AggregateId.Value) || e.Event.Type.Value is LogEntries.KeyType or LogEntries.DeclarationKeyType or LogEntries.OperatorKeyType)
                .Select((e, i) => new PositionedEvent(next + i, e));
            verified = verified.Verifier.OfSlice(new LogSlice([.. slice.Rows, .. added], delta[^1].Seq, scope));
        }

        var decided = verified;
        var moderated = delta.Any(e => string.Equals(e.Event.Type.Value, FlagProjector.ModerationAppliedType, StringComparison.Ordinal));
        return postId => created.Contains(postId) && !moderated || (decided.ModerationOf(postId) is not { } state || state.MayServe);
    }

    private void CheckAbovePosition(IReadOnlyList<AppendedEvent> delta)
    {
        if (delta[0].Seq <= Position)
            throw new ArgumentException(
                "A delta must begin above the position of the facts it extends: the guard's events are those appended since the read.",
                nameof(delta));
    }

    /// <summary>Forces the fold now. Called outside the log's lock, by the code that builds a guard needing the facts.</summary>
    public LogFacts Force()
    {
        if (_slicePosts is not null) _ = _slicePosts.Value;
        else _ = _state.Value;
        return this;
    }
}
