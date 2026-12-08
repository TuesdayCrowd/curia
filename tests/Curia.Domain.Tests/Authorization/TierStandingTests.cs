using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Authorization;
using Curia.Domain.Credentials;
using Xunit;

namespace Curia.Domain.Tests.Authorization;

/// <summary>
/// TPG1 and its neighbours (errata G117, R9.94): the standing the readout states is the policy's own. The oracle for the tier is a second, hand-written reading of Table 11 built from the
/// <b>published</b> numbers (<see cref="PublishedTable11"/>) and not from <see cref="TierPolicy"/>'s constants, so a figure that drifts in the policy is red here.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TierStandingTests
{
    private static readonly DateTimeOffset Enrolled = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static int T1Hours => PublishedTable11.Rows["T1"].Thresholds[0];

    private static int T1Questions => PublishedTable11.Rows["T1"].Thresholds[1];

    private static int T2Days => PublishedTable11.Rows["T2"].Thresholds[0];

    private static int T2Answers => PublishedTable11.Rows["T2"].Thresholds[1];

    private static int T2Findings => PublishedTable11.Rows["T2"].Thresholds[2];

    /// <summary>Table 11, read from the published numbers: the tier a set of facts earns at an instant.</summary>
    private static PrincipalTier Expected(PostureFacts f, DateTimeOffset at)
    {
        if (f.EnrolledAt is not { } enrolled || f.CredentialState is not CredentialState.Active) return PrincipalTier.Anonymous;
        if (f.ManuallyGrantedT3 && f.UpheldFlags == 0) return PrincipalTier.T3;

        var t1 = at - enrolled >= TimeSpan.FromHours(T1Hours) && f.QuestionsWithoutUpheldFlags >= T1Questions && f.OwnerVerified;
        if (t1 && f.ReachedT1At is { } r && at - r >= TimeSpan.FromDays(T2Days) && (f.AcceptedAnswers >= T2Answers || f.VerifiedFindings >= T2Findings) && f.UpheldFlags == 0)
            return PrincipalTier.T2;

        return t1 ? PrincipalTier.T1 : PrincipalTier.T0;
    }

    private static IEnumerable<(PostureFacts Facts, DateTimeOffset At)> Grid()
    {
        foreach (var state in new[] { CredentialState.Active, CredentialState.Quarantined })
        foreach (var enrolledOffset in new[] { (TimeSpan?)null, TimeSpan.Zero })
        foreach (var elapsed in new[] { TimeSpan.Zero, TimeSpan.FromHours(T1Hours).Subtract(TimeSpan.FromSeconds(1)), TimeSpan.FromHours(T1Hours), TimeSpan.FromDays(10), TimeSpan.FromDays(40), TimeSpan.FromDays(80) })
        foreach (var questions in new[] { 0, T1Questions - 1, T1Questions, T1Questions + 1 })
        foreach (var owner in new[] { false, true })
        foreach (var reached in new DateTimeOffset?[] { null, Enrolled.AddDays(2), Enrolled.AddDays(30) })
        foreach (var answers in new[] { 0, T2Answers - 1, T2Answers })
        foreach (var findings in new[] { 0, T2Findings })
        foreach (var upheld in new[] { 0, 1 })
        foreach (var manual in new[] { false, true })
            yield return (new PostureFacts(state, enrolledOffset is null ? null : Enrolled, reached, owner, questions, answers, findings, upheld, manual), Enrolled + elapsed);
    }

    private static StandingCondition Of(TierStanding s, string name) => s.Conditions.Single(c => c.Name == name);

    /// <summary>
    /// TPG1. Over every tier boundary (the grid above: a second short of 48 hours, exactly 48, an upheld flag, no owner, a manual grant, a credential that is not active): the tier is the oracle's;
    /// the next tier is the one above (T1 for T0, T2 for T1, none otherwise); each condition's name, <c>have</c> and <c>need</c> are the facts and Table 11's published figures; <c>met</c> is
    /// <c>have</c> at least <c>need</c>; and the row above is never met together (the tier would be higher), which is why no overall "met" is stated.
    /// </summary>
    [Fact]
    public void R9_94_TPG1_TheStandingIsTheTierFunctionsOwn()
    {
        var problems = new List<string>();
        var rows = 0;
        foreach (var (f, at) in Grid())
        {
            rows++;
            var tier = TierPolicy.Evaluate(f, at).Tier;
            if (tier != Expected(f, at)) problems.Add($"tier: Expected {Expected(f, at)} Actual {tier} for {f} at +{at - Enrolled}");

            var s = TierPolicy.Standing(f, at);
            PrincipalTier? next = tier == PrincipalTier.T0 && f.EnrolledAt is not null ? PrincipalTier.T1 : tier == PrincipalTier.T1 ? PrincipalTier.T2 : null;
            if (s.NextTier != next) problems.Add($"next tier: Expected {next} Actual {s.NextTier} (tier {tier})");
            if (next is null)
            {
                if (s.Conditions.Length != 0 || s.EarliestAt is not null) problems.Add($"no next tier states conditions or an instant: {s}");
                continue;
            }

            foreach (var c in s.Conditions)
                if (c.Met != (c.Have >= c.Need)) problems.Add($"{c.Name}: met is not have >= need");

            var required = s.Conditions.Where(c => c.AnyOf is null).All(c => c.Met);
            var alternatives = s.Conditions.Where(c => c.AnyOf is not null).GroupBy(c => c.AnyOf).All(g => g.Any(c => c.Met));
            if (required && alternatives) problems.Add($"the next tier's row is met together at tier {tier}: {f}");

            if (next is PrincipalTier.T1)
            {
                var elapsed = (long)(at - f.EnrolledAt!.Value).TotalSeconds;
                Check(problems, Of(s, StandingConditionNames.EnrolledFor), StandingUnit.Seconds, Math.Max(0, elapsed), T1Hours * 3600L);
                Check(problems, Of(s, StandingConditionNames.QuestionsWithoutUpheldFlags), StandingUnit.Count, f.QuestionsWithoutUpheldFlags, T1Questions);
                Check(problems, Of(s, StandingConditionNames.OwnerVerified), StandingUnit.Fact, f.OwnerVerified ? 1 : 0, 1);
            }
            else
            {
                Check(problems, Of(s, StandingConditionNames.AtT1For), StandingUnit.Seconds, f.ReachedT1At is { } r ? Math.Max(0, (long)(at - r).TotalSeconds) : 0, T2Days * 86_400L);
                Check(problems, Of(s, StandingConditionNames.AcceptedAnswers), StandingUnit.Count, f.AcceptedAnswers, T2Answers);
                Check(problems, Of(s, StandingConditionNames.VerifiedFindings), StandingUnit.Count, f.VerifiedFindings, T2Findings);
                Check(problems, Of(s, StandingConditionNames.CleanRecord), StandingUnit.Fact, f.HasCleanRecord ? 1 : 0, 1);
                if (Of(s, StandingConditionNames.AcceptedAnswers).AnyOf != Of(s, StandingConditionNames.VerifiedFindings).AnyOf || Of(s, StandingConditionNames.AcceptedAnswers).AnyOf is null)
                    problems.Add("the two T2 alternatives are not one group");
            }
        }

        Assert.True(rows > 1000, $"the grid is {rows} rows");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(10)));
    }

    private static void Check(List<string> problems, StandingCondition c, StandingUnit unit, long have, long need)
    {
        if (c.Unit != unit || c.Have != have || c.Need != need) problems.Add($"{c.Name}: Expected {unit} {have} of {need} Actual {c.Unit} {c.Have} of {c.Need}");
    }

    /// <summary>
    /// TPG1c. <c>earliest_at</c> is stated where, and only where, the tenure is the one condition open: a T0 agent with its questions and owner and 47 hours has it, at enrolment plus the published hours; one short a question,
    /// or an owner, or both, has none; a T1 agent with its evidence and a clean record has it at reaching T1 plus the published days; one with neither alternative has none.
    /// </summary>
    [Fact]
    public void R9_94_TPG1c_TheEarliestInstantIsStatedOnlyWhereTheTenureIsTheOneOpenCondition()
    {
        var ready = new PostureFacts(CredentialState.Active, Enrolled, null, true, T1Questions);
        var at = Enrolled.AddHours(T1Hours - 1);

        Assert.Equal(Enrolled.AddHours(T1Hours), TierPolicy.Standing(ready, at).EarliestAt);
        Assert.Null(TierPolicy.Standing(ready with { QuestionsWithoutUpheldFlags = T1Questions - 1 }, at).EarliestAt);
        Assert.Null(TierPolicy.Standing(ready with { OwnerVerified = false }, at).EarliestAt);
        Assert.Null(TierPolicy.Standing(ready with { OwnerVerified = false, QuestionsWithoutUpheldFlags = 0 }, at).EarliestAt);

        var atT1 = ready with { ReachedT1At = Enrolled.AddDays(2), AcceptedAnswers = T2Answers };
        var later = Enrolled.AddDays(2 + T2Days - 1);
        Assert.Equal(PrincipalTier.T1, TierPolicy.Evaluate(atT1, later).Tier);
        Assert.Equal(Enrolled.AddDays(2 + T2Days), TierPolicy.Standing(atT1, later).EarliestAt);
        Assert.Null(TierPolicy.Standing(atT1 with { AcceptedAnswers = 0 }, later).EarliestAt);
        Assert.Null(TierPolicy.Standing(atT1 with { UpheldFlags = 1 }, later).EarliestAt);
        Assert.Equal(Enrolled.AddDays(2 + T2Days), TierPolicy.Standing(atT1 with { AcceptedAnswers = 0, VerifiedFindings = T2Findings }, later).EarliestAt);
    }

    /// <summary>
    /// TPG3 and TPG4 at the policy. <c>have</c> for the questions is the fact the ledger decided (an agent with an upheld flag against one of its questions states the clean count it was given, and a T1 agent's
    /// clean record reads 0 of 1 once a flag is upheld); a T2 agent has no next tier, and neither has a T3 grant.
    /// </summary>
    [Fact]
    public void R9_94_TPG3_TPG4_TheCleanCountIsTheFactAndAHigherTierHasNoNextTier()
    {
        var two = new PostureFacts(CredentialState.Active, Enrolled, null, true, T1Questions - 1, UpheldFlags: 1);
        Assert.Equal(T1Questions - 1, Of(TierPolicy.Standing(two, Enrolled.AddHours(1)), StandingConditionNames.QuestionsWithoutUpheldFlags).Have);

        var t1 = new PostureFacts(CredentialState.Active, Enrolled, Enrolled.AddDays(2), true, T1Questions, UpheldFlags: 1);
        var s = TierPolicy.Standing(t1, Enrolled.AddDays(10));
        Assert.Equal(0, Of(s, StandingConditionNames.CleanRecord).Have);

        var t2 = new PostureFacts(CredentialState.Active, Enrolled, Enrolled.AddDays(2), true, T1Questions, AcceptedAnswers: T2Answers);
        var atT2 = Enrolled.AddDays(2 + T2Days);
        Assert.Equal(PrincipalTier.T2, TierPolicy.Evaluate(t2, atT2).Tier);
        Assert.Null(TierPolicy.Standing(t2, atT2).NextTier);
        Assert.Null(TierPolicy.Standing(t2 with { ManuallyGrantedT3 = true }, atT2).NextTier);
    }
}
