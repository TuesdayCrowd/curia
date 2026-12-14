using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Screening;

namespace Curia.Application.Ingest;

/// <summary>
/// §6.4's pipeline, composed from parts that already existed separately: <c>EnvelopeParser</c>
/// (ADMIT), <c>DetachedJws</c> (VERIFY), <c>ContentScreener</c> (SCREEN) and
/// <see cref="IEventStore"/> (PERSIST). What this type adds is the *sequence* and the phase types
/// that make it the only sequence.
///
/// <para><b>The one thing to check when reading this class</b> is that
/// <see cref="PersistAsync"/> writes <c>screened.Canonical</c> and nothing else -- no
/// re-canonicalization, no re-serialization of <see cref="PostEnvelope"/>, no normalization.
/// R6.12 is a byte-equality claim, and the only implementation that can keep it is one where the
/// bytes verified and the bytes written are the same object.</para>
/// </summary>
public sealed class IngestPipeline : IIngestPipeline
{
    private static readonly EventType PostAcceptedType = MustCreate(EventType.Create("post.accepted"));

    private readonly ILiveKeyResolver _keys;
    private readonly IEventStore _events;
    private readonly DetachedJws _jws;
    private readonly TimeProvider _clock;
    private readonly UlidGenerator _ids;
    private readonly AdmitLimits _limits;

    public IngestPipeline(
        ILiveKeyResolver keys,
        IEventStore events,
        IReadOnlyDictionary<string, IContentVerifier> verifiersByAlg,
        TimeProvider clock,
        AdmitLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(verifiersByAlg);
        ArgumentNullException.ThrowIfNull(clock);

        _keys = keys;
        _events = events;
        _jws = new DetachedJws(new Dictionary<string, IContentSigner>(), verifiersByAlg);
        _clock = clock;
        _ids = new UlidGenerator(clock);
        _limits = limits ?? AdmitLimits.Default;
    }

    /// <inheritdoc/>
    public Result<AdmittedSubmission> Admit(ReadOnlySpan<byte> wire) =>
        EnvelopeParser.Parse(wire, _limits)
            .Map(submission => new AdmittedSubmission(submission.Envelope, submission.Signature));

