using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// BDL7 (errata G121): the board layout's sentences have one definition, <c>BoardLayoutWording</c>. A string literal of two or more words handed to
/// <c>PutOwn</c> in the layout's other files is a sentence typed twice; each exception is a reasoned row.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class BoardLayoutFenceTests
{
    private static readonly string[] Files =
    [
        "src/Curia.Client.Cli/Screen/BoardRender.cs", "src/Curia.Client.Cli/Screen/BoardDetail.cs", "src/Curia.Client.Cli/Screen/BoardApp.cs", "src/Curia.Client.Cli/Screen/BoardCards.cs",
    ];

    /// <summary>A literal in a file that is not a sentence of the layout: file, the literal's start and why it is not one.</summary>
    private static readonly (string File, string Literal, string Reason)[] Allowed =
    [
        ("BoardRender.cs", "?, backspace or esc leaves this help   q quits", "the help's own last row, composed beside the help's key table; moves with it when the help becomes spans"),
        ("BoardRender.cs", "Cūria", "the product's name"),
        ("BoardRender.cs", " boards · ", "a count line made of two own numbers"),
        ("BoardDetail.cs", "A key's status is the Forum's word, not a verdict on this post.", "R10.74's sentence, named by the details card; to move into the R10.121 spans with the rest of the details cards"),
        ("BoardDetail.cs", "the Forum's key set does not state a status", "never typed here: matched against nothing; see PassageHeader"),
        ("BoardDetail.cs", "the Forum's word", "a card's right-hand note; to move into the spans"),
        ("BoardDetail.cs", "owner verified", "the author card's row"),
        ("BoardDetail.cs", "owner NOT verified", "the author card's row"),
        ("BoardDetail.cs", "(computed here)", "the integrity card's digest row, the header's own words"),
        ("BoardDetail.cs", "the Forum reported a different value for digest: ", "the header's own sentence, repeated in the details card"),
    ];

    [GeneratedRegex("PutOwn\\([^;]*?\"(?<text>[^\"\\n]*[A-Za-z]{2,} [A-Za-z]{2,}[^\"\\n]*)\"")]
    private static partial Regex Literal();

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("no Curia.sln above the test assembly");
        }
    }

    [Fact]
    public void BDL7_NoSentenceOfTwoWordsIsTypedIntoAGridOutsideTheWordingType()
    {
        var found = new List<string>();
        foreach (var file in Files)
        {
            var name = Path.GetFileName(file);
            var source = File.ReadAllText(Path.Combine(Root, file));
            Assert.True(source.Length > 1000, file + " was not read");
            foreach (Match m in Literal().Matches(source))
            {
                var text = m.Groups["text"].Value;
                if (!Allowed.Any(a => a.File == name && text.StartsWith(a.Literal, StringComparison.Ordinal))) found.Add($"{name}: \"{text}\"");
            }
        }

        Assert.True(found.Count == 0, "sentences typed outside BoardLayoutWording (move them, or add a reasoned row): " + string.Join(" | ", found));
    }

    [Fact]
    public void BDL7_EveryAllowedRowHasAReason_AndTheFenceReadsRealLiterals()
    {
        Assert.All(Allowed, row => Assert.False(string.IsNullOrWhiteSpace(row.Reason), row.Literal));

        var wording = File.ReadAllText(Path.Combine(Root, "src/Curia.Client.Cli/Screen/BoardLayoutWording.cs"));
        Assert.Contains("StandingNote", wording, StringComparison.Ordinal);

        // Control: the pattern does match a sentence handed to PutOwn.
        Assert.Matches(Literal(), "grid.PutOwn(1, 2, \"a sentence of words\", style);");
        Assert.DoesNotMatch(Literal(), "grid.PutOwn(1, 2, BoardLayoutWording.Note, style);");
    }
}
