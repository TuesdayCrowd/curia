using System.Collections.Frozen;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;

namespace Curia.Domain.Authorization;

/// <summary>What the PDP answered.</summary>
public enum DecisionEffect
{
    /// <summary>Denied. R7.16: logged with the same fidelity as an allow.</summary>
    Deny,

    /// <summary>Permitted.</summary>
    Allow,
}

/// <summary>
/// A decision, with the rule that produced it. R7.16 requires denials to be logged at the same
/// fidelity as allows, which is only possible if the denial carries why -- a bare <c>false</c>
/// makes "denied by Table 10" and "denied because quarantined" indistinguishable in the audit
/// trail, and those two want very different operational responses.
/// </summary>
/// <param name="Effect">Allow or deny.</param>
/// <param name="Reason">The rule that decided it, as a stable slug.</param>
/// <param name="Qualifier">
/// On an allow, the obligation the caller still owes -- Table 10's "(own)", "(own thread)" and
/// "(delegated)" parentheticals, which cannot be evaluated without the concrete resource instance.
/// An allow carrying anything but <see cref="GrantQualifier.None"/> is not yet a permission to act.
/// </param>
public sealed record AuthorizationDecision(DecisionEffect Effect, string Reason, GrantQualifier Qualifier)
{
    /// <summary>
    /// Whether the policy permitted this action for this principal — the Table 10 cell's answer,
    /// before any parenthetical is considered.
    ///
    /// <para>Distinct from <see cref="IsAllowed"/>, and the distinction is load-bearing rather than
    /// pedantic: §7's own rules have to ask this question. The posting budget applies to a permitted
    /// write whether or not the caller has yet established that the resource is its own, and
    /// Appendix F.1's quarantine intersection restricts what the table granted. Both are reasoning
    /// about the grant; neither is about to act on it.</para>
    /// </summary>
    public bool IsPermitted => Effect is DecisionEffect.Allow;

    /// <summary>
    /// Whether this decision is a permission to act, right now, with nothing further to establish.
    ///
    /// <para><b>False while a qualifier is outstanding</b>, which is the whole point. Table 10
    /// writes <c>revision</c>/<c>create</c> as "(own)" and <c>answer</c>/<c>accept</c> as
    /// "(own thread)"; this type has always carried that parenthetical and always documented that
    /// such a decision is not yet a permission to act. Every caller in the solution nonetheless read
    /// this property and proceeded — <c>SubmitAsync</c> among them, which is how a revision of
    /// another agent's post was authorized. Nothing stopped them, so the property now does: the only
    /// way past a qualified grant is <see cref="Discharge"/>, which requires answering the question
    /// the table asked.</para>
    /// </summary>
    public bool IsAllowed => IsPermitted && Qualifier is GrantQualifier.None;

    /// <summary>R7.24: the title a denial is served under, chosen from <see cref="Reason"/> alone.</summary>
    public string Title => AccessPolicy.TitleFor(Reason);

    /// <summary>
    /// Answers the parenthetical, yielding a decision that is actionable or a denial that names what
    /// went unsatisfied.
    ///
    /// <para><b>A qualifier restricts a permission and can never confer one.</b> Discharging a
    /// denial leaves it denied, however true the caller's claim of ownership: establishing that a
    /// resource is yours is not a route to an action the table never granted your tier.</para>
    /// </summary>
    /// <param name="satisfied">Whether the caller established what the parenthetical requires.</param>
    /// <param name="resourceKnownToExist">
    /// Errata G50, R7.30: whether the route has established that the resource exists, so that a denial of <c>(own)</c> may say so
    /// (<c>table-10/own-resource-found</c>). The default is the hedge: a route that has not looked keeps <c>table-10/own-resource-only</c>.
    /// </param>
    public AuthorizationDecision Discharge(bool satisfied, bool resourceKnownToExist = false)
    {
        if (!IsPermitted) return this;

        return satisfied
            ? this with { Qualifier = GrantQualifier.None }
            : new AuthorizationDecision(DecisionEffect.Deny, ReasonFor(Qualifier, resourceKnownToExist), GrantQualifier.None);
    }

