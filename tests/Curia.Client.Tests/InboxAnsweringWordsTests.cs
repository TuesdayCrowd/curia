using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G135 (R10.128 words; register item 459 (a)): the inbox banner names the verb that answers and says (errata G165) answering needs no tier above T0, and glosses "open before exclusions". Probes
/// WAT12 (the banner holds the errata's clause and gloss, from the published template) and WAT13 (what a T0 agent reads names no T1 requirement for answering, while the tier refusal still prints the sentence).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class InboxAnsweringWordsTests
{
    /// <summary>WAT12: the banner holds the answering clause with the CLI's command and the exclusions gloss, as the errata publishes them.</summary>
    [Fact]
    public void WAT12_TheBannerHoldsTheErratasAnsweringClauseAndGloss()
    {
        Assert.Contains(PublishedWordsAfter15.Answering(PublishedInviteeWords.AnswerCommand("alice")), InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.Contains(PublishedWordsAfter15.ExclusionsGloss(), InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(InboxWording.Banner("alice"), "Answering needs no tier above T0", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }

    /// <summary>WAT13 (turned by errata G165): a T0 agent's inbox says answering needs no tier above T0 and names no T1 requirement for it; the tier sentence is the tier refusal's still.</summary>
    [Fact]
    public void WAT13_TheInboxNamesNoT1RequirementForAnswering()
    {
        var t1 = PublishedWordsAfter15.TierSentence("T1");
        Assert.Contains("Answering needs no tier above T0", InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.DoesNotContain(t1, InboxWording.Banner("alice"), StringComparison.Ordinal);
        var refusal = ForumClientTestAccess.Interpret(403, """{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier=T0"}""", "application/json");
        Assert.False(refusal.TryGetValue(out _, out var r));
        Assert.Contains(t1, r!.Summary, StringComparison.Ordinal);
    }
}
