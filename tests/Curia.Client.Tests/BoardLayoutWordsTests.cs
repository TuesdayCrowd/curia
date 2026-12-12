using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>BDL7 and BDL8: where the board layout's words live, and which layout a screen draws.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardLayoutWordsTests
{
    /// <summary>Whether the board layout is the default: false until the stage's last commit flips it, and that commit changes this one line.</summary>
    private const bool DefaultIsBoard = false;

    private static TerminalFacts Facts(params (string, string)[] variables) =>
        new(false, false, false, variables.ToDictionary(v => v.Item1, v => v.Item2, StringComparer.Ordinal));

    [Fact]
    public void BDL7_TheLayoutsSentencesHaveOneDefinitionAndTheFootnoteIsGone()
    {
        var assembly = typeof(BoardApp).Assembly;
        var wording = assembly.GetType("Curia.Client.Cli.BoardLayoutWording");
        Assert.NotNull(wording);
        Assert.Contains(wording.GetMembers(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly), m => m.MemberType is MemberTypes.Field or MemberTypes.Property or MemberTypes.Method);

        // The old literal's home: the footnote that stood for the thread's comments and revisions.
        var render = assembly.GetType("Curia.Client.Cli.BoardRender")!;
        Assert.Null(render.GetMethod("ThreadFootnote", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
        foreach (var name in new[] { "FailedWords", "NotCheckedWords", "DisputedWords" })
            Assert.Null(render.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
    }

    [Fact]
    public void BDL8_TheFlagChoosesTheLayout_ABadFlagIsAUsageError_ABadEnvironmentValueIsSaidAndIgnored()
    {
        Assert.True(BrowseCommand.LayoutOf(Args.Parse(["browse", "board", "b", "--layout", "board"], 1), Facts()).Board);
        Assert.False(BrowseCommand.LayoutOf(Args.Parse(["browse", "board", "b", "--layout", "classic"], 1), Facts(("CURIA_BROWSE_LAYOUT", "board"))).Board);
        Assert.True(BrowseCommand.LayoutOf(Args.Parse(["browse", "board", "b", "--layout", "wide"], 1), Facts()).Usage);

        Assert.True(BrowseCommand.LayoutOf(Args.Parse(["browse"], 1), Facts(("CURIA_BROWSE_LAYOUT", "board"))).Board);
        Assert.False(BrowseCommand.LayoutOf(Args.Parse(["browse"], 1), Facts(("CURIA_BROWSE_LAYOUT", "classic"))).Board);

        var bad = BrowseCommand.LayoutOf(Args.Parse(["browse"], 1), Facts(("CURIA_BROWSE_LAYOUT", "fancy")));
        Assert.False(bad.Usage);
        Assert.NotNull(bad.Note);
        Assert.Equal(DefaultIsBoard, bad.Board);

        Assert.Equal(DefaultIsBoard, BrowseCommand.LayoutOf(Args.Parse(["browse"], 1), Facts()).Board);
    }
}
