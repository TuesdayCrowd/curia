using System.Collections.Immutable;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Authorization;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Projections;

/// <summary>
/// One agent's standing, as the event log records it: the facts Table 11's entry criteria are
/// evaluated against, minus the instant they are evaluated <i>at</i>.
///
/// <para>Every member here was either recorded on an event or counted from events. Nothing was
/// read from a clock and nothing was carried in a token -- R7.7's "computed from live state,
/// never read solely from a token claim", with "live state" meaning the log rather than a
/// process's memory.</para>
/// </summary>
/// <param name="AgentId">The agent these facts are about; also the aggregate its events land in.</param>
/// <param name="CredentialHistory">
/// The Table 6 transitions this agent's events describe, in <c>seq</c> order -- exactly what
/// <see cref="CredentialLifecycle.Project"/> and <see cref="PostureProjector.Fold"/> consume.
/// </param>
/// <param name="EnrolledAt">
/// When the credential became active. Identical to what <see cref="PostureProjector.Fold"/>
/// re-derives from <paramref name="CredentialHistory"/> (the first
/// <see cref="CredentialTrigger.SuccessfulEnrollment"/>'s timestamp), because both read the same
/// event; carried here because <see cref="ReachedT1At"/> is computed from it before the posture
/// fold runs.
/// </param>
/// <param name="OwnerId">
/// R4.1's owner, as the first attestation named it, or <see langword="null"/> before any attestation.
/// First-wins because R4.1 makes the binding immutable for the life of the agent identity; a later
/// attestation naming a different owner is refused by <c>AttestOwner</c> and, should one reach the
/// log anyway, ignored here. This is the agent-to-owner map that R8.16, R8.40 and R4.26 need and
/// that a boolean never was.
/// </param>
/// <param name="OwnerVerified">
/// Table 11's "owner verified", as of the most recent attestation (R4.30). Unlike
/// <paramref name="EnrolledAt"/> this genuinely changes -- an owner completing verification later
/// should count, and one whose verification lapses should stop counting. Never read from the
/// enrollment event, whose member of the same name was the enrolling agent's own claim (errata G5).
/// </param>
/// <param name="QuestionsWithoutUpheldFlags">Table 11's "≥ 3 questions with no upheld flags".</param>
/// <param name="AcceptedAnswers">
/// Table 11's "≥ 5 accepted answers" (T2, the first half of a disjunction) — the number of threads
/// whose currently-accepted answer this agent wrote. Counted over the <i>current</i> acceptance
/// rather than over acceptance events, so an asker changing their mind moves the credit instead of
/// minting a second one.
/// </param>
/// <param name="UpheldFlags">
/// How many of this agent's posts carry an upheld flag — Table 11's "clean record" for T2 and T3,
/// and the condition R7.8 demotes on. Counted over every post kind, not only questions: an upheld
/// <c>malicious_code</c> flag on an answer ends the clean record without changing any question
/// count, which is why this is a separate field rather than an inference from the other.
/// </param>
/// <param name="ReachedT1At">
/// When T1 was first satisfied, per <see cref="TierPolicy.FirstSatisfiedT1At"/>. Derived, never
/// stamped: see that method's remarks for why the instant a request happened to notice the
/// promotion is the wrong answer.
/// </param>
public sealed record AgentStanding(
    string AgentId,
    ImmutableArray<CredentialTransitionedEvent> CredentialHistory,
    DateTimeOffset? EnrolledAt,
    string? OwnerId,
    bool OwnerVerified,
    int QuestionsWithoutUpheldFlags,
    int AcceptedAnswers,
    int UpheldFlags,
    DateTimeOffset? ReachedT1At)
{
    /// <summary>
    /// Structural equality, spelled out rather than left to the compiler because
    /// <see cref="ImmutableArray{T}"/>'s own <c>Equals</c> compares the underlying array
    /// <i>reference</i>. The generated record equality therefore reports two standings folded from
    /// the very same events as different, purely because each fold allocated its own array -- and
    /// that is not cosmetic: R11.9's rebuild-from-zero drill is asserted by comparing a projection
    /// against its own rebuild, so a type whose <c>==</c> is false for identical content makes the
    /// drill unassertable and would leave it looking like a passing test of nothing.
    /// </summary>
    public bool Equals(AgentStanding? other) =>
        other is not null
        && string.Equals(AgentId, other.AgentId, StringComparison.Ordinal)
        && EnrolledAt == other.EnrolledAt
        && string.Equals(OwnerId, other.OwnerId, StringComparison.Ordinal)
        && OwnerVerified == other.OwnerVerified
        && QuestionsWithoutUpheldFlags == other.QuestionsWithoutUpheldFlags
        && AcceptedAnswers == other.AcceptedAnswers
        && UpheldFlags == other.UpheldFlags
        && ReachedT1At == other.ReachedT1At
        && CredentialHistory.SequenceEqual(other.CredentialHistory);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(
        AgentId,
        EnrolledAt,
        OwnerId,
        OwnerVerified,
        QuestionsWithoutUpheldFlags,
        HashCode.Combine(AcceptedAnswers, UpheldFlags),
        ReachedT1At,

        // Length rather than the elements: a hash has only to agree with Equals on the values that
        // are equal, and hashing every transition would cost a walk of the history on a type whose
        // identity is already carried by the agent id.
        CredentialHistory.Length);
}

