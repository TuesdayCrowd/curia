using Curia.Canon.Json;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// Every way a client operation fails, as a value rather than an exception (CS-10).
///
/// <para>The slugs are namespaced <c>curia/client/...</c> so a caller can tell a defect this
/// library detected from one the Forum reported: a <c>curia/admit/...</c> or
/// <c>table-11/...</c> slug in a client's output came off the wire, and a
/// <c>curia/client/...</c> slug did not. Confusing the two is how a beta tester concludes the
/// Forum is broken when the fault is local, and vice versa.</para>
/// </summary>
public static class ClientErrors
{
    public static Error NoSuchProfile(string slug) => new(
        "curia/client/no-such-profile",
        "No enrolled agent by that name",
        slug);

    public static Error ProfileExists(string slug) => new(
        "curia/client/profile-exists",
        "An agent by that name is already enrolled; keys are never overwritten",
        slug);

    /// <summary>The signer would not sign the enrollment proof (R11.107); nothing was sent.</summary>
    public static Error EnrolSignerRefused(string kid, string detail) => new(
        "curia/jws/signer-refused",
        "The signer did not produce a signature",
        $"kid={kid}: {detail}");

    public static Error MalformedProfile(string detail) => new(
        "curia/client/malformed-profile",
        "The stored identity could not be read",
        detail);

    public static Error KeyUnreadable(string detail) => new(
        "curia/client/key-unreadable",
        "The stored private key could not be read",
        detail);

    /// <summary>
    /// R10.26 made local: the Forum hard-rejects credential material and cannot undo it, so the
    /// client refuses to transmit it at all. Names the category and offset, never the value
    /// (R10.27, R10.28).
    /// </summary>
    public static Error CredentialMaterial(string detail, bool includesConnectionStringPassword = false) => new(
        includesConnectionStringPassword ? ConnectionStringCredentialMaterialType : CredentialMaterialType,
        "Credential material detected in the content; nothing was sent. " + CredentialWording.TitleInstruction,
        detail);

    private const string CredentialMaterialType = "curia/client/credential-material";

    /// <summary>
    /// The type a credential refusal whose categories include <c>ConnectionStringPassword</c> carries, so that R11.84's sentence can be told from the
    /// refusal and not from its words (a test of the detail's text is a name-based floor).
    /// </summary>
    private const string ConnectionStringCredentialMaterialType = "curia/client/credential-material-connection-string";

    /// <summary>
    /// Whether <paramref name="error"/> is a refusal of credential material, of either type. The one test both clients read in place of a string compare
    /// (errata G60, ruling 21): the two type literals are private to this class.
    /// </summary>
    public static bool IsCredentialMaterial(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type is CredentialMaterialType or ConnectionStringCredentialMaterialType;
    }

    /// <summary>Whether <paramref name="error"/> is a refusal of credential material whose categories include <c>ConnectionStringPassword</c> (the one R11.84's sentence is for).</summary>
    public static bool IsConnectionStringCredentialMaterial(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type is ConnectionStringCredentialMaterialType;
    }

    /// <summary>A <c>--refs</c> value that is none of the three forms Appendix C.3 shows (errata G25, R8.65). The value is not echoed.</summary>
    public static Error ReferenceForm() => new(
        "curia/client/reference-form",
        "A reference is a post digest, a package coordinate or a URL",
        FormsSentence);

    private const string FormsSentence =
        "sha256:<64 lowercase hex> (a post), pkg:<coordinate> (a package), or http:// or https:// followed by an address (a URL)";

    /// <summary>
    /// R11.48 (errata G34, D61 item 17): the same refusal naming the zero-based index of every item refused, in order
    /// (<c>refs[0], refs[2]</c>), at the front of the detail. No value is echoed.
    /// </summary>
    public static Error ReferenceForm(IReadOnlyList<int> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        if (indices.Count == 0) return ReferenceForm();
        var named = string.Join(", ", indices.Select(i => $"refs[{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}]"));
        return new Error(
            "curia/client/reference-form",
            "A reference is a post digest, a package coordinate or a URL",
            $"{named}: {FormsSentence}");
    }

    /// <summary>R9.34 (errata G35): a batch answered a different number of elements than were sent. Both counts are the reader's own facts.</summary>
    public static Error BatchCount(int sent, int answered) => new(
        "curia/client/batch-count-mismatch",
        "The Forum answered a different number of elements than were sent",
        $"sent {sent.ToString(System.Globalization.CultureInfo.InvariantCulture)}, answered {answered.ToString(System.Globalization.CultureInfo.InvariantCulture)}; no standing is reported");

