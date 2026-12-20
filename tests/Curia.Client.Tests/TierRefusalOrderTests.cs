using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G141 (R10.134): a tier refusal is read in the errata's order, lead, T1's list and sentence, T2's list and sentence, then the retry clause and the standing pointer, so the retry clause is read as about the last tier.
/// Each sentence is read from the errata (<see cref="PublishedSweepWords"/>, <see cref="PublishedStanding"/>, <see cref="PublishedWordsAfter15"/>, <see cref="PublishedLists"/>) and none from <c>StandingWording</c>.
/// The Forum's 403 names the refusing agent's tier and not the act, so the page is the same for a refused <c>finding</c> (a T1 agent) and a refused <c>answer</c> (a T0 agent), which is the property the order depends on.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TierRefusalOrderTests
{
    private static Refusal Refused(string detail, string reason = "table-10/denied")
    {
        var result = ForumClientTestAccess.Interpret(
            403, $$"""{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"{{reason}}{{detail}}"}""", "application/json");
        Assert.False(result.TryGetValue(out _, out var refusal), "a 403 is a refusal");
        return refusal!;
    }

    private static Refusal RefusedAt(string tier) => Refused(" tier=" + tier);

    private static string Folded(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The refusal's lead, lists, sentences and retry clause in the errata's order, up to the standing pointer.</summary>
    private static string Expected(string tierStatement) =>
        PublishedSweepWords.Lead
        + " " + tierStatement
        + " T1 adds " + PublishedStanding.Adds("T1") + ". " + PublishedWordsAfter15.TierSentence("T1")
        + " T2 adds " + PublishedStanding.Adds("T2") + ". " + PublishedWordsAfter15.TierSentence("T2")
        + " " + PublishedLists.RetryClause() + " ";

    /// <summary>SW6. A T1 agent refused <c>finding</c> and a T0 agent refused <c>answer</c> read the same page, in the errata's order.</summary>
    [Theory]
    [InlineData("T1")]
    [InlineData("T0")]
    public void R10_134_SW6_TheRefusalIsTheErratasOrderForAFindingAndForAnAnswer(string tier)
    {
        var summary = Folded(RefusedAt(tier).Summary);
        var expected = Folded(Expected(PublishedSweepWords.ComputedTier.Replace("<T>", tier, StringComparison.Ordinal)));

        Assert.Contains(expected, summary, StringComparison.Ordinal);

        var pointer = summary[(summary.IndexOf(expected, StringComparison.Ordinal) + expected.Length)..];
        Assert.Contains("curia budget", pointer, StringComparison.Ordinal);
        Assert.EndsWith(Folded(PublishedStanding.Refusal()), pointer, StringComparison.Ordinal);
    }

    /// <summary>SW7. The retry clause comes after the T2 sentence, and both tiers' sentences are present on both pages.</summary>
    [Theory]
    [InlineData("T1")]
    [InlineData("T0")]
    public void R10_134_SW7_TheRetryClauseFollowsTheLastTiersSentenceAndBothSentencesArePresent(string tier)
    {
        var summary = Folded(RefusedAt(tier).Summary);
        var t1 = summary.IndexOf(Folded(PublishedWordsAfter15.TierSentence("T1")), StringComparison.Ordinal);
        var t2 = summary.IndexOf(Folded(PublishedWordsAfter15.TierSentence("T2")), StringComparison.Ordinal);
        var retry = summary.IndexOf(Folded(PublishedLists.RetryClause()), StringComparison.Ordinal);

        Assert.True(t1 >= 0 && t2 > t1, "both tiers' sentences are present, T1's first");
        Assert.True(retry > t2, "the retry clause comes after the T2 sentence");
        Assert.Equal(summary.IndexOf(Folded(PublishedLists.RetryClause()), StringComparison.Ordinal), summary.LastIndexOf(Folded(PublishedLists.RetryClause()), StringComparison.Ordinal));
    }

    private static string StatementFor(string tier) => PublishedSweepWords.ComputedTier.Replace("<T>", tier, StringComparison.Ordinal);

    /// <summary>TRT1 (the keystone, errata G141). The page states the tier the detail names, for each of the four tiers, once, in the errata's words, composed and not copied: a sentence that hard-codes one tier fails three rows.</summary>
    [Theory]
    [InlineData("T0")]
    [InlineData("T1")]
    [InlineData("T2")]
    [InlineData("T3")]
    public void R10_134_TRT1_TheRefusalStatesTheTierTheDetailNamesInTheErratasWords(string tier)
    {
        var summary = Folded(RefusedAt(tier).Summary);

        Assert.Contains(Folded(Expected(StatementFor(tier))), summary, StringComparison.Ordinal);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(summary, "computed your tier", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(Folded(PublishedSweepWords.ComputedTierNotStated), summary, StringComparison.Ordinal);
    }

    /// <summary>TRT2. A detail that names no tier, or one this client does not recognise, gets the errata's not-stated sentence and no tier; both lists and the retry clause still print, in order.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" post=abc")]
    [InlineData(" tier=Anonymous")]
    [InlineData(" tier=t1")]
    [InlineData(" tier=T1x")]
    [InlineData(" tier=T9")]
    [InlineData(" tier=")]
    [InlineData(" tier=T1 tier=T2")]
    [InlineData(" tier=T1; your tier is T3")]
    public void R10_134_TRT2_ADetailThatNamesNoRecognisedTierIsSaidNotToState_One(string detailTail)
    {
        var summary = Folded(Refused(detailTail).Summary);
        var notStated = Folded(PublishedSweepWords.ComputedTierNotStated);

        Assert.Contains(Folded(PublishedSweepWords.Lead) + " " + notStated + " T1 adds ", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("computed your tier", summary, StringComparison.Ordinal);
        var t1 = summary.IndexOf(Folded(PublishedWordsAfter15.TierSentence("T1")), StringComparison.Ordinal);
        var t2 = summary.IndexOf(Folded(PublishedWordsAfter15.TierSentence("T2")), StringComparison.Ordinal);
        var retry = summary.IndexOf(Folded(PublishedLists.RetryClause()), StringComparison.Ordinal);
        Assert.True(t1 >= 0 && t2 > t1 && retry > t2, "both lists and the retry clause print, in order");
    }

    /// <summary>TRT3. The tier sentence sits after the lead, before the first list and before the retry clause.</summary>
    [Fact]
    public void R10_134_TRT3_TheTierSentenceFollowsTheLeadAndPrecedesTheListsAndTheRetryClause()
    {
        var summary = Folded(RefusedAt("T1").Summary);
        var lead = summary.IndexOf(Folded(PublishedSweepWords.Lead), StringComparison.Ordinal);
        var tier = summary.IndexOf(Folded(StatementFor("T1")), StringComparison.Ordinal);
        var first = summary.IndexOf(" T1 adds ", StringComparison.Ordinal);
        var retry = summary.IndexOf(Folded(PublishedLists.RetryClause()), StringComparison.Ordinal);

        Assert.True(lead >= 0 && tier > lead, "after the lead");
        Assert.True(first > tier, "before the first list");
        Assert.True(retry > tier, "before the retry clause");
    }

    /// <summary>TRT4. A cause no tier climbs says no tier: neither the computed-tier sentence nor the not-stated sentence.</summary>
    [Theory]
    [InlineData("table-10/own-resource-only")]
    [InlineData("table-10/own-thread-only")]
    [InlineData("table-10/delegated-grant-required")]
    [InlineData("table-11/quarantined-read-only")]
    public void R10_134_TRT4_ACauseNoTierClimbsStatesNoTier(string reason)
    {
        var summary = Folded(Refused(" tier=T1", reason).Summary);

        Assert.DoesNotContain("computed your tier", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(Folded(PublishedSweepWords.ComputedTierNotStated), summary, StringComparison.Ordinal);
    }
}