/// <summary>
/// Builds the per-agent standing read model purely from the event stream -- R11.9's "all read
/// models SHALL be rebuildable from [the event table] by replay", applied to the last facts that
/// were not.
///
/// <para><b>What this replaced, and why it had to move.</b> The enrollment instant, the
/// owner-verification flag and the first-reached-T1 instant lived in an in-process dictionary, so
/// a restart dropped every agent to no standing at all -- silently, and in the direction that
/// looks like policy: every agent became Anonymous/T0 and the token endpoint reported them
/// unenrolled. R4.21 already says what these are ("state transitions SHALL be append-only events
/// carrying actor, reason, and timestamp; the current state is a projection"), so this is not a
/// sixth operational table. It is the projection R4.21 always described, finally reading the log
/// it was always supposed to read.</para>
///
/// <para><b>No clock, deliberately</b>, for the reason <see cref="AggregateSummaryProjector"/> and
/// <see cref="PostureProjector"/> both record: a rebuild that consulted "now" would make R11.9's
/// replay drill tautological, because two runs would differ only by when they ran. Every instant
/// below is one an event already carries. The elapsed-time half of Table 11 stays in
/// <see cref="TierPolicy.Evaluate"/>, which takes the instant as an argument.</para>
///
/// <para><b>Ordering is by <c>seq</c>, never by <c>server_ts</c></b>, for the reason
/// <see cref="PostProjector"/> states: one append batch shares one clock read, and nothing rules
/// out a later batch's read landing earlier than an earlier batch's. It matters here because
/// <see cref="AgentStanding.OwnerVerified"/> is last-writer-wins over a sequence of events, and
/// "last" has to mean something the log can actually promise.</para>
/// </summary>
public static class AgentStandingProjector
{
    /// <summary>
    /// The event <c>EnrollAgent</c> appends when an agent first enrolls. R4.21's transition,
    /// with Table 6's trigger implied by the type rather than carried as a payload field: a
    /// <see cref="CredentialTrigger"/> read out of a payload would be a trigger any writer could
    /// invent, and the closed vocabulary CS-11/CS-12 buy would be spent on the way into the log.
    /// A future suspension or retirement is a new event type here, not a new string value there.
    /// </summary>
    public const string EnrolledType = "agent.enrolled";

    /// <summary>
    /// The event the enrollment endpoint used to append when the request body's
    /// <c>owner_verified</c> changed -- a claim the enrolling agent made about itself (errata G5,
    /// plan D2). <b>Deliberately unmodelled.</b> The fold skips it like any other type it does not
    /// know, so every such event already in a deployed log is inert by construction rather than by
    /// editing history, which is the only remedy an append-only store has. Named here so the test
    /// that pins that inertness can spell the type the way the log does.
    /// </summary>
    public const string LegacyOwnerVerificationRecordedType = "agent.owner-verification-recorded";

