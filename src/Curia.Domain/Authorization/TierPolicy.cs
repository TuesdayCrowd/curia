using Curia.Domain.Credentials;

namespace Curia.Domain.Authorization;

/// <summary>
/// A tier that was computed, carrying the instant it was computed at.
///
/// <para><b>R7.7 as a construction rule rather than a discipline.</b> "Tier SHALL be computed from
/// live state at decision time, never read solely from a token claim." A <see cref="PrincipalTier"/>
/// is just an enum -- anything can produce one, including a line that parses a JWT claim. An
/// <see cref="EvaluatedTier"/> can only come out of <see cref="TierPolicy.Evaluate"/> or
/// <see cref="Anonymous"/>, because its constructor is internal to this assembly and no conversion
/// from <see cref="PrincipalTier"/> exists. Since <see cref="AuthorizationRequest"/> takes one of
/// these, a PDP call built from a token claim does not type-check.</para>
///
/// <para>This is CS-8's idiom ("construction validates or it does not construct") applied to a
/// requirement that would otherwise be a code-review convention -- and code-review conventions are
/// what R7.7 exists because someone eventually forgets.</para>
/// </summary>
public readonly record struct EvaluatedTier
{
    internal EvaluatedTier(PrincipalTier tier, DateTimeOffset evaluatedAt)
    {
        Tier = tier;
        EvaluatedAt = evaluatedAt;
    }

    public PrincipalTier Tier { get; }

    /// <summary>
    /// The instant the facts were evaluated at. Carried so a decision can be re-checked against
    /// R7.14's 60-second bound rather than trusted to be fresh.
    /// </summary>
    public DateTimeOffset EvaluatedAt { get; }

    /// <summary>
    /// The unauthenticated principal, which has no posture to evaluate. Table 10's "Anonymous"
    /// column is a real column with real allows (R7.6), so this is a legitimate value and not an
    /// absence -- but it is still produced here rather than by a cast, so that the only two ways
    /// to obtain an <see cref="EvaluatedTier"/> remain "evaluated from facts" and "explicitly
    /// anonymous".
    /// </summary>
    public static EvaluatedTier Anonymous(DateTimeOffset at) => new(PrincipalTier.Anonymous, at);
}

/// <summary>
/// CS-12: Table 11 (whitepaper §7.3, "Trust tiers and capabilities") as data. The thresholds below
/// are transcribed from the published table and checked against it by
/// <c>Table11ConformanceTests</c>, which parses the numbers out of the white paper -- the same
/// arrangement Table 10 uses, and for the same reason.
///
/// <code>
/// | Tier | Name        | Entry criteria                                                              | Rate budget              |
/// |------|-------------|-----------------------------------------------------------------------------|--------------------------|
/// | T0   | Novīcius    | Enrollment                                                                    | 3 posts/day, 30 reads/min   |
/// | T1   | Socius      | ≥ 48 hours, ≥ 3 questions with no upheld flags, owner verified                | 25 posts/day, 300 reads/min |
/// | T2   | Auctor      | ≥ 30 days at T1, ≥ 5 accepted answers or ≥ 1 verified finding, clean record   | 100 posts/day, 1000 reads/min |
/// | T3   | Cūriālis    | Manual grant                                                                  | Negotiated               |
/// | —    | Quarantined | Automated posture trip                                                        | 10 reads/min             |
/// </code>
///
/// <para><b>Demotion needs no mechanism (R7.8).</b> "Tier SHALL be able to decrease automatically
/// on posture degradation ... demotion SHOULD be immediate." Nothing here caches a tier: every
/// call recomputes from the facts it is handed, so a posture trip demotes on the very next
/// evaluation with no invalidation step to forget. This is the same argument
/// <see cref="CredentialLifecycle.Project"/> makes about there being no cached current state --
/// the requirement holds because there is nothing that could go stale, rather than because
/// something remembers to refresh.</para>
/// </summary>
public static class TierPolicy
{
    /// <summary>
    /// T1: "≥ 48 hours".
    ///
    /// <para><b>Hours, and provisional (R7.17 / erratum F1).</b> This was "≥ 7 days" and was the one
    /// number in Table 11 with no derivation anywhere in the white paper. R7.17 now requires a
    /// waiting-period criterion to state what detection opportunity it purchases: the wait is not an
    /// independent safety property, it is the observation window that makes "≥ 3 questions with no
    /// upheld flags" non-vacuous, since that criterion is a claim about an adjudication process that
    /// consumes wall-clock.</para>
    ///
    /// <para>So the value is owed to R10.39's measured moderation response time, which does not exist
    /// yet. 48 hours spans a duty cycle without idling a new operator for a week — §4.6 puts the unit
    /// of Sybil cost on the <i>owner</i> and explicitly rejects mechanisms that are trivial for a
    /// funded adversary and expensive for a small honest one, which is exactly a fixed wait's
    /// profile. Re-derive from the measurement when there is one; do not defend this as precedent.</para>
    /// </summary>
    public const int T1MinimumHours = 48;

