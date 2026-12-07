using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R10.103, R11.123, R9.85 (errata G92): the words a board's page is printed in are the errata's (read from its fenced lines, not from the code), the next-page command is composed with the board and the cursor each a shell word and
/// round-trips through <c>sh -c</c> to the same argument vector, the client refuses before a request what cannot be sent (a blank cursor, a limit outside 1 to 100), and the page is read strictly: an array (the form before this entry),
/// a missing member and a <c>next_cursor</c> that is not a non-empty string are refused and name no value.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardPageClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] PublishedLines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var at = text.IndexOf("**Words (read by the probes from this entry).**", StringComparison.Ordinal);
        Assert.True(at >= 0, "errata G92's words span");
        var open = text.IndexOf("```\n", at, StringComparison.Ordinal) + 4;
        var close = text.IndexOf("\n```", open, StringComparison.Ordinal);
        return text[open..close].Split('\n');
    }

    /// <summary>The count line in each of its four states and the empty-after-cursor line are the errata's lines, byte for byte.</summary>
    [Fact]
    public void R10_103_TheCountLinesAreTheErratasLines()
    {
        var published = PublishedLines();
        Assert.Equal(6, published.Length);
        Assert.Equal(published[0], BoardPageWording.Count(3, continued: false, more: false));
        Assert.Equal(published[1], BoardPageWording.Count(25, continued: false, more: true));
        Assert.Equal(published[2], BoardPageWording.Count(25, continued: true, more: true));
        Assert.Equal(published[3], BoardPageWording.Count(12, continued: true, more: false));
        Assert.Equal(published[4], BoardPageWording.EmptyAfterCursor("<board>").Replace("\"<board>\"", "<board>", StringComparison.Ordinal));
        Assert.Equal("more      curia board <board> --cursor <cursor>", published[5]);
        Assert.Equal("more      ", BoardPageWording.MoreLabel);
    }

    /// <summary>A page never prints a count of the board or a position in it, and never says all of them for a page that has a next page.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void R10_103_ThePageStatesNoCountOfTheBoardAndNeverAllOfThemForAPageThatHasMore(bool continued, bool more)
    {
        var line = BoardPageWording.Count(7, continued, more);
        Assert.DoesNotMatch(@"\d+ of \d+", line);
        Assert.Contains("oldest first, as of this read", line, StringComparison.Ordinal);
        Assert.Equal(more, line.Contains(BoardPageWording.MoreFollow, StringComparison.Ordinal));
        if (more) Assert.DoesNotContain(BoardPageWording.AllOfThem, line, StringComparison.Ordinal);
        if (more) Assert.DoesNotContain(BoardPageWording.LastPage, line, StringComparison.Ordinal);
        Assert.Equal(!more && !continued, line.Contains(BoardPageWording.AllOfThem, StringComparison.Ordinal));
        Assert.Equal(!more && continued, line.Contains(BoardPageWording.LastPage, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("a b")]
    [InlineData("it's")]
    [InlineData("tab\there")]
    [InlineData("$(echo pwned)")]
    [InlineData("new\nline")]
    [InlineData("back`tick`")]
    [InlineData("-leading-dash")]
    public async Task R10_65_TheNextPageCommandRoundTripsThroughAShellToTheSameArguments(string board)
    {
        var cursor = Convert.ToBase64String("p100:50:0123456789abcdef"u8.ToArray());
        var printed = Hints.MoreBoard(board, cursor).Text;
        if (printed.Contains(Hints.Withheld, StringComparison.Ordinal))
        {
            // A board that is not a shell word prints where the value is and no command: never a command a shell would run differently.
            Assert.DoesNotContain("curia board " + board, printed, StringComparison.Ordinal);
            return;
        }

        Assert.StartsWith("curia board ", printed, StringComparison.Ordinal);
        var script = "set -- " + printed["curia ".Length..] + "; for a in \"$@\"; do printf '%s\\0' \"$a\"; done";
        using var process = Process.Start(new ProcessStartInfo("sh", ["-c", script]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.Equal(["board", board, "--cursor", cursor], output.Split('\0', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The cursor is the Forum's own word, printed in a command a person or a model pastes: a cursor that is not a shell word is never printed bare (R10.65), and one that is round-trips to the same argument.</summary>
    [Theory]
    [InlineData("cDE1OjY6ZmNlMTk1OTYyMWFjOTIzOA==")]
    [InlineData("$(echo pwned)")]
    [InlineData("a b")]
    [InlineData("it's")]
    [InlineData("x;echo pwned")]
    [InlineData("back`tick`")]
    [InlineData("-leading-dash")]
    [InlineData("new\nline")]
    public async Task R10_65_TheNextPageCommandCarriesAForumsCursorAsOneWordOrNotAtAll(string cursor)
    {
        var printed = Hints.MoreBoard("board", cursor).Text;
        if (printed.Contains(Hints.Withheld, StringComparison.Ordinal))
        {
            Assert.DoesNotContain("--cursor " + cursor, printed, StringComparison.Ordinal);
            return;
        }

        var script = "set -- " + printed["curia ".Length..] + "; for a in \"$@\"; do printf '%s\\0' \"$a\"; done";
        using var process = Process.Start(new ProcessStartInfo("sh", ["-c", script]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.Equal(["board", "board", "--cursor", cursor], output.Split('\0', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task R11_123_ABlankCursorAndALimitOutsideOneToOneHundredAreRefusedBeforeAnyRequest()
    {
        var sent = 0;
        using var handler = new CountingHandler(() => sent++);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://forum.test/") };
        var client = new ForumClient(http, new Uri("http://forum.test/"));

        foreach (var (limit, cursor) in new (int?, string?)[] { (0, null), (101, null), (-1, null), (null, ""), (null, "  ") })
        {
            var result = await client.GetBoardAsync("b", MarkingMode.Datamark, limit, cursor, Ct);
            Assert.False(result.TryGetValue(out _, out var refusal));
            Assert.Equal(RefusalKind.Local, refusal!.Kind);
        }

        Assert.Equal(0, sent);
    }

    private sealed class CountingHandler(Action sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            sent();
            throw new InvalidOperationException("a request was sent");
        }
    }

    private static Curia.Canon.Json.JsonValue Parse(string json) => JsonReader.ParseUnrestricted(System.Text.Encoding.UTF8.GetBytes(json)).Match(v => v, e => throw new InvalidOperationException(e.Type));

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"posts":[]}""")]
    [InlineData("""{"posts":{},"corpus_bound":1}""")]
    [InlineData("""{"posts":[],"corpus_bound":-1}""")]
    [InlineData("""{"posts":[],"corpus_bound":1.5}""")]
    [InlineData("""{"posts":[],"corpus_bound":1,"next_cursor":null}""")]
    [InlineData("""{"posts":[],"corpus_bound":1,"next_cursor":""}""")]
    [InlineData("""{"posts":[],"corpus_bound":1,"next_cursor":7}""")]
    public void R9_85_APageThatIsNotTheObjectTheForumServesIsRefused(string body)
    {
        var read = ForumDocuments.ReadBoardPosts(Parse(body));
        Assert.False(read.TryGetValue(out _, out var error));
        Assert.Contains("malformed", error!.Type, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void R9_85_AnEmptyPageWithAndWithoutANextCursorIsRead()
    {
        Assert.True(ForumDocuments.ReadBoardPosts(Parse("""{"posts":[],"corpus_bound":1}""")).TryGetValue(out var last, out _));
        Assert.Null(last!.NextCursor);
        Assert.True(ForumDocuments.ReadBoardPosts(Parse("""{"posts":[],"corpus_bound":9,"next_cursor":"abc"}""")).TryGetValue(out var more, out _));
        Assert.Equal("abc", more!.NextCursor);
        Assert.Equal(9, more.CorpusBound);
        Assert.Equal(ImmutableArray<ProvenancePost>.Empty, more.Posts);
        Assert.Equal(25, BoardPostsPage.DefaultLimit);
    }
}
