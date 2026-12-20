using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>What this client established about a served post's authorship, and how.</summary>
/// <param name="Verified">Whether the detached JWS verifies over bytes this client recanonicalized itself.</param>
/// <param name="Kid">The key identifier the signature's protected header names.</param>
/// <param name="Detail">The failing predicate when <paramref name="Verified"/> is false; a note otherwise.</param>
/// <param name="Digest">
/// SHA-256 over the bytes this client recanonicalized, hex. Computed here rather than taken from
/// the response, for the same reason the signature is: a digest supplied alongside the content it
/// digests establishes nothing.
/// </param>
/// <param name="PrefixedDigest">
/// The same digest in the form the wire uses -- <see cref="EnvelopeDigest.ToPrefixed"/>'s
/// <c>sha256:</c> and 64 lowercase hex digits.
///
/// <para>Both forms are here because both are real and they are not interchangeable. The bare hex
/// is what this client's own output prints; the prefixed form is what <c>refs</c>, <c>prev</c>, a
/// vote's <c>target</c>, R9.10's batch and the <c>digest</c> member all key on. Comparing the two
/// spellings against each other is a comparison that can never come out equal, and doing exactly
/// that is the defect this member was added to close.</para>
/// </param>
/// <param name="CouldNotCheck">
/// Whether the check did not run — because the material it needs could not be reached, or because
/// the served document does not carry what R6.31 evaluates against — rather than running and
/// failing. R6.52 forbids collapsing the two: "the key set was unreachable" and "this signature is
/// forged" are a network fault and an attack, and a client that reports them alike reports an
/// attack whenever a host is down.
///
/// <para>Two things set it. <see cref="SignatureCheck.Unreachable"/>, for a key set that would not
/// fetch — a state that arises where the <i>fetch</i> is, which is why it was missed for as long as
/// it was. And <see cref="SignatureCheck.Verify"/> itself, for a key that declares a validity
/// window against a post whose <c>server_ts</c> will not parse: R6.31 evaluates validity <i>at</i>
/// that instant, so without one there is nothing to evaluate it at.</para>
/// </param>
/// <param name="KeyStatus">
/// What the Forum's key set says the log holds of the signing key now (<c>curia_status</c>), as the Forum's word and
/// not this client's; null when the key set names none or no key matched. R6.54 (add.)'s read-path marker.
/// </param>
/// <param name="KeyRetiredAt">The log index at which the key set says the signing key was retired, when it says one.</param>
/// <param name="KeyCompromisedAt">The log index of the declaration the key set says names the signing key (R6.57), when it says one.</param>
/// <param name="KeyDisputedFrom">The declaration's <c>from_index</c> as the key set states it (R6.57), when it says one.</param>
/// <param name="DisputedNote">
/// The client's own sentence, set only when the key set's declaration index and <c>from_index</c> put this post's log
/// index in the disputed window (R6.57). The Forum's word, labelled so; <see cref="ReadOutcome"/> reports it, and
/// <see cref="Outcome"/> does not, so <c>curia verify</c> derives disputed from the log alone.
/// </param>
/// <param name="KeyAbsent">
/// Whether the key set this client held names no key with the signature's <c>kid</c> (R6.81): the cause of a could-not-be-checked
/// outcome, set at the one branch of <see cref="SignatureCheck.Verify"/> that finds no key by <c>kid</c> and nowhere else, so that
/// a key the set names and cannot use, or whose window excludes the post, stays failed.
/// </param>
/// <param name="AuthorMismatch">
/// Whether the signed envelope's <c>author</c>, read from the bytes this client re-canonicalized, differs from the author the Forum served the post as
/// (R6.81): a failure that needs no key and no log, set before any key is looked up.
/// </param>
/// <param name="KeysUnreachable">Errata G143 (R11.164): the author's key set could not be fetched; set by <see cref="SignatureCheck.Unreachable"/> and nowhere else.</param>
/// <param name="WindowNotEvaluable">Errata G143 (R11.164): the key declares a validity window and the post's <c>server_ts</c> will not parse; set at the one branch of <see cref="SignatureCheck.Verify"/> that finds it and nowhere else.</param>
/// <param name="SignedAuthor">
/// Errata G144 (R11.165): the <c>author</c> the signed envelope names, as the comparison read it from the bytes this client re-canonicalized; set at the one return of <see cref="SignatureCheck.Verify"/> that finds an
/// author mismatch and nowhere else (null where the envelope names none), so a reader quoting it quotes the value the comparison used.
/// </param>
/// <param name="ReadFailedNote">
/// The client's own sentence, set only when the key set's declaration index is at or before this post's log index
/// (R6.57: a compromised key is honoured for nothing at or after the declaration). The Forum's word on the read path,
/// reported by <see cref="ReadOutcome"/> as failed; <see cref="Outcome"/> stays as the signature established it.
/// </param>
public sealed record SignatureVerdict(
    bool Verified,
    string? Kid,
    string Detail,
    string? Digest = null,
    string? PrefixedDigest = null,
    bool CouldNotCheck = false,
    string? KeyStatus = null,
    long? KeyRetiredAt = null,
    long? KeyCompromisedAt = null,
    long? KeyDisputedFrom = null,
    string? DisputedNote = null,
    string? ReadFailedNote = null,
    bool KeyAbsent = false,
    bool AuthorMismatch = false,
    bool KeysUnreachable = false,
    bool WindowNotEvaluable = false,
    string? SignedAuthor = null)
{
    /// <summary>R6.52's three outcomes for this check.</summary>
    public CheckOutcome Outcome =>
        Verified ? CheckOutcome.Verified
        : CouldNotCheck ? CheckOutcome.CouldNotCheck
        : CheckOutcome.Failed;

    /// <summary>
    /// The outcome a reference reader reports for a passage (R6.57): <see cref="Outcome"/>, except that a signature that
    /// holds under a key the Forum's key set says was declared compromised reads as failed from the declaration on and
    /// disputed within the window. The Forum's word, which is why <see cref="Outcome"/> is not it: <c>PostVerifier</c> and
    /// <c>curia verify</c> derive disputed and failed from the log.
    /// </summary>
    public CheckOutcome ReadOutcome =>
        Outcome is not CheckOutcome.Verified ? Outcome
        : ReadFailedNote is not null ? CheckOutcome.Failed
        : DisputedNote is not null ? CheckOutcome.Disputed
        : CheckOutcome.Verified;

    /// <summary><see cref="Describe"/> for a reader of the read path: it says disputed, or not verified, when <see cref="ReadOutcome"/> does.</summary>
    public string DescribeRead =>
        ReadOutcome is CheckOutcome.Disputed
            ? Said($"DISPUTED: the signature verifies locally against kid={ServedValue.Name(Kid, whole: false)} ({new OwnText(Detail)}), but {new OwnText(DisputedNote!)}")
        : ReadFailedNote is not null && Outcome is CheckOutcome.Verified
            ? Said($"NOT VERIFIED: {new OwnText(ReadFailedNote)}")
        : Describe;

    /// <summary>
    /// The verdict as a line of a frame. The <c>kid</c> is the signature's header's, which an agent
    /// chose, so it is a display literal (R10.63, errata G17); the detail is this client's own
    /// sentence, and any value inside it was quoted where the sentence was written.
    /// </summary>
    public string Describe => Outcome switch
    {
        CheckOutcome.Verified => Said($"verified locally against kid={Kid} ({new OwnText(Detail)})"),
        CheckOutcome.CouldNotCheck => Said($"COULD NOT BE CHECKED: {new OwnText(Detail)}"),
        CheckOutcome.Disputed => Said($"DISPUTED: {new OwnText(Detail)}"),
        CheckOutcome.Failed => Said($"NOT VERIFIED: {new OwnText(Detail)}"),
        _ => Said($"NOT VERIFIED: {new OwnText(Detail)}"),
    };

    private static string Said(FrameText text) => text.ToString();
}

