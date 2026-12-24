using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Screening;

namespace Curia.Application.Moderation;

/// <summary>What the log recorded when a flag was accepted.</summary>
/// <param name="PostId">The post flagged.</param>
/// <param name="Kind">The flag's type.</param>
/// <param name="RaisedAt">The store's <c>server_ts</c> for the append — R6.5's Forum observation.</param>
public sealed record FlagRaised(string PostId, FlagKind Kind, DateTimeOffset RaisedAt);

/// <summary>
/// R10.35's "any credentialed agent MAY flag content", as a use case.
///
/// <para><b>The flag is committed, not published (R10.62).</b> R6.46 and R6.47 make every event a
/// leaf and R6.51 serves every leaf's input to anyone, so a flag written as an event carrying its
/// raiser and rationale was published — executed in errata G13. The post, the raiser, the rationale
/// and a fresh salt go to the private store (R11.32); the log receives <c>flag.committed</c> on the
/// flag's own aggregate, with no actor, naming the kind and a salted commitment to the rest. The
/// kind and instant stay public so R10.39's volume by category is auditable; which post it concerns
/// becomes public only when a moderation record adjudicates it (R10.60).</para>
///
/// <para><b>The private row is written first.</b> A row whose entry never lands is read by nothing,
/// since every read starts from the log. An entry whose row never landed would be a public
/// commitment nobody can open; <see cref="FlagDirectory"/> counts one if it ever exists, but the order
/// here means it should not.</para>
///
/// <para><b>The rationale is screened</b> under the two-regime table the post body uses: credential
/// material is refused (R10.26) and injection patterns are annotated. It persists in a store with no
/// redaction primitive behind it, and R10.28's argument applies unchanged.</para>
///
/// <para><b>Attributed by token rather than signed.</b> R10.37 requires a <i>moderation action</i> to
/// be a signed log entry; R10.35 requires no such thing of a flag. The raiser is the DPoP-bound
/// principal the transport authenticated.</para>
/// </summary>
public sealed class RaiseFlag
{
    /// <summary>
    /// A flag's own aggregate. Not its post's stream: the aggregate id is a member of the leaf
    /// (R6.46), and the post must not be (R10.62).
    /// </summary>
    public const string FlagAggregatePrefix = "flag:";

    private readonly IEventStore _events;
    private readonly IFlagDetailStore _details;
    private readonly UlidGenerator _ids;
    private readonly Func<string> _newSalt;
    private readonly Action<int, int> _redecided;

    /// <summary>R10.94 (errata G57): the most passes a flag is decided in (provisional); the pass that finds the log moved again at the last is <c>curia/flag/contended</c>.</summary>
    public const int Passes = 8;

    /// <param name="newSalt">The salt source. <see cref="FlagSalt.New"/> in production; a fixed value only in tests that pin a commitment.</param>
    /// <param name="onRedecided">
    /// Told <c>(pass, passes)</c> each time a pass's append was refused by the guard and the flag is decided again (R10.94's log line). The host's logger in
    /// production; it must not throw, and it receives neither the post nor the raiser.
    /// </param>
    public RaiseFlag(IEventStore events, IFlagDetailStore details, TimeProvider clock, Func<string>? newSalt = null, Action<int, int>? onRedecided = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(clock);

        _events = events;
        _details = details;
        _ids = new UlidGenerator(clock);
        _newSalt = newSalt ?? FlagSalt.New;
        _redecided = onRedecided ?? ((_, _) => { });
    }

