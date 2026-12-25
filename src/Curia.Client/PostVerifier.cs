using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Curia.Domain.Serving;

namespace Curia.Client;

/// <summary>
/// R6.52's three checks over one served post, R6.54's fourth (errata G16) and its fifth, the author's
/// lifecycle (R6.54 (add.)), each reported separately.
/// </summary>
/// <param name="Digest">
/// SHA-256 over bytes this client re-canonicalized, in the <c>sha256:</c> form the wire uses, so a
/// reader can compare it against the digest a read printed. Null when the served document has no
/// canonical form at all.
/// </param>
/// <param name="AnchorTreeSize">
/// The tree size the inclusion proof was anchored against, when there was one. Null says no anchor
/// was reached, which is why <see cref="Inclusion"/> then reports that it could not be checked.
/// </param>
/// <param name="KeyBinding">
/// R6.54: whether the key that signed the post is the key the log bound to its author before the
/// post, checked under the key the binding entry carries rather than one a key set serves.
/// </param>
/// <param name="Lifecycle">
/// R6.54 (add.): whether that key was still the author's when the post was accepted. The author's lifecycle,
/// fetched entry by entry and proven under the same signed head, is folded (<see cref="LifecycleCheck"/>): a key
/// retired before the post, a broken link, a rotation no live key made, or an entry of a kind this client cannot
/// fold, is reported here and never as a pass.
/// </param>
/// <param name="SupersededBy">The Forum's word on a revision of the post (R11.44).</param>
/// <param name="PastHeadTreeSize">
/// Errata G53 (R11.74 (b)): the tree size of the latest signed head when the post's leaf lies at or past it and no check failed, the typed
/// fact <c>curia_verify</c>'s closing line names (<see cref="Render"/>). It is carried, not matched out of a detail string, and is <see langword="null"/> where a check failed.
/// </param>
/// <param name="PastHeadTimestamp">
/// Errata G67 (R11.94): the latest signed head's own <c>timestamp</c>, as signed (the signer's clock), when <see cref="PastHeadTreeSize"/> is set. Signed content the client verified, never printed:
/// the words render the client's reading of it and say <c>NOT STATED</c> where it is not a time (<see cref="HeadSignedWords"/>).
/// </param>
/// <param name="CheckBegan">The verifier's clock at the start of the check, which the age in the words is computed against (R11.94).</param>
public sealed record PostVerification(
    string PostId,
    Check Signature,
    Check Inclusion,
    Check Consistency,
    Check KeyBinding,
    Check Lifecycle,
    string? Digest,
    long? LogIndex,
    long? AnchorTreeSize,
    ImmutableArray<Successor> SupersededBy = default,
    long? PastHeadTreeSize = null,
    string? PastHeadTimestamp = null,
    DateTimeOffset CheckBegan = default)
{
    /// <summary>Errata G145: the <c>signed as</c> line, set where the client's own signature check verified (<see cref="SignatureVerdict.SignedAsLine"/>) and nowhere else.</summary>
    internal string? SignedAs { get; init; }

    /// <summary>
    /// R11.74 (b): whether a check other than the ones the post's leaf past the head explains could not be made. Inclusion is the cause; the key and lifecycle checks
    /// need the inclusion and are never a separate cause there, so only the signature and the consistency check can be another.
    /// </summary>
    /// <summary>R10.118 words (errata G118, R11.145): what to do about a failure, by the check that failed (never "retry"); a failure is a claim about the material, not about who is at fault.</summary>
    internal const string FailedNotConsistency =
        "Do not cite this post as verified, as the author's or as the Forum's; tell whoever asked you to verify it which line failed.";

    /// <summary>R10.118 words: the consistency failure's next step; the file name is <see cref="HeadStore.HeadFile"/>.</summary>
    internal const string FailedConsistency =
        "Keep the retained head file head.json; do not delete it; do not cite this post as verified; tell whoever asked you that the Forum's log disagrees with a head you hold (R6.24).";

    /// <summary>R10.119 words (errata G119): the lead of a FAILED closing, one copy, which <see cref="Render"/> and <see cref="FailedCliClosing"/> both print.</summary>
    internal const string FailedLead = "FAILED. At least one check ran and did not hold. Read the failing line above: it names the predicate, and a failure here is a claim about the material, not about this client's ability to reach it.";

    /// <summary>R10.119 words (errata G119): what a COULD NOT BE CHECKED verification says to do, true of every cause other than the signed head's age (whose closing is R11.94's).</summary>
    internal const string NotEstablishedNextSpan = "Do not cite this post as verified. Verify it again, and if the same line comes back, tell whoever asked you to verify it which line it is.";

    /// <summary>R10.133 words (errata G140): the closing where the signature could not be checked because the key set holds no key for it: a retry will not change it.</summary>
    internal const string NoKeyNext = MissingKeyWords.Closing;

    /// <summary>R10.119 words: the sentence <see cref="NotEstablishedNextSpan"/>, the one definition <c>curia_verify</c>'s closing and <see cref="Render"/> share.</summary>
    public static string NotEstablishedNext => NotEstablishedNextSpan;

    /// <summary>
    /// R10.119 (d), R11.146: the closing <c>curia verify</c> prints after a failed verification (exit 6), from the verifier's own sentences. <paramref name="otherCheckFailed"/> is true where the local signature, curia-testis,
    /// the inclusion, the key or the lifecycle check failed; <paramref name="consistencyFailed"/> where the consistency check did. The exit is decided by all of them, so the caller counts them all.
    /// </summary>
    public static string FailedCliClosing(bool otherCheckFailed, bool consistencyFailed) =>
        FailedLead + (otherCheckFailed ? " " + FailedNotConsistency : string.Empty) + (consistencyFailed ? " " + FailedConsistency : string.Empty);

    private string FailedNextStep =>
        (Signature.Outcome is CheckOutcome.Failed || Inclusion.Outcome is CheckOutcome.Failed || KeyBinding.Outcome is CheckOutcome.Failed || Lifecycle.Outcome is CheckOutcome.Failed
            ? " " + FailedNotConsistency
            : string.Empty)
        + (Consistency.Outcome is CheckOutcome.Failed ? " " + FailedConsistency : string.Empty);

    private bool OtherCheckCouldNotBeMade =>
        Signature.Outcome is CheckOutcome.CouldNotCheck
        || (Consistency.Outcome is CheckOutcome.CouldNotCheck && !ConsistencyAllowsVerdict);

    /// <summary>
    /// The one predicate for the consistency check, read by <see cref="Overall"/> and by <see cref="OtherCheckCouldNotBeMade"/> (R11.74 (b), ruling 19): the check
    /// was made, or it had nothing to compare (a first verification from a home that retained no head), which the verdict does not count against the post.
    /// </summary>
    private bool ConsistencyAllowsVerdict =>
        Consistency.Outcome is CheckOutcome.Verified
        || Consistency is { Outcome: CheckOutcome.CouldNotCheck, NothingToCompare: true };

    /// <summary>
    /// One word for the five, for a caller that wants a single answer.
    ///
    /// <para><b>Disputed is a fourth word, and it ranks below an absence</b> (R6.57): failed, then could not be checked,
    /// then disputed, then verified. The lifecycle line is the one that can say it, when the signature holds under a key a
    /// declaration that follows the post names from a log index at or below the post's. It is reported as of the head this
    /// client holds, and it is never printed as verified.</para>
    ///
    /// <para><b>Any failure is a failure.</b> A post whose signature verifies and whose inclusion
    /// proof does not is not partly authentic.</para>
    ///
    /// <para><b>Verified needs the key's lifecycle as well as its binding (R6.54 (add.)).</b> A key the log bound
    /// and later retired is not the key a post accepted after the retirement may be signed under, and the binding
    /// check alone cannot see the retirement. The lifecycle is held exactly as the binding is: any failure is a
    /// failure, and anything not established is not verified.</para>
    ///
    /// <para><b>Verified needs the key's binding as well as the signature (R6.54).</b> The signature
    /// check verifies under a key the Forum's key set serves; the binding check is what shows that key
    /// is the one the log bound to the author before the post. Without it a Forum that substituted a
    /// key, and signed under it, would be verified by every reader. So a post whose key the log names
    /// only by <c>kid</c> -- an identity enrolled before R4.34 -- is not established.</para>
    ///
    /// <para><b>Consistency is conditional, and only the first read may be looked past.</b> R6.52
    /// asks for it "where the client retains an earlier signed head for the same log" -- on a first
    /// read there is no earlier head, so the check is inapplicable rather than skipped, and letting
    /// that downgrade the verdict would mean no first read could ever verify. The line still says
    /// <i>could not be checked</i>, because that is what happened; the summary may look past it only
    /// when nothing failed and the line is marked <see cref="Check.NothingToCompare"/>, which only
    /// <see cref="Check.FirstRetained"/> sets. A retained head that cannot be read, a proof the Forum
    /// will not serve, or a lock not taken is could not be checked, and so is the summary, so the
    /// exit code is 8 (R6.53): a Forum that has forked the log can serve a newer head and refuse the
    /// proof, and that must not read as VERIFIED.</para>
    /// </summary>
    public CheckOutcome Overall =>
        Signature.Outcome is CheckOutcome.Failed
        || Inclusion.Outcome is CheckOutcome.Failed
        || Consistency.Outcome is CheckOutcome.Failed
        || KeyBinding.Outcome is CheckOutcome.Failed
        || Lifecycle.Outcome is CheckOutcome.Failed
            ? CheckOutcome.Failed
            : Signature.Outcome is CheckOutcome.Verified
              && Inclusion.Outcome is CheckOutcome.Verified
              && KeyBinding.Outcome is CheckOutcome.Verified
              && Lifecycle.Outcome is CheckOutcome.Verified or CheckOutcome.Disputed
              && ConsistencyAllowsVerdict
                ? (Lifecycle.Outcome is CheckOutcome.Disputed ? CheckOutcome.Disputed : CheckOutcome.Verified)
                : CheckOutcome.CouldNotCheck;

    /// <summary>
    /// The five checks as five lines, plus the summary.
    ///
    /// <para><b>No post body and no log entry appears here, and none may.</b> This renders verdicts
    /// about a post, not the post: R6.51 forbids surfacing a log entry, and this method is the one
    /// place a fetched entry could have leaked into a result.</para>
    ///
    /// <para><b>Not every string here is this client's own, and saying otherwise would be the
    /// project's own failure mode.</b> The lines name values from the material under check -- the
    /// post's id, an identifier or <c>kid</c> an agent chose, an entry type or digest the log holds,
    /// the Forum's problem document -- each inside a sentence this client framed. Each such value is
    /// written by <see cref="Check.Quote"/> as a display literal (R10.64), the problem document's
    /// words where <see cref="Refusal.Summary"/> composed them, so none can end its line or begin
    /// another: this text is read line by line, by
    /// a model through <c>curia_verify</c> (R11.29), and a value that began a line could forge one of
    /// this client's verdicts. The Forum's slugs are otherwise passed through unaltered, because a
    /// client that rewrote a <c>curia/</c> slug into its own vocabulary would leave its reader unable
    /// to search the specification for what happened.</para>
    /// </summary>
    public string Render()
    {
        var builder = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;

        builder.Append(culture, $"post       {Check.Quote(PostId)}\n");
        if (SignedAs is not null) builder.Append(culture, $"{SignedAs}\n");
        builder.Append(culture, $"digest     {Digest ?? "(no canonical form)"}   (computed here, from the served document)\n");
        builder.Append(culture, $"log_index  {(LogIndex is { } index ? index.ToString(culture) : "(not served)")}\n");
        builder.Append(culture, $"anchor     {(AnchorTreeSize is { } size ? $"signed head at tree size {size}" : "(none reached)")}\n");
        builder.Append('\n');
        builder.Append(culture, $"signature   {Signature.Describe}\n");
        builder.Append(culture, $"inclusion   {Inclusion.Describe}\n");
        builder.Append(culture, $"consistency {Consistency.Describe}\n");
        builder.Append(culture, $"key         {KeyBinding.Describe}\n");
        builder.Append(culture, $"lifecycle   {Lifecycle.Describe}\n");
        // R11.44: the Forum's word on a revision, as of the read this verification is about. Not a check, in no verdict.
        builder.Append(culture, $"revision    {Supersession.VerificationLine(SupersededBy).Text}\n");
        builder.Append('\n');

        builder.Append(Overall switch
        {
            CheckOutcome.Verified =>
                "VERIFIED. This client checked the signature over bytes it re-canonicalized itself, "
                + "recomputed the log leaf from the log's own entry rather than accepting the "
                + "digest the Forum served for it, found the signing key bound to the author in "
                + "the log before the post, and found it live when the post was accepted in the lifecycle entries it read: every entry the key set lists before the post, the first after it, "
                + "and the declaration of this key where the key set or the Forum's own mark on the post names one. Entries after those were not read.\n"
                // R6.59: a VERIFIED that stands with nothing to compare against says so, once.
                + (Consistency.NothingToCompare
                    ? "Consistency was not checked: this is the first head this client has retained for this Forum, so there was no earlier tree to extend.\n"
                    : string.Empty),
            CheckOutcome.Failed => FailedLead + FailedNextStep + "\n",
            // R10.133: a missing key's cause dominates (no later head makes it verifiable), so its closing replaces both of the closings below.
            CheckOutcome.CouldNotCheck when Signature.KeyAbsent =>
                "COULD NOT BE CHECKED. Nothing failed, and something could not be checked. This is not a "
                + "verification and must not be read as one; the line above says what was missing. " + NoKeyNext + "\n",
            // R6.89 (errata G164): a text this client cannot normalize; asking again changes nothing, so this closing replaces the two below.
            CheckOutcome.CouldNotCheck when Signature.TextUncheckable || Lifecycle.TextUncheckable || KeyBinding.TextUncheckable =>
                "COULD NOT BE CHECKED. Nothing failed, and something could not be checked. This is not a "
                + "verification and must not be read as one; the line above says what was missing. " + UncheckedTextWords.Closing + "\n",
            CheckOutcome.CouldNotCheck when PastHeadTreeSize is { } pastHead =>
                // R11.74 (b): the cause, from a typed fact, and never a sole cause where another check could not be made either.
                HeadSignedWords.Closing(pastHead, PastHeadTimestamp, CheckBegan, OtherCheckCouldNotBeMade) + "\n",
            CheckOutcome.CouldNotCheck =>
                "COULD NOT BE CHECKED. Nothing failed, and something could not be checked. This is not a "
                + "verification and must not be read as one; the line above says what was missing. " + NotEstablishedNext + "\n",
            CheckOutcome.Disputed =>
                "DISPUTED. The signature holds and its key was declared compromised from before this post (R6.57); "
                + "do not cite it as the author's. This is as of the signed head this client holds.\n",
            _ =>
                "COULD NOT BE CHECKED. Nothing failed, and something could not be checked. This is not a "
                + "verification and must not be read as one; the line above says what was missing. " + NotEstablishedNext + "\n",
        });

        return builder.ToString();
    }
}