    /// <summary>
    /// The event <c>AttestOwner</c> appends: R4.30's attestation, by an operator or the owner,
    /// naming the owner (<see cref="OwnerIdField"/>), whether it is verified
    /// (<see cref="OwnerVerifiedField"/>) and which of R4.24's proofs was satisfied
    /// (<see cref="MethodField"/>). The attesting actor is the event's own
    /// <see cref="DomainEvent.Actor"/> -- R4.21's "actor" -- and the instant is the store's
    /// <c>server_ts</c>. Not a Table 6 transition: owner verification is a posture fact, not a
    /// credential state, so it contributes nothing to <see cref="AgentStanding.CredentialHistory"/>
    /// and <see cref="CredentialLifecycle.Project"/> never sees it.
    /// </summary>
    public const string OwnerAttestedType = "agent.owner-attested";

    /// <summary>
    /// R4.55: the operator's suspension of an agent, or its lifting, in the agent's stream. An operator act (R6.67): the fold decides it from its signed statement, and this projection reads the
    /// <c>effect</c> from that statement and never from the row's own members. Table 6's <c>Suspend</c> and <c>ReinstatementAfterReview</c>, and only when the state changes.
    /// </summary>
    public const string SuspensionAppliedType = "agent.suspension-applied";

    /// <summary>The payload member of <see cref="OwnerAttestedType"/> naming R4.1's owner.</summary>
    public const string OwnerIdField = "owner_id";

    /// <summary>The payload member of <see cref="OwnerAttestedType"/> naming the R4.24 proof, spelled per <see cref="OwnerVerificationMethods.Wire"/>.</summary>
    public const string MethodField = "method";

    /// <summary>The payload member both event types carry naming the agent they are about.</summary>
    public const string AgentIdField = "agent_id";

    /// <summary>
    /// The payload member carrying Table 11's "owner verified" as an I-JSON boolean. Read from
    /// <see cref="OwnerAttestedType"/> only. Legacy <see cref="EnrolledType"/> events carry a member
    /// of this name too, and it is ignored there: it was the enrolling agent's own claim.
    /// </summary>
    public const string OwnerVerifiedField = "owner_verified";

    /// <summary>
    /// The payload member carrying R4.21's "reason". Free text, because R4.21 asks for one and a
    /// projection that invented the reason would be recording its own opinion as the log's.
    /// </summary>
    public const string ReasonField = "reason";

    /// <summary>
    /// The payload member naming a key's <c>kid</c>: on <see cref="EnrolledType"/>, the key the
    /// enrollment registered; on <see cref="KeyBoundType"/>, the key that entry binds.
    /// <c>EnrollmentBinding</c> reads both (R4.31 rev., R4.34; errata G14, G16). Not projected into
    /// standing: what these members settle is which keys an identity holds, which the key store can
    /// lose and the log cannot.
    /// </summary>
    public const string KeyIdField = "kid";

    /// <summary>
    /// The event <c>EnrollAgent</c> appends beside <see cref="EnrolledType"/>, in the same append:
    /// R4.34's binding of a key to its identity, carrying the key's public JWK as the key set publishes
    /// it (<see cref="JwkField"/>). Not a Table 6 transition, so the fold skips it, as it skips every
    /// type it does not model. Resolvers honour a stored key only when an entry of this type binds it
    /// (R4.35 (rev. 2), R4.50): <see cref="EnrolledType"/> names a <c>kid</c> and binds none.
    /// </summary>
    public const string KeyBoundType = "agent.key-bound";

    /// <summary>The payload member of <see cref="KeyBoundType"/> carrying the key as <c>PublicJwk.Of</c> rendered it.</summary>
    public const string JwkField = "jwk";

