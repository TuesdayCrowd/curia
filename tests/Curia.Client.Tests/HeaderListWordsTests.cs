using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G150 (R10.142), the count clauses' words. <b>Oracle.</b> The errata's three spans read through <see cref="PublishedHeaderListWords"/>; a probe observes the words only on the rows <see cref="PassageHeader.Rows"/> draws and never reads the code's constants.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HeaderListWordsTests
{
    public static TheoryData<int, int, int> CountCells()
    {
        var data = new TheoryData<int, int, int>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var (c, r) in new[] { (2, 1), (5, 0), (0, 7), (300, 300), (1, 500) }) data.Add(width, c, r);
        }

        return data;
    }

    /// <summary>WORDS1: the spans are read from the errata (the joining span is exactly the two characters semicolon and space, so a trimmed copy fails by name), and the count form's H6 is the level and the spans joined, each count an integer.</summary>
    [Theory]
    [MemberData(nameof(CountCells))]
    public void WORDS1_TheCountFormIsTheErratasSpansJoined(int width, int c, int r)
    {
        Assert.Equal("; ", PublishedHeaderListWords.Joining);
        Assert.Equal(2, PublishedHeaderListWords.Joining.Length);
        Assert.Equal("CONTRADICTED by <N> served", PublishedHeaderListWords.ContradictionCount);
        Assert.Equal("reproduced by <M> served", PublishedHeaderListWords.ReproductionCount);

        var level = c > 0 ? "V-" : "V2";
        var expected = "forum says \"" + level + "\""
            + (c > 0 ? PublishedHeaderListWords.Joining + PublishedHeaderListWords.Contradicted(c) : string.Empty)
            + (r > 0 ? PublishedHeaderListWords.Joining + PublishedHeaderListWords.Reproduced(r) : string.Empty);
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, c), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, r), level);
        Assert.Equal(expected, HeaderListFixtures.Joined(HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width))));
    }

    /// <summary>WORDS2: in the count form the word CONTRADICTED is written once for a non-empty contradiction list and not otherwise, and <c>reproduced</c> once for a non-empty reproduction list and not otherwise; each count's whole span is written once.</summary>
    [Theory]
    [MemberData(nameof(CountCells))]
    public void WORDS2_EachNonEmptyListIsNamedOnceAndAnEmptyOneNotAtAll(int width, int c, int r)
    {
        var passage = HeaderListFixtures.With(HeaderListFixtures.Base("bare"), HeaderListFixtures.Entries(0, c), HeaderListFixtures.Entries(HeaderListFixtures.ReproductionStart, r));
        var text = HeaderListFixtures.Joined(HeaderListFixtures.H6(HeaderListFixtures.RowsOf(passage, width)));
        Assert.Equal(c > 0 ? 1 : 0, Occurrences(text, "CONTRADICTED"));
        Assert.Equal(r > 0 ? 1 : 0, Occurrences(text, "reproduced"));
        Assert.Equal(c > 0 ? 1 : 0, Occurrences(text, PublishedHeaderListWords.Contradicted(c)));
        Assert.Equal(r > 0 ? 1 : 0, Occurrences(text, PublishedHeaderListWords.Reproduced(r)));
        Assert.DoesNotContain("sha256:", text, StringComparison.Ordinal);
    }

    private static int Occurrences(string text, string word)
    {
        var count = 0;
        for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
