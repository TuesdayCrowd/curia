using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// R10.106 (errata G101), ANA23, a fence read from source text and not from the output: the authors clause and the sentence that an author is one identity are written by <c>AnswerStanding</c> alone, so no form of
/// <c>curia</c> or <c>curia-mcp</c> can word the count differently (R10.74). The positive half asserts that file holds the fragments, so a build that never writes them is red and not green by absence.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AnswerAuthorsWordsFenceTests
{
    private static readonly string[] Projects = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];
    private static readonly string[] Words = [", authors NOT STATED", "one identity, not a person", " by 1 author"];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("no 'src' above " + AppContext.BaseDirectory);
    }

    private static string[] Sources(string root, string project) =>
        [.. Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];

    /// <summary>ANA23, positive: <c>AnswerStanding.cs</c> holds the words, so the negative half is not green by absence.</summary>
    [Fact]
    public void R10_106_ANA23_AnswerStandingHoldsTheAuthorsWords()
    {
        var text = File.ReadAllText(Path.Combine(Root(), "src", "Curia.Client", "AnswerStanding.cs"));

        Assert.Contains(", authors NOT STATED", text, StringComparison.Ordinal);
        Assert.Contains("one identity, not a person", text, StringComparison.Ordinal);
    }

    /// <summary>ANA23, negative: no other file of <c>Curia.Client</c>, <c>Curia.Client.Cli</c> or <c>Curia.Mcp</c> writes the authors clause or the identity sentence.</summary>
    [Fact]
    public void R10_106_ANA23_NoOtherFileWritesTheAuthorsClauseOrTheSentence()
    {
        var root = Root();
        var sources = Projects.SelectMany(p => Sources(root, p)).ToArray();
        Assert.True(sources.Length > 60, $"NOT REACHED: only {sources.Length} source files were read");

        var found = sources
            .Where(p => !p.EndsWith($"{Path.DirectorySeparatorChar}AnswerStanding.cs", StringComparison.Ordinal))
            .SelectMany(p => Words.Where(w => File.ReadAllText(p).Contains(w, StringComparison.Ordinal)).Select(w => $"{Path.GetRelativePath(root, p)}: \"{w}\""))
            .ToArray();

        Assert.True(found.Length == 0, $"a file other than AnswerStanding writes the authors words: {string.Join(" | ", found)}");
    }
}
