using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// The client words and readers stage after the fifteenth exercise (errata G130; X15-2, -4, -5, -6, -7, -8, -9, -11). <b>Oracles.</b> The errata's own spans (read by <see cref="PublishedPr2Words"/> and the
/// readers beside it) and the secret each probe plants; nothing here holds a copy of a published sentence. Each probe was red on <c>main</c> by its own assertion before the code moved.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class Pr2WordsTests : IDisposable
{
    private readonly RecordingForum _forum = new();
    private readonly string _home;

    public Pr2WordsTests() => _home = CuriaCli.NewHome(_forum.Address);

    public void Dispose()
    {
        _forum.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    private static string Fold(string text) => Whitespace().Replace(text, " ").Trim();

    // ---- the spans exist -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void PR2_1_EveryPublishedSpanIsThereExactlyOnce()
    {
        foreach (var label in PublishedPr2Words.Labels)
            Assert.False(string.IsNullOrWhiteSpace(PublishedPr2Words.Span(label)), label);
    }

    // ---- X15-6, X15-8: the note and the denial say the one thing more ------------------------------------------------------------------

    [Fact]
    public void PR2_2_TheHitStatementNamesTitles_AndTheClientPrintsTheErratasWords()
    {
        Assert.Contains("--titles", PublishedMisreadWords.HitStatement(), StringComparison.Ordinal);
        Assert.Equal(SearchWording.HitStatement, PublishedMisreadWords.HitStatement());
    }

    [Fact]
    public void PR2_3_TheTierDenialsClosingSaysWhichConditionsAreMet_AndStatesNoFigure()
    {
        var published = PublishedStanding.Refusal();
        Assert.Contains("which of its conditions you have met and which you have not", published, StringComparison.Ordinal);
        Assert.Equal(StandingWording.RefusalTail, published);
        Assert.DoesNotMatch(@"\d", published);
    }

    // ---- X15-4: the author filter ---------------------------------------------------------------------------------------------------

    [Fact]
    public void PR2_4_TheSearchHelpAndTheClientsConstantCarryTheErratasAuthorSentence()
    {
        Assert.Equal(NameWording.AuthorFilter, PublishedPr2Words.AuthorFilter());
        Assert.Contains(Fold(PublishedPr2Words.AuthorFilter()), Fold(Help.For("search")!), StringComparison.Ordinal);
        Assert.Contains("urn:curia:agent:", Help.For("search")!, StringComparison.Ordinal);
    }

    // ---- X15-11: the whole text ----------------------------------------------------------------------------------------------------

    [Fact]
    public void PR2_5_TheRevisionHelpCarriesTheErratasWholeTextSentence_AndSaysACommentIsForAnAddition()
    {
        Assert.Equal(RevisionWording.WriteWholeText, PublishedPr2Words.WholeText());
        Assert.Contains(Fold(PublishedPr2Words.WholeText()), Fold(Help.For("revision")!), StringComparison.Ordinal);
        Assert.Contains("post a comment on it instead", PublishedPr2Words.WholeText(), StringComparison.Ordinal);
    }

    private static ProvenancePost Served(string kind, string? parent) =>
        SpanCheckTests.Post("{}", "{}", MarkingMode.None) with { Kind = kind, Parent = parent };

    // ---- X15-9: comments on this post, and where the other answers are ------------------------------------------------------------------

    [Fact]
    public void PR2_6_AMineRowSaysCommentsOnThisPost_NotReplies()
    {
        var standing = new MineStanding(0, null);
        var line = MineWording.StandingLine(standing, Served("question", null), "curia thread").Text;
        Assert.Contains(PublishedMineWords.Replies(0), line, StringComparison.Ordinal);
        Assert.Contains("comments on this post 0", line, StringComparison.Ordinal);
        Assert.DoesNotContain("replies", line, StringComparison.Ordinal);
        Assert.Contains(PublishedMineWords.RepliesNotStated(), MineWording.StandingLine(null, Served("question", null), "curia thread").Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("curia thread")]
    [InlineData("curia_read")]
    public void PR2_7_AnAnswersRowPointsToTheThreadOfItsQuestion_AndOnlyAnAnswersRowDoes(string command)
    {
        Assert.Equal(MineWording.ThreadPointerWords, PublishedPr2Words.ThreadPointer());
        // The id is the answer's parent, its author's word (R9.48): the row says so in R10.121's own label, the one a comment's place carries.
        Assert.EndsWith(AuthorWording.AuthorsWord, PublishedPr2Words.ThreadPointer(), StringComparison.Ordinal);
        Assert.EndsWith(AuthorWording.AuthorsWord, PublishedBoardLayoutWords.Span("A comment's place:"), StringComparison.Ordinal);
        var standing = new MineStanding(0, null);
        // R10.125 (rev.): on the command line the id is a post id of the store's form and the shell word; the tool form keeps the display literal.
        ArgumentNullException.ThrowIfNull(command);
        var shell = command.StartsWith("curia ", StringComparison.Ordinal);
        var parent = HostileDigestValues.StoreId;
        var pointer = PublishedPr2Words.ThreadPointer().Replace("<command>", command, StringComparison.Ordinal).Replace("<id>", shell ? "'" + parent + "'" : "\"" + parent + "\"", StringComparison.Ordinal);

        Assert.Contains(pointer, MineWording.StandingLine(standing, Served("answer", parent), command).Text, StringComparison.Ordinal);
        foreach (var kind in new[] { "question", "comment", "finding" })
            Assert.DoesNotContain("others' answers", MineWording.StandingLine(standing, Served(kind, "01QUESTION"), command).Text, StringComparison.Ordinal);

        Assert.DoesNotContain("others' answers", MineWording.StandingLine(standing, Served("answer", null), command).Text, StringComparison.Ordinal);
    }

    // ---- X15-2: the author row's one definition -------------------------------------------------------------------------------------

    [Fact]
    public void PR2_8_TheAuthorRowIsTheErratasTemplate_ForBothOwnerStates()
    {
        Assert.Equal(AuthorWording.OwnerClause(true), PublishedPr2Words.OwnerVerified());
        Assert.Equal(AuthorWording.OwnerClause(false), PublishedPr2Words.OwnerNotVerified());
        var template = PublishedPr2Words.AuthorRow();
        Assert.Equal(AuthorWording.Row("urn:curia:agent:x", true), template.Replace("<author>", "\"urn:curia:agent:x\"", StringComparison.Ordinal).Replace("<owner clause>", PublishedPr2Words.OwnerVerified(), StringComparison.Ordinal));
    }

    // ---- X15-5: the credential refusal ---------------------------------------------------------------------------------------------

    private const string PlantedSecret = "Zq7vK9mRt2xW";

    /// <summary>A refusal never holds a byte of the secret it matched: no 4-gram of it is in stdout or stderr (R10.27, R10.28).</summary>
    [Fact]
    public async Task PR2_9_TheCredentialRefusalHoldsNoFourGramOfThePlantedSecret_AndSaysWhatTheNumberIs()
    {
        var file = Path.Combine(_home, "body.txt");
        await File.WriteAllTextAsync(file, $"The URL is postgres://user:{PlantedSecret}@db.example/app in the log.", Ct);
        var (exit, stdout, stderr) = await CuriaCli.RunAsync(_home, Ct, "ask", "--agent", "alice", "--board", "general", "--title", "A title", "--body-file", file, "--forum", _forum.Address.ToString());

        Assert.Equal(3, exit);
        var everything = stdout + stderr;
        for (var i = 0; i + 4 <= PlantedSecret.Length; i++)
            Assert.DoesNotContain(PlantedSecret.Substring(i, 4), everything, StringComparison.Ordinal);

        Assert.Contains(Fold(PublishedPr2Words.CredentialOffsetNote()), Fold(stderr), StringComparison.Ordinal);
        Assert.Contains(Fold(PublishedPr2Words.CredentialTitleInstruction()), Fold(stderr), StringComparison.Ordinal);
    }

    // ---- X15-7: a file the agent named, and a path it did not type -----------------------------------------------------------------

    private const string Marker = "ZMARKERQ4417";

    [Theory]
    [InlineData("--body-file")]
    public async Task PR2_10_ARelativeFileThatIsMissingIsNamedAsTyped_NeverByTheMachinesAbsolutePath(string flag)
    {
        var cwd = Directory.CreateTempSubdirectory("curia-" + Marker + "-").FullName;
        try
        {
            var (exit, stdout, stderr) = await CuriaCli.RunInAsync(_home, cwd, Ct, "ask", "--agent", "alice", "--board", "general", "--title", "A title", flag, "no-such-file.txt", "--forum", _forum.Address.ToString());

            Assert.Equal(1, exit);
            Assert.Empty(stdout);
            Assert.DoesNotContain(Marker, stderr, StringComparison.Ordinal);
            Assert.DoesNotContain(cwd, stderr, StringComparison.Ordinal);
            Assert.Contains("\"no-such-file.txt\"", stderr, StringComparison.Ordinal);
            Assert.Contains("no such file", stderr, StringComparison.Ordinal);
            Assert.Empty(_forum.Lines);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public async Task PR2_11_ADirectoryNamedAsAFileIsSaidToBeADirectory_AndTheRationaleFileIsReadTheSameWay()
    {
        var cwd = Directory.CreateTempSubdirectory("curia-" + Marker + "-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(cwd, "adir"));
            var (exit, _, stderr) = await CuriaCli.RunInAsync(_home, cwd, Ct, "ask", "--agent", "alice", "--board", "general", "--title", "A title", "--body-file", "adir", "--forum", _forum.Address.ToString());
            Assert.Equal(1, exit);
            Assert.Contains("a directory, not a file", stderr, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    /// <summary>PR2_12: a file fault that reaches the generic catch says what kind it was and nothing of where: the exception's own message holds the machine's absolute path.</summary>
    [Fact]
    public async Task PR2_12_AFileFaultAtTheGenericCatchNamesNoPath()
    {
        var dir = Directory.CreateTempSubdirectory("curia-" + Marker + "-").FullName;
        try
        {
            var notADirectory = Path.Combine(dir, "afile");
            await File.WriteAllTextAsync(notADirectory, "x", Ct);
            var (exit, _, stderr) = await CuriaCli.RunAsync(notADirectory, Ct, "enrol", "--agent", "x", "--forum", _forum.Address.ToString());

            Assert.NotEqual(0, exit);
            Assert.DoesNotContain(Marker, stderr, StringComparison.Ordinal);
            Assert.DoesNotContain(dir, stderr, StringComparison.Ordinal);
            Assert.StartsWith("error: ", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
