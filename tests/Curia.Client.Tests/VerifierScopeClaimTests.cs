using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// UV10, errata G144 (R6.82, R10.137): one definition of what <c>curia-testis verify</c> checks (the errata's span <i>The scope claim</i>), carried by <c>curia help verify</c>, the README and CLAUDE.md, each read from
/// the file and compared with the errata's words (whitespace folded, backticks and the help's quote marks removed, so a line break or a code span does not hide a missing sentence). The same facts also hold in the
/// places that over-claimed: the help's overview line and the README no longer say the checks are "run again" by the verifier, and neither the README nor CLAUDE.md says the verifier confirms authorship.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VerifierScopeClaimTests
{
    private static string Fold(string text) =>
        Regex.Replace(text.Replace("`", string.Empty, StringComparison.Ordinal).Replace("'", string.Empty, StringComparison.Ordinal), @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();

    private static string Repo(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? throw new InvalidOperationException("no CLAUDE.md above " + AppContext.BaseDirectory), relative));
    }

    [Fact]
    public void UV10_CuriaHelpVerifySaysWhatCuriaTestisVerifyChecks()
    {
        var help = Fold(Help.For("verify") ?? string.Empty);

        Assert.Contains(Fold(PublishedVerifierWords.ScopeClaim), help, StringComparison.Ordinal);
        Assert.Contains("curia verify runs only that subcommand", help, StringComparison.Ordinal);
        Assert.Contains("curia-testis log", help, StringComparison.Ordinal);
    }

    [Fact]
    public void UV10_TheHelpOverviewDoesNotSayTheVerifierRunsTheLogChecksAgain()
    {
        var overview = Fold(Help.Usage);

        Assert.DoesNotContain("then again with curia-testis, independently", overview, StringComparison.Ordinal);
        Assert.Contains("then the signature again with curia-testis (see curia help verify)", overview, StringComparison.Ordinal);
    }

    [Fact]
    public void UV10_TheReadmeSaysWhatTheVerifierChecksAndNoMoreThanTheSignatureIsRunAgain()
    {
        var readme = Fold(Repo("README.md"));

        Assert.Contains(Fold(PublishedVerifierWords.ScopeClaim), readme, StringComparison.Ordinal);
        Assert.Contains("then runs the signature check again with curia-testis", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("then runs them again with curia-testis", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("confirms authorship of a served post", readme, StringComparison.Ordinal);
        Assert.Contains("It does not check key windows, retirement, compromise or the served author; curia verify makes those checks.", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void UV10_ClaudeMdSaysWhatTheVerifierChecksAndDoesNotSayItConfirmsAuthorship()
    {
        var claude = Fold(Repo("CLAUDE.md"));

        Assert.Contains("have the signature on each post checked offline, over the bytes the Forum served and a key set, by an independently written Rust verifier", claude, StringComparison.Ordinal);
        Assert.DoesNotContain("have their authorship confirmed offline by an independently written Rust verifier", claude, StringComparison.Ordinal);
        Assert.Contains("the independent Rust verifier curia-testis (verify checks a posts signature under a key set it is given and not windows, retirement, compromise or the served author; its log commands check the log)", claude, StringComparison.Ordinal);
    }

    /// <summary>UV10 (every printer of the verifier's words): no code line of <c>src/</c> other than <c>VerifierWords.cs</c> spells the phrase (comments excepted), so no other line can print it beside a verdict that contradicts it (trap 357).</summary>
    [Fact]
    public void UV10_OnlyVerifierWordsSpellsThePhraseInCode()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Curia.Client.Cli"))) dir = dir.Parent;
        var src = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("no src above " + AppContext.BaseDirectory), "src");

        var spelled = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(p => File.ReadLines(p).Select(l => l.Trim()).Where(l => !l.StartsWith("//", StringComparison.Ordinal) && l.Contains("independently verified", StringComparison.OrdinalIgnoreCase)).Select(_ => Path.GetFileName(p)))
            .Distinct()
            .ToList();

        Assert.Equal(["VerifierWords.cs"], spelled);
    }
}