/// <summary>
/// R11.29's verification: the three checks of R6.52, and R6.54's fourth, run against a post a read
/// has already served.
///
/// <para><b>The subject is a served post, deliberately.</b> Verification is a claim about the thing
/// in the reader's context, and a tool that verified an artifact the caller never read would confirm
/// something true about a document nobody is acting on.</para>
///
/// <para><b>The log entry is fetched, and that is the requirement.</b> R6.46's leaf is the whole
/// <i>event</i> -- <c>actor_id</c>, <c>aggregate_id</c>, <c>event_id</c>, <c>event_type</c>,
/// <c>payload</c>, <c>server_ts</c> -- and a served post carries none of the first four, so a leaf
/// cannot be rebuilt from a read. The only alternative to fetching the entry is trusting the
/// <c>leaf_hash</c> the Forum served, and R6.52 says that does not shorten the check, it skips it.
/// R11.29 permits the fetch as proof material, subject to R6.51: the entry is bound to the post by
/// byte-identity of the canonical form the read served, and is never returned.</para>
///
/// <para><b>Every absence is an absence.</b> A key set that will not fetch, a log with no signed
/// head, a leaf the latest head does not yet cover, a Forum that serves no proof -- each is
/// <see cref="CheckOutcome.CouldNotCheck"/>, never a failure and never a pass. R6.52 forbids the
/// collapse in both directions, and the collapse was live in this tree until this type existed:
/// both the CLI and the MCP adapter turned an unreachable JWKS into an empty key array, so a
/// network fault was reported as "the author's JWKS carries no key matching the post's kid".</para>
/// </summary>
public sealed class PostVerifier
{
    private readonly ForumClient _forum;
    private readonly HeadStore _heads;
    private readonly TimeProvider _time;
    private readonly TimeSpan _lockWait;

