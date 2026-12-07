using System.Diagnostics;
using Xunit;
using CliExit = Curia.Client.Cli.ExitCode;

namespace Curia.Api.Tests;

/// <summary>
/// <c>curia board</c> and <c>curia browse board</c> over a real Forum on a real socket, one page at a time (errata G92, R10.103, R11.123): the count line and the line that says where the next page is, read from the
/// shipped command's own output; the printed continuation run as printed; the local refusals; the non-terminal browse equal to the verb; and the screen's <c>n</c> verifying the next page (a tampered post on
/// page 2 fails its passage and the exit is 6 whatever the person did after). The oracle is the ledger of the posts the test signed and the words of the errata's spans, typed here and not read from the client.
/// </summary>
public sealed partial class BrowseEndToEndTests
{
    /// <summary>A board of <paramref name="count"/> questions asked with the shipped command, each by its own freshly enrolled agent (a T0's posting budget is a few a day), oldest first; the agents, so a test can forge one.</summary>
    private async Task<(string Board, string[] Ids, (string Slug, string AgentId, string Kid)[] Authors)> PagedBoardAsync(int count, CancellationToken ct)
    {
        var board = "page-" + Suffix();
        var ids = new List<string>();
        var authors = new List<(string Slug, string AgentId, string Kid)>();
        for (var i = 0; i < count; i++)
        {
            var author = await EnrolAsync(ct);
            authors.Add(author);
            ids.Add(await AskAsync(author.Slug, board, $"Question {i} {Suffix()}", $"A body {i}.", makesBoard: i == 0, ct));
        }

        return (board, [.. ids], [.. authors]);
    }

    private static readonly SemaphoreSlim LargeBoardGate = new(1, 1);
    private static (string Board, string[] Ids, (string Slug, string AgentId, string Kid)[] Authors)? _largeBoard;

    /// <summary>One board of 27 questions for the facts that only read it, made once for the class (27 enrolments and questions through the shipped command are slow).</summary>
    private async Task<(string Board, string[] Ids, (string Slug, string AgentId, string Kid)[] Authors)> LargeBoardAsync(CancellationToken ct)
    {
        await LargeBoardGate.WaitAsync(ct);
        try
        {
            return _largeBoard ??= await PagedBoardAsync(27, ct);
        }
        finally
        {
            LargeBoardGate.Release();
        }
    }

    /// <summary>The arguments of the command a page printed on its <c>more</c> line, split by a shell as a person pasting it would have them split.</summary>
    private static void Has(string text, string needle) =>
        Assert.True(text.Contains(needle, StringComparison.Ordinal), $"missing '{needle}' in the last 900 characters: {text[Math.Max(0, text.Length - 900)..]}");