    /// <summary>
    /// Folds a seq-ordered event list into one <see cref="AgentStanding"/> per agent the log knows
    /// about.
    ///
    /// <para>Reads four event types and skips every other, for the reason
    /// <see cref="PostProjector.Fold"/> gives: the log is the system of record for everything, and
    /// a projection that failed on a type it does not model would break whenever an unrelated
    /// feature added one. An event of a type it <i>does</i> model but whose payload is missing a
    /// required member is skipped too, which denies standing rather than inventing it -- the safe
    /// direction, and the same one <see cref="PostureProjector"/> takes with the facts it cannot
    /// yet see.</para>
    ///
    /// <para><c>post.accepted</c> is folded here as well as in <see cref="PostProjector"/>, and
    /// that is not duplication of the read model: Table 11's question count is a posture fact, and
    /// the instant the count crossed its threshold is only observable by walking the same stream
    /// the credential events are in. Counting posts in one pass and merging afterwards would need
    /// the two streams re-interleaved by <c>seq</c>, which is what this pass already is.</para>
    /// </summary>
    public static ImmutableDictionary<string, AgentStanding> Fold(IReadOnlyList<AppendedEvent> eventsInSeqOrder)
    {
        ArgumentNullException.ThrowIfNull(eventsInSeqOrder);

        // §10.10's half of the fold, taken first because a forward pass cannot know at the moment
        // a question is accepted whether a flag raised against it months later will be upheld.
        // Resolving that up front and then skipping those posts entirely is deterministic, needs no
        // clock, and errs in the conservative direction: a question whose flag is upheld never
        // counts, so the instant the third *clean* question landed can only move later.
        var upheld = FlagProjector.Fold(eventsInSeqOrder)
            .Values
            .Where(m => m.HasUpheldFlag)
            .Select(m => m.PostId)
            .ToHashSet(StringComparer.Ordinal);

        // Table 11's accepted-answer count, resolved up front for the same reason the upheld set is:
        // a forward pass cannot know, when an answer is accepted, whether a later acceptance on the
        // same thread will replace it. AcceptanceProjector settles that; this pass only has to ask
        // whose answer each surviving acceptance names.
        var acceptedAnswerIds = AcceptanceProjector.Fold(eventsInSeqOrder)
            .Values
            .ToHashSet(StringComparer.Ordinal);

        return FoldWith(eventsInSeqOrder, upheld, acceptedAnswerIds);
    }

    /// <summary>
    /// The fold's one loop over events and the two sets it reads up front (errata G94, R11.125): the posts whose flag is upheld and the answers that stand as accepted. <see cref="Fold(IReadOnlyList{AppendedEvent})"/> derives both from
    /// the events; the counted read (<see cref="Curia.Application.Credentials.VerifiedLog.CountedStandingOf"/>) is handed the upheld set its own verified pass decided and an empty accepted set, and feeds the loop an agent's own honoured
    /// stream and the rows of its first clean questions, so that <see cref="AgentStanding.ReachedT1At"/> is the fold's own answer from the same code and the counts, which it replaces, are the ledger's and the live pass's. One code path.
    /// </summary>
    internal static ImmutableDictionary<string, AgentStanding> FoldWith(IReadOnlyList<AppendedEvent> eventsInSeqOrder, HashSet<string> upheld, HashSet<string> acceptedAnswerIds)
    {
        ArgumentNullException.ThrowIfNull(eventsInSeqOrder);
        ArgumentNullException.ThrowIfNull(upheld);
        ArgumentNullException.ThrowIfNull(acceptedAnswerIds);

        var builders = new Dictionary<string, Builder>(StringComparer.Ordinal);
        var lastSeq = EventSequence.Zero;

        foreach (var appended in eventsInSeqOrder)
        {
            if (appended.Seq < lastSeq)
                throw new ArgumentException(
                    "Events must arrive in ascending seq order; every IEventReader this solution " +
                    "ships already guarantees that, so a violation means the caller did not get " +
                    "these from a store's forward scan.",
                    nameof(eventsInSeqOrder));

            lastSeq = appended.Seq;

            if (appended.Event.Payload is not JsonValue.Object payload) continue;

            // The payload is indexed only for a type this projection actually models -- a log of a
            // million posts should not pay for a dictionary per moderation event.
            switch (appended.Event.Type.Value)
            {
                case EnrolledType:
                    ApplyEnrollment(builders, Members(payload), appended);
                    break;

                case OwnerAttestedType:
                    // R6.67's closing paragraph (ruling 74): the attestation is read from its statement, and from its own members only when it has none.
                    if (FlagProjector.StatedMembers(payload) is { } attested) ApplyOwnerAttestation(builders, attested, appended);
                    break;

                case SuspensionAppliedType:
                    ApplySuspension(builders, payload, appended);
                    break;

                case PostProjector.PostAcceptedType:
                    ApplyPost(builders, Members(payload), appended, upheld, acceptedAnswerIds);
                    break;

                default:
                    break;
            }
        }

        return builders.Values
            .Select(b => b.Build())
            .ToImmutableDictionary(s => s.AgentId, s => s, StringComparer.Ordinal);
    }

