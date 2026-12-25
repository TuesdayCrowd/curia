using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// UV13c (errata G144, R11.165): the independent verifier's stderr is another program's words, and every quotation of it goes through one door. In <c>src/Curia.Client.Cli/Testis.cs</c> the identifier
/// <c>stderr</c> appears, outside comments, only in the null check, the missing-key test on the raw argument (<c>stderr.StartsWith(KeyNotFoundPrefix</c>), the same test for the
/// text the verifier cannot normalize (<c>stderr.StartsWith(TextNotCheckablePrefix</c>, R6.89, whose arm prints this client's own constant), <c>ServedValue.Detail(Compact(stderr))</c>, and the
/// parameter list and the call that passes it; and <c>Compact(stderr)</c> appears nowhere outside <c>ServedValue.Detail(</c>. A fourth arm that quotes it bare is a build failure. The positive half asserts the
/// three arms exist (a fence over a file that quotes nothing is red, not green by absence). Source text, so the same in both configurations. <b>What it cannot see:</b> a quotation written in another file
/// (nothing else runs the verifier), through reflection, or from a copy of the text under another name.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VerifierStderrFenceTests
{
    private static readonly string[] Allowed =
    [
        "ArgumentNullException.ThrowIfNull(stderr);",
        "stderr.StartsWith(KeyNotFoundPrefix, StringComparison.Ordinal)",
        "stderr.StartsWith(TextNotCheckablePrefix, StringComparison.Ordinal)",
        "ServedValue.Detail(Compact(stderr))",
        "string stdout, string stderr, ClientFinding client)",
        "Classify(process.ExitCode, stdout, stderr, client)",
        "var (stdout, stderr) = await ProgramOutput.ReadAsync(process, ct)",
    ];

    private static string[] CodeLines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Curia.Client.Cli", "Testis.cs"))) dir = dir.Parent;
        var path = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("no src/Curia.Client.Cli/Testis.cs above " + AppContext.BaseDirectory), "src", "Curia.Client.Cli", "Testis.cs");
        return [.. File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal) && !l.StartsWith("///", StringComparison.Ordinal))];
    }

    [Fact]
    public void UV13c_StderrIsNamedInTestisOnlyWhereTheDoorOrTheRawClassificationReadsIt()
    {
        var stray = new List<string>();
        foreach (var line in CodeLines())
        {
            var rest = Allowed.Aggregate(line, (text, allowed) => text.Replace(allowed, string.Empty, StringComparison.Ordinal));
            if (Regex.IsMatch(rest, @"\bstderr\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))) stray.Add(line);
        }

        Assert.True(stray.Count == 0, "stderr is named outside the door and the raw first-line test: " + string.Join("; ", stray));
    }

    [Fact]
    public void UV13c_CompactOfStderrAppearsOnlyInsideTheDoor()
    {
        var bare = CodeLines().Where(l => l.Replace("ServedValue.Detail(Compact(stderr))", string.Empty, StringComparison.Ordinal).Contains("Compact(stderr)", StringComparison.Ordinal)).ToList();

        Assert.True(bare.Count == 0, "Compact(stderr) outside ServedValue.Detail(: " + string.Join("; ", bare));
    }

    /// <summary>G144 gate B, ruling on F1: the verifier's stdout is quoted (compacted) only where this client verified the post, the plain line and the compromise line; no other arm of <c>Testis.cs</c> writes it.</summary>
    [Fact]
    public void UV12_CompactOfStdoutAppearsOnlyInTheTwoVerifiedArms()
    {
        var lines = CodeLines().Where(l => l.Contains("Compact(stdout)", StringComparison.Ordinal)).ToList();

        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.Contains("VerifierWords.NotCleared", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("VerifierWords.Plain", StringComparison.Ordinal));
    }

    [Fact]
    public void UV13c_TheThreeArmsAndTheRawFirstLineTestExist()
    {
        var text = string.Join('\n', CodeLines());

        Assert.Equal(3, Regex.Count(text, Regex.Escape("ServedValue.Detail(Compact(stderr))"), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Regex.Count(text, Regex.Escape("stderr.StartsWith(KeyNotFoundPrefix, StringComparison.Ordinal)"), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Regex.Count(text, Regex.Escape("stderr.StartsWith(TextNotCheckablePrefix, StringComparison.Ordinal)"), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
    }
}
