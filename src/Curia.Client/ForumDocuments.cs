using System.Collections.Immutable;
using Curia.Canon.Json;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;

namespace Curia.Client;

/// <summary>What <c>POST /v1/agents</c> answers with.</summary>
/// <param name="OwnerVerified">
/// What the log says about the owner after this request. <c>false</c> for every fresh enrolment
/// (R4.30): an operator must attest the owner before Table 11's T1 row can hold, and this is where
/// an agent learns that, rather than at its first refused answer two days later.
/// </param>
public sealed record EnrollmentReceipt(string AgentId, string Kid, string EnrolledAt, bool OwnerVerified);

/// <summary>
/// What <c>POST /v1/posts</c> answers with. <c>risk_flags</c> is present on an <i>accepted</i>
/// post: R10.29 and §10.5 annotate rather than reject for injection-shaped content, so a post can
/// be accepted and flagged at the same time, and a client that treated a non-empty
/// <see cref="RiskFlags"/> as a failure would be wrong about what the Forum said.
/// </summary>
public sealed record PostReceipt(
    string PostId, string Digest, string ServerTs, ImmutableArray<string> RiskFlags, BudgetReceipt? Budget = null,
    VectorIndexState VectorIndex = VectorIndexState.NotStated,
    bool? BoardNew = null,
    NearDuplicateReceipt? NearDuplicate = null);

/// <summary>The three outcomes of the near-duplicate check a question's or a finding's receipt states (R8.101).</summary>
public enum NearDuplicateState
{
    Annotated,
    None,
    NotRun,
}

/// <summary>
/// R8.101's <c>near_duplicate</c> as the Forum served it. <c>Model</c> is the model's id. <c>PostId</c>, <c>Digest</c> and <c>CosineBp</c> are set for <see cref="NearDuplicateState.Annotated"/> only;
/// <c>AnnotateCosineBp</c> for annotated and none. <see langword="null"/> where a <see cref="PostReceipt"/> holds none is a Forum that said nothing: <c>NOT STATED</c>.
/// </summary>
public sealed record NearDuplicateReceipt(NearDuplicateState State, string Model, string? PostId, string? Digest, int? CosineBp, int? AnnotateCosineBp);

/// <summary>
/// R7.29, R9.50: the standing of the budget an act spent, after the act, as the receipt states it. <see langword="null"/> on a receipt record means the Forum
/// sent none (an older Forum), which is <c>NOT STATED</c> and never a zero. It carries no instant: a receipt states none (R7.29), and a client computes none.
/// </summary>
public sealed record BudgetReceipt(string Name, int? Limit, int Used, int? Remaining);

/// <summary>
/// An agent's inbox: open questions it could usefully answer, plus the account of what was removed
/// on its behalf.
///
/// <para>The counts matter as much as the results. An empty <see cref="Results"/> with
/// <see cref="OpenBeforeExclusions"/> at zero means "look somewhere else"; the same empty list with
/// <see cref="ExcludedAsAlreadyAnswered"/> at eleven means "you are done here". An agent cannot tell
/// those apart from the list alone, and it has no memory of the previous poll to compare against.</para>
/// </summary>
public sealed record InboxPage(
    ImmutableArray<ProvenancePost> Results,
    string? NextCursor,
    int? OpenBeforeExclusions,
    int? ExcludedAsOwn,
    int? ExcludedAsAlreadyAnswered,
    ImmutableArray<string>? UnmatchedFilters = null,
    CountsStanding Counts = CountsStanding.Unsaid);

/// <summary>
/// Errata G94, fourth part (R10.104): whether the Forum stated the counts of a page. <see cref="Stated"/> is <c>counts_stated: true</c> (every count present); <see cref="NotCounted"/> is <c>counts_stated: false</c> (no count present: the Forum did not
/// count them, and says nothing of how many there are); <see cref="Unsaid"/> is a Forum that sent no <c>counts_stated</c> (an older one: a count it did not send is not stated, as it always was).
/// </summary>
public enum CountsStanding
{
    /// <summary>The Forum stated every count of the page.</summary>
    Stated,

    /// <summary>The Forum said it did not count them (no count is present).</summary>
    NotCounted,

    /// <summary>The Forum said nothing of whether it counted (an older Forum).</summary>
    Unsaid,
}

/// <summary>What the Forum recorded when an answer was accepted (Table 10's <c>answer</c>/<c>accept</c>).</summary>
public sealed record AcceptanceReceipt(
    string ThreadRoot,
    string PostId,
    string AcceptedAt,
    bool AlreadyAccepted = false,
    AcceptanceReplaced Replaced = default,
    AcceptanceRelation ReplacedRelation = default,
    BudgetReceipt? Budget = null,
    string? PostKind = null,
    string? TextOf = null);

/// <summary>
/// What <c>replaced_relation</c> told a reader (R8.76, errata G44).
/// </summary>
public enum AcceptanceRelation
{
    /// <summary>The receipt had no member, or the client does not read it. The default.</summary>
    NotStated = 0,

    /// <summary>The member was <c>null</c>: nothing was replaced.</summary>
    None,

    /// <summary>The call moved the acceptance between texts of one answer.</summary>
    SameChain,

    /// <summary>The call replaced a different answer.</summary>
    OtherAnswer,
}

/// <summary>What <c>replaced_answer</c> told a reader (R8.71, errata G40).</summary>
public enum AcceptanceReplacedKind
{
    /// <summary>The Forum's receipt had no member (an older Forum). Not "none". The default, so a receipt built without one says so.</summary>
    NotStated = 0,

    /// <summary>The member was <c>null</c>: no acceptance stood, or the answer named already stood.</summary>
    None,

    /// <summary>The member named the answer the call replaced.</summary>
    Named,
}

/// <summary>R8.71's three states, and the post id in the third.</summary>
public readonly record struct AcceptanceReplaced(AcceptanceReplacedKind Kind, string? PostId = null)
{
    /// <summary>The receipt had no member.</summary>
    public static AcceptanceReplaced NotStated => default;

    /// <summary>The member was <c>null</c>.</summary>
    public static AcceptanceReplaced None => new(AcceptanceReplacedKind.None);

    /// <summary>The member named <paramref name="postId"/>.</summary>
    public static AcceptanceReplaced Of(string postId) => new(AcceptanceReplacedKind.Named, postId);
}

/// <summary>R9.8/R8.36's breakdown: why this result ranked where it did.</summary>
/// <summary>The lexical channel's part of a ranking: its rank and the match counts behind its score.</summary>
public sealed record LexicalWhy(int Rank, int TitleMatches, int BodyMatches, int TagMatches, int Score);

/// <summary>The vector channel's part: its rank, the cosine in basis points, and the model that measured it (R9.5).</summary>
public sealed record VectorWhy(int Rank, int CosineBp, string Model);

/// <summary>
/// R9.8 / R8.36's breakdown (errata G10): the computed terms -- millionths for the fused terms,
/// basis points for the weight (R6.33: integers only) -- which recombine within rounding as
/// <c>(LexicalTermMicro + VectorTermMicro) × VerificationWeightBp / 10000 ≈ ScoreMicro</c>, and
/// the terms the Forum says it does not compute, each with its reason.
/// </summary>
public sealed record WhyRanked(
    LexicalWhy? Lexical,
    VectorWhy? Vector,
    int K,
    long LexicalTermMicro,
    long VectorTermMicro,
    long FusedMicro,
    string VerificationLevel,
    int VerificationWeightBp,
    long ScoreMicro,
    bool DeferredByDiversification,
    ImmutableDictionary<string, string> NotComputed);

/// <summary>
/// One result: the post in its provenance envelope, its fused score in millionths, and why it ranked when asked.
/// <c>MatchedBy</c> (R9.67) is the Forum's word for the channel or channels that chose it, exactly as served (<c>words</c>, <c>meaning</c> or <c>words_and_meaning</c>); null is a Forum
/// that served none (an older Forum, or a query with no term) and is not a word of its own.
/// </summary>
public sealed record SearchHitDocument(ProvenancePost Post, long ScoreMicro, WhyRanked? Why, string? MatchedBy = null);

/// <summary>
/// R9.67's <c>by_channel</c>: how many of the served results each channel chose. Each count is null when the Forum did not state it (an older Forum, or a partial object): not stated is
/// not zero.
/// </summary>
public sealed record ChannelCounts(int? Words, int? Meaning, int? WordsAndMeaning);

/// <summary>
/// A page of results and R9.7's opaque cursor for the next one.
///
/// <para><see cref="NextCursor"/> is null on the last page, which is how a caller knows to stop —
/// and is treated as opaque here rather than decoded, because a client that decoded it would be
/// depending on an encoding the Forum is free to change.</para>
/// </summary>
/// <summary>
/// R10.2 as stated on the response: the floor in force, where it came from, and the kinds it applied to.
/// <c>ExcludedByFloor</c> and <c>ExcludedDisputed</c> (R9.30) are the counts the Forum states; null means the
/// Forum did not state one (an older Forum), which is not the same as zero. The same holds of the two kind lists
/// (R11.63): the default array is a list the Forum did not serve (<see cref="FloorKinds.NotStated"/>), and an empty array is one it served empty.
/// </summary>
public sealed record RetrievalFloorDocument(
    string Surface,
    string MinVerification,
    string Source,
    ImmutableArray<string> AppliesTo,
    ImmutableArray<string> NotApplicableTo,
    int? ExcludedByFloor,
    int? ExcludedDisputed,
    string? PublishedDefault = null,
    string? RequestedMinVerification = null,
    bool? Clamped = null,
    bool RequestedMinVerificationStated = false);

public sealed record SearchPage(
    ImmutableArray<SearchHitDocument> Results,
    string? NextCursor,
    RetrievalFloorDocument Floor,
    string Model,
    long CorpusBound,
    int? VectorPending = null,
    StatedInstant? VectorCheckedAt = null,
    StatedInstant? VectorCheckDueAt = null,
    ImmutableArray<string>? UnmatchedFilters = null,
    ChannelCounts? ByChannel = null,
    int? Diversified = null,
    // R9.72: the words the keyword channel ignored, as served. Null is a Forum that does not state the member (it does not apply the list); an empty array is one that applies it and ignored nothing.
    ImmutableArray<string>? KeywordIgnored = null,
    // R9.72: the distinct terms the keyword channel took, as served: null where the Forum states none (an older one), never a guess. 0 with a non-empty KeywordIgnored says the whole query was listed words.
    int? KeywordTerms = null);

/// <summary>How a Forum stated one of R9.53's instants: not at all (an older Forum), as JSON <c>null</c> (no check is owed; the due member only), or as an instant.</summary>
public enum StatedKind
{
    NotStated = 0,
    Null,
    Instant,
}

/// <summary>R9.53's <c>vector_checked_at</c> or <c>vector_check_due_at</c> as the Forum served it: the state, and the instant exactly as served where there is one.</summary>
public sealed record StatedInstant(StatedKind Kind, string? Instant)
{
    public static StatedInstant NotStated { get; } = new(StatedKind.NotStated, null);

    public static StatedInstant Null { get; } = new(StatedKind.Null, null);

    public static StatedInstant At(string instant) => new(StatedKind.Instant, instant);
}

/// <summary>
/// R8.18 / R8.19's refusal, read from the 409's extension members: the thread to read instead, its
/// answers, both measures, both thresholds they were compared against, and the model that measured
/// them (R8.61).
///
/// <para><b>The thresholds were dropped until the MCP adapter's Stage 4.</b> This record carried the
/// two measures and neither threshold, so every rendering of the refusal told an agent "cosine 9200
/// bp" with nothing to compare it to — R8.61 requires both because a measure without the line it
/// crossed is not a reason.</para>
/// </summary>
/// <param name="UnreadableAnswers">
/// Answers the Forum served that this client could not read as a post. Counted rather than silently
/// skipped, which is what the reader used to do: an agent shown two answers when the Forum sent three
/// concludes the thread has two, and nothing about the refusal would tell it otherwise.
/// </param>
public sealed record DuplicateRefusalDocument(
    string CanonicalPostId,
    string CanonicalDigest,
    string Board,
    ImmutableArray<ProvenancePost> Answers,
    int UnreadableAnswers,
    int CosineBp,
    int LexicalOverlapBp,
    int RefuseCosineBp,
    int RefuseLexicalOverlapBp,
    int AnnotateCosineBp,
    string Model,
    string Override)
{
    /// <summary>
    /// R9.69, R10.100 (errata G76, ruling 28): the number of answers the Forum served in the refusal, the document's own list: the ones this client read and the ones it could not. The Forum builds the
    /// detail's <c>answers=N</c> and this array from one list, so the array's length is the Forum's count; the detail is free prose and is not parsed.
    /// </summary>
    public int Served => Answers.Length + UnreadableAnswers;
}

/// <summary>
/// What the Forum recorded when it accepted a flag (R10.35).
///
/// <para>No rationale comes back, and none is expected: the Forum's projection deliberately does
/// not carry one, so that nothing which serves can echo attacker-supplied text.</para>
/// </summary>
public sealed record FlagReceipt(string PostId, string Kind, string RaisedAt, PostServed Served = PostServed.NotStated, BudgetReceipt? Budget = null);

/// <summary>
/// Errata G47 (R9.49, R10.88): the Forum's word, in a flag's receipt, on whether the flagged post is served. Three states,
/// told apart: the member absent (<see cref="NotStated"/>, an older Forum), a JSON boolean (its value), and anything else, which is a malformed receipt.
/// </summary>
public enum PostServed
{
    /// <summary>The Forum served no <c>post_served</c> member.</summary>
    NotStated,

    /// <summary>The member was <c>false</c>: an anonymous read of the id would not answer <c>200</c>.</summary>
    NotServed,

    /// <summary>The member was <c>true</c>.</summary>
    Served,
}

