using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Domain.Authorization;
using Curia.Domain.Primitives;

namespace Curia.Client;

/// <summary>
/// What kind of refusal this is, which is the only thing a caller can actually act on.
///
/// <para>The Forum answers a refused write with an HTTP status and a slug, and the two together
/// carry a distinction that matters more than either alone: <c>403 table-10/denied</c> means
/// <i>you will never be allowed this at your tier</i>, while <c>403
/// table-11/rate-budget-exhausted</c> means <i>wait until tomorrow</i>. Flattening both into
/// "forbidden" is how a client turns a temporary limit into an abandoned task and a permanent one
/// into an infinite retry loop.</para>
/// </summary>
public enum RefusalKind
{
    /// <summary>A fault on this side: no profile, unreadable key, bad arguments.</summary>
    Local,

    /// <summary>
    /// The Forum could not be reached at all, or something that is not the Forum answered. A 403
    /// with no Forum problem document lands here rather than in <see cref="Authorization"/>: the
    /// remedy for both is the address, not the agent's standing.
    /// </summary>
    Transport,

    /// <summary>A response arrived that this client could not parse.</summary>
    Malformed,

    /// <summary>401. The token, the assertion, or the DPoP proof did not satisfy the Forum.</summary>
    Authentication,

    /// <summary>403 with a Table 10 or quarantine denial. Retrying will not help; whether anything else does depends on the cause, which the summary says (D37).</summary>
    Authorization,

    /// <summary>
    /// 403 with <c>table-11/rate-budget-exhausted</c> or, for a flag, <c>table-11/flag-budget-exhausted</c> or, for an acceptance, <c>table-11/accept-budget-exhausted</c>
    /// (R7.22). Today's budget is spent; tomorrow it is not.
    /// </summary>
    RateBudget,

    /// <summary>
    /// 400 or 422: the submission itself is the problem. ADMIT rejected the bytes, or SCREEN
    /// found credential material. Not retryable without changing the content.
    /// </summary>
    Content,

    /// <summary>404.</summary>
    NotFound,

    /// <summary>
    /// 409. Something is already registered under that identifier; or, for
    /// <c>curia/flag/raise-in-flight</c>, another flag by this agent is still being recorded and the
    /// flag may be sent again (R7.22).
    /// </summary>
    Conflict,

    /// <summary>5xx.</summary>
    ServerFault,

    /// <summary>
    /// 429, whatever its body and whoever issued it (errata G105, R11.133): a limit, "not now, and nothing about you changed". Neither a fault of the Forum, a response that could not be read, a tier denial nor
    /// a spent daily budget; the problem's type says whose limit it was, and <see cref="Refusal.WaitSeconds"/> is the wait the answer stated, when it stated one.
    /// </summary>
    Limited,
}

/// <summary>
/// A refused call: the classification, the HTTP status where there was one, and the Forum's own
/// problem document verbatim.
///
/// <para>The Forum's slug is passed through unaltered rather than translated. A client that
/// rewrote <c>curia/ingest/screening-rejected</c> into its own vocabulary would make its user
/// unable to search the specification for what happened.</para>
///
/// <para><paramref name="Unheard"/> (errata G55, R11.77): the request was sent and no response was read from the Forum. False for every refusal built today.</para>
/// </summary>
public sealed record Refusal(RefusalKind Kind, int Status, Error Error, Canon.Json.JsonValue? Document = null, bool Unheard = false)
{
    /// <summary>
    /// Which act this refusal refused (errata G58, R11.80): set by <see cref="ForumSession"/> where it knows which call it made; <see cref="ActContext.Other"/> for a
    /// refusal it did not set it on. A resend is its own value (plan ruling 35), and <see cref="Summary"/> words it.
    /// </summary>
    public ActContext Act { get; init; } = ActContext.Other;

    /// <summary>
    /// The wait a <see cref="RefusalKind.Limited"/> answer stated in <c>Retry-After</c> (errata G105, R11.133): whole seconds only, at most 60, read by <see cref="LimitWording.RetryAfter"/>; null where the answer
    /// stated none, or stated it in a form that is not whole seconds. What is printed is this number and never the header's text.
    /// </summary>
    public int? WaitSeconds { get; init; }

    /// <summary>What the client did when a limit answered (Amendment 2, ruling 1), from the call it made and never from the body: read by <see cref="LimitWording.Sentence"/>.</summary>
    public LimitCall Call { get; init; }

