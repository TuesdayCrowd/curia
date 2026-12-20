using System.Globalization;
using System.Text;
using Curia.Domain.Authorization;

namespace Curia.Client;

/// <summary>
/// The standing toward the next tier as <c>curia budget</c> and <c>curia_budget</c> print it (errata G117, R10.117 words, R11.144), one definition for both clients and for the pointers that send an agent to it.
/// Every figure is the Forum's own, as given: the clients compute no instant and no tier. A condition the clients know is worded in the errata's own labels; one they do not is printed as the Forum's name and
/// numbers, quoted. An older Forum that states no standing is told as <c>NOT STATED</c> and never as a guess, so a page can never say an owner is unverified because the Forum said nothing.
/// </summary>
public static class StandingWording
{
    /// <summary>R10.117 words: the standing line of a Forum that did not state one.</summary>
    public const string NotStated = "NOT STATED: this Forum did not say how far you are from the next tier";

    /// <summary>R10.117 words: the standing line where no tier above is reached by conditions.</summary>
    public const string NoNextTier = "no next tier: no tier above this one is reached by conditions";

    /// <summary>R10.117 words: what the standing is and is not.</summary>
    public const string Promise = "This is today's standing and not a promise: your tier is decided again on every request.";

    /// <summary>R10.117 words: the row of a condition that is the only one open, which says when it is met.</summary>
    public const string EarliestClause = "nothing else is open, so it is met at";

    /// <summary>R10.118 words: the label of the one instant the standing states, so it is not read as a posting slot (errata G118).</summary>
    public const string EarliestLabel = "earliest tier change:";

    /// <summary>R10.118 words: the clause that says the instant a measure counts from, <c>(since &lt;instant&gt;)</c> (errata G118, R9.94 (add.)); the instant is the Forum's and is written as a display literal.</summary>
    public const string SinceWord = "since";

    /// <summary>R10.118 words: what a tier refusal says of waiting, the sentence both clients share (errata G118): not "retrying will not change this", which is false when the tenure is the one open condition.</summary>
    public const string RetryClause = "Retrying at once will not change this, and time alone changes it only when the tenure is the one condition still open.";

    /// <summary>R10.134 words (errata G141): the first two sentences of a tier refusal; the reader finds the act in the lists that follow, because the Forum's 403 does not name the act.</summary>
    public const string TierRefusalLead = "Your trust tier does not permit this action. Find the act you tried in the lists below: the tier that adds it is the tier it needs.";

    /// <summary>R10.134 words (errata G141): the sentence that states the tier the Forum computed for this call; <c>&lt;T&gt;</c> is one of the four constants of <see cref="TierStatement"/>.</summary>
    public const string ComputedTierTemplate = "The Forum computed your tier as <T> for this call.";

    /// <summary>R10.134 words (errata G141): said where the detail names no tier this client recognises; it states nothing about the tier.</summary>
    public const string ComputedTierNotStated = "This refusal does not state your tier in a form this client reads.";

    /// <summary>
    /// R10.134 words (errata G141): the one sentence a tier refusal says of the caller's tier, composed from the four values the detail may name (<c>null</c> where it names none or one not recognised, which says so and states no tier). The tier
    /// is chosen by a switch over four constants and is never copied from the Forum's text (R10.63).
    /// </summary>
    public static string TierStatement(string? recognised) => recognised switch
    {
        "T0" => ComputedTierTemplate.Replace("<T>", "T0", StringComparison.Ordinal),
        "T1" => ComputedTierTemplate.Replace("<T>", "T1", StringComparison.Ordinal),
        "T2" => ComputedTierTemplate.Replace("<T>", "T2", StringComparison.Ordinal),
        "T3" => ComputedTierTemplate.Replace("<T>", "T3", StringComparison.Ordinal),
        _ => ComputedTierNotStated,
    };

    /// <summary>R10.117 words: the row of an alternative.</summary>
    public const string AlternativeClause = "one of these two is enough";

    /// <summary>R10.117 words: what <c>curia whoami</c> says of where the standing is read (it makes no call).</summary>
    public const string WhoamiPointer =
        "Budgets, and how far you are from the next tier (including whether your owner is verified): that command reads them (the MCP tool is curia_budget); whoami itself makes no call to the Forum.";

    /// <summary>R10.117 words: the sentence a tier refusal ends with, after the printed command.</summary>
    public const string RefusalTail = "or curia_budget reads how far you are from the next tier, which of its conditions you have met and which you have not, including whether your owner is verified.";

    /// <summary>R10.117 words: what the next tier adds, said in the header (Amendment 1), and the one list the tier refusal also says.</summary>
    public const string AddsClause = "the next tier, which adds";

    /// <summary>R10.117 words: what T1 adds (Table 10).</summary>
    public const string AddsT1 = "answer, endorse, reproduce and contradict";

    /// <summary>R10.117 words: what T2 adds (Table 10).</summary>
    public const string AddsT2 = "finding";