    /// <summary>Records a flag against <paramref name="postId"/>, or reports why it was not recorded.</summary>
    /// <param name="postId">
    /// The post being flagged, as the host parsed it (R11.34, errata G18). Recorded privately, never in
    /// the log (R10.62). The parse outcome rather than a <see cref="PostId"/>, as
    /// <c>ClientAssertionValidationContext.ExpectedSubject</c> is, so each refusal is answered where
    /// this use case answered it before the type existed: an id of white space ahead of the
    /// rationale, and any other id that is no post id, which names no post the Forum minted, once
    /// the rationale is screened, where the post's stream was read.
    /// </param>
    /// <param name="raisedBy">The authenticated principal raising it. Recorded privately.</param>
    /// <param name="kind">One of R10.35's seven types. Public.</param>
    /// <param name="rationale">
    /// Required, screened, and recorded privately; the host's parse outcome, refused here with this
    /// path's own slugs (R10.68, R11.34): absent or blank is <see cref="ModerationErrors.RationaleRequired"/>,
    /// over the cap <see cref="FlagErrors.RationaleTooLong"/> whatever else it holds, and, under the cap,
    /// U+0000 or a lone surrogate, which no store holds, <see cref="FlagDetailRules.Unstorable"/>, the
    /// refusal the private store gave it.
    /// </param>
    /// <param name="asDecided">
    /// R4.56 (errata G163): the raiser's own stream at the version the caller authorized on, from the same read, or null where nothing authorized (a test seeding a log). An entry that joined the stream since, a suspension
    /// among them, is <see cref="DomainErrors.ConditionConflictType"/>, returned unretried: the caller reads and authorizes again, which this use case cannot.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<Result<FlagRaised>> RecordAsync(
        Result<PostId> postId,
        AgentId raisedBy,
        FlagKind kind,
        Result<Rationale> rationale,
        StreamCondition? asDecided,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(raisedBy);

        // An id of white space names no post, and is answered as accept and GET …/flags answer it
        // (R11.33, errata G17): it once reached this use case unrefused, and a guard here threw on it,
        // which answered 500 to any credentialed agent. Before screening, so such an id costs no screen
        // (D32).
        if (!postId.TryGetValue(out var target, out var postIdError)
            && postIdError!.Type is StorableText.AbsentType or StorableText.BlankType)
            return Result<FlagRaised>.Fail(FlagErrors.NotAPostId());

        // R10.68 (errata G18): before screening and before the post's stream is read.
        if (!rationale.TryGetValue(out var reason, out var rationaleError))
            return Result<FlagRaised>.Fail(RefusalOf(rationaleError!));

        // SCREEN, before anything is written. The screener takes a span, which cannot be stored in
        // a field, so this phase structurally cannot retain what it screened.
        var screened = ContentScreener.ScreenText(Encoding.UTF8.GetBytes(reason!.Value));
        if (!screened.TryGetValue(out var screening, out var screeningError))
            return Result<FlagRaised>.Fail(screeningError!);

        if (!screening!.MayPersist)
            return Result<FlagRaised>.Fail(FlagErrors.RationaleRejected(screening.Annotations));

        // Any other id that is no post id names no post: the Forum mints a post's id as an uppercase
        // ULID. Answered where the post's stream was read for it.
        if (target is null)
            return Result<FlagRaised>.Fail(FlagErrors.NotAPostId());

        if (!AggregateId.Create(target.Value).TryGetValue(out var post, out var postError))
            return Result<FlagRaised>.Fail(postError!);

        // The post's own stream, read to establish that there is a post at all: an append-only store
        // cannot take back a flag raised against a typo.
        var history = await _events.ReadByAggregateAsync(post, cancellationToken).ConfigureAwait(false);
        if (!history.TryGetValue(out var events, out var readError))
            return Result<FlagRaised>.Fail(readError!);

        // D39, R10.35 (annotated): a post exists when its stream holds a post.accepted event, and an event of any other
        // type under the id (an agent enrolled under a post-shaped id, a flag, a log or key-lifecycle stream) is no post.
        // Any such event and not the last, so a post that later gained a moderation event is still flaggable.
        if (!events!.Any(e => e.Event.Type.Value == PostProjector.PostAcceptedType))
            return Result<FlagRaised>.Fail(FlagErrors.NoSuchPost(target.Value));

