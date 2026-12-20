using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G145 (R10.138, ruling S10.3): the compact header of a browse screen at 80 by 24 has no spare row, and two pty tests hold that promise. The screen's signature row, for an honest post, wraps to no more rows than
/// the row printed before this stage did (the old detail is authored here, not read from the code). The kid of 40 characters is the documented limit and is reported by name: it may need one more row, and the screen then
/// declines and says what it needs, as it does for any tall header.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ScreenVerifiedRowBudgetTests
{
    private const string OldDetail = "recanonicalized bytes are byte-identical to the served canonical form";

    private static int Rows(string detail, string kid, int width) =>
        RowWrap.Frame($"signature verified locally against kid=\"{kid}\" ({detail})", width).Length;

    /// <summary>
    /// RB1 (S11.1): for kids of 17, 27 (the pty fixture's asker) and 39 characters the screen's signature row under either new form wraps to exactly the rows the old detail's row did, and at 40 and 44 characters (the kid is printed in quotes, so the old detail already needs a third row from 40), where it already needs a third row (the documented limit, a long kid predating this stage), both take three: asserted equal, so a longer span cannot hide in it.
    /// </summary>
    [Theory]
    [InlineData(17, 2)]
    [InlineData(27, 2)]
    [InlineData(39, 2)]
    [InlineData(40, 3)]
    [InlineData(44, 3)]
    public void RB1_TheScreensSignatureRowWrapsToTheRowsTheOldDetailsRowDid(int kidLength, int expectedOld)
    {
        var kid = kidLength == 27 ? "asker-ana-1234abcd-1234abcd" : kidLength == 17 ? "helper-ab12cd34-k" : new string('k', kidLength);
        Assert.Equal(kidLength, kid.Length);
        var old = Rows(OldDetail, kid, 80);

        Assert.Equal(expectedOld, old);
        Assert.Equal(old, Rows(PublishedColumnWords.ScreenIndexServed, kid, 80));
        Assert.Equal(old, Rows(PublishedColumnWords.ScreenNoIndex, kid, 80));
    }
}