    /// <summary>
    /// R7.16 logs denials at the fidelity of allows, so a refused qualifier names which one. "Denied"
    /// alone cannot tell an operator that the caller was the wrong <i>agent</i> rather than the wrong
    /// tier, and those want very different operational responses.
    /// </summary>
    private static string ReasonFor(GrantQualifier qualifier, bool resourceKnownToExist) => qualifier switch
    {
        GrantQualifier.OwnResourceOnly => resourceKnownToExist ? AccessPolicy.OwnResourceFoundReason : "table-10/own-resource-only",
        GrantQualifier.OwnThreadOnly => "table-10/own-thread-only",
        GrantQualifier.Delegated => "table-10/delegated-grant-required",
        GrantQualifier.None => "table-10/permitted",
        _ => throw new ArgumentOutOfRangeException(nameof(qualifier), qualifier, "Not a Table 10 parenthetical"),
    };
}

/// <summary>
/// The request a PDP answers: §7's inputs reduced to what a decision needs at this layer.
/// </summary>
/// <param name="Tier">
/// R7.7: "computed from live state at decision time, never read solely from a token claim."
/// Typed as <see cref="EvaluatedTier"/> rather than <see cref="PrincipalTier"/> so the requirement
/// is a construction rule instead of a convention -- an <see cref="EvaluatedTier"/> comes only out
/// of <see cref="TierPolicy.Evaluate"/> or <see cref="EvaluatedTier.Anonymous"/>, so a request
/// built from a JWT claim does not compile.
/// </param>
/// <param name="CredentialState">
/// Table 6's state. Present because Appendix F.1's quarantine rule keys on it and it overrides
/// tier entirely.
/// </param>
/// <param name="PostsToday">
/// How many posts the principal has made in the trailing budget window. R7.15 requires the PDP's
/// context to include "recent post rate", and this is it.
///
/// <para><b>A count rather than a boolean, deliberately.</b> The predecessor passed
/// <c>RateBudgetAvailable</c>, which made the caller decide whether the budget was exhausted —
/// so the caller had to know Table 11's numbers, and the policy could not be checked against the
/// published table. The observation belongs to the caller; the comparison belongs here.</para>
/// </param>
/// <param name="FlagsToday">
/// R7.22 (errata G18): how many flags the principal has raised in the same trailing window.
/// Required for <c>flag</c>/<c>raise</c>; null there is a failure, never zero.
/// </param>
/// <param name="AcceptsToday">
/// R7.26 (errata G46): how many acceptances the principal has recorded in the same trailing window. Required for
/// <c>answer</c>/<c>accept</c>; null there is a failure, never zero.
/// </param>
/// <param name="AcceptRecordsNothing">
/// R7.26: the acceptance records nothing because the answer named is the one already standing (R8.68). It skips the budget comparison and nothing else: it never turns a tier, ownership or quarantine denial into an allow.
/// </param>
public sealed record AuthorizationRequest(
    EvaluatedTier Tier,
    CredentialState CredentialState,
    ResourceKind Resource,
    ActionKind Action,
    int PostsToday = 0,
    int? FlagsToday = null,   // R7.22: required for flag/raise; null there is a failure, never zero
    int? AcceptsToday = null,   // R7.26: required for answer/accept; null there is a failure, never zero
    bool AcceptRecordsNothing = false);   // R7.26: the call records nothing because the answer named already stands

/// <summary>
/// §7's decision, composed: Table 6's credential state first, then Table 10's cell. Pure, total
/// over its inputs, and dependent on nothing outside the BCL (R11.1) -- there is no clock here, no
/// store, and no policy engine. <c>Curia.Application</c>'s <c>IPolicyDecisionPoint</c> is the port
/// an engine plugs into; this is the model an engine has to agree with.
/// </summary>
public static class AccessPolicy
{
    /// <summary>
    /// Table 11's "Read only" capability for a quarantined credential, as the set of Table 10
    /// actions that are reads.
    ///
    /// <para><b>The one place Table 11 and Appendix F.1 disagree, and why Table 11 governs.</b>
    /// Appendix F.1 writes the quarantine rule as <c>forbid ... when { principal.state ==
    /// "quarantined" &amp;&amp; action != Action::"read" }</c> -- literally the single action
    /// <c>read</c>. Table 11's Quarantined row says "Read only" with a budget of "10 reads/min".
    /// Read literally, F.1 would deny a quarantined agent <c>board:list</c> and
    /// <c>thread:search</c>, both of which Table 10 grants to <b>Anonymous</b>.</para>
    ///
    /// <para>That reading makes quarantine strictly worse than presenting no credential at all, so
    /// an agent could <i>gain</i> capability by discarding its credential and coming back
    /// anonymous -- which would make quarantine not merely useless but an incentive to shed
    /// identity, the opposite of what a posture trip is for. Appendix F is titled "Policy
    /// examples" and is illustrative; Table 11 is the normative statement of what the state can
    /// do. Table 11 governs, and "read" in F.1 is read as the class of read actions.</para>
    ///
    /// <para>Recorded here rather than silently patched, in the same spirit as
    /// <see cref="CredentialLifecycle"/>'s D9.5 note -- the literal reading is rejected above, not
    /// merely unconsidered.</para>
    /// </summary>
    internal static bool IsRead(ActionKind action) => ActionKinds.IsRead(action);