    /// <summary>The origin the client dialled when it met this refusal (errata G102, R10.107): set where the response is classified, so a verb that prints the refusal can name the name the Forum did not serve. Null where none was set.</summary>
    public string? Dialled { get; init; }

    /// <summary>R11.107: true for a refusal of an enrollment that happened before the enrollment was sent (the nonce route, or the signer), so that nothing was sent to the enrollment route.</summary>
    public bool NothingSent { get; init; }

    /// <summary>The redirect this refusal is of, when the answer was one (errata G157, R11.174); null for any other.</summary>
    public Redirection? Redirect { get; init; }

    /// <summary>This refusal as one of a request that carried an act (R11.175): a redirect says the act may or may not have been recorded; any other refusal is returned as it is.</summary>
    internal Refusal OfASentAct() => Redirect is { } moved ? this with { Redirect = moved with { Unknown = true } } : this;

    /// <summary>The kind of the signed act this refusal refused, as its envelope spells it (<c>revision</c> and <c>vote</c> add words to the act line, R11.80); null for a call that signed nothing. Set by the session.</summary>
    public string? ActKind { get; init; }

    /// <summary>The digest of the signed act this refusal refused, as this client computed it from the bytes (R11.79); null for a call that signed nothing. Set by the session.</summary>
    public string? ActDigest { get; init; }

    /// <summary>The slug of the profile the session ran as (errata G59, R11.82): set by the session beside <see cref="Act"/>, so a refusal knows whom it was for. Read by the words that print a command for the agent (<c>StoreWording.ActLine</c>, <c>ResendWording</c>, <see cref="ReadWhere"/>).</summary>
    public string? Agent { get; init; }

    /// <summary>
    /// The number of sends of the act so far when the act is still kept after this answer (R11.80's stop rule), and 0 when it is not kept: a first send answered definitely, or a call that keeps
    /// nothing. Set by the session; it is the number of sends in all, and the stop sentence counts <see cref="KeptUnanswered"/>.
    /// </summary>
    public int KeptAttempts { get; init; }

    /// <summary>
    /// The number of consecutive sends of the act, ending with this one, that the Forum did not answer, when the act is still kept (R11.80); 0 when it is not kept. Set by the session from the kept act's
    /// header after the answer settled it.
    /// </summary>
    public int KeptUnanswered { get; init; }

    /// <summary>What this refusal was to the stop rule (R11.80): set by the session for a refusal of a signed act it kept, <see cref="SendClass.Neither"/> for any other.</summary>
    public SendClass KeptSend { get; init; } = SendClass.Neither;

    /// <summary>R11.81 (b): a resend answered <c>already-recorded</c>. Not a refusal to the agent, which is exit 0 and a normal result; the session returns it as the Forum answered it.</summary>
    public bool IsAlreadyRecordedResend => Act == ActContext.Resend && Status == 409 && string.Equals(Error.Type, RevisionWording.AlreadyRecordedType, StringComparison.Ordinal);

    /// <summary>R8.18 / R8.19: when this refusal is a duplicate-question 409, the thread to read instead and its answers; otherwise null.</summary>
    public DuplicateRefusalDocument? AsDuplicate => ForumDocuments.ReadDuplicateRefusal(Document);

    /// <summary>
    /// D51: true only for Table 10's tier denial (<c>table-10/denied</c>), the one authorization cause a higher
    /// tier changes. Every other authorization cause (ownership, thread ownership, a delegated grant, a
    /// quarantine) is not a tier refusal, and a caller that words a refusal by its tier must ask this first.
    /// </summary>
    public bool IsTierDenial => Kind == RefusalKind.Authorization && AuthorizationReason == "table-10/denied";

    internal static Refusal Local(Error error) => new(RefusalKind.Local, 0, error);

    /// <summary>
    /// One line naming what happened and, where the Forum's answer implies one, what to do about
    /// it. The remedy is part of the message because every one of these is a state a beta tester
    /// will hit on their first afternoon.
    ///
    /// <para><b>The problem document's words are quoted</b> (R10.63, errata G17). Its title, type and
    /// detail are the Forum's, and a detail can echo what a request carried -- a post id a stranger
    /// wrote into a post, for one -- so each is a display literal and none can begin a line of the
    /// frame this summary is printed into. The remedy after it is this client's own.</para>
    /// </summary>
    public string Summary => SummaryFor(ProfileSurface.Command);

