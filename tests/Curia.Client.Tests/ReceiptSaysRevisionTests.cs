using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// RSR1, RSR3 (the banner), RSR4 and RSR5 (errata G119, R10.119, R11.146): the words of the answer receipt's empty question line, the inbox's first line and the closings of <c>curia verify</c> and of a
/// <c>COULD NOT BE CHECKED</c> verification, each read from the errata at test time and never from the code a probe is about.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class ReceiptSaysRevisionTests
{
    private static string Fold(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static PostVerification Verification(Check signature, Check inclusion, Check consistency, Check key, Check lifecycle, long? pastHead = null) =>
        new("post-1", signature, inclusion, consistency, key, lifecycle, "sha256:00", LogIndex: 3, AnchorTreeSize: 6, PastHeadTreeSize: pastHead, PastHeadTimestamp: pastHead is null ? null : "2026-12-07T09:25:43.000000Z");

    private static SignatureVerdict HeldSignature => new(true, "alice-1", "held");

    private static SignatureVerdict FailedSignature => new(false, "alice-1", "did not hold");

    private static TestisResult HeldTestis => new(CheckOutcome.Verified, "held");

    private static TestisResult FailedTestis => new(CheckOutcome.Failed, "did not hold");

    /// <summary>
    /// RSR1. The empty arm of the question line is the errata's span, names "revision" and "the question" and does not begin with "none"; the populated and unstated arms are unchanged and the sibling
    /// <c>ReceiptLine</c> (the dropped scope, R11.47) still begins <c>none was reported</c>. Red on the base: the empty arm begins <c>none was reported</c>.
    /// </summary>
    [Fact]
    public void R10_119_RSR1_TheEmptyQuestionLineSaysNoRevisionOfTheQuestionWasReported()
    {
        var empty = Supersession.QuestionStanding(ImmutableArray<Successor>.Empty).Text;

        Assert.Equal(PublishedReceipt.QuestionNoneReported(), empty);
        Assert.Contains("revision", empty, StringComparison.Ordinal);
        Assert.Contains("the question", empty, StringComparison.Ordinal);
        Assert.False(empty.StartsWith("none", StringComparison.Ordinal), empty);
    }

    /// <summary>RSR1 (controls, green on the base). The unstated arm says <c>NOT STATED</c>; the populated arm says <c>SUPERSEDED by 1 revision(s)</c>; the sibling's empty arm keeps <c>none was reported</c>.</summary>
    [Fact]
    public void R10_119_RSR1_TheOtherArmsAndTheSiblingLineAreUnchanged()
    {
        Assert.StartsWith("NOT STATED", Supersession.QuestionStanding(default).Text, StringComparison.Ordinal);
        Assert.StartsWith("none was reported", Supersession.ReceiptLine(ImmutableArray<Successor>.Empty).Text, StringComparison.Ordinal);
        var one = Supersession.QuestionStanding([new Successor("sha256:" + new string('a', 64), "01TESTREVISION0000000000000")]).Text;
        Assert.StartsWith("SUPERSEDED by 1 revision(s)", one, StringComparison.Ordinal);
    }

    /// <summary>
    /// RSR3 (client half). The default inbox banner's first line carries the titles hint (R10.118's span, unchanged) and the span occurs once; the titled form's banner does not carry it. Red on the base: the hint is
    /// a line of its own after the banner.
    /// </summary>
    [Fact]
    public void R10_119_RSR3_TheBannersFirstLineSaysWhereTheTitlesAre()
    {
        var firstLine = InboxWording.Banner(InboxWording.CliCheckCommand("alice")).Split('\n')[0];

        Assert.Contains(PublishedLists.InboxTitlesHint(), firstLine, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(InboxWording.Banner(InboxWording.CliCheckCommand("alice")), Regex.Escape(PublishedLists.InboxTitlesHint()), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(PublishedLists.InboxTitlesHint(), InboxWording.BannerTitled(InboxWording.CliCheckCommand("alice")), StringComparison.Ordinal);
    }

    /// <summary>
    /// RSR4. Through <c>Program.ReportVerification</c>: each failing shape (local signature, curia-testis, inclusion, key, lifecycle) prints, after a blank line and as the last output, the lead and R10.118's
    /// not-consistency sentence; consistency prints the lead and the consistency sentence; both prints both; the exit is 6 and no closing says retry. Red on the base: the CLI prints no closing.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR4_CuriaVerifyEndsAFailureWithWhatToDoByTheCheckThatFailed()
    {
        var ok = Check.Verified("holds");
        var bad = Check.Failed("did not hold");
        var cases = new (string What, SignatureVerdict Local, TestisResult Testis, PostVerification V, bool NotConsistency, bool Consistency)[]
        {
            ("signature", FailedSignature, HeldTestis, Verification(ok, ok, ok, ok, ok), true, false),
            ("testis", HeldSignature, FailedTestis, Verification(ok, ok, ok, ok, ok), true, false),
            ("inclusion", HeldSignature, HeldTestis, Verification(ok, bad, ok, ok, ok), true, false),
            ("key", HeldSignature, HeldTestis, Verification(ok, ok, ok, bad, ok), true, false),
            ("lifecycle", HeldSignature, HeldTestis, Verification(ok, ok, ok, ok, bad), true, false),
            ("consistency", HeldSignature, HeldTestis, Verification(ok, ok, bad, ok, ok), false, true),
            ("both", HeldSignature, HeldTestis, Verification(ok, bad, bad, ok, ok), true, true),
        };

        var problems = new List<string>();
        foreach (var (what, local, testis, v, notConsistency, consistency) in cases)
        {
            var (exit, stdout, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportVerification(local, testis, v)));
            var expected = PublishedReceipt.FailedLead()
                + (notConsistency ? " " + PublishedLists.FailedNotConsistency() : string.Empty)
                + (consistency ? " " + PublishedLists.FailedConsistency() : string.Empty);
            if (exit != 6) problems.Add($"{what}: exit {exit}, expected 6");
            if (!Fold(stdout).EndsWith(Fold(expected), StringComparison.Ordinal)) problems.Add($"{what}: the output does not end with the closing; ends \"{Fold(stdout)[Math.Max(0, Fold(stdout).Length - 120)..]}\"");
            if (!stdout.Contains("\n\n" + PublishedReceipt.FailedLead()[..20], StringComparison.Ordinal)) problems.Add($"{what}: the closing does not follow a blank line");
            if (Regex.IsMatch(stdout.Replace("Retrying", string.Empty, StringComparison.Ordinal), @"\b(retry|try again)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) problems.Add($"{what}: the output says retry");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// RSR4 (controls, green on the base). A verified, a disputed and a could-not-be-checked verification print no FAILED closing and keep their exits (0, 9, 8).
    /// </summary>
    [Fact]
    public async Task R10_119_RSR4_NoClosingIsPrintedForAVerifiedDisputedOrCouldNotBeCheckedPost()
    {
        var ok = Check.Verified("holds");
        var cannot = Check.CouldNotCheck("no head");
        var disputed = Check.Disputed("declared");
        var cases = new (string What, PostVerification V, int Exit)[]
        {
            ("verified", Verification(ok, ok, ok, ok, ok), 0),
            ("disputed", Verification(ok, ok, ok, ok, disputed), 9),
            ("could not be checked", Verification(ok, cannot, ok, cannot, cannot), 8),
        };

        var problems = new List<string>();
        foreach (var (what, v, expectedExit) in cases)
        {
            var (exit, stdout, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportVerification(HeldSignature, HeldTestis, v)));
            if (exit != expectedExit) problems.Add($"{what}: exit {exit}, expected {expectedExit}");
            if (stdout.Contains(PublishedReceipt.FailedLead(), StringComparison.Ordinal) || Fold(stdout).Contains(Fold(PublishedLists.FailedNotConsistency()), StringComparison.Ordinal)) problems.Add($"{what}: prints a FAILED closing");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// RSR5. The render of a could-not-be-checked verification that is not past the head ends with the errata's next-step sentence; the past-head closing is G118's and does not carry it; a FAILED and a
    /// VERIFIED render do not. Red on the base: no sentence.
    /// </summary>
    [Fact]
    public void R10_119_RSR5_ANotEstablishedClosingSaysWhatToDoNext()
    {
        var ok = Check.Verified("holds");
        var cannot = Check.CouldNotCheck("no head");
        var next = Fold(PublishedReceipt.NotEstablishedNext());

        Assert.EndsWith(next, Fold(Verification(ok, cannot, ok, cannot, cannot).Render()), StringComparison.Ordinal);
        Assert.DoesNotContain(next, Fold(Verification(ok, cannot, ok, cannot, cannot, pastHead: 6).Render()), StringComparison.Ordinal);
        Assert.DoesNotContain(next, Fold(Verification(Check.Failed("bad"), ok, ok, ok, ok).Render()), StringComparison.Ordinal);
        Assert.DoesNotContain(next, Fold(Verification(ok, ok, ok, ok, ok).Render()), StringComparison.Ordinal);
    }
}