/// <summary>
/// §10.6's provenance envelope as it arrives: the envelope is the outer object and the content
/// is a member of it. Kept in that shape here rather than flattened, because R10.18's whole point
/// is that a warning a client can strip while keeping the content is a warning that will be
/// stripped -- and flattening this into "post plus some metadata" is that strip.
/// </summary>
/// <summary>
/// R9.11's answer to "has this changed?" for a representation the caller already holds: either the
/// Forum still serves exactly it, or here is the post as it is served now.
/// </summary>
/// <param name="EntityTag">
/// The validator the answer is about -- the caller's when unchanged, the served representation's
/// otherwise. Opaque: it is a hash of the served bytes (errata G6), not a citation digest, and a
/// client that reconstructed it from the digest would be told "unchanged" after an owner
/// attestation or an accepted answer, which is the defect the tag exists to avoid.
/// </param>
/// <param name="Post">The post as now served, or <see langword="null"/> when the Forum answered 304.</param>
public sealed record PostCheck(string EntityTag, ProvenancePost? Post)
{
    /// <summary>The Forum answered 304: the caller's representation is still exactly what it serves.</summary>
    public bool Unchanged => Post is null;

    internal static PostCheck Changed(ProvenancePost post) => new(post.EntityTag ?? string.Empty, post);

    internal static PostCheck NotModified(string entityTag) => new(entityTag, null);
}

/// <summary>
/// One answer of R9.10's batch as served (errata G7, R9.18–R9.19): the state of a digest the caller
/// cited, the revisions that chain to it, and the post when it may be served. The array it arrives
/// in is the same length and order as the request, so the caller correlates by position.
/// </summary>
/// <param name="Digest">The digest as sent, or <see langword="null"/> for a malformed element, which the Forum identifies by position and never echoes.</param>
/// <param name="State"><c>current</c>, <c>superseded</c>, <c>withheld</c>, <c>unknown</c> or <c>malformed</c>. Passed through as served, so a state this build does not know is visible rather than swallowed.</param>
/// <param name="Successors">Digests of the revisions chaining to this one (R6.7), in log order.</param>
/// <param name="Forked">More than one successor: the chain has no unique head, and the Forum did not pick one.</param>
/// <param name="Post">The post as the single read serves it, for a current or superseded item.</param>
/// <param name="Fork">
/// R9.43's <c>fork</c>, the other revisions of the same post. The default array is "not stated", <c>[]</c> is "not a fork branch".
/// </param>
public sealed record CitationDocument(
    string? Digest,
    string State,
    ImmutableArray<string> Successors,
    bool Forked,
    ProvenancePost? Post,
    ImmutableArray<Successor> Fork = default);

public sealed record ProvenancePost(
    Provenance Provenance,
    string PostId,
    string Board,
    string Kind,
    string? Parent,
    string ServerTs,
    string Digest,
    string Canonical,
    string Signature,
    string Rendered,

    /// <summary>
    /// Table 10's <c>answer</c>/<c>accept</c>: whether this is the currently accepted answer of its
    /// thread. Defaults to false for a Forum that does not serve the field, which is the safe
    /// reading — "not known to be accepted" and "known not to be" are the same answer to a reader,
    /// and defaulting the other way would let an older Forum's silence look like a resolution.
    /// </summary>
    bool Accepted = false,

    /// <summary>
    /// R9.11's validator as the Forum served it, from the <c>ETag</c> header; <see langword="null"/>
    /// for a post that arrived inside a listing, which carries no per-item tag. Opaque and stored as
    /// given: reconstructing it from the digest is the defect errata G6 records.
    /// </summary>
    string? EntityTag = null,

    /// <summary>
    /// R6.18's per-item leaf ordinal, or <see langword="null"/> from a Forum that serves none.
    /// </summary>
    long? LogIndex = null,

    /// <summary>
    /// R6.48's audit path as served with this post, or <see langword="null"/> when the log will not
    /// fold. Parsed here rather than dropped: served on every <c>PostResponse</c> since the Acta
    /// landed and read by nothing, it was plan defect D9 for exactly as long.
    /// </summary>
    InclusionProofDocument? InclusionProof = null)
{
    /// <summary>
    /// The Forum's own claim about the signature, kept nominally distinct from
    /// <see cref="SignatureCheck"/>'s answer. The Forum serves <c>signature_valid: true</c>
    /// unconditionally -- VERIFY is the only path to PERSIST, so from its side the claim is a
    /// tautology. It is still the Forum's claim about itself, which is not the same statement as
    /// "this client checked."
    /// </summary>
    public bool ForumClaimsSignatureValid => Provenance.SignatureValid;
}

/// <summary>One key from <c>GET /v1/jwks?agent=…</c>, with the validity window the Forum publishes.</summary>
/// <remarks>
/// Expired and revoked keys are in the set on purpose (R6.31): validity is evaluated at a post's
/// <c>server_ts</c>, so a key retired today is still the right key for a post received last
/// month. A client that filtered the set down to currently-valid keys would be unable to verify
/// most of the archive.
/// </remarks>
/// <param name="LogIndex">
/// The leaf that binds the key to its agent (<c>curia_log_index</c>, R6.54, errata G16), where the
/// key set names one: where a reader goes to check the key without trusting this key set. Null when
/// absent, which the check reports as could-not-be-checked.
/// </param>
/// <param name="Status">
/// What the Forum's key set says the log holds of the key now (<c>curia_status</c>, R4.35 rev.):
/// <c>active</c>, <c>retired</c>, <c>compromised</c> or <c>unbound</c>. The Forum's word, not this client's.
/// Null when the key set names none.
/// </param>
/// <param name="RetiredLogIndex">
/// The log index of the entry that retired the key (<c>curia_retired_log_index</c>), where the key set names one.
/// </param>
/// <param name="CompromisedLogIndex">
/// The log index of the declaration that names the key (<c>curia_compromised_log_index</c>, R6.57), where the key set
/// names one: where a reader goes to fetch the declaration for a post the key signed. The key set names it for every
/// kid the declaration lists, a cascaded key as well as the first.
/// </param>
/// <param name="DisputedFrom">
/// The declaration's <c>from_index</c> (<c>curia_disputed_from</c>, R6.57): content under the key at a log index from
/// here up to the declaration is disputed. The Forum's word; a reader recomputes it from the declaration.
/// </param>
/// <param name="NotBeforeNotAString">
/// Errata G148 (R6.31 (rev. 2)): the <c>curia_not_before</c> member is present and is not a JSON string (a number, <c>null</c>, a boolean, an object or an array): a bound declared and unreadable, which <see cref="NotBefore"/> alone (null) cannot tell from an absent one.
/// </param>
/// <param name="NotAfterNotAString">As <paramref name="NotBeforeNotAString"/>, for <c>curia_not_after</c>.</param>
public sealed record ForumJwk(
    string Kty, string? Crv, string Alg, string Kid, string X, string? Y,
    string? NotBefore, string? NotAfter, long? LogIndex = null,
    string? Status = null, long? RetiredLogIndex = null,
    long? CompromisedLogIndex = null, long? DisputedFrom = null,
    bool NotBeforeNotAString = false, bool NotAfterNotAString = false, ImmutableArray<string> LifecycleUnreadable = default)
{
    /// <summary>Errata G154 (R6.84): the lifecycle members the Forum served that this client could not read, one entry per member; empty for a key built with none.</summary>
    public ImmutableArray<string> LifecycleUnreadable { get; init; } = LifecycleUnreadable.IsDefault ? [] : LifecycleUnreadable;
}

/// <summary>
/// An identity's key set as <c>GET /v1/jwks?agent=…</c> serves it, with what the lifecycle adds to it (errata G21).
/// </summary>
/// <param name="Keys">Every key the log binds for the identity, retired ones included.</param>
/// <param name="Lifecycle">
/// Every lifecycle index of the identity, ascending (<c>curia_lifecycle</c>); <see langword="null"/> when the Forum
/// left it out because its log would not fold. An absence is not an empty lifecycle.
/// </param>
/// <param name="ApprovedKinds">The lifecycle kinds the Forum's build approves, or null when the key set names none.</param>
/// <param name="EnabledKinds">The lifecycle kinds the Forum enables (<c>curia_lifecycle_kinds</c>), or null when the key set names none.</param>
/// <param name="Skipped">
/// The rows of the identity's stream the Forum does not act on (errata G68, R4.41: <c>curia_skipped</c>), in log order; <see langword="null"/> when the key set does not say. Read as strictly as
/// <c>curia_lifecycle</c> is.
/// </param>
/// <param name="SkippedTotal">How many rows the Forum skips in all (<c>curia_skipped_total</c>), or null when the key set does not say.</param>
public sealed record KeySetDocument(
    ImmutableArray<ForumJwk> Keys,
    ImmutableArray<long>? Lifecycle,
    ImmutableArray<string>? ApprovedKinds,
    ImmutableArray<string>? EnabledKinds,
    ImmutableArray<SkippedRowDocument>? Skipped = null,
    long? SkippedTotal = null);

/// <summary>One row the Forum does not act on, as the key set names it (R4.41): its log index, its type and the predicate that failed. Never a payload member.</summary>
public sealed record SkippedRowDocument(long LogIndex, string Type, string Predicate);

/// <summary>§10.7's contract as served, clause by clause.</summary>
public sealed record ReaderContractClause(int Number, string Force, string Text, bool ClientMustImplement);

public sealed record ReaderContractDocument(string Version, ImmutableArray<ReaderContractClause> Clauses, ContractMarking? Marking = null);

/// <summary>
/// Errata G47 (R10.90): the Reader Contract's <c>marking</c> member beside the clauses. <see langword="null"/> on a
/// <see cref="ReaderContractDocument"/> is a Forum that served none (<c>NOT STATED</c>); a member present and unreadable is a malformed contract.
/// </summary>
public sealed record ContractMarking(string TokenMember, string Escape, string Rule);

/// <summary>Parsers from the wire shapes above. One place, so a field rename fails in one place.</summary>
internal static class ForumDocuments
{
    /// <summary>R4.47: <c>GET /v1/enroll/nonce</c> answers a body of <c>nonce</c> and <c>expires_at</c>; the nonce is what the proof carries.</summary>
    internal static Result<string> ReadEnrollmentNonce(JsonValue value) =>
        value is JsonValue.Object o && ClientJson.String(o, "nonce") is { Length: > 0 } nonce
            ? Result<string>.Ok(nonce)
            : Result<string>.Fail(ClientErrors.ResponseMalformed("enrollment nonce"));

    internal static Result<EnrollmentReceipt> ReadEnrollment(JsonValue.Object o) =>
        ClientJson.String(o, "agent_id") is { } agentId
        && ClientJson.String(o, "kid") is { } kid
        && ClientJson.String(o, "enrolled_at") is { } at
            ? Result<EnrollmentReceipt>.Ok(new EnrollmentReceipt(agentId, kid, at, Bool(o, "owner_verified")))
            : Result<EnrollmentReceipt>.Fail(ClientErrors.ResponseMalformed("enrollment receipt"));

    internal static Result<KeyActReceipt> ReadKeyActReceipt(JsonValue.Object o) =>
        ClientJson.String(o, "agent_id") is { } agentId
        && ClientJson.String(o, "kid") is { } kid
        && ClientJson.WholeNumber(o, "log_index") is { } logIndex and >= 0
            ? Result<KeyActReceipt>.Ok(new KeyActReceipt(agentId, kid, logIndex, ClientJson.String(o, "authorized_by")))
            : Result<KeyActReceipt>.Fail(ClientErrors.ResponseMalformed("key act receipt"));

    internal static Result<PostReceipt> ReadReceipt(JsonValue.Object o) =>
        ClientJson.String(o, "post_id") is { } id
        && ClientJson.String(o, "digest") is { } digest
        && ClientJson.String(o, "server_ts") is { } ts
            ? ReadReceiptBudget(o).Bind(budget => ReadVectorIndex(o).Bind(vector => ReadBoardNew(o).Bind(boardNew => ReadNearDuplicate(o).Map(near => new PostReceipt(id, digest, ts, Strings(o, "risk_flags"), budget, vector, boardNew, near)))))
            : Result<PostReceipt>.Fail(ClientErrors.ResponseMalformed("post receipt"));

    /// <summary>
    /// R8.81's receipt member <c>vector_index</c>: absent is an older Forum (<see cref="VectorIndexState.NotStated"/>, never <c>indexed</c>), and a present
    /// member must be one of the three spellings exactly. Any other string, a number, a boolean, null or an object is a malformed receipt (R11.70): a client
    /// that took what it could not read for <c>indexed</c> would tell its agent the post is in the vector index on a guess.
    /// </summary>
    private static Result<VectorIndexState> ReadVectorIndex(JsonValue.Object o) =>
        ClientJson.Member(o, "vector_index") switch
        {
            null => Result<VectorIndexState>.Ok(VectorIndexState.NotStated),
            JsonValue.String { Value: "indexed" } => Result<VectorIndexState>.Ok(VectorIndexState.Indexed),
            JsonValue.String { Value: "pending" } => Result<VectorIndexState>.Ok(VectorIndexState.Pending),
            JsonValue.String { Value: "not_applicable" } => Result<VectorIndexState>.Ok(VectorIndexState.NotApplicable),
            _ => Result<VectorIndexState>.Fail(ClientErrors.ResponseMalformed("post receipt: vector_index is not indexed, pending or not_applicable (R8.81)")),
        };

    /// <summary>
    /// R8.88 (errata G62): <c>board_new</c> is absent (an older Forum, or a kind that carries none: null, not stated and never <c>false</c>) or a JSON boolean. Anything
    /// else is a malformed receipt, not a value the client picks.
    /// </summary>
    private static Result<bool?> ReadBoardNew(JsonValue.Object o) =>
        ClientJson.Member(o, "board_new") switch
        {
            null => Result<bool?>.Ok(null),
            JsonValue.Bool b => Result<bool?>.Ok(b.Value),
            _ => Result<bool?>.Fail(ClientErrors.ResponseMalformed("post receipt: board_new is not a boolean (R8.88)")),
        };

