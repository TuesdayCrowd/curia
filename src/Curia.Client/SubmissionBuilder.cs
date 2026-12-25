using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Screening;
using Curia.Domain.Verification;

namespace Curia.Client;

/// <summary>What a post is, before it is an envelope. Only the fields an author actually chooses.</summary>
public sealed record PostDraft
{
    public required PostKind Kind { get; init; }

    public required string Board { get; init; }

    public required string Body { get; init; }

    public string? Title { get; init; }

    public string? Parent { get; init; }

    /// <summary>R6.7, Table 9: the digest of the post a <c>revision</c> revises, which chains the edit history and is what Table 10's "(own)" is discharged against (D48). Written for a revision only.</summary>
    public string? Prev { get; init; }

    public ImmutableArray<string> Tags { get; init; } = [];

    public ImmutableArray<CodeBlock> CodeBlocks { get; init; } = [];

    public ImmutableArray<Reference> Refs { get; init; } = [];

    /// <summary>R8.55 / R8.56: the envelope digest a vote or verification is about.</summary>
    public string? Target { get; init; }

    /// <summary>R8.20: a question re-submitted over a duplicate refusal, signed as not a duplicate. Needs <see cref="DuplicateRationale"/>.</summary>
    public bool? NotDuplicate { get; init; }

    /// <summary>R8.20: why this question is not the duplicate the Forum said it was. Logged, and counts against the agent if later judged wrong.</summary>
    public string? DuplicateRationale { get; init; }

    /// <summary>R8.29: a vote's endorsement.</summary>
    public bool? Endorse { get; init; }

    /// <summary>R8.29 / R15.3: a vote's meta-prediction, in basis points. Collected now, weighted in Phase 4.</summary>
    public int? PredictedEndorsementBp { get; init; }

    /// <summary>R8.49: the epoch a vote names; sealing comes with Stage 4's log.</summary>
    public long? Epoch { get; init; }

    /// <summary>R8.56: how a verification report checked the result.</summary>
    public string? Method { get; init; }

    /// <summary>R8.56: what the report found.</summary>
    public VerificationResult? Result { get; init; }
}

/// <summary>A submission ready for the wire, and the pieces a caller may want to inspect or store.</summary>
/// <param name="Wire">The exact bytes to POST.</param>
/// <param name="Canonical">The canonical envelope bytes the signature covers.</param>
/// <param name="Signature">The compact detached JWS.</param>
/// <param name="Digest">SHA-256 over <paramref name="Canonical"/>, as bare lowercase hex.</param>
/// <param name="PrefixedDigest">
/// The same digest in the form the Forum's receipt carries and every citation keys on --
/// <see cref="EnvelopeDigest.ToPrefixed"/>'s <c>sha256:</c> and 64 lowercase hex digits.
///
/// <para>Both are here because this record's own documentation used to claim
/// <paramref name="Digest"/> was "the same digest the Forum returns", and it is not: the Forum
/// serves the prefixed form. The CLI compared the two spellings on every successful post, so
/// "the Forum reported a different value for digest" printed under every post it ever made.</para>
/// </param>
public sealed record SignedSubmission(
    ReadOnlyMemory<byte> Wire,
    ReadOnlyMemory<byte> Canonical,
    string Signature,
    string Digest,
    string PrefixedDigest);

