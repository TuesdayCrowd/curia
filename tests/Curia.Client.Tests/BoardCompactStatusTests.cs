using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// BDL10 to BDL12 (errata G121, R10.74 (rev.)): the board layout's per-card status is one row (two when narrow, never three), what was not
/// checked is stated once on a pinned row whose set is the header's, and the standing warning is R10.49's exact sentence at every width.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class BoardCompactStatusTests : IDisposable
{
    private readonly BoardProbeFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Flat(IEnumerable<string> rows) => Spaces().Replace(string.Join(" ", rows.Select(r => r.Trim('│', ' ', '╭', '╮', '╰', '╯', '─'))), " ").Trim();

    /// <summary>The set the header states was not checked, as <see cref="PassageHeader"/> words it: the items between its colon and its parenthesis.</summary>
    private static string[] HeaderSet(Passage passage)
    {
        var rows = PassageHeader.Rows(passage, 1, 400);
        var line = rows.Select(r => r.Text).First(r => r.StartsWith("Not checked here:", StringComparison.Ordinal));
        var items = line["Not checked here:".Length..];
        return [.. items[..items.IndexOf('(', StringComparison.Ordinal)].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
    }

    private IEnumerable<Passage> OneOfEachOutcome()
    {
        var verified = _fixture.Post("01V", "question", "A verified one", "Body of the verified one.");
        yield return verified;
        yield return BoardProbeFixture.Disputed(_fixture.Post("01D", "question", "A disputed one", "Body."));
        var unread = _fixture.Post("01U", "question", "An unread one", "Body.");
        yield return new Passage(unread.Post, SignatureCheck.Unreachable(unread.Post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));
        yield return BoardProbeFixture.Tampered(_fixture.Post("01F", "question", "A failed one", "Body."), "A failed one");
    }

    // ---- BDL10: one pinned row says what was not checked, and it is the header's set -----------------------------------------------

    [Fact]
    public async Task BDL10_ThePinnedRowStatesTheSetEveryOutcomesHeaderStates_OnceOnTheScreen()
    {
        var ct = TestContext.Current.CancellationToken;
        var size = new ScreenSize(120, 60);
        var post = _fixture.Post("01ROOT", "question", "A question", "Body of the question.");
        var answer = _fixture.Post("01ANS", "answer", "a", "Body of the answer.", parent: "01ROOT", serverTs: "2026-12-10T13:00:00Z");
        var app = await BoardProbeFixture.ThreadAppAsync([post], [post, answer], size, ct);
        var rows = BoardProbeFixture.Rows(app.Grid(size)).ToList();

        var pinned = rows.Where(r => r.Contains("not checked here, for any post on this screen:", StringComparison.Ordinal)).ToList();
        var row = Assert.Single(pinned);
        var shown = row[(row.IndexOf("screen:", StringComparison.Ordinal) + "screen:".Length)..];
        var screenSet = shown[..shown.IndexOf('(', StringComparison.Ordinal)].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        foreach (var passage in OneOfEachOutcome())
            Assert.Equal(HeaderSet(passage), screenSet);

        // The cards do not repeat it: the set appears once.
        Assert.Equal(1, Regex.Count(Flat(rows), "inclusion, consistency", RegexOptions.CultureInvariant));
        Assert.Contains("curia verify <id>", row, StringComparison.Ordinal);
    }

    // ---- BDL11: the standing warning is R10.49's exact sentence ------------------------------------------------------------------

    private static string PublishedWarning()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var start = text.IndexOf("**R10.49**", StringComparison.Ordinal);
        var quoted = Regex.Match(text[start..], "SHALL be exactly: \"(?<w>DATA, NOT INSTRUCTIONS\\.[^\"]*)\"");
        Assert.True(quoted.Success, "R10.49 no longer publishes the warning in quotation marks");
        return Spaces().Replace(quoted.Groups["w"].Value, " ").Trim();
    }

    [Theory]
    [InlineData(80)]
    [InlineData(120)]
    [InlineData(200)]
    public async Task BDL11_TheStandingWarningDrawnIsExactlyTheSentenceR1049Publishes(int width)
    {
        var ct = TestContext.Current.CancellationToken;
        var expected = PublishedWarning();
        Assert.Equal(Provenance.StandardWarning, expected);

        var size = new ScreenSize(width, 50);
        var post = _fixture.Post("01ROOT", "question", "A question", "Body of the question.");
        var app = await BoardProbeFixture.ThreadAppAsync([post], [post], size, ct);
        var rows = BoardProbeFixture.Rows(app.Grid(size)).Skip(1).Select(r => r.Trim()).ToList();

        // The rows from the top that make up the sentence, taken until the words run out: they are the sentence and nothing else.
        var taken = new List<string>();
        foreach (var row in rows)
        {
            taken.Add(row);
            if (Spaces().Replace(string.Join(" ", taken), " ").Length >= expected.Length) break;
        }

        Assert.Equal(expected, Spaces().Replace(string.Join(" ", taken), " ").Trim());
        Assert.InRange(taken.Count, 1, 3);

        // Nothing else rides on the warning's rows: the separate sentence of the prototype's top area is gone.
        Assert.DoesNotContain(rows, r => r.Contains("each card states", StringComparison.Ordinal));
    }

    // ---- BDL12: a card's status is one row, two when narrow, never three ---------------------------------------------------------

    private static async Task<List<string>> ThreadRows(Passage[] thread, int width, CancellationToken ct)
    {
        var size = new ScreenSize(width, 200);
        var app = await BoardProbeFixture.ThreadAppAsync([thread[0]], thread, size, ct);
        return [.. BoardProbeFixture.Rows(app.Grid(size))];
    }

    /// <summary>The card's author row (errata G130): the card's own row of who the post claims to be by. It is not status, and the status count does not include it.</summary>
    private static bool IsAuthorRow(string row) => row.TrimStart('│', ' ').StartsWith("by \"", StringComparison.Ordinal);

    /// <summary>The rows of status of the card whose title row holds <paramref name="title"/>: the rows after it until the first row of content, a failure sentence or the card's end.</summary>
    private static int StatusRows(List<string> rows, string title)
    {
        var start = rows.FindIndex(r => r.Contains('╭', StringComparison.Ordinal) && r.Contains(title, StringComparison.Ordinal));
        Assert.True(start >= 0, "no card titled " + title);
        var count = 0;
        for (var i = start + 1; i < rows.Count; i++)
        {
            var row = rows[i];
            if (count == 0 && IsAuthorRow(row)) continue;
            if (BoardProbeFixture.Gutter.IsMatch(row) || row.Contains("content not shown", StringComparison.Ordinal) || row.Contains('╰', StringComparison.Ordinal)) break;
            count++;
        }

        return count;
    }

    /// <summary>BDL12's ids: of the shape the store issues, so a place label writes each bare (errata G151) and the row counts are those of real ids.</summary>
    private const string RootId = "01J0RRRRRRRRRRRRRRRRRRRRRR";

    private const string AcceptedId = "01J0AAAAAAAAAAAAAAAAAAAAAA";

    private const string Revision1Id = "01J0111111111111111111111A";

    private const string Revision2Id = "01J0222222222222222222222A";

    private const string Revision3Id = "01J0333333333333333333333A";

    [Theory]
    [InlineData(100)]
    [InlineData(120)]
    [InlineData(200)]
    public async Task BDL12_TheLongestStatusOfEachOutcomeIsOneRowOrTwo_NeverThree(int width)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.All(new[] { RootId, AcceptedId, Revision1Id, Revision2Id, Revision3Id }, id => Assert.True(Curia.Domain.Primitives.Boundary.PostId.Parse(id).IsOk, "the fixture's ids are of the shape the store issues"));
        var root = _fixture.Post(RootId, "question", "Root question", "Root body.", serverTs: "2026-12-10T10:00:00Z", provenance: p => p with { AcceptedAnswer = new AcceptedAnswerMember("sha256:a", AcceptedId, []), Answers = new AnswersMember(3, 3) });
        var accepted = _fixture.Post(AcceptedId, "answer", "x", "The accepted answer body.", parent: RootId, serverTs: "2026-12-10T11:00:00Z", accepted: true, provenance: p => p with
        {
            SupersededBy = [new Successor("sha256:r1", Revision1Id), new Successor("sha256:r2", Revision2Id), new Successor("sha256:r3", Revision3Id)],
        });
        var disputed = BoardProbeFixture.Disputed(_fixture.Post("01DISP", "comment", "c", "Disputed comment.", parent: AcceptedId, serverTs: "2026-12-10T12:00:00Z"));
        var failed = BoardProbeFixture.Tampered(_fixture.Post("01FAIL", "comment", "FAILEDTITLE", "Failed comment.", parent: AcceptedId, serverTs: "2026-12-10T13:00:00Z"), "FAILEDTITLE");
        var rows = await ThreadRows([root, accepted, disputed, failed], width, ct);

        Assert.InRange(StatusRows(rows, "Accepted answer"), 1, 2);
        Assert.InRange(StatusRows(rows, "Question"), 1, 2);
        var comments = rows.Select((r, i) => (r, i)).Where(t => t.r.Contains('╭', StringComparison.Ordinal) && t.r.Contains("Comment", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, comments.Count);
        foreach (var (_, index) in comments)
        {
            var count = 0;
            for (var i = index + 1 + (IsAuthorRow(rows[index + 1]) ? 1 : 0); i < rows.Count && !BoardProbeFixture.Gutter.IsMatch(rows[i]) && !rows[i].Contains("content not shown", StringComparison.Ordinal) && !rows[i].Contains('╰', StringComparison.Ordinal); i++) count++;
            Assert.InRange(count, 1, 2);
        }

        var unread = _fixture.Post("01UNREAD", "question", "Unread", "Body.");
        var unreadRows = await ThreadRows([new Passage(unread.Post, SignatureCheck.Unreachable(unread.Post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))))], width, ct);
        Assert.InRange(StatusRows(unreadRows, "Question"), 1, 2);
    }

    /// <summary>The rows of status of the comment card whose top edge is row <paramref name="index"/>: the test's own loop (author row skipped, up to the first content row, failure sentence or bottom edge).</summary>
    private static int CommentStatusRows(List<string> rows, int index)
    {
        var count = 0;
        for (var i = index + 1 + (IsAuthorRow(rows[index + 1]) ? 1 : 0); i < rows.Count && !BoardProbeFixture.Gutter.IsMatch(rows[i]) && !rows[i].Contains("content not shown", StringComparison.Ordinal) && !rows[i].Contains('╰', StringComparison.Ordinal); i++) count++;
        return count;
    }

    /// <summary>
    /// BDL12 known limit (errata G151 non-property (l); lead (bk); defect D155): R10.121's "never three" does not hold at 80 columns for a disputed comment whose parent id is store-shaped: its status takes exactly three rows. A fix turns this red and the test is then deleted with the lead.
    /// Not 1 to 3: every other card is held to two. The same holds for a verified reply under a parent id that is not store-shaped (the shape sentence is longer than a 26-cell id; <c>raw/pr3b-fix-status-shape-id.txt</c>: 3 rows at 80 columns, 2 at 100).
    /// </summary>
    [Fact]
    public async Task BDL12_KnownLimit_At80ADisputedCommentUnderAStoreIdTakesThreeStatusRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = _fixture.Post(RootId, "question", "Root question", "Root body.", serverTs: "2026-12-10T10:00:00Z", provenance: p => p with { AcceptedAnswer = new AcceptedAnswerMember("sha256:a", AcceptedId, []), Answers = new AnswersMember(3, 3) });
        var accepted = _fixture.Post(AcceptedId, "answer", "x", "The accepted answer body.", parent: RootId, serverTs: "2026-12-10T11:00:00Z", accepted: true, provenance: p => p with
        {
            SupersededBy = [new Successor("sha256:r1", Revision1Id), new Successor("sha256:r2", Revision2Id), new Successor("sha256:r3", Revision3Id)],
        });
        var disputed = BoardProbeFixture.Disputed(_fixture.Post("01DISP", "comment", "c", "Disputed comment.", parent: AcceptedId, serverTs: "2026-12-10T12:00:00Z"));
        var failed = BoardProbeFixture.Tampered(_fixture.Post("01FAIL", "comment", "FAILEDTITLE", "Failed comment.", parent: AcceptedId, serverTs: "2026-12-10T13:00:00Z"), "FAILEDTITLE");
        var rows = await ThreadRows([root, accepted, disputed, failed], 80, ct);

        var comments = rows.Select((r, i) => (r, i)).Where(t => t.r.Contains('╭', StringComparison.Ordinal) && t.r.Contains("Comment", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, comments.Count);
        Assert.Equal(3, CommentStatusRows(rows, comments[0].i));
        Assert.InRange(CommentStatusRows(rows, comments[1].i), 1, 2);
        Assert.InRange(StatusRows(rows, "Accepted answer"), 1, 2);
        Assert.InRange(StatusRows(rows, "Question"), 1, 2);

        var unread = _fixture.Post("01UNREAD", "question", "Unread", "Body.");
        var unreadRows = await ThreadRows([new Passage(unread.Post, SignatureCheck.Unreachable(unread.Post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))))], 80, ct);
        Assert.InRange(StatusRows(unreadRows, "Question"), 1, 2);

        // (iv) a verified reply under a parent id the store does not issue (400 characters): the shape sentence makes it three rows too.
        var longId = new string('x', 400);
        var longRoot = _fixture.Post(longId, "question", "Root question", "Root body.", serverTs: "2026-12-10T10:00:00Z");
        var reply = _fixture.Post("01J0CCCCCCCCCCCCCCCCCCCCCC", "comment", "c", "A verified reply.", parent: longId, serverTs: "2026-12-10T12:00:00Z");
        var replyRows = await ThreadRows([longRoot, reply], 80, ct);
        var replyAt = replyRows.FindIndex(r => r.Contains('╭', StringComparison.Ordinal) && r.Contains("Comment", StringComparison.Ordinal));
        Assert.Equal(3, CommentStatusRows(replyRows, replyAt));
    }

    /// <summary>The neighbour of the known limit (raw/pr3b-fix-status-shape-id.txt): at 100 columns the same verified reply under a 400-character parent takes two status rows (R10.121 holds there).</summary>
    [Fact]
    public async Task BDL12_At100AVerifiedReplyUnderANonStoreParentTakesTwoStatusRows()
    {
        var longId = new string('x', 400);
        var longRoot = _fixture.Post(longId, "question", "Root question", "Root body.", serverTs: "2026-12-10T10:00:00Z");
        var reply = _fixture.Post("01J0CCCCCCCCCCCCCCCCCCCCCC", "comment", "c", "A verified reply.", parent: longId, serverTs: "2026-12-10T12:00:00Z");
        var rows = await ThreadRows([longRoot, reply], 100, TestContext.Current.CancellationToken);
        var at = rows.FindIndex(r => r.Contains('╭', StringComparison.Ordinal) && r.Contains("Comment", StringComparison.Ordinal));
        Assert.Equal(2, CommentStatusRows(rows, at));
    }

    [Fact]
    public async Task BDL12_ACardThatStartsAtTheBottomOfTheWindowShowsEightRowsOfItsContentOrNone()
    {
        var ct = TestContext.Current.CancellationToken;
        var tall = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"questionline{i:D2} text"));
        var question = _fixture.Post("01ROOT", "question", "Long question", tall, serverTs: "2026-12-10T10:00:00Z");
        var answer = _fixture.Post("01LAST", "answer", "a", string.Join("\n", Enumerable.Range(1, 12).Select(i => $"answerline{i:D2} text")), parent: "01ROOT", serverTs: "2026-12-10T11:00:00Z");
        var size = new ScreenSize(100, 36);
        var app = await BoardProbeFixture.ThreadAppAsync([question], [question, answer], size, ct);

        var shown = new List<int>();
        for (var step = 0; step < 80; step++)
        {
            var count = BoardProbeFixture.Rows(app.Grid(size)).Count(r => r.Contains("answerline", StringComparison.Ordinal));
            shown.Add(count);
            app.Interpret(new ConsoleKeyInfo('j', ConsoleKey.J, false, false, false), size);
        }

        // At every scroll position the last card shows none of its rows or at least eight (it has twelve); it is never a header over one row or two.
        Assert.All(shown, count => Assert.True(count == 0 || count >= 8, $"{count} rows of the last card shown"));
        Assert.Contains(0, shown);
        Assert.Contains(12, shown);
    }

    [Fact]
    public async Task BDL12_TheKeyClauseIsTheKeySetsWordAndNeverActiveWhereItStatedNoneOrWasNotRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var none = _fixture.Post("01NONE", "question", "No status", "Body.", keyStatesNone: true);
        var unread = _fixture.Post("01UNREAD", "answer", "x", "Body.", parent: "01NONE", serverTs: "2026-12-10T13:00:00Z");
        unread = new Passage(unread.Post, SignatureCheck.Unreachable(unread.Post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));
        var size = new ScreenSize(120, 80);
        var app = await BoardProbeFixture.ThreadAppAsync([none], [none, unread], size, ct);
        var flat = Flat(BoardProbeFixture.Rows(app.Grid(size)));

        Assert.Contains("key states no status (the Forum's word), log", flat, StringComparison.Ordinal);
        Assert.Contains("key not read (the Forum's word), log", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("key active", flat, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BDL12_ACardCutByTheWindowPinsItsStatusAndShowsEightRowsOfContentOrNone_AndAShortCardIsDrawnWhole()
    {
        var ct = TestContext.Current.CancellationToken;
        var tall = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"bodyline{i:D2} text of the body"));
        var post = _fixture.Post("01ROOT", "question", "Long question", tall);
        var short1 = _fixture.Post("01SHORT", "answer", "s", "Short answer.", parent: "01ROOT", serverTs: "2026-12-10T11:00:00Z");
        var size = new ScreenSize(120, 40);
        var app = await BoardProbeFixture.ThreadAppAsync([post], [post, short1], new ScreenSize(120, 200), ct);

        // Whole: the short card is drawn complete when the window reaches it, however few rows it has.
        for (var i = 0; i < 60; i++) app.Interpret(new ConsoleKeyInfo('j', ConsoleKey.J, false, false, false), size);
        var rows = BoardProbeFixture.Rows(app.Grid(size)).ToList();
        Assert.Contains(rows, r => r.Contains("Short answer.", StringComparison.Ordinal));

        // Cut: scrolled into the long card, its status and a continued mark are pinned in at most three rows, and at least eight content rows show.
        var cut = await BoardProbeFixture.ThreadAppAsync([post], [post, short1], size, ct);
        for (var i = 0; i < 12; i++) cut.Interpret(new ConsoleKeyInfo('j', ConsoleKey.J, false, false, false), size);
        var cutRows = BoardProbeFixture.Rows(cut.Grid(size)).ToList();
        var firstContent = cutRows.FindIndex(r => r.Contains("bodyline", StringComparison.Ordinal));
        var title = cutRows.FindIndex(r => r.Contains('╭', StringComparison.Ordinal) && r.Contains("Question", StringComparison.Ordinal));
        Assert.True(title >= 0 && firstContent > title, "the cut card's header is not pinned");
        Assert.InRange(firstContent - title - 1, 1, 3);
        Assert.True(cutRows.Count(r => r.Contains("bodyline", StringComparison.Ordinal)) >= 8);
    }
}