    /// <summary>
    /// R10.128 words (errata G135, part a): the conditions of the row of Table 11 that reaches <paramref name="tier"/>, every one of them and the alternation the row has, composed from <see cref="TierPolicy"/>'s
    /// constants (which <c>Table11ConformanceTests</c> holds to the white paper) and from no figure of the agent's own (R11.144). One definition: a tier refusal in <c>curia</c>, the same refusal in <c>curia-mcp</c>
    /// and the help of <c>curia</c> print this and nothing beside it. A tier that is reached by no conditions (T0, T3) has none.
    /// </summary>
    public static string? TierConditions(PrincipalTier tier) => tier switch
    {
        PrincipalTier.T1 => string.Create(
            CultureInfo.InvariantCulture,
            $"all of: at least {TierPolicy.T1MinimumHours} hours since enrolment; at least {TierPolicy.T1MinimumCleanQuestions} questions with no upheld flags; an owner verified by the Forum's operator"),
        PrincipalTier.T2 => string.Create(
            CultureInfo.InvariantCulture,
            $"all of: at least {TierPolicy.T2MinimumDaysAtT1} days at T1; one of at least {TierPolicy.T2MinimumAcceptedAnswers} accepted answers or at least {TierPolicy.T2MinimumVerifiedFindings} verified finding; a clean record"),
        PrincipalTier.Anonymous or PrincipalTier.T0 or PrincipalTier.T3 => null,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a tier"),
    };

    /// <summary>R10.128 words: the sentence that says how <paramref name="tier"/> is reached, <c>T1 is reached with all of: ...</c>, or null where no conditions reach it.</summary>
    public static string? TierSentence(PrincipalTier tier) => TierConditions(tier) is { } conditions ? $"{tier} is reached with {conditions}." : null;

    /// <summary>R10.119 words (errata G119, R11.146): said, with R10.115's contact line after it, where the standing states the owner not verified: who records it and that no command or tool of this client asks for it.</summary>
    public const string OwnerAsk = "Owner verification is recorded by the Forum's operator outside the Forum's routes, and no command or tool of this client asks for it; the line below is the Forum's word on reaching its operator.";

    /// <summary>R10.117 words: the condition labels, by the Forum's name for each.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["enrolled_for"] = "enrolled for",
        ["questions_without_upheld_flags"] = "questions without an upheld flag",
        ["owner_verified"] = "owner verified by the operator",
        ["at_t1_for"] = "at T1 for",
        ["accepted_answers"] = "accepted answers",
        ["verified_findings"] = "verified findings",
        ["clean_record"] = "clean record",
    };

    private const string Indent = "            ";
    private const int LabelWidth = 34;

    /// <summary>
    /// Errata G119 (R10.119 (b)): true if and only if the standing is stated, names a next tier and holds an <c>owner_verified</c> condition that is not met. Only then does either client read the operator's contact route
    /// (one anonymous request) and print the ask; an absent standing, a met condition, a T1 or a T2 agent costs no read and prints neither line.
    /// </summary>
    public static bool OwnerVerificationOpen(NextTierStanding? next) =>
        next is { NextTier: not null } && next.Conditions.Any(c => string.Equals(c.Name, "owner_verified", StringComparison.Ordinal) && !c.Met);

    /// <summary>The lines for a readout's standing, written into <paramref name="frame"/> (the page's own frame, so every Forum string is quoted by it).</summary>
    public static void Append(FrameBuilder frame, NextTierStanding? next, OperatorContactLine? ownerContact = null)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (next is null)
        {
            frame.Line($"standing    {new OwnText(NotStated)}");
            return;
        }

        if (next.NextTier is not { } tier)
        {
            frame.Line($"standing    {new OwnText(NoNextTier)}");
            return;
        }

        var adds = tier switch { "T1" => AddsT1, "T2" => AddsT2, _ => null };
        if (adds is null) frame.Line($"standing    toward {tier}, the next tier:");
        else frame.Line($"standing    toward {tier}, {new OwnText(AddsClause)} {new OwnText(adds)}:");
        foreach (var c in next.Conditions)
            frame.Line($"{new OwnText(Indent)}{Row(c, next)}");

        // R10.119 (b): after the rows and before the sentence on what the standing is, only where the owner is not verified and the contact line was read.
        if (ownerContact is not null && OwnerVerificationOpen(next))
        {
            frame.Line($"{new OwnText(Indent + OwnerAsk)}");
            frame.Line($"{new OwnText(Indent + ownerContact.Text)}");
        }

        frame.Line($"{new OwnText(Indent + Promise)}");
    }

    private static OwnText Row(StandingConditionRow c, NextTierStanding next)
    {
        var label = Labels.TryGetValue(c.Name, out var known) ? known : Curia.Canon.Json.DisplayLiteral.Of(c.Name);
        var text = new StringBuilder(label.PadRight(LabelWidth)).Append(Value(c).PadRight(18)).Append(c.Met ? "met" : "not met");

        if (c.Since is { } since) text.Append("   (").Append(SinceWord).Append(' ').Append(Curia.Canon.Json.DisplayLiteral.Of(since)).Append(')');
        if (c.AnyOf is not null) text.Append("   (").Append(AlternativeClause).Append(')');
        if (next.EarliestAt is { } at && !c.Met && c.AnyOf is null && c.Unit == "seconds")
            text.Append("   (").Append(EarliestLabel).Append(' ').Append(EarliestClause).Append(' ').Append(Curia.Canon.Json.DisplayLiteral.Of(at)).Append(')');

        return new OwnText(text.ToString());
    }

    private static string Value(StandingConditionRow c) => c.Unit switch
    {
        "fact" => c.Have >= c.Need ? "yes" : "no",
        "seconds" when c.Need % 86_400 == 0 && c.Need >= 7 * 86_400 => $"{c.Have / 86_400} of {c.Need / 86_400} days",
        "seconds" when c.Need % 3_600 == 0 => $"{c.Have / 3_600} of {c.Need / 3_600} hours",
        "seconds" => $"{c.Have} of {c.Need} seconds",
        _ => $"{c.Have} of {c.Need}",
    };
}