        // R10.70 (errata G18), R10.94 (errata G57): one flag of a type per raiser per post, refused before anything is written. Decided over the log joined with the
        // private store, which no guard can read from the events alone (the raiser and the post are private, R10.62), so the append carries a guard that sends the
        // decision back here when a flag of its kind has landed since the read: at most Passes times, each from a fresh read of both stores. The private row is
        // written on the first pass that reaches the append and never again (a row without an entry is read by nothing, so an abandoned pass leaves nothing counted).
        AggregateId? aggregate = null;
        DomainEvent? flagEvent = null;
        for (var pass = 1; pass <= Passes; pass++)
        {
            // After the cheap refusals, because it reads the private store and the entries its rows open (errata G87: the flags this raiser raised against this post, and none of the log besides).
            var flags = await FlagReads.ReadAsync(_events, _details, d =>
                string.Equals(d.PostId, target.Value, StringComparison.Ordinal) && string.Equals(d.RaisedBy, raisedBy.Value, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            if (!flags.TryGetValue(out var read, out var detailError))
                return Result<FlagRaised>.Fail(detailError!);

            var earlier = read!.Flags.FirstOrDefault(f =>
                string.Equals(f.PostId, target.Value, StringComparison.Ordinal)
                && string.Equals(f.RaisedBy, raisedBy.Value, StringComparison.Ordinal)
                && f.Kind == kind);
            if (earlier is not null)
                return Result<FlagRaised>.Fail(FlagErrors.AlreadyRaised(earlier.Kind, earlier.At));

            if (flagEvent is null)
            {
                if (!_ids.Next().TryGetValue(out var ulid, out var idError))
                    return Result<FlagRaised>.Fail(idError!);

                var flagId = ulid.ToString();
                if (!EventId.Create(flagId).TryGetValue(out var eventId, out var eventIdError))
                    return Result<FlagRaised>.Fail(eventIdError!);

                if (!AggregateId.Create(FlagAggregatePrefix + flagId).TryGetValue(out var flagAggregate, out var aggregateError))
                    return Result<FlagRaised>.Fail(aggregateError!);

                if (!EventType.Create(FlagProjector.FlagCommittedType).TryGetValue(out var type, out var typeError))
                    return Result<FlagRaised>.Fail(typeError!);

                var salt = _newSalt();
                if (!FlagCommitment.Of(target.Value, raisedBy.Value, reason.Value, salt).TryGetValue(out var commitment, out var commitmentError))
                    return Result<FlagRaised>.Fail(commitmentError!);

                // The private row first (see the remarks above).
                var stored = await _details
                    .AppendAsync(new FlagDetail(flagId, target.Value, raisedBy.Value, reason.Value, salt), cancellationToken)
                    .ConfigureAwait(false);
                if (!stored.TryGetValue(out _, out var storeError)) return Result<FlagRaised>.Fail(storeError!);

                var payload = new JsonValue.Object(
                [
                    new(FlagProjector.CommitmentField, new JsonValue.String(commitment!)),
                    new(FlagProjector.KindField, new JsonValue.String(FlagKinds.Wire(kind))),
                ]);

                aggregate = flagAggregate;
                flagEvent = new DomainEvent(eventId, type, null, payload);
            }

            var appended = await _events
                .AppendAsync(aggregate!.Value, AggregateVersion.New, [flagEvent], asDecided, FlagGuard.After(read.After, FlagKinds.Wire(kind)), cancellationToken)
                .ConfigureAwait(false);

            if (appended.TryGetValue(out var recorded, out var appendError))
                return Result<FlagRaised>.Ok(new FlagRaised(target.Value, kind, recorded![0].ServerTimestamp.Value));

            if (string.Equals(appendError!.Type, DomainErrors.AppendRedecideType, StringComparison.Ordinal))
            {
                try
                {
                    _redecided(pass, Passes);
                }
#pragma warning disable CA1031 // R10.94: the line is the host's log; a sink that fails must not turn a flag decided again into a 500 after its private row is written.
                catch (Exception)
#pragma warning restore CA1031
                {
                }

                continue;
            }

            // A delta over the cap was refused and not evaluated (R6.60): the read is too old to check, so this pass counts and the next reads afresh. Neither line is true of it.
            if (string.Equals(appendError.Type, DomainErrors.AppendDeltaTooLargeType, StringComparison.Ordinal))
                continue;

            return Result<FlagRaised>.Fail(appendError);
        }

        return Result<FlagRaised>.Fail(FlagErrors.Contended());
    }

    /// <summary>
    /// R11.34 (errata G18): the rule's refusal of a rationale, answered with the slug this path served
    /// before the type existed. The rule's <c>too-long</c> detail is R10.68's, byte for byte, since the
    /// field is <c>rationale</c> and the cap is <see cref="RationaleLimit.MaxUtf8Bytes"/>.
    /// </summary>
    private static Error RefusalOf(Error parsed) => parsed.Type switch
    {
        StorableText.AbsentType or StorableText.BlankType => ModerationErrors.RationaleRequired(),
        StorableText.TooLongType => FlagErrors.RationaleTooLong(0) with { Detail = parsed.Detail },
        _ => FlagDetailRules.UnstorableRationale(),
    };
}

/// <summary>The salt a flag's commitment is taken with (R10.62): 32 random bytes, base64url.</summary>
public static class FlagSalt
{
    public const int Bytes = 32;