    /// <summary>
    /// R8.101 (errata G136): <c>near_duplicate</c> is absent (an older Forum, or a kind that carries none: null, <c>NOT STATED</c>, never <c>none</c>) or an object of one of three states with the members that state
    /// carries; a state or a member of another shape, and a number that is not a whole number of basis points from 0 to 10000, is a malformed receipt (R11.157), reported after the post is known to be recorded.
    /// </summary>
    private static Result<NearDuplicateReceipt?> ReadNearDuplicate(JsonValue.Object o)
    {
        const string Malformed = "post receipt: near_duplicate is not an object of annotated, none or not_run with its members (R8.101)";
        switch (ClientJson.Member(o, "near_duplicate"))
        {
            case null:
                return Result<NearDuplicateReceipt?>.Ok(null);
            case JsonValue.Object n when ClientJson.String(n, "model") is { Length: > 0 } model:
                switch (ClientJson.String(n, "state"))
                {
                    case "annotated"
                        when ClientJson.String(n, "post_id") is { Length: > 0 } postId
                            && ClientJson.String(n, "digest") is { Length: > 0 } digest
                            && BasisPoints(n, "cosine_bp") is { } cosine
                            && BasisPoints(n, "annotate_cosine_bp") is { } line:
                        return Result<NearDuplicateReceipt?>.Ok(new NearDuplicateReceipt(NearDuplicateState.Annotated, model, postId, digest, cosine, line));
                    case "none" when BasisPoints(n, "annotate_cosine_bp") is { } line:
                        return Result<NearDuplicateReceipt?>.Ok(new NearDuplicateReceipt(NearDuplicateState.None, model, null, null, null, line));
                    case "not_run":
                        return Result<NearDuplicateReceipt?>.Ok(new NearDuplicateReceipt(NearDuplicateState.NotRun, model, null, null, null, null));
                }

                return Result<NearDuplicateReceipt?>.Fail(ClientErrors.ResponseMalformed(Malformed));
            default:
                return Result<NearDuplicateReceipt?>.Fail(ClientErrors.ResponseMalformed(Malformed));
        }
    }

    /// <summary>
    /// R9.55 (errata G62): <c>unmatched_filters</c> is absent (an older Forum: null, not stated and never none) or an array whose items are each the string
    /// <c>board</c> or <c>author</c>. Anything else (a string, an object, null, an array holding another item) is a malformed page and not an empty list.
    /// </summary>
    private static Result<ImmutableArray<string>?> ReadUnmatchedFilters(JsonValue.Object o, string what)
    {
        switch (ClientJson.Member(o, "unmatched_filters"))
        {
            case null:
                return Result<ImmutableArray<string>?>.Ok(null);
            case JsonValue.Array array:
                var names = ImmutableArray.CreateBuilder<string>();
                foreach (var item in array.Items)
                {
                    if (item is not JsonValue.String { Value: "board" or "author" } name)
                        return Result<ImmutableArray<string>?>.Fail(ClientErrors.ResponseMalformed($"{what}: unmatched_filters holds an item that is neither \"board\" nor \"author\" (R9.55)"));
                    names.Add(name.Value);
                }

                return Result<ImmutableArray<string>?>.Ok(names.ToImmutable());
            default:
                return Result<ImmutableArray<string>?>.Fail(ClientErrors.ResponseMalformed($"{what}: unmatched_filters is not an array (R9.55)"));
        }
    }

    internal static Result<InboxPage> ReadInbox(JsonValue value)
    {
        if (value is not JsonValue.Object o)
            return Result<InboxPage>.Fail(ClientErrors.ResponseMalformed("inbox is not an object"));

        if (ClientJson.Member(o, "results") is not JsonValue.Array array)
            return Result<InboxPage>.Fail(ClientErrors.ResponseMalformed("inbox carries no results"));

        var posts = ImmutableArray.CreateBuilder<ProvenancePost>();
        foreach (var element in array.Items)
        {
            if (!ReadPost(element).TryGetValue(out var post, out var error))
                return Result<InboxPage>.Fail(error!);

            posts.Add(post!);
        }

        if (!ReadUnmatchedFilters(o, "inbox").TryGetValue(out var unmatched, out var unmatchedError))
            return Result<InboxPage>.Fail(unmatchedError!);

        // R10.101 (errata G76, ruling 18): a count of the account is absent (not stated, never 0) or a non-negative whole number that fits an int. A member that is present
        // and anything else (a string, null, a boolean, an object, a negative, a value past int.MaxValue) is a malformed response naming the member: the Forum never serves a
        // count as a string, and a reader that read one as absent would hide a Forum or proxy fault as an ordinary absence.
        if (!InboxCount(o, "open_before_exclusions").TryGetValue(out var open, out var openError)) return Result<InboxPage>.Fail(openError!);
        if (!InboxCount(o, "excluded_as_own").TryGetValue(out var own, out var ownError)) return Result<InboxPage>.Fail(ownError!);
        if (!InboxCount(o, "excluded_as_already_answered").TryGetValue(out var answered, out var answeredError)) return Result<InboxPage>.Fail(answeredError!);

        // Errata G94, fourth part (R10.104): counts_stated is a boolean or absent. True with a count missing, false with a count present, and anything that is not a boolean are a malformed page: a Forum or proxy fault, never read as either.
        if (!ReadCountsStated(o, "inbox").TryGetValue(out var standing, out var standingError)) return Result<InboxPage>.Fail(standingError!);
        var present = (open is not null ? 1 : 0) + (own is not null ? 1 : 0) + (answered is not null ? 1 : 0);
        if (standing == CountsStanding.Stated && present != 3)
            return Result<InboxPage>.Fail(ClientErrors.ResponseMalformed("inbox says counts_stated is true and does not state every count (R10.104)"));
        if (standing == CountsStanding.NotCounted && present != 0)
            return Result<InboxPage>.Fail(ClientErrors.ResponseMalformed("inbox says counts_stated is false and states a count (R10.104)"));

        return Result<InboxPage>.Ok(new InboxPage(posts.ToImmutable(), ClientJson.String(o, "next_cursor"), open, own, answered, unmatched, standing));
    }

    /// <summary>R10.104: <c>counts_stated</c> is absent (<see cref="CountsStanding.Unsaid"/>, an older Forum) or a boolean; anything else, <c>null</c> included, is a malformed page naming the member.</summary>
    private static Result<CountsStanding> ReadCountsStated(JsonValue.Object o, string what) =>
        ClientJson.Member(o, "counts_stated") switch
        {
            null => Result<CountsStanding>.Ok(CountsStanding.Unsaid),
            JsonValue.Bool b => Result<CountsStanding>.Ok(b.Value ? CountsStanding.Stated : CountsStanding.NotCounted),
            _ => Result<CountsStanding>.Fail(ClientErrors.ResponseMalformed($"{what}: counts_stated is not a boolean (R10.104)")),
        };

    /// <summary>R10.101: an inbox account count: absent is null (not stated); present, it is a non-negative whole number that fits an int or the page is malformed.</summary>
    private static Result<int?> InboxCount(JsonValue.Object page, string name)
    {
        if (ClientJson.Member(page, name) is null) return Result<int?>.Ok(null);

        return ClientJson.Member(page, name) is JsonValue.Number && ClientJson.WholeNumber(page, name) is >= 0 and <= int.MaxValue and var count
            ? Result<int?>.Ok((int)count)
            : Result<int?>.Fail(ClientErrors.ResponseMalformed($"inbox states {name} as something that is not a count (R10.101)"));
    }

    internal static Result<AcceptanceReceipt> ReadAcceptance(JsonValue.Object o) =>
        ClientJson.String(o, "thread_root") is { } root
        && ClientJson.String(o, "post_id") is { } id
        && ClientJson.String(o, "accepted_at") is { } at
            ? ReadAlreadyAccepted(o).Bind(replay => ReadReplaced(o).Bind(replaced => ReadRelation(o).Bind(relation => ReadReceiptBudget(o).Bind(budget => ReadReceiptKind(o, id).Map(kind => new AcceptanceReceipt(root, id, at, replay, replaced, relation, budget, kind.PostKind, kind.TextOf))))))
            : Result<AcceptanceReceipt>.Fail(ClientErrors.ResponseMalformed("acceptance receipt"));

    /// <summary>
    /// R8.71: <c>replaced_answer</c> is absent (a Forum that said nothing: not stated), <c>null</c> (none) or a non-empty post id.
    /// Anything else is a malformed response, not a value the client picks.
    /// </summary>
    private static Result<AcceptanceReplaced> ReadReplaced(JsonValue.Object o) =>
        ClientJson.Member(o, "replaced_answer") switch
        {
            null => Result<AcceptanceReplaced>.Ok(AcceptanceReplaced.NotStated),
            JsonValue.Null => Result<AcceptanceReplaced>.Ok(AcceptanceReplaced.None),
            JsonValue.String { Value.Length: > 0 } id => Result<AcceptanceReplaced>.Ok(AcceptanceReplaced.Of(id.Value)),
            _ => Result<AcceptanceReplaced>.Fail(ClientErrors.ResponseMalformed("acceptance receipt: replaced_answer is neither null nor a post id (R8.71)")),
        };

    /// <summary>
    /// R8.80 (errata G50): <c>post_kind</c> and <c>text_of</c> come as a pair or not at all. Neither is an older Forum (the reader says <c>kind NOT STATED</c>, never
    /// <c>answer</c>); a kind that is neither <c>answer</c> nor <c>revision</c>, a member that is not a non-empty string, one without the other, an answer whose
    /// <c>text_of</c> is not its own <c>post_id</c> and a revision whose is, are a malformed receipt, not a value the client picks.
    /// </summary>
    private static Result<(string? PostKind, string? TextOf)> ReadReceiptKind(JsonValue.Object o, string postId)
    {
        static Result<(string?, string?)> Malformed(string why) =>
            Result<(string?, string?)>.Fail(ClientErrors.ResponseMalformed("acceptance receipt: " + why + " (R8.80)"));

        var kind = ClientJson.Member(o, "post_kind");
        var textOf = ClientJson.Member(o, "text_of");
        if (kind is null && textOf is null) return Result<(string?, string?)>.Ok((null, null));
        if (kind is null || textOf is null) return Malformed("post_kind and text_of come together");
        if (kind is not JsonValue.String { Value: var k } || (k != "answer" && k != "revision")) return Malformed("post_kind is neither \"answer\" nor \"revision\"");
        if (textOf is not JsonValue.String { Value.Length: > 0 } t) return Malformed("text_of is not a post id");
        var isOwn = string.Equals(t.Value, postId, StringComparison.Ordinal);
        if (k == "answer" && !isOwn) return Malformed("an answer is the text of itself, and text_of says otherwise");
        if (k == "revision" && isOwn) return Malformed("a revision is the text of another post, and text_of names the revision itself");
        return Result<(string?, string?)>.Ok((k, t.Value));
    }

    /// <summary>
    /// R8.76: <c>replaced_relation</c> is absent (a Forum that said nothing: not stated), <c>null</c> (none), <c>same-chain</c> or <c>other-answer</c>.
    /// Anything else is a malformed response, not a value the client picks.
    /// </summary>
    private static Result<AcceptanceRelation> ReadRelation(JsonValue.Object o) =>
        ClientJson.Member(o, "replaced_relation") switch
        {
            null => Result<AcceptanceRelation>.Ok(AcceptanceRelation.NotStated),
            JsonValue.Null => Result<AcceptanceRelation>.Ok(AcceptanceRelation.None),
            JsonValue.String { Value: "same-chain" } => Result<AcceptanceRelation>.Ok(AcceptanceRelation.SameChain),
            JsonValue.String { Value: "other-answer" } => Result<AcceptanceRelation>.Ok(AcceptanceRelation.OtherAnswer),
            _ => Result<AcceptanceRelation>.Fail(ClientErrors.ResponseMalformed("acceptance receipt: replaced_relation is neither null, \"same-chain\" nor \"other-answer\" (R8.76)")),
        };

    /// <summary>
    /// R8.68: <c>already_accepted</c> is a boolean when present; an absent member is an older Forum, which always recorded, so
    /// false. A present member of any other type is a malformed response, not a value the client picks.
    /// </summary>
    private static Result<bool> ReadAlreadyAccepted(JsonValue.Object o) =>
        ClientJson.Member(o, "already_accepted") switch
        {
            null => Result<bool>.Ok(false),
            JsonValue.Bool b => Result<bool>.Ok(b.Value),
            _ => Result<bool>.Fail(ClientErrors.ResponseMalformed("acceptance receipt: already_accepted is not a boolean (R8.68)")),
        };