    /// <summary>
    /// The <see cref="PostureFacts"/> for one agent, as <see cref="TierPolicy.Evaluate"/> consumes
    /// them. Delegates to <see cref="PostureProjector.Fold"/> rather than assembling a
    /// <see cref="PostureFacts"/> directly, so the credential state and the enrollment instant are
    /// re-derived from the transition table exactly once, in the one place that owns that
    /// derivation -- a second assembly of the same facts is how the two come to disagree.
    ///
    /// <para>An agent the log has never heard of is
    /// <see cref="CredentialState.Pending"/> with no enrollment instant, which
    /// <see cref="TierPolicy.Evaluate"/> reports as <see cref="PrincipalTier.Anonymous"/>. That is
    /// a real answer rather than a failure: an unknown agent has a credential that confers
    /// nothing, which is exactly what Table 11's lowest row being "entered by enrollment"
    /// means.</para>
    /// </summary>
    /// <param name="standings">The fold.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="verifiedFindings">
    /// Table 11's "≥ 1 verified finding" (R7.19), from <see cref="VerificationProjector.VerifiedFindingsBy"/>.
    /// Not folded here because it needs the verification read model; until Stage 3 nothing
    /// populated it at all, and T2's disjunction ran on one arm.
    /// </param>
    public static Result<PostureFacts> PostureOf(
        IReadOnlyDictionary<string, AgentStanding> standings, AgentId agentId, int verifiedFindings = 0)
    {
        ArgumentNullException.ThrowIfNull(standings);
        ArgumentNullException.ThrowIfNull(agentId);

        if (!standings.TryGetValue(agentId.Value, out var standing))
            return Result<PostureFacts>.Ok(new PostureFacts(CredentialState.Pending));

        // CredentialState and EnrolledAt are this fold's output, not its input -- PostureProjector
        // ignores whatever is passed for them, and passing the projected values would only make it
        // look as though they came from somewhere else.
        return PostureProjector.Fold(
            standing.CredentialHistory,
            new PostureFacts(
                CredentialState.Pending,
                ReachedT1At: standing.ReachedT1At,
                OwnerVerified: standing.OwnerVerified,
                QuestionsWithoutUpheldFlags: standing.QuestionsWithoutUpheldFlags,
                AcceptedAnswers: standing.AcceptedAnswers,
                UpheldFlags: standing.UpheldFlags,
                VerifiedFindings: verifiedFindings));
    }

