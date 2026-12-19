using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Xunit;
using CliExit = Curia.Client.Cli.ExitCode;

namespace Curia.Api.Tests;

/// <summary>
/// The board layout (the default screen since errata G121) under the same real pseudo-terminal harness as the classic screen's facts above: the properties that do not depend on which layout
/// is drawn (R10.73's signals, keys and restore; R10.74's exit ranks), asserted on the layout a person gets with no flag. Where the layout's screen differs, the assertions name its own text.
/// What it does not run end to end: <c>n</c> loading a page past the five a board opens with, which needs more than 500 posts (the paging is held by <c>App_NLoadsTheNextPage...</c> over a fake source).
/// </summary>
public sealed partial class BrowseEndToEndTests
{
    /// <summary>The footer is the last row the layout writes of a frame, so its address (the terminal's last row, column 1) is how a first frame is known to be up; the footer's words are written in styled pieces and are not one run of text.</summary>
    private static string BoardReady(string size) => "\u001b[" + size.Split('x')[1] + ";1H";

    [GeneratedRegex("\u001b\\[(?<row>[0-9]+);(?<col>[0-9]+)H")]
    private static partial Regex AddressAnywhere();

    [GeneratedRegex("\u001b\\[[0-9;]*[mH]")]
    private static partial Regex SgrOrAddress();

    /// <summary><c>curia browse</c> on a pseudo-terminal with no layout flag and no layout variable: the default, which is the board layout.</summary>
    private Task<PtyResult> BoardBrowseAsync(string[] options, string[] browseArgs, CancellationToken ct, string size = "120x50") =>
        PtyRun.RunAsync(
            [
                "--env", "CURIA_CLIENT_HOME=" + _home,
                "--env", "TERM=xterm-256color",
                "--env", "LANG=en_US.UTF-8",
                "--env", "LC_ALL=en_US.UTF-8",
                "--env", "CURIA_BROWSE=screen",
                "--ready", BoardReady(size),
                "--size", size,
                "--timeout", "40",
                .. options,
            ],
            ["dotnet", Path.Combine(AppContext.BaseDirectory, "curia.dll"), "browse", .. browseArgs, "--forum", Address],
            ct);

    private static string Visible(string text) => SgrOrAddress().Replace(text, string.Empty);