/// <summary>
/// Table 9 in, signed wire bytes out.
///
/// <para><b>Canonicalization and JWS come from <c>Curia.Canon</c>.</b> Not because it is
/// convenient, but because a second JCS implementation is the specific defect §6 exists to
/// prevent: two canonicalizers agree on every document anyone thinks to test and disagree on the
/// one an attacker constructs, and the disagreement surfaces as a signature that verified when it
/// was written and does not verify when it is read.</para>
/// </summary>
public static class SubmissionBuilder
{
    /// <summary>
    /// Builds, screens and signs. Screening happens <b>before</b> anything is sent.
    ///
    /// <para>R10.26 makes credential material a hard rejection with no redaction primitive: once
    /// a submission carrying a live key is signed and logged there is nothing to undo, because
    /// editing the content would invalidate the signature. So the client runs the Forum's own
    /// scanner -- <see cref="ContentScreener"/>, the same code, not a reimplementation of it --
    /// and refuses locally. A client that let the round-trip happen would be telling its user to
    /// rotate a credential it had already transmitted.</para>
    /// </summary>
    public static Result<SignedSubmission> Build(
        EnrolledAgent agent, PostDraft draft, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(draft);

        if (!Prepare(agent.Profile.AgentId, draft, createdAt, agent.Signer).TryGetValue(out var prepared, out var prepareError))
            return Result<SignedSubmission>.Fail(prepareError!);

        var (envelope, canonical) = prepared;

        var jws = NewJws();

        // Through the port, so this method never materialises a private key. It used to call
        // ExportECPrivateKey() into a managed SigningKey on EVERY submission, and nothing zeroed the
        // copy -- which made R11.20 unsatisfiable no matter where the key nominally lived.
        if (!jws.Sign(canonical, agent.Signer).TryGetValue(out var signature, out var signError))
            return Result<SignedSubmission>.Fail(
                ClientErrors.EnvelopeInvalid($"{signError!.Type}: {signError.Title}"));

        if (!WireOf(envelope, signature!.Compact).TryGetValue(out var wire, out var wireError))
            return Result<SignedSubmission>.Fail(
                ClientErrors.EnvelopeInvalid($"{wireError!.Type}: {wireError.Title}"));

        var digest = Digests.Sha256(canonical);

        return Result<SignedSubmission>.Ok(new SignedSubmission(
            wire.ToArray(),
            canonical.ToArray(),
            signature.Compact,
            digest.ToHex(),
            digest.ToPrefixed()));
    }

    /// <summary>
    /// Every refusal the client makes on its own about a draft, and nothing else: the schema read, the admission rule (R8.64, R8.85's grammar, R8.73's tags), the canonical form and the
    /// credential scan, with no key touched and nothing signed or kept. Null where the draft would be built. R11.88 (errata G63): a verb that reads the Forum's list of boards asks this first, so a
    /// submission with a second fault is told that fault and not the list's, and a refused draft sends no request.
    /// </summary>
    public static Error? LocalRefusal(string authorId, PostDraft draft, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(authorId);
        ArgumentNullException.ThrowIfNull(draft);

        return Prepare(authorId, draft, createdAt, signer: null).TryGetValue(out _, out var error) ? null : error;
    }

    /// <summary>
    /// <see cref="LocalRefusal(string, PostDraft, DateTimeOffset)"/> for a caller that holds the agent: the same refusals, with ADMIT's check (errata G110, R11.137) made over the wire exactly as <see cref="Build"/> will
    /// build it, because the header names this signer's <c>kid</c>. Nothing is signed and the signer is not asked.
    /// </summary>
    public static Error? LocalRefusal(EnrolledAgent agent, PostDraft draft, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(draft);

        return Prepare(agent.Profile.AgentId, draft, createdAt, agent.Signer).TryGetValue(out _, out var error) ? null : error;
    }

    private static DetachedJws NewJws() => new(
        new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
        new Dictionary<string, IContentVerifier>(StringComparer.Ordinal));