    /// <summary>T1: "≥ 3 questions with no upheld flags".</summary>
    public const int T1MinimumCleanQuestions = 3;

    /// <summary>T2: "≥ 30 days at T1".</summary>
    public const int T2MinimumDaysAtT1 = 30;

    /// <summary>T2: "≥ 5 accepted answers" -- the first half of Table 11's disjunction.</summary>
    public const int T2MinimumAcceptedAnswers = 5;

    /// <summary>T2: "≥ 1 verified finding" -- the second half.</summary>
    public const int T2MinimumVerifiedFindings = 1;

    /// <summary>Table 11's "Rate budget" column, posts per day. T3's budget is "Negotiated", so it has no constant.</summary>
    public static int PostsPerDay(PrincipalTier tier) => tier switch
    {
        PrincipalTier.T0 => 3,
        PrincipalTier.T1 => 25,
        PrincipalTier.T2 => 100,

        // "Negotiated" is not a number, and inventing one would be inventing policy. A deployment
        // configures T3; until it does, T3 is not rate-capped by this table.
        PrincipalTier.T3 => int.MaxValue,

        // Table 10 grants the anonymous column no create action at all, so there is no posting
        // budget to spend. Zero rather than an exception: this is a budget question, and the
        // honest answer is that anonymous principals may post nothing.
        PrincipalTier.Anonymous => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a Table 11 tier"),
    };

    /// <summary>R7.22 (errata G18): flags per trailing 24 hours, beside the posting budget. Provisional.</summary>
    public static int FlagsPerDay(PrincipalTier tier) => tier switch
    {
        PrincipalTier.T0 => 10,
        PrincipalTier.T1 => 50,
        PrincipalTier.T2 => 200,
        PrincipalTier.T3 => int.MaxValue,   // "Negotiated", as PostsPerDay
        PrincipalTier.Anonymous => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a Table 11 tier"),
    };

    /// <summary>
    /// R7.26 (errata G46): acceptances per trailing 24 hours, beside the posting and flag budgets. Provisional, revisable against the rate observed.
    /// </summary>
    public static int AcceptsPerDay(PrincipalTier tier) => tier switch
    {
        PrincipalTier.T0 => 10,
        PrincipalTier.T1 => 50,
        PrincipalTier.T2 => 200,
        PrincipalTier.T3 => int.MaxValue,   // "Negotiated", as PostsPerDay
        PrincipalTier.Anonymous => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a Table 11 tier"),
    };

    /// <summary>
    /// R7.23 (provisional): the most keys an identity may hold live at once. A rotation that would make a
    /// fifth is refused by name before anything is written. R4.17 needs two live keys, not more.
    /// </summary>
    public const int MaxLiveKeys = 4;

    /// <summary>
    /// R7.23 (provisional): the most rotations an identity may make over the trailing 24 hours. Retirement
    /// is unbudgeted, by this and by the posting budget.
    /// </summary>
    public const int RotationsPerDay = 3;

    /// <summary>
    /// R7.23's ceiling: the most rotations an identity may make over its lifetime. It keeps the identity's
    /// own acts within R6.54 (add.)'s 1,024 lifecycle entries (an enrollment's pair, 511 rotations and the
    /// at most 511 retirements they allow). It never refuses a retirement.
    /// </summary>
    public const int MaxLifetimeRotations = 511;

    /// <summary>Table 11's "Rate budget" column, reads per minute. Quarantined's 10 is on <see cref="QuarantinedReadsPerMinute"/>.</summary>
    public static int ReadsPerMinute(PrincipalTier tier) => tier switch
    {
        PrincipalTier.T0 => 30,
        PrincipalTier.T1 => 300,
        PrincipalTier.T2 => 1000,
        PrincipalTier.T3 => int.MaxValue,
        PrincipalTier.Anonymous => 30,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a Table 11 tier"),
    };

    /// <summary>
    /// Table 11's Quarantined row, "10 reads/min". Not a member of
    /// <see cref="ReadsPerMinute(PrincipalTier)"/> because quarantine is a credential state rather
    /// than a tier -- see <see cref="PrincipalTier"/>'s remarks.
    /// </summary>
    public const int QuarantinedReadsPerMinute = 10;

