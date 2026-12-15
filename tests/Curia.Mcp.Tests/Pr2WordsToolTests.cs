using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// The client words stage after the fifteenth exercise (errata G130) at the adapter: the descriptions carry the errata's sentences, read from the errata and not typed here, and <c>curia-mcp</c> is 0.14.7.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class Pr2WordsToolTests
{
    private static string Fold(string text) => Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();

    [Fact]
    public void PR2_M1_TheSearchDescriptionCarriesTheErratasAuthorSentence()
    {
        Assert.Contains(Fold(PublishedPr2Words.AuthorFilter()), Fold(ToolText.SearchTemplate), StringComparison.Ordinal);
    }

    [Fact]
    public void PR2_M2_TheReviseDescriptionCarriesTheErratasWholeTextSentence()
    {
        Assert.Contains(Fold(PublishedPr2Words.WholeText()), Fold(ToolText.ReviseTemplate), StringComparison.Ordinal);
    }

    [Fact]
    public void PR2_M3_TheMineDescriptionsSayCommentsOnThisPost_AndNameTheThreadPointer()
    {
        Assert.Contains("comments on this post", ToolText.MineTemplate, StringComparison.Ordinal);
        Assert.DoesNotContain("(replies)", ToolText.MineTemplate, StringComparison.Ordinal);
        Assert.DoesNotContain("the replies each has", ToolText.MineSentence, StringComparison.Ordinal);
        Assert.Contains("thread of its question", ToolText.MineTemplate, StringComparison.Ordinal);
    }
}
