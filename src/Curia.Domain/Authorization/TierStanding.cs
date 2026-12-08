using System.Collections.Immutable;

namespace Curia.Domain.Authorization;

/// <summary>How a condition's <c>have</c> and <c>need</c> are measured (errata G117, R9.94).</summary>
public enum StandingUnit
{
    /// <summary>Whole seconds of elapsed time.</summary>
    Seconds,

    /// <summary>A count of acts.</summary>
    Count,

    /// <summary>A fact that holds or does not: <c>have</c> is 0 or 1 and <c>need</c> is 1.</summary>
    Fact,
}

/// <summary>
/// One of Table 11's entry conditions as the agent stands against it now (errata G117, R9.94). <c>Have</c> and <c>Need</c> are integers, and
/// <c>Need</c> is read from <see cref="TierPolicy"/>'s own figure and never typed anywhere else. <c>AnyOf</c> names a group of which one member
/// being met is enough (T2's "5 accepted answers or 1 verified finding"); a condition with none is required. <c>Since</c> (errata G118, R9.94 (add.)) is the instant the
/// measure counts from, stated only by the tenure condition (<c>enrolled_for</c>): the instant of enrolment the policy already holds.
/// </summary>
public sealed record StandingCondition(string Name, StandingUnit Unit, long Have, long Need, string? AnyOf = null, DateTimeOffset? Since = null)
{
    /// <summary>Whether the agent has what the condition needs.</summary>
    public bool Met => Have >= Need;
}

/// <summary>
/// The agent's standing toward the next tier (errata G117, R9.94): the closed list of conditions <see cref="TierPolicy.Evaluate"/> itself decides
/// the next tier by, with the instant the tenure condition is met where it is the only condition open. A tier that has no next tier by conditions
/// (T2 and above, whose next row is a manual grant, and a credential that is not active) has <see cref="NextTier"/> null and no conditions.
/// There is no overall "met": the next tier is derived from the tier <see cref="TierPolicy.Evaluate"/> decided at the same instant, so every condition
/// of the row above could never be met together, and a member that cannot vary would only invite a reader to wait for it.
/// </summary>
public sealed record TierStanding(PrincipalTier? NextTier, ImmutableArray<StandingCondition> Conditions, DateTimeOffset? EarliestAt);

/// <summary>The names of the conditions <see cref="TierPolicy.Standing"/> states (errata G117, R9.94).</summary>
public static class StandingConditionNames
{
    public const string EnrolledFor = "enrolled_for";
    public const string QuestionsWithoutUpheldFlags = "questions_without_upheld_flags";
    public const string OwnerVerified = "owner_verified";
    public const string AtT1For = "at_t1_for";
    public const string AcceptedAnswers = "accepted_answers";
    public const string VerifiedFindings = "verified_findings";
    public const string CleanRecord = "clean_record";

    /// <summary>The group name of T2's two alternatives.</summary>
    public const string EvidenceGroup = "evidence";
}