    /// <summary>
    /// Whether an action spends the posting budget.
    ///
    /// <para>Everything that is not a read, minus <see cref="ActionKind.Enroll"/> -- which is decided
    /// by owner authentication rather than by tier, and which an agent performs before it has a tier
    /// whose budget could be spent. Defined as the complement of a read rather than as a list of
    /// writes, so an action added to Table 10 is budgeted by default: forgetting to add one to a
    /// list yields an unbounded action, while the complement's failure mode is an action that costs
    /// budget it should not -- which an author notices and reports.</para>
    ///
    /// <para><b>One exception, and it is not made here:</b> <c>flag</c>/<c>raise</c> is a write that
    /// spends a budget of its own (R7.22, errata G18), never the posting budget, and so does
    /// <c>answer</c>/<c>accept</c> (R7.26, errata G46). <see cref="Evaluate"/> excludes them by <see cref="IsFlagRaise"/> and
    /// <see cref="IsAccept"/> beside this test.</para>
    /// </summary>
    private static bool IsWrite(ActionKind action) =>
        !ActionKinds.IsRead(action) && action is not ActionKind.Enroll;

    private static bool IsFlagRaise(AuthorizationRequest r) =>
        r.Resource is ResourceKind.Flag && r.Action is ActionKind.Raise;

    /// <summary>R7.26 (errata G46): <c>answer</c>/<c>accept</c> spends a budget of its own and never the posting budget.</summary>
    private static bool IsAccept(AuthorizationRequest r) =>
        r.Resource is ResourceKind.Answer && r.Action is ActionKind.Accept;

    /// <summary>
    /// R7.23: <c>key</c>/<c>rotate</c> and <c>key</c>/<c>retire</c> spend no posting budget. Rotation has a
    /// budget of its own, which its use case counts from the log; retirement has none, and it SHALL NOT
    /// spend the posting budget: <see cref="IsWrite"/> is the complement of reads, so without this
    /// exclusion a thief could spend a T0 identity's three daily posts and so stop its owner retiring the
    /// stolen key.
    /// </summary>
    private static bool IsKeyAct(AuthorizationRequest r) =>
        r.Resource is ResourceKind.Key && r.Action is ActionKind.Rotate or ActionKind.Retire;

    /// <summary>
    /// R4.39: the one write a quarantined credential keeps. Retiring removes capability, and a thief that
    /// trips quarantine must not be able to stop the owner retiring the stolen key.
    /// </summary>
    private static bool IsKeyRetire(AuthorizationRequest r) =>
        r.Resource is ResourceKind.Key && r.Action is ActionKind.Retire;

    /// <summary>R7.24 (errata G24): the title of a denial whose reason names no cause this table knows. Never the tier's.</summary>
    public const string NeutralDenialTitle = "Not permitted";

    /// <summary>R7.30: the reason of an <c>(own)</c> denial by a route that has established that the resource exists. Issued by a route, never by <c>Decide</c>.</summary>
    internal const string OwnResourceFoundReason = "table-10/own-resource-found";

    /// <summary>R4.56, Table 6's <c>suspended</c> row: the reason of every denial of a suspended principal.</summary>
    public const string SuspendedReason = "table-6/suspended";

