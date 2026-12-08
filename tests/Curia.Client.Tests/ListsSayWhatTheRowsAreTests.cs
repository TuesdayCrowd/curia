using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// LST3 to LST6 (errata G118, R10.118 words, R11.145): the words of the wait, of FAILED, of the standing and of the tier refusal, each read from the errata at test time and never from the code a probe is about.
/// The Api class <c>ListsEndToEndTests</c> holds LST1, LST2 and the Forum's side of LST5.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ListsSayWhatTheRowsAreTests
{
    private static readonly DateTimeOffset Began = new(2026, 12, 7, 9, 31, 0, TimeSpan.Zero);
    private const string Stamp = "2026-12-07T09:25:43.000000Z";

    private static PostVerification Verification(Check signature, Check inclusion, Check consistency, Check key, Check lifecycle, long? pastHead = null) =>
        new("post-1", signature, inclusion, consistency, key, lifecycle, "sha256:00", LogIndex: 3, AnchorTreeSize: 6, PastHeadTreeSize: pastHead, PastHeadTimestamp: pastHead is null ? null : Stamp);

    private static string Fold(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// LST3. The closing past the head ends, in the errata's own spans and order, with the verify-again sentence, the two labelled facts and "not a failure"; the wait facts name R6.24's bound and the timer's cadence as the operator's
    /// practice and the closing holds no instant but the head's own signed one. Red on the base: it ends with the operator-signs sentence the errata replaced.
    /// </summary>
    [Fact]
    public void R10_118_LST3_TheClosingPastTheHeadSaysWhenTheNextHeadComesAsTwoLabelledFacts()
    {
        var closing = Fold(HeadSignedWords.Closing(6, Stamp, Began, anotherCheckCouldNotBeMade: false));
        var expectedEnd = Fold(PublishedLists.VerifyAgain() + " " + PublishedLists.WaitFacts() + " " + PublishedLists.NotAFailure());

        Assert.EndsWith(expectedEnd, closing, StringComparison.Ordinal);
        Assert.Contains("60 minutes", PublishedLists.WaitFacts(), StringComparison.Ordinal);
        Assert.Contains("15 minutes", PublishedLists.WaitFacts(), StringComparison.Ordinal);
        Assert.Contains("a promise of this Forum", PublishedLists.WaitFacts(), StringComparison.Ordinal);

        // No instant the client computed: the only instant in the closing is the head's own signed one (before the wait sentence).
        var instants = Regex.Matches(closing, @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.Single(instants);
        Assert.StartsWith("2026-12-07T09:25:43", instants[0].Value, StringComparison.Ordinal);
    }

    /// <summary>LST3b. A closing that also names another check keeps the suffix after the new ending, and the wait sentence appears once.</summary>
    [Fact]
    public void R10_118_LST3b_TheSuffixFollowsTheNewEndingAndTheWaitFactsAppearOnce()
    {
        var closing = Fold(HeadSignedWords.Closing(6, Stamp, Began, anotherCheckCouldNotBeMade: true));

        Assert.Equal(1, Regex.Count(closing, Regex.Escape(Fold(PublishedLists.WaitFacts())), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.True(closing.IndexOf(Fold(PublishedLists.NotAFailure()), StringComparison.Ordinal) < closing.IndexOf("Another check could not be made", StringComparison.Ordinal), closing);
    }

    /// <summary>
    /// LST4. Each failing shape's closing carries its next-step sentence from the errata: a signature, inclusion, key or lifecycle failure the first, a consistency failure the second (and both where both failed); no closing says
    /// retry; a verified post and a post that could not be checked carry neither (the controls).
    /// </summary>
    [Fact]
    public void R10_118_LST4_AFailedClosingSaysWhatToDoByTheCheckThatFailed()
    {
        var ok = Check.Verified("holds");
        var bad = Check.Failed("did not hold");
        var cases = new (string What, PostVerification V, bool NotConsistency, bool Consistency)[]
        {
            ("signature", Verification(bad, ok, ok, ok, ok), true, false),
            ("inclusion", Verification(ok, bad, ok, ok, ok), true, false),
            ("key", Verification(ok, ok, ok, bad, ok), true, false),
            ("lifecycle", Verification(ok, ok, ok, ok, bad), true, false),
            ("consistency", Verification(ok, ok, bad, ok, ok), false, true),
            ("both", Verification(bad, ok, bad, ok, ok), true, true),
        };

        var problems = new List<string>();
        foreach (var (what, v, notConsistency, consistency) in cases)
        {
            var text = Fold(v.Render());
            if (!text.Contains("FAILED. At least one check ran and did not hold.", StringComparison.Ordinal)) problems.Add($"{what}: no FAILED closing");
            if (text.Contains(Fold(PublishedLists.FailedNotConsistency()), StringComparison.Ordinal) != notConsistency) problems.Add($"{what}: the not-consistency sentence is {(notConsistency ? "missing" : "present")}");
            if (text.Contains(Fold(PublishedLists.FailedConsistency()), StringComparison.Ordinal) != consistency) problems.Add($"{what}: the consistency sentence is {(consistency ? "missing" : "present")}");
            if (Regex.IsMatch(text.Replace("Retrying", string.Empty, StringComparison.Ordinal), @"\b(retry|try again)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) problems.Add($"{what}: says to retry");
        }

        foreach (var (what, v) in new[]
        {
            ("verified", Verification(ok, ok, ok, ok, ok)),
            ("could not be checked", Verification(ok, Check.CouldNotCheck("no head"), ok, Check.CouldNotCheck("no head"), Check.CouldNotCheck("no head"))),
            ("past the head", Verification(ok, Check.CouldNotCheck("past"), ok, Check.CouldNotCheck("past"), Check.CouldNotCheck("past"), pastHead: 6)),
        })
        {
            var text = Fold(v.Render());
            if (text.Contains(Fold(PublishedLists.FailedNotConsistency()), StringComparison.Ordinal) || text.Contains(Fold(PublishedLists.FailedConsistency()), StringComparison.Ordinal))
                problems.Add($"control {what}: carries a FAILED next step");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static BudgetStanding Readout(string? since, int windowSeconds = 86_400, bool nothingCounted = true)
    {
        var enrolled = new StandingConditionRow("enrolled_for", "seconds", 28_800, 172_800, false, null, since);
        var next = new NextTierStanding("T1", [enrolled], "2026-12-09T16:00:12.0000000+00:00");
        var budgets = ImmutableArray.Create(
            new BudgetEntryStanding("posting", 3, 1, 2, new NextSlot(NextSlotKind.Instant, "2026-12-08T16:00:12.0000000+00:00")),
            new BudgetEntryStanding("acceptance", 10, 0, 10, new NextSlot(nothingCounted ? NextSlotKind.None : NextSlotKind.NotStated, null)),
            new BudgetEntryStanding("flag", 10, 0, 10, new NextSlot(NextSlotKind.None, null)));
        return new BudgetStanding("T0", "active", "2026-12-07T16:00:20.0000000+00:00", windowSeconds, budgets, next);
    }

    /// <summary>
    /// LST5. The standing page states the instant the tenure counts from after the Forum's own number, labels the tier instant "earliest tier change" and each budget's slot by its budget, and says what "none" counts over the
    /// readout's own window. Red on the base: no <c>since</c>, "next slot" for all, "nothing is counted".
    /// </summary>
    [Fact]
    public void R10_118_LST5_TheStandingStatesTheEnrolmentInstantAndLabelsTheInstantsApart()
    {
        var page = BudgetLines.Of(Readout("2026-12-07T16:00:12.0000000+00:00"));

        Assert.Matches(@"enrolled for\s+8 of 48 hours\s+not met   \(" + Regex.Escape(PublishedLists.Since()) + @" ""2026-12-07T16:00:12\.0000000\+00:00""\)", page);
        Assert.Contains("(" + PublishedLists.EarliestTierChange() + " " + PublishedStanding.Earliest() + " \"2026-12-09T16:00:12.0000000+00:00\")", page, StringComparison.Ordinal);
        Assert.Contains("next posting slot \"2026-12-08T16:00:12.0000000+00:00\"", page, StringComparison.Ordinal);
        Assert.Contains(PublishedLists.NextSlotNone("acceptance", "24 hours"), page, StringComparison.Ordinal);
        Assert.Contains(PublishedLists.NextSlotNone("flag", "24 hours"), page, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing is counted", page, StringComparison.Ordinal);

        // The window is the readout's own, not a typed 24.
        Assert.Contains(PublishedLists.NextSlotNone("flag", "1 hours"), BudgetLines.Of(Readout("2026-12-07T16:00:12.0000000+00:00", windowSeconds: 3600)), StringComparison.Ordinal);
    }

    /// <summary>LST5b. A Forum that states no <c>since</c> (an older one) gets no clause and no guess: the row is as the base printed it, with the new label on the instant.</summary>
    [Fact]
    public void R10_118_LST5b_NoSinceMeansNoClause()
    {
        var page = BudgetLines.Of(Readout(null));

        Assert.DoesNotContain(PublishedLists.Since() + " \"", page, StringComparison.Ordinal);
        Assert.Matches(@"enrolled for\s+8 of 48 hours\s+not met   \(" + Regex.Escape(PublishedLists.EarliestTierChange()), page);
    }

    /// <summary>
    /// LST6. The tier refusal says the errata's one sentence, which is true when the tenure is the one open condition: the CLI's advice and the MCP adapter's refusal both carry it, and neither says "Retrying will not change this"
    /// or "time alone is not enough" (false for a T0 whose only open condition is the tenure).
    /// </summary>
    [Fact]
    public void R10_118_LST6_TheTierRefusalSaysTimeAloneChangesItOnlyWhenTheTenureIsTheOneOpenCondition()
    {
        var result = ForumClientTestAccess.Interpret(
            403, """{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier=T0"}""", "application/json");
        Assert.False(result.TryGetValue(out _, out var refusal), "a 403 is a refusal");

        var cli = Fold(refusal!.Summary);

        Assert.Contains(Fold(PublishedLists.RetryClause()), cli, StringComparison.Ordinal);
        Assert.DoesNotContain("Retrying will not change this", cli, StringComparison.Ordinal);
        Assert.DoesNotContain("time alone is not enough", cli, StringComparison.Ordinal);
    }
}