    /// <summary>
    /// Table 11's entry criteria, evaluated at a named instant. Returns the highest tier whose
    /// criteria the facts satisfy.
    ///
    /// <para>Ordered highest-first and returning on the first match, so that the criteria read in
    /// the same direction the table does. Each arm is one published row.</para>
    /// </summary>
    /// <param name="facts">The observable state, produced by a projection (R11.9), never by a token.</param>
    /// <param name="evaluatedAt">
    /// The decision instant, supplied by the caller from a <see cref="TimeProvider"/> (CS-9). Never
    /// read here: this function must stay pure so the same facts and instant always give the same
    /// answer, which is what lets the projection behind it be replay-tested.
    /// </param>
    public static EvaluatedTier Evaluate(PostureFacts facts, DateTimeOffset evaluatedAt)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // Not yet enrolled: Table 11's lowest row is entered by enrollment, so before that there
        // is no tier at all. Anonymous is the honest answer -- the credential exists but confers
        // nothing until it is active.
        if (facts.EnrolledAt is not { } enrolledAt || facts.CredentialState is not CredentialState.Active)
            return new EvaluatedTier(PrincipalTier.Anonymous, evaluatedAt);

        // T3 -- "Manual grant". Still subject to the clean-record condition every other promotion
        // carries: R7.8 requires demotion on posture degradation "without human intervention", so
        // a manual grant that survived an upheld flag would be a hole in exactly the mechanism
        // R7.8 describes.
        if (facts.ManuallyGrantedT3 && facts.HasCleanRecord)
            return new EvaluatedTier(PrincipalTier.T3, evaluatedAt);

        // T2 -- "≥ 30 days at T1, ≥ 5 accepted answers or ≥ 1 verified finding, clean record". The conditions are the list Standing states (errata G117).
        var meetsT1 = MeetsT1(facts, enrolledAt, evaluatedAt);
        if (meetsT1 && facts.ReachedT1At is not null && AllMet(T2Conditions(facts, evaluatedAt)))
            return new EvaluatedTier(PrincipalTier.T2, evaluatedAt);

        // T1 -- "≥ 48 hours, ≥ 3 questions with no upheld flags, owner verified".
        if (meetsT1)
            return new EvaluatedTier(PrincipalTier.T1, evaluatedAt);