    /// <inheritdoc/>
    public async Task<Result<VerifiedSubmission>> VerifyAsync(
        AdmittedSubmission admitted,
        AgentId principalAgentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(admitted);
        ArgumentNullException.ThrowIfNull(principalAgentId);

        // R6.10: re-canonicalize from the *parsed* form rather than trusting the wire bytes to
        // already be canonical. A submitter who sends nearly-canonical bytes must not have their
        // signature checked against what they sent; it is checked against what the rules say their
        // document canonicalizes to, and if those differ the signature fails -- correctly.
        var canonical = CanonicalJson.CanonicalizeWithNfc(admitted.Document.Root);
        if (!canonical.TryGetValue(out var canonicalBytes, out var canonicalError))
            return Result<VerifiedSubmission>.Fail(canonicalError!);

        // R6.55 (errata G16): the envelope every later check reads is read from the canonical form
        // the signature is verified over, never from the submission as it arrived. The two differ
        // wherever a string arrived outside NFC (R6.9). The author was read from the arrival: an
        // identifier whose NFC form is another enrolled identity's matched its own principal, its key
        // resolved, and the post was accepted signed in the other identity's name. The canonical form
        // of an object is an object, so the cast cannot fail on anything CanonicalizeWithNfc returns.
        var signed = JsonReader.ParseUnrestricted(canonicalBytes.Span);
        if (!signed.TryGetValue(out var signedTree, out var signedError))
            return Result<VerifiedSubmission>.Fail(signedError!);

        var read = PostEnvelope.Read((JsonValue.Object)signedTree!);
        if (!read.TryGetValue(out var envelope, out var schemaError))
            return Result<VerifiedSubmission>.Fail(schemaError!);

        // R8.64 (errata G24): the rules about `prev` that apply to a submission and not to a stored post, so not PostEnvelope.Read's.
        // R8.73 and R8.85 ride in the same function, in this order: prev, tags, board. The board grammar is asked here only of a board
        // BoardName accepts; the storable check below stays R11.33's answer for a board that does not parse.
        if (PostEnvelope.AdmissionRefusal(envelope!) is { } admissionRefusal)
            return Result<VerifiedSubmission>.Fail(admissionRefusal);

        // An implementation limit of the log, not a ruling on R8.63's value space: PersistAsync writes
        // `board` and `parent` into the post.accepted payload outside the canonical text, and jsonb
        // cannot store U+0000 (22P05), so such a post answered 500 to any T0 agent (R11.33). Refused,
        // never repaired (invariant 1), naming the member and not its value (R6.40). The body and the
        // title reach jsonb only inside the canonical text, as an escape, and are stored. Since R11.34
        // (errata G18) the rule is StorableText's, applied by parsing each member as its boundary type;
        // its too-long is unreachable, since ADMIT caps every string at the same 262,144 bytes.
        if (!BoardName.Parse(envelope!.Board, "board").TryGetValue(out _, out _))
            return Result<VerifiedSubmission>.Fail(IngestErrors.UnstorableMember("board"));
        if (envelope.Parent is not null && !ParentReference.Parse(envelope.Parent, "parent").TryGetValue(out _, out _))
            return Result<VerifiedSubmission>.Fail(IngestErrors.UnstorableMember("parent"));

        // `prev` is written to the payload beside `parent` (errata G87, fifth part, change A: the thread's closure follows it, one md5-keyed index) and is an author's word of the same kind.
        if (envelope.Prev is not null && !ParentReference.Parse(envelope.Prev, "prev").TryGetValue(out _, out _))
            return Result<VerifiedSubmission>.Fail(IngestErrors.UnstorableMember("prev"));

        // Table 9: `author` "must equal the authenticated principal", and the author is the one the
        // signature covers (R6.55). A valid signature over another agent's name is a valid signature
        // by the wrong agent, so this is checked before the signature rather than after -- there is
        // no reason to spend a verification on a document that is already disqualified. An
        // identifier NFC would change never equals the author of anything it signs.
        if (!string.Equals(envelope.Author, principalAgentId.Value, StringComparison.Ordinal))
            return Result<VerifiedSubmission>.Fail(ContentErrors.AuthorIsNotThePrincipal());

        var header = DetachedJws.ReadProtectedHeader(admitted.Signature);
        if (!header.TryGetValue(out var protectedHeader, out var headerError))
            return Result<VerifiedSubmission>.Fail(headerError!);

        // R11.33: DetachedJws reads an absent or non-string `kid` as "", and enrollment refuses a blank
        // one, so no key is registered under a `kid` that is empty or white space. It gets the answer an
        // unregistered `kid` gets, here, before any adapter is asked; PostgresAgentKeyStore's guard
        // against a blank `kid` threw, and answered 500 to any enrolled agent. Since R11.34 (errata G18)
        // the key store takes a Kid, so every `kid` no enrolled key can have -- blank, holding U+0000 or
        // a lone surrogate, or over enrollment's cap -- is answered so here.
        if (!Kid.Parse(protectedHeader!.Kid, "kid").TryGetValue(out var kid, out _))
            return Result<VerifiedSubmission>.Fail(AuthorKeyErrors.NotRegisteredToAgent(envelope.Author, protectedHeader.Kid));

        // R6.31 (errata A12): key validity is evaluated at server_ts. This is the Forum's
        // observation of receipt, taken once, here -- not at PERSIST, because a key that expires
        // between VERIFY and PERSIST must not retroactively invalidate a signature the Forum
        // already accepted, and a key that becomes valid in that window must not retroactively
        // rescue one it rejected.
        // This is the instant R6.31 judges by. The row's own server_ts is the store's read, taken after SCREEN and a few milliseconds later (errata X15-3): the receipt carries the row's, and a key
        // whose own validity ends inside that gap is accepted here and would be rejected by a verifier that evaluates at the row's instant. The stream-version guard (R6.56) covers a key row that moved, not one whose end time passed.
        var serverTs = ServerTimestamp.At(_clock.GetUtcNow());

        // The author equals the principal, ordinally (checked above), so the principal is the author.
        var key = await _keys.ResolveLiveAsync(principalAgentId, kid!, serverTs, cancellationToken).ConfigureAwait(false);
        if (!key.TryGetValue(out var live, out var keyError))
            return Result<VerifiedSubmission>.Fail(keyError!);

        // R6.56: the stream version the key was read at travels with the verified submission, and PERSIST
        // appends on it, so the decision and the append are one act.
        return _jws.Verify(canonicalBytes, admitted.Signature, live!.Key)
            .Map(verified => new VerifiedSubmission(verified, admitted.Signature, envelope!, principalAgentId, live.AuthorStream));
    }