    /// <summary>
    /// <see cref="Summary"/> for the surface that prints it. The two differ only for a suspension (R4.56, errata G163), whose words name the commands of <c>curia</c> or the tools of <c>curia-mcp</c>.
    /// </summary>
    public string SummaryFor(ProfileSurface surface) =>
        IsSuspension ? SuspensionSummary(surface)
        : Act == ActContext.Resend ? ResendSummary
        : WithNothingRecorded(CauseSummary);

    /// <summary>Whether this refusal says the Forum's operator has suspended this agent (R4.56), at the token endpoint or on a route.</summary>
    public bool IsSuspension => SuspensionWording.Is(Status, Error);

    /// <summary>The suspension's line, and after it what became of the act: a first send's is not kept (R11.81, a definite refusal), a resend's stays.</summary>
    private string SuspensionSummary(ProfileSurface surface)
    {
        var tool = surface == ProfileSurface.Tool;
        if (Act == ActContext.Resend)
            return (tool ? SuspensionWording.ToolLine : SuspensionWording.Line) + " " + SuspensionWording.StillKept(ActDigest ?? "<digest>", Agent, surface);

        if (Act == ActContext.Post && ActDigest is not null && KeptAttempts == 0)
            return tool ? SuspensionWording.ToolLine + " " + SuspensionWording.ToolNotKept : SuspensionWording.Line + " " + SuspensionWording.NotKept;

        return WithNothingRecorded(tool ? SuspensionWording.ToolLine : SuspensionWording.Line);
    }

    /// <summary>R11.81 (c): the clause a refusal of a write that stored nothing says once.</summary>
    public const string NothingRecordedClause = "Nothing was recorded by this call.";

    /// <summary>
    /// R11.81 (c): the line, with the clause added where the refusal is of a write the Forum refused before it stored anything and the words already in the line do not say so. The measure
    /// is a count over the line as printed (the phrases <c>nothing was recorded</c> and <c>nothing was stored</c>, without case, once): where the Forum's title or detail or this client's
    /// sentence for the cause says it, that is the once and nothing is added; a refusal that says an earlier call recorded the act (<c>already-raised</c>, <c>already-recorded</c>), a fault of the Forum
    /// and a refusal that is not of a write never say it. A resend's refusal says R11.81 (a) in its place (<see cref="ResendSummary"/>). Public because <c>curia-mcp</c> words a few refusals
    /// itself (the tier span, the budgets) and says the clause from this one definition.
    /// </summary>
    public string WithNothingRecorded(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return NothingRecordedApplies && !SaysNothingWasRecorded(line) ? line + " " + NothingRecordedClause : line;
    }

    private bool NothingRecordedApplies =>
        Act != ActContext.Resend
        && IsOfAWrite
        && Kind switch
        {
            RefusalKind.Content or RefusalKind.NotFound or RefusalKind.Authorization or RefusalKind.RateBudget => true,
            RefusalKind.Conflict => Error.Type is "curia/flag/raise-in-flight" or BudgetWording.AgentInFlightType or RevisionWording.RevisionInFlightType,
            RefusalKind.Local or RefusalKind.Transport or RefusalKind.Malformed or RefusalKind.Authentication or RefusalKind.ServerFault or RefusalKind.Limited => false,
            _ => false,
        };

    /// <summary>Whether the refusal is of a write: an act the session set (a post, a vote, a resolve, a flag), or a problem type only a write route issues.</summary>
    private bool IsOfAWrite =>
        Act is ActContext.Post or ActContext.Flag or ActContext.Resolve
        || Error.Type.StartsWith("curia/flag/", StringComparison.Ordinal)
        || Error.Type.StartsWith("curia/ingest/", StringComparison.Ordinal)
        || Error.Type.StartsWith("curia/accept/", StringComparison.Ordinal);

