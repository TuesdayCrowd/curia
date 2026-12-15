using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G134, R11.155: R10.74's rank has one definition, <see cref="CheckOutcomes.Worst"/>. The CLI's exit and the MCP word are both read from it, and a CLI exit can be worse than the MCP word, never better.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VerdictRankTests
{
    private static readonly CheckOutcome[] All = [CheckOutcome.Verified, CheckOutcome.Disputed, CheckOutcome.CouldNotCheck, CheckOutcome.Failed];

    /// <summary>Severity, written here by hand from R10.74: verified, disputed, could not be checked, failed.</summary>
    private static int Severity(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Verified => 0,
        CheckOutcome.Disputed => 1,
        CheckOutcome.CouldNotCheck => 2,
        CheckOutcome.Failed => 3,
        _ => 3,
    };

    private static int ExitOf(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Verified => ExitCode.Ok,
        CheckOutcome.Disputed => ExitCode.Disputed,
        CheckOutcome.CouldNotCheck => ExitCode.ForumFault,
        CheckOutcome.Failed => ExitCode.Unverified,
        _ => ExitCode.Unverified,
    };

    private static IEnumerable<CheckOutcome[]> Product(int length) =>
        length == 0 ? [[]] : Product(length - 1).SelectMany(rest => All.Select(each => new[] { each }.Concat(rest).ToArray()));

    /// <summary>VR1: over the full product of one to four outcomes, Worst is the most severe and the CLI exit is that outcome's exit.</summary>
    [Fact]
    public void VR1_WorstIsTheMostSevereAndTheExitIsItsExit()
    {
        var problems = new List<string>();
        for (var length = 1; length <= 4; length++)
            foreach (var outcomes in Product(length))
            {
                var expected = outcomes.MaxBy(Severity);
                var worst = CheckOutcomes.Worst(outcomes);
                if (worst != expected) problems.Add($"[{string.Join(",", outcomes)}] worst {worst}, expected {expected}");
                if (ExitCode.ForOutcomes(outcomes) != ExitOf(worst)) problems.Add($"[{string.Join(",", outcomes)}] exit {ExitCode.ForOutcomes(outcomes)}, expected {ExitOf(worst)}");
            }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Take(10)));
        Assert.Equal(CheckOutcome.Verified, CheckOutcomes.Worst());
    }

    /// <summary>VR2: the CLI's verify ranks the local check, the independent verifier and the log's; curia-mcp ranks the log's alone, so the CLI is never better than the MCP word.</summary>
    [Fact]
    public void VR2_TheCliExitIsNeverBetterThanTheMcpWord()
    {
        var problems = new List<string>();
        foreach (var local in All)
            foreach (var independent in All)
                foreach (var acta in All)
                {
                    var cli = Severity(CheckOutcomes.Worst(local, independent, acta));
                    var mcp = Severity(CheckOutcomes.Worst(acta));
                    if (cli < mcp) problems.Add($"{local}/{independent}/{acta}: CLI {cli} better than MCP {mcp}");
                    if (ExitCode.ForOutcomes(local, independent, acta) != ExitOf(CheckOutcomes.Worst(local, independent, acta))) problems.Add($"{local}/{independent}/{acta}: exit is not the ranking's");
                }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>VR3: the word is the one the CLI prints for the same outcome.</summary>
    [Fact]
    public void VR3_TheWordsAreTheCliWords()
    {
        Assert.Equal("VERIFIED", CheckOutcomes.Word(CheckOutcome.Verified));
        Assert.Equal("DISPUTED", CheckOutcomes.Word(CheckOutcome.Disputed));
        Assert.Equal("FAILED", CheckOutcomes.Word(CheckOutcome.Failed));
        Assert.Equal("COULD NOT BE CHECKED", CheckOutcomes.Word(CheckOutcome.CouldNotCheck));
    }

    /// <summary>VR4 (fence): no source file but CheckOutcomes.cs ranks outcomes by <c>IndexOf</c> over a set of them, and no source file says NOT ESTABLISHED.</summary>
    [Fact]
    public void VR4_TheRankAndTheWordHaveOneDefinition()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Curia.sln"))) root = root.Parent;
        Assert.NotNull(root);

        var ranking = new Regex(@"IndexOf\([^)]*CheckOutcome\.(Failed|CouldNotCheck|Disputed)", RegexOptions.CultureInvariant);
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (ranking.IsMatch(text) && name != "CheckOutcomes.cs") offenders.Add($"{name} ranks outcomes itself");
        }

        var literal = new Regex("\"[^\"\\n]*NOT ESTABLISHED", RegexOptions.CultureInvariant);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories))
            if (!file.Contains("/obj/", StringComparison.Ordinal) && literal.IsMatch(File.ReadAllText(file))) offenders.Add($"{Path.GetFileName(file)} prints NOT ESTABLISHED");

        Assert.True(offenders.Count == 0, string.Join("\n", offenders.Distinct()));
    }
}
