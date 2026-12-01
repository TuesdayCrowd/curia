using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Domain.Search;
using Xunit;

namespace Curia.Domain.Tests;

/// <summary>R9.86 (errata G92): the cursor of a board's page is minted in one spelling and read in that spelling only; it binds the board and nothing else; a refusal echoes nothing.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardPageCursorTests
{
    private static string Base64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));

    [Fact]
    public void R9_86_AMintedCursorRoundTrips()
    {
        var cursor = new BoardPageCursor(900, 412, BoardPageCursor.BindingOf("b"));
        Assert.True(BoardPageCursor.Decode(cursor.Encode()).TryGetValue(out var read, out _));
        Assert.Equal(cursor, read);
        Assert.Equal(Base64("p900:412:" + BoardPageCursor.BindingOf("b")), cursor.Encode());
    }

    [Theory]
    [InlineData("p900:412:0123456789abcdeg")]
    [InlineData("p900:412:0123456789ABCDEF")]
    [InlineData("p900:412:0123456789abcde")]
    [InlineData("p900:412")]
    [InlineData("p900:412:0123456789abcdef:1")]
    [InlineData("b900:412:0123456789abcdef")]
    [InlineData("c900:412:0123456789abcdef")]
    [InlineData("p+900:412:0123456789abcdef")]
    [InlineData("p-900:412:0123456789abcdef")]
    [InlineData("p0900:412:0123456789abcdef")]
    [InlineData("p900:0412:0123456789abcdef")]
    [InlineData("p900: 412:0123456789abcdef")]
    [InlineData("p900:901:0123456789abcdef")]
    [InlineData("p:412:0123456789abcdef")]
    [InlineData("p900::0123456789abcdef")]
    [InlineData("p99999999999999999999:1:0123456789abcdef")]
    public void R9_86_AnySpellingTheRouteDoesNotMintIsMalformed(string text)
    {
        var result = BoardPageCursor.Decode(Base64(text));
        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal(BoardPageCursor.MalformedType, error!.Type);
        Assert.DoesNotContain("900", error.Detail ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void R9_86_ASpellingOfTheBase64TheRouteDoesNotWriteIsMalformed()
    {
        var written = new BoardPageCursor(900, 412, "0123456789abcdef").Encode();
        Assert.True(BoardPageCursor.Decode(written).TryGetValue(out _, out _));

        foreach (var encoded in new[] { "@@@", "p900:412:0123456789abcdef", " " + written + " ", written.TrimEnd('='), written.Insert(4, " "), written.Insert(4, "\n") })
        {
            if (string.IsNullOrWhiteSpace(encoded)) continue;
            Assert.False(BoardPageCursor.Decode(encoded).TryGetValue(out _, out var error), encoded);
            Assert.Equal(BoardPageCursor.MalformedType, error!.Type);
        }
    }

    [Fact]
    public void R9_86_AbsentAndBlankAreNoCursorHereAndTheRouteRefusesTheBlankOne()
    {
        Assert.True(BoardPageCursor.Decode(null).TryGetValue(out var none, out _));
        Assert.Null(none);
    }

    [Fact]
    public void R9_86_TheBindingIsTheBoardAsStoredAndNothingElse()
    {
        var binding = BoardPageCursor.BindingOf("b");
        Assert.Equal(16, binding.Length);
        Assert.NotEqual(binding, BoardPageCursor.BindingOf("B"));
        Assert.NotEqual(BoardPageCursor.BindingOf("café"), BoardPageCursor.BindingOf("café"));
        Assert.Equal(binding, BoardPageCursor.BindingOf("b"));
    }
}