    public PostVerifier(ForumClient forum, HeadStore heads)
        : this(forum, heads, TimeProvider.System, TimeSpan.FromSeconds(30))
    {
    }

    public PostVerifier(ForumClient forum, HeadStore heads, TimeProvider time, TimeSpan lockWait)
    {
        ArgumentNullException.ThrowIfNull(forum);
        ArgumentNullException.ThrowIfNull(heads);
        ArgumentNullException.ThrowIfNull(time);

        _forum = forum;
        _heads = heads;
        _time = time;
        _lockWait = lockWait;
    }

    public async Task<ForumResult<PostVerification>> VerifyAsync(
        string postId, MarkingMode marking, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);

        var read = await _forum.GetPostAsync(postId, marking, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var post, out var refusal))
            return ForumResult<PostVerification>.Refused(refusal!);

        return ForumResult<PostVerification>.Ok(
            await VerifyAsync(post!, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// The four checks against a post the caller already holds -- the same post object a read
    /// returned, so no second fetch can substitute a different document for the one being verified.
    /// </summary>
    public async Task<PostVerification> VerifyAsync(ProvenancePost post, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(post);

        // R11.94: the instant the check began, which the age of the head in the words is computed against.
        var began = _time.GetUtcNow();
        var (signature, digest, signingKey, signedAs) = await SignatureAsync(post, ct).ConfigureAwait(false);

        var head = await AnchorAsync(ct).ConfigureAwait(false);
        var inclusion = await InclusionAsync(post, head, began, ct).ConfigureAwait(false);
        var consistency = await ConsistencyAsync(head, ct).ConfigureAwait(false);
        var (bindingCheck, bindingSeen) = await KeyBindingAsync(post, head, inclusion, signature, signingKey, ct).ConfigureAwait(false);
        var lifecycle = FollowTheMark(await LifecycleAsync(post, head, inclusion, ct).ConfigureAwait(false), post, head);
        var keyBinding = FollowTheLifecycle(bindingCheck, bindingSeen, lifecycle);

        return new PostVerification(
            post.PostId,
            signature,
            inclusion.Check,
            consistency,
            keyBinding,
            lifecycle,
            digest,
            post.LogIndex,
            head.Head?.TreeSize,
            post.Provenance.SupersededBy,
            PastHead(inclusion, signature, consistency),
            inclusion.PastHeadTimestamp,
            began)
        {
            SignedAs = signedAs,
        };
    }

    /// <summary>
    /// Errata G68, ruling 15 (item 256), R11.95: a verification does not read the lifecycle line verified over a mark the Forum makes past its head. When the served post's
    /// <c>disputed_by_log_index</c> is at or past the tree size of the head this client holds and the chain the head covers shows nothing (the line is verified), the line is could not be checked,
    /// naming the index and the tree size: the Forum's mark is a claim, and a head that does not cover the declaration says nothing of it. A mark the chain already shows (the line is disputed) and a
    /// line that failed or could not be checked are left as they are. Errata G154 (R6.84 (b)): a mark inside the head that the entries read do not back is could not be checked too.
    /// </summary>
    private static Check FollowTheMark(Check lifecycle, ProvenancePost post, Anchor anchor) =>
        lifecycle.Outcome is CheckOutcome.Verified
        && anchor.Head is { } head
        && DisputeMark.Of(post.Provenance) is { } declaration
            ? Check.CouldNotCheck(declaration >= head.TreeSize ? LifecycleLineWords.MarkPastHead(declaration, head.TreeSize) : LifecycleLineWords.MarkNotBacked(declaration))
            : lifecycle;

    /// <summary>
    /// Errata G68, ruling 14, R11.95: the key line reads a leaf, and a rotation's leaf binds a kid by its shape; what makes it a binding is the signature chain the lifecycle line folds. So a key line that
    /// read verified over a rotation follows the lifecycle line: failed when that failed, could not be checked when that could not. The enrolment's own binding is the root and is unchanged, and so is a key
    /// line that was not verified (it already says as much as the lifecycle line could add). A disputed lifecycle line is a chain that held, so the binding stands.
    /// </summary>
    private static Check FollowTheLifecycle(Check keyBinding, BindingSeen? seen, Check lifecycle)
    {
        if (keyBinding.Outcome is not CheckOutcome.Verified || seen is not { Kind: BindingKind.Rotation } rotation) return keyBinding;

        return lifecycle.Outcome switch
        {
            CheckOutcome.Failed => Check.Failed(LifecycleLineWords.KeyLineRotationLifecycleFailed(rotation.Leaf, rotation.Kid)),
            CheckOutcome.CouldNotCheck => Check.CouldNotCheck(LifecycleLineWords.KeyLineRotationLifecycleCouldNot(rotation.Leaf, rotation.Kid)),
            CheckOutcome.Verified or CheckOutcome.Disputed => keyBinding,
            _ => keyBinding,
        };
    }

    /// <summary>R11.74 (b): the head's tree size when the leaf lies past it and no check failed; otherwise <see langword="null"/>.</summary>
    private static long? PastHead(PostInclusion inclusion, Check signature, Check consistency) =>
        inclusion.PastHeadTreeSize is { } size
        && inclusion.Check.Outcome is not CheckOutcome.Failed
        && signature.Outcome is not CheckOutcome.Failed
        && consistency.Outcome is not CheckOutcome.Failed
            ? size
            : null;

    /// <summary>
    /// R6.52's first check, and the one place the JWKS collapse is closed: a key set this client
    /// could not fetch is reported as unfetched, never as a key that does not exist. Also returns the
    /// served key the signature names, whose <c>curia_log_index</c> is where R6.54's check looks.
    /// </summary>
    private async Task<(Check Check, string? Digest, ForumJwk? SigningKey, string? SignedAs)> SignatureAsync(ProvenancePost post, CancellationToken ct)
    {
        // Canonicalized once, whatever happens to the key set: the digest is a fact about the
        // document this client re-derived, and it stays reportable when the keys do not arrive.
        var unkeyed = SignatureCheck.Verify(post, []);

        // R6.81: a signed envelope that names another author than the attribution is failed before any key is looked up or fetched: it needs no key, so a refused key route,
        // an empty key set and a served key all say the same (the first thing in the function, before the empty-author return, because "names no author" is a could-not-check).
        if (unkeyed.AuthorMismatch || unkeyed.ColumnsDiffer) return (Check.Failed(unkeyed.Detail), unkeyed.PrefixedDigest, null, null);

        var author = post.Provenance.Author;
        if (string.IsNullOrEmpty(author))
            return (Check.CouldNotCheck(
                "the provenance envelope names no author, so no key set can be fetched"), unkeyed.PrefixedDigest, null, null);

        var fetched = await _forum.GetJwksAsync(author, ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var keys, out var refusal))
            return (Check.CouldNotCheck(
                $"the author's key set could not be fetched ({Check.Quote(refusal!.Error.Type)}): {refusal.Summary}. "
                + "This is a fault reaching the keys, not a statement about the signature."), unkeyed.PrefixedDigest, null, null);

        if (keys.IsDefaultOrEmpty)
            return (Check.NoKey($"the Forum published no keys at all for {Check.Quote(author)}. {SignatureCheck.NoKeySuffix}"), unkeyed.PrefixedDigest, null, null);

        // The verdict's own outcome and cause (R11.161): nothing but verified is mapped to failed here, so a key the set does not name is could not be checked and a window this client
        // could not evaluate is too (it was collapsed to failed), while a key the set names and cannot use, or that does not verify, stays failed.
        var verdict = SignatureCheck.Verify(post, keys);
        var signingKey = keys.FirstOrDefault(k => string.Equals(k.Kid, verdict.Kid, StringComparison.Ordinal));
        var check = verdict.Outcome switch
        {
            CheckOutcome.Verified => Check.Verified(verdict.Detail + $" (kid={Check.Quote(verdict.Kid)})"),
            CheckOutcome.CouldNotCheck => verdict.KeyAbsent ? Check.NoKey(verdict.Detail)
                : verdict.TextCause is not TextCause.None ? Check.TextNotCheckable(verdict.Detail)
                : Check.CouldNotCheck(verdict.Detail),
            CheckOutcome.Failed => Check.Failed(verdict.Detail),
            CheckOutcome.Disputed => Check.Failed(verdict.Detail), // a verdict never says disputed (ReadOutcome does); fail closed
            _ => Check.Failed(verdict.Detail),
        };
        return (check, verdict.PrefixedDigest, signingKey, verdict.SignedAsLine);
    }

    /// <summary>
    /// R6.54's check (errata G16): the key that signed the post, as the log records it, found where
    /// the key set says the log binds it, proven under the same signed head as the post, and before
    /// it.
    ///
    /// <para><b>The key set only says where to look.</b> A Forum that names the wrong leaf, or none,
    /// cannot make this pass: the leaf is recomputed from the entry the log serves, proven to the
    /// head this client verified, and the post's signature, as the log holds it, is checked under the
    /// key that leaf carries. What a lying key set can do is make the check impossible, by naming no
    /// leaf, which is reported as could-not-be-checked, or make it fail, by naming a leaf that binds
    /// something else.</para>
    ///
    /// <para><b>Absent is not failed, and this client's absences are its own.</b> It fetches nothing
    /// for this check without a head it verified, since nothing fetched could be proven under one;
    /// and a document the Forum serves that does not parse as its route's is one this client did not
    /// receive, as R6.52's other lines already treat it -- a truncated body and a proxy's page parse
    /// no better than a forgery, and R6.52 exists so that a network fault never reads as an attack.
    /// Everything this client does hold is checked before any absence is reported: the post's own
    /// record before the key set is consulted; each proof held to the signed head before its entry's
    /// type, identity or order is read; and a proof in hand held to the head before its entry's
    /// absence is reported, so a proof the head does not commit to is failed whatever else is
    /// absent.</para>
    /// </summary>
    private async Task<(Check Check, BindingSeen? Seen)> KeyBindingAsync(
        ProvenancePost post, Anchor anchor, PostInclusion inclusion, Check signature, ForumJwk? signingKey, CancellationToken ct)
    {
        var seen = new System.Runtime.CompilerServices.StrongBox<BindingSeen?>();
        var check = await KeyBindingCoreAsync(post, anchor, inclusion, signature, signingKey, seen, ct).ConfigureAwait(false);
        return (check, seen.Value);
    }

    private async Task<Check> KeyBindingCoreAsync(
        ProvenancePost post, Anchor anchor, PostInclusion inclusion, Check signature, ForumJwk? signingKey,
        System.Runtime.CompilerServices.StrongBox<BindingSeen?> seen, CancellationToken ct)
    {
        // No head, or one that did not verify: the inclusion line's verdict, for the same reason.
        if (anchor.Head is not { } head) return anchor.Verdict;

        // The post's author, kid and signature are read from the log's own record of it, which the
        // inclusion check fetched. Where it could not, neither can this check -- unless what the
        // inclusion check did hold already failed, as a proof the head does not commit to does,
        // which fails this check too.
        if (inclusion.Entry is not { } postEntry || inclusion.Proof is not { } postProof)
            return inclusion.Check is { Outcome: CheckOutcome.Failed }
                ? inclusion.Check
                : Check.CouldNotCheck(
                    "the post's own log entry and proof were not in hand under the signed head (the "
                    + "inclusion line says why), and this check reads the post's author, kid and "
                    + "signature from them");

        var record = ActaCheck.PostOfRecord(post, postEntry, postProof, head);
        if (record.Outcome is not CheckOutcome.Verified) return record;

        // No key resolved from the key set at all: say why the binding cannot be looked for, and not
        // that the key set names no leaf, which would describe a key set that may never have arrived.
        if (signingKey is null)
            return Check.CouldNotCheck(signature.Outcome is CheckOutcome.CouldNotCheck
                ? "the author's key set did not arrive, or held no keys (the signature line says which), so the key's binding cannot be looked for"
                : "no key in the author's key set answers to the kid the served signature names (the signature line says why), so the key's binding cannot be looked for");

        // Errata G154 (R6.84): a member present and unreadable is not an absent one, and the key leg takes no index from such a row.
        if (!signingKey.LifecycleUnreadable.IsEmpty)
            return Check.CouldNotCheck(KeyLifecycleWords.KeyLine(signingKey.Kid, signingKey.LifecycleUnreadable));

        if (signingKey.LogIndex is not { } keyIndex)
            return Check.CouldNotCheck(
                "the author's key set names no log leaf for the key this post names, so the key's binding cannot be found (R6.54)");

        var proof = await _forum.GetInclusionProofAsync(keyIndex, head.TreeSize, ct).ConfigureAwait(false);
        if (!proof.TryGetValue(out var keyProof, out var proofRefusal))
            return Check.CouldNotCheck(Invariant(
                $"a proof for the key's binding at leaf {keyIndex} could not be fetched: {proofRefusal!.Summary}"));

        // The proof in hand is held to the head before the entry's absence is reported: a proof the
        // head does not commit to is the Forum contradicting its own head, failed whatever else is
        // absent (R6.54), and the comparison needs nothing the missing entry would supply.
        var entry = await _forum.GetLogEntryAsync(keyIndex, ct).ConfigureAwait(false);
        if (!entry.TryGetValue(out var keyEntry, out var entryRefusal))
            return ActaCheck.HeadCovers(head, keyProof!.TreeSize, keyProof.RootHash) is { Outcome: CheckOutcome.Failed } keyOffHead
                ? keyOffHead
                : Check.CouldNotCheck(Invariant(
                    $"the key's binding entry at leaf {keyIndex} could not be fetched: {entryRefusal!.Summary}"));

        var verdict = ActaCheck.KeyBinding(post, postEntry, postProof, keyEntry!, keyProof!, head);
        seen.Value = verdict.Binding;
        return verdict.Check;
    }

    /// <summary>
    /// R6.54 (add.): whether the key that signed the post was live in its author's lifecycle when the post was
    /// accepted. The key set only says which log indices to fetch; every entry is recomputed, proven under the same
    /// signed head as the post, and folded by <see cref="LifecycleCheck"/>.
    ///
    /// <para><b>What is fetched.</b> Every lifecycle index the key set names that is below the post's, and the first at
    /// or after it that lies under the head, so a link that skips the entry immediately before the post is caught by the
    /// next entry's (spec section 4.8). More than 1,024 before the post is could not be checked, and none of them is
    /// fetched. A key set that lists no lifecycle, or an entry or proof that will not arrive, is could not be checked:
    /// a fault reaching the material, not a statement about the key.</para>
    ///
    /// <para><b>Through the declaration (R6.57).</b> A declaration that disputes a post follows it, so when the key set
    /// names one for the post's key (<c>curia_compromised_log_index</c>, which it does for every kid the declaration
    /// lists) at an index after the post and under the head, every lifecycle index up to and including it is fetched as
    /// well, and the declaration is held to the chain (its link, its cascade) and to the log's key set. Stopping at the
    /// first entry after the post would never reach a declaration that comes after a later rotation. A declaration the
    /// head does not cover is not fetched: the outcome is as of the head this client holds.</para>
    ///
    /// <para><b>The row is a pointer (R6.86, errata G160).</b> Over a result that is still verified, a declaration index the row names at or before the post is fetched and folded; an index the head does not cover,
    /// or one at which no folded declaration names the post's key, is could not be checked, unless the post carries a dispute mark, whose own sentences then stand.</para>
    /// </summary>
    private async Task<Check> LifecycleAsync(ProvenancePost post, Anchor anchor, PostInclusion inclusion, CancellationToken ct)
    {
        // No head, or one that did not verify: the inclusion line's verdict, for the same reason.
        if (anchor.Head is not { } head) return anchor.Verdict;

        if (inclusion.Entry is not { } postEntry || inclusion.Proof is not { } postProof)
            return inclusion.Check is { Outcome: CheckOutcome.Failed }
                ? inclusion.Check
                : Check.CouldNotCheck(
                    "the post's own log entry and proof were not in hand under the signed head (the "
                    + "inclusion line says why), and this check reads the post's author and kid from them");

        var record = ActaCheck.PostOfRecord(post, postEntry, postProof, head);
        if (record.Outcome is not CheckOutcome.Verified) return record;

        var author = post.Provenance.Author;
        var fetched = await _forum.GetKeySetAsync(author, ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var keySet, out var refusal))
            return Check.CouldNotCheck(
                $"the author's key set could not be fetched ({Check.Quote(refusal!.Error.Type)}): {refusal.Summary}. "
                + "This is a fault reaching the lifecycle, not a statement about the key.");

        if (keySet!.Lifecycle is not { IsDefaultOrEmpty: false } published)
            return Check.CouldNotCheck("the Forum's key set lists no lifecycle for the author");

        var logged = ActaCheck.ReadLoggedPost(post, postEntry, postProof.LogIndex).Post;
        var row = logged is null ? null : keySet.Keys.FirstOrDefault(k => string.Equals(k.Kid, logged.Kid, StringComparison.Ordinal));

        // Errata G154 (R6.84): said before the declaration index below is read from a row this client could not read.
        if (row is { LifecycleUnreadable.IsEmpty: false })
            return Check.CouldNotCheck(KeyLifecycleWords.LifecycleLine(row.Kid, row.LifecycleUnreadable));

        var postIndex = postProof.LogIndex;
        var indices = published.Where(i => i < head.TreeSize).Order().ToList();
        var before = indices.Where(i => i < postIndex).ToList();
        if (before.Count > LifecycleCheck.MaxEntriesBeforePost)
            return Check.CouldNotCheck("the author's lifecycle has more than 1,024 entries before the post");

        var wanted = before.ToList();
        if (indices.FirstOrDefault(i => i >= postIndex, -1) is >= 0 and var stop) wanted.Add(stop);

        // R6.57: the declaration the key set names for the post's key, after the post and under the head, and every entry
        // the author's chain holds up to it.
        var declaredAt = row?.CompromisedLogIndex;
        if (declaredAt is { } declaration && declaration > postIndex && declaration < head.TreeSize)
        {
            var through = indices.Where(i => i > postIndex && i <= declaration).ToList();
            if (!through.Contains(declaration)) through.Add(declaration);
            if (through.Count > LifecycleCheck.MaxEntriesBeforePost)
                return Check.CouldNotCheck("the author's lifecycle has more than 1,024 entries between the post and the declaration that names its key");

            wanted = [.. before, .. through.Order()];
        }

        // Each index as often as the Forum's list holds it: the fold refuses a repeat (broken link), so a repeat must reach it.
        var chain = new List<(long At, (LogEntryDocument Entry, InclusionProofDocument Proof) Read)>(wanted.Count);

        var mark = DisputeMark.Of(post.Provenance);
        var markFollowed = false;
        var pending = wanted;
        LifecycleVerdict fold;
        while (true)
        {
            foreach (var index in pending)
            {
                var proof = await _forum.GetInclusionProofAsync(index, head.TreeSize, ct).ConfigureAwait(false);
                if (!proof.TryGetValue(out var proven, out var proofRefusal))
                    return Check.CouldNotCheck(Invariant(
                        $"a proof for the lifecycle entry at leaf {index} could not be fetched: {proofRefusal!.Summary}"));

                var entry = await _forum.GetLogEntryAsync(index, ct).ConfigureAwait(false);
                if (!entry.TryGetValue(out var served, out var entryRefusal))
                    return ActaCheck.HeadCovers(head, proven!.TreeSize, proven.RootHash) is { Outcome: CheckOutcome.Failed } offHead
                        ? offHead
                        : Check.CouldNotCheck(Invariant(
                            $"the lifecycle entry at leaf {index} could not be fetched: {entryRefusal!.Summary}"));

                chain.Add((index, (served!, proven!)));
            }

            // The order asked for, kept by a stable sort, since the entries a followed pointer adds come after the first ones.
            fold = LifecycleCheck.Fold(post, postEntry, [.. chain.OrderBy(c => c.At).Select(c => c.Read)], head, anchor.LogKeys);

            // Both pointers below are followed only over a fold that is verified, so a fold that refused or disputed is never demoted by one.
            if (fold.Check.Outcome is not CheckOutcome.Verified) return fold.Check;

            // Errata G154 (R6.84 (b)): the Forum's mark is a pointer to an entry, never a verdict. It is followed once, first.
            if (!markFollowed && mark is { } marked && marked > postIndex && marked < head.TreeSize)
            {
                markFollowed = true;
                var reach = indices.Where(i => i > postIndex && i <= marked).ToList();
                if (!reach.Contains(marked)) reach.Add(marked);
                var inHand = chain.Select(c => c.At).ToHashSet();
                pending = reach.Where(i => !inHand.Contains(i)).Order().ToList();
                if (pending.Count > 0 && reach.Count <= LifecycleCheck.MaxEntriesBeforePost) continue;
            }

            // Errata G160 (R6.86): the declaration index the key's row names is a pointer too. At or before the post nothing above has read it unless the Forum's list holds it.
            if (declaredAt is { } earlier && earlier <= postIndex && earlier < head.TreeSize && chain.All(c => c.At != earlier))
            {
                pending = [earlier];
                continue;
            }

            break;
        }

        // A marked post's two sentences are the mark's (FollowTheMark).
        if (mark is not null || declaredAt is not { } named) return fold.Check;
        if (named >= head.TreeSize) return Check.CouldNotCheck(LifecycleLineWords.RowPastHead(named, head.TreeSize));
        return fold.DeclaredAt.Contains(named) ? fold.Check : Check.CouldNotCheck(LifecycleLineWords.RowNotBacked(named));
    }

    /// <summary>
    /// The signed head to anchor against, with its signature checked here rather than taken from the
    /// response's <c>signature_valid</c> -- which is the Forum re-verifying itself.
    /// </summary>
    private async Task<Anchor> AnchorAsync(CancellationToken ct)
    {
        var fetched = await _forum.GetLogHeadAsync(ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var head, out var refusal))
        {
            return new Anchor(null, Check.CouldNotCheck(refusal!.Kind is RefusalKind.NotFound
                ? "this log has published no signed head yet, so there is nothing to anchor a proof "
                  + "to. The Forum holds no log key (R11.7); an operator publishes heads with "
                  + "'curia-operator sign-head'."
                : $"the signed head could not be fetched: {refusal.Summary}"));
        }

        var keys = await _forum.GetLogJwksAsync(ct).ConfigureAwait(false);
        if (!keys.TryGetValue(out var published, out var keysRefusal))
            return new Anchor(null, Check.CouldNotCheck($"the log's key set could not be fetched: {keysRefusal!.Summary}"));

        var verified = ActaCheck.HeadSignature(head!, published!.Keys);
        return new Anchor(verified.Outcome is CheckOutcome.Verified ? head : null, verified, published);
    }

    /// <summary>
    /// R6.52's second check. The proof is re-requested against the head's own size when the one the
    /// post carried is against a different one -- which is the normal case rather than an anomaly:
    /// a post accepted since the operator last signed gets a proof against the whole log, with
    /// <c>head_signed: false</c>, and treating that as a failure would report an attack every time a
    /// signing schedule fell behind.
    /// </summary>
    private async Task<PostInclusion> InclusionAsync(ProvenancePost post, Anchor anchor, DateTimeOffset began, CancellationToken ct)
    {
        if (post.LogIndex is not { } logIndex || post.InclusionProof is null)
            return new(Check.CouldNotCheck(
                "this Forum served the post with no log index or no inclusion proof, so there is "
                + "nothing to check it against"));

        // A head that FAILED to verify is a failure of this check, not an absence of it. Something
        // signed that head and it was not this log's published key, which is a claim about the
        // material rather than about this client's reach -- and reporting it as "could not be
        // checked" would under-report an attack, the same collapse R6.52 forbids running the other
        // way. Only a head that could not be reached, or a log with none, is an absence.
        if (anchor.Head is not { } head) return new(anchor.Verdict);

        if (logIndex >= head.TreeSize)
            return new(
                Check.CouldNotCheck(
                    Invariant($"leaf {logIndex} is not covered by the signed head at tree size {head.TreeSize}.")
                    // R11.94: when that head was signed, from its own signed timestamp, between the first sentence and the second.
                    + " " + HeadSignedWords.InclusionSentence(head.Timestamp, began)
                    + " The Forum served this post at that leaf and no published head commits to it yet. A later head will,"
                    + " once the operator signs one with 'curia-operator sign-head'; verify again then. " + HeadSignedWords.WaitFacts),
                PastHeadTreeSize: head.TreeSize,
                PastHeadTimestamp: head.Timestamp);

        var proof = post.InclusionProof;
        if (proof.TreeSize != head.TreeSize)
        {
            var reproven = await _forum.GetInclusionProofAsync(logIndex, head.TreeSize, ct).ConfigureAwait(false);
            if (!reproven.TryGetValue(out var against, out var refusal))
                return new(Check.CouldNotCheck(Invariant(
                    $"the post's proof is against tree size {proof.TreeSize} and the signed head covers {head.TreeSize}; a proof against the head's size could not be fetched: {refusal!.Summary}")));

            proof = against;
        }

        // The proof in hand, at the head's size, is held to the head before the entry's absence is
        // reported, as R6.54 holds the key's: a root the head does not sign is failed whatever else
        // is absent.
        var entry = await _forum.GetLogEntryAsync(logIndex, ct).ConfigureAwait(false);
        if (!entry.TryGetValue(out var leaf, out var entryRefusal))
            return ActaCheck.HeadCovers(head, proof!.TreeSize, proof.RootHash) is { Outcome: CheckOutcome.Failed } postOffHead
                ? new(postOffHead)
                : new(Check.CouldNotCheck(
                    $"the log entry the leaf is computed from could not be fetched: {entryRefusal!.Summary}"));

        // Handed on whatever the verdict: R6.54's check reads the post from this entry, and derives
        // this verdict again before it reads anything else.
        var included = ActaCheck.Inclusion(leaf!, proof!, post);
        if (included.Outcome is not CheckOutcome.Verified) return new(included, leaf, proof);

        var covers = ActaCheck.HeadCovers(head, proof!.TreeSize, proof.RootHash);
        return new(covers.Outcome is CheckOutcome.Verified
            ? Check.Verified($"{included.Detail}, and {covers.Detail}")
            : covers, leaf, proof);
    }

    /// <summary>
    /// R6.53's third check, and the only one that can detect a fork.
    ///
    /// <para><b>The retained head is replaced only after a proof verifies</b>, and never after one
    /// fails: the retained head is the only evidence that the log equivocated, and refreshing on the
    /// failure is how a client that detected a fork forgets it.</para>
    ///
    /// <para><b>A served head older than the retained one is not automatically an attack.</b> A
    /// replica can lag. So the proof is requested in the direction it exists -- from the smaller
    /// size to the larger -- and a log that still extends the older head is consistent, merely
    /// stale, and the retained head stands.</para>
    ///
    /// <para><b>Under one lock, from the read to the write (R6.53 (add.)).</b> Taken before the
    /// retained head is read and released after it is replaced or left alone, so two verifications
    /// sharing one retained head cannot both read 10 and the slower write 15 over 20. Held across the
    /// fetch, not only the write: a compare-and-swap at write time would refuse 15 over 20 and still
    /// report 10 to 15 verified without comparing 15 with 20. A lock not taken is could not be
    /// checked, and nothing is read, compared or written.</para>
    /// </summary>
    private async Task<Check> ConsistencyAsync(Anchor anchor, CancellationToken ct)
    {
        if (anchor.Head is not { } head) return anchor.Verdict;

        // R11.74 (a): taken before the lock is waited for, so a head a sibling stores while this call waits is visibly stored after it began.
        var began = _time.GetUtcNow();

        var locked = await _heads.LockAsync(_forum.Forum, _lockWait, _time, ct).ConfigureAwait(false);
        if (!locked.TryGetValue(out var held, out var unlocked))
            return Check.CouldNotCheck(
                $"{unlocked!.Detail ?? unlocked.Title}; nothing was compared and the retained head is unchanged (R6.53)");

        try
        {
            return await CompareAndRetainAsync(head, anchor.LogKeys?.Keys ?? default, began, ct).ConfigureAwait(false);
        }
        finally
        {
            held!.Dispose();
        }
    }

    /// <summary>
    /// <see cref="ConsistencyAsync"/>'s read, fetch, compare and replace, which run only under the
    /// retained head's lock.
    /// </summary>
    private async Task<Check> CompareAndRetainAsync(SignedHeadDocument head, ImmutableArray<LogJwk> keys, DateTimeOffset began, CancellationToken ct)
    {
        // A head this client cannot read is not the same as one it never had. R6.53 permits
        // replacing a retained head only after a consistency proof verifies, and a file that is
        // present and unreadable may be a retained head an attacker has damaged -- overwriting it
        // is precisely the "client that detected a fork forgets it" outcome, arrived at through
        // corruption rather than through a failed proof. So only the absence of a file is a first
        // read; anything else is reported and the file is left alone.
        if (_heads.State(_forum.Forum) is HeadStore.RetainedHead.Unreadable)
            return Check.CouldNotCheck(
                $"a head is retained for {Check.Quote(HeadStore.Origin(_forum.Forum))} and could "
                + "not be read. It is left exactly as it is: replacing it would discard the only "
                + "evidence this client has of what the log looked like before (R6.53). Inspect "
                + $"{Check.Quote(_heads.DirectoryFor(_forum.Forum))} by hand.");

        var retainedHead = _heads.ReadRetained(_forum.Forum);
        var retained = retainedHead?.Head;
        if (retained is null)
        {
            _heads.Write(_forum.Forum, head, _time.GetUtcNow());
            return Check.FirstRetained(Invariant(
                $"this client had retained no earlier head for {Check.Quote(HeadStore.Origin(_forum.Forum))}, so there was nothing to compare against. The head at tree size {head.TreeSize} is now retained, and the next verification will check the log against it (R6.53)."));
        }

        // R6.61: the retained head is verified by the check that verified the served head, under the key set that did, before anything about it is compared. A file that does not verify is evidence of
        // nothing: could not be checked, nothing compared, the file left exactly as it is.
        var retainedAt = retainedHead!.Value.RetainedAt;
        if (ActaCheck.HeadSignature(retained, keys).Outcome is not CheckOutcome.Verified)
            return RetainedHeadCheck.NotUsable(retained, retainedAt, keys, _heads.DirectoryFor(_forum.Forum));

        if (retained.TreeSize == head.TreeSize)
        {
            return string.Equals(retained.RootHash, head.RootHash, StringComparison.Ordinal)
                ? Check.Verified(Invariant(
                    $"the served head equals the head this client {RetainedWords(retainedAt, began, head.TreeSize)}; no earlier tree was extended, so this shows the Forum has not changed this head, not that the log has grown consistently since"))
                : RetainedHeadCheck.FailedEqualSizes(retained, retainedAt, head);
        }

        // The proof runs from the smaller tree to the larger; which head that is, is worked out here and never printed as a label.
        var (smallerSize, largerSize) = retained.TreeSize < head.TreeSize ? (retained.TreeSize, head.TreeSize) : (head.TreeSize, retained.TreeSize);

        var fetched = await _forum.GetConsistencyProofAsync(smallerSize, largerSize, ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var proof, out var refusal))
            return Check.CouldNotCheck(Invariant(
                $"a consistency proof from {smallerSize} to {largerSize} could not be fetched: {refusal!.Summary}. The retained head is kept."));

        var consistent = ActaCheck.Consistency(retained, head, proof!, retainedAt);
        if (consistent.Outcome is not CheckOutcome.Verified) return consistent;

        if (retained.TreeSize < head.TreeSize)
        {
            _heads.Write(_forum.Forum, head, _time.GetUtcNow());
            return Check.Verified(consistent.Detail + "; the newer head is now the retained one");
        }

        return consistent;
    }

    /// <summary>
    /// R11.74 words (errata G53): when the retained head was stored, against the instant this check began. Three forms by the two instants only, never by whether the
    /// lock was waited for, and <c>NOT STATED</c> for a file that records no instant.
    /// </summary>
    private static string RetainedWords(DateTimeOffset? retainedAt, DateTimeOffset began, long treeSize)
    {
        if (retainedAt is not { } stored)
            return Invariant($"retained at NOT STATED (the retained file records no instant; tree size {treeSize}, same root)");

        var instant = stored.UtcDateTime.ToString(HeadStore.InstantFormat, CultureInfo.InvariantCulture);
        var before = began - stored;
        var when = before < TimeSpan.Zero
            ? "after this check began, by another check of this client"
            : before < TimeSpan.FromSeconds(1)
                ? "less than a second before this check began, so a check of this client's that ran just before may have stored it"
                : Invariant($"{(long)before.TotalSeconds} s before this check began");

        return Invariant($"retained at {instant} ({when}; tree size {treeSize}, same root)");
    }

    /// <summary>
    /// Invariant formatting for the numbers in these messages. Sizes and indices are the same digits
    /// in every culture, but CS-9's sibling rule applies: the formatting is stated rather than
    /// inherited from whatever the host happens to be running under.
    /// </summary>
    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    /// <summary>The head a proof will be anchored to, and why there is none when there is none.</summary>
    private readonly record struct Anchor(SignedHeadDocument? Head, Check Verdict, LogKeySet? LogKeys = null);

    /// <summary>R6.52's second check, and the post's own entry and proof it ran over, when it had both.</summary>
    private readonly record struct PostInclusion(
        Check Check, LogEntryDocument? Entry = null, InclusionProofDocument? Proof = null, long? PastHeadTreeSize = null, string? PastHeadTimestamp = null);
}
