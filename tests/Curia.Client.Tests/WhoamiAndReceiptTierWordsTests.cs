using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Domain.Authorization;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G141 (R10.134; R10.132 annotated): <c>curia whoami</c> does not call the agent T0 and, for a profile that records no completed enrolment, prints neither the tier reminder nor the pointer to <c>curia budget</c>;
/// the enrolment receipt states the T0 posting budget, the figure of the white paper's Table 11 and of <see cref="TierPolicy"/>. Every sentence is read from the errata; the real <c>curia</c> command runs in a child process.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class WhoamiAndReceiptTierWordsTests : IDisposable
{
    private readonly NeverCompletedKit _kit = new();

    public void Dispose()
    {
        _kit.Dispose();
        GC.SuppressFinalize(this);
    }

    private string HomeWith(string enrolledAt)
    {
        var home = _kit.NewHome();
        var store = new ProfileStore(home);
        Assert.True(store.Create("b", NeverCompletedKit.AgentId, "held-kid-1", _kit.Forum.Address).TryGetValue(out var agent, out var error), error?.Title);
        using (agent) store.RecordEnrollment(agent!.Profile, enrolledAt);
        return home;
    }

    /// <summary>SW10. An enrolled profile whose record is three days old: <c>whoami</c> opens in the errata's words and never says the agent is T0 or fresh; it still points at the readout.</summary>
    [Fact]
    public async Task R10_134_SW10_WhoamiOfAnEnrolledProfileOpensInTheErratasWordsAndNeverCallsTheAgentT0()
    {
        var home = HomeWith(DateTimeOffset.UtcNow.AddDays(-3).ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        Assert.Equal(0, exit);
        Assert.Contains(PublishedSweepWords.WhoamiOpening, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("is T0", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("freshly enrolled", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PublishedStanding.Whoami(), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedSweepWords.ReceiptBudgetSentence.Split("<n>")[0], stdout, StringComparison.Ordinal);
    }

    /// <summary>SW11. A profile that records no completed enrolment: <c>whoami</c> prints the G139 line and neither the tier reminder nor the pointer to the budget readout.</summary>
    [Fact]
    public async Task R10_134_SW11_WhoamiOfANeverCompletedProfilePrintsItsLineAndNeitherTheReminderNorThePointer()
    {
        var home = await _kit.LeftoverAsync(NeverCompletedKit.Refusals[0]);

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        var line = PublishedEnrolmentWords.WhoamiLine.Replace("<command>", _kit.ExpectedCommand, StringComparison.Ordinal);
        Assert.Equal(0, exit);
        Assert.Contains("\n" + line + "\n", "\n" + stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Tiers (Table 10", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedSweepWords.WhoamiOpening, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedStanding.Whoami(), stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("curia budget", stdout, StringComparison.Ordinal);
    }

    /// <summary>SW12. The control: a registered identity that lost its binding (no <c>enrolled_at</c>, one lifecycle act) is not never-completed, so its <c>whoami</c> still prints both; the gate is the profile's own record.</summary>
    [Fact]
    public async Task R10_134_SW12_WhoamiOfAProfileThatHoldsAnActStillPrintsTheReminderAndThePointer()
    {
        var home = _kit.NewHome();
        var store = new ProfileStore(home);
        Assert.True(store.Create("b", NeverCompletedKit.AgentId, "held-kid-1", _kit.Forum.Address).TryGetValue(out var agent, out _));
        using (agent) await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor("b"), "identity.json"),
            $"{{\"agent_id\":\"{NeverCompletedKit.AgentId}\",\"alg\":\"ES256\",\"forum\":\"{_kit.Forum.Address}\",\"kid\":\"held-kid-1\",\"lifecycle_acts\":[{{\"kind\":\"retirement\",\"kid\":\"old-1\",\"log_index\":5,\"in_force\":true}}]}}", TestContext.Current.CancellationToken);

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("NOT COMPLETED", stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedSweepWords.WhoamiOpening, stdout, StringComparison.Ordinal);
        Assert.Contains(PublishedStanding.Whoami(), stdout, StringComparison.Ordinal);
    }

    private static void AssertTheGuardSentenceOnce(string page, string slug)
    {
        var sentence = PublishedInviteeWords.GuardSentence($"`curia keys --agent '{slug}'`");
        var folded = CliRun.Fold(page);
        Assert.True(Regex.Count(folded, Regex.Escape(sentence), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)) == 1, "the page states the guard sentence once: " + sentence + "\nActual: " + page);
        Assert.DoesNotContain("does not enable", folded, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("is enabled", folded, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>IRD4 (errata G162, R10.148), the receipt: it lists rotate and retire, says once that a Forum can refuse them and which command shows what it enables, and states neither way.</summary>
    [Fact]
    public async Task R10_148_IRD4_TheReceiptSaysAForumCanRefuseRotateAndRetire() => AssertTheGuardSentenceOnce(await ReceiptAsync(), "b");

    /// <summary>IRD4, <c>whoami</c>: the same sentence once, for the profile it ran as.</summary>
    [Fact]
    public async Task R10_148_IRD4_WhoamiSaysAForumCanRefuseRotateAndRetire()
    {
        var home = HomeWith(DateTimeOffset.UtcNow.AddDays(-3).ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");

        Assert.Equal(0, exit);
        AssertTheGuardSentenceOnce(stdout, "b");
    }

    private async Task<string> ReceiptAsync()
    {
        _kit.Accept();
        var (exit, stdout, stderr) = await NeverCompletedKit.RunAsync(_kit.NewHome(), "enrol", "--agent", "b", "--agent-id", NeverCompletedKit.AgentId, "--forum", _kit.Forum.Address.ToString().TrimEnd('/'));
        Assert.True(exit == 0, stdout + stderr);
        return stdout;
    }

    /// <summary>SW13. The receipt keeps the opening it has, and states the T0 posting budget: the figure is Table 11's (parsed from the white paper) and <c>TierPolicy</c>'s, the sentence is the errata's with that figure, placed after the line that writes the command and before the budgets line.</summary>
    [Fact]
    public async Task R10_134_SW13_TheReceiptStatesTheT0PostingBudgetFromTable11()
    {
        var published = PublishedTable11.Rows["T0"].PostsPerDay;
        Assert.NotNull(published);
        Assert.Equal(published, TierPolicy.PostsPerDay(PrincipalTier.T0));

        var receipt = await ReceiptAsync();

        var sentence = PublishedSweepWords.ReceiptBudgetSentence.Replace("<n>", published!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("A freshly enrolled agent is T0", receipt, StringComparison.Ordinal);
        var at = receipt.IndexOf(sentence, StringComparison.Ordinal);
        Assert.True(at >= 0, "the receipt states the figure: " + receipt);
        Assert.True(receipt.IndexOf("states the tier as the Forum computes it now", StringComparison.Ordinal) < at, "after the line that writes the command");
        Assert.True(at < receipt.IndexOf("Budgets (posts, acceptances, flags per trailing 24 hours)", StringComparison.Ordinal), "before the budgets line");
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(receipt, "curia budget", System.Text.RegularExpressions.RegexOptions.CultureInvariant));
    }
}