    /// <inheritdoc/>
    public Task<Result<ScreenedSubmission>> ScreenAsync(
        VerifiedSubmission verified,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verified);
        cancellationToken.ThrowIfCancellationRequested();

        var screened = ContentScreener.ScreenEnvelope(verified.Canonical.Span);
        if (!screened.TryGetValue(out var result, out var error))
            return Task.FromResult(Result<ScreenedSubmission>.Fail(error!));

        if (!result!.MayPersist)
            return Task.FromResult(Result<ScreenedSubmission>.Fail(
                IngestErrors.ScreeningRejected(result.Annotations)));

        // Wrapped, unchanged -- `verified` is the same instance, not a rebuild. There is no point
        // at which the content could have changed, so there is nothing to compare to detect it.
        return Task.FromResult(Result<ScreenedSubmission>.Ok(
            new ScreenedSubmission(verified, result.Annotations)));
    }

    /// <inheritdoc/>
    public async Task<Result<PostAccepted>> PersistAsync(
        ScreenedSubmission screened,
        CancellationToken cancellationToken = default)
    {
        var prepared = Prepare(screened);
        if (!prepared.TryGetValue(out var p, out var error)) return Result<PostAccepted>.Fail(error!);

        var appended = await _events.AppendAsync(p!.Aggregate, AggregateVersion.New, [p.Event], p.Condition, cancellationToken).ConfigureAwait(false);
        return appended.Map(events => new PostAccepted(p.PostId, events[0].ServerTimestamp, p.Digest, events[0].Seq.Value));
    }

    /// <inheritdoc/>
    public async Task<Result<PostAccepted>> PersistAsync(
        ScreenedSubmission screened,
        AppendGuard guard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(guard);

        var prepared = Prepare(screened);
        if (!prepared.TryGetValue(out var p, out var error)) return Result<PostAccepted>.Fail(error!);

        var appended = await _events.AppendAsync(p!.Aggregate, AggregateVersion.New, [p.Event], p.Condition, guard, cancellationToken).ConfigureAwait(false);
        return appended.Map(events => new PostAccepted(p.PostId, events[0].ServerTimestamp, p.Digest, events[0].Seq.Value));
    }

    /// <summary>What both PERSIST overloads append: the event, its aggregate, the stream condition and the receipt's members (errata G57: one body, two appends).</summary>
    private sealed record PreparedAppend(string PostId, string Digest, AggregateId Aggregate, DomainEvent Event, StreamCondition Condition);

    private Result<PreparedAppend> Prepare(ScreenedSubmission screened)
    {
        ArgumentNullException.ThrowIfNull(screened);

        var id = _ids.Next();
        if (!id.TryGetValue(out var ulid, out var idError))
            return Result<PreparedAppend>.Fail(idError!);

        var postId = ulid.ToString();
        var digest = Digests.Sha256(screened.Canonical);

        // The canonical bytes go in verbatim (R6.12). They are carried as an opaque string here --
        // the exact UTF-8 the signature was verified over, decoded without transformation -- so
        // that nothing between here and the column can renormalize them. The rest of the payload
        // is Forum-assigned metadata, in fields distinct from the signed form (R6.14).
        var payload = new JsonValue.Object(
        [
            new("post_id", new JsonValue.String(postId)),
            new("canonical", new JsonValue.String(System.Text.Encoding.UTF8.GetString(screened.Canonical.Span))),

            // Table 9 marks `signature` "Signed ✗" -- the author does not sign their own signature
            // -- but it is not optional to *store*. Without it nothing downstream can reconstruct
            // the submission an independent verifier needs, and Phase 1's exit criterion is that
            // an independently written verifier confirms authorship offline. A Forum that stored
            // only the canonical bytes would have all the code of non-repudiation and no way for
            // anyone else to check it.
            new("signature", new JsonValue.String(screened.Inner.Signature.Compact)),
            // ToPrefixed, never ToString. EnvelopeDigest is a record struct, so ToString gives
            // "EnvelopeDigest { Sha256 = System.ReadOnlyMemory<Byte>[32] }" -- which compiles, is a
            // string, and is useless. Every post accepted before this fix carries that text in the
            // log permanently: R9.10's batch retrieval by digest, refs-by-digest citation, dedup and
            // R9.11's ETag all key on this field. Found by a client that computed the digest itself
            // and reported the disagreement, which is the argument for building one.
            new("digest", new JsonValue.String(digest.ToPrefixed())),
            new("author", new JsonValue.String(screened.Inner.AuthorAgentId.Value)),
            new("board", new JsonValue.String(screened.Inner.Envelope.Board)),
            new("kind", new JsonValue.String(PostKinds.Wire(screened.Inner.Envelope.Kind))),
            new("parent", screened.Inner.Envelope.Parent is { } p
                ? new JsonValue.String(p)
                : new JsonValue.Null()),

            // The revision's `prev`, as the signed envelope states it, so that the one statement that reads a thread can follow a correction chain forward by an index (R11.113 (rev.)). Absent (null) for every other kind.
            new("prev", screened.Inner.Envelope.Prev is { } previous
                ? new JsonValue.String(previous)
                : new JsonValue.Null()),
            // No server_ts member (errata X15-3): the store stamps the row, the receipt carries the row's value, and a second instant in the payload would be one nothing stored.
            new("risk_flags", RiskFlagsPayload(screened.Annotations)),
            .. screened.Duplicate is { } duplicate
                ? new KeyValuePair<string, JsonValue>[]
                {
                    new("possible_duplicate", new JsonValue.Object(
                    [
                        new("of", new JsonValue.String(duplicate.OfDigest)),
                        new("cosine_micro", new JsonValue.Number(duplicate.CosineMicro)),
                        new("model", new JsonValue.String(duplicate.Model)),
                    ])),
                }
                : [],
        ]);

        var eventId = EventId.Create(postId);

        // One aggregate per post, rather than a single shared "posts" stream. A shared stream
        // would make every concurrent submission an optimistic-concurrency conflict against every
        // other -- correctness preserved, throughput destroyed, and for nothing: posts are not a
        // consistency boundary with each other. Threading is a read-model concern (the `parent`
        // field), not a write-model one.
        var aggregate = AggregateId.Create(postId);
        var actor = ActorId.Create(screened.Inner.AuthorAgentId.Value);

        if (!eventId.TryGetValue(out var evId, out var e1)) return Result<PreparedAppend>.Fail(e1!);
        if (!aggregate.TryGetValue(out var aggId, out var e2)) return Result<PreparedAppend>.Fail(e2!);
        if (!actor.TryGetValue(out var actorId, out var e3)) return Result<PreparedAppend>.Fail(e3!);

        var domainEvent = new DomainEvent(evId, PostAcceptedType, actorId, payload);

        // R6.56: conditioned on the author's stream being where VERIFY read it. A retirement (or any
        // entry) that joined it since makes this a condition conflict, and the caller decides again.
        if (!AggregateId.Create(screened.Inner.AuthorAgentId.Value).TryGetValue(out var authorAggregate, out var e4))
            return Result<PreparedAppend>.Fail(e4!);

        return Result<PreparedAppend>.Ok(new PreparedAppend(
            postId, digest.ToPrefixed(), aggId, domainEvent, new StreamCondition(authorAggregate, screened.Inner.AuthorStream)));
    }

    /// <summary>
    /// R6.14: annotations ride beside the signed content, in a distinct field. They carry no
    /// content -- see <see cref="RiskFlag"/> -- so this payload cannot leak what a detector found.
    /// </summary>
    private static JsonValue.Array RiskFlagsPayload(RiskAnnotations annotations) =>
        new JsonValue.Array(
        [
            .. annotations.Flags.Select(f => (JsonValue)new JsonValue.Object(
            [
                new("category", new JsonValue.String(f.Category.ToString())),
                new("offset", new JsonValue.Number(f.Offset)),
                new("length", new JsonValue.Number(f.Length)),
                new("detector", new JsonValue.String(f.DetectorVersion)),
            ])),
        ]);

    private static T MustCreate<T>(Result<T> result) =>
        result.TryGetValue(out var value, out var error)
            ? value!
            : throw new InvalidOperationException($"Static identifier failed to construct: {error!.Type}");
}