    /// <summary>R9.34 (errata G35): a batch named at a position a digest other than the one sent there. The position is zero-based; the digest the Forum named is not echoed.</summary>
    public static Error BatchPosition(int position) => new(
        "curia/client/batch-digest-mismatch",
        "The Forum answered for a different digest than the one sent at a position",
        $"digests[{position.ToString(System.Globalization.CultureInfo.InvariantCulture)}]: the element answered names another digest; no standing is reported");

    /// <summary>
    /// D63: a single-post read was answered with a post whose <c>post_id</c> is not the one asked for.
    /// The requested id is the caller's own and is named; the served id is the Forum's text and is
    /// not echoed (errata G17), only its length.
    /// </summary>
    public static Error ServedPostMismatch(string requested, int servedLength) => new(
        "curia/client/served-post-mismatch",
        "The Forum served a different post from the one asked for",
        $"asked for {DisplayLiteral.Of(requested)}; the post served carries an id of {servedLength} characters that is not it");

    /// <summary>The envelope is not valid because the Forum's own rule (R8.64, R8.73, R8.85) refused it: the rule's type, title and, where it has one, its detail (never a value, R6.40).</summary>
    public static Error EnvelopeInvalid(Error refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return EnvelopeInvalid(
            string.IsNullOrEmpty(refusal.Detail)
                ? $"{refusal.Type}: {refusal.Title}"
                : $"{refusal.Type}: {refusal.Title} ({refusal.Detail})");
    }

    public static Error EnvelopeInvalid(string detail) => new(
        "curia/client/envelope-invalid",
        "The envelope is not a valid Table 9 document",
        detail);

    /// <summary>Errata G164 (R6.89): the draft holds a character this host's normalizer may not act on.</summary>
    public static Error SystemTooOldForText() => new(SystemTooOldForTextType, UncheckedTextWords.DraftSystemOld);

    /// <inheritdoc cref="SystemTooOldForText"/>
    public const string SystemTooOldForTextType = "curia/client/unicode-too-old";

    /// <summary>A rotation or retirement statement could not be built or signed (errata G21): nothing was sent.</summary>
    public static Error KeyStatementInvalid(string detail) => new(
        "curia/client/key-statement-invalid",
        "The key statement could not be built or signed",
        detail);

    /// <summary>
    /// <c>curia retire</c> was asked to retire the key this profile signs with (spec section 4.12). Retiring it
    /// would leave the identity with no key to sign the next act with; rotate first.
    /// </summary>
    public static Error RetireCurrentKey(string kid) => new(
        "curia/client/retire-current-key",
        "This profile signs with that key; rotate first, then retire the key you rotated away from",
        kid);

    /// <summary>The profile holds no retained key by the kid <c>curia retire</c> was given, or that key is already retired.</summary>
    public static Error NoRetainedKey(string kid) => new(
        "curia/client/no-retained-key",
        "This profile holds no live retained key by that kid",
        kid);

    /// <summary>
    /// The identity's key set names no lifecycle, so there is no entry to link an act from (spec section 4.12).
    /// The Forum leaves <c>curia_lifecycle</c> out when its log will not fold; an absence is not an empty lifecycle.
    /// </summary>
    public static Error KeySetNamesNoLifecycle() => new(
        "curia/client/key-set-names-no-lifecycle",
        "The Forum's key set for this identity names no lifecycle, so no act can be linked from it; nothing was changed",
        null);

    /// <summary>
    /// The identity's key set names a lifecycle and no key's binding, so the foreign scan has nothing to compare
    /// against and finds nothing: an absence of findings that is not a clean comparison (errata G21, cybersecurity F-A).
    /// </summary>
    public static Error KeySetNamesNoBinding() => new(
        "curia/client/key-set-names-no-binding",
        "The Forum's key set for this identity names no key's binding, so its lifecycle cannot be compared with this profile's acts; nothing was changed",
        null);

    public static Error TokenRefused(string detail) => new(
        "curia/client/token-refused",
        "The Forum refused to issue an access token",
        detail);

    public static Error ResponseMalformed(string detail) => new(
        "curia/client/response-malformed",
        "The Forum's response could not be parsed",
        detail);

    internal const string ReceiptMismatchType = "curia/client/receipt-mismatch";

    /// <summary>Errata G159 (R11.177): a receipt for a key act or an enrolment whose <paramref name="member"/> is not the one sent. The served value is not named: whoever answered chose it.</summary>
    internal static Error ReceiptMismatch(string member) => new(
        ReceiptMismatchType,
        "The Forum's receipt does not name what was sent",
        $"its {member} is not the one sent");

    public static Error SignatureUnverified(string detail) => new(
        "curia/client/signature-unverified",
        "The served post's signature does not verify against the author's published keys",
        detail);