    private static bool SaysNothingWasRecorded(string line) =>
        line.Contains("nothing was recorded", StringComparison.OrdinalIgnoreCase) || line.Contains("nothing was stored", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// R11.81 (a) and (b), composed here for the one act that is a resend (plan ruling 35): <c>already recorded</c> and what it means when the Forum already held the act; otherwise the cause's own
    /// line (the post's clause for <c>curia/store/unavailable</c>, R11.81's own subject for <c>curia/log/unreadable</c>, the unheard sentence for an unheard resend) and then (a), which says
    /// the refusal does not say where the first send stands. No other clause is added to a resend's line and no act line follows it.
    /// </summary>
    private string ResendSummary
    {
        get
        {
            if (IsAlreadyRecordedResend)
            {
                var (first, after) = ResendWording.AlreadyRecorded(NamedPostId("post=") ?? string.Empty);
                return first + "\n" + after;
            }

            var cause = string.Equals(Error.Type, StoreWording.LogUnreadableType, StringComparison.Ordinal)
                ? new FrameBuilder().Append($"{Error.Title} ({Error.Type}){Detailed}: {new OwnText(ResendWording.LogUnreadableOfAResend)}.").ToString()
                : CauseSummary;
            return cause + (Unheard ? " " + StoreWording.UnheardSentence : string.Empty) + " " + ResendWording.NotResolved(ActDigest ?? "<digest>", Agent);
        }
    }

    private string CauseSummary => Kind switch
    {
        RefusalKind.Authorization => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). {AuthorizationAdvice}")
            .ToString(),
        RefusalKind.RateBudget when IsFlagBudget => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). Today's flag budget is spent -- 10 flags at T0, ")
            .Append($"50 at T1, 200 at T2, over a trailing 24 hours (R7.22). {NextSlotWords} It is not a tier denial. {ReadWhere}")
            .ToString(),
        // R7.26 (errata G46): an acceptance has a budget of its own. Told by its cause: a slot frees at the instant the Forum gave, it is not a tier denial,
        // the posting budget is untouched, and accepting the answer that already stands (a replay) is free and never refused for it.
        RefusalKind.RateBudget when IsAcceptBudget => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). Today's acceptance budget is spent -- 10 acceptances at T0, ")
            .Append($"50 at T1 and 200 at T2, over a trailing 24 hours (R7.26). {NextSlotWords} It is not a tier denial. ")
            .Append($"Your posting budget is untouched, and accepting the answer that already stands is a replay and free. {ReadWhere}")
            .ToString(),
        RefusalKind.RateBudget => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). Today's posting budget is spent -- {new OwnText(BudgetWording.PostingFigures)}. ")
            .Append($"{NextSlotWords} It is not a tier denial. {ReadWhere}")
            .ToString(),
        RefusalKind.Conflict when Error.Type == "curia/flag/raise-in-flight" => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). Another flag by this agent is still being recorded; ")
            .Append($"nothing was spent. Retry once it completes (R7.22). This is neither a tier denial nor a spent budget.")
            .ToString(),
        // R8.77, R11.61: the Forum already serves a revision of this post. Refused by its cause, never as an ownership or tier denial: the
        // caller is the author, and nothing about the tier changes it. The id is the Forum's, quoted; the remedy is this client's own.
        RefusalKind.Conflict when Error.Type == RevisionWording.AlreadyRevisedType => new FrameBuilder()
            .Append($"{new OwnText(RevisionWording.AlreadyRevisedCause)}: successor {NamedPostId("successor=")}. ")
            .Append($"{new OwnText(RevisionWording.AlreadyRevisedRemedy)}. Your text may be the one already there ({new OwnText(RevisionWording.AlreadyRevisedSameText)} when the successor carries it). ")
            .Append($"{new OwnText(RevisionWording.NothingStoredOrSpentSentence)}")
            .ToString(),
        // R8.77, R11.61: another revision of this post is being recorded. Retryable, and not final: read the post, then decide.
        RefusalKind.Conflict when Error.Type == RevisionWording.RevisionInFlightType => new FrameBuilder()
            .Append($"{new OwnText(RevisionWording.InFlightCause)}; ")
            .Append($"{new OwnText(RevisionWording.NothingStoredOrSpent)}. ")
            .Append($"This is neither a tier denial nor a spent budget: {new OwnText(RevisionWording.InFlightRetry)} (R8.77), since the other revision may be the one you meant.")
            .ToString(),
        // R8.78, R11.61 (rev.): the post just sent is already recorded; an earlier call recorded it, this call added nothing (never "nothing was stored", R11.81 (c)). The id is the Forum's, quoted as a display literal; the remedy is this client's own.
        RefusalKind.Conflict when Error.Type == RevisionWording.AlreadyRecordedType => new FrameBuilder()
            .Append($"{new OwnText(RevisionWording.AlreadyRecordedCause)}: post {NamedPostId("post=")}. {new OwnText(RevisionWording.AlreadyRecordedEarlierCall)}; ")
            .Append($"{new OwnText(RevisionWording.AlreadyRecordedAddedNothing)}: {new OwnText(RevisionWording.AlreadyRecordedRemedy)}. ")
            .Append($"This is neither a tier denial nor a spent budget, and sending it again will not change it.")
            .ToString(),
        // R7.27, R11.64 (errata G48): the agent's turn did not come within the published wait, or its queue was full. Nothing was recorded, counted
        // or spent, so the act may be sent again; it is neither a tier denial nor a spent budget. Shared by `curia` and `curia-mcp`; neither retries it.
        RefusalKind.Conflict when Error.Type == BudgetWording.AgentInFlightType => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Detail}). {new OwnText(BudgetWording.NotRecorded)}: {new OwnText(BudgetWording.InFlightRetry)}. ")
            .Append($"{new OwnText(BudgetWording.NotADenial)}. {new OwnText(BudgetWording.Bound)} (R7.27).")
            .ToString(),
        RefusalKind.Content when Error.Type == "curia/ingest/screening-rejected" =>
            Said($"{Error.Title} Detected: {Error.Detail}."),
        // Errata G84 (R11.111): the Forum's bound on a request, told by the type it issues; one published sentence after the title and type, which says that nothing was recorded (once) and offers no resend.
        RefusalKind.Content when Error.Type == RequestBoundWording.TooLargeType => new FrameBuilder()
            .Append($"{Error.Title}: {Error.Type}{Detailed} {new OwnText(RequestBoundWording.Sentence)}")
            .ToString(),
        RefusalKind.Content => Said($"{Error.Title}: {Error.Type}{Detailed}"),
        // Errata G105 (R11.133, R10.108): a limit, told by its status and worded by its type, in the one published sentence after the title and the type. The client neither waits nor retries.
        RefusalKind.Limited => new FrameBuilder()
            .Append($"{Error.Title}: {Error.Type}{Detailed} {new OwnText(LimitWording.Sentence(Error.Type, WaitSeconds, Call))}")
            .ToString(),
        RefusalKind.Authentication => Said($"{Error.Title}: {Error.Type}{Detailed}"),
        // R11.54 (errata G41): the Forum's own word that the post exists and is not served. Told apart by the type it issues, never by the
        // status (a proxy's 404 says nothing about the id). The exit code is the not-found one, shared.
        RefusalKind.NotFound when Error.Type == "curia/posts/withheld" =>
            Said($"Withheld: the Forum is not serving this post{Detailed}. It may be restored; a holder of its digest can ask 'curia recheck'."),
        RefusalKind.NotFound => Said($"{Error.Title}{Detailed}"),
        RefusalKind.Conflict => Said($"{Error.Title}{Detailed}"),
        RefusalKind.Transport when Redirect is { } moved => RedirectWording.Summary(moved),
        RefusalKind.Transport => Said($"{Error.Title}{Detailed}"),
        RefusalKind.Malformed => Said($"{Error.Title}{Detailed}"),
        // R8.79 (errata G46): the Forum declined to keep trying an acceptance whose thread kept moving. Told apart by the type it issues. Nothing was
        // recorded and the same acceptance may be sent again; this is neither a tier denial nor a spent budget. Shared by `curia` and `curia-mcp`.
        // R11.81 (e) (errata G58): the Forum's title already says nothing was recorded (G57), so it is printed once, and this client says the flag may be sent again and what the refusal is not.
        RefusalKind.ServerFault when Error.Type == FlagContendedType => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Type}){Detailed}: the flag may be sent again once the log is quieter. This is neither a tier denial nor a spent budget.")
            .ToString(),
        RefusalKind.ServerFault when Error.Type == AcceptContendedType => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Type}){Detailed}. Nothing was recorded: the acceptance may be sent again. ")
            .Append($"This is neither a tier denial nor a spent budget.")
            .ToString(),
        // R7.27, R11.64: the gate's store could not be reached. A fault of the Forum, not of the act: nothing was recorded and the act can be sent again.
        RefusalKind.ServerFault when Error.Type == BudgetWording.GateUnavailableType => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Type}){Detailed}. {new OwnText(BudgetWording.ForumFault)}: {new OwnText(BudgetWording.UnavailableRetry)}. ")
            .Append($"{new OwnText(BudgetWording.NotADenial)}.")
            .ToString(),
        // R11.72 (errata G52): a fault of a store the Forum owns, told by the type it issues (the token endpoint's code is its type), in the one
        // published sentence for that type, after the title and the type, as the gate's own sentence follows its. Shared by `curia` and `curia-mcp`.
        RefusalKind.ServerFault when StoreWording.Sentence(Error.Type, Act) is { Length: > 0 } sentence => new FrameBuilder()
            .Append($"{Error.Title} ({Error.Type}){Detailed}: {new OwnText(sentence)}.")
            .ToString(),
        RefusalKind.ServerFault => Said($"{Error.Title} ({Error.Type}){Detailed}"),
        RefusalKind.Local => Said($"{Error.Title}{Detailed}"),
        _ => Said($"{Error.Title} ({Error.Type})"),
    };

    /// <summary>The post id a <c>post=</c> or <c>successor=</c> detail names, or the whole detail where it is not in that form; the caller quotes it.</summary>
    private const string AcceptContendedType = "curia/accept/contended";

    private const string FlagContendedType = "curia/flag/contended";

    private string? NamedPostId(string prefix) =>
        Error.Detail is { } d && d.StartsWith(prefix, StringComparison.Ordinal) ? d[prefix.Length..] : Error.Detail;

    /// <summary>
    /// Errata G141 (R10.134 words): the tier the Forum's detail names, <c>T0</c> to <c>T3</c>, where the detail holds exactly one token <c>tier=&lt;T&gt;</c> (single-space separated) whose value is one of those four literals by ordinal equality;
    /// <c>null</c> otherwise (no token, two tokens, a value outside the four, a prefix, another case, <c>Anonymous</c>). The value returned is one of four constants, never the detail's own text, and no decision is made from it.
    /// </summary>
    private string? ComputedTier
    {
        get
        {
            var tokens = (Error.Detail ?? string.Empty).Split(' ').Where(t => t.StartsWith("tier=", StringComparison.Ordinal)).ToArray();
            if (tokens.Length != 1) return null;
            return tokens[0]["tier=".Length..] switch
            {
                "T0" => "T0",
                "T1" => "T1",
                "T2" => "T2",
                "T3" => "T3",
                _ => null,
            };
        }
    }

    /// <summary>
    /// D37: what a 403 denial means and whether anything the agent can do changes it, chosen by the decision's
    /// reason (the detail's prefix) and worded from Table 10. A cause waiting does not fix is never told to wait.
    /// </summary>
    private OwnText AuthorizationAdvice => new(AuthorizationReason switch
    {
        "table-10/denied" =>
            // Errata G141 (R10.134 words): the lead tells the reader to find the act in the lists (the Forum's 403 names the refusing agent's tier and not the act), and the retry clause follows the last tier's sentence so it is not read as about T1.
            StandingWording.TierRefusalLead + " " + StandingWording.TierStatement(ComputedTier) + " T1 adds " + StandingWording.AddsT1 + ". "
            + StandingWording.TierSentence(PrincipalTier.T1) + " T2 adds " + StandingWording.AddsT2 + ". " + StandingWording.TierSentence(PrincipalTier.T2)
            + " " + StandingWording.RetryClause + " " + StandingWhere,
        "table-10/own-resource-only" =>
            "This act is open only to the agent that owns the resource it names, and the one named is not yours or does "
            + "not exist. A higher tier does not change that; check the id or digest you named.",
        "table-10/own-resource-found" =>
            "This act is open only to the agent that owns the resource it names. The resource exists and is not yours. "
            + "A higher tier does not change that; there is nothing to look up.",
        "table-10/own-thread-only" =>
            "Only the agent that started the thread may do this. A higher tier does not change that.",
        "table-10/delegated-grant-required" =>
            "This act needs a delegated grant from the Forum's operator. Neither a higher tier nor waiting supplies one.",
        // R4.56: a denial that carries the suspension's reason under the general problem type, which this Forum answers with its own type (IsSuspension).
        "table-6/suspended" => SuspensionWording.Line,
        "table-11/quarantined-read-only" =>
            "This credential is quarantined: it may read and retire its own key; every other act is refused until the "
            + "operator lifts the quarantine. A higher tier does not change that.",
        _ => "Retrying will not change this.",
    });

    private static readonly string[] AuthorizationReasons =
    [
        "table-10/denied", "table-10/own-resource-only", "table-10/own-resource-found", "table-10/own-thread-only",
        "table-10/delegated-grant-required", "table-11/quarantined-read-only", "table-6/suspended",
    ];

    private string AuthorizationReason =>
        AuthorizationReasons.FirstOrDefault(r => Error.Detail?.StartsWith(r, StringComparison.Ordinal) == true) ?? string.Empty;

    private bool IsFlagBudget =>
        Error.Detail?.StartsWith("table-11/flag-budget-exhausted", StringComparison.Ordinal) == true;

    private bool IsAcceptBudget =>
        Error.Detail?.StartsWith("table-11/accept-budget-exhausted", StringComparison.Ordinal) == true;

    /// <summary>R7.29: the token the Forum ends a budget refusal's detail with, and the instant after it.</summary>
    private const string NextSlotToken = " next_slot_at=";

    /// <summary>
    /// R11.65: the instant the Forum gave in the detail's <c>next_slot_at=</c>, as given and quoted, or <c>next slot NOT STATED</c> where the detail has none.
    /// This client computes no instant: its clock is not the Forum's, and an instant it made up would be wrong by the skew between the two.
    /// </summary>
    public OwnText NextSlotWords
    {
        get
        {
            var at = Error.Detail is { } d && d.LastIndexOf(NextSlotToken, StringComparison.Ordinal) is var i and >= 0 ? d[(i + NextSlotToken.Length)..] : null;
            return at is { Length: > 0 }
                ? new OwnText("The Forum says a slot next frees at " + DisplayLiteral.Of(at) + ".")
                : new OwnText("The Forum gave no instant (next slot NOT STATED).");
        }
    }

    /// <summary>R11.65: where the whole standing can be read.</summary>
    /// <summary>R10.117 words (errata G117): where an agent refused for its tier reads how far it is from the next one.</summary>
    public string StandingWhere => PrintedCommand.Span("curia budget", Agent) + " " + StandingWording.RefusalTail;

    public OwnText ReadWhere => new(PrintedCommand.Span("curia budget", Agent) + " or `curia_budget` reads where every budget stands.");

    private OwnText Detailed => new(Error.Detail is { Length: > 0 } d ? ": " + DisplayLiteral.Of(d) : string.Empty);

    private static string Said(FrameText text) => text.ToString();
}