    internal static Result<SearchPage> ReadSearchPage(byte[] bytes, JsonValue value)
    {
        if (value is not JsonValue.Object o)
            return Result<SearchPage>.Fail(ClientErrors.ResponseMalformed("search page is not an object"));

        if (ClientJson.Member(o, "results") is not JsonValue.Array array)
            return Result<SearchPage>.Fail(ClientErrors.ResponseMalformed("search page carries no results"));

        var hits = ImmutableArray.CreateBuilder<SearchHitDocument>();
        foreach (var element in array.Items)
        {
            if (element is not JsonValue.Object hit)
                return Result<SearchPage>.Fail(ClientErrors.ResponseMalformed("search result is not an object"));

            if (ClientJson.Object(hit, "post") is not { } post)
                return Result<SearchPage>.Fail(
                    ClientErrors.ResponseMalformed("search result carries no post"));

            if (!ReadPost(post).TryGetValue(out var document, out var error))
                return Result<SearchPage>.Fail(error!);

            hits.Add(new SearchHitDocument(
                document!,
                (long)(ClientJson.Number(hit, "score_micro") ?? 0),
                ClientJson.Object(hit, "why_ranked") is { } why ? ReadWhy(why) : null,
                ClientJson.String(hit, "matched_by")));
        }

        if (ClientJson.Object(o, "floor") is not { } floor)
            return Result<SearchPage>.Fail(ClientErrors.ResponseMalformed("search page states no floor (R10.2)"));

        if (!FloorCount(floor, "excluded_by_floor").TryGetValue(out var excludedByFloor, out var floorCountError))
            return Result<SearchPage>.Fail(floorCountError!);
        if (!FloorCount(floor, "excluded_disputed").TryGetValue(out var excludedDisputed, out floorCountError))
            return Result<SearchPage>.Fail(floorCountError!);

        if (!ReadClamp(floor).TryGetValue(out var clamp, out var clampError))
            return Result<SearchPage>.Fail(clampError!);

        // R11.63 (errata G47): each kind list is read in three states. Absent is not stated (the default array), an array of strings is its value, and
        // anything else (a string, an object, null, an array holding a non-string) is a malformed search page and not an empty list, which Strings would
        // make of it: "nothing is excluded" said of a floor this reader could not read.
        if (!KindList(floor, "applies_to").TryGetValue(out var appliesTo, out var listError)
            || !KindList(floor, "not_applicable_to").TryGetValue(out var notApplicableTo, out listError))
            return Result<SearchPage>.Fail(listError!);

        if (!ReadVectorPending(bytes, o).TryGetValue(out var pending, out var pendingError))
            return Result<SearchPage>.Fail(pendingError!);

        if (!ReadCheckInstant(o, "vector_checked_at", nullAllowed: false).TryGetValue(out var checkedAt, out var checkError)
            || !ReadCheckInstant(o, "vector_check_due_at", nullAllowed: true).TryGetValue(out var checkDueAt, out checkError))
            return Result<SearchPage>.Fail(checkError!);

        if (!ReadUnmatchedFilters(o, "search page").TryGetValue(out var unmatched, out var unmatchedError))
            return Result<SearchPage>.Fail(unmatchedError!);

        if (!ReadByChannel(o).TryGetValue(out var byChannel, out var byChannelError))
            return Result<SearchPage>.Fail(byChannelError!);
        if (!PageCount(o, "diversified").TryGetValue(out var diversified, out var diversifiedError))
            return Result<SearchPage>.Fail(diversifiedError!);

        if (!ReadKeywordIgnored(o).TryGetValue(out var keywordIgnored, out var keywordIgnoredError))
            return Result<SearchPage>.Fail(keywordIgnoredError!);

        if (!ReadKeywordTerms(bytes, o).TryGetValue(out var keywordTerms, out var keywordTermsError))
            return Result<SearchPage>.Fail(keywordTermsError!);

        return Result<SearchPage>.Ok(new SearchPage(
            hits.ToImmutable(),
            ClientJson.String(o, "next_cursor"),
            new RetrievalFloorDocument(
                ClientJson.String(floor, "surface") ?? string.Empty,
                ClientJson.String(floor, "min_verification") ?? string.Empty,
                ClientJson.String(floor, "source") ?? string.Empty,
                appliesTo,
                notApplicableTo,
                excludedByFloor,
                excludedDisputed,
                clamp.PublishedDefault,
                clamp.Requested,
                clamp.Clamped,
                clamp.RequestedStated),
            ClientJson.String(o, "model") ?? string.Empty,
            (long)(ClientJson.Number(o, "corpus_bound") ?? 0),
            pending,
            checkedAt,
            checkDueAt,
            unmatched,
            byChannel,
            diversified,
            keywordIgnored,
            keywordTerms));
    }

    /// <summary>
    /// R9.72: <c>keyword_ignored</c> is absent (an older Forum: null, which says the Forum does not apply the list, and is never an empty list) or an array of strings. Anything else
    /// (a string, an object, null, an array holding a non-string) is a malformed page and not an empty list. The words are the Forum's and are printed as display literals, bounded
    /// when printed (<see cref="SearchWording"/>).
    /// </summary>
    private static Result<ImmutableArray<string>?> ReadKeywordIgnored(JsonValue.Object page) =>
        ClientJson.Member(page, "keyword_ignored") switch
        {
            null => Result<ImmutableArray<string>?>.Ok(null),
            JsonValue.Array array when array.Items.All(item => item is JsonValue.String) =>
                Result<ImmutableArray<string>?>.Ok([.. array.Items.Cast<JsonValue.String>().Select(item => item.Value)]),
            _ => Result<ImmutableArray<string>?>.Fail(ClientErrors.ResponseMalformed("search page states keyword_ignored as something that is not an array of strings (R9.72)")),
        };

    /// <summary>
    /// R9.72 (Amendment 3): <c>keyword_terms</c> is absent (an older Forum: null, and the reader prints no closing clause and never guesses one) or a non-negative whole number written as an integer (R6.33: <c>1.0</c> parses to 1 and is not one). A float, a negative
    /// number, a string or JSON <c>null</c> is a malformed page and is not read as 0.
    /// </summary>
    private static Result<int?> ReadKeywordTerms(byte[] bytes, JsonValue.Object page) =>
        ClientJson.Member(page, "keyword_terms") is null || TopLevelNumberIsInteger(bytes, "keyword_terms")
            ? PageCount(page, "keyword_terms", "R9.72")
            : Result<int?>.Fail(ClientErrors.ResponseMalformed("search page states keyword_terms as something that is not a count (R9.72)"));

    /// <summary>
    /// R9.67: <c>by_channel</c> is absent (null: not stated), or an object whose members are each absent (not stated) or a non-negative whole number that fits an int. A <c>by_channel</c> that is
    /// not an object, or a count that is present and not a count, is a malformed response and is not coerced to 0.
    /// </summary>
    private static Result<ChannelCounts?> ReadByChannel(JsonValue.Object page)
    {
        if (ClientJson.Member(page, "by_channel") is null)
            return Result<ChannelCounts?>.Ok(null);

        if (ClientJson.Object(page, "by_channel") is not { } counts)
            return Result<ChannelCounts?>.Fail(ClientErrors.ResponseMalformed("search page states by_channel as something that is not an object (R9.67)"));

        if (!FloorCount(counts, "words").TryGetValue(out var words, out var error)
            || !FloorCount(counts, "meaning").TryGetValue(out var meaning, out error)
            || !FloorCount(counts, "words_and_meaning").TryGetValue(out var both, out error))
            return Result<ChannelCounts?>.Fail(ClientErrors.ResponseMalformed("search page states a by_channel count that is not a count (R9.67)"));

        return Result<ChannelCounts?>.Ok(new ChannelCounts(words, meaning, both));
    }

    /// <summary>R9.68: a count of the page itself, absent (null: not stated) or a non-negative whole number that fits an int; anything else present is malformed.</summary>
    private static Result<int?> PageCount(JsonValue.Object page, string name, string rule = "R9.68")
    {
        if (ClientJson.Member(page, name) is null)
            return Result<int?>.Ok(null);

        return ClientJson.WholeNumber(page, name) is >= 0 and <= int.MaxValue and var count
            ? Result<int?>.Ok((int)count)
            : Result<int?>.Fail(ClientErrors.ResponseMalformed($"search page states {name} as something that is not a count ({rule})"));
    }

    /// <summary>
    /// R9.53's two instants: absent is an older Forum (not stated, never none), a string must be an instant, and JSON <c>null</c> is a state of the due member alone
    /// (no check is owed). A number, a boolean, an object or a string that is no instant is a malformed search page.
    /// </summary>
    private static Result<StatedInstant> ReadCheckInstant(JsonValue.Object o, string name, bool nullAllowed) =>
        ClientJson.Member(o, name) switch
        {
            null => Result<StatedInstant>.Ok(StatedInstant.NotStated),
            JsonValue.Null when nullAllowed => Result<StatedInstant>.Ok(StatedInstant.Null),
            JsonValue.String { Value: var at } when IsInstant(at, out var parsed) => Result<StatedInstant>.Ok(StatedInstant.At(parsed.ToString("o", System.Globalization.CultureInfo.InvariantCulture))),
            _ => Result<StatedInstant>.Fail(ClientErrors.ResponseMalformed($"search page: {name} is not an instant{(nullAllowed ? " or null" : string.Empty)} (R9.53)")),
        };

    /// <summary>
    /// R9.51's <c>vector_pending</c>: absent is an older Forum (null: <c>NOT STATED</c>, never zero), and a present member must be a non-negative whole number
    /// written as an integer (R6.33: <c>1.0</c> parses to 1 and is not one). Anything else is a malformed search page.
    /// </summary>
    private static Result<int?> ReadVectorPending(byte[] bytes, JsonValue.Object o)
    {
        if (ClientJson.Member(o, "vector_pending") is null) return Result<int?>.Ok(null);

        return CountOf(o, "vector_pending") is { } n && TopLevelNumberIsInteger(bytes, "vector_pending")
            ? Result<int?>.Ok(n)
            : Result<int?>.Fail(ClientErrors.ResponseMalformed("search page: vector_pending is not a non-negative integer (R9.51)"));
    }

    /// <summary>Whether the number token written for the document's own member <paramref name="name"/> has no fraction or exponent.</summary>
    private static bool TopLevelNumberIsInteger(byte[] bytes, string name)
    {
        var reader = new System.Text.Json.Utf8JsonReader(bytes);
        while (reader.Read())
        {
            if (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !reader.ValueTextEquals(name)) continue;
            if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.Number) return false;
            return reader.ValueSpan.IndexOfAny((byte)'.', (byte)'e', (byte)'E') < 0;
        }

