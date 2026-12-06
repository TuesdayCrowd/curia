using System.Collections.Immutable;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Authorization;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Reads;

/// <summary>What one <see cref="AgentRead"/> reads beyond the agent's own stream and the published keys.</summary>
/// <param name="Posture">The agent's posts, the streams of those posts (their moderation) and the threads its answers belong to (their acceptances): what Table 11's facts are folded from.</param>
/// <param name="Findings">The signals on the agent's findings and the streams of their casters (R7.19's verified findings, errata G87's one payload-keyed clause); read only when the agent has a finding. Needs <paramref name="Posture"/>.</param>
/// <param name="Acceptances">The acceptances the agent recorded (R7.26's budget).</param>
/// <param name="Extra">Clauses the caller adds to the first stage (a flag's entries, a digest), for a route that decides on rows beyond the agent's own.</param>
/// <param name="Fold">The read the counted standing replaced (errata G94): the agent's posts and the streams that bear on them, folded whole. Taken only when the ledger does not cover the log (<c>backfill-posture</c> has not run); it is the whole-log fold's own answer, restricted to the rows that bear on the agent, and unbounded in the agent's posts.</param>
public sealed record AgentReadOptions(bool Posture, bool Findings = false, bool Acceptances = false, IReadOnlyList<ReadClause>? Extra = null, bool Fold = false)
{
    /// <summary>The agent's stream and the published keys: what a key's binding and an enrolment are decided from.</summary>
    public static AgentReadOptions Stream { get; } = new(Posture: false);

    /// <summary>Table 11's facts without the verified-findings arm: what a token's stamped tier is computed from (the claim is for observability only, R7.7).</summary>
    public static AgentReadOptions PostureOnly { get; } = new(Posture: true);

    /// <summary>Table 11's facts in full: the posture every request that authorizes is decided on.</summary>
    public static AgentReadOptions PostureAndFindings { get; } = new(Posture: true, Findings: true);
}

/// <summary>
/// Everything one request decides about one agent, from one read set taken in one snapshot (errata G87, R5.28, R11.113): the agent's stream and the published keys, and when asked its posts, the
/// moderation of those posts, the acceptances in the threads of its answers and the signals on its findings. Nothing here is carried between requests; the object is the request's and is dropped with it.
/// It decides as the whole-log folds decide, from the rows that bear on the agent, and refuses (<see cref="OutOfScopeException"/>) a question about a row it was not read for.
/// </summary>
public sealed class AgentRead
{
    private readonly AgentReadOptions _options;
    private readonly Lazy<ImmutableArray<PostView>> _posts;
    private readonly Lazy<AgentStanding?> _standing;
    private readonly Lazy<Result<PostureFacts>> _posture;
    private readonly CountedClauses? _counted;

    private AgentRead(AgentId agent, AgentReadOptions options, LogSlice slice, VerifiedLog verified, CountedClauses? counted = null)
    {
        Agent = agent;
        _options = options;
        Slice = slice;
        Verified = verified;
        _counted = counted;
        _posts = new Lazy<ImmutableArray<PostView>>(() => PostProjector.Fold([.. slice.Rows.Select(r => r.Event).Where(e => IsPostBy(e, agent))]));
        _standing = new Lazy<AgentStanding?>(() => counted is null
            ? Verified.PostureStandingOf(agent)
            : Verified.CountedStandingOf(agent, slice.PostureOf(counted.Ledger).QuestionsAsked, slice.PostureOf(counted.Ledger).AcceptedAnswers));
        _posture = new Lazy<Result<PostureFacts>>(ComputePosture);
    }

    /// <summary>The clauses of a counted read, kept so that the results of the ledger and the windows are asked for by the clause that was run.</summary>
    private sealed record CountedClauses(ReadClause Ledger, ReadClause Posts, ReadClause Accepts);

    /// <summary>
    /// The agent's standing as Table 11's facts are folded from it (R7.7): the counted standing (errata G94, R11.125), or, when the ledger does not cover the log, the fold over the agent's posts. Null when the agent has no standing at all.
    /// </summary>
    public AgentStanding? Standing => _options.Posture ? _standing.Value : throw new OutOfScopeException("the agent's standing");

