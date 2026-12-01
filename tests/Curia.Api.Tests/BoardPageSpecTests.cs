using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Domain.Search;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// R9.85, R9.86 (errata G92): the figures and the cursor's form the errata publishes are the code's, read from the errata's own paragraphs and not from the code: the default and the maximum of <c>limit</c>, the cursor's
/// spelling and its letter. A figure changed in the errata only, or in the code only, fails here by name.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class BoardPageSpecTests
{
    private static string Clause(string number)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var text = Whitespace().Replace(File.ReadAllText(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")), " ");
        var at = text.IndexOf($"**{number}** `GET /v1/boards/{{board}}/posts`", StringComparison.Ordinal);
        if (at < 0) at = text.IndexOf($"**{number}** The cursor of `GET /v1/boards/{{board}}/posts`", StringComparison.Ordinal);
        Assert.True(at >= 0, $"the errata has no {number}");
        return text[at..text.IndexOf("**R", at + 10, StringComparison.Ordinal)];
    }

    [Fact]
    public void R9_85_TheDefaultAndTheMaximumLimitAreTheErratas()
    {
        var clause = Clause("R9.85");
        var maximum = int.Parse(MaximumFigure().Match(clause).Groups[1].Value, CultureInfo.InvariantCulture);
        var fallback = int.Parse(DefaultFigure().Match(clause).Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.Equal(BoardListingQueryParameters.MaximumLimit, maximum);
        Assert.Equal(BoardListingQueryParameters.DefaultLimit, fallback);
        Assert.Contains($"maximum={maximum.ToString(CultureInfo.InvariantCulture)}", clause, StringComparison.Ordinal);
    }

    [Fact]
    public void R9_86_TheCursorsFormIsTheErratas()
    {
        var clause = Clause("R9.86");
        Assert.Contains("`p<bound>:<after>:<binding>`", clause, StringComparison.Ordinal);
        Assert.Contains("curia/boards/cursor-malformed", clause, StringComparison.Ordinal);
        Assert.Contains("curia/boards/cursor-query-mismatch", clause, StringComparison.Ordinal);
        Assert.Contains("curia/boards/blank-parameter", clause, StringComparison.Ordinal);
        Assert.Equal("curia/boards/cursor-malformed", BoardPageCursor.MalformedType);

        var minted = new BoardPageCursor(7, 3, "0123456789abcdef").Encode();
        var shape = Encoding.ASCII.GetString(Convert.FromBase64String(minted));
        Assert.Matches(@"^p\d+:\d+:[0-9a-f]{16}$", shape);
    }

    [GeneratedRegex(@"from 1 to (\d+) in canonical numerals", RegexOptions.CultureInvariant)]
    private static partial Regex MaximumFigure();

    [GeneratedRegex(@", (\d+) by default", RegexOptions.CultureInvariant)]
    private static partial Regex DefaultFigure();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
