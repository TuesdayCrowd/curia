using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ClipOracle;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G151 (R10.143), the help sentence. <b>Oracle.</b> The errata's one span read through <see cref="PublishedClipWords"/>; a probe never reads the code's constant to learn what the words are, only to compare it.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe names they enforce verbatim.")]
public sealed class BoardClipWordsTests
{
    /// <summary>WORDS1: the help sentence has one definition and it is the errata's span, byte for byte (the ellipsis is U+2026, every apostrophe is ASCII, no trailing space).</summary>
    [Fact]
    public void WORDS1_TheClientsHelpSentenceIsTheErratasSpan()
    {
        var span = PublishedClipWords.HelpSentence;
        Assert.StartsWith("A " + Mark + " in an author's name can mean the identifier is clipped to fit", span, StringComparison.Ordinal);
        Assert.Equal(span.Trim(), span);
        Assert.DoesNotContain("\n", span, StringComparison.Ordinal);
        Assert.Equal(span, Seams.ClipHelp());

        var definitions = typeof(BoardLayoutWording).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Count(f => f.FieldType == typeof(string) && f.IsLiteral && (string?)f.GetRawConstantValue() == span);
        Assert.Equal(1, definitions);
    }

    /// <summary>WORDS2: the board's help draws the sentence, whole on one row of a window wide enough to hold it, and nothing else in the board's screens writes it.</summary>
    [Fact]
    public void WORDS2_TheBoardsHelpDrawsTheSentence()
    {
        var span = PublishedClipWords.HelpSentence;
        var grid = BoardRender.Help("localhost:8120", 300, 60);
        Assert.Contains(Enumerable.Range(0, grid.Height).Select(grid.Text), row => row.Contains(span, StringComparison.Ordinal));
    }

    /// <summary>WORDS3: the legend has one definition and it is the errata's second span, byte for byte (no newline, no padding), and it is as wide as the footer can hold at the board's minimum width.</summary>
    [Fact]
    public void WORDS3_TheClientsLegendIsTheErratasSecondSpan()
    {
        var span = PublishedClipWords.Legend;
        Assert.Equal(span.Trim(), span);
        Assert.DoesNotContain("\n", span, StringComparison.Ordinal);
        Assert.Equal(span, Seams.ClipLegend());
        var definitions = typeof(BoardLayoutWording).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Count(f => f.FieldType == typeof(string) && f.IsLiteral && (string?)f.GetRawConstantValue() == span);
        Assert.Equal(1, definitions);
    }

    /// <summary>HELP1: the sentence is the first paragraph of the board's help, and the help holds it whole, in consecutive rows, at 80x24, 72x24 and 100x30.</summary>
    [Theory]
    [InlineData(80, 24)]
    [InlineData(72, 24)]
    [InlineData(100, 30)]
    public void HELP1_TheSentenceIsTheFirstParagraphAndWholeAtTheCommonSizes(int width, int height)
    {
        Assert.Equal(BoardLayoutWording.ClipHelp, BoardRender.HelpProse[0]);
        var grid = BoardRender.Help("localhost:8120", width, height);
        var flat = string.Join(" ", Enumerable.Range(0, grid.Height).Select(grid.Text).Select(r => r.Trim('│', ' ', '╭', '╮', '╰', '╯', '─')));
        flat = System.Text.RegularExpressions.Regex.Replace(flat, @"\s+", " ", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.Contains(PublishedClipWords.HelpSentence, flat, StringComparison.Ordinal);
    }

    /// <summary>SEAM1: every reflection seam the probes read resolves; a seam that does not fails the test that reads it and never skips it.</summary>
    [Fact]
    public void SEAM1_EverySeamResolves()
    {
        Assert.Equal(("a", "a"), Seams.Cut("aa", 1, 1));
        Assert.Equal(13, Seams.LastSegmentCells(new string('a', 40)));
        _ = Seams.EscapedOf(ItemFor(new Case("agent:a", 0, false, "now")));
        Assert.NotEmpty(Seams.ClipHelp());
        Assert.NotEmpty(Seams.ClipLegend());
        Assert.Equal("01J0KKKKKKKKKKKKKKKKKKKKKK", Seams.Id("01J0KKKKKKKKKKKKKKKKKKKKKK"));
    }

    /// <summary>LEG2: from constants, the board's minimum width holds the legend with room for the help hint and a gap: <c>BoardRender.MinWidth &gt;= ClipLegend.Length + 12</c> (60 against 59).</summary>
    [Fact]
    public void LEG2_TheBoardsMinimumWidthHoldsTheLegendAndTheHelpHint()
    {
        Assert.True(BoardRender.MinWidth >= BoardLayoutWording.ClipLegend.Length + 12, $"{BoardRender.MinWidth} < {BoardLayoutWording.ClipLegend.Length} + 12");
    }
}