    /// <summary>True when the ledger did not cover the log and this read was made by the fold (<see cref="AgentReadOptions.Fold"/>): slow, counted by the Forum's notice, and exact.</summary>
    public bool ServedByFold => _options.Posture && _counted is null;

    /// <summary>
    /// The one place a window of the caller's own posts is named (errata G108, R9.92, BW4): the posts <paramref name="agent"/> wrote, newest first, below <paramref name="before"/> and at most <paramref name="bound"/>, at most
    /// <paramref name="limit"/> of them, of the kinds and board named. The page that serves them (<see cref="MineRead"/>) takes the clause from here; no other consumer of a read set names a clause keyed by an actor.
    /// </summary>
    internal static ReadClause OwnPostsWindow(AgentId agent, long before, long bound, int limit, IEnumerable<string> kinds, string? board)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ReadClause.OwnPosts(agent.Value, before, bound, limit, kinds, board);
    }

    /// <summary>The agent this read was made for.</summary>
    public AgentId Agent { get; }

    /// <summary>The rows, with their log indices and what they were read for.</summary>
    public LogSlice Slice { get; }

    /// <summary>The log over the rows: decides what the read was made for.</summary>
    public VerifiedLog Verified { get; }

    /// <summary>What the verifier decides of the agent's stream (R6.64).</summary>
    public VerifiedLifecycle Lifecycle => Verified.For(Agent);

    /// <summary>
    /// The version of the agent's stream the decision was made on: its events' count, from the same snapshot (R6.56). An append conditioned on it lands only while no entry has joined the stream since.
    /// </summary>
    public Result<AggregateVersion> StreamVersion =>
        AggregateVersion.From(Slice.Rows.Count(r => string.Equals(r.Event.AggregateId.Value, Agent.Value, StringComparison.Ordinal)));

    /// <summary>The greatest <c>seq</c> of the log in the snapshot: an append guard's <c>After</c> for a decision made on this read.</summary>
    public EventSequence HighWater => Slice.HighWater;

    /// <summary>The agent's posts, in <c>seq</c> order (the rows <c>PostsBy</c> read). Only a read made by the fold holds them: a counted read holds none of the caller's posts, by design (errata G94).</summary>
    public ImmutableArray<PostView> Posts => _options.Posture && _counted is null ? _posts.Value : throw new OutOfScopeException("the agent's posts");

    /// <summary>
    /// The id of the first post, in <c>seq</c> order, with <paramref name="digest"/> that this agent authored, or null (errata G94, B5.1, B5.2): read from the posts that bear the digest (<see cref="ReadClause.PostsWithDigest"/>, <c>events_post_digest</c>, a
    /// one-row statement) and never from the agent's own posts. A post of another author with the same digest is the same canonical bytes by another hand and is not the caller's; a withheld post is still recorded.
    /// </summary>
    public string? OwnPostWithDigest(string digest)
    {
        ArgumentNullException.ThrowIfNull(digest);

        if (!Slice.Scope.CoversDigest(digest)) throw new OutOfScopeException("the posts bearing a digest");
        return PostProjector.Fold([.. Slice.Rows.Select(r => r.Event).Where(e => IsPostBy(e, Agent))])
            .FirstOrDefault(p => string.Equals(p.Digest, digest, StringComparison.Ordinal))?.PostId;
    }

    /// <summary>The stored instants of the posts the agent authored (R7.15) in the budget's window: the posting budget's entries. A counted read holds the instants after the read's own bound; the count that follows stays strict.</summary>
    public IReadOnlyList<DateTimeOffset> PostInstants => _options.Posture
        ? _counted is { } counted ? Slice.PostureOf(counted.Posts).WindowInstants : [.. _posts.Value.Select(p => p.ServerTimestamp.Value)]
        : throw new OutOfScopeException("the agent's posts");

    /// <summary>The stored instants of the acceptances the agent recorded (R7.26): the acceptance budget's entries.</summary>
    public IReadOnlyList<DateTimeOffset> AcceptInstants =>
        _counted is { } counted
            ? Slice.PostureOf(counted.Accepts).WindowInstants
            : _options.Acceptances || _options.Posture && Slice.Scope.CoversAcceptancesBy(Agent.Value)
                ? [.. AcceptanceProjector.InstantsBy([.. Slice.Rows.Select(r => r.Event)], Agent)]
                : throw new OutOfScopeException("the agent's acceptances");

    /// <summary>Table 11's facts for the agent (R7.7, R7.19), decided from this read.</summary>
    public Result<PostureFacts> Posture => _options.Posture ? _posture.Value : throw new OutOfScopeException("the agent's posture");

    /// <summary>
    /// The read for <paramref name="agent"/>: the plan, one snapshot, one verifier over what came back. <paramref name="since"/> is the bound of the budget windows (errata G94, R7.15, R7.26): the read's own <c>now - Window</c>, so that the instants
    /// read are the ones the count can see (the count stays strict over them); a read with none takes every instant, which is exact and unbounded in the agent's posts.
    /// </summary>
    public static Task<AgentRead> ReadAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, AgentId agent, AgentReadOptions options, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(reader, verifier, agent, options, since, cancellationToken);

    /// <summary>The read with no budget bound: every instant of the agent's windows (exact, and unbounded in the agent's posts), for a decision that does not state a budget.</summary>
    public static Task<AgentRead> ReadAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, AgentId agent, AgentReadOptions options, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(reader, verifier, agent, options, null, cancellationToken);

    private static async Task<AgentRead> ReadCoreAsync(
        IPositionedEventReader reader, LifecycleVerifier verifier, AgentId agent, AgentReadOptions options, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(options);

        // An identifier no aggregate can be named by has no stream: the read is the keys and nothing else, as the whole-log reader's answer for it was an empty log.
        if (!AggregateId.Create(agent.Value).TryGetValue(out var aggregate, out _))
        {
            var none = await reader.ReadAsync(ReadPlan.Of(ReadClause.Keys()), cancellationToken).ConfigureAwait(false);
            var scope = new ScopeBuilder();
            scope.Note(ReadClause.Keys());
            scope.Note(ReadClause.Aggregates([agent.Value]));
            var slice = new LogSlice(none.Rows, none.HighWater, scope.Build());
            return new AgentRead(agent, options with { Fold = true }, slice, verifier.OfSlice(slice));
        }

        var (plan, counted) = Build(agent, aggregate!.Value, options, since ?? DefaultSince);
        var read = await reader.ReadAsync(plan, cancellationToken).ConfigureAwait(false);
        if (counted is null) return new AgentRead(agent, options, read, verifier.OfSlice(read));

        // The ledger does not cover the log (a log from before db/0011, or a backfill not yet run): this decision is made by the fold over the agent's posts, which is exact and slow, in a second snapshot.
        if (!read.PostureOf(counted.Ledger).Covered) return await ReadCoreAsync(reader, verifier, agent, options with { Fold = true }, since, cancellationToken).ConfigureAwait(false);

        // Only the moderation records of streams whose root post is the agent's are decided (the clause also returns the unkeyed records, which are normally none and may be anyone's): a signature is checked for the agent's own
        // moderated posts and no other author's.
        var kept = KeepOwnModeration(read, agent);
        return new AgentRead(agent, options, kept, verifier.OfSlice(kept), counted);
    }

    private static readonly DateTimeOffset DefaultSince = new(1970, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static LogSlice KeepOwnModeration(LogSlice read, AgentId agent)
    {
        var roots = new Dictionary<string, PositionedEvent>(StringComparer.Ordinal);
        foreach (var row in read.Rows)
            roots.TryAdd(row.Event.AggregateId.Value, row);

        var kept = read.Rows
            .Where(r => r.Event.Event.Type.Value != Curia.Application.Projections.FlagProjector.ModerationAppliedType
                || roots[r.Event.AggregateId.Value].Event is { } root
                    && root.Event.Type.Value == PostProjector.PostAcceptedType
                    && root.Event.Payload is JsonValue.Object o
                    && o.Members.FirstOrDefault(m => m.Key == "author").Value is JsonValue.String author
                    && string.Equals(author.Value, agent.Value, StringComparison.Ordinal))
            .ToArray();

        return kept.Length == read.Rows.Count
            ? read
            : new LogSlice(kept, read.HighWater, read.Scope, read.Leaves, read.Docs, read.Proofs, read.Report, read.Newest, read.Route, read.Postures);
    }

    /// <summary>The read plan for <paramref name="agent"/>: up to three stages, each a function of the rows before it.</summary>
    public static ReadPlan PlanFor(AgentId agent, string aggregate, AgentReadOptions options) => Build(agent, aggregate, options, DefaultSince).Plan;

    private static (ReadPlan Plan, CountedClauses? Counted) Build(AgentId agent, string aggregate, AgentReadOptions options, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(options);

        var first = new List<ReadClause> { ReadClause.Aggregates([aggregate]), ReadClause.Keys() };
        if (options.Acceptances && (options.Fold || !options.Posture)) first.Add(ReadClause.AcceptancesBy(agent.Value));
        if (options.Extra is { } extra) first.AddRange(extra);

        if (!options.Posture) return (ReadPlan.Of([.. first]), null);

        CountedClauses? counted = null;
        if (options.Fold) first.Add(ReadClause.PostsBy(agent.Value));
        else
        {
            // Errata G94: the counted standing. The ledger's latest row and the two budget windows (instants only), the moderation records keyed to the agent's posts, and, for an agent holding findings, its findings.
            counted = new CountedClauses(ReadClause.PostureLedger(agent.Value), ReadClause.PostsSince(agent.Value, since), ReadClause.AcceptsSince(agent.Value, since));
            first.Add(counted.Ledger);
            first.Add(counted.Posts);
            first.Add(counted.Accepts);
            first.Add(ReadClause.ModeratedPostsBy(agent.Value));
            if (options.Findings) first.Add(ReadClause.FindingsBy(agent.Value));
        }

        // Stage 2: the streams of the agent's posts that bear on its standing and the signals on its findings. A fold read takes the streams of every post and of the threads its answers belong to; a counted read takes the streams of
        // the moderation records it read (the posts they name), the streams of the agent's findings, and the agent's first questions (the walk of the first three clean ones, as many as three and the moderated posts).
        IReadOnlyList<ReadClause> Second(IReadOnlyList<AppendedEvent> rows)
        {
            var clauses = new List<ReadClause>();
            if (options.Fold)
            {
                var mine = PostsOf(rows, agent);
                clauses.Add(ReadClause.Aggregates(mine.Select(p => p.PostId)));
                clauses.Add(ReadClause.Aggregates(mine.Where(p => p.Kind == "answer" && p.Parent is not null).Select(p => p.Parent!)));
                if (options.Findings && mine.Where(p => p.Kind == "finding").Select(p => p.Digest).ToArray() is { Length: > 0 } digests)
                    clauses.Add(ReadClause.SignalsOn(digests));
                return clauses;
            }

            var moderated = rows.Where(r => r.Event.Type.Value == Curia.Application.Projections.FlagProjector.ModerationAppliedType).Select(r => r.AggregateId.Value).Distinct(StringComparer.Ordinal).ToArray();
            var findings = options.Findings ? PostsOf(rows, agent).Where(p => p.Kind == "finding").ToArray() : [];
            clauses.Add(ReadClause.Aggregates(moderated.Concat(findings.Select(f => f.PostId))));
            clauses.Add(ReadClause.QuestionsBy(agent.Value, Curia.Domain.Authorization.TierPolicy.T1MinimumCleanQuestions + moderated.Length));
            if (findings.Length > 0) clauses.Add(ReadClause.SignalsOn(findings.Select(f => f.Digest)));
            return clauses;
        }

        if (!options.Findings) return (ReadPlan.Staged(_ => [.. first], Second), counted);

        // Stage 3: the streams of the signals' posts (their moderation) and of their casters (their lifecycle and owner).
        IReadOnlyList<ReadClause> Third(IReadOnlyList<AppendedEvent> rows)
        {
            var signals = SignalsOn(rows, agent);
            return signals.Count == 0
                ? [ReadClause.Aggregates([])]
                : [ReadClause.Aggregates(signals.Select(s => s.PostId).Concat(signals.Select(s => s.Author)))];
        }

        return (ReadPlan.Staged(_ => [.. first], Second, Third), counted);
    }

    private static ImmutableArray<PostView> PostsOf(IReadOnlyList<AppendedEvent> rows, AgentId agent) =>
        PostProjector.Fold([.. rows.Where(e => IsPostBy(e, agent))]);

    /// <summary>The votes and verifications in <paramref name="rows"/> that target a finding of <paramref name="agent"/>, whoever cast them.</summary>
    private static List<PostView> SignalsOn(IReadOnlyList<AppendedEvent> rows, AgentId agent)
    {
        var posts = PostProjector.Fold([.. rows.Where(e => e.Event.Type.Value == PostProjector.PostAcceptedType)]);
        var findings = posts
            .Where(p => string.Equals(p.Author, agent.Value, StringComparison.Ordinal) && p.Kind == "finding")
            .Select(p => p.Digest)
            .ToHashSet(StringComparer.Ordinal);
        return [.. posts.Where(p => SignalTargetOf(p) is { } target && findings.Contains(target))];
    }

    /// <summary>
    /// The <c>target</c> of a vote or verification, read from its canonical envelope as <see cref="VerificationProjector.Fold"/> reads it (and as <c>events_post_signal_target</c> indexes it); null for any
    /// other kind or an unreadable canonical. <see cref="VerificationProjector.TargetOf"/> is the one-vote rule's and reads votes alone.
    /// </summary>
    internal static string? SignalTargetOf(PostView post)
    {
        if (!PostKinds.TryParse(post.Kind, out var kind) || !PostKinds.RequiresTarget(kind)) return null;

        var parsed = JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(post.Canonical));
        if (!parsed.TryGetValue(out var value, out _) || value is not JsonValue.Object root) return null;

        return PostEnvelope.Read(root).TryGetValue(out var envelope, out _) ? envelope!.Target : null;
    }

    private static bool IsPostBy(AppendedEvent e, AgentId agent) =>
        e.Event.Type.Value == PostProjector.PostAcceptedType
        && string.Equals(e.Event.Actor?.Value, agent.Value, StringComparison.Ordinal);

    private Result<PostureFacts> ComputePosture()
    {
        var own = _standing.Value;
        var standings = new Dictionary<string, AgentStanding>(StringComparer.Ordinal);
        if (own is not null) standings[Agent.Value] = own;

        if (!_options.Findings)
            return AgentStandingProjector.PostureOf(standings, Agent);

        // R7.19's one payload-keyed clause: the findings the agent holds, the signals on them and each caster's standing, owner and key status, which VerificationProjector reads.
        var signals = SignalsOn([.. Slice.Rows.Select(r => r.Event)], Agent);
        var mine = _posts.Value;
        var findings = mine.Where(p => p.Kind == "finding").ToArray();
        if (findings.Length == 0)
            return AgentStandingProjector.PostureOf(standings, Agent);

        foreach (var signal in signals)
            if (!standings.ContainsKey(signal.Author) && AgentId.Parse(signal.Author).TryGetValue(out var caster, out _) && Verified.StandingOf(caster!) is { } standing)
                standings[signal.Author] = standing;

        // The posts the verification reads, in log order, each once: the agent's own (its findings are the targets) and the signals on them. Another agent's post the read holds (a thread's root, say) is not
        // among them, so no question is asked about an agent whose stream was not read.
        var considered = ImmutableArray.CreateRange(
            mine.Concat(signals).DistinctBy(p => p.PostId, StringComparer.Ordinal).OrderBy(p => Verified.PositionOf(p.PostId) ?? long.MaxValue));

        bool Servable(string postId) => Verified.ModerationOf(postId) is not { } state || state.MayServe;
        var verification = VerificationProjector.Fold(considered, standings, Servable, DisputedPosts.Fold(Verified, considered));
        return AgentStandingProjector.PostureOf(standings, Agent, VerificationProjector.VerifiedFindingsBy(verification, considered, Agent));
    }
}