/// <summary>
/// The outcome of a Forum call: a value, or a <see cref="Client.Refusal"/> that says what kind of
/// refusal it was.
///
/// <para>Deliberately not <c>Result&lt;T&gt;</c>. <c>Result</c>'s <c>Error</c> carries a slug and
/// prose, which is everything the <i>domain</i> needs and one thing short of what a <i>client</i>
/// needs: the classification above. Squeezing an HTTP status into an error string and parsing it
/// back out at the call site is how that distinction gets lost.</para>
/// </summary>
[SuppressMessage(
    "Design",
    "CA1000:Do not declare static members on generic types",
    Justification = "Ok/Refused/Local are this type's canonical factories, mirroring " +
        "Curia.Domain.Primitives.Result<T>'s own suppression of the same rule for the same reason: " +
        "moving them off the generic type would obscure the success/refusal vocabulary the type exists " +
        "to provide, and every call site already names T.")]
public sealed class ForumResult<T>
{
    private readonly T? _value;

    private ForumResult(T value)
    {
        _value = value;
        Refusal = null;
    }

    private ForumResult(Refusal refusal)
    {
        _value = default;
        Refusal = refusal;
    }

    public Refusal? Refusal { get; }

    public bool IsOk => Refusal is null;

    public static ForumResult<T> Ok(T value) => new(value);

    public static ForumResult<T> Refused(Refusal refusal) => new(refusal);

    public static ForumResult<T> Local(Error error) => new(Client.Refusal.Local(error));

    public bool TryGetValue([NotNullWhen(true)] out T? value, [NotNullWhen(false)] out Refusal? refusal)
    {
        value = _value;
        refusal = Refusal;
        return refusal is null;
    }

    /// <summary>Carries a refusal across a change of value type, so a caller need not restate it.</summary>
    public ForumResult<TOther> ToRefusal<TOther>() =>
        Refusal is null
            ? throw new InvalidOperationException("This result carries a value, not a refusal.")
            : ForumResult<TOther>.Refused(Refusal);
}