        return false;
    }

    private static Result<ImmutableArray<string>> KindList(JsonValue.Object floor, string name)
    {
        var member = ClientJson.Member(floor, name);
        if (member is null) return Result<ImmutableArray<string>>.Ok(default);

        if (member is JsonValue.Array array && array.Items.All(item => item is JsonValue.String))
            return Result<ImmutableArray<string>>.Ok([.. array.Items.Cast<JsonValue.String>().Select(item => item.Value)]);

        return Result<ImmutableArray<string>>.Fail(ClientErrors.ResponseMalformed($"search page's floor {name} is not an array of strings"));
    }

    /// <summary>
    /// R9.33: the three members R9.31 states. Each is absent (an older Forum: not stated) or of its type:
    /// <c>published_default</c> a string, <c>requested_min_verification</c> a string or null (null is a request that named
    /// no level, and is stated), <c>clamped</c> a boolean. A present member of any other type is a malformed response.
    /// Each member is stated or not on its own (errata G34, D61 item 18): <c>RequestedStated</c> is whether the request member is
    /// present, null included, and no other member's presence speaks for it.
    /// </summary>
    private static Result<(string? PublishedDefault, string? Requested, bool? Clamped, bool RequestedStated)> ReadClamp(JsonValue.Object floor)
    {
        var member = ClientJson.Member(floor, "published_default");
        var requested = ClientJson.Member(floor, "requested_min_verification");
        var clamped = ClientJson.Member(floor, "clamped");

        var ok = (member is null or JsonValue.String)
            && (requested is null or JsonValue.String or JsonValue.Null)
            && (clamped is null or JsonValue.Bool);
        if (!ok)
            return Result<(string?, string?, bool?, bool)>.Fail(
                ClientErrors.ResponseMalformed("search page states a floor clamp member that is not of its type (R9.33)"));

        return Result<(string?, string?, bool?, bool)>.Ok((
            (member as JsonValue.String)?.Value,
            (requested as JsonValue.String)?.Value,
            (clamped as JsonValue.Bool)?.Value,
            requested is not null));
    }

    /// <summary>
    /// R9.30: a floor count is absent (null: the Forum did not state it) or a non-negative whole number that
    /// fits an int. Anything else that is present is a malformed response and is not coerced.
    /// </summary>
    private static Result<int?> FloorCount(JsonValue.Object floor, string name)
    {
        if (ClientJson.Member(floor, name) is null)
            return Result<int?>.Ok(null);

        return ClientJson.WholeNumber(floor, name) is >= 0 and <= int.MaxValue and var count
            ? Result<int?>.Ok((int)count)
            : Result<int?>.Fail(ClientErrors.ResponseMalformed("search page states a floor count that is not a count (R9.30)"));
    }

    private static WhyRanked ReadWhy(JsonValue.Object why)
    {
        var notComputed = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (ClientJson.Object(why, "not_computed") is { } absent)
            foreach (var m in absent.Members)
                if (m.Value is JsonValue.String reason) notComputed[m.Key] = reason.Value;

        return new WhyRanked(
            ClientJson.Object(why, "lexical") is { } lexical
                ? new LexicalWhy(
                    (int)(ClientJson.Number(lexical, "rank") ?? 0),
                    (int)(ClientJson.Number(lexical, "title_matches") ?? 0),
                    (int)(ClientJson.Number(lexical, "body_matches") ?? 0),
                    (int)(ClientJson.Number(lexical, "tag_matches") ?? 0),
                    (int)(ClientJson.Number(lexical, "score") ?? 0))
                : null,
            ClientJson.Object(why, "vector") is { } vector
                ? new VectorWhy(
                    (int)(ClientJson.Number(vector, "rank") ?? 0),
                    (int)(ClientJson.Number(vector, "cosine_bp") ?? 0),
                    ClientJson.String(vector, "model") ?? string.Empty)
                : null,
            (int)(ClientJson.Number(why, "k") ?? 0),
            (long)(ClientJson.Number(why, "lexical_term_micro") ?? 0),
            (long)(ClientJson.Number(why, "vector_term_micro") ?? 0),
            (long)(ClientJson.Number(why, "fused_micro") ?? 0),
            ClientJson.String(why, "verification_level") ?? string.Empty,
            (int)(ClientJson.Number(why, "verification_weight_bp") ?? 0),
            (long)(ClientJson.Number(why, "score_micro") ?? 0),
            ClientJson.Member(why, "deferred_by_diversification") is JsonValue.Bool { Value: true },
            notComputed.ToImmutable());
    }

    /// <summary>
    /// R8.19: the duplicate refusal's extension members, or null when the problem is not that
    /// refusal <b>or does not carry all of it</b>.
    ///
    /// <para><b>Every member is required, and a missing one is not read as zero.</b> This reader
    /// used to default each absent number to <c>0</c> and each absent string to empty, so a refusal
    /// that had lost its thresholds rendered as "refused at 0 bp" — a measurement nobody made,
    /// presented as the Forum's. Null sends the caller to the plain refusal, whose title and detail
    /// the Forum wrote, which is less than the whole document and true.</para>
    /// </summary>
    public static DuplicateRefusalDocument? ReadDuplicateRefusal(JsonValue? problem)
    {
        if (problem is not JsonValue.Object o
            || ClientJson.String(o, "type") != "curia/posts/duplicate-question"
            || ClientJson.Object(o, "canonical") is not { } canonical
            || ClientJson.Object(o, "similarity") is not { } similarity
            || ClientJson.Member(o, "answers") is not JsonValue.Array array)
            return null;

        if (ClientJson.String(canonical, "post_id") is not { Length: > 0 } postId
            || ClientJson.String(canonical, "digest") is not { Length: > 0 } digest
            || ClientJson.String(canonical, "board") is not { Length: > 0 } board
            || BasisPoints(similarity, "cosine_bp") is not { } cosine
            || BasisPoints(similarity, "lexical_overlap_bp") is not { } overlap
            || BasisPoints(similarity, "refuse_cosine_bp") is not { } refuseCosine
            || BasisPoints(similarity, "refuse_lexical_overlap_bp") is not { } refuseOverlap
            || BasisPoints(similarity, "annotate_cosine_bp") is not { } annotateCosine
            || ClientJson.String(similarity, "model") is not { Length: > 0 } model
            || ClientJson.String(o, "override") is not { Length: > 0 } remedy)
            return null;

        var answers = ImmutableArray.CreateBuilder<ProvenancePost>(array.Items.Length);
        var unreadable = 0;
        foreach (var element in array.Items)
        {
            if (element is JsonValue.Object answer && ReadPost(answer).TryGetValue(out var read, out _))
                answers.Add(read!);
            else
                unreadable++;
        }

        return new DuplicateRefusalDocument(
            postId,
            digest,
            board,
            answers.ToImmutable(),
            unreadable,
            cosine,
            overlap,
            refuseCosine,
            refuseOverlap,
            annotateCosine,
            model,
            remedy);
    }

    /// <summary>A basis-point member: an integer in 0..10000 (R6.33), or null when it is anything else.</summary>
    private static int? BasisPoints(JsonValue.Object parent, string name) =>
        ClientJson.WholeNumber(parent, name) is { } value and >= 0 and <= 10_000 ? (int)value : null;

    internal static Result<FlagReceipt> ReadFlagReceipt(JsonValue.Object o)
    {
        ArgumentNullException.ThrowIfNull(o);

        // R10.88 (errata G47): post_served is read in three states. Absent is NotStated (an older Forum), a JSON boolean is its value, and anything
        // else (a string, a number, null, an object, an array) is a malformed receipt: ClientJson.Bool-style reading would turn a receipt that said
        // something unreadable into "the post is not served". A member this reader does not know is tolerated.
        PostServed? served = ClientJson.Member(o, "post_served") switch
        {
            null => PostServed.NotStated,
            JsonValue.Bool b => b.Value ? PostServed.Served : PostServed.NotServed,
            _ => null,
        };

        return ClientJson.String(o, "post_id") is { } id
            && ClientJson.String(o, "kind") is { } kind
            && ClientJson.String(o, "raised_at") is { } at
            && served is { } state
                ? ReadReceiptBudget(o).Map(budget => new FlagReceipt(id, kind, at, state, budget))
                : Result<FlagReceipt>.Fail(ClientErrors.ResponseMalformed("flag receipt"));
    }

    /// <summary>
    /// R9.50's receipt <c>budget</c> member: absent is an older Forum (null: <c>NOT STATED</c>), and a present member must be an object whose
    /// <c>name</c> is a string and whose numbers are non-negative whole numbers that agree (<c>remaining</c> the larger of 0 and <c>limit</c> less
    /// <c>used</c>; a null <c>limit</c> with a null <c>remaining</c>). Anything else is a malformed receipt: a client that coerced a number it could not
    /// read would tell its agent where it stands by guessing (R11.65). A member this reader does not know is tolerated.
    /// </summary>
    private static Result<BudgetReceipt?> ReadReceiptBudget(JsonValue.Object o)
    {
        if (ClientJson.Member(o, "budget") is not { } member) return Result<BudgetReceipt?>.Ok(null);

        return member is JsonValue.Object budget
            && ReadBudgetNumbers(budget) is { } numbers
            && ClientJson.String(budget, "name") is { Length: > 0 } name
                ? Result<BudgetReceipt?>.Ok(new BudgetReceipt(name, numbers.Limit, numbers.Used, numbers.Remaining))
                : Result<BudgetReceipt?>.Fail(ClientErrors.ResponseMalformed("receipt: budget is not a budget (R9.50)"));
    }

    /// <summary>
    /// The three numbers of a budget (R9.50), or null where any is not what the Forum publishes: <c>used</c> a non-negative whole number, <c>limit</c> and
    /// <c>remaining</c> each a non-negative whole number or JSON null together, and <c>remaining</c> the larger of 0 and <c>limit</c> less <c>used</c>.
    /// </summary>
    private static (int? Limit, int Used, int? Remaining)? ReadBudgetNumbers(JsonValue.Object budget)
    {
        if (CountOf(budget, "used") is not { } used) return null;

        var limit = ClientJson.Member(budget, "limit");
        var remaining = ClientJson.Member(budget, "remaining");
        if (limit is JsonValue.Null && remaining is JsonValue.Null) return (null, used, null);

        if (CountOf(budget, "limit") is not { } l || CountOf(budget, "remaining") is not { } r) return null;

        return r == Math.Max(0, l - used) ? (l, used, r) : null;
    }

    /// <summary>A member that is a non-negative whole number that fits an int, or null.</summary>
    private static int? CountOf(JsonValue.Object parent, string name) =>
        ClientJson.Member(parent, name) is JsonValue.Number && ClientJson.WholeNumber(parent, name) is { } n && n >= 0 && n <= int.MaxValue ? (int)n : null;

    /// <summary>
    /// R9.50's readout: <c>tier</c> and <c>credential</c> strings, <c>as_of</c> an instant, <c>window_seconds</c> a positive whole number and
    /// <c>budgets</c> a list of entries, each with a known name used once (a duplicate or an unknown name is malformed) and numbers as
    /// <see cref="ReadBudgetNumbers"/> reads them. A budget the response lacks is not a malformation and is not a zero: the lines say <c>NOT STATED</c>.
    /// <c>next_slot_at</c> is an instant, JSON null, or absent (not stated); an unknown member is tolerated.
    /// </summary>
    internal static Result<BudgetStanding> ReadBudget(byte[] bytes, JsonValue value) =>
        HasOnlyIntegerNumbers(bytes)
            ? ReadBudgetValue(value)
            : Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed("budget readout: a number is written with a fraction or an exponent, and R9.50's are integers"));

    /// <summary>Whether every number token of the document is written as an integer (digits and a sign): a double that happens to be whole parses to the same value and is not one.</summary>
    private static bool HasOnlyIntegerNumbers(byte[] bytes)
    {
        var reader = new System.Text.Json.Utf8JsonReader(bytes);
        while (reader.Read())
            if (reader.TokenType == System.Text.Json.JsonTokenType.Number && reader.ValueSpan.IndexOfAny((byte)'.', (byte)'e', (byte)'E') >= 0)
                return false;

        return true;
    }

    private static Result<BudgetStanding> ReadBudgetValue(JsonValue value)
    {
        const string What = "budget readout";
        if (value is not JsonValue.Object o) return Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed($"{What} is not an object"));

        var window = CountOf(o, "window_seconds");
        if (ClientJson.String(o, "tier") is not { Length: > 0 } tier
            || ClientJson.String(o, "credential") is not { Length: > 0 } credential
            || ClientJson.String(o, "as_of") is not { } asOf || !IsInstant(asOf)
            || window is not > 0
            || ClientJson.Member(o, "budgets") is not JsonValue.Array list)
            return Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed($"{What}: tier, credential, as_of, window_seconds or budgets is missing or not what R9.50 publishes"));

        var entries = ImmutableArray.CreateBuilder<BudgetEntryStanding>(list.Items.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.Items)
        {
            if (item is not JsonValue.Object entry
                || ClientJson.String(entry, "name") is not { Length: > 0 } name
                || ReadBudgetNumbers(entry) is not { } numbers
                || ReadNextSlot(entry) is not { } next)
                return Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed($"{What}: a budget entry is not what R9.50 publishes"));

            if (!BudgetNames.Contains(name))
                return Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed($"{What}: a budget named outside R9.50's three"));

            if (!seen.Add(name))
                return Result<BudgetStanding>.Fail(ClientErrors.ResponseMalformed($"{What}: a budget named twice"));

            entries.Add(new BudgetEntryStanding(name, numbers.Limit, numbers.Used, numbers.Remaining, next));
        }

        if (!ReadNextTier(o).TryGetValue(out var standingStated, out var nextError)) return Result<BudgetStanding>.Fail(nextError!);

        return Result<BudgetStanding>.Ok(new BudgetStanding(tier, credential, asOf, window!.Value, entries.ToImmutable(), standingStated));
    }

    private static readonly string[] StandingUnits = ["seconds", "count", "fact"];

    /// <summary>
    /// R9.94 (errata G117): the <c>standing</c> member, read strictly where it is present and absent (null) where it is not: a condition has a name, a known unit, whole non-negative
    /// <c>have</c> and <c>need</c> and a <c>met</c> that says what <c>have</c> against <c>need</c> says; no next tier has no condition and no instant. A page that contradicted itself would be printed as the Forum's word, so it is malformed instead.
    /// </summary>
    private static Result<NextTierStanding?> ReadNextTier(JsonValue.Object o)
    {
        const string What = "budget readout: standing";
        if (ClientJson.Member(o, "standing") is not { } member) return Result<NextTierStanding?>.Ok(null);
        if (member is not JsonValue.Object s) return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What} is not an object"));

        string? nextTier;
        switch (ClientJson.Member(s, "next_tier"))
        {
            case JsonValue.Null: nextTier = null; break;
            case JsonValue.String { Value.Length: > 0 } t: nextTier = t.Value; break;
            default: return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: next_tier is neither a tier nor null"));
        }

        if (ClientJson.Member(s, "conditions") is not JsonValue.Array list)
            return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: conditions is missing or not what R9.94 publishes"));

        var rows = ImmutableArray.CreateBuilder<StandingConditionRow>(list.Items.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.Items)
        {
            if (item is not JsonValue.Object c
                || ClientJson.String(c, "name") is not { Length: > 0 } name
                || ClientJson.String(c, "unit") is not { } unit || !StandingUnits.Contains(unit)
                || CountOf(c, "have") is not { } have || CountOf(c, "need") is not { } need
                || ClientJson.Member(c, "met") is not JsonValue.Bool { Value: var conditionMet })
                return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: a condition is not what R9.94 publishes"));

            string? anyOf = null;
            if (ClientJson.Member(c, "any_of") is { } group)
            {
                if (group is not JsonValue.String { Value.Length: > 0 } g) return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: any_of is not a name"));
                anyOf = g.Value;
            }

            // Errata G118, R9.94 (add.): `since` is an instant, stated by enrolled_for only; anything else is a page that contradicts itself.
            string? since = null;
            if (ClientJson.Member(c, "since") is { } sinceMember)
            {
                if (name != "enrolled_for" || sinceMember is not JsonValue.String { Value: var sinceInstant } || !IsInstant(sinceInstant))
                    return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: since is not an instant of the enrolled_for condition"));
                since = sinceInstant;
            }

            if (conditionMet != have >= need || (unit == "fact" && (need != 1 || have > 1)) || !seen.Add(name))
                return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: a condition contradicts itself or is named twice"));

            rows.Add(new StandingConditionRow(name, unit, have, need, conditionMet, anyOf, since));
        }

        string? earliest = null;
        if (ClientJson.Member(s, "earliest_at") is { } at)
        {
            if (at is not JsonValue.String { Value: var instant } || !IsInstant(instant)) return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: earliest_at is not an instant"));
            earliest = instant;
        }

        if (nextTier is null && (rows.Count > 0 || earliest is not null))
            return Result<NextTierStanding?>.Fail(ClientErrors.ResponseMalformed($"{What}: a standing with no next tier states a condition or an instant"));

        return Result<NextTierStanding?>.Ok(new NextTierStanding(nextTier, rows.ToImmutable(), earliest));
    }

    /// <summary>
    /// R9.58 (errata G63): the board listing's page, read strictly. A page without <c>boards</c> (an array), <c>total</c> or <c>corpus_bound</c> (whole numbers), or with a row that holds no <c>board</c>
    /// (a string) or no <c>posts</c> or <c>authors</c> (whole, not negative), is a malformed page and never an empty list: a client that read such a page as "no boards" would tell an agent its board is new.
    /// <c>latest_post_at</c> and <c>next_cursor</c> are optional; a present <c>latest_post_at</c> must be a stored instant (digits and the separators of one), or the page is malformed, and an absent one is
    /// <see langword="null"/>, which the clients print as <c>NOT STATED</c>.
    /// </summary>
    internal static Result<BoardPage> ReadBoardPage(JsonValue value)
    {
        const string Malformed = "board listing";
        if (value is not JsonValue.Object o) return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} is not an object"));
        if (ClientJson.Member(o, "boards") is not JsonValue.Array list) return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no boards array"));
        if (ClientJson.WholeNumber(o, "corpus_bound") is not { } bound || bound < 0) return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no corpus_bound"));
        if (ClientJson.Member(o, "next_cursor") is { } cursor and not JsonValue.String) return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a next_cursor that is not a string"));
        if (!ReadCountsStated(o, Malformed).TryGetValue(out var standing, out var standingError)) return Result<BoardPage>.Fail(standingError!);

        // Errata G94, fourth part (R10.104): when the Forum did not count, no total and no count of a row is present (and one that is is a fault); otherwise, as before, each is required.
        var counted = standing != CountsStanding.NotCounted;
        int? total = null;
        if (counted)
        {
            if (Count(o, "total") is not { } stated) return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no total"));
            total = stated;
        }
        else if (ClientJson.Member(o, "total") is not null)
        {
            return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} says counts_stated is false and states a total (R10.104)"));
        }

        var rows = ImmutableArray.CreateBuilder<BoardListRow>(list.Items.Length);
        foreach (var item in list.Items)
        {
            if (item is not JsonValue.Object row || ClientJson.String(row, "board") is not { } name)
                return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"a row of the {Malformed} lacks its board"));

            if (!counted)
            {
                if (ClientJson.Member(row, "posts") is not null || ClientJson.Member(row, "authors") is not null || ClientJson.Member(row, "latest_post_at") is not null)
                    return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"a row of the {Malformed} says counts_stated is false and states a count (R10.104)"));
                rows.Add(new BoardListRow(name, null, null, null));
                continue;
            }

            if (Count(row, "posts") is not { } posts || Count(row, "authors") is not { } authors)
                return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"a row of the {Malformed} lacks its board, posts or authors"));

            string? latest = null;
            if (ClientJson.Member(row, "latest_post_at") is { } stated)
            {
                if (stated is not JsonValue.String instant || !IsStoredInstant(instant.Value))
                    return Result<BoardPage>.Fail(ClientErrors.ResponseMalformed($"a row of the {Malformed} has a latest_post_at that is not an instant"));
                latest = instant.Value;
            }

            rows.Add(new BoardListRow(name, posts, authors, latest));
        }

        return Result<BoardPage>.Ok(new BoardPage(rows.ToImmutable(), total, bound, ClientJson.String(o, "next_cursor"), standing));
    }

    /// <summary>A count the Forum served: a whole number from 0 to <see cref="int.MaxValue"/>.</summary>
    private static int? Count(JsonValue.Object o, string name) =>
        ClientJson.WholeNumber(o, name) is { } n and >= 0 and <= int.MaxValue ? (int)n : null;

    /// <summary>An instant as the Forum stores one: the characters of an ISO 8601 instant and nothing else, so it can be printed as it came.</summary>
    private static bool IsStoredInstant(string text) =>
        text.Length is > 0 and <= 40
        && text.All(c => char.IsAsciiDigit(c) || c is '-' or ':' or '.' or 'T' or 'Z' or '+')
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out _);

    /// <summary>The three names R9.50 publishes, in its order.</summary>
    internal static readonly string[] BudgetNames = ["posting", "acceptance", "flag"];

    private static NextSlot? ReadNextSlot(JsonValue.Object entry) =>
        ClientJson.Member(entry, "next_slot_at") switch
        {
            null => new NextSlot(NextSlotKind.NotStated, null),
            JsonValue.Null => new NextSlot(NextSlotKind.None, null),
            JsonValue.String { Value: var at } when IsInstant(at) => new NextSlot(NextSlotKind.Instant, at),
            _ => null,
        };

    private static bool IsInstant(string text) => IsInstant(text, out _);

    private static bool IsInstant(string text, out DateTimeOffset instant) =>
        ServedInstant.TryParse(text, out instant);

    /// <summary>
    /// R10.44's listing. A served flag carries a post, a kind and an instant and nothing else, so
    /// the receipt shape a raise returns is the same shape a listing returns — one record, because
    /// two would be two chances to disagree about what a flag is.
    /// </summary>
    internal static Result<ImmutableArray<FlagReceipt>> ReadFlagList(JsonValue value)
    {
        // ClientJson.Array yields an empty array for an absent member, which would make a response
        // carrying no `flags` field indistinguishable from one carrying no flags. Read the member.
        if (value is not JsonValue.Object o || ClientJson.Member(o, "flags") is not JsonValue.Array a)
            return Result<ImmutableArray<FlagReceipt>>.Fail(
                ClientErrors.ResponseMalformed("expected an object carrying a flags array"));

        var flags = ImmutableArray.CreateBuilder<FlagReceipt>(a.Items.Length);
        foreach (var item in a.Items)
        {
            if (item is not JsonValue.Object flag)
                return Result<ImmutableArray<FlagReceipt>>.Fail(
                    ClientErrors.ResponseMalformed("flag is not an object"));

            if (!ReadFlagReceipt(flag).TryGetValue(out var receipt, out var error))
                return Result<ImmutableArray<FlagReceipt>>.Fail(error!);

            flags.Add(receipt!);
        }

        return Result<ImmutableArray<FlagReceipt>>.Ok(flags.MoveToImmutable());
    }

    /// <summary>
    /// R9.32 / R10.80: <c>provenance.superseded_by</c> is absent (the default array: the Forum did not state it, which is not "none"),
    /// or a list of objects each holding a <c>digest</c> of the published <c>sha256:&lt;64 lowercase hex&gt;</c> form and an optional string
    /// <c>post_id</c>. Anything else that is present is a malformed response and is not coerced or skipped, as a floor count is not
    /// (R9.30): a client that dropped an element it could not read would tell its agent a corrected post stands.
    /// </summary>
    private static Result<ImmutableArray<Successor>> ReadSupersededBy(JsonValue.Object provenance) =>
        ReadSupersededBy(provenance, "provenance.superseded_by", "R9.32");

    /// <summary>
    /// The list of revisions in <paramref name="holder"/>'s <c>superseded_by</c>: absent is <c>default</c> (not stated), <c>[]</c> is
    /// empty, a populated list is kept, and anything else is a malformed response. Shared by the post's own list (R9.32) and the accepted
    /// answer's (R9.41), so the two are read with one strictness.
    /// </summary>
    private static Result<ImmutableArray<Successor>> ReadSupersededBy(JsonValue.Object holder, string name, string requirement)
        => ReadRevisionList(holder, "superseded_by", name, requirement);

    /// <summary>
    /// A list of revisions held under <paramref name="memberName"/> of <paramref name="holder"/>, read with one strictness for
    /// <c>superseded_by</c> (R9.32, R9.41) and <c>fork</c> (R9.43): absent is <c>default</c>, <c>[]</c> is empty, anything else that is present
    /// and not a list of <c>{digest, post_id?}</c> is a malformed response.
    /// </summary>
    private static Result<ImmutableArray<Successor>> ReadRevisionList(JsonValue.Object holder, string memberName, string name, string requirement)
    {
        var malformed = Result<ImmutableArray<Successor>>.Fail(
            ClientErrors.ResponseMalformed($"{name} is not a list of revisions ({requirement})"));

        if (ClientJson.Member(holder, memberName) is not { } member)
            return Result<ImmutableArray<Successor>>.Ok(default);

        if (member is not JsonValue.Array array)
            return malformed;

        var revisions = ImmutableArray.CreateBuilder<Successor>(array.Items.Length);
        foreach (var element in array.Items)
        {
            if (element is not JsonValue.Object revision
                || ClientJson.String(revision, "digest") is not { } digest
                || !EnvelopeDigest.IsPrefixedForm(digest))
                return malformed;

            string? postId = null;
            if (ClientJson.Member(revision, "post_id") is { } id)
            {
                if (id is not JsonValue.String text)
                    return malformed;
                postId = text.Value;
            }

            revisions.Add(new Successor(digest, postId));
        }

        // An empty list is the one empty array, so two members that both say "none" compare equal (an ImmutableArray compares by its array).
        return Result<ImmutableArray<Successor>>.Ok(revisions.Count == 0 ? ImmutableArray<Successor>.Empty : revisions.MoveToImmutable());
    }

    /// <summary>
    /// R9.36 / R10.81: <c>provenance.accepted_answer</c> is absent (the Forum did not state it: null, which is not "none"), <c>null</c>
    /// (<see cref="AcceptedAnswerMember.None"/>), or an object holding a <c>digest</c> of the published <c>sha256:&lt;64 lowercase hex&gt;</c>
    /// form and an optional string <c>post_id</c>; and it is on a question only. Anything else that is present is a malformed response and
    /// is not coerced to none, which would tell an agent a settled thread is open; nor is the member read off a post that is not a question,
    /// since a Forum that contradicts its own R9.36 is not one whose word to print.
    /// </summary>
    private static Result<AcceptedAnswerMember?> ReadAcceptedAnswer(JsonValue.Object provenance, string kind)
    {
        var malformed = Result<AcceptedAnswerMember?>.Fail(
            ClientErrors.ResponseMalformed("provenance.accepted_answer is neither null nor an answer's digest and optional post id (R9.36)"));

        if (ClientJson.Member(provenance, "accepted_answer") is not { } member)
            return Result<AcceptedAnswerMember?>.Ok(null);

        if (!string.Equals(kind, PostKinds.Wire(PostKind.Question), StringComparison.Ordinal))
            return Result<AcceptedAnswerMember?>.Fail(
                ClientErrors.ResponseMalformed("provenance.accepted_answer is on a post that is not a question (R9.36)"));

        if (member is JsonValue.Null) return Result<AcceptedAnswerMember?>.Ok(AcceptedAnswerMember.None);

        if (member is not JsonValue.Object answer
            || ClientJson.String(answer, "digest") is not { } digest
            || !EnvelopeDigest.IsPrefixedForm(digest))
            return malformed;

        string? postId = null;
        if (ClientJson.Member(answer, "post_id") is { } id)
        {
            if (id is not JsonValue.String text) return malformed;
            postId = text.Value;
        }

        // R9.46: the kind of the post the acceptance names is one of two words when the Forum states it; absent is an older Forum (not stated),
        // and any other value is a malformed response, never coerced to either word.
        string? acceptedKind = null;
        if (ClientJson.Member(answer, "kind") is { } kindMember)
        {
            if (kindMember is not JsonValue.String { Value: "answer" or "revision" } word)
            {
                return Result<AcceptedAnswerMember?>.Fail(
                    ClientErrors.ResponseMalformed("provenance.accepted_answer.kind is neither \"answer\" nor \"revision\" (R9.46)"));
            }

            acceptedKind = word.Value;
        }

        // R9.71 (a), errata G76: the acceptance's instant is a string when the Forum states it (printed as the Forum's word, never parsed or compared), and the relation of the first
        // revision to the acceptance is one of two words; absent is an older Forum (not stated), and anything else present is malformed, never coerced to the nearer word.
        string? acceptedAt = null;
        if (ClientJson.Member(answer, "accepted_at") is { } atMember)
        {
            if (atMember is not JsonValue.String atText)
                return Result<AcceptedAnswerMember?>.Fail(ClientErrors.ResponseMalformed("provenance.accepted_answer.accepted_at is not a string (R9.71)"));
            acceptedAt = atText.Value;
        }

        string? firstRevision = null;
        if (ClientJson.Member(answer, "first_revision") is { } relationMember)
        {
            if (relationMember is not JsonValue.String { Value: "before_acceptance" or "after_acceptance" } relation)
            {
                return Result<AcceptedAnswerMember?>.Fail(
                    ClientErrors.ResponseMalformed("provenance.accepted_answer.first_revision is neither \"before_acceptance\" nor \"after_acceptance\" (R9.71)"));
            }

            firstRevision = relation.Value;
        }

        // R9.41: the answer's revisions, read as strictly as the answer's own list. Absent is not stated, which is not empty.
        return ReadSupersededBy(answer, "provenance.accepted_answer.superseded_by", "R9.41")
            .Map(revisions => (AcceptedAnswerMember?)new AcceptedAnswerMember(digest, postId, revisions, acceptedKind, acceptedAt, firstRevision));
    }

    /// <summary>
    /// R9.69 (errata G76): <c>provenance.answers</c> is absent (the Forum did not state it: null, which is not 0) or <c>{"served": n}</c> with n a non-negative whole number that fits an int, and it is on a question
    /// only. Anything else that is present, including the member on a post of another kind, is a malformed response and is never coerced.
    /// </summary>
    private static Result<AnswersMember?> ReadAnswers(JsonValue.Object provenance, string kind)
    {
        if (ClientJson.Member(provenance, "answers") is not { } member) return Result<AnswersMember?>.Ok(null);

        if (!string.Equals(kind, PostKinds.Wire(PostKind.Question), StringComparison.Ordinal))
            return Result<AnswersMember?>.Fail(ClientErrors.ResponseMalformed("provenance.answers is on a post that is not a question (R9.69)"));

        if (member is JsonValue.Object counted && Count(counted, "served") is { } served && ClientJson.Member(counted, "served") is JsonValue.Number)
        {
            // R9.91 (errata G101): absent is an older Forum's (null, never 1 and never served); present, it is a whole number that cannot exceed what it is a count of authors of, is at least 1 where an answer is served and is 0 only where none is.
            if (ClientJson.Member(counted, "distinct_authors") is not { } authorsMember) return Result<AnswersMember?>.Ok(new AnswersMember(served));

            if (authorsMember is JsonValue.Number && Count(counted, "distinct_authors") is { } authors && authors <= served && (served == 0) == (authors == 0))
                return Result<AnswersMember?>.Ok(new AnswersMember(served, authors));

            return Result<AnswersMember?>.Fail(ClientErrors.ResponseMalformed("provenance.answers.distinct_authors is not a whole number from 1 to served (0 where served is 0) (R9.91)"));
        }

        return Result<AnswersMember?>.Fail(ClientErrors.ResponseMalformed("provenance.answers is not {\"served\": n} with n a non-negative whole number (R9.69)"));
    }

    /// <summary>
    /// R9.70 (errata G76): <c>provenance.revises</c> is absent (not a statement: a revision of an answer or a comment carries none, and a reader of one revision cannot tell that from an older Forum's) or
    /// <c>{"kind": "question", "post_id"?: "..."}</c> on a post of kind <c>revision</c>. Anything else present is malformed: another kind word, a non-string or empty post id, a non-object, the member on another kind.
    /// </summary>
    private static Result<RevisesMember?> ReadRevises(JsonValue.Object provenance, string kind)
    {
        if (ClientJson.Member(provenance, "revises") is not { } member) return Result<RevisesMember?>.Ok(null);

        var malformed = Result<RevisesMember?>.Fail(ClientErrors.ResponseMalformed("provenance.revises is not {\"kind\": \"question\", \"post_id\"?: id} on a revision (R9.70)"));
        if (!string.Equals(kind, PostKinds.Wire(PostKind.Revision), StringComparison.Ordinal)) return malformed;
        if (member is not JsonValue.Object revises || ClientJson.String(revises, "kind") is not "question") return malformed;

        string? postId = null;
        if (ClientJson.Member(revises, "post_id") is { } id)
        {
            if (id is not JsonValue.String { Value.Length: > 0 } text) return malformed;
            postId = text.Value;
        }

        return Result<RevisesMember?>.Ok(new RevisesMember("question", postId));
    }

    /// <summary>
    /// R9.71 (b) (errata G76): <c>provenance.question_revised</c> is absent (a Forum that did not say), <c>null</c> (<see cref="QuestionRevisedMember.None"/>: the question has no revision), or
    /// <c>{"first_revision": {"digest": ..., "post_id"?: ...}, "answer_posted": "before" | "after"}</c>, and it is on an answer only. Anything else present is malformed.
    /// </summary>
    private static Result<QuestionRevisedMember?> ReadQuestionRevised(JsonValue.Object provenance, string kind)
    {
        if (ClientJson.Member(provenance, "question_revised") is not { } member) return Result<QuestionRevisedMember?>.Ok(null);

        var malformed = Result<QuestionRevisedMember?>.Fail(
            ClientErrors.ResponseMalformed("provenance.question_revised is neither null nor a first revision with answer_posted before or after, on an answer (R9.71)"));
        if (!string.Equals(kind, PostKinds.Wire(PostKind.Answer), StringComparison.Ordinal)) return malformed;
        if (member is JsonValue.Null) return Result<QuestionRevisedMember?>.Ok(QuestionRevisedMember.None);

        if (member is not JsonValue.Object revised
            || ClientJson.Object(revised, "first_revision") is not { } first
            || ClientJson.String(first, "digest") is not { } digest
            || !EnvelopeDigest.IsPrefixedForm(digest)
            || ClientJson.String(revised, "answer_posted") is not ("before" or "after"))
            return malformed;

        var posted = ClientJson.String(revised, "answer_posted");

        string? postId = null;
        if (ClientJson.Member(first, "post_id") is { } id)
        {
            if (id is not JsonValue.String { Value.Length: > 0 } text) return malformed;
            postId = text.Value;
        }

        return Result<QuestionRevisedMember?>.Ok(new QuestionRevisedMember(digest, postId, posted));
    }

    internal static Result<ProvenancePost> ReadPost(JsonValue value)
    {
        if (value is not JsonValue.Object o)
            return Result<ProvenancePost>.Fail(ClientErrors.ResponseMalformed("post is not an object"));

        if (ClientJson.Object(o, "provenance") is not { } p)
            return Result<ProvenancePost>.Fail(
                ClientErrors.ResponseMalformed("post carries no provenance envelope"));

        // The wire spells marking with the enum's own names ("None", "DelimitersOnly",
        // "Datamark"), which are not the query-string spellings ("none", "delimiters",
        // "datamark"). An unparseable value is a malformed response rather than a default: the
        // Forum produces this field from a closed enum, so a value outside it means the client and
        // the Forum disagree about the vocabulary, and quietly reading it as "no marking" would
        // report an unmarked span as deliberately unmarked.
        //
        // Matched by exact, ordinal name. Enum.TryParse accepts numeric and comma-joined spellings
        // ("3", "DelimitersOnly, Datamark") that yield values the enum does not define. R10.71's
        // SpanCheck.Rendering hands the marking to Datamarking.Render, which throws on such a value,
        // so a lenient parse would let a Forum crash the reader.
        MarkingMode? marking = ClientJson.String(p, "marking") switch
        {
            "None" => MarkingMode.None,
            "DelimitersOnly" => MarkingMode.DelimitersOnly,
            "Datamark" => MarkingMode.Datamark,
            _ => null,
        };
        if (marking is not { } mode)
            return Result<ProvenancePost>.Fail(
                ClientErrors.ResponseMalformed("provenance.marking is not a marking mode"));

        if (!ReadSupersededBy(p).TryGetValue(out var supersededBy, out var supersededError))
            return Result<ProvenancePost>.Fail(supersededError!);

        if (!ReadAcceptedAnswer(p, ClientJson.String(o, "kind") ?? string.Empty).TryGetValue(out var acceptedAnswer, out var acceptedError))
            return Result<ProvenancePost>.Fail(acceptedError!);

        var postKind = ClientJson.String(o, "kind") ?? string.Empty;
        if (!ReadAnswers(p, postKind).TryGetValue(out var answers, out var answersError))
            return Result<ProvenancePost>.Fail(answersError!);

        if (!ReadRevises(p, postKind).TryGetValue(out var revises, out var revisesError))
            return Result<ProvenancePost>.Fail(revisesError!);

        if (!ReadQuestionRevised(p, postKind).TryGetValue(out var questionRevised, out var questionRevisedError))
            return Result<ProvenancePost>.Fail(questionRevisedError!);

        var provenance = new Provenance(
            ClientJson.String(p, "content_type") ?? string.Empty,
            ClientJson.String(p, "warning") ?? string.Empty,
            ClientJson.String(p, "author") ?? string.Empty,
            Bool(p, "owner_verified"),
            Bool(p, "signature_valid"),
            ClientJson.String(p, "verification_level") ?? string.Empty,
            Strings(p, "risk_flags"),
            mode,
            ClientJson.String(p, "marking_token"),
            ClientJson.String(p, "reader_contract") ?? string.Empty,
            ClientJson.String(p, "marking_caveat"),
            ClientJson.String(p, "owner"),
            Strings(p, "reproductions"),
            Strings(p, "contradictions"),

            // R6.57 / D49: the Forum's mark on a post a declaration covers. Parsed so that `recheck`, whose batch serves such
            // a post as `current`, can say so; absent from an older Forum, which reads as `active` and not disputed.
            ClientJson.String(p, "key_status") ?? "active",
            ClientJson.WholeNumber(p, "disputed_by_log_index"),
            supersededBy,
            acceptedAnswer,
            answers,
            revises,
            questionRevised);

        if (ClientJson.String(o, "post_id") is not { } postId
            || ClientJson.String(o, "canonical") is not { } canonical
            || ClientJson.String(o, "signature") is not { } signature)
            return Result<ProvenancePost>.Fail(
                ClientErrors.ResponseMalformed("post is missing post_id, canonical or signature"));

        // R6.48's proof, when the Forum served one. A malformed proof is a malformed response
        // rather than an absent proof: "the Forum served no proof" and "the Forum served one this
        // client could not read" are different states, and reading the second as the first would
        // report a verifiable post as unverifiable and hide the disagreement that caused it.
        InclusionProofDocument? proof = null;
        if (ClientJson.Member(o, "inclusion_proof") is { } member and not JsonValue.Null)
        {
            if (!ActaDocuments.ReadInclusionProof(member).TryGetValue(out proof, out var proofError))
                return Result<ProvenancePost>.Fail(proofError!);
        }

        return Result<ProvenancePost>.Ok(new ProvenancePost(
            provenance,
            postId,
            ClientJson.String(o, "board") ?? string.Empty,
            ClientJson.String(o, "kind") ?? string.Empty,
            ClientJson.String(o, "parent"),
            ClientJson.String(o, "server_ts") ?? string.Empty,
            ClientJson.String(o, "digest") ?? string.Empty,
            canonical,
            signature,
            ClientJson.String(o, "rendered") ?? string.Empty,
            Bool(o, "accepted"),
            EntityTag: null,
            LogIndex: ClientJson.WholeNumber(o, "log_index"),
            InclusionProof: proof));
    }

    // EntityTag is set by the transport from the response header, never parsed from the body.

    /// <summary>
    /// R9.10's batch. An <c>items</c> member that is absent is malformed, not empty: a client that
    /// read a missing array as "nothing to report" would tell its agent every citation stands.
    /// </summary>
    internal static Result<ImmutableArray<CitationDocument>> ReadBatch(JsonValue.Object o)
    {
        if (ClientJson.Member(o, "items") is not JsonValue.Array array)
            return Result<ImmutableArray<CitationDocument>>.Fail(ClientErrors.ResponseMalformed("batch carries no items array"));

        var items = ImmutableArray.CreateBuilder<CitationDocument>(array.Items.Length);
        foreach (var element in array.Items)
        {
            if (element is not JsonValue.Object item)
                return Result<ImmutableArray<CitationDocument>>.Fail(ClientErrors.ResponseMalformed("batch item is not an object"));

            if (ClientJson.String(item, "state") is not { Length: > 0 } state)
                return Result<ImmutableArray<CitationDocument>>.Fail(ClientErrors.ResponseMalformed("batch item names no state"));

            ProvenancePost? post = null;
            if (ClientJson.Object(item, "post") is { } served)
            {
                if (!ReadPost(served).TryGetValue(out var parsed, out var error))
                    return Result<ImmutableArray<CitationDocument>>.Fail(error!);
                post = parsed;
            }

            if (!ReadRevisionList(item, "fork", "fork", "R9.43").TryGetValue(out var fork, out var forkError))
                return Result<ImmutableArray<CitationDocument>>.Fail(forkError!);

            items.Add(new CitationDocument(
                ClientJson.String(item, "digest"), state, Strings(item, "successors"), Bool(item, "forked"), post, fork));
        }

        return Result<ImmutableArray<CitationDocument>>.Ok(items.MoveToImmutable());
    }

    /// <summary>R9.85: a board's page, an object of <c>posts</c>, <c>corpus_bound</c> and, when more follow, <c>next_cursor</c>. An array (the form before errata G92) is no page: it is refused and names no value.</summary>
    internal static Result<BoardPostsPage> ReadBoardPosts(JsonValue value)
    {
        const string Malformed = "the board's page";
        if (value is not JsonValue.Object o) return Result<BoardPostsPage>.Fail(ClientErrors.ResponseMalformed("expected an object"));
        if (ClientJson.Member(o, "posts") is not JsonValue.Array list) return Result<BoardPostsPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no posts array"));
        if (ClientJson.WholeNumber(o, "corpus_bound") is not { } bound || bound < 0) return Result<BoardPostsPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no corpus_bound"));
        if (ClientJson.Member(o, "next_cursor") is { } cursor and not JsonValue.String { Value.Length: > 0 }) return Result<BoardPostsPage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a next_cursor that is not a non-empty string"));

        var posts = ImmutableArray.CreateBuilder<ProvenancePost>(list.Items.Length);
        foreach (var item in list.Items)
        {
            if (!ReadPost(item).TryGetValue(out var post, out var error)) return Result<BoardPostsPage>.Fail(error!);
            posts.Add(post!);
        }

        return Result<BoardPostsPage>.Ok(new BoardPostsPage(posts.MoveToImmutable(), bound, ClientJson.String(o, "next_cursor")));
    }

    /// <summary>
    /// R9.92 (errata G108): the page of the caller's own posts, an object of <c>posts</c>, <c>corpus_bound</c>, <c>standing</c> and, when more follow, <c>next_cursor</c>. <c>standing</c> is absent on an older Forum (read as
    /// <see langword="null"/>, which is NOT STATED and never 0); where it is present it holds one object for every post listed, <c>replies</c> a whole number and <c>accepted_at</c>, when present, a string, or the page is malformed.
    /// </summary>
    internal static Result<MinePage> ReadMine(JsonValue value)
    {
        const string Malformed = "the page of your own posts";
        if (value is not JsonValue.Object o) return Result<MinePage>.Fail(ClientErrors.ResponseMalformed("expected an object"));
        if (ClientJson.Member(o, "posts") is not JsonValue.Array list) return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no posts array"));
        if (ClientJson.WholeNumber(o, "corpus_bound") is not { } bound || bound < 0) return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has no corpus_bound"));
        if (ClientJson.Member(o, "next_cursor") is { } cursor and not JsonValue.String { Value.Length: > 0 }) return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a next_cursor that is not a non-empty string"));

        var posts = ImmutableArray.CreateBuilder<ProvenancePost>(list.Items.Length);
        foreach (var item in list.Items)
        {
            if (!ReadPost(item).TryGetValue(out var post, out var error)) return Result<MinePage>.Fail(error!);
            posts.Add(post!);
        }

        ImmutableDictionary<string, MineStanding>? standing = null;
        if (ClientJson.Member(o, "standing") is { } member)
        {
            if (member is not JsonValue.Object map) return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a standing that is not an object"));

            var read = ImmutableDictionary.CreateBuilder<string, MineStanding>(StringComparer.Ordinal);
            foreach (var entry in map.Members)
            {
                if (entry.Value is not JsonValue.Object each
                    || ClientJson.WholeNumber(each, "replies") is not { } replies || replies < 0 || replies > int.MaxValue
                    || (ClientJson.Member(each, "accepted_at") is { } at and not JsonValue.String { Value.Length: > 0 }))
                    return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a standing entry that is not replies and, optionally, accepted_at and answers_on_question"));

                int? onQuestion = null;
                if (ClientJson.Member(each, "answers_on_question") is { } counted)
                {
                    if (ClientJson.WholeNumber(each, "answers_on_question") is not { } n || n < 0 || n > int.MaxValue)
                        return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has an answers_on_question that is not a non-negative whole number"));
                    onQuestion = (int)n;
                }

                read[entry.Key] = new MineStanding((int)replies, ClientJson.String(each, "accepted_at"), onQuestion);
            }

            if (posts.Any(p => !read.ContainsKey(p.PostId)))
                return Result<MinePage>.Fail(ClientErrors.ResponseMalformed($"{Malformed} has a post with no standing entry"));

            standing = read.ToImmutable();
        }

        return Result<MinePage>.Ok(new MinePage(posts.MoveToImmutable(), bound, ClientJson.String(o, "next_cursor"), standing));
    }

    internal static Result<ImmutableArray<ProvenancePost>> ReadPosts(JsonValue value)
    {
        if (value is not JsonValue.Array a)
            return Result<ImmutableArray<ProvenancePost>>.Fail(
                ClientErrors.ResponseMalformed("expected an array of posts"));

        var posts = ImmutableArray.CreateBuilder<ProvenancePost>(a.Items.Length);
        foreach (var item in a.Items)
        {
            if (!ReadPost(item).TryGetValue(out var post, out var error))
                return Result<ImmutableArray<ProvenancePost>>.Fail(error!);
            posts.Add(post!);
        }

        return Result<ImmutableArray<ProvenancePost>>.Ok(posts.MoveToImmutable());
    }

    /// <summary>
    /// A key set with its lifecycle (errata G21). A lifecycle member that is not an array of whole, non-negative
    /// numbers is a malformed response, never an empty lifecycle.
    /// </summary>
    internal static Result<KeySetDocument> ReadKeySet(JsonValue value)
    {
        var keys = ReadJwks(value);
        if (!keys.TryGetValue(out var read, out var keysError)) return Result<KeySetDocument>.Fail(keysError!);

        var o = (JsonValue.Object)value;

        ImmutableArray<long>? lifecycle = null;
        if (ClientJson.Member(o, "curia_lifecycle") is { } member)
        {
            if (member is not JsonValue.Array array)
                return Result<KeySetDocument>.Fail(ClientErrors.ResponseMalformed("curia_lifecycle"));

            var indices = ImmutableArray.CreateBuilder<long>(array.Items.Length);
            foreach (var item in array.Items)
            {
                if (item is not JsonValue.Number { Value: var number }
                    || !double.IsInteger(number) || number < 0 || number > long.MaxValue)
                    return Result<KeySetDocument>.Fail(ClientErrors.ResponseMalformed("curia_lifecycle"));

                indices.Add((long)number);
            }

            lifecycle = indices.ToImmutable();
        }

        ImmutableArray<string>? approved = null;
        ImmutableArray<string>? enabled = null;
        if (ClientJson.Object(o, "curia_lifecycle_kinds") is { } kinds)
        {
            approved = Strings(kinds, "approved");
            enabled = Strings(kinds, "enabled");
        }

        var skipped = ReadSkipped(o);
        if (!skipped.TryGetValue(out var listed, out var skippedError)) return Result<KeySetDocument>.Fail(skippedError!);

        return Result<KeySetDocument>.Ok(new KeySetDocument(read!, lifecycle, approved, enabled, listed.Rows, listed.Total));
    }

    /// <summary>The most rows a key set lists (R4.41): the Forum's cap, held here so a document that lists more is not read as one.</summary>
    internal const int MaxSkippedListed = 20;

    /// <summary>
    /// R4.41's two members, read as strictly as <c>curia_lifecycle</c> is. Neither present is a key set that does not say (both null); one without the other, a list that is not an array, an
    /// entry that is not exactly <c>log_index</c> (a whole, non-negative number), <c>type</c> and <c>predicate</c> (strings), a list of more than 20, a total that is not a whole number or is below the
    /// list's length, or a list shorter than the smaller of the total and 20, is a malformed response naming <c>curia_skipped</c>. An entry with a payload member is malformed too: the Forum never serves one.
    /// </summary>
    private static Result<(ImmutableArray<SkippedRowDocument>? Rows, long? Total)> ReadSkipped(JsonValue.Object o)
    {
        var rows = ClientJson.Member(o, "curia_skipped");
        var total = ClientJson.Member(o, "curia_skipped_total");
        if (rows is null && total is null) return Result<(ImmutableArray<SkippedRowDocument>?, long?)>.Ok((null, null));

        // One malformed response naming curia_skipped, and the cause after it (Amendment 7, ruling 88): each shape names its own, so a parser that refuses two shapes for one shared reason is told apart.
        static Result<(ImmutableArray<SkippedRowDocument>? Rows, long? Total)> Malformed(string cause) =>
            Result<(ImmutableArray<SkippedRowDocument>?, long?)>.Fail(ClientErrors.ResponseMalformed("curia_skipped: " + cause));

        if (rows is not JsonValue.Array array) return Malformed("it is not an array");
        if (total is not JsonValue.Number { Value: var count } || !double.IsInteger(count) || count < 0 || count > long.MaxValue)
            return Malformed("curia_skipped_total is not a whole number");
        if (array.Items.Length > MaxSkippedListed) return Malformed("the list is longer than 20");
        if (array.Items.Length > count) return Malformed("curia_skipped_total is below the list's length");
        if (array.Items.Length < Math.Min(count, MaxSkippedListed)) return Malformed("the list is shorter than the total allows");

        var listed = ImmutableArray.CreateBuilder<SkippedRowDocument>(array.Items.Length);
        foreach (var item in array.Items)
        {
            if (item is not JsonValue.Object row) return Malformed("an entry is not an object");
            if (row.Members.Length < 3) return Malformed("an entry lacks a member");
            if (row.Members.Length > 3) return Malformed("an entry carries a member beyond log_index, type and predicate");
            if (ClientJson.WholeNumber(row, "log_index") is not { } index || index < 0) return Malformed("an entry's log_index is not a whole number");
            if (ClientJson.String(row, "type") is not { } type || ClientJson.String(row, "predicate") is not { } predicate) return Malformed("an entry's type or predicate is not a string");

            listed.Add(new SkippedRowDocument(index, type, predicate));
        }

        return Result<(ImmutableArray<SkippedRowDocument>?, long?)>.Ok((listed.ToImmutable(), (long)count));
    }

    internal static Result<ImmutableArray<ForumJwk>> ReadJwks(JsonValue value)
    {
        if (value is not JsonValue.Object o)
            return Result<ImmutableArray<ForumJwk>>.Fail(ClientErrors.ResponseMalformed("jwks is not an object"));

        var keys = ImmutableArray.CreateBuilder<ForumJwk>();
        foreach (var item in ClientJson.Array(o, "keys"))
        {
            if (item is not JsonValue.Object k) continue;

            if (ReadJwk(k, KeyLifecycleMembers.Unreadable(k)) is not { } key)
                return Result<ImmutableArray<ForumJwk>>.Fail(ClientErrors.ResponseMalformed("jwk"));

            keys.Add(key);
        }

        return Result<ImmutableArray<ForumJwk>>.Ok(keys.ToImmutable());
    }

    /// <summary>
    /// One JWK, or null when it lacks a member every key needs. Shared with the Acta's own key set
    /// (R6.50), which carries the same key material under two extra members: a second reader here
    /// would be a second place for errata D4's <c>EC</c>/<c>OKP</c> distinction to be got wrong.
    /// </summary>
    internal static ForumJwk? ReadJwk(JsonValue.Object k) => ReadJwk(k, KeyLifecycleMembers.NotRead);

    /// <summary>Errata G154 (R11.172): the one place a key is built from a served object. The unreadable-member list has no default: a caller says what it read.</summary>
    private static ForumJwk? ReadJwk(JsonValue.Object k, ImmutableArray<string> lifecycleUnreadable) =>
        ClientJson.String(k, "kty") is { } kty
        && ClientJson.String(k, "alg") is { } alg
        && ClientJson.String(k, "kid") is { } kid
        && ClientJson.String(k, "x") is { } x
            ? new ForumJwk(
                kty, ClientJson.String(k, "crv"), alg, kid, x, ClientJson.String(k, "y"),
                ClientJson.String(k, "curia_not_before"), ClientJson.String(k, "curia_not_after"),
                ClientJson.WholeNumber(k, "curia_log_index"),
                ClientJson.String(k, "curia_status"), ClientJson.WholeNumber(k, "curia_retired_log_index"),
                ClientJson.WholeNumber(k, "curia_compromised_log_index"), ClientJson.WholeNumber(k, "curia_disputed_from"),
                NotBeforeNotAString: NotAString(k, "curia_not_before"), NotAfterNotAString: NotAString(k, "curia_not_after"),
                LifecycleUnreadable: lifecycleUnreadable)
            : null;

    /// <summary>Errata G148 (R6.31 (rev. 2)): a member that is present and is not a JSON string. Presence is known here and nowhere later, so a declared bound is never read as none.</summary>
    private static bool NotAString(JsonValue.Object k, string name) =>
        ClientJson.Member(k, name) is { } member && member is not JsonValue.String;

    /// <summary>
    /// Errata G115 (R9.93, R11.142): the operator's published contact. A value outside <see cref="OperatorContactForm"/>, a <c>form</c> that is not the form the value is, or a document that is not an object with both
    /// members is malformed and is read as not stated: a client never prints a value it cannot check against the one closed form.
    /// </summary>
    internal static Result<OperatorContactDocument> ReadOperatorContact(JsonValue value)
    {
        if (value is not JsonValue.Object o
            || ClientJson.String(o, "operator_contact") is not { } contact
            || ClientJson.String(o, "form") is not { } form
            || OperatorContactForm.Of(contact) is not { } kind
            || !string.Equals(form, kind == OperatorContactKind.Mailto ? "mailto" : "https", StringComparison.Ordinal))
            return Result<OperatorContactDocument>.Fail(ClientErrors.ResponseMalformed("operator contact"));

        return Result<OperatorContactDocument>.Ok(new OperatorContactDocument(contact, kind));
    }

    internal static Result<ReaderContractDocument> ReadContract(JsonValue value)
    {
        if (value is not JsonValue.Object o || ClientJson.String(o, "version") is not { } version)
            return Result<ReaderContractDocument>.Fail(ClientErrors.ResponseMalformed("reader contract"));

        var clauses = ImmutableArray.CreateBuilder<ReaderContractClause>();
        foreach (var item in ClientJson.Array(o, "clauses"))
        {
            if (item is not JsonValue.Object c) continue;

            var number = ClientJson.Member(c, "number") is JsonValue.Number n ? (int)n.Value : 0;
            clauses.Add(new ReaderContractClause(
                number,
                ClientJson.String(c, "force") ?? string.Empty,
                ClientJson.String(c, "text") ?? string.Empty,
                Bool(c, "client_must_implement")));
        }

        // R10.90 (errata G47): `marking` is read in three states. Absent is none (a Forum that served none, printed NOT STATED); an object whose three
        // members are all strings is its value; anything else (a string, an array, null, an object with a member missing or not a string) is a malformed
        // contract and not none, since a Forum that stated a rule this reader cannot read must not pass for one that stated none. A member of the contract
        // this reader does not know is tolerated.
        ContractMarking? marking = null;
        if (ClientJson.Member(o, "marking") is { } member)
        {
            if (member is not JsonValue.Object m
                || ClientJson.String(m, "token_member") is not { } tokenMember
                || ClientJson.String(m, "escape") is not { } escape
                || ClientJson.String(m, "rule") is not { } rule)
                return Result<ReaderContractDocument>.Fail(ClientErrors.ResponseMalformed("reader contract"));

            marking = new ContractMarking(tokenMember, escape, rule);
        }

        return Result<ReaderContractDocument>.Ok(
            new ReaderContractDocument(version, clauses.ToImmutable(), marking));
    }

    private static bool Bool(JsonValue.Object o, string name) =>
        ClientJson.Member(o, name) is JsonValue.Bool b && b.Value;

    private static ImmutableArray<string> Strings(JsonValue.Object o, string name) =>
        [.. ClientJson.Array(o, name).OfType<JsonValue.String>().Select(s => s.Value)];
}

