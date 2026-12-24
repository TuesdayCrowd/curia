using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Application.Credentials;

/// <summary>An identity attested to the same owner as the one suspended, and whether it is itself suspended.</summary>
public sealed record SameOwnerIdentity(string Agent, bool Suspended);

/// <summary>A suspension or a lift the log holds and the Forum honours.</summary>
/// <param name="At">The store's <c>server_ts</c> for the row.</param>
/// <param name="LogIndex">The row's position.</param>
/// <param name="NoLiveKey">Whether the identity holds no live key, so it could not sign in either way.</param>
/// <param name="Attested">Whether the identity is attested to an owner at all.</param>
/// <param name="SameOwner">The other identities attested to the same owner.</param>
public sealed record SuspensionRecorded(string Agent, DateTimeOffset At, long LogIndex, bool NoLiveKey, bool Attested, ImmutableArray<SameOwnerIdentity> SameOwner);

/// <summary>
/// Errata G163 (fourth part), R4.55, R12.29: the one writer of <c>agent.suspension-applied</c>. The operator suspends an agent, or lifts its suspension, by a statement signed with the operator-acts key; no route,
/// no agent and no automated producer calls this. It reads the whole log, refuses what would change nothing, chains the statement to the last honoured suspension row (R6.67 step 4), appends on the stream's
/// version, reads again and reports success only for a row the Forum honours (R11.97).
/// </summary>
public sealed class RecordSuspension
{
    /// <summary>One retry, as <see cref="AttestOwner"/>: a conflict means another append to this agent's stream, and the re-read observes it.</summary>
    private const int Attempts = 2;

    private const string OperatorPrefix = "operator:";

    private readonly IEventStore _events;
    private readonly LifecycleVerifier _verifier;
    private readonly UlidGenerator _ids;

    public RecordSuspension(IEventStore events, LifecycleVerifier verifier, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(clock);

        _events = events;
        _verifier = verifier;
        _ids = new UlidGenerator(clock);
    }