    private static async Task<string[]> PrintedContinuationAsync(string stdout, CancellationToken ct)
    {
        var line = stdout.Split('\n').Single(l => l.StartsWith("more      curia ", StringComparison.Ordinal));
        var command = line["more      curia ".Length..];
        using var process = Process.Start(new ProcessStartInfo("sh", ["-c", "printf '%s\\0' " + command]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task R10_103_CuriaBoardPrintsTheCountLineAndTheNextCommandAndThePrintedCommandRunsToTheLastPage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (board, ids, _) = await PagedBoardAsync(5, ct);

        var first = await CuriaAsync(ct, null, "board", board, "--limit", "2", "--forum", Address);
        Assert.Equal(0, first.Exit);
        Has(first.Stdout, "posts     2 posts the Forum serves on this board, oldest first, as of this read. More follow; this page is not the whole board.\n");
        Has(first.Stdout, $"more      curia board '{board}' --cursor '");
        Has(first.Stdout, ids[0]);
        Has(first.Stdout, ids[1]);
        Assert.DoesNotContain(ids[2], first.Stdout, StringComparison.Ordinal);

        var second = await CuriaAsync(ct, null, [.. await PrintedContinuationAsync(first.Stdout, ct), "--limit", "2", "--forum", Address]);
        Assert.Equal(0, second.Exit);
        Has(second.Stdout, "posts     the next 2 posts the Forum serves on this board, oldest first, as of this read. More follow; this page is not the whole board.\n");
        Has(second.Stdout, ids[2]);
        Has(second.Stdout, ids[3]);

        var last = await CuriaAsync(ct, null, [.. await PrintedContinuationAsync(second.Stdout, ct), "--limit", "2", "--forum", Address]);
        Assert.Equal(0, last.Exit);
        Has(last.Stdout, "posts     the next 1 post the Forum serves on this board, oldest first, as of this read. That is the last page.\n");
        Has(last.Stdout, ids[4]);
        Assert.DoesNotContain("more      ", last.Stdout, StringComparison.Ordinal);

        var whole = await CuriaAsync(ct, null, "board", board, "--forum", Address);
        Has(whole.Stdout, "posts     5 posts the Forum serves on this board, oldest first, as of this read. That is all of them.\n");
        Assert.DoesNotContain("more      ", whole.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_123_ALimitOutsideOneToOneHundredAndABlankCursorAreRefusedByTheCommandBeforeAnythingIsSent()
    {
        var ct = TestContext.Current.CancellationToken;

        foreach (var limit in new[] { "0", "101", "-1", "x" })
        {
            var run = await CuriaAsync(ct, null, "board", "anywhere", "--limit", limit, "--forum", Address);
            Assert.Equal(CliExit.Usage, run.Exit);
            Assert.Contains("--limit is a whole number from 1 to 100. Nothing was sent.", run.Stderr, StringComparison.Ordinal);
            Assert.Equal(string.Empty, run.Stdout);
        }

        var blank = await CuriaAsync(ct, null, "board", "anywhere", "--cursor", "  ", "--forum", Address);
        Assert.Equal(CliExit.Usage, blank.Exit);
        Assert.Contains("--cursor is empty or blank", blank.Stderr, StringComparison.Ordinal);

        var unknown = await CuriaAsync(ct, null, "board", "anywhere", "--all", "--forum", Address);
        Assert.Equal(CliExit.Usage, unknown.Exit);
        Assert.Contains("unknown flag", unknown.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R10_103_ABoardWithNoPostsAndACursorPastTheEndSayTheirOwnWordsAndExitZero()
    {
        var ct = TestContext.Current.CancellationToken;
        var (board, _, _) = await PagedBoardAsync(2, ct);

        var empty = await CuriaAsync(ct, null, "board", "nothing-" + Suffix(), "--forum", Address);
        Assert.Equal(0, empty.Exit);
        Assert.StartsWith("no posts on board ", empty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("posts     ", empty.Stdout, StringComparison.Ordinal);

        var firstPage = await CuriaAsync(ct, null, "board", board, "--limit", "1", "--forum", Address);
        var lastPage = await CuriaAsync(ct, null, [.. await PrintedContinuationAsync(firstPage.Stdout, ct), "--limit", "1", "--forum", Address]);
        Has(lastPage.Stdout, "That is the last page.");
    }

    [Fact]
    public async Task R10_103_BrowseBoardWithoutATerminalPrintsTheVerbsBytesOnAPageThatHasMore()
    {
        var ct = TestContext.Current.CancellationToken;
        var (board, ids, _) = await LargeBoardAsync(ct);

        var verb = await CuriaAsync(ct, null, "board", board, "--titles", "--forum", Address);
        var browse = await CuriaAsync(ct, null, "browse", "board", board, "--forum", Address);

        Assert.Equal(0, verb.Exit);
        Has(verb.Stdout, "posts     25 posts the Forum serves on this board, oldest first, as of this read. More follow; this page is not the whole board.\n");
        Has(verb.Stdout, $"more      curia board '{board}' --cursor '");
        Assert.DoesNotContain(ids[25], verb.Stdout, StringComparison.Ordinal);
        Assert.Equal(verb.Stdout, browse.Stdout);
        Assert.Equal(verb.Exit, browse.Exit);
        Assert.Equal(Reason + verb.Stderr, browse.Stderr);
    }

    [Fact]
    public async Task R10_103_TheScreensNLoadsAndVerifiesTheNextPageAndATamperedPostOnItFailsItsPassageWhateverThePersonDidAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        var (board, ids, authors) = await PagedBoardAsync(27, ct);
        await ForgeAsync(authors[^1].AgentId, authors[0].AgentId, ct);

        // n loads page 2 (the 26th and 27th posts, the last signed by the author the Forum now answers for with another's keys), Backspace and q follow.
        var run = await BrowseAsync(["--alive-ms", "300", "--send", "6e@800", "--send", "6e@1600", "--send", "71@2600"], ["board", board], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(CliExit.Unverified, run.Exit);
        Assert.Contains("27 posts shown, oldest first. That is the last page.", Plain(run.Output), StringComparison.Ordinal);
        AssertEndsWithLeave(run.Output);
        Assert.Equal(27, ids.Length);
    }

    [Fact]
    public async Task R10_103_TheScreensNOnAnHonestBoardEndsInZeroAndSaysWhatItShowed()
    {
        var ct = TestContext.Current.CancellationToken;
        var (board, _, _) = await LargeBoardAsync(ct);

        var run = await BrowseAsync(["--alive-ms", "300", "--send", "6e@800", "--send", "71@2000"], ["board", board], ct, "100x40");

        AssertScreenStaysUp(run);
        Assert.True(run.Status == "exited", Describe(run));
        Assert.Equal(0, run.Exit);
        Assert.Contains("27 posts shown, oldest first. That is the last page.", Plain(run.Output), StringComparison.Ordinal);
    }
}