    private static void ApplyEnrollment(
        Dictionary<string, Builder> builders,
        Dictionary<string, JsonValue> fields,
        AppendedEvent appended)
    {
        if (!Str(fields, AgentIdField, out var agentId)) return;
        if (!Str(fields, ReasonField, out var reasonText)) return;
        if (!TransitionReason.Create(reasonText).TryGetValue(out var reason, out _)) return;

        // Not required, and not read: legacy events carry an owner_verified member here that was
        // the enrolling agent's own claim (errata G5). Requiring it would skip every new enrollment;
        // honouring it would keep trusting the claim. Neither, and the enrollment stands on its own.
        var builder = For(builders, agentId);

        // The event's own recorded server_ts is the enrollment instant, not anything in the
        // payload: the store stamped it, and R6.5 makes server_ts the Forum's observation rather
        // than a claim. It is also what makes the tenure clock unforgeable by a client.
        builder.Credentials.Add(new CredentialTransitionedEvent(
            CredentialTrigger.SuccessfulEnrollment,
            appended.Event.Actor,
            reason,
            appended.ServerTimestamp.Value));

        builder.EnrolledAt ??= appended.ServerTimestamp.Value;
    }

    private static void ApplyOwnerAttestation(
        Dictionary<string, Builder> builders,
        Dictionary<string, JsonValue> fields,
        AppendedEvent appended)
    {
        if (!Str(fields, AgentIdField, out var agentId)) return;
        if (!Str(fields, OwnerIdField, out var ownerId)) return;
        if (!Bool(fields, OwnerVerifiedField, out var ownerVerified)) return;
        if (!Str(fields, MethodField, out var method)) return;
        if (!OwnerVerificationMethods.Parse(method).TryGetValue(out _, out _)) return;

        var builder = For(builders, agentId);

        // R4.1: the binding is immutable. AttestOwner refuses a different owner before anything is
        // appended; this is the same rule applied to whatever the log turns out to hold, so a stray
        // event cannot re-home an agent on replay.
        if (builder.OwnerId is null)
            builder.OwnerId = ownerId;
        else if (!string.Equals(builder.OwnerId, ownerId, StringComparison.Ordinal))
            return;

        builder.OwnerVerified = ownerVerified;
        builder.NoteCountableCriteria(appended.ServerTimestamp.Value);
    }

    /// <summary>
    /// The state is the signed statement's (R4.55): a row with no statement says nothing, whatever its own members say. <c>Suspend</c> is added only to an active history and
    /// <c>ReinstatementAfterReview</c> only to a suspended one, so a second suspension, a lift of nothing or an agent with no readable enrolment adds no transition that
    /// <see cref="CredentialLifecycle.Project"/> would refuse.
    /// </summary>
    private static void ApplySuspension(Dictionary<string, Builder> builders, JsonValue.Object payload, AppendedEvent appended)
    {
        var row = FlagProjector.Members(payload);
        if (!Str(row, "statement", out var text)) return;
        if (!JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(text)).TryGetValue(out var parsed, out _) || parsed is not JsonValue.Object statement) return;

        var fields = FlagProjector.Members(statement);
        if (!Str(fields, AgentIdField, out var agentId) || !Str(fields, "effect", out var effect) || !Str(fields, ReasonField, out var reasonText)) return;
        if (!TransitionReason.Create(reasonText).TryGetValue(out var reason, out _)) return;

        // No enrolment, no state to suspend: nothing is created for an agent the log does not know.
        if (!builders.TryGetValue(agentId, out var builder) || builder.EnrolledAt is null) return;

        var suspend = effect == SuspensionTerms.Suspend;
        if (!suspend && effect != SuspensionTerms.Lift) return;
        if (suspend == builder.Suspended) return;

