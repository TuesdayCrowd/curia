using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G135 (R10.128 words; register item 459 (a)): the inbox banner names the verb that answers and says answering needs T1, with the one tier sentence inside it, and glosses "open before exclusions". Probes
/// WAT12 (the banner holds the errata's clause and gloss, from the published template) and WAT13 (what a T0 agent reads names the T1 requirement from the same sentence the tier refusal prints).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class InboxAnsweringWordsTests
{
    /// <summary>WAT12: the banner holds the answering clause with the CLI's command and the exclusions gloss, as the errata publishes them.</summary>
    [Fact]
    public void WAT12_TheBannerHoldsTheErratasAnsweringClauseAndGloss()
    {
        Assert.Contains(PublishedWordsAfter15.Answering("run curia answer --parent <post-id> --body \"<your answer>\""), InboxWording.Banner(InboxWording.CliCheckCommand("alice")), StringComparison.Ordinal);
        Assert.Contains(PublishedWordsAfter15.ExclusionsGloss(), InboxWording.Banner(InboxWording.CliCheckCommand("alice")), StringComparison.Ordinal);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(InboxWording.Banner(InboxWording.CliCheckCommand("alice")), "Answering needs T1", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }

    /// <summary>WAT13: a T0 agent's inbox names the T1 requirement in the words of the one tier sentence (the same bytes the tier refusal prints), so answering is not discovered by being refused.</summary>
    [Fact]
    public void WAT13_TheT1RequirementIsTheTierRefusalsSentence()
    {
        var t1 = PublishedWordsAfter15.TierSentence("T1");
        Assert.Contains(t1, InboxWording.Banner(InboxWording.CliCheckCommand("alice")), StringComparison.Ordinal);
        var refusal = ForumClientTestAccess.Interpret(403, """{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier=T0"}""", "application/json");
        Assert.False(refusal.TryGetValue(out _, out var r));
        Assert.Contains(t1, r!.Summary, StringComparison.Ordinal);
    }
}