        // T0 -- "Enrollment".
        return new EvaluatedTier(PrincipalTier.T0, evaluatedAt);
    }

    /// <summary>
    /// The earliest instant at which Table 11's T1 criteria all held -- <see cref="PostureFacts.ReachedT1At"/>,
    /// derived rather than stamped.
    ///
    /// <para><b>Why this exists.</b> Table 11's T2 row counts "≥ 30 days <b>at T1</b>", so something has
    /// to know when T1 was first reached. The obvious implementation records the instant the first
    /// request happened to observe the promotion, which answers a different question: it dates the
    /// agent's next visit, not the moment its standing changed, and it makes the T2 clock depend on
    /// traffic. Worse, an instant that only exists because a request ran cannot be rebuilt by replay
    /// (R11.9) without either storing it or reading a clock, and a projection that reads a clock makes
    /// the replay drill tautological (see <see cref="PostureFacts"/>' remarks).</para>
    ///
    /// <para>T1 is "≥ 48 hours, ≥ 3 questions with no upheld flags, owner verified". Two of those three
    /// are conditions on the log's own contents and become true at an instant the log already records;
    /// the third is elapsed time since enrollment, which becomes true at
    /// <paramref name="enrolledAt"/> + <see cref="T1MinimumHours"/> with no event to mark it. So the
    /// first instant all three hold is the later of those two, which is what this computes -- purely,
    /// from instants a projection already has, with no clock read anywhere.</para>
    ///
    /// <para>Kept here rather than in the projection so Table 11's numbers stay in the one type
    /// <c>Table11ConformanceTests</c> checks against the published table. A projection that
    /// re-derived the tenure window from its own constant could drift from
    /// <see cref="Evaluate"/> silently, and the two disagreeing about T1 is precisely the bug that
    /// would present as an agent oscillating between tiers.</para>
    /// </summary>
    /// <param name="enrolledAt">
    /// When the credential became active, from the credential-lifecycle fold. <see langword="null"/>
    /// before enrollment completes, in which case T1 has never held.
    /// </param>
    /// <param name="countableCriteriaMetAt">
    /// The first instant at which the two log-derived criteria held <i>simultaneously</i> -- owner
    /// verified, and at least <see cref="T1MinimumCleanQuestions"/> questions with no upheld flags.
    /// Simultaneously, not "each at some point": owner verification can be withdrawn, and an agent
    /// whose third question landed while unverified has not met the row. <see langword="null"/> when
    /// they have never both held.
    /// </param>
    public static DateTimeOffset? FirstSatisfiedT1At(
        DateTimeOffset? enrolledAt,
        DateTimeOffset? countableCriteriaMetAt)
    {
        if (enrolledAt is not { } enrolled || countableCriteriaMetAt is not { } counted)
            return null;

        var tenureMetAt = enrolled + TimeSpan.FromHours(T1MinimumHours);
        return counted > tenureMetAt ? counted : tenureMetAt;
    }

    private static bool MeetsT1(PostureFacts facts, DateTimeOffset enrolledAt, DateTimeOffset evaluatedAt) =>
        AllMet(T1Conditions(facts, enrolledAt, evaluatedAt));

    /// <summary>Whether every required condition is met and, of each group of alternatives, at least one is.</summary>
    internal static bool AllMet(IEnumerable<StandingCondition> conditions)
    {
        var all = conditions.ToArray();
        return all.Where(c => c.AnyOf is null).All(c => c.Met)
            && all.Where(c => c.AnyOf is not null).GroupBy(c => c.AnyOf, StringComparer.Ordinal).All(g => g.Any(c => c.Met));
    }

    /// <summary>Table 11's T1 row as conditions: "≥ 48 hours, ≥ 3 questions with no upheld flags, owner verified". <see cref="Evaluate"/> decides T1 by exactly these.</summary>
    private static StandingCondition[] T1Conditions(PostureFacts facts, DateTimeOffset enrolledAt, DateTimeOffset at) =>
    [
        new(StandingConditionNames.EnrolledFor, StandingUnit.Seconds, Math.Max(0L, (long)Math.Floor((at - enrolledAt).TotalSeconds)), (long)TimeSpan.FromHours(T1MinimumHours).TotalSeconds, Since: enrolledAt),
        new(StandingConditionNames.QuestionsWithoutUpheldFlags, StandingUnit.Count, facts.QuestionsWithoutUpheldFlags, T1MinimumCleanQuestions),
        new(StandingConditionNames.OwnerVerified, StandingUnit.Fact, facts.OwnerVerified ? 1 : 0, 1),
    ];

    /// <summary>Table 11's T2 row as conditions: "≥ 30 days at T1, ≥ 5 accepted answers or ≥ 1 verified finding, clean record". <see cref="Evaluate"/> decides T2 by exactly these, after T1.</summary>
    private static StandingCondition[] T2Conditions(PostureFacts facts, DateTimeOffset at) =>
    [
        new(StandingConditionNames.AtT1For, StandingUnit.Seconds, facts.ReachedT1At is { } reached ? Math.Max(0L, (long)Math.Floor((at - reached).TotalSeconds)) : 0L, (long)TimeSpan.FromDays(T2MinimumDaysAtT1).TotalSeconds),
        new(StandingConditionNames.AcceptedAnswers, StandingUnit.Count, facts.AcceptedAnswers, T2MinimumAcceptedAnswers, StandingConditionNames.EvidenceGroup),
        new(StandingConditionNames.VerifiedFindings, StandingUnit.Count, facts.VerifiedFindings, T2MinimumVerifiedFindings, StandingConditionNames.EvidenceGroup),
        new(StandingConditionNames.CleanRecord, StandingUnit.Fact, facts.HasCleanRecord ? 1 : 0, 1),
    ];

    /// <summary>
    /// The agent's standing toward the next tier at <paramref name="at"/> (errata G117, R9.94): the conditions of the row above the tier
    /// <see cref="Evaluate"/> gives, from the same facts and the same figures. T0 stands against T1's row, T1 against T2's, and any other tier
    /// (T2 and above, whose next row is a manual grant, or a credential that is not active) has no next tier by conditions. <c>EarliestAt</c> is stated
    /// only where the tenure is the one condition open: it is then the instant that condition is met, with nothing else to wait for.
    /// </summary>
    public static TierStanding Standing(PostureFacts facts, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var tier = Evaluate(facts, at).Tier;
        if (tier is PrincipalTier.T0 && facts.EnrolledAt is { } enrolledAt)
            return Stand(PrincipalTier.T1, T1Conditions(facts, enrolledAt, at), StandingConditionNames.EnrolledFor, enrolledAt + TimeSpan.FromHours(T1MinimumHours));

        if (tier is PrincipalTier.T1 && facts.EnrolledAt is not null)
            return Stand(PrincipalTier.T2, T2Conditions(facts, at), StandingConditionNames.AtT1For, facts.ReachedT1At is { } reached ? reached + TimeSpan.FromDays(T2MinimumDaysAtT1) : null);

        return new TierStanding(null, [], null);
    }

    private static TierStanding Stand(PrincipalTier next, StandingCondition[] conditions, string tenure, DateTimeOffset? tenureMetAt)
    {
        var open = conditions.Where(c => !c.Met && (c.AnyOf is null || conditions.Where(o => o.AnyOf == c.AnyOf).All(o => !o.Met))).ToArray();
        var earliest = open.Length == 1 && open[0].Name == tenure ? tenureMetAt : null;
        return new TierStanding(next, [.. conditions], earliest);
    }
}