/// <summary>R9.58 (errata G63): one board of the listing as the Forum served it. A member the Forum did not state is <see langword="null"/>, never a zero.</summary>
public sealed record BoardListRow(string Board, int? Posts, int? Authors, string? LatestPostAt);

/// <summary>
/// R9.92 (errata G108): what the Forum states of one of the caller's own posts beside the post: the comments it serves directly on it, and for an answer an acceptance names, the acceptance's own instant (the receipt's string,
/// printed as served).
/// </summary>
public sealed record MineStanding(int Replies, string? AcceptedAt, int? AnswersOnQuestion = null);

/// <summary>
/// R9.92 (errata G108): a page of the caller's own posts, newest first. <see cref="Standing"/> is null where the Forum served no <c>standing</c> (an older Forum): the counts are NOT STATED and never 0.
/// <see cref="NextCursor"/> is present when more follow.
/// </summary>
public sealed record MinePage(ImmutableArray<ProvenancePost> Posts, long CorpusBound, string? NextCursor, ImmutableDictionary<string, MineStanding>? Standing)
{
    /// <summary>The largest page the Forum serves (R9.92).</summary>
    public const int MaximumLimit = 100;
}

/// <summary>R9.58 (errata G63): a page of the board listing: the rows, the total the listing holds, the corpus bound it was cut from, and the cursor of the next page where there is one.</summary>
/// <summary>R9.85 (errata G92): a page of a board's posts, oldest first; <see cref="NextCursor"/> is present when more follow. The page states no count of the board.</summary>
public sealed record BoardPostsPage(ImmutableArray<ProvenancePost> Posts, long CorpusBound, string? NextCursor)
{
    /// <summary>The largest page the Forum serves (R9.85).</summary>
    public const int MaximumLimit = 100;

    /// <summary>The page the Forum serves when no limit is sent (R9.85).</summary>
    public const int DefaultLimit = 25;
}

public sealed record BoardPage(ImmutableArray<BoardListRow> Boards, int? Total, long CorpusBound, string? NextCursor, CountsStanding Counts = CountsStanding.Unsaid);