    /// <summary>A fresh salt; 43 characters.</summary>
    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));
}

/// <summary>RFC 9457 problem-type slugs the flag path emits.</summary>
public static class FlagErrors
{
    /// <summary>
    /// A flag against a post the log has no record of. Named as its own condition rather than
    /// reported as a generic 404, so a client can tell "there is no such post" from "this route does
    /// not exist" — which return the same status and are very different problems.
    /// </summary>
    public static Error NoSuchPost(string postId) => new(
        "curia/flag/no-such-post",
        "No such post",
        $"post={postId}");

    /// <summary>
    /// R10.84 (errata G43): the value is no post id. Said in words and not as a placeholder, and none of the value is echoed
    /// (R11.34, errata G18), as <c>ClientAssertionValidator</c> does not echo a <c>client_id</c> that is no agent id. The type is
    /// the one a post the log does not hold has, since a client branches on "there is no such post".
    /// </summary>
    public static Error NotAPostId() => new(
        "curia/flag/no-such-post",
        "No such post",
        "the value given is not a post id");

    /// <summary>
    /// R10.26/R10.28: the rationale carried credential material and was refused. The detail names
    /// the category and its position (R10.27) and never the matched value — structurally, because
    /// <c>RiskFlag</c> has no member that can carry content.
    /// </summary>
    public static Error RationaleRejected(RiskAnnotations annotations) => RationaleRefusal.Of(
        "curia/flag/rationale-rejected",
        "The flag's rationale was rejected by ingest screening",
        annotations);

    /// <summary>R10.68 (errata G18): names the field and the byte count, never the value.</summary>
    public static Error RationaleTooLong(int bytes) => new(
        "curia/flag/rationale-too-long",
        "The flag's rationale is longer than R10.68 permits",
        $"field=rationale bytes={bytes}: at most {RationaleLimit.MaxUtf8Bytes} UTF-8 bytes");

    /// <summary>
    /// R10.70 (errata G18): this raiser already flagged this post with this type. Names the type and
    /// the earlier flag's instant, never its rationale.
    /// </summary>
    public static Error AlreadyRaised(FlagKind kind, ServerTimestamp at) => new(
        "curia/flag/already-raised",
        "This agent has already raised a flag of this type against this post",
        $"kind={FlagKinds.Wire(kind)} raised_at={at.Value:o}");

    /// <summary>
    /// R7.22 (errata G18, review of 4b3e91a): another flag by this raiser is being counted and
    /// recorded. Names no post and no kind; nothing was spent, and the flag may be sent again.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1030:Use events where appropriate",
        Justification = "Names the condition curia/flag/raise-in-flight, as its siblings name theirs; it raises nothing.")]
    public static Error RaiseInFlight() => new(
        "curia/flag/raise-in-flight",
        "Another flag by this agent is being recorded",
        "retry once it completes (R7.22)");

    /// <summary>R10.94 (errata G57): the problem type of <see cref="Contended"/>.</summary>
    public const string ContendedType = "curia/flag/contended";

    /// <summary>
    /// R10.94: the log kept changing for every one of the flag's passes; nothing was recorded for it and it may be sent again. Names no post and no raiser; the
    /// route serves it without a detail.
    /// </summary>
    public static Error Contended() => new(
        ContendedType,
        "The flag could not be decided against a log that kept changing; nothing was recorded",
        "retry once the log is quieter (R10.94)");

    /// <summary>The raiser gate's store could not be reached, so the flag was neither counted nor written.</summary>
    public static Error RaiserGateUnavailable() => new(
        "curia/flag/raiser-gate-unavailable",
        "The flag could not be serialized",
        "the raiser gate's store could not be reached; nothing was written");
}