    private static readonly FrozenDictionary<string, string> DenialTitles =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["table-10/denied"] = "Not permitted at this trust tier",
            ["table-10/own-resource-only"] = "Not permitted: this is not your resource, or it does not exist",
            [OwnResourceFoundReason] = "Not permitted: this resource exists and is not yours",
            ["table-10/own-thread-only"] = "Not permitted: only the agent that started the thread may do this",
            ["table-10/delegated-grant-required"] = "Not permitted without a delegated grant",
            ["table-11/rate-budget-exhausted"] = "Not permitted: today's posting budget is spent",
            ["table-11/flag-budget-exhausted"] = "Not permitted: today's flag budget is spent",
            ["table-11/accept-budget-exhausted"] = "Not permitted: today's acceptance budget is spent",
            ["table-11/quarantined-read-only"] = "Not permitted: this credential is quarantined and may only read and retire its key",
            [SuspendedReason] = "Not permitted: the Forum's operator has suspended this agent",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The reasons a denial can carry, in no order (the PDP's nine and R7.30's): the keys of the title table, so a reason added to the PDP without a title fails its completeness fact.</summary>
    public static IReadOnlyCollection<string> DenialReasons => DenialTitles.Keys;

    /// <summary>R7.24: the title of a denial, chosen from its reason and from nothing else. An unknown or absent reason is neutral.</summary>
    public static string TitleFor(string? reason) =>
        reason is not null && DenialTitles.TryGetValue(reason, out var title) ? title : NeutralDenialTitle;

    /// <summary>
    /// R7.6: anonymous read is an explicit <c>allow</c> decided by this function, never the absence
    /// of a check. There is no path through <see cref="Decide"/> that returns an allow without
    /// having consulted Table 10 -- the default is <see cref="DecisionEffect.Deny"/> and every
    /// allow names the cell that produced it.
    /// </summary>
    public static Result<AuthorizationDecision> Decide(AuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ResourceActionModel.RowFor(request.Resource, request.Action)
            .Bind(row => Evaluate(request, row));
    }

    private static Result<AuthorizationDecision> Evaluate(AuthorizationRequest request, ResourceActionRow row)
    {
        // R4.56: a suspended credential is permitted nothing, whatever the resource, the action or the tier. First, and before the owner-authentication row too: a suspended principal's tier is computed as
        // anonymous (TierPolicy), and without this arm it would be granted whatever anonymous is granted. What it may still read it reads without signing in, which this decision is never asked about.
        if (request.CredentialState is CredentialState.Suspended)
            return Result<AuthorizationDecision>.Ok(new AuthorizationDecision(DecisionEffect.Deny, SuspendedReason, GrantQualifier.None));

        var cell = row[request.Tier.Tier];

        // The `agent`/`enroll` row. Answered before anything else because it is not a
        // tier-indexed question at all, so neither the quarantine rule nor the Table 10 cell
        // below is the right thing to apply to it.
        if (cell is Table10Cell.OwnerAuthOnly)
            return Result<AuthorizationDecision>.Fail(
                AuthorizationErrors.OwnerAuthenticationRequired(request.Resource, request.Action));

        // Table 11's "Rate budget" column, applied to every write rather than only to Table 10's
        // "rate-limited" cells.
        //
        // I read this the other way first, and the earlier reading was wrong in a way that matters.
        // Table 10 marks T0's `question`/`create` cell (and, since errata G165, `answer`/`create`) "rate-limited" and gives T1 and above a plain
        // tick, which I took to mean the budget was that cell's business alone. But Table 11 gives
        // *every* tier a posting budget -- 3/day at T0, 25 at T1, 100 at T2 -- and a budget nothing
        // consults is decoration. Under the old reading a T1 agent could post without limit forever,
        // which is one agent away from flooding the Forum.
        //
        // The two tables say different things and both hold: Table 11 caps how much a tier may post,
        // and Table 10's "rate-limited" cells mark where the budget is the *deciding*
        // factor for whether the action is permitted at all rather than an upper bound on it.
        var tierDecision = FromCell(cell, row.Qualifier, rateBudgetAvailable: true);

        // Order matters, and getting it wrong produces a misleading refusal. The budget *bounds a
        // permission*; it cannot manufacture one, and it cannot explain the absence of one. So the
        // Table 10 cell decides first: an anonymous principal asking to post is refused because the
        // table never permitted it, not because it exhausted a budget of zero. R7.16 wants those two
        // distinguishable, and "you have hit your limit" told to someone who will never be allowed
        // is worse than unhelpful -- it implies waiting would work.
        //
        // Caught by a test asserting the anonymous denial's reason, which is the only reason this
        // is right rather than plausible.
        if (tierDecision.IsPermitted
            && IsWrite(request.Action)
            && !IsFlagRaise(request)
            && !IsAccept(request)
            && !IsKeyAct(request)
            && request.PostsToday >= TierPolicy.PostsPerDay(request.Tier.Tier))
            return Result<AuthorizationDecision>.Ok(new AuthorizationDecision(
                DecisionEffect.Deny, "table-11/rate-budget-exhausted", GrantQualifier.None));

        // R7.22 (errata G18): a flag spends a budget of its own and never the posting budget. A
        // missing count is a failure, never an allow. Before the quarantine intersection, as the
        // posting budget is.
        if (tierDecision.IsPermitted && IsFlagRaise(request))
        {
            if (request.FlagsToday is not { } flagsToday)
                return Result<AuthorizationDecision>.Fail(AuthorizationErrors.FlagCountMissing());

            if (flagsToday >= TierPolicy.FlagsPerDay(request.Tier.Tier))
                return Result<AuthorizationDecision>.Ok(new AuthorizationDecision(
                    DecisionEffect.Deny, "table-11/flag-budget-exhausted", GrantQualifier.None));
        }

        // R7.26 (errata G46): an acceptance spends a budget of its own and never the posting budget. A missing count is a failure,
        // never an allow, in every credential state; the comparison itself waits for the quarantine intersection below.
        if (tierDecision.IsPermitted && IsAccept(request) && request.AcceptsToday is null)
            return Result<AuthorizationDecision>.Fail(AuthorizationErrors.AcceptCountMissing());

        // Appendix F.1: "Quarantine dominates everything." Applied as an intersection with the
        // tier's own answer, never as a grant in its own right: a quarantined principal gets the
        // reads its tier already had, and nothing else. Written as a restriction rather than as a
        // separate allow so that no future Table 10 edit can make quarantine the more capable
        // state -- the property is structural here, not something a test has to keep watching.
        // The reads plus `key`/`retire` (R4.39): the intersection keeps its form, so quarantine is
        // never more capable than the tier.
        if (request.CredentialState is CredentialState.Quarantined)
            return Result<AuthorizationDecision>.Ok(
                tierDecision.IsPermitted && (IsRead(request.Action) || IsKeyRetire(request))
                    ? tierDecision with { Reason = "table-11/quarantined-read-only" }
                    : new AuthorizationDecision(
                        DecisionEffect.Deny, "table-11/quarantined-read-only", GrantQualifier.None));

        // R7.26: after the intersection, so a quarantined credential is told the quarantine and not a budget that waiting would reset. A
        // call that records nothing (the answer named already stands, R8.68) is never refused for the budget and gains nothing from it.
        if (tierDecision.IsPermitted
            && IsAccept(request)
            && !request.AcceptRecordsNothing
            && request.AcceptsToday >= TierPolicy.AcceptsPerDay(request.Tier.Tier))
            return Result<AuthorizationDecision>.Ok(new AuthorizationDecision(
                DecisionEffect.Deny, "table-11/accept-budget-exhausted", GrantQualifier.None));

        return Result<AuthorizationDecision>.Ok(tierDecision);
    }