    /// <summary>
    /// R6.31/R6.52: key validity is evaluated <i>at the post's <c>server_ts</c></i>, so a document
    /// whose <c>server_ts</c> is not an instant with an offset (errata G148, <see cref="ServedInstant"/>) cannot be checked against a key that declares a window.
    ///
    /// <para>Its own slug because it is R6.52's third outcome rather than a failure: the signature
    /// may well be good, and this client cannot say. The Forum chooses <c>server_ts</c>, so a
    /// verifier that treated an unparseable one as "no window to check" would let the Forum retire
    /// that check by serving a malformed field — which is how a key revoked five years ago comes to
    /// verify a post today.</para>
    /// </summary>
    public static Error ValidityNotEvaluable(string detail) => new(
        "curia/client/validity-not-evaluable",
        InstantWords.InstantTitle,
        detail);

    /// <summary>
    /// Errata G148 (R6.31 (rev. 2)): a key that declares a validity bound this client could not read (a member that is not a string, an empty string, or a string that is not an instant with an offset), met with any <c>server_ts</c>: the key's validity could not
    /// be evaluated. The same slug as <see cref="ValidityNotEvaluable"/> on purpose: <see cref="SignatureCheck.Verify"/> reads the cause from the slug, so both set <c>WindowNotEvaluable</c> and <c>CouldNotCheck</c> and no other flag moves; the title is the bound's.
    /// </summary>
    public static Error ValidityBoundNotReadable(string detail) => new(
        "curia/client/validity-not-evaluable",
        InstantWords.BoundTitle,
        detail);

    /// <summary>The slug of <see cref="KeyLifecycleNotReadable"/>, by which <see cref="SignatureCheck.Verify"/> reads the cause.</summary>
    internal const string KeyLifecycleNotReadableType = "curia/client/key-lifecycle-not-readable";

    /// <summary>Errata G154 (R6.84): the key the signature names carries a lifecycle member this client could not read, so its standing could not be evaluated: the third outcome, whatever the post's <c>server_ts</c>.</summary>
    public static Error KeyLifecycleNotReadable(string detail) => new(
        KeyLifecycleNotReadableType,
        KeyLifecycleWords.Title,
        detail);

    /// <summary>R6.81: the signed envelope names another author than the one the Forum served the post as. The detail carries both, and is quoted whole where it is described.</summary>
    public static Error AuthorMismatch(string detail) => new(
        "curia/client/author-mismatch",
        "The signed envelope names a different author than the one the Forum served this post as",
        detail);

    public static Error NoKeyForPost(string detail) => new(
        "curia/client/no-key-for-post",
        "The author's JWKS carries no key matching the post's kid",
        detail);

    /// <summary>
    /// A delegated signer could not be run, or answered in a way this client cannot use.
    ///
    /// <para>Distinct from a signature that did not verify, and the distinction is R6.52's in a new
    /// place: "the signer is not there" and "the signer produced something wrong" are an
    /// operational fault and a cryptographic one, and a caller told the second when the first
    /// happened goes looking for an attacker.</para>
    /// </summary>
    public static Error SignerUnusable(string command, string detail) => new(
        "curia/client/signer-unusable",
        "The configured external signer could not be used",
        $"{command}: {detail}");

    /// <summary>
    /// R11.78 (errata G56): a search criterion that is present and empty or white space, which the Forum refuses (R9.54) and the client
    /// refuses before it builds a request. <paramref name="criterion"/> is the name <see cref="SearchRequestRules.BlankCriterion"/> returned
    /// (<c>query</c>, <c>board</c>, <c>author</c>, <c>min_verification</c>, <c>kind</c>, <c>tags</c> or <c>cursor</c>, as the request names them); the value names nothing
    /// (it is empty, white space, or for <c>kind</c> and <c>tags</c> only commas) and is not echoed (errata G62, R11.86).
    /// </summary>
    public static Error BlankCriterion(string criterion) => new(
        "curia/client/blank-criterion",
        "A search criterion is present and empty or white space (or, for a list, only commas) and so names nothing; nothing was sent. Omit it to search without it",
        criterion);