/// <summary>
/// Reader Contract clause 8, implemented rather than acknowledged: "A consuming agent SHOULD
/// verify signatures."
///
/// <para><b>Recanonicalizes rather than trusting the served bytes.</b> The Forum's response
/// carries <c>canonical</c> -- the bytes it says the signature was verified over. This checks the
/// signature against bytes it derived itself, by parsing that document and running JCS+NFC over
/// the parsed form, and separately reports whether the served bytes were already canonical. Two
/// distinct claims: "this document is authentic" and "the Forum served it in canonical form". A
/// verifier that signed off on the supplied bytes could only ever confirm that the Forum agrees
/// with itself.</para>
///
/// <para><b>Key validity is evaluated at the post's <c>server_ts</c>, not now</b> (R6.31, errata
/// A12). A key retired last week is still the right key for a post received last month, which is
/// why the Forum's JWKS includes expired and revoked keys with their windows. A client that
/// checked validity against the wall clock would report most of the archive as unverifiable.</para>
/// </summary>
public static class SignatureCheck
{
    /// <summary>
    /// The verdict for a post whose author's key set could not be fetched: R6.52's third outcome,
    /// at the one place a fetch happens.
    ///
    /// <para>Before this existed, both callers passed an empty key array instead, and
    /// <see cref="SelectKey"/> reported <c>curia/client/no-key-for-post</c> -- "The author's JWKS
    /// carries no key matching the post's kid" -- for an unreachable host. The reader was told the
    /// author had no such key, which is a statement about the author, on the evidence of a network
    /// fault.</para>
    /// </summary>
    public static SignatureVerdict Unreachable(ProvenancePost post, Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(refusal);

        // Canonicalized anyway: the digest is a fact about the served document and does not depend
        // on any key, so it stays reportable when the keys do not arrive.
        var unkeyed = Verify(post, []);

        // A signed envelope that names another author than the attribution is failed whatever the key set would have said (R6.81): it needs no key.
        if (unkeyed.AuthorMismatch) return unkeyed;

        // The refusal's type is the Forum's, so it is quoted; its summary quoted the Forum's words
        // where it was composed (R10.63, errata G17).
        return new SignatureVerdict(
            false,
            unkeyed.Kid,
            new FrameBuilder()
                .Append($"the author's key set could not be fetched ({refusal.Error.Type}): {new OwnText(refusal.Summary)}. ")
                .Append($"This is a fault reaching the keys, not a statement about the signature.")
                .ToString(),
            unkeyed.Digest,
            unkeyed.PrefixedDigest,
            CouldNotCheck: true,
            KeysUnreachable: true);
    }