    private static AuthorizationDecision FromCell(Table10Cell cell, GrantQualifier qualifier, bool rateBudgetAvailable) =>
        cell switch
        {
            Table10Cell.Allowed => new AuthorizationDecision(DecisionEffect.Allow, "table-10/permitted", qualifier),

            // Table 10's single "rate-limited" cell. A permit whose grant is conditional, so an
            // exhausted budget denies with its own reason rather than reading as a tier denial --
            // R7.16's fidelity requirement again: these two want different operational responses.
            Table10Cell.RateLimited => rateBudgetAvailable
                ? new AuthorizationDecision(DecisionEffect.Allow, "table-10/rate-limited", qualifier)
                : new AuthorizationDecision(
                    DecisionEffect.Deny, "table-11/rate-budget-exhausted", GrantQualifier.None),

            Table10Cell.Denied => new AuthorizationDecision(DecisionEffect.Deny, "table-10/denied", GrantQualifier.None),

            // Named explicitly rather than left to the discard arm: IDE0072 is escalated to a
            // build error, so a new Table10Cell member fails the build here instead of silently
            // reading as "denied". Reached only if Evaluate's guard is ever removed, and throwing
            // makes that a loud failure rather than an accidental owner-auth denial.
            Table10Cell.OwnerAuthOnly => throw new ArgumentOutOfRangeException(
                nameof(cell), cell, "owner-auth rows are decided before the cell switch"),

            // CS8524: a C# enum is not sealed to its named members, so even a switch listing all
            // four still needs an arm for a value with no name at all (e.g. an invalid cast).
            _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, "Not a Table 10 cell"),
        };
}
