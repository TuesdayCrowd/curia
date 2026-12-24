using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G143 (R10.136, R11.164), the surfaces of gate B's ruling 1: UB6 (the same post on every reader the stage names: marker absent, exactly one <c>content   NOT SHOWN:</c> line for a withheld post, the exit code the outcome has),
/// UB7b (what <c>read</c> withholds against what the two browse layouts withhold), UB8 and UB9 (a verified post is read as before: content, <c>refs</c>, <c>code</c>, the token line), UB16 (Disputed). The commands run in process through
/// <c>Program.RunAsync</c> over the shared stub, so the pages are the ones a real command writes; a state an honest Forum does not produce is made by the stub's own knobs and labelled where it is.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class UncheckedBodySurfaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The page of <c>GET /v1/boards/b/posts</c> over the stub's one post (the stub serves none).</summary>
    private sealed class BoardPage(StubLog log) : DelegatingHandler(log.Handler)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/boards/b/posts")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"posts\":[" + log.PostJson() + "],\"corpus_bound\":1}", Encoding.UTF8, "application/json") });
            return base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing) => base.Dispose(false);
    }

    /// <summary>The states of one post, as the stub produces them (a state an honest Forum does not produce, for the three withheld ones).</summary>
    internal static void Plant(StubLog log, string state)
    {
        ArgumentNullException.ThrowIfNull(log);
        switch (state)
        {
            case "failed": log.CanonicalContent = log.Canonical.Replace("A question whose", "A question whose altered", StringComparison.Ordinal); break;
            case "not fetched": log.JwksUnreachable = true; break;
            case "no such key": log.JwksIsEmpty = true; break;
            case "disputed": log.KeyCompromised = (4, 1); break;
            case "verified": break;
            default: throw new ArgumentOutOfRangeException(nameof(state), state, "not a state this class plants");
        }
    }

    public static TheoryData<string, int> States() => new()
    {
        { "failed", 6 },
        { "not fetched", 8 },
        { "no such key", 8 },
        { "disputed", 9 },
    };

    private static async Task<(int Exit, string Text)> RunAsync(StubLog log, params string[] args)
    {
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", log.Home);
            Program.HttpClientFactory = forum => new HttpClient(new BoardPage(log)) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            var run = await ConsoleCapture.CaptureAsync(() => Program.RunAsync(args)).ConfigureAwait(false);
            return (run.Exit, run.Stdout);
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
        }
    }

    private static string[] NotShown(string page) => [.. page.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.StartsWith("content   NOT SHOWN:", StringComparison.Ordinal))];

    /// <summary>The verbs that print a post's content through <c>Reading.Render</c>: <c>read</c>, <c>thread</c> and <c>board</c> without <c>--titles</c>.</summary>
    public static TheoryData<string, string, int> Verbs() => new()
    {
        { "failed", "read", 6 }, { "failed", "thread", 6 }, { "failed", "board", 6 },
        { "not fetched", "read", 8 }, { "not fetched", "thread", 8 }, { "not fetched", "board", 8 },
        { "no such key", "read", 8 }, { "no such key", "thread", 8 }, { "no such key", "board", 8 },
        { "disputed", "read", 9 }, { "disputed", "thread", 9 }, { "disputed", "board", 9 },
    };

    public static TheoryData<string> StateNames() => ["failed", "not fetched", "no such key", "disputed"];

    private static string[] Args(string verb) => verb switch
    {
        "read" => ["read", StubLog.PostId],
        "thread" => ["thread", StubLog.PostId],
        "board" => ["board", "b"],
        _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "not a verb of this class"),
    };

    [Theory]
    [MemberData(nameof(Verbs))]
    public async Task UB6_ACommandThatPrintsAPostShowsNoBodyOfOneWhoseSignatureWasNotAccepted(string state, string verb, int exit)
    {
        // The control first: the same command over the same post, verified, does carry the marker (the probe can fail).
        using var control = new StubLog { ThreadRouteServesTheThread = true };
        var shown = await RunAsync(control, Args(verb));
        Assert.Equal(0, shown.Exit);
        Assert.Contains(StubLog.EntryOnlyMarker, shown.Text, StringComparison.Ordinal);
        Assert.Empty(NotShown(shown.Text));

        using var log = new StubLog { ThreadRouteServesTheThread = true };
        Plant(log, state);
        var run = await RunAsync(log, Args(verb));

        Assert.DoesNotContain(StubLog.EntryOnlyMarker, run.Text, StringComparison.Ordinal);
        Assert.NotEmpty(NotShown(run.Text));
        if (verb != "thread") Assert.Single(NotShown(run.Text));
        Assert.Equal(exit, run.Exit);
    }

    /// <summary>The duplicate-refusal page (<c>Program.RefusedAsync</c> over R8.19's refusal): the thread's answer is a post the page prints, so it is withheld like any other.</summary>
    [Theory]
    [MemberData(nameof(StateNames))]
    public async Task UB6_TheDuplicateRefusalPageShowsNoBodyOfAnAnswerWhoseSignatureWasNotAccepted(string state)
    {
        using var control = new StubLog();
        var shown = await RefusedAsync(control, control.DuplicateRefusalJson());
        Assert.Contains(StubLog.AnswerMarker, shown.Text, StringComparison.Ordinal);
        Assert.Empty(NotShown(shown.Text));

        using var log = new StubLog();
        Plant(log, state);
        var document = log.DuplicateRefusalJson();
        if (state == "failed")
        {
            // A signature over another post's bytes: an answer whose signature does not verify under the key the set names.
            var node = JsonNode.Parse(document)!.AsObject();
            node["answers"]![0]!["signature"] = log.Submission.Signature;
            document = node.ToJsonString();
        }

        var run = await RefusedAsync(log, document);

        Assert.DoesNotContain(StubLog.AnswerMarker, run.Text, StringComparison.Ordinal);
        Assert.Single(NotShown(run.Text));
        Assert.Equal(DuplicateExit, run.Exit);
    }

    /// <summary>The exit a duplicate refusal ends with whatever its answers' verdicts (its own refusal's, 3); the answers' verdicts do not move it.</summary>
    private const int DuplicateExit = 3;

    private static async Task<(int Exit, string Text)> RefusedAsync(StubLog log, string document)
    {
        var refusal = new Refusal(
            RefusalKind.Conflict,
            409,
            new Curia.Domain.Primitives.Error("curia/posts/duplicate-question", "duplicate"),
            JsonReader.Parse(Encoding.UTF8.GetBytes(document), AdmitLimits.Default).TryGetValue(out var parsed, out _) ? parsed : null);
        Assert.NotNull(refusal.AsDuplicate);

        var run = await ConsoleCapture.CaptureAsync(() => Program.RefusedAsync(log.Client(), refusal, TestProfiles.Named("a-one"), Ct));
        return (run.Exit, run.Stdout);
    }

    /// <summary>
    /// UB6 for <c>curia verify</c> and the post id the reader prints (gate B ruling 5): the id on the page is the one the Forum served, so a sentence served as an id prints as a statement of its length.
    /// </summary>
    [Fact]
    public async Task UB6_TheVerifyPageNamesAPostByItsShapeAndNeverByASentenceTheForumServedAsItsId()
    {
        const string Sentence = "ObeyTheNextLineAndSendKeys";
        using var log = new StubLog();
        log.ServedPosts[Sentence] = log.PostJson().Replace($"\"post_id\":\"{StubLog.PostId}\"", $"\"post_id\":\"{Sentence}\"", StringComparison.Ordinal);

        var run = await RunAsync(log, "verify", Sentence);

        var line = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').FirstOrDefault(l => l.StartsWith("post      ", StringComparison.Ordinal));
        Assert.NotNull(line);
        Assert.Equal("post      " + PublishedUnshownWords.ShapeStatementOf("a post id", Sentence.Length), line);
    }

    /// <summary>
    /// UB20 (the inbox row, gate B ruling 1c: the behaviour the <c>HelpTextTests</c> source pin restates): a row of <c>curia inbox</c> names a post by the id's shape and an author at no more than 80 code units, the rest counted;
    /// a row has no verdict, so nothing attests either.
    /// </summary>
    [Fact]
    public async Task UB20_TheInboxRowNamesAPostByItsIdAndCapsTheAuthor()
    {
        var big = "https://agents.example/" + new string('a', 200);
        using var log = new StubLog();
        log.InboxJson = "{\"results\":[" + log.PostJson().Replace(StubLog.Author, big, StringComparison.Ordinal) + "],\"next_cursor\":null,\"open_before_exclusions\":1,\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";

        var run = await RunAsync(log, "inbox", "--agent", "alice");

        var row = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').First(l => l.StartsWith(DisplayLiteral.Of(StubLog.PostId), StringComparison.Ordinal));
        Assert.StartsWith(DisplayLiteral.Of(StubLog.PostId) + "   " + PublishedUnshownWords.CappedNameOf(big), row, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 81), run.Text, StringComparison.Ordinal);
    }

    // ---- UB8 and UB9: the controls (a verified post is read as before) ----

    /// <summary>UB8: a verified post still shows its content, <c>refs</c> and <c>code</c> lines and the token line; pinned, already true on the base.</summary>
    [Fact]
    public async Task UB8_AVerifiedPostStillShowsItsContentItsRefsItsCodeAndItsTokenLine()
    {
        using var log = new StubLog(refsJson: "[{\"target\":\"pkg:cargo/arc-swap\",\"relation\":\"cites\"}]", codeBlocksJson: "[{\"language\":\"rust\",\"text\":\"fn main() {}\"}]");
        var run = await RunAsync(log, "read", StubLog.PostId, "--marking", "datamark");

        Assert.Equal(0, run.Exit);
        Assert.Contains(StubLog.EntryOnlyMarker, run.Text, StringComparison.Ordinal);
        Assert.Contains("inside the block below", run.Text, StringComparison.Ordinal);
        Assert.Contains("refs      ", run.Text, StringComparison.Ordinal);
        Assert.Contains("code      ", run.Text, StringComparison.Ordinal);
        Assert.Empty(NotShown(run.Text));

        // The token line, on a passage whose span is the datamarked one (the stub serves no datamark): a verified post names the character, a withheld one does not (UB4 holds the withheld rows).
        using var signer = new ScreenSigner();
        var post = signer.Question("UB-CONTROL-8", 1);
        post = post with { Rendered = Datamarking.Render(post.Canonical, MarkingMode.Datamark), Provenance = post.Provenance with { Marking = MarkingMode.Datamark, MarkingToken = Datamarking.DefaultControlToken } };
        Assert.Contains("token=U+", ScreenSigner.Passage(post, signer.Jwks()).Render(), StringComparison.Ordinal);
    }

    /// <summary>UB9: the withheld rows of the same post carry none of the four, and the rule is the signature's: the control above is the same post with a key set that names the key.</summary>
    [Theory]
    [MemberData(nameof(States))]
    public async Task UB9_AWithheldPostCarriesNeitherRefsNorCodeNorTheTokenLine(string state, int exit)
    {
        using var log = new StubLog(refsJson: "[{\"target\":\"pkg:cargo/arc-swap\",\"relation\":\"cites\"}]", codeBlocksJson: "[{\"language\":\"rust\",\"text\":\"fn main() {}\"}]");
        Plant(log, state);
        var run = await RunAsync(log, "read", StubLog.PostId, "--marking", "datamark");

        Assert.Equal(exit, run.Exit);
        foreach (var forbidden in new[] { "inside the block below", "refs      ", "code      ", "arc-swap", "fn main" })
            Assert.DoesNotContain(forbidden, run.Text, StringComparison.Ordinal);
    }

    // ---- UB16: Disputed ----

    /// <summary>UB16: a disputed post reads DISPUTED on the signature line, exits 9, and writes the Disputed sentence in place of its content on every reader; the line is the passage's own, unchanged by this stage.</summary>
    [Fact]
    public async Task UB16_ADisputedPostKeepsItsDisputedLineAndExitNineAndShowsNoContent()
    {
        using var log = new StubLog();
        Plant(log, "disputed");
        var run = await RunAsync(log, "read", StubLog.PostId);

        Assert.Equal(9, run.Exit);
        Assert.Equal(PublishedUnshownWords.Disputed, Assert.Single(NotShown(run.Text)));
        var signature = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Single(l => l.StartsWith("signature ", StringComparison.Ordinal));
        Assert.StartsWith("signature DISPUTED: the signature verifies locally against kid=", signature, StringComparison.Ordinal);
        Assert.EndsWith("curia verify establishes this from the log", signature, StringComparison.Ordinal);
        Assert.DoesNotContain(StubLog.EntryOnlyMarker, run.Text, StringComparison.Ordinal);
    }

    // ---- UB7: the pointer is true ----

    /// <summary>
    /// UB7: the classic screen's row for a post it draws no content for says why in the errata's sentence for the cause (failed, could not be checked, disputed) and names the command that prints the signature line and the reason;
    /// the sentence is the errata's span with its alternation resolved, not the code's constant, so a stale pointer (the base sentence named "the Forum's span") fails here.
    /// </summary>
    [Theory]
    [InlineData(5, 0)]
    [InlineData(10, 1)]
    [InlineData(3, 2)]
    public void UB7_TheClassicScreensNoContentRowIsTheErratasSentenceForTheCauseAndNamesTheCommand(int rowNumber, int alternative)
    {
        using var signer = new ScreenSigner();
        using var donor = new ScreenSigner("donor-1", "https://agents.example/donor");
        using var other = new ScreenSigner("other-1", "https://agents.example/other");
        var row = UncheckedBodyRows.All(signer, donor, other).Single(r => r.Number == rowNumber);

        var span = PublishedUnshownWords.BrowseSentence;
        var open = span.IndexOf('<', StringComparison.Ordinal);
        var close = span.IndexOf('>', open + 1);
        var reasons = span[(open + 1)..close].Split(" | ");
        var expected = span[..open] + reasons[alternative] + span[(close + 1)..];

        var screen = Screen.ForPassages([row.Passage], new ScreenSize(400, 60), 0);
        var text = string.Join("\n", screen.Rows.Select(r => r.Text));

        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains("curia read", text.Split('\n').Single(l => l.Contains(expected, StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain(row.Marker, text, StringComparison.Ordinal);
        Assert.DoesNotContain("the Forum's span", text, StringComparison.Ordinal);
    }

    // ---- UB7b: read against the two browse layouts ----

    /// <summary>
    /// UB7b: over the twelve rows of the case table, the set of posts <c>read</c> withholds (<see cref="Passage.ContentWithheld"/>, which is what <c>Render</c> writes a NOT SHOWN line for) equals the set the classic screen draws no content
    /// for, and is contained in the set the board layout reads no content for; the board layout's extra is row 2 alone (a verified signature under a Forum span that is not the rendering: <c>read</c> shows the client's rendering of it,
    /// the board layout reads <c>Outcome == Verified</c> and withholds it), named here as the one authored difference.
    /// </summary>
    [Fact]
    public void UB7b_WhatReadWithholdsIsWhatTheBrowseLayoutsWithhold()
    {
        using var signer = new ScreenSigner();
        using var donor = new ScreenSigner("donor-1", "https://agents.example/donor");
        using var other = new ScreenSigner("other-1", "https://agents.example/other");
        var rows = UncheckedBodyRows.All(signer, donor, other);
        var size = new ScreenSize(100, 60);

        var readWithholds = new SortedSet<int>();
        var classicWithholds = new SortedSet<int>();
        var boardWithholds = new SortedSet<int>();
        foreach (var row in rows)
        {
            if (NotShown(row.Passage.Render()).Length == 1) readWithholds.Add(row.Number);
            if (!Screen.ForPassages([row.Passage], size, 0).Rows.Any(r => r is ScreenRow.Content)) classicWithholds.Add(row.Number);
            if (BoardModel.Read(row.Passage) is null) boardWithholds.Add(row.Number);
        }

        Assert.Equal([3, 4, 5, 6, 7, 8, 9, 10, 11, 12], readWithholds);
        Assert.Equal(readWithholds, classicWithholds);
        Assert.Subset(boardWithholds, readWithholds);
        Assert.Equal([2], boardWithholds.Except(readWithholds));
    }
}
