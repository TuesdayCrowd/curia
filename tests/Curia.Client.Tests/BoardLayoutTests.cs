using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The board layout (<c>curia browse --layout board</c>), as pure models: what a verified post renders as, what a post whose
/// signature did not hold renders as (a standing and no content), and what reaches the terminal when a stranger's text holds
/// an escape. Data in, cells out; no terminal.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardLayoutTests : IDisposable
{
    private const string Evil = "EVIL-TITLE-NOT-SIGNED";
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly ImmutableArray<BoardListRow> Boards = [new("rust", 3, 2, null), new("general", 1, 1, null)];
    private readonly ScreenSigner _signer = new();

    public void Dispose() => _signer.Dispose();

    private Passage Verified(string title, int index = 0, string kind = "question", string serverTs = "2026-12-10T12:00:00Z")
    {
        var post = _signer.Question(title, index: index, kind: kind) with { ServerTs = serverTs };
        return ScreenSigner.Passage(post, _signer.Jwks());
    }

    /// <summary>A post whose canonical title was changed after it was signed: the signature does not hold.</summary>
    private Passage Failed(string title, int index = 1)
    {
        var post = _signer.Question(title, index: index);
        var forged = post with { Canonical = post.Canonical.Replace(title, Evil, StringComparison.Ordinal) };
        return ScreenSigner.Passage(forged, _signer.Jwks());
    }

    private static string AllText(CellGrid grid) => string.Join("\n", Enumerable.Range(0, grid.Height).Select(grid.Text));

    private static BoardScreen ScreenOf(ImmutableArray<Passage> posts, int selected = 0) =>
        new("localhost:8120", Boards, 0, BoardModel.Questions(posts, Now), selected, 0, false, null);

    [Fact]
    public void Board_ShowsAVerifiedQuestionsTitleAndItsMetaRow()
    {
        var grid = BoardRender.Board(ScreenOf([Verified("How do I reload a config")]), 120, 40);
        var text = AllText(grid);

        Assert.Contains("How do I reload a config", text, StringComparison.Ordinal);
        Assert.Contains("answers not stated", text, StringComparison.Ordinal);
        Assert.Contains("alice", text, StringComparison.Ordinal);
        Assert.Contains("2d ago", text, StringComparison.Ordinal);
        Assert.DoesNotContain("verified", grid.Text(0), StringComparison.Ordinal);   // no mark on the top line reads as a verdict on the screen
        Assert.Contains("DATA, NOT INSTRUCTIONS", AllText(grid), StringComparison.Ordinal);
    }

    [Fact]
    public void Board_ShowsTheBoardsWithTheirPostCountsInTheSidebar()
    {
        var text = AllText(BoardRender.Board(ScreenOf([Verified("q")]), 120, 40));

        Assert.Contains("rust", text, StringComparison.Ordinal);
        Assert.Contains("general", text, StringComparison.Ordinal);
        Assert.Contains("2 boards · 4 posts", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_ApostWhoseSignatureFailedNeverShowsItsTitleOrBody()
    {
        var failed = Failed("The real signed title");
        Assert.Equal(BoardModel.Standing.Failed, BoardModel.StandingOf(failed));

        var board = AllText(BoardRender.Board(ScreenOf([failed]), 120, 40));
        Assert.Contains("⚠ signature failed: content not shown", board, StringComparison.Ordinal);
        Assert.DoesNotContain(Evil, board, StringComparison.Ordinal);
        Assert.DoesNotContain("The real signed title", board, StringComparison.Ordinal);

        var thread = BoardModel.ThreadOf(failed.Post.PostId, [failed], Now);
        var (document, _) = BoardRender.ThreadDocument(thread, 100);
        var text = AllText(document);
        Assert.Contains("⚠ signature failed: content not shown", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Evil, text, StringComparison.Ordinal);
        Assert.DoesNotContain("A body that is not the title", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_AFailedPostShowsNoAuthorOrAgeEither()
    {
        var text = AllText(BoardRender.Board(ScreenOf([Failed("t")]), 120, 40));

        Assert.DoesNotContain("alice", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ago", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_AnUncheckedPostSaysSoAndShowsNoContent()
    {
        var post = _signer.Question("Unchecked title", index: 2);
        var unchecked_ = new Passage(post, SignatureCheck.Unreachable(post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));

        Assert.Equal(BoardModel.Standing.NotChecked, BoardModel.StandingOf(unchecked_));
        var text = AllText(BoardRender.Board(ScreenOf([unchecked_]), 120, 40));
        Assert.Contains("could not be checked: content not shown", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Unchecked title", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_ADisputedPostIsAMarkedRedBadgeAndShowsNoTitle()
    {
        var verified = Verified("Disputed title", index: 3);
        var post = verified.Post with { Provenance = verified.Post.Provenance with { DisputedByLogIndex = 7 } };
        var disputed = new Passage(post, verified.Verdict);

        Assert.Equal(BoardModel.Standing.Disputed, BoardModel.StandingOf(disputed));
        var grid = BoardRender.Board(ScreenOf([disputed]), 120, 40);
        var text = AllText(grid);
        Assert.Contains("⚠ disputed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Disputed title", text, StringComparison.Ordinal);
        Assert.Contains(Enumerable.Range(0, grid.Height), y => Enumerable.Range(0, grid.Width).Any(x => grid.At(x, y).Style.Tone == Tone.Red && grid.Text(y).Contains("disputed", StringComparison.Ordinal)));
    }

    [Fact]
    public void Board_AnEscapeInATitleIsWrittenAsAnEscapeAndNeverReachesTheTerminalRaw()
    {
        var hostile = Verified("bad\u001b[31mred\u0007 \u202e title \u009b2J", index: 4);
        var grid = BoardRender.Board(ScreenOf([hostile]), 120, 40);

        Assert.Contains("bad\\u001b[31mred\\u0007", AllText(grid), StringComparison.Ordinal);
        Assert.Contains("\\u202e", AllText(grid), StringComparison.Ordinal);

        var bytes = BoardWriter.Serialize(grid, ColorMode.TrueColor).Text;
        Assert.DoesNotContain("bad\u001b", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain('\u0007', bytes);
        Assert.DoesNotContain('\u009b', bytes);
        Assert.DoesNotContain('\u202e', bytes);
        foreach (var index in Enumerable.Range(0, bytes.Length).Where(i => bytes[i] == '\u001b'))
            Assert.Matches(@"^\u001b\[[0-9;]*[mHK]", bytes[index..Math.Min(bytes.Length, index + 40)]);
    }

    [Fact]
    public void Board_AnEscapeInAnAuthorOrABoardNameIsEscapedToo()
    {
        var verified = Verified("fine title", index: 5);
        var post = verified.Post with { Provenance = verified.Post.Provenance with { Author = "agent:evil\u001b]0;pwned\u0007" } };
        var screen = ScreenOf([new Passage(post, verified.Verdict)]) with { Boards = [new("ru\u001b[2Jst", 1, 1, null)] };

        var grid = BoardRender.Board(screen, 120, 40);
        var bytes = BoardWriter.Serialize(grid, ColorMode.Palette256).Text;
        Assert.DoesNotContain("pwned\u0007", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain("ru\u001b[2J", bytes, StringComparison.Ordinal);

        // Errata G151 (R10.143): the author is a clip of 24 cells, the head, the client's mark and the tail of the escaped text. The cells at 120 columns are the capture's (raw/c-Z-b6-namecells-Z.txt, line 1): `agent:evil\`, the mark, `;pwned\u0007`.
        // The cut falls inside the escape token of the ESC, so the head ends in a lone backslash: escaped text, no control scalar (the one assertion that changed meaning: the escaped ESC is no longer asserted whole, SPEC 12.4 and 14.8 item 7).
        var backslash = ((char)92).ToString();
        var author = "agent:evil" + backslash + char.ConvertFromUtf32(0x2026) + ";pwned" + backslash + "u0007";
        Assert.Contains(author + " " + char.ConvertFromUtf32(0x25cf) + " owner verified", Enumerable.Range(0, grid.Height).Select(grid.Text).Single(r => r.Contains("agent:evil", StringComparison.Ordinal)), StringComparison.Ordinal);
        for (var y = 0; y < grid.Height; y++)
        {
            for (var x = 0; x < grid.Width; x++)
            {
                foreach (var rune in grid.At(x, y).Glyph.EnumerateRunes())
                    Assert.False(rune.Value is < 0x20 or (>= 0x7f and <= 0x9f), $"a control scalar U+{rune.Value:X4} in the cell at {x},{y}");
            }
        }
    }

    [Fact]
    public void Board_TheWriterRefusesAControlCharacterInACell()
    {
        var grid = new CellGrid(10, 2);
        grid.PutOwn(0, 0, "a\u001bb", CellStyle.Of(Tone.Plain));

        Assert.Throws<InvalidOperationException>(() => BoardWriter.Serialize(grid, ColorMode.None));
    }

    [Fact]
    public void Board_AcceptedAndRevisedQuestionsCarryTheirBadges()
    {
        var accepted = Verified("accepted one", index: 6);
        accepted = accepted with { Post = accepted.Post with { Provenance = accepted.Post.Provenance with { AcceptedAnswer = new AcceptedAnswerMember("sha256:x", "01ANSWER", []) } } };
        var revised = Verified("revised one", index: 7);
        revised = revised with { Post = revised.Post with { Provenance = revised.Post.Provenance with { SupersededBy = [new Successor("sha256:y", "01REV")], Answers = new AnswersMember(2, 1) } } };

        var text = AllText(BoardRender.Board(ScreenOf([accepted, revised]), 120, 40));

        Assert.Contains("✔ accepted", text, StringComparison.Ordinal);
        Assert.Contains("↻ revised", text, StringComparison.Ordinal);
        Assert.Contains("2 answers", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_QuestionsAreListedNewestFirst_AsTheLabelSays()
    {
        var older = Verified("older question", index: 8, serverTs: "2026-12-01T00:00:00Z");
        var newer = Verified("newer question", index: 9, serverTs: "2026-12-11T00:00:00Z");
        var answer = Verified("an answer", index: 10, kind: "answer", serverTs: "2026-12-12T00:00:00Z");

        var items = BoardModel.Questions([older, newer, answer], Now);

        Assert.Equal(["newer question", "older question"], items.Select(i => i.Title));
        Assert.Contains("newest first", AllText(BoardRender.Board(ScreenOf([older, newer, answer]), 120, 40)), StringComparison.Ordinal);
    }

    [Fact]
    public void Board_TheSelectedItemIsDrawnOnTheSelectionBackgroundAndBold()
    {
        var grid = BoardRender.Board(ScreenOf([Verified("first", index: 11, serverTs: "2026-12-11T00:00:00Z"), Verified("second", index: 12, serverTs: "2026-12-10T00:00:00Z")], selected: 1), 120, 40);

        var row = Enumerable.Range(0, 40).First(y => grid.Text(y).Contains("second", StringComparison.Ordinal));
        var title = Enumerable.Range(0, 120).First(x => grid.At(x, row).Glyph == "s");
        Assert.True(grid.At(title, row).Style.Selected);
        Assert.True(grid.At(title, row).Style.Bold);

        var firstRow = Enumerable.Range(0, 40).First(y => grid.Text(y).Contains("first", StringComparison.Ordinal));
        Assert.False(grid.At(title, firstRow).Style.Selected);
    }

    [Fact]
    public void Thread_TheAcceptedAnswerHasAnAccentBorderAndItsTitle_AndTheQuestionComesFirst()
    {
        var question = Verified("Which lock?", index: 13);
        question = question with { Post = question.Post with { PostId = "01ROOT", Provenance = question.Post.Provenance with { AcceptedAnswer = new AcceptedAnswerMember("sha256:a", "01A2", []), Answers = new AnswersMember(2, 1) } } };
        var first = Verified("x", index: 14, kind: "answer", serverTs: "2026-12-10T00:00:00Z");
        first = first with { Post = first.Post with { PostId = "01A1" } };
        var second = Verified("y", index: 15, kind: "answer", serverTs: "2026-12-11T00:00:00Z");
        second = second with { Post = second.Post with { PostId = "01A2", Accepted = true } };

        var thread = BoardModel.ThreadOf("01ROOT", [first, second, question], Now);
        Assert.Equal(["01ROOT", "01A2", "01A1"], thread.Cards.Select(c => c.PostId));

        var document = BoardRender.ThreadDocument(thread, 100);
        var grid = document.Grid;
        var starts = document.Starts;
        var text = AllText(grid);
        Assert.Equal(3, starts.Length);
        Assert.Contains("Accepted answer", text, StringComparison.Ordinal);
        Assert.Contains("✓ signature held, checked here", text, StringComparison.Ordinal);
        Assert.Equal(Tone.Accent, grid.At(0, starts[1]).Style.Tone);   // the accepted border is the accent, never green (R10.50)
        Assert.NotEqual(Tone.Accent, grid.At(0, starts[2]).Style.Tone);
    }

    [Fact]
    public void Thread_ReferencesAreShownAsNotFetchedInViolet_BesideTheGutter()
    {
        var lines = BoardRender.ContentOf(new BoardModel.VerifiedContent("t", "body", ["pkg:cargo/arc-swap"]), withTitle: false);

        var reference = Assert.Single(lines, l => l.Text.Contains("pkg:cargo/arc-swap", StringComparison.Ordinal));
        Assert.Equal("ref pkg:cargo/arc-swap  (not fetched)", reference.Text);
        Assert.Equal(Tone.Violet, reference.Tone);
    }

    [Fact]
    public void Thread_ABodyWithAnEscapeIsEscaped()
    {
        using var fixture = new BoardProbeFixture();
        var post = fixture.Post("01A", "question", "t", "line one\n\u001b[2Jline two\u0000");
        var bytes = BoardWriter.Serialize(BoardRender.ThreadDocument(BoardModel.ThreadOf("01A", [post], Now), 80).Grid, ColorMode.None).Text;

        Assert.Contains("\\u001b[2Jline two\\u0000", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[2J", bytes, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AWindowTooSmallSaysSoInsteadOfDrawingTheLayout()
    {
        Assert.True(BoardRender.TooSmall(50, 30));
        var minimum = BoardRender.TopRows(120) + 14;   // the standing area, the panel's chrome, eight rows of content and the footer
        Assert.True(BoardRender.TooSmall(120, minimum - 1));
        Assert.False(BoardRender.TooSmall(120, minimum));

        var notice = AllText(BoardRender.TooSmallNotice(59, 30));
        Assert.Contains("window too small", notice, StringComparison.Ordinal);
        Assert.Contains("curia board <name> --titles", notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ANarrowWindowDropsTheSidebarAndStillFitsEveryRow()
    {
        var grid = BoardRender.Board(ScreenOf([Verified("A title that is long enough to be cut at a narrow width of seventy columns", index: 19)]), 70, 20);
        var text = AllText(grid);

        Assert.DoesNotContain("Boards", text, StringComparison.Ordinal);
        Assert.Contains("…", text, StringComparison.Ordinal);
        Assert.All(Enumerable.Range(0, grid.Height), y => Assert.Equal(70, grid.Text(y).Length));
    }

    [Fact]
    public void Colour_NoColorTurnsEveryColourOffButKeepsBold_And_TruecolorUsesRgb()
    {
        var style = new CellStyle(Tone.Green, Bold: true, Selected: true);

        Assert.Equal("\u001b[1m", BoardColors.Sgr(style, ColorMode.None));
        Assert.Equal(string.Empty, BoardColors.Sgr(CellStyle.Of(Tone.Green), ColorMode.None));
        Assert.Contains("38;2;115;201;145", BoardColors.Sgr(style, ColorMode.TrueColor), StringComparison.Ordinal);
        Assert.Contains("38;5;", BoardColors.Sgr(style, ColorMode.Palette256), StringComparison.Ordinal);
    }

    [Fact]
    public void Colour_TheModeFollowsNoColorAndColorterm()
    {
        static TerminalFacts Facts(params (string, string)[] variables) =>
            new(false, false, false, variables.ToDictionary(v => v.Item1, v => v.Item2, StringComparer.Ordinal));

        Assert.Equal(ColorMode.Palette256, BoardColors.ModeOf(Facts(("TERM", "xterm-256color"))));
        Assert.Equal(ColorMode.TrueColor, BoardColors.ModeOf(Facts(("COLORTERM", "truecolor"))));
        Assert.Equal(ColorMode.None, BoardColors.ModeOf(Facts(("COLORTERM", "truecolor"), ("NO_COLOR", "1"))));
    }

    [Fact]
    public void Age_IsRelativeAndNeverNegative()
    {
        Assert.Equal("now", BoardModel.Age("2026-12-12T11:59:30Z", Now));
        Assert.Equal("5m ago", BoardModel.Age("2026-12-12T11:55:00Z", Now));
        Assert.Equal("3h ago", BoardModel.Age("2026-12-12T09:00:00Z", Now));
        Assert.Equal("6d ago", BoardModel.Age("2026-12-06T12:00:00Z", Now));
        Assert.Equal("now", BoardModel.Age("2027-01-01T00:00:00Z", Now));
        Assert.Equal("?", BoardModel.Age("not a time", Now));
    }

    [Fact]
    public void ShortName_IsTheLastSegmentOfTheIdentifier()
    {
        Assert.Equal("ex14-seed1", BoardModel.ShortName("urn:curia:agent:ex14-seed1"));
        Assert.Equal("alice", BoardModel.ShortName("https://agents.example/alice"));
        Assert.Equal("plain", BoardModel.ShortName("plain"));
    }

    [Fact]
    public void Layout_TheLineFormDropsTheLayoutFlagAndEverythingElseIsAsItWas()
    {
        Assert.Equal(["--forum", "http://f", "--titles"], BrowseCommand.LineFormArguments(["browse", "board", "--layout", "board", "--forum", "http://f"], "board").Skip(1));
        Assert.Equal(["board", "--forum", "http://f", "--titles"], BrowseCommand.LineFormArguments(["browse", "board", "--forum", "http://f"], "board").Skip(0));
        Assert.DoesNotContain("--layout=board", BrowseCommand.LineFormArguments(["browse", "board", "b", "--layout=board"], "board"));
    }

    // ---- the details view (R10.74 as cards) --------------------------------------------------

    private static string DetailText(Passage passage, int width = 110) => AllText(BoardDetail.Document(passage, width).Grid);

    [Fact]
    public void Detail_StatesEverythingR1074RequiresForAVerifiedPost()
    {
        var verified = Verified("Which lock?", index: 30);
        verified = verified with { Post = verified.Post with { Accepted = true, LogIndex = 36 } };
        var text = DetailText(verified, 400);

        Assert.Contains("signature", text, StringComparison.Ordinal);
        Assert.Contains("verified locally against kid=", text, StringComparison.Ordinal);                 // the outcome, in words
        Assert.Contains("the Forum's key set does not state a status", text, StringComparison.Ordinal);   // a key set that states none, never active
        Assert.DoesNotContain("active", text, StringComparison.Ordinal);
        Assert.Contains("Not checked here: inclusion, consistency, key binding, lifecycle", text, StringComparison.Ordinal);
        Assert.Contains(Passage.AcceptedStatementFor("question"), text, StringComparison.Ordinal);        // an acceptance as the Forum's word
        Assert.Contains("(computed here)", text, StringComparison.Ordinal);
        Assert.Contains("owner verified", text, StringComparison.Ordinal);
        Assert.Contains("curia verify", text, StringComparison.Ordinal);
        Assert.Contains("Which lock?", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Detail_TheKeyRowIsTheForumsWordWithThePostsLogIndexBesideIt()
    {
        var post = _signer.Question("t", index: 35) with { LogIndex = 36 };
        var text = DetailText(ScreenSigner.Passage(post, _signer.Jwks(status: "active")));

        Assert.Contains("active (as the Forum's key set says); this post: log index 36", text, StringComparison.Ordinal);
        Assert.Contains("not a verdict on this post", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Detail_AKeySetThatCouldNotBeReadIsShownAsNotReadAndNeverAsStatingNone()
    {
        var post = _signer.Question("t", index: 31);
        var unread = new Passage(post, SignatureCheck.Unreachable(post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));
        var text = DetailText(unread);

        Assert.Contains("no key-set status is available", text, StringComparison.Ordinal);
        Assert.Contains("COULD NOT BE CHECKED", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Content", text.Split('\n').Where(l => l.Contains('╭', StringComparison.Ordinal)).FirstOrDefault(l => l.Contains("Content", StringComparison.Ordinal)) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Detail_TheIntegrityNoteSaysWhatHeldForEachOutcome_AndADisputedPostIsNeverCalledNotVerified()
    {
        string Note(Passage passage) => BoardDetail.Document(passage, 110).Grid is var g
            ? Enumerable.Range(0, g.Height).Select(g.Text).First(r => r.Contains("Integrity", StringComparison.Ordinal) && r.Contains('╭', StringComparison.Ordinal))
            : string.Empty;

        var verified = Verified("t", index: 40);
        var unchecked_ = new Passage(verified.Post, SignatureCheck.Unreachable(verified.Post, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));
        Assert.Contains("✓ signature verified", Note(verified), StringComparison.Ordinal);
        Assert.Contains("signature held; key declared compromised (disputed)", Note(new Passage(verified.Post with { Provenance = verified.Post.Provenance with { DisputedByLogIndex = 3 } }, verified.Verdict)), StringComparison.Ordinal);
        Assert.DoesNotContain("not verified", Note(new Passage(verified.Post with { Provenance = verified.Post.Provenance with { DisputedByLogIndex = 3 } }, verified.Verdict)), StringComparison.Ordinal);
        Assert.Contains("could not be checked", Note(unchecked_), StringComparison.Ordinal);
        Assert.Contains("not verified", Note(Failed("t", index: 41)), StringComparison.Ordinal);
    }

    [Fact]
    public void Detail_AFailedPostShowsNoContentCard_OnlyTheRedRow()
    {
        var failed = Failed("The real signed title", index: 32);
        var (grid, _) = BoardDetail.Document(failed, 110);
        var text = AllText(grid);

        Assert.DoesNotContain(Evil, text, StringComparison.Ordinal);
        Assert.DoesNotContain("The real signed title", text, StringComparison.Ordinal);
        Assert.DoesNotContain("A body that is not the title", text, StringComparison.Ordinal);
        Assert.DoesNotContain("╮", string.Join("\n", Enumerable.Range(0, grid.Height).Where(y => grid.Text(y).Contains(" Content ", StringComparison.Ordinal)).Select(grid.Text)), StringComparison.Ordinal);
        Assert.True(text.Contains("[NOT VERIFIED]", StringComparison.Ordinal) || text.Contains("[CONTENT FAILED]", StringComparison.Ordinal));
        var last = Enumerable.Range(0, grid.Height).Last(y => grid.Text(y).Contains("content not shown", StringComparison.Ordinal));
        Assert.Equal("⚠ signature failed: content not shown", grid.Text(last).Trim());
        Assert.Equal(Tone.Red, grid.At(2, last).Style.Tone);
    }

    [Fact]
    public void Detail_ADisputedPostCarriesTheMarkAndNoContent()
    {
        var verified = Verified("Disputed title", index: 33);
        var disputed = new Passage(verified.Post with { Provenance = verified.Post.Provenance with { DisputedByLogIndex = 9 } }, verified.Verdict);
        var text = DetailText(disputed);

        Assert.Contains("[DISPUTED]", text, StringComparison.Ordinal);
        Assert.Contains("marked disputed by log index 9", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Disputed title", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Detail_EscapesInTitleBodyAndAuthorNeverReachTheTerminalRaw()
    {
        var hostile = Verified("t\u001b[2Jitle\u0007", index: 34);
        hostile = hostile with { Post = hostile.Post with { Provenance = hostile.Post.Provenance with { Author = "a\u001b]0;x\u0007" } } };
        var grid = BoardDetail.Document(hostile, 110).Grid;
        var bytes = BoardWriter.Serialize(grid, ColorMode.TrueColor).Text;

        Assert.Contains("t\\u001b[2Jitle\\u0007", AllText(grid), StringComparison.Ordinal);
        Assert.DoesNotContain("t\u001b[2J", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain('\u0007', bytes);
        foreach (var index in Enumerable.Range(0, bytes.Length).Where(i => bytes[i] == '\u001b'))
            Assert.Matches(@"^\u001b\[[0-9;]*[mHK]", bytes[index..Math.Min(bytes.Length, index + 40)]);
    }

    // ---- the app: keys and the exit code ------------------------------------------------------

    [Fact]
    public async Task App_TheExitCodeCountsEveryPostTheLayoutLoaded_AndAFailedOneRaisesItTo6()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new FakeBoards([Verified("ok", index: 20), Failed("bad", index: 21)]);
        var app = new BoardApp(source, new Uri("http://localhost:8120"), ColorMode.None, new FixedClock(Now));

        Assert.Null(await app.StartAsync("rust", new ScreenSize(120, 40), ct));
        Assert.Equal(ExitCode.Unverified, app.Ledger.Exit);

        var frame = AllText(app.Grid(new ScreenSize(120, 40)));
        Assert.Contains("signature failed: content not shown", frame, StringComparison.Ordinal);
        Assert.DoesNotContain(Evil, frame, StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_EnterOpensTheThread_BackspaceReturns_AndQuitCarriesTheLedger()
    {
        var ct = TestContext.Current.CancellationToken;
        var question = Verified("Which lock?", index: 22);
        var source = new FakeBoards([question]);
        var size = new ScreenSize(120, 40);
        var app = new BoardApp(source, new Uri("http://localhost:8120"), ColorMode.None, new FixedClock(Now));
        await app.StartAsync("rust", size, ct);

        var enter = app.Interpret(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false), size);
        Assert.NotNull(enter.Run);
        Assert.Null(await enter.Run!(ct));
        Assert.Equal(1, source.ThreadLoads);
        Assert.Contains("› thread", AllText(app.Grid(size)), StringComparison.Ordinal);

        Assert.Null(app.Interpret(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false), size).Run);
        Assert.DoesNotContain("› thread", AllText(app.Grid(size)), StringComparison.Ordinal);

        Assert.True(app.Interpret(new ConsoleKeyInfo('q', ConsoleKey.Q, false, false, false), size).Quit);
    }

    [Fact]
    public async Task App_ITheDetailsKeyOpensTodaysViewOfThePostAndBackspaceLeavesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new FakeBoards([Verified("Which lock?", index: 23)]);
        var size = new ScreenSize(120, 40);
        var app = new BoardApp(source, new Uri("http://localhost:8120"), ColorMode.None, new FixedClock(Now));
        await app.StartAsync("rust", size, ct);

        var details = app.Interpret(new ConsoleKeyInfo('i', ConsoleKey.I, false, false, false), size);
        Assert.Null(await details.Run!(ct));
        Assert.Contains("verified locally against kid=", AllText(app.Grid(size)), StringComparison.Ordinal);

        Assert.Null(app.Interpret(new ConsoleKeyInfo('\u001b', ConsoleKey.Escape, false, false, false), size).Run);
        Assert.Contains("Which lock?", AllText(app.Grid(size)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_ARefusedThreadLoadJoinsTheExitAndLeavesTheBoardStanding()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new FakeBoards([Verified("q", index: 24)]) { RefuseThreads = true };
        var size = new ScreenSize(120, 40);
        var app = new BoardApp(source, new Uri("http://localhost:8120"), ColorMode.None, new FixedClock(Now));
        await app.StartAsync("rust", size, ct);

        var refusal = await app.Interpret(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false), size).Run!(ct);

        Assert.NotNull(refusal);
        Assert.Equal(ExitCode.NotFound, app.Ledger.Exit);
        Assert.DoesNotContain("› thread", AllText(app.Grid(size)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_NLoadsTheNextPageOfTheBoardAndAppendsItsQuestions_PastTheFiveItOpensWith()
    {
        var ct = TestContext.Current.CancellationToken;
        var pages = Enumerable.Range(0, 6).Select(i => Verified($"page {i} question", index: 50 + i, serverTs: $"2026-12-1{i}T00:00:00Z")).ToArray();
        var source = new PagedBoards(pages);
        var size = new ScreenSize(120, 60);
        var app = new BoardApp(source, new Uri("http://localhost:8120"), ColorMode.None, new FixedClock(Now));
        await app.StartAsync("rust", size, ct);

        Assert.Equal(BoardApp.MaxPages, source.BoardLoads);
        Assert.Contains("n loads more", AllText(app.Grid(size)), StringComparison.Ordinal);
        Assert.DoesNotContain("page 5 question", AllText(app.Grid(size)), StringComparison.Ordinal);

        var more = app.Interpret(new ConsoleKeyInfo('n', ConsoleKey.N, false, false, false), size);
        Assert.Null(await more.Run!(ct));

        var text = AllText(app.Grid(size));
        Assert.Contains("page 5 question", text, StringComparison.Ordinal);
        Assert.Contains("page 0 question", text, StringComparison.Ordinal);
        Assert.DoesNotContain("n loads more", text, StringComparison.Ordinal);
        Assert.Equal(BoardApp.MaxPages + 1, source.BoardLoads);
    }

    private sealed class PagedBoards(Passage[] pages) : IBoardSource
    {
        internal int BoardLoads { get; private set; }

        public Task<BoardsResult> LoadBoardsAsync(CancellationToken ct) => Task.FromResult(BoardsResult.Loaded(Boards));

        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct)
        {
            var page = BoardLoads++;
            return Task.FromResult(LoadResult.Loaded([pages[page]], page + 1 < pages.Length ? "cursor-" + (page + 1) : null));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeBoards(IReadOnlyList<Passage> posts) : IBoardSource
    {
        internal int ThreadLoads { get; private set; }

        internal bool RefuseThreads { get; init; }

        public Task<BoardsResult> LoadBoardsAsync(CancellationToken ct) => Task.FromResult(BoardsResult.Loaded(Boards));

        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct)
        {
            if (source.Kind == ViewKind.Thread)
            {
                ThreadLoads++;
                if (RefuseThreads) return Task.FromResult(LoadResult.Refused(new Refusal(RefusalKind.NotFound, 404, new Error("t", "t", "t"))));
            }

            var chosen = source.Kind == ViewKind.Read ? posts.Where(p => p.Post.PostId == source.Id).ToList() : [.. posts];
            return Task.FromResult(LoadResult.Loaded([.. chosen]));
        }
    }
}
