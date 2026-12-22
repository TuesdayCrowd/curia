using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G150 (R10.142), a pin on a non-property. <b>NP1:</b> the stub of a verified post whose contradictions list is not empty carries no <c>CONTRADICTED</c> (and no count). It is green on the unchanged client and on this stage's by design: it pins what the stub says today.
/// <b>It goes red the day owner question 491 (a) (Q-STUB), option 1, lands</b> (one constant clause on the stub when the contradictions list is not empty): that stage must edit this test by name, and its comment says so.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StubSilenceTests
{
    public static TheoryData<int, string> Cells()
    {
        var data = new TheoryData<int, string>();
        foreach (var width in HeaderListFixtures.Widths)
        {
            foreach (var set in new[] { "c", "b" }) data.Add(width, set);
        }

        return data;
    }

    /// <summary>NP1 (Q-STUB, 491 (a)): a verified post the Forum holds contradicted, in a window one row too short to draw it, is a stub that names no contradiction.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void NP1_TheStubOfAContradictedVerifiedPostSaysNothingOfTheContradiction(int width, string set)
    {
        var (c, r) = HeaderListFixtures.ListsOf(set, 3);
        var unreported = HeaderListFixtures.Base("bare");
        var reported = HeaderListFixtures.With(unreported, c, r);
        var size = new ScreenSize(width, HeaderListFixtures.Need([unreported], width) - 1);

        var state = StubFixtures.StateOf([reported], size);
        Assert.Equal("stubsonly", state.Kind);
        Assert.Equal(["stub"], state.Passages);

        var rows = Screen.LayoutPassages([reported], size).At(0).Rows.Select(row => row.Text).ToArray();
        Assert.Contains(rows, row => row.StartsWith("not drawn:", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Contains("CONTRADICTED", StringComparison.OrdinalIgnoreCase));
    }
}