    /// <param name="agentId">The agent; also the stream the row lands in. One that is no agent id is refused as not enrolled.</param>
    /// <param name="effect"><see cref="SuspensionTerms.Suspend"/> or <see cref="SuspensionTerms.Lift"/>.</param>
    /// <param name="reason">One of the effect's closed words (R4.55): the leaf is public and permanent, so it is never free text.</param>
    /// <param name="by">The operator's role, in the <c>operator:</c> namespace.</param>
    /// <param name="signer">The operator-acts key (R6.66), which must be the first operator key the log publishes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<Result<SuspensionRecorded>> RecordAsync(
        Result<AgentId> agentId,
        string effect,
        string reason,
        ActorId by,
        IOperatorActSigner signer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effect);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(signer);

        if (!SuspensionTerms.Allows(effect, reason))
            return Result<SuspensionRecorded>.Fail(SuspensionActErrors.UnknownReason(effect));

        if (by.Value is { } actor && actor.StartsWith(OperatorPrefix, StringComparison.Ordinal) && actor.AsSpan(OperatorPrefix.Length).IsWhiteSpace())
            return Result<SuspensionRecorded>.Fail(SuspensionActErrors.BlankOperatorName());

        if (!agentId.TryGetValue(out var agent, out _)) return Result<SuspensionRecorded>.Fail(SuspensionActErrors.NotEnrolled(null));

        if (!AggregateId.Create(agent!.Value).TryGetValue(out var aggregate, out var aggregateError))
            return Result<SuspensionRecorded>.Fail(aggregateError!);

        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var read = await _events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!read.TryGetValue(out var log, out var readError))
                return Result<SuspensionRecorded>.Fail(readError!);

            var seen = _verifier.OfLog(log!);
            if (seen.StandingOf(agent)?.EnrolledAt is null)
                return Result<SuspensionRecorded>.Fail(SuspensionActErrors.NotEnrolled(agent.Value));

            var chain = OperatorActStatements.ChainOf(seen, agent.Value, AgentStandingProjector.EnrolledType, AgentStandingProjector.SuspensionAppliedType);
            if (chain.Prev is not { } prev)
                return Result<SuspensionRecorded>.Fail(SuspensionActErrors.NotEnrolled(agent.Value));

            if (!AgentSuspension.Of(seen, agent).TryGetValue(out var suspended, out var stateError))
                return Result<SuspensionRecorded>.Fail(stateError!);

            // The fold takes a second suspend and a lift of nothing as acts that change nothing; the writer refuses both, and the public log holds no row that did nothing.
            if (suspended == (effect == SuspensionTerms.Suspend))
            {
                var inForce = SuspensionRecords.InForce(seen).FirstOrDefault(s => string.Equals(s.Agent, agent.Value, StringComparison.Ordinal));
                return Result<SuspensionRecorded>.Fail(suspended && inForce is not null
                    ? SuspensionActErrors.AlreadySuspended(agent.Value, inForce.Since, inForce.LogIndex)
                    : SuspensionActErrors.NotSuspended(agent.Value));
            }

            if (!OperatorActStatements.IsFirstOperatorKey(log!, signer))
                return Result<SuspensionRecorded>.Fail(KeyActErrors.OperatorKeyNotPublished());

            if (!LogLeaf.Hash(log![(int)prev]).TryGetValue(out var leaf, out var leafError))
                return Result<SuspensionRecorded>.Fail(leafError!);

            if (!AggregateVersion.From(chain.Version).TryGetValue(out var version, out var versionError))
                return Result<SuspensionRecorded>.Fail(versionError!);

            var attempted = await AppendAsync(aggregate, version, prev, LogEntries.Prefixed(leaf), agent, effect, reason, by, signer, cancellationToken)
                .ConfigureAwait(false);
            if (attempted.TryGetValue(out var recorded, out var attemptError))
                return Result<SuspensionRecorded>.Ok(recorded!);

            if (!string.Equals(attemptError!.Type, DomainErrors.ConcurrencyConflictType, StringComparison.Ordinal))
                return Result<SuspensionRecorded>.Fail(attemptError);
        }

        return Result<SuspensionRecorded>.Fail(SuspensionActErrors.Contended(agent.Value, Attempts));
    }

    private async Task<Result<SuspensionRecorded>> AppendAsync(
        AggregateId aggregate,
        AggregateVersion expectedVersion,
        long prev,
        string prevLeaf,
        AgentId agent,
        string effect,
        string reason,
        ActorId by,
        IOperatorActSigner signer,
        CancellationToken cancellationToken)
    {
        if (!_ids.Next().TryGetValue(out var ulid, out var idError))
            return Result<SuspensionRecorded>.Fail(idError!);
        if (!EventId.Create(ulid.ToString()).TryGetValue(out var eventId, out var eventIdError))
            return Result<SuspensionRecorded>.Fail(eventIdError!);
        if (!EventType.Create(AgentStandingProjector.SuspensionAppliedType).TryGetValue(out var type, out var typeError))
            return Result<SuspensionRecorded>.Fail(typeError!);
        if (!OperatorActStatements.SignSuspension(by.Value, agent.Value, effect, prev, prevLeaf, reason, signer).TryGetValue(out var signed, out var signError))
            return Result<SuspensionRecorded>.Fail(signError!);

        // The row states the statement's members (R6.67 step 3) but the three that are the statement's alone.
        var payload = new JsonValue.Object(
        [
            .. OperatorActStatements.Without(signed!.Members, "prev", "prev_leaf", "typ"),
            new(OperatorActStatements.StatementMember, new JsonValue.String(signed.Statement)),
            new(OperatorActStatements.AuthorizationMember, new JsonValue.String(signed.Authorization)),
        ]);

        var appended = await _events
            .AppendAsync(aggregate, expectedVersion, [new DomainEvent(eventId, type, by, payload)], cancellationToken)
            .ConfigureAwait(false);
        if (!appended.TryGetValue(out var written, out var appendError))
            return Result<SuspensionRecorded>.Fail(appendError!);

        // R11.97: the row is in the log either way; whether the Forum honours it is the fold's to say.
        var again = await _events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (!again.TryGetValue(out var after, out var afterError))
            return Result<SuspensionRecorded>.Fail(afterError!);

        var verified = _verifier.OfLog(after!);
        if (OperatorActStatements.Find(verified, eventId.Value) is not { } row)
            return Result<SuspensionRecorded>.Fail(SuspensionActErrors.Unread());
        if (row.Predicate is { } skipped)
            return Result<SuspensionRecorded>.Fail(ActErrors.NotHonoured(row.Index, skipped));

        var standings = verified.Standings();
        var suspendedNow = SuspensionRecords.InForce(verified).Select(s => s.Agent).ToHashSet(StringComparer.Ordinal);

        // Another act can follow between the append and the read: the row then stands and is not what the agent is now.
        if (suspendedNow.Contains(agent.Value) != (effect == SuspensionTerms.Suspend))
            return Result<SuspensionRecorded>.Fail(SuspensionActErrors.Superseded(row.Index, suspendedNow.Contains(agent.Value)));

        var owner = standings.GetValueOrDefault(agent.Value)?.OwnerId;
        ImmutableArray<SameOwnerIdentity> sameOwner = owner is null
            ? []
            : [.. standings.Values
                .Where(s => string.Equals(s.OwnerId, owner, StringComparison.Ordinal) && !string.Equals(s.AgentId, agent.Value, StringComparison.Ordinal))
                .Select(s => s.AgentId)
                .Order(StringComparer.Ordinal)
                .Select(a => new SameOwnerIdentity(a, suspendedNow.Contains(a)))];

        return Result<SuspensionRecorded>.Ok(new SuspensionRecorded(
            agent.Value, written[0].ServerTimestamp.Value, row.Index, verified.For(agent).Honoured.LiveCount() == 0, owner is not null, sameOwner));
    }
}

