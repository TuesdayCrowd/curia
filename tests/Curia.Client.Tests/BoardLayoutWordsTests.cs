using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>BDL7 and BDL8: where the board layout's words live, and which layout a screen draws.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BoardLayoutWordsTests
{
    /// <summary>Whether the board layout is the default (errata G121: true since the cold read passed; the flip changed this one line and `BrowseCommand.BoardIsDefault`).</summary>
    private const bool DefaultIsBoard = true;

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
    public void BDL7_EverySentenceDrawnIsASpanOfR10121Words_ReadFromTheErrata()
    {
        // Every label is published exactly once.
        Assert.All(PublishedBoardLayoutWords.Labels, label => Assert.False(string.IsNullOrWhiteSpace(PublishedBoardLayoutWords.Span(label)), label));

        static string S(string label) => PublishedBoardLayoutWords.Span(label);
        Assert.Equal(BoardLayoutWording.NotCheckedPinned, S("The pinned row:"));
        Assert.Equal(BoardLayoutWording.OutcomeVerified, S("Outcome, signature held:"));
        Assert.Equal(BoardLayoutWording.OutcomeDisputed, S("Outcome, disputed:"));
        Assert.Equal(BoardLayoutWording.OutcomeNotChecked, S("Outcome, not checked:"));
        Assert.Equal(BoardLayoutWording.OutcomeFailed, S("Outcome, failed:"));
        Assert.Equal(BoardLayoutWording.AcceptedClause, S("The acceptance:"));
        Assert.Equal(BoardLayoutWording.ReplyingTo("<id>"), S("A comment's place:"));
        Assert.Equal(BoardLayoutWording.RevisionOf("<id>"), S("A revision's place:"));
        Assert.Equal(BoardLayoutWording.PlacementNotStated, S("A revision the Forum does not place:"));
        Assert.Equal(BoardLayoutWording.SupersededBy(0).Replace("0", "<n>", StringComparison.Ordinal), S("The original's clause:"));
        Assert.Equal(BoardLayoutWording.ParentNotInThread, S("A comment whose parent names no card:"));
        Assert.Equal(BoardLayoutWording.FailedWords, S("A failed card:"));
        Assert.Equal(BoardLayoutWording.NotCheckedWords, S("An unchecked card:"));
        Assert.Equal(BoardLayoutWording.DisputedWords, S("A disputed card:"));
        Assert.Equal(BoardLayoutWording.ThreadOrder, S("The order:"));
        Assert.Equal(BoardLayoutWording.Continued(1, 2, 3).Replace("1", "<a>", StringComparison.Ordinal).Replace("2", "<b>", StringComparison.Ordinal).Replace("3", "<n>", StringComparison.Ordinal), S("The continued mark:"));
        Assert.Equal(BoardLayoutWording.WindowTooSmall, S("The window too small:"));
        Assert.Equal(BoardLayoutWording.LineFormHint, S("Its way out:"));
        Assert.Equal(BoardLayoutWording.UnknownLayoutVariable, S("An unknown layout variable:"));

        // The key clause's template, by the three readings of the key set.
        Assert.Equal("key <word> (the Forum's word), log <index>", S("The key clause:"));
        Assert.Equal("states no status", S("The key clause where the key set states no status:"));
        Assert.Equal("not read", S("The key clause where the key set was not read:"));
        using var fixture = new BoardProbeFixture();
        var post = fixture.Post("01K", "question", "t", "b");
        var clause = BoardLayoutWording.KeyClause(post);
        Assert.Equal(S("The key clause:").Replace("<word>", post.Verdict.KeyStatus, StringComparison.Ordinal).Replace("<index>", post.Post.LogIndex!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), clause);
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