    /// <summary>R10.133's detail suffix (the errata's words), appended to the detail of a key the key set does not name: a retry will not help.</summary>
    internal const string NoKeySuffix = MissingKeyWords.DetailSuffix;

    /// <summary>The <c>author</c> the canonical bytes name, parsed again under ADMIT's limits; null where there is no string member or the bytes do not parse.</summary>
    private static string? AuthorOf(byte[] canonical) =>
        JsonReader.Parse(canonical, AdmitLimits.Default).TryGetValue(out var tree, out _)
        && tree is JsonValue.Object envelope
            ? ClientJson.String(envelope, "author")
            : null;

    /// <summary>
    /// What this client established about a served post's signature. <paramref name="jwks"/> is the key set the Forum serves for
    /// <c>post.Provenance.Author</c> and for no other value (R11.161): the signed envelope's author is compared with that attribution here, once.
    /// </summary>
    public static SignatureVerdict Verify(ProvenancePost post, ImmutableArray<ForumJwk> jwks)
    {
        ArgumentNullException.ThrowIfNull(post);

        var signature = new JwsSignature(post.Signature);

        if (!DetachedJws.ReadProtectedHeader(signature).TryGetValue(out var header, out var headerError))
            return new SignatureVerdict(false, null, Describe(headerError!));

        var served = Encoding.UTF8.GetBytes(post.Canonical);

        if (!JsonReader.Parse(served, AdmitLimits.Default).TryGetValue(out var tree, out var admitError))
            return new SignatureVerdict(false, header!.Kid, DescribeNoDetail(admitError!));

        if (!CanonicalJson.CanonicalizeWithNfc(tree!).TryGetValue(out var canonical, out var canonError))
            return new SignatureVerdict(false, header!.Kid, DescribeNoDetail(canonError!));

        var byteIdentical = canonical.Span.SequenceEqual(served);
        var envelopeDigest = Digests.Sha256(canonical);
        var digest = envelopeDigest.ToHex();
        var prefixed = envelopeDigest.ToPrefixed();

        // R6.81: the envelope's author, read from the bytes this client re-canonicalized (never from a served member), is the author the key set below was
        // fetched for. A post that answers for another author fails before any key is looked up, so a missing key can never soften it and a found key can
        // never verify it. The contract of this method: <paramref name="jwks"/> is the key set the Forum serves for post.Provenance.Author.
        var signedAuthor = AuthorOf(canonical.Span.ToArray());
        if (signedAuthor is null || !string.Equals(signedAuthor, post.Provenance.Author, StringComparison.Ordinal))
            return new SignatureVerdict(
                false,
                header!.Kid,
                Describe(ClientErrors.AuthorMismatch(
                    $"signed_author={ServedValue.Bounded(signedAuthor ?? "(none)")}, served_author={ServedValue.Bounded(post.Provenance.Author)}")),
                digest,
                prefixed,
                AuthorMismatch: true,
                SignedAuthor: signedAuthor);

        // What the Forum's key set says of this key now (R6.54 (add.)): its word, kept as such.
        var keySays = jwks.FirstOrDefault(k => string.Equals(k.Kid, header!.Kid, StringComparison.Ordinal));

        var key = SelectKey(jwks, header!.Kid, post.ServerTs);
        if (!key.TryGetValue(out var material, out var keyError))
        {
            // A window this client could not evaluate is R6.52's third outcome, not a refutation:
            // the signature may be perfectly good and this client cannot say so.
            // R6.81: only the branch of SelectKey that found no key with the kid is an absence; the same error type is also used for a key the set names and
            // cannot use, which stays failed, so the cause is read from the branch (a missing kid) and never from the error's type string.
            var absent = !jwks.Any(k => string.Equals(k.Kid, header.Kid, StringComparison.Ordinal));
            var windowNotEvaluable = !absent && keyError!.Type == "curia/client/validity-not-evaluable";
            return new SignatureVerdict(
                false,
                header.Kid,
                absent ? Describe(keyError!) + " " + NoKeySuffix : Describe(keyError!),
                digest,
                prefixed,
                CouldNotCheck: absent || windowNotEvaluable,
                KeyStatus: keySays?.Status,
                KeyRetiredAt: keySays?.RetiredLogIndex, KeyCompromisedAt: keySays?.CompromisedLogIndex, KeyDisputedFrom: keySays?.DisputedFrom,
                KeyAbsent: absent,
                WindowNotEvaluable: windowNotEvaluable);
        }

        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal),
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
            {
                ["ES256"] = new Es256Adapter(),
                ["EdDSA"] = new Ed25519Adapter(),
            });

        if (!jws.Verify(canonical, signature, material!).TryGetValue(out _, out var verifyError))
            return new SignatureVerdict(
                false, header.Kid, Describe(verifyError!), digest, prefixed,
                KeyStatus: keySays?.Status, KeyRetiredAt: keySays?.RetiredLogIndex, KeyCompromisedAt: keySays?.CompromisedLogIndex, KeyDisputedFrom: keySays?.DisputedFrom);

        // R6.54 (add.): a signature that holds, under a key the Forum's key set says was retired at or before this
        // post's own leaf, is not a signature the key could have made as the author's. The Forum's word, said as such;
        // the lifecycle fold (PostVerifier) is what proves it from the log.
        if (string.Equals(keySays?.Status, "retired", StringComparison.Ordinal)
            && keySays!.RetiredLogIndex is { } retiredAt
            && post.LogIndex is { } postIndex
            && postIndex >= retiredAt)
            return new SignatureVerdict(
                false,
                header.Kid,
                $"signed under a key the Forum's key set says was retired at log index {retiredAt.ToString(CultureInfo.InvariantCulture)}, before this post at {postIndex.ToString(CultureInfo.InvariantCulture)}",
                digest,
                prefixed,
                KeyStatus: keySays.Status,
                KeyRetiredAt: retiredAt);

        // R6.57, on the read path and as the Forum's word (the key set), never as a verdict of this check: a compromised
        // key is honoured for nothing at or after the declaration (failed on read), and content from from_index up to it is
        // disputed. Below from_index it stands. A Forum that omits the post's log index or either member is not caught
        // here; curia verify, which folds the log, is what catches it.
        string? disputedNote = null, readFailedNote = null;
        if (string.Equals(keySays?.Status, "compromised", StringComparison.Ordinal)
            && keySays!.CompromisedLogIndex is { } declaredAt
            && keySays.DisputedFrom is { } disputedFrom
            && post.LogIndex is { } at)
        {
            var (d, f, p) = (declaredAt.ToString(CultureInfo.InvariantCulture), disputedFrom.ToString(CultureInfo.InvariantCulture), at.ToString(CultureInfo.InvariantCulture));
            if (at >= declaredAt)
                readFailedNote = $"signed under a key the Forum's key set says was declared compromised at log index {d}, at or before this post at {p}";
            else if (at >= disputedFrom)
                disputedNote = $"the Forum's key set says its key was declared compromised at log index {d} and content from log index {f} up to it is disputed; this post is at log index {p}; curia verify establishes this from the log";
        }

        return new SignatureVerdict(
            true,
            header.Kid,
            byteIdentical
                ? "recanonicalized bytes are byte-identical to the served canonical form"
                : "WARNING: the served canonical form is not canonical; the signature verifies over "
                  + "the recanonicalized bytes, which is not what the Forum sent",
            digest,
            prefixed,
            KeyStatus: keySays?.Status,
            KeyRetiredAt: keySays?.RetiredLogIndex, KeyCompromisedAt: keySays?.CompromisedLogIndex, KeyDisputedFrom: keySays?.DisputedFrom,
            DisputedNote: disputedNote, ReadFailedNote: readFailedNote);
    }

    /// <summary>
    /// A failure as one line: slug, prose, and the detail. The detail is the half that names
    /// <i>which</i> key and <i>which</i> instant, so dropping it turns "kid=alice-2 was no longer
    /// valid at server_ts 2026-07-01" into "the signature does not verify" -- true, and useless.
    /// It can also carry what the material under check said -- a <c>kid</c>, a member name, a
    /// header's <c>typ</c> -- so it is written by <see cref="Check.Quote"/>, and cannot end the line.
    /// </summary>
    private static string Describe(Error error) =>
        error.Detail is { Length: > 0 } detail
            ? $"{error.Type}: {error.Title} ({Check.Quote(Backstop(detail))})"
            : $"{error.Type}: {error.Title}";

    /// <summary>
    /// Errata G143 (gate B ruling 4): an error whose detail is composed from the served body's own text (the parser's complaint quotes the first bytes of the served form, a duplicate member name is a member of it)
    /// prints its type and title and no detail: no byte of a withheld body is quoted.
    /// </summary>
    private static string DescribeNoDetail(Error error) => $"{error.Type}: {error.Title}";

    /// <summary>Errata G143: the whole of a detail, at most <see cref="ServedValue.DetailCap"/> code units, for what <c>Canon</c> and <c>Jws</c> compose from the served bytes (a member name, a header's <c>alg</c> and <c>typ</c>).</summary>
    private static string Backstop(string detail)
    {
        if (detail.Length <= ServedValue.DetailCap) return detail;
        var keep = ServedValue.DetailCap;
        if (char.IsHighSurrogate(detail[keep - 1])) keep--;
        return detail[..keep] + string.Create(CultureInfo.InvariantCulture, $" (characters not shown: {detail.Length - keep})");
    }

    /// <summary>
    /// The key whose <c>kid</c> the signature names, if it was valid at the post's
    /// <c>server_ts</c>.
    /// </summary>
    private static Result<PublicKeyMaterial> SelectKey(
        ImmutableArray<ForumJwk> jwks, string kid, string serverTs)
    {
        var match = jwks.FirstOrDefault(k => string.Equals(k.Kid, kid, StringComparison.Ordinal));
        if (match is null)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.NoKeyForPost($"kid={ServedValue.Bounded(kid)}"));

        if (DateTimeOffset.TryParse(
                serverTs, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
        {
            return ValidityFailure(match, at) is { } failure
                ? Result<PublicKeyMaterial>.Fail(ClientErrors.SignatureUnverified(failure))
                : Material(match);
        }

        // The timestamp did not parse. Whether that matters depends entirely on whether there is a
        // window to evaluate: a key with neither bound has nothing R6.31 could check, so the
        // unusable instant is irrelevant and the signature check proceeds. A key that DOES declare
        // one cannot be evaluated at all, and this used to fall through to Material(match) --
        // accepting a key retired in 2021 because the Forum served a server_ts that would not
        // parse. The Forum chooses server_ts, so that was a check the Forum could switch off.
        return HasValidityWindow(match)
            ? Result<PublicKeyMaterial>.Fail(ClientErrors.ValidityNotEvaluable(
                $"kid={ServedValue.Bounded(match.Kid)} is valid from {ServedValue.Bounded(match.NotBefore ?? "(unbounded)")} to "
                + $"{ServedValue.Bounded(match.NotAfter ?? "(unbounded)")}, and the post's server_ts is "
                + (string.IsNullOrEmpty(serverTs) ? "absent" : $"'{ServedValue.Bounded(serverTs)}', which is not a timestamp")))
            : Material(match);
    }

    /// <summary>Whether this key declares any bound at all — the only case where an unusable <c>server_ts</c> matters.</summary>
    private static bool HasValidityWindow(ForumJwk key) =>
        !string.IsNullOrEmpty(key.NotBefore) || !string.IsNullOrEmpty(key.NotAfter);

    private static string? ValidityFailure(ForumJwk key, DateTimeOffset at)
    {
        if (Parse(key.NotBefore) is { } from && at < from)
            return $"kid={ServedValue.Bounded(key.Kid)} was not yet valid at server_ts {at:o}";

        if (Parse(key.NotAfter) is { } until && at >= until)
            return $"kid={ServedValue.Bounded(key.Kid)} was no longer valid at server_ts {at:o}";

        return null;

        static DateTimeOffset? Parse(string? text) =>
            text is not null
            && DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
                ? value
                : null;
    }

    /// <summary>
    /// JWK to key material. Errata D4's corrected mapping: <c>EC</c>/<c>x</c>+<c>y</c> for ES256
    /// (RFC 7518 §6.2.1), <c>OKP</c>/<c>x</c> for Ed25519 (RFC 8037 §2). Reusing the <c>EC</c>
    /// shape for an Ed25519 key produces JSON that parses and then verifies nothing.
    ///
    /// <para>Internal rather than private because the Acta's own key set (R6.50) carries the same
    /// key material and <see cref="ActaCheck"/> must decode it to verify a signed head. One decoder
    /// for both, because errata D4 records what a second one costs.</para>
    /// </summary>
    internal static Result<PublicKeyMaterial> Material(ForumJwk jwk)
    {
        try
        {
            switch (jwk.Alg)
            {
                case "ES256" when jwk.Y is { } y:
                {
                    var parameters = new ECParameters
                    {
                        Curve = ECCurve.NamedCurves.nistP256,
                        Q = new ECPoint
                        {
                            X = System.Buffers.Text.Base64Url.DecodeFromChars(jwk.X),
                            Y = System.Buffers.Text.Base64Url.DecodeFromChars(y),
                        },
                    };

                    using var ecdsa = ECDsa.Create(parameters);
                    return Result<PublicKeyMaterial>.Ok(
                        new PublicKeyMaterial("ES256", jwk.Kid, ecdsa.ExportSubjectPublicKeyInfo()));
                }

                case "EdDSA":
                    return Result<PublicKeyMaterial>.Ok(new PublicKeyMaterial(
                        "EdDSA", jwk.Kid, System.Buffers.Text.Base64Url.DecodeFromChars(jwk.X)));

                default:
                    return Result<PublicKeyMaterial>.Fail(
                        ClientErrors.NoKeyForPost($"kid={jwk.Kid} alg={jwk.Alg} is not usable"));
            }
        }
        catch (FormatException ex)
        {
            return Result<PublicKeyMaterial>.Fail(
                ClientErrors.NoKeyForPost($"kid={jwk.Kid}: {ex.Message}"));
        }
        catch (CryptographicException ex)
        {
            return Result<PublicKeyMaterial>.Fail(
                ClientErrors.NoKeyForPost($"kid={jwk.Kid}: {ex.Message}"));
        }
    }
}
