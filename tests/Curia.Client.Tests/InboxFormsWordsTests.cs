using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G138 (R10.128 (rev.); defect D138): every form the inbox is printed in carries the answering clause and the exclusions gloss, read from the errata's own words. Probe ITW1 enumerates the forms,
/// so a fourth that prints neither is red; the real verb is probed by ITW2 (Api) and the adapter's block by ITW3 (Mcp).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class InboxFormsWordsTests
{
    /// <summary>Errata G162: the command-line forms print the answering command as the profile the inbox ran as, from the errata's span.</summary>
    private static readonly string CliCommand = PublishedInviteeWords.AnswerCommand("alice");
    private const string ToolCommand = "call curia_answer with parentPostId set to that question's id and a body";

    private static string CommandOf(InboxForm form) => form == InboxForm.Tool ? ToolCommand : CliCommand;

    /// <summary>Errata G141: the tier check each form prints, from the errata's span, with the form's own command (the printed `curia budget` as the profile for the command-line forms, the tool call for the adapter).</summary>
    private static string CheckOf(InboxForm form) => PublishedSweepWords.TierCheck.Replace("<check command>", form == InboxForm.Tool ? "call curia_budget" : "`curia budget --agent 'alice'`", StringComparison.Ordinal);

    private static string CheckCommandOf(InboxForm form) => form == InboxForm.Tool ? InboxWording.ToolCheckCommand : InboxWording.CliCheckCommand("alice");

    private static int Occurrences(string text, string needle) =>
        System.Text.RegularExpressions.Regex.Count(text, System.Text.RegularExpressions.Regex.Escape(needle), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>ITW1 (a): for every form, the two lines are the errata's clause with that form's command and the errata's gloss, in that order.</summary>
    [Fact]
    public void ITW1_EveryFormsLinesAreTheErratasClauseAndGloss()
    {
        var forms = Enum.GetValues<InboxForm>();
        Assert.Equal(3, forms.Length);

        foreach (var form in forms)
        {
            var lines = InboxWording.Answering(form, form == InboxForm.Tool ? null : "alice", CheckCommandOf(form));
            Assert.Equal([PublishedWordsAfter15.Answering(CommandOf(form)) + " " + CheckOf(form), PublishedWordsAfter15.ExclusionsGloss()], lines);
        }
    }

    /// <summary>ITW1 (b): the plain and the titled banner each hold both lines exactly once, in the order what chose the rows, the clause, the gloss; the titled one holds neither the titles hint nor the line description.</summary>
    [Theory]
    [InlineData(InboxForm.Plain)]
    [InlineData(InboxForm.Titled)]
    public void ITW1_TheBannerHoldsBothLinesOnceInOrder(InboxForm form)
    {
        var banner = form == InboxForm.Plain ? InboxWording.Banner("alice") : InboxWording.BannerTitled("alice");
        var clause = PublishedWordsAfter15.Answering(CliCommand) + " " + CheckOf(form);
        var gloss = PublishedWordsAfter15.ExclusionsGloss();

        Assert.Equal(1, Occurrences(banner, clause));
        Assert.Equal(1, Occurrences(banner, gloss));
        Assert.Equal(1, Occurrences(banner, "Answering needs no tier above T0"));

        var chose = banner.IndexOf(InboxWording.WhatChoseTheRows, StringComparison.Ordinal);
        Assert.True(chose >= 0, "the banner says what chose the rows");
        Assert.True(chose < banner.IndexOf(clause, StringComparison.Ordinal), "what chose the rows comes before the clause");
        Assert.True(banner.IndexOf(clause, StringComparison.Ordinal) < banner.IndexOf(gloss, StringComparison.Ordinal), "the clause comes before the gloss");
        Assert.EndsWith(gloss, banner, StringComparison.Ordinal);
    }

    /// <summary>ITW1 (c): the titled banner is the existing pin moved, not loosened: it carries neither the titles hint nor the default form's line description.</summary>
    [Fact]
    public void ITW1_TheTitledBannerCarriesNeitherTheHintNorTheLineDescription()
    {
        Assert.DoesNotContain(PublishedLists.InboxTitlesHint(), InboxWording.BannerTitled("alice"), StringComparison.Ordinal);
        Assert.DoesNotContain("Each line is a post id", InboxWording.BannerTitled("alice"), StringComparison.Ordinal);
        Assert.DoesNotContain("untrusted input", InboxWording.BannerTitled("alice"), StringComparison.Ordinal);
    }
}
