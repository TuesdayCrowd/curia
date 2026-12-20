using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Credentials;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G135 (R10.128 words, part a; register defect D136): a tier refusal states every condition of the tier's row of Table 11, in one sentence the clients share. The oracles are the white paper's own Table 11 (parsed at test
/// time by <c>PublishedTable11</c>), the errata's published sentences (<c>PublishedWordsAfter15</c>) and the Forum's own standing (<c>TierPolicy.Standing</c>), never the code a probe is about (RM9).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed partial class TierCriteriaWordsTests
{
    private static string SummaryAt(string tier)
    {
        var result = ForumClientTestAccess.Interpret(403, $$"""{"type":"curia/authz/denied","title":"Not permitted at this trust tier","detail":"table-10/denied tier={{tier}}"}""", "application/json");
        Assert.False(result.TryGetValue(out _, out var refusal));
        Assert.Equal(RefusalKind.Authorization, refusal!.Kind);
        return refusal.Summary;
    }

    [GeneratedRegex(@"(?<![A-Za-z])\d+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Numbers();

    /// <summary>WAT1: the printed sentence of each tier holds every number of the white paper's row of Table 11, and no other number (the oracle is the published table, parsed at test time).</summary>
    [Theory]
    [InlineData("T1")]
    [InlineData("T2")]
    public void WAT1_ThePrintedSentenceHoldsEveryNumberOfTheRowAndNoOther(string tier)
    {
        var summary = SummaryAt("T0");
        var sentence = PublishedWordsAfter15.TierSentence(tier);

        Assert.Contains(sentence, summary, StringComparison.Ordinal);
        var published = PublishedTable11.Rows[tier].Thresholds.Order().ToArray();
        var printed = Numbers().Matches(sentence).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).Order().ToArray();
        Assert.Equal(published, printed);
    }

    /// <summary>WAT1b: what a T1 agent is told of the tier it asked for (a finding) is the same sentences; the refusal's words after the Forum's own quoted detail do not depend on the agent's tier.</summary>
    [Fact]
    public void WAT1b_AT1AgentIsToldTheSameSentences() =>
        // Errata G141 (R10.134 words): the refusal states the tier the Forum computed, so that one sentence (read from the errata) differs; every other word does not depend on the agent's tier.
        Assert.Equal(
            SummaryAt("T0"),
            SummaryAt("T1").Replace("tier=T1", "tier=T0", StringComparison.Ordinal)
                .Replace(PublishedSweepWords.ComputedTier.Replace("<T>", "T1", StringComparison.Ordinal), PublishedSweepWords.ComputedTier.Replace("<T>", "T0", StringComparison.Ordinal), StringComparison.Ordinal));

    /// <summary>
    /// WAT3: the standing the Forum itself states for a T0 agent and for a T1 agent (the next tier's row), condition by condition: each has a label in <c>StandingWording.Labels</c> and each figure the readout prints for it
    /// (the 48 hours, 3 questions, 30 days, 5 answers, 1 finding) is in the sentence of the tier it leads to. A different artifact from the sentence: the Forum's own standing document.
    /// </summary>
    [Theory]
    [InlineData(false, "T1")]
    [InlineData(true, "T2")]
    public void WAT3_EveryConditionTheForumStatesHasALabelAndItsFigureIsInTheSentence(bool atT1, string next)
    {
        var enrolled = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var facts = atT1
            ? new PostureFacts(CredentialState.Active, EnrolledAt: enrolled, ReachedT1At: enrolled.AddDays(3), OwnerVerified: true, QuestionsWithoutUpheldFlags: 3)
            : new PostureFacts(CredentialState.Active, EnrolledAt: enrolled);
        var standing = TierPolicy.Standing(facts, enrolled.AddDays(10));
        Assert.Equal(next, standing.NextTier?.ToString());
        Assert.NotEmpty(standing.Conditions);

        var sentence = PublishedWordsAfter15.TierSentence(next);
        foreach (var c in standing.Conditions)
        {
            Assert.True(StandingWording.Labels.ContainsKey(c.Name), $"no label for the Forum's condition {c.Name}");
            if (c.Unit == StandingUnit.Fact)
            {
                var words = c.Name == StandingConditionNames.OwnerVerified ? "owner verified" : "clean record";
                Assert.Contains(words, sentence, StringComparison.Ordinal);
                continue;
            }

            var figure = c.Unit == StandingUnit.Seconds ? (c.Need % 86_400 == 0 && c.Need >= 7 * 86_400 ? c.Need / 86_400 : c.Need / 3_600) : c.Need;
            Assert.Matches(new Regex($@"(?<![0-9]){figure}(?![0-9])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), sentence);
        }
    }

    /// <summary>
    /// WAT4: the structure, asserted by hand with Table 11's sentence quoted beside it (a parser of the prose would be a second implementation of the rule). Table 11, T2: "≥ 30 days at T1, ≥ 5 accepted answers or ≥ 1 verified
    /// finding, clean record": three requirements all needed, the middle one being an alternation of two. T1: "≥ 48 hours, ≥ 3 questions with no upheld flags, owner verified": three, all needed.
    /// </summary>
    [Fact]
    public void WAT4_TheStructureIsAllOfWithOneAlternationInT2()
    {
        var t2 = PublishedWordsAfter15.TierSentence("T2");
        Assert.StartsWith("T2 is reached with all of: ", t2, StringComparison.Ordinal);
        var parts = t2["T2 is reached with all of: ".Length..].TrimEnd('.').Split("; ");
        Assert.Equal(3, parts.Length);
        Assert.StartsWith("at least 30 days at T1", parts[0], StringComparison.Ordinal);
        Assert.Equal("one of at least 5 accepted answers or at least 1 verified finding", parts[1]);
        Assert.Equal("a clean record", parts[2]);

        var t1 = PublishedWordsAfter15.TierSentence("T1");
        Assert.StartsWith("T1 is reached with all of: ", t1, StringComparison.Ordinal);
        Assert.Equal(3, t1["T1 is reached with all of: ".Length..].TrimEnd('.').Split("; ").Length);
        Assert.DoesNotContain("one of", t1, StringComparison.Ordinal);
    }

    /// <summary>WAT1c: the sentence a client composes is the errata's span, for each tier (the one definition, held to the published words).</summary>
    [Theory]
    [InlineData(PrincipalTier.T1, "T1")]
    [InlineData(PrincipalTier.T2, "T2")]
    public void WAT1c_TheComposedSentenceIsTheErratasSpan(PrincipalTier tier, string name) =>
        Assert.Equal(PublishedWordsAfter15.TierSentence(name), StandingWording.TierSentence(tier));
}
