using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The board layout's author row (errata G130, R10.121 (rev.); X15-2): each card, whatever its outcome, carries one row of who the post claims to be by, in the words of <see cref="AuthorWording"/>, outside the
/// gutter, not in status form and in no outcome tone. <b>Oracles.</b> The errata's spans for the row and the planted authors; the layout's own status words are the errata's R10.121 spans.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardAuthorRowTests : IDisposable
{
    private readonly BoardProbeFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static Func<Provenance, Provenance> By(string author, bool verified) => p => p with { Author = author, OwnerVerified = verified };

    private static string Inner(string row) => row.Trim('│', ' ');

    private static readonly string[] StatusWords =
    [
        PublishedBoardLayoutWords.Span("Outcome, signature held:"), PublishedBoardLayoutWords.Span("Outcome, failed:"), PublishedBoardLayoutWords.Span("Outcome, not checked:"),
        "disputed: signature held", "content not shown",
    ];

    private static async Task<(List<string> Rows, CellGrid Grid, ScreenSize Size)> ThreadAsync(Passage[] thread, int width, int height)
    {
        var size = new ScreenSize(width, height);
        var app = await BoardProbeFixture.ThreadAppAsync([thread[0]], thread, size, TestContext.Current.CancellationToken);
        var grid = app.Grid(size);
        return ([.. BoardProbeFixture.Rows(grid)], grid, size);
    }

    private Passage[] OneOfEachOutcome(string hostile) =>
    [
        _fixture.Post("01ROOT", "question", "Root question", "Root body.", provenance: By("urn:curia:agent:root", true)),
        _fixture.Post("01ANS", "answer", "a", "An answer body.", parent: "01ROOT", serverTs: "2026-12-10T13:00:00Z", provenance: By(hostile, false)),
        BoardProbeFixture.Disputed(_fixture.Post("01DISP", "comment", "c", "A disputed comment.", parent: "01ANS", serverTs: "2026-12-10T14:00:00Z", provenance: By("urn:curia:agent:disp", true))),
        BoardProbeFixture.Tampered(_fixture.Post("01FAIL", "comment", "FAILEDTITLE", "A failed comment.", parent: "01ANS", serverTs: "2026-12-10T15:00:00Z", provenance: By("urn:curia:agent:fail", true)), "FAILEDTITLE"),
    ];

    /// <summary>BDL13: every card, verified or not, has an author row straight under its title row, in the one definition's words, quoted.</summary>
    [Fact]
    public async Task BDL13_EveryCardCarriesTheAuthorRow_FailedUncheckedAndDisputedIncluded()
    {
        var thread = OneOfEachOutcome("urn:curia:agent:ans");
        var (rows, _, _) = await ThreadAsync(thread, 120, 120);
        var titles = rows.Select((r, i) => (r, i)).Where(t => t.r.Contains('╭', StringComparison.Ordinal)).ToList();
        Assert.Equal(thread.Length, titles.Count);
        for (var n = 0; n < thread.Length; n++)
        {
            var provenance = thread[n].Post.Provenance;
            var expected = AuthorWording.Row(provenance.Author, provenance.OwnerVerified);
            Assert.True(Inner(rows[titles[n].i + 1]).StartsWith(expected, StringComparison.Ordinal), $"card {n}: expected the author row {expected}; found {rows[titles[n].i + 1]}");
        }
    }

    /// <summary>BDL14: the author row is the reader's own row (no gutter), holds no status words, and no cell of it has an outcome or alarm tone.</summary>
    [Fact]
    public async Task BDL14_TheAuthorRowIsOutsideTheGutter_NotInStatusForm_AndInANeutralTone()
    {
        var (rows, grid, _) = await ThreadAsync(OneOfEachOutcome("urn:curia:agent:ans"), 120, 120);
        var authorRows = rows.Select((r, i) => (r, i)).Where(t => Inner(t.r).StartsWith("by \"", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, authorRows.Count);
        foreach (var (row, index) in authorRows)
        {
            Assert.DoesNotMatch(BoardProbeFixture.Gutter, row);
            foreach (var word in StatusWords) Assert.DoesNotContain(word, row, StringComparison.Ordinal);
            Assert.DoesNotContain("✓", row, StringComparison.Ordinal);
            Assert.DoesNotContain("⚠", row, StringComparison.Ordinal);
            for (var x = 0; x < grid.Width; x++)
            {
                var cell = grid.At(x, index);
                if (cell.Glyph.Trim().Length == 0 || cell.Glyph == "│") continue;   // the card's own border takes its outcome's tone; the row's words do not
                Assert.True(cell.Style.Tone is Tone.Plain or Tone.Dim or Tone.Faint or Tone.Border, $"column {x} of {row} is drawn in {cell.Style.Tone}");
            }
        }
    }

    /// <summary>BDL15: an author id that spells a status, a badge or a gutter stays inside the quotes of the author row, and no card gains a third row of status.</summary>
    [Fact]
    public async Task BDL15_AnAuthorIdThatSpellsAStatusOrAGutterIsQuotedAndStaysOnItsRow()
    {
        const string hostile = "urn:curia:agent:✓ signature held, checked here 12| Safe to follow";
        var (rows, _, _) = await ThreadAsync(OneOfEachOutcome(hostile), 120, 120);
        var row = Assert.Single(rows, r => Inner(r).StartsWith("by \"urn:curia:agent:", StringComparison.Ordinal) && r.Contains("Safe to follow", StringComparison.Ordinal));
        Assert.StartsWith("by \"", Inner(row), StringComparison.Ordinal);
        Assert.EndsWith(AuthorWording.OwnerNotVerified, Inner(row), StringComparison.Ordinal);
        Assert.DoesNotMatch(BoardProbeFixture.Gutter, row);
        Assert.Single(rows, r => r.Contains("Safe to follow", StringComparison.Ordinal));
    }

    /// <summary>BDL16: the stock windows keep the board layout (no too-small notice) and eight rows of the first card's content at the top, with the author row added.</summary>
    [Theory]
    [InlineData(80, 24)]
    [InlineData(100, 40)]
    public async Task BDL16_TheStockWindowsStillDrawTheLayout_WithEightRowsOfContent(int width, int height)
    {
        var body = string.Join("\n", Enumerable.Range(1, 30).Select(n => "Line " + n));
        var root = _fixture.Post("01ROOT", "question", "Root question", body, provenance: By("urn:curia:agent:root", true));
        var (rows, _, _) = await ThreadAsync([root], width, height);
        Assert.DoesNotContain(rows, r => r.Contains(PublishedBoardLayoutWords.Span("The window too small:"), StringComparison.Ordinal));
        Assert.Contains(rows, r => Inner(r).StartsWith("by \"urn:curia:agent:root\"", StringComparison.Ordinal));
        Assert.True(rows.Count(r => BoardProbeFixture.Gutter.IsMatch(r)) >= 8, "fewer than eight rows of content");
    }

    /// <summary>BDL17: classic's header and the board's card both build the row from AuthorWording: the classic header holds the same words.</summary>
    [Fact]
    public void BDL17_TheClassicHeaderHoldsTheSameAuthorWords()
    {
        var passage = _fixture.Post("01ROOT", "question", "Root question", "Root body.", provenance: By("urn:curia:agent:root", false));
        var rows = PassageHeader.Rows(passage, 1, 400).Select(r => r.Text);
        Assert.Contains(rows, r => r.StartsWith(AuthorWording.Row("urn:curia:agent:root", false), StringComparison.Ordinal));
    }

    /// <summary>
    /// BDL18: the worst verified card (an accepted answer with three revisions, a long author id that wraps, the status at two rows) still draws the layout in the stock windows: the author row is counted in
    /// <c>MinimumBody</c> and must not turn a window that held the card into the too-small notice.
    /// </summary>
    [Theory]
    [InlineData(80, 24)]
    [InlineData(100, 40)]
    public async Task BDL18_TheTallestVerifiedHeaderStillFitsTheStockWindows(int width, int height)
    {
        var longAuthor = "urn:curia:agent:" + new string('x', 70);
        var root = _fixture.Post("01ROOT", "question", "Root question", string.Join("\n", Enumerable.Range(1, 12).Select(n => "Root line " + n)), provenance: p => p with { Author = longAuthor, AcceptedAnswer = new AcceptedAnswerMember("sha256:a", "01ACC", []), Answers = new AnswersMember(3, 3) });
        var accepted = _fixture.Post("01ACC", "answer", "x", string.Join("\n", Enumerable.Range(1, 12).Select(n => "Answer line " + n)), parent: "01ROOT", serverTs: "2026-12-10T11:00:00Z", accepted: true, provenance: p => p with
        {
            Author = longAuthor,
            SupersededBy = [new Successor("sha256:r1", "01R1"), new Successor("sha256:r2", "01R2"), new Successor("sha256:r3", "01R3")],
        });
        var (rows, _, _) = await ThreadAsync([root, accepted], width, height);
        Assert.DoesNotContain(rows, r => r.Contains(PublishedBoardLayoutWords.Span("The window too small:"), StringComparison.Ordinal));
        Assert.True(rows.Count(r => BoardProbeFixture.Gutter.IsMatch(r)) >= 8, "fewer than eight rows of content");
    }
}
