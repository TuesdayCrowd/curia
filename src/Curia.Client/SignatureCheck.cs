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
/// <param name="WindowNotEvaluable">Errata G143 (R11.164): the key declares a validity window and the post's <c>server_ts</c> or a declared bound cannot be read as an instant with an offset (errata G148); set at the one branch of <see cref="SignatureCheck.Verify"/> that finds it and nowhere else.</param>
/// <param name="SignedAuthor">
/// Errata G144 (R11.165): the <c>author</c> the signed envelope names, as the comparison read it from the bytes this client re-canonicalized; set at the one return of <see cref="SignatureCheck.Verify"/> that finds an
/// author mismatch and nowhere else (null where the envelope names none), so a reader quoting it quotes the value the comparison used.
/// </param>
/// <param name="TextCause">Errata G164 (R6.89): why this client could not normalize the post's text; set at the one return of <see cref="SignatureCheck.Verify"/> that finds it and nowhere else.</param>
/// <param name="LifecycleNotEvaluable">Errata G154 (R6.84): the key the signature names carries a lifecycle member this client could not read; set at the one branch of <see cref="SignatureCheck.Verify"/> that finds it and nowhere else.</param>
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
    string? SignedAuthor = null,
    ImmutableArray<string> ColumnMismatch = default,
    bool LifecycleNotEvaluable = false,
    TextCause TextCause = TextCause.None)
{
    /// <summary>Errata G145 (R11.166): whether the served kind, board or parent differs from the signed envelope's, set at the one return of <see cref="SignatureCheck.Verify"/> that finds it and nowhere else.</summary>
    public bool ColumnsDiffer => !ColumnMismatch.IsDefaultOrEmpty;

    /// <summary>
    /// Errata G145 (R10.138, ruling S11.2): whether the failure is a difference of <c>kind</c>. The signed kind is then known to be another, so a line the served kind selects (the accepted statement, answers, the revision pointer,
    /// question) is not printed beside the passage; where the failure is another cause, or a difference of board or parent only, they print.
    /// </summary>
    public bool KindDiffers => ColumnsDiffer && ColumnMismatch.Contains(ServedColumns.KindMember, StringComparer.Ordinal);

    /// <summary>
    /// Errata G145: the members the envelope this client re-canonicalized names, set where the signature verified and nowhere else; <c>curia verify</c> prints them, from the envelope and not from a served member.
    /// </summary>
    internal SignedColumns? Signed { get; init; }

    /// <summary>
    /// Errata G145 (R10.138, ruling S10.3): the detail a browse screen prints in place of <see cref="Detail"/> where the verdict is verified and the bytes are identical, the same three limits in fewer words (the compact header
    /// at 80 by 24 has no spare row); null for any verdict that did not build it, which a screen prints as <see cref="Detail"/>.
    /// </summary>
    internal string? ScreenDetail { get; init; }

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
    /// Errata G145 (R10.138): the line <c>curia verify</c> and <c>curia_verify</c> print under the post id where the client's own check verified: the kind, board and parent the envelope names, read from the bytes this client
    /// re-canonicalized and never from a served member, each a display literal bounded at 80 code units, and the fact that the envelope names no post id. Null where the check did not verify: the signed members have then not been
    /// established, and the page of a failed post is G143's.
    /// </summary>
    public string? SignedAsLine =>
        Outcome is CheckOutcome.Verified && Signed is { } signed
            ? SignedAs(signed)
            : null;

    private static string SignedAs(SignedColumns signed)
    {
        var (_, kind, board, parent) = signed;
        return "signed as   " + ServedColumns.Entry(ServedColumns.KindMember, kind) + "   " + ServedColumns.Entry(ServedColumns.BoardMember, board) + "   "
            + (string.IsNullOrEmpty(parent) ? "parent none" : ServedColumns.Entry(ServedColumns.ParentMember, parent))
            + "   (read from the envelope the signature covers, which names no post id)";
    }

    /// <summary>
    /// Errata G145 (R10.138, ruling S10.3): <see cref="DescribeRead"/> for a browse screen, whose compact header has no spare row: the same words, with <see cref="ScreenDetail"/> in the place of <see cref="Detail"/> where the
    /// verdict built one. Every other line (not verified, could not be checked, the warning branch) is <see cref="DescribeRead"/> unchanged.
    /// </summary>
    public string DescribeScreen =>
        ScreenDetail is null ? DescribeRead
        : ReadOutcome is CheckOutcome.Disputed
            ? Said($"DISPUTED: the signature verifies locally against kid={ServedValue.Name(Kid, whole: false)} ({new OwnText(ScreenDetail)}), but {new OwnText(DisputedNote!)}")
        : ReadFailedNote is not null && Outcome is CheckOutcome.Verified ? DescribeRead
        : Outcome is CheckOutcome.Verified ? Said($"verified locally against kid={Kid} ({new OwnText(ScreenDetail)})")
        : DescribeRead;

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
        if (unkeyed.AuthorMismatch || unkeyed.ColumnsDiffer) return unkeyed;

        // R6.89: nor does a text this client cannot normalize. The empty set above says nothing about the key: it was not fetched.
        if (unkeyed.TextCause is not TextCause.None)
            return unkeyed with { KeyAbsent = false, Detail = UncheckedTextWords.Detail(UncheckedTextWords.Post, unkeyed.TextCause) };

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
        var columns = SignedColumns.Of(canonical.Span.ToArray());
        var signedAuthor = columns?.Author;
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

        // Errata G145 (R6.83): the members a frame prints a served twin of are compared in the same place and for the same reason: before any key is looked up, so a missing key can never soften a mismatch and a found key can
        // never verify it. The signature has not been checked here, so the detail says the post was served differently from the envelope it carries and asserts no authorship (R10.138).
        var differences = ServedColumns.Differences(columns!, post.Kind, post.Board, post.Parent);
        if (!differences.IsEmpty)
            return new SignatureVerdict(
                false,
                header!.Kid,
                ServedColumns.SignatureDetail(differences),
                digest,
                prefixed,
                ColumnMismatch: [.. differences.Select(d => d.Member)]);

        // R6.89 (errata G164): after the two comparisons above, which need no key and keep their verdict, and before a key is looked up: a text this client cannot normalize has no verdict on its signature.
        // No digest is stated: the bytes this host would make of the text are not the bytes another makes.
        if (CheckableText.Of(tree!) is var cause && cause is not TextCause.None)
        {
            // R6.89: a key the set does not hold is still reported as absent. That takes no normalization.
            var noKey = !jwks.Any(k => string.Equals(k.Kid, header!.Kid, StringComparison.Ordinal));
            var detail = UncheckedTextWords.Detail(UncheckedTextWords.Post, cause);
            return new SignatureVerdict(
                false, header!.Kid, noKey ? detail + " " + NoKeySuffix : detail, CouldNotCheck: true, KeyAbsent: noKey, TextCause: cause);
        }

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
            // Errata G154 (R6.84): read from the slug, as the window is; the key set's word about such a key is not repeated, since this client could not read it.
            var lifecycleNotEvaluable = !absent && keyError!.Type == ClientErrors.KeyLifecycleNotReadableType;
            var says = lifecycleNotEvaluable ? null : keySays;
            return new SignatureVerdict(
                false,
                header.Kid,
                absent ? Describe(keyError!) + " " + NoKeySuffix : lifecycleNotEvaluable ? DescribeWhole(keyError!) : Describe(keyError!),
                digest,
                prefixed,
                CouldNotCheck: absent || windowNotEvaluable || lifecycleNotEvaluable,
                KeyStatus: says?.Status,
                KeyRetiredAt: says?.RetiredLogIndex, KeyCompromisedAt: says?.CompromisedLogIndex, KeyDisputedFrom: says?.DisputedFrom,
                KeyAbsent: absent,
                WindowNotEvaluable: windowNotEvaluable,
                LifecycleNotEvaluable: lifecycleNotEvaluable);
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
        // disputed. Below from_index it stands. A Forum that omits the post's log index or either member is not caught here, and curia verify does not always catch it: it folds the
        // lifecycle entries the key set lists up to the first at or after the post, reads the declaration the key row names wherever it sits under the head (R6.86), and follows one beyond that only where the row or the
        // Forum's mark on the post names it (PostVerifier.LifecycleAsync; register item 493 (a)).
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
                ? "recanonicalized bytes are byte-identical to the served canonical form; the Forum's word, not checked against the log by this line: "
                  + (post.LogIndex is not null
                      ? "the post id, the key's validity at the instant it states, and that the key had not ended before this post's log index"
                      : "the post id and the key's validity at the instant it states; the Forum served no log index, so no end of the key was looked for")
                : "WARNING: the served canonical form is not canonical; the signature verifies over "
                  + "the recanonicalized bytes, which is not what the Forum sent",
            digest,
            prefixed,
            KeyStatus: keySays?.Status,
            KeyRetiredAt: keySays?.RetiredLogIndex, KeyCompromisedAt: keySays?.CompromisedLogIndex, KeyDisputedFrom: keySays?.DisputedFrom,
            DisputedNote: disputedNote, ReadFailedNote: readFailedNote)
        {
            Signed = columns,
            ScreenDetail = byteIdentical
                ? "Forum's word: post id, key live at server_ts" + (post.LogIndex is not null ? ", not ended by this post" : "; key end not looked for")
                : null,
        };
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

    /// <summary>Errata G154: a detail this client composed from closed forms and a capped kid, quoted whole: the backstop is for what the served bytes chose.</summary>
    private static string DescribeWhole(Error error) => $"{error.Type}: {error.Title} ({Check.Quote(error.Detail!)})";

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
    /// The key whose <c>kid</c> the signature names, if it was valid at the post's <c>server_ts</c>. Errata G148 (R6.31 (rev. 2)), in this order: (1) each bound is absent (its member is not served: no bound), unreadable (served and not a string, empty, or not an instant
    /// <see cref="ServedInstant"/> reads) or an instant; (2) any bound unreadable (<c>curia_not_before</c> first) is not evaluable <i>whatever the post's <c>server_ts</c></i>: a declared window is never read as none; (3) both bounds absent proceeds, whatever the instant;
    /// (4) otherwise a <c>server_ts</c> that is not an instant is not evaluable; (5) otherwise the window decides, with the boundary and the sentences unchanged (<c>NotAfter</c> is exclusive, <c>NotBefore</c> inclusive).
    /// </summary>
    private static Result<PublicKeyMaterial> SelectKey(
        ImmutableArray<ForumJwk> jwks, string kid, string serverTs)
    {
        var match = jwks.FirstOrDefault(k => string.Equals(k.Kid, kid, StringComparison.Ordinal));
        if (match is null)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.NoKeyForPost($"kid={ServedValue.Bounded(kid)}"));

        // Errata G154 (R6.84): a lifecycle member present and unreadable makes the key not evaluable, whatever the post's server_ts and before anything else is asked of it.
        if (!match.LifecycleUnreadable.IsEmpty)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.KeyLifecycleNotReadable(KeyLifecycleWords.Detail(match.Kid, match.LifecycleUnreadable)));

        // 1 and 2: the bounds. A member that is present is declared, whether or not its value can be read (trap 364).
        var bounds = new[]
        {
            Bound("curia_not_before", match.NotBefore, match.NotBeforeNotAString),
            Bound("curia_not_after", match.NotAfter, match.NotAfterNotAString),
        };
        if (bounds.FirstOrDefault(b => b.Unreadable) is { Member: { } member } unreadable)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.ValidityBoundNotReadable(InstantWords.BoundDetail(match.Kid, member, unreadable.Text, unreadable.NotAString)));

        // 3: no bound declared: nothing to evaluate, and the instant is irrelevant (non-property (b) of errata G148).
        if (bounds.All(b => b.Absent)) return Material(match);

        // 4: a window is declared and readable; an instant that cannot be read cannot be set against it. The Forum chooses server_ts, so this used to be a check the Forum could switch off.
        if (!ServedInstant.TryParse(serverTs, out var at))
            return Result<PublicKeyMaterial>.Fail(ClientErrors.ValidityNotEvaluable(InstantWords.InstantDetail(match.Kid, match.NotBefore, match.NotAfter, serverTs)));

        // 5: the window.
        if (bounds[0].Instant is { } from && at < from)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.SignatureUnverified($"kid={ServedValue.Bounded(match.Kid)} was not yet valid at server_ts {at:o}"));

        if (bounds[1].Instant is { } until && at >= until)
            return Result<PublicKeyMaterial>.Fail(ClientErrors.SignatureUnverified($"kid={ServedValue.Bounded(match.Kid)} was no longer valid at server_ts {at:o}"));

        return Material(match);

        // One bound as served: absent (no member), unreadable (a member that is not a string, an empty string, or a string that is not an instant with an offset), or the instant. Local to this method so that
        // the one place a key's window is read is the one caller of ServedInstant.TryParse for it (the fence's table of readers names SelectKey).
        static BoundState Bound(string member, string? text, bool notAString)
        {
            if (text is null && !notAString) return new BoundState(member, true, false, null, false, null);
            if (!notAString && ServedInstant.TryParse(text, out var instant)) return new BoundState(member, false, false, instant, false, text);
            return new BoundState(member, false, true, null, notAString, text);
        }
    }

    private sealed record BoundState(string? Member, bool Absent, bool Unreadable, DateTimeOffset? Instant, bool NotAString, string? Text);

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