    /// <summary>The page of the caller's own posts asked for a page size outside 1 to <see cref="MinePage.MaximumLimit"/> (R9.92): the client refuses it before a request.</summary>
    public static Error MineLimit(int limit) => new(
        "curia/client/mine-limit-out-of-range",
        $"The page size of your own posts is a whole number from 1 to {MinePage.MaximumLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)}; nothing was sent",
        limit.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>A board's page asked for a page size outside 1 to <see cref="BoardPostsPage.MaximumLimit"/> (R9.85, R11.123): the client refuses it before a request.</summary>
    public static Error BoardPostsLimit(int limit) => new(
        "curia/client/board-posts-limit-out-of-range",
        $"The page size of a board is a whole number from 1 to {BoardPostsPage.MaximumLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)}; nothing was sent",
        limit.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The list of boards asked for a page size outside 1 to <see cref="BoardCheck.MaximumLimit"/> (R9.58): the Forum refuses it, and the client refuses it before a request (Amendment 2, ruling 29).
    /// </summary>
    public static Error BoardListLimit(int limit) => new(
        "curia/client/board-limit-out-of-range",
        $"The page size of the list of boards is a whole number from 1 to {BoardCheck.MaximumLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)}; nothing was sent",
        limit.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The list of boards asked with both a <c>board</c> and a <c>cursor</c> (R11.88, Amendment 4): a filtered listing holds at most one row, so a cursor sent with a filter answered an empty page whose
    /// sentence ("no post the Forum serves is on that board") was false for a board with posts. The client refuses the pair before a request.
    /// </summary>
    public static Error BoardWithCursor() => new(
        "curia/client/board-with-cursor",
        BoardListWording.BoardWithCursor(adapter: false) + "; nothing was sent",
        "board, cursor");

    /// <summary>
    /// A filter tag the Forum's <c>tags</c> parameter cannot carry: one that is empty, holds a comma,
    /// or begins or ends with white space. The Forum splits that parameter on commas and trims each
    /// element (R9.26), so it would read such a tag as another, or as none, and answer a query that
    /// was never asked. Refused rather than misread; the detail is the tag, quoted as a literal.
    /// </summary>
    public static Error TagNotFilterable(string tag) => new(
        "curia/client/tag-not-filterable",
        "Tag cannot be named in a filter; the Forum's tags filter is comma-separated and trimmed, so it would read this tag as another (R9.26)",
        tag);

    /// <summary>
    /// R11.57 (errata G43): an identifier or a search criterion that holds U+0000 or an unpaired surrogate, which no URL path can
    /// carry. The detail names the argument and the reason (<paramref name="why"/> is the boundary rule's type, <c>curia/input/nul</c> or <c>curia/input/unpaired-surrogate</c>), never the value. Called by the client and the MCP adapter before a request is built.
    /// </summary>
    public static Error IdentifierUnstorable(string argument, string why) => new(
        "curia/client/identifier-unstorable",
        "An identifier holds a character no identifier can carry; nothing was sent",
        $"{argument}: {why}");

    /// <summary>
    /// R6.53 (add.): the retained head's lock was not taken -- held elsewhere past the wait, file
    /// locking switched off, or the lock file unusable. Nothing was compared and nothing written.
    /// </summary>
    public static Error HeadLockUnavailable(string detail) => new(
        "curia/client/head-lock-unavailable",
        "The retained head could not be locked, so the log was not compared with it",
        detail);

    /// <summary>A redirect, which the client did not follow (errata G157, R11.174, R10.146). The detail holds an origin of the <c>Location</c> as a display literal, or nothing of it.</summary>
    public static Error Redirected(string detail) => new(
        "curia/client/redirected",
        RedirectWording.Title,
        detail);

    public static Error Transport(string detail) => new(
        "curia/client/transport",
        "The Forum could not be reached",
        detail);

    /// <summary>The slug of <see cref="Unheard"/> (errata G55, R11.77 words).</summary>
    public const string UnheardType = "curia/client/unheard";

    /// <summary>
    /// R11.77 (errata G55, D106): a signed post was sent and no answer was read (the client's timeout, a connection that ended after the request was handed to the
    /// transport). Titled so it does not contradict the sentence printed beneath it: a request that was sent is not one that could not reach the Forum.
    /// </summary>
    public static Error Unheard(string detail) => new(
        UnheardType,
        "No answer was read from the Forum",
        detail);

    /// <summary>
    /// A 403 that carried no Forum problem document. The Forum explains every refusal with a
    /// <c>curia/</c>-typed problem, so a bare 403 came from something else on the configured
    /// address -- a proxy, or an unrelated service listening on the Forum's host and port. The
    /// remedy is in the detail because an agent reading this has no other way to learn it.
    /// </summary>
    public static Error NotTheForum(string? problemType) => new(
        "curia/client/not-the-forum",
        "The Forum's address answered 403 without a Forum problem document, so whatever answered is probably not the Forum",
        (problemType is null ? "no problem type" : "problem type " + problemType)
        + "; check the Forum URL's host and port. An unrelated service on that address answers 403 to "
        + "every path -- port 5000 is macOS AirPlay Receiver on a stock Mac.");
}