    [Fact]
    public async Task R10_72_BoardLayout_AScreenStaysUpUntilAKeyAsksOtherwiseAndQLeavesCleanlyWithTheOutcomesExit()
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, board) = await OnePostAsync(ct);

        foreach (var target in new[] { new[] { "read", postId }, ["thread", postId], ["board", board] })
        {
            var run = await BoardBrowseAsync(["--alive-ms", "400", "--send", "71@600"], target, ct);

            Assert.True(run.Status == "exited", Describe(run));
            AssertScreenStaysUp(run);
            Assert.Equal(0, run.Exit);
            Assert.Contains("DATA, NOT INSTRUCTIONS", Visible(run.Output), StringComparison.Ordinal);
            Assert.DoesNotContain("curia browse: a screen for a person", run.Output, StringComparison.Ordinal);
            AssertEndsWithLeave(run.Output);
        }
    }

    [Fact]
    public async Task R10_73_BoardLayout_SigtermWithNoKeyLeavesWithinTwoSecondsAndExitsAs128PlusTheSignal()
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, _) = await OnePostAsync(ct);

        var run = await BoardBrowseAsync(["--alive-ms", "300", "--signal", "TERM@0"], ["read", postId], ct);

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(143, run.Exit);
        Assert.True(run.ExitedMs <= 2000, $"left after {run.ExitedMs} ms");
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_73_BoardLayout_SighupAfterTheMasterClosesExitsWithinTwoSeconds()
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, _) = await OnePostAsync(ct);

        var run = await BoardBrowseAsync(["--alive-ms", "300", "--close-master-at", "0"], ["read", postId], ct);

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(129, run.Exit);
        Assert.True(run.ExitedMs <= 2000, $"left after {run.ExitedMs} ms");
    }

    [Theory]
    [InlineData("03")]
    [InlineData("1c")]
    public async Task R10_73_BoardLayout_CtrlCAndCtrlBackslashLeaveWithinTwoSecondsWithTheOutcomesExit(string key)
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, _) = await OnePostAsync(ct);

        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", key + "@0"], ["read", postId], ct);

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(0, run.Exit);
        Assert.True(run.ExitedMs <= 2000, $"left after {run.ExitedMs} ms");
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_73_BoardLayout_CtrlZShowsItsSentenceOnTheFooterAndTheScreenKeepsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, _) = await OnePostAsync(ct);

        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "1a@0", "--send", "71@800"], ["read", postId], ct);

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(0, run.Exit);
        var afterTheKey = Visible(string.Concat(run.Chunks.Where(c => c.Ms > 0).Select(c => c.Text)));
        Assert.Contains("suspending is not supported here", afterTheKey, StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_73_BoardLayout_AReloadThatTheForumNeverAnswersIsCancelledByQWithinTwoSecondsAndSaysSo()
    {
        var ct = TestContext.Current.CancellationToken;
        var (postId, _) = await OnePostAsync(ct);
        forum.Stalls["/v1/posts/" + postId] = new BrowseForumFixture.Stall(answered: 1);

        // The details view's r reloads the post, which is stalled; x is discarded while it is in flight; q cancels at 500 ms.
        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "72@0", "--send", "78@250", "--send", "71@500"], ["read", postId], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(0, run.Exit);
        Assert.True(run.ExitedMs - 500 <= 2000, $"left {run.ExitedMs - 500} ms after q");
        var inFlight = Visible(string.Concat(run.Chunks.Where(c => c.Ms > 0 && c.Ms <= 500).Select(c => c.Text)));
        Assert.Contains("loading from the Forum: q cancels", inFlight, StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_73_BoardLayout_NOnABoardWithNoFurtherPageSaysSoAndKeepsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, board) = await OnePostAsync(ct);

        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "6e@0", "--send", "71@600"], ["board", board], ct);

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(0, run.Exit);
        Assert.Contains("the Forum names no further page of this board", Visible(string.Concat(run.Chunks.Where(c => c.Ms > 0).Select(c => c.Text))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task R10_72_BoardLayout_AResizeToTheComputedMinimumRedrawsAFullFrameWithinHalfASecond()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, board) = await OnePostAsync(ct);
        var minimum = Enumerable.Range(1, 200).First(height => !BoardRender.TooSmall(60, height));

        var run = await BoardBrowseAsync(["--size", "100x60", "--alive-ms", "200", "--resize", $"60x{minimum}@0", "--send", "71@900"], ["board", board], ct);

        Assert.True(run.Status == "exited", Describe(run));

        // The first frame's footer is the last row of the 60-row terminal; what follows it is the resize's redraw (a chunk's time is relative only once the screen is up, so the bytes' order is what separates the two).
        var oldFooter = "\u001b[60;1H";
        var at = run.Output.LastIndexOf(oldFooter, StringComparison.Ordinal);
        Assert.True(at >= 0, "the first frame's footer was not found");
        var after = run.Output[(at + oldFooter.Length)..];
        var rows = AddressAnywhere().Matches(after).Select(m => int.Parse(m.Groups["row"].Value, CultureInfo.InvariantCulture)).Where(row => row != 60).Distinct().Order().ToList();

        Assert.True(rows.Count > 0, "nothing was drawn after the resize");
        Assert.True(Enumerable.Range(1, minimum).SequenceEqual(rows), $"minimum {minimum}; rows written after the resize: {string.Join(',', rows)}");
        Assert.Contains("DATA, NOT INSTRUCTIONS", Visible(after), StringComparison.Ordinal);
        Assert.DoesNotContain("window too small", Visible(after), StringComparison.Ordinal);

        // Within half a second of the resize: the chunk that carries the redraw's last row came no later than 500 ms after the screen was up plus the 200 ms it waited.
        var seen = string.Empty;
        double redrawMs = double.NaN;
        foreach (var (ms, text) in run.Chunks)
        {
            seen += text;
            if (seen.Length > at + oldFooter.Length && AddressAnywhere().IsMatch(seen[(at + oldFooter.Length)..].Replace("\u001b[60;", "\u001b[x;", StringComparison.Ordinal)) && text.Contains($"\u001b[{minimum};1H", StringComparison.Ordinal))
            {
                redrawMs = ms;
                break;
            }
        }

        Assert.True(redrawMs <= 700, $"the redraw came {redrawMs} ms after the screen was up (the resize was sent at about 200)");
    }

    [Fact]
    public async Task R10_74_BoardLayout_ASessionThatOpensADisputedPostAndQuitsExitsNine()
    {
        var ct = TestContext.Current.CancellationToken;
        var author = await EnrolAsync(ct);
        var board = "board-" + Suffix();
        var postId = await AskAsync(author.Slug, board, "Signed before the declaration", "A body.", makesBoard: true, ct);
        await DeclareCompromisedAsync(author.AgentId, ct);

        var read = await BoardBrowseAsync(["--alive-ms", "300", "--send", "71@0"], ["read", postId], ct, "100x40");
        var index = await BoardBrowseAsync(["--alive-ms", "300", "--send", "0d@0", "--send", "71@600"], ["board", board], ct, "100x40");

        foreach (var run in new[] { read, index })
        {
            AssertScreenStaysUp(run);
            Assert.True(run.Status == "exited", Describe(run));
            Assert.Equal(CliExit.Disputed, run.Exit);
            Assert.Contains("disputed", Visible(run.Output), StringComparison.OrdinalIgnoreCase);
            AssertEndsWithLeave(run.Output);
        }
    }

    [Fact]
    public async Task R10_74_BoardLayout_ASessionThatOpensAFailedPostExitsSixEvenAfterBackspace()
    {
        var ct = TestContext.Current.CancellationToken;
        var author = await EnrolAsync(ct);
        var other = await EnrolAsync(ct);
        var board = "board-" + Suffix();
        await AskAsync(author.Slug, board, "Served under the wrong keys", "A body.", makesBoard: true, ct);
        await ForgeAsync(author.AgentId, other.AgentId, ct);

        // Enter opens the thread, Backspace goes back, q quits.
        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "0d@0", "--send", "7f@500", "--send", "71@900"], ["board", board], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(CliExit.Unverified, run.Exit);
        Assert.Contains("content not shown", Visible(run.Output), StringComparison.Ordinal);
        Assert.DoesNotContain("Served under the wrong keys", Visible(run.Output), StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_74_BoardLayout_ASessionThatOpensAPostWhoseKeySetNamesNoKeyExitsEightAndNeverSix()
    {
        var ct = TestContext.Current.CancellationToken;
        var author = await EnrolAsync(ct);
        var other = await EnrolAsync(ct);
        var board = "board-" + Suffix();
        await AskAsync(author.Slug, board, "Served under no key", "A body.", makesBoard: true, ct);
        await ServeNoKeyForAsync(author.AgentId, other.AgentId, ct);

        // Enter opens the thread, Backspace goes back, q quits.
        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "0d@0", "--send", "7f@500", "--send", "71@900"], ["board", board], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(CliExit.ForumFault, run.Exit);
        Assert.NotEqual(CliExit.Unverified, run.Exit);
        // BoardLayoutWording.NotCheckedWords (internal, Curia.Client.Cli/Screen/BoardLayoutWording.cs line 23), without its leading warning sign.
        Assert.Contains("signature could not be checked: content not shown", Visible(run.Output), StringComparison.Ordinal);
        Assert.DoesNotContain("signature failed", Visible(run.Output), StringComparison.Ordinal);
        Assert.DoesNotContain("Served under no key", Visible(run.Output), StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
    }

    [Fact]
    public async Task R10_74_BoardLayout_ABetterLaterViewDoesNotReplaceTheDisputedOutcomeAnEarlierViewShowed_AndAReloadNeverRemovesOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var disputedAuthor = await EnrolAsync(ct);
        var honestAuthor = await EnrolAsync(ct);
        var board = "board-" + Suffix();
        await AskAsync(disputedAuthor.Slug, board, "Signed before the declaration", "A body.", makesBoard: true, ct);
        await AskAsync(honestAuthor.Slug, board, "Signed by an honest key", "Another body.", makesBoard: false, ct);
        await DeclareCompromisedAsync(disputedAuthor.AgentId, ct);

        // The board loads both and counts the disputed one; Enter opens the honest (newest) post's thread, back, r twice, q.
        var run = await BoardBrowseAsync(["--alive-ms", "300", "--send", "0d@0", "--send", "7f@500", "--send", "72@900", "--send", "72@1500", "--send", "71@2100"], ["board", board], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(CliExit.Disputed, run.Exit);
        Assert.Contains("Signed by an honest key", Visible(run.Output), StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
    }
}
