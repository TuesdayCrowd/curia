using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// RM8 and RM9 (errata G108, R10.110 words, R11.136): <c>curia mine</c> over a recording Forum. <b>Oracles.</b> The errata's own spans (read by <see cref="PublishedMineWords"/>), the request the Forum recorded, and the
/// rows' own lines from the existing definitions; nothing here holds a copy of a sentence of the page.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MineClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fold(string text) => Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();

    private static string Page(StubLog log, bool withStanding = true, string replies = "2", string? acceptedAt = "2026-12-06T04:58:00.1312000+00:00")
    {
        var node = JsonNode.Parse(log.PostJson())!.AsObject();
        var standing = withStanding
            ? ",\"standing\":{\"" + StubLog.PostId + "\":{\"replies\":" + replies + (acceptedAt is null ? string.Empty : ",\"accepted_at\":\"" + acceptedAt + "\"") + "}}"
            : string.Empty;
        return "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"next_cursor\":\"bW9yZQ==\"" + standing + "}";
    }

    private static async Task<(int Exit, string Stdout, string Stderr, string Requests)> RunAsync(StubLog log, string? body, params string[] extra)
    {
        log.MineJson = body;
        using var listener = new StubLogListener(log);
        var run = await CliHome.RunInAsync(log.Store.Root, ["mine", "--agent", "alice", .. extra, "--forum", listener.Address.ToString()]);
        return (run.Exit, run.Stdout, run.Stderr, string.Join(" ", log.Requests));
    }

    /// <summary>RM9: the client's constants are the errata's spans, byte for byte, and the page prints the statement once.</summary>
    [Fact]
    public async Task R10_110_RM9_TheStatementIsTheErratasAndIsPrintedOnce()
    {
        Assert.Equal(MineWording.Statement, PublishedMineWords.Statement());
        Assert.Equal(MineWording.Empty, PublishedMineWords.Empty());
        Assert.Equal(MineWording.OlderForum, PublishedMineWords.OlderForum());
        Assert.Equal(MineWording.MoreLabel, PublishedMineWords.CursorLabel());

        using var log = new StubLog(forum: StubLogListener.Reserve());
        var (exit, stdout, _, _) = await RunAsync(log, Page(log));

        Assert.Equal(0, exit);
        Assert.Equal(1, Regex.Count(Fold(stdout), Regex.Escape(Fold(PublishedMineWords.Statement())), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }

    /// <summary>RM9: a row's standing line is the errata's: replies, and for an acceptance the instant as a display literal; a Forum that served no standing says NOT STATED and never 0.</summary>
    [Fact]
    public async Task R10_110_RM9_TheStandingLineIsTheErratasClausesAndNotStatedIsNeverZero()
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var (_, served, _, _) = await RunAsync(log, Page(log));
        Assert.Contains(PublishedMineWords.Replies(2), served, StringComparison.Ordinal);
        Assert.Contains(PublishedMineWords.Accepted("\"2026-12-06T04:58:00.1312000+00:00\""), served, StringComparison.Ordinal);
        Assert.Contains("   standing   " + PublishedMineWords.Replies(2) + "; " + PublishedMineWords.Accepted("\"2026-12-06T04:58:00.1312000+00:00\""), served, StringComparison.Ordinal);

        using var log2 = new StubLog(forum: StubLogListener.Reserve());
        var (_, older, _, _) = await RunAsync(log2, Page(log2, withStanding: false));
        Assert.Contains(PublishedMineWords.RepliesNotStated(), older, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedMineWords.Replies(0), older, StringComparison.Ordinal);
    }

    /// <summary>RM9: the position is printed with its label from the errata, and the cursor line says where the next page is.</summary>
    [Fact]
    public async Task R10_110_RM9_ThePositionAndTheCursorLineAreThePublishedOnes()
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var (_, stdout, _, _) = await RunAsync(log, Page(log));

        Assert.Contains(PublishedMineWords.PositionLabel(41), stdout, StringComparison.Ordinal);
        var more = stdout.Split('\n').Single(l => l.StartsWith(PublishedMineWords.CursorLabel(), StringComparison.Ordinal));
        Assert.Equal(["mine", "...", "--cursor", "bW9yZQ=="], PosixShell.Argv(more[PublishedMineWords.CursorLabel().Length..]));
    }

    /// <summary>
    /// RDN2 (errata G113, R10.113, R11.140): where a row carries an authors clause the page prints R10.106's listing line once (<see cref="AnswerStanding.ListingStatement"/>, called and not copied), and where none does it prints none;
    /// the position is labelled as a log position. Red on the base: the mine page prints no listing line.
    /// </summary>
    [Fact]
    public async Task R10_113_RDN2_TheMinePageGlossesAnAuthorsClauseOnceAndOnlyWhereARowCarriesOne()
    {
        using var withAnswers = new StubLog(forum: StubLogListener.Reserve()) { AnswersServed = 2 };
        var (exit, served, _, _) = await RunAsync(withAnswers, Page(withAnswers));
        Assert.Equal(0, exit);
        var gloss = Regex.Count(Fold(served), Regex.Escape(Fold(AnswerStanding.ListingStatement)), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.True(Fold(served).Contains("authors 2", StringComparison.Ordinal), "the row carries no authors clause, so this probe proves nothing: " + served);

        using var none = new StubLog(forum: StubLogListener.Reserve());
        var (_, bare, _, _) = await RunAsync(none, Page(none));
        var bareGloss = Regex.Count(Fold(bare), Regex.Escape(Fold(AnswerStanding.ListingStatement)), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

        Assert.Equal("1 with an authors clause; 0 without", $"{gloss} with an authors clause; {bareGloss} without");
    }

    /// <summary>RDN2: the client's statement is the errata's, and states the clauses of ruling 3 (the four default kinds, revisions only by kind, a revision is by the post's author, an acceptance names the answer, replies are not answers).</summary>
    [Fact]
    public void R10_113_RDN2_TheStatementStatesWhatTheMinePageListsAndLeavesOut()
    {
        var statement = PublishedMineWords.Statement();
        string[] needed = ["revision is listed only when the kind asked for is revision", "by the same author as the post it replaces", "An acceptance names the answer it was made on and not any later revision", "is not a count of answers", "questions, answers, comments and findings"];
        var missing = needed.Where(n => !statement.Contains(n, StringComparison.Ordinal)).ToArray();

        Assert.Equal(string.Empty, string.Join("; ", missing));
        Assert.Equal(MineWording.Statement, statement);
    }

    /// <summary>RDN2 (Amendment 1): the older-Forum sentence says what to read instead (search by author, both clients' forms) and that the full page waits on the Forum being upgraded.</summary>
    [Fact]
    public void R11_140_RDN2_TheOlderForumSentenceSaysWhatToReadInstead()
    {
        var sentence = PublishedMineWords.OlderForum();
        string[] needed = ["curia search --author", "curia_search with author", "waits on the Forum being upgraded"];
        Assert.Equal(string.Empty, string.Join("; ", needed.Where(n => !sentence.Contains(n, StringComparison.Ordinal))));
        Assert.Equal(MineWording.OlderForum, sentence);
    }

    /// <summary>RM9: no test and no file of the clients but <c>MineWording</c> holds a copy of the statement (RM9's fence reads the source for a typed copy).</summary>
    [Fact]
    public void R10_110_RM9_NoSourceHoldsATypedCopyOfTheStatement()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src"))) root = root.Parent;
        Assert.NotNull(root);

        var probe = MineWording.Statement[..40];
        var holders = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root.FullName, "tests"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains(probe, StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f))
            .ToArray();

        Assert.Equal(["MineWording.cs"], holders);
    }

    /// <summary>RM8: arguments are checked before anything is sent: a limit outside 1 to 100, a blank cursor or a stray word is refused and the Forum sees no request.</summary>
    [Theory]
    [InlineData("--limit", "0")]
    [InlineData("--limit", "101")]
    [InlineData("--limit", "x")]
    [InlineData("--cursor", " ")]
    [InlineData("--board", " ")]
    public async Task R11_136_RM8_ABadArgumentIsRefusedBeforeAnythingIsSent(string flag, string value)
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var (exit, _, _, requests) = await RunAsync(log, Page(log), flag, value);

        Assert.Equal(1, exit);
        Assert.Equal(string.Empty, requests);
    }

    /// <summary>RM8: an older Forum (<c>404</c> at the route) is told in words of the client's own and exits as the inbox does against the same answer.</summary>
    [Fact]
    public async Task R11_136_RM8_AnOlderForumIsToldAndExitsAsAnotherReadDoes()
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var (exit, _, stderr, _) = await RunAsync(log, null);

        Assert.Contains(PublishedMineWords.OlderForum(), stderr, StringComparison.Ordinal);
        Assert.NotEqual(0, exit);
    }

    /// <summary>RM8: the request names no agent: the route and its query hold board, kind, limit, cursor and marking and nothing that names whose posts they are.</summary>
    [Fact]
    public async Task R11_136_RM8_TheRequestNamesNoAgent()
    {
        var seen = new List<string>();
        using var forum = new RecordingForum { QueryResponder = (_, path, query, _) => path.StartsWith("/v1/mine", StringComparison.Ordinal) ? Seen(seen, path + query, 404, "{}") : null };
        var home = CuriaCli.NewHome(forum.Address);
        try
        {
            await CuriaCli.RunAsync(home, Ct, ["mine", "--agent", "alice", "--forum", forum.Address.ToString(), "--board", "b", "--kind", "question,revision", "--limit", "5"]);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        var requests = string.Join(" ", seen);
        Assert.Contains("/v1/mine?", requests, StringComparison.Ordinal);
        Assert.Contains("board=b", requests, StringComparison.Ordinal);
        Assert.Contains("kind=question%2Crevision", requests, StringComparison.Ordinal);
        Assert.DoesNotContain("agent", requests, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("author", requests, StringComparison.OrdinalIgnoreCase);
    }

    private static (int, string)? Seen(List<string> seen, string path, int status, string body)
    {
        seen.Add(path);
        return (status, body);
    }
}