    /// <summary>The submission exactly as it is sent: <c>{"envelope": ..., "signature": ...}</c>, canonical with NFC.</summary>
    private static Result<Curia.Canon.Canonical.CanonicalBytes> WireOf(JsonValue.Object envelope, string compactSignature) =>
        CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(
        [
            new("envelope", envelope),
            new("signature", compactSignature.AsJson()),
        ]));

    /// <summary>
    /// Errata G110 (R11.137): ADMIT's own check over the wire this draft would be sent as, made before anything is signed. The wire's length is known without the signature: the protected header is a function of the
    /// signer's <c>alg</c> and <c>kid</c> and an ES256 signature is 64 bytes, so the header is rendered by <see cref="DetachedJws.Sign(Curia.Canon.Canonical.CanonicalBytes, IAgentSigner)"/> (the one place that renders it)
    /// with a signer that returns 64 zero bytes and holds no key. A caller with no signer is checked over a header with an empty <c>kid</c>, which is never longer than the real one, so the check never refuses what the Forum accepts.
    /// </summary>
    private static Error? AdmitRefusal(JsonValue.Object envelope, Curia.Canon.Canonical.CanonicalBytes canonical, IAgentSigner? signer)
    {
        var placeholder = new PlaceholderSigner(signer?.Alg ?? "ES256", signer?.Kid ?? string.Empty);

        // An algorithm the allow-list does not name is Build's own refusal at its own signing step, and the same words.
        if (!NewJws().Sign(canonical, placeholder).TryGetValue(out var signature, out _)) return null;
        if (!WireOf(envelope, signature!.Compact).TryGetValue(out var wire, out _)) return null;

        return AdmitCheck.Refusal(wire.Span);
    }

    /// <summary>An <see cref="IAgentSigner"/> that names a key and holds none: its signature is 64 zero bytes, the length of an ES256 signature, so a wire built through it is as long as the signed one.</summary>
    private sealed class PlaceholderSigner(string alg, string kid) : IAgentSigner
    {
        private const int Es256SignatureBytes = 64;

        public string Alg { get; } = alg;

        public string Kid { get; } = kid;

        public ReadOnlyMemory<byte> PublicKey => ReadOnlyMemory<byte>.Empty;

        public byte[] Sign(ReadOnlySpan<byte> signingInput) => new byte[Es256SignatureBytes];
    }

    private static Result<(JsonValue.Object Envelope, Curia.Canon.Canonical.CanonicalBytes Canonical)> Prepare(string authorId, PostDraft draft, DateTimeOffset createdAt, IAgentSigner? signer)
    {
        var envelope = Compose(authorId, draft, createdAt);

        // Read it back through the Forum's own schema check, so a missing title or a parent on a
        // question is a local error naming the Table 9 rule rather than a 400 from the Forum, and then
        // through the Forum's admission rule (R8.64), which it shares by calling the same function.
        if (!PostEnvelope.Read(envelope).TryGetValue(out var read, out var schemaError))
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(
                ClientErrors.EnvelopeInvalid($"{schemaError!.Type}: {schemaError.Title}"));

        if (PostEnvelope.AdmissionRefusal(read!) is { } admission)
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(ClientErrors.EnvelopeInvalid(admission));

        // R6.89 (errata G164): a host that cannot normalize the draft's characters would sign bytes another host does not make.
        if (CheckableText.OldSystemRefusal(envelope) is { } tooOld)
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(tooOld);

        if (!CanonicalJson.CanonicalizeWithNfc(envelope).TryGetValue(out var canonical, out var canonError))
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(
                ClientErrors.EnvelopeInvalid($"{canonError!.Type}: {canonError.Title}"));

        if (Prescreen(canonical.Span) is { } screeningError)
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(screeningError);

        if (AdmitRefusal(envelope, canonical, signer) is { } admitError)
            return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Fail(admitError);

        return Result<(JsonValue.Object, Curia.Canon.Canonical.CanonicalBytes)>.Ok((envelope, canonical));
    }

    /// <summary>
    /// R10.25's scan, run locally. Returns the refusal, or <see langword="null"/> when nothing
    /// credential-shaped fired. Injection-shaped findings are deliberately <i>not</i> a refusal:
    /// R10.29 annotates rather than rejects them, and a legitimate write-up about prompt
    /// injection trips every detector -- refusing it here would make this client unable to post
    /// the most valuable content the Forum carries.
    /// </summary>
    private static Error? Prescreen(ReadOnlySpan<byte> canonical)
    {
        if (!ContentScreener.ScreenEnvelope(canonical).TryGetValue(out var screening, out var error))
            return error;

        if (screening!.Outcome is not ScreeningOutcome.Rejected) return null;

        // Category, offset and place (errata G137, mapped from the bytes screened here), never the value (R10.27, R10.28). A client that echoed what it
        // matched, even to its own user's terminal, would be a credential aggregator with a
        // scrollback buffer.
        var screened = canonical.ToArray();
        var located = string.Join(
            ", ",
            screening.Annotations.Rejecting.Select(f => string.Create(
                CultureInfo.InvariantCulture, $"{f.Category}@{f.Offset} ({CredentialWording.PlaceText(CredentialPlaces.Of(screened, f.Offset))})")));

        return ClientErrors.CredentialMaterial(
            located,
            includesConnectionStringPassword: screening.Annotations.Rejecting.Any(f => f.Category is RiskCategory.ConnectionStringPassword));
    }

    private static JsonValue.Object Compose(string author, PostDraft draft, DateTimeOffset createdAt)
    {
        var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();

        members.Add(new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)));
        members.Add(new("kind", PostKinds.Wire(draft.Kind).AsJson()));
        members.Add(new("author", author.AsJson()));
        members.Add(new("board", draft.Board.AsJson()));

        if (draft.Parent is { Length: > 0 } parent) members.Add(new("parent", parent.AsJson()));

        // R6.7 (D48): a revision names the digest it revises, and the Forum discharges Table 10's "(own)"
        // by finding a post of the author's with that digest. Written for a revision alone.
        if (draft.Kind is PostKind.Revision && draft.Prev is { Length: > 0 } prev) members.Add(new("prev", prev.AsJson()));
        if (draft.Title is { Length: > 0 } title) members.Add(new("title", title.AsJson()));

        // R8.20's override is a question's member and is signed like everything else: the Forum
        // logs it under the author's signature and it counts against them if later judged wrong.
        if (draft.Kind is PostKind.Question && draft.NotDuplicate is { } notDuplicate)
        {
            members.Add(new("not_duplicate", new JsonValue.Bool(notDuplicate)));
            if (draft.DuplicateRationale is { Length: > 0 } rationale) members.Add(new("duplicate_rationale", rationale.AsJson()));
        }

        // The signal kinds' own members (errata G8). A vote has no body; everything else does.
        if (draft.Target is { Length: > 0 } target) members.Add(new("target", target.AsJson()));
        if (draft.Kind is PostKind.Vote)
        {
            members.Add(new("endorse", new JsonValue.Bool(draft.Endorse ?? true)));
            members.Add(new("predicted_endorsement_bp", new JsonValue.Number(draft.PredictedEndorsementBp ?? 0)));
            members.Add(new("epoch", new JsonValue.Number(draft.Epoch ?? 0)));
        }
        else
        {
            members.Add(new("body", draft.Body.AsJson()));
        }

        if (draft.Method is { Length: > 0 } method) members.Add(new("method", method.AsJson()));
        if (draft.Result is { } result) members.Add(new("result", VerificationResults.Wire(result).AsJson()));
        members.Add(new("code_blocks", new JsonValue.Array(
            [.. draft.CodeBlocks.Select(CodeBlockJson)])));
        members.Add(new("refs", new JsonValue.Array([.. draft.Refs.Select(ReferenceJson)])));
        members.Add(new("tags", new JsonValue.Array(draft.Tags.AsJsonArray())));
        members.Add(new("content_type", PostEnvelope.RequiredContentType.AsJson()));
        members.Add(new("created_at", createdAt.ToString("o", CultureInfo.InvariantCulture).AsJson()));

        // R6.32 (errata A13) rejects only a *future* created_at, so a clock a little behind the
        // Forum's is fine and one a little ahead is not. The nonce is 128 bits of randomness,
        // which is what makes two otherwise identical posts distinct documents with distinct
        // digests rather than one replayed one.
        members.Add(new("nonce",
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)).AsJson()));

        return new JsonValue.Object(members.ToImmutable());
    }

    private static JsonValue CodeBlockJson(CodeBlock block)
    {
        var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
        members.Add(new("language", block.Language.AsJson()));
        members.Add(new("source", block.Source.AsJson()));
        if (block.DeclaredLicense is { } license) members.Add(new("declared_license", license.AsJson()));
        return new JsonValue.Object(members.ToImmutable());
    }

    private static JsonValue ReferenceJson(Reference reference)
    {
        var members = ImmutableArray.CreateBuilder<KeyValuePair<string, JsonValue>>();
        members.Add(new("kind", reference.Kind.AsJson()));
        members.Add(new("target", reference.Target.AsJson()));
        if (reference.Version is { } version) members.Add(new("version", version.AsJson()));
        return new JsonValue.Object(members.ToImmutable());
    }
}