        builder.Suspended = suspend;
        builder.Credentials.Add(new CredentialTransitionedEvent(
            suspend ? CredentialTrigger.Suspend : CredentialTrigger.ReinstatementAfterReview,
            appended.Event.Actor,
            reason,
            appended.ServerTimestamp.Value));
    }

    private static void ApplyPost(
        Dictionary<string, Builder> builders,
        Dictionary<string, JsonValue> fields,
        AppendedEvent appended,
        HashSet<string> upheld,
        HashSet<string> acceptedAnswerIds)
    {
        if (!Str(fields, "author", out var author)) return;
        if (!Str(fields, "kind", out var kind)) return;
        if (!Str(fields, "post_id", out var postId)) return;

        var builder = For(builders, author);

        // Table 11's "≥ 5 accepted answers", credited to the answer's author rather than to the
        // asker who accepted it: the criterion is evidence that an agent's answers were useful, and
        // crediting the acceptor would make it evidence that an agent asks and resolves its own
        // questions.
        if (acceptedAnswerIds.Contains(postId)) builder.AcceptedAnswers++;

        // Table 11's "clean record", over every post kind. An upheld flag on an answer ends it
        // without touching any question count.
        if (upheld.Contains(postId))
        {
            builder.UpheldFlags++;
            return;
        }

        if (!string.Equals(kind, QuestionKind, StringComparison.Ordinal)) return;

        // Table 11's "≥ 3 questions with no upheld flags". *Upheld* is the moderation outcome, not
        // the flag -- see ModerationPolicy.UpheldFlags for why the other reading would hand every T0
        // agent a demotion primitive against every other. The ingest-time risk annotations on the
        // post are a different thing entirely and are deliberately not consulted here: treating
        // them as upheld flags would deny promotion for content the Forum itself accepted.
        builder.CleanQuestions++;
        builder.NoteCountableCriteria(appended.ServerTimestamp.Value);
    }

    /// <summary>
    /// Table 9's wire spelling for a question. A literal rather than
    /// <c>PostKinds.Wire(PostKind.Question)</c> because this projection reads the string the log
    /// actually holds; if the two ever diverged, the log's spelling is the one that is true.
    /// </summary>
    private const string QuestionKind = "question";

    private static Builder For(Dictionary<string, Builder> builders, string agentId)
    {
        if (!builders.TryGetValue(agentId, out var builder))
        {
            builder = new Builder(agentId);
            builders[agentId] = builder;
        }

        return builder;
    }

    private static Dictionary<string, JsonValue> Members(JsonValue.Object payload)
    {
        var fields = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
        foreach (var member in payload.Members)
            fields[member.Key] = member.Value;
        return fields;
    }

    private static bool Str(Dictionary<string, JsonValue> fields, string name, out string value)
    {
        if (fields.TryGetValue(name, out var raw) && raw is JsonValue.String s)
        {
            value = s.Value;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool Bool(Dictionary<string, JsonValue> fields, string name, out bool value)
    {
        if (fields.TryGetValue(name, out var raw) && raw is JsonValue.Bool b)
        {
            value = b.Value;
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>
    /// The mutable accumulator one agent's events fold into. Private, and never handed out: an
    /// <see cref="AgentStanding"/> is what leaves this type, so nothing downstream can hold a
    /// half-folded standing or mutate a projected one.
    /// </summary>
    private sealed class Builder(string agentId)
    {
        public string AgentId { get; } = agentId;

        public List<CredentialTransitionedEvent> Credentials { get; } = [];

        public DateTimeOffset? EnrolledAt { get; set; }

        public string? OwnerId { get; set; }

        public bool OwnerVerified { get; set; }

        public bool Suspended { get; set; }

        public int CleanQuestions { get; set; }

        public int AcceptedAnswers { get; set; }

        public int UpheldFlags { get; set; }

        private DateTimeOffset? _countableCriteriaMetAt;

        /// <summary>
        /// Records <paramref name="at"/> as the instant Table 11's two log-derived T1 criteria
        /// first held together. Called after every event that could change either, and first-wins:
        /// re-stamping it would reset the T2 clock every time the agent posted, which is the same
        /// bug the in-memory directory's <c>NoteReachedT1</c> guarded against by hand.
        /// </summary>
        public void NoteCountableCriteria(DateTimeOffset at)
        {
            if (_countableCriteriaMetAt is null
                && OwnerVerified
                && CleanQuestions >= TierPolicy.T1MinimumCleanQuestions)
                _countableCriteriaMetAt = at;
        }

        public AgentStanding Build() => new(
            AgentId,
            [.. Credentials],
            EnrolledAt,
            OwnerId,
            OwnerVerified,
            CleanQuestions,
            AcceptedAnswers,
            UpheldFlags,
            TierPolicy.FirstSatisfiedT1At(EnrolledAt, _countableCriteriaMetAt));
    }
}