/// <summary>RFC 9457 problem-type slugs the suspension writer emits (R12.29). None names a statement, a signature or a payload member.</summary>
public static class SuspensionActErrors
{
    public const string AlreadySuspendedType = "curia/suspend/already-suspended";

    public const string NotSuspendedType = "curia/suspend/not-suspended";

    /// <summary>The row is in the log and the second read did not hold it, so nothing can be said of the state.</summary>
    public const string UnreadType = "curia/suspend/unread";

    /// <summary>The row is honoured and a later act changed the state before the writer read again.</summary>
    public const string SupersededType = "curia/suspend/superseded";

    public static Error Unread() => new(
        UnreadType,
        "The act was appended and could not be read back",
        "whether the Forum honours it is not known: run curia-operator suspensions --agent with this agent's id before anything else");

    public static Error Superseded(long index, bool suspendedNow) => new(
        SupersededType,
        "The act is not the agent's state now",
        "the row was recorded and is honoured at log index " + index.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ", and a later act changed the state: the agent is " + (suspendedNow ? "suspended now" : "not suspended now"));

    public static Error UnknownReason(string effect) => new(
        "curia/suspend/unknown-reason",
        "The reason is not one of the closed words for this act",
        "the reason must be one of " + string.Join(", ", effect == SuspensionTerms.Lift ? SuspensionTerms.LiftReasons : SuspensionTerms.SuspendReasons));

    public static Error BlankOperatorName() => new(
        "curia/suspend/blank-operator-name",
        "The operator's name is blank; a suspension names who recorded it",
        "the actor must be named operator:<name>, with a <name> that is not blank");

    /// <summary>No enrolment in the log, so there is nothing to suspend. A value that is no agent id is not echoed.</summary>
    public static Error NotEnrolled(string? agentId) => new(
        "curia/suspend/not-enrolled",
        "The agent has not enrolled, so there is nothing to suspend or to lift",
        "agent=" + (agentId is null ? "(no agent id)" : DisplayLiteral.Of(agentId)));

    public static Error AlreadySuspended(string agentId, DateTimeOffset since, long logIndex) => new(
        AlreadySuspendedType,
        RestoreRepairWording.Fill(SuspensionVerbWording.AlreadySuspended, DisplayLiteral.Of(agentId), since.ToString("O", CultureInfo.InvariantCulture), logIndex),
        null);

    public static Error NotSuspended(string agentId) => new(
        NotSuspendedType,
        RestoreRepairWording.Fill(SuspensionVerbWording.NotSuspended, DisplayLiteral.Of(agentId)),
        null);

    public static Error Contended(string agentId, int attempts) => new(
        "curia/suspend/contended",
        "The agent's stream is being appended to concurrently; nothing was recorded",
        "agent=" + DisplayLiteral.Of(agentId) + " attempts=" + attempts.ToString(CultureInfo.InvariantCulture));
}
