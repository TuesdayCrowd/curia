using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G154 (R11.172): whether a served post carries a dispute mark is decided by one predicate, <c>DisputeMark.Of</c>, so <c>curia read</c> and <c>curia verify</c> cannot define "present" differently.
/// A source scan of <c>src/</c> lists every read of the member and every call of the predicate; <c>DisputeMarkReads.tsv</c> pins them by file and count with what each does. A new read, or a decision taken
/// without the predicate, moves a count.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class DisputeMarkOneDefinitionTests
{
    private const string Rows = "tests/Curia.Architecture.Tests/DisputeMarkReads.tsv";

    private static readonly string[] Tokens = ["DisputeMark.Of(", ".DisputedByLogIndex"];

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("no Curia.sln above " + AppContext.BaseDirectory);
        }
    }

    private static int CountIn(string text, string token) =>
        text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)).Sum(l => (l.Length - l.Replace(token, string.Empty, StringComparison.Ordinal).Length) / token.Length);

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Path.GetFileName(f) != "DisputeMark.cs");

    [Fact]
    public void R11_172_EveryReadOfTheDisputeMarkIsOnThePinnedList()
    {
        var found = (from file in Sources()
                     let text = File.ReadAllText(file)
                     from token in Tokens
                     let count = CountIn(text, token)
                     where count > 0
                     select string.Create(CultureInfo.InvariantCulture, $"{Path.GetRelativePath(Root, file).Replace('\\', '/')}\t{token}\t{count}"))
            .Order(StringComparer.Ordinal).ToList();
        var pinned = File.ReadAllLines(Path.Combine(Root, Rows)).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => string.Join('\t', l.Split('\t').Take(3))).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(pinned, found);
    }

    [Fact]
    public void R11_172_TheWireNameIsParsedInOnePlace()
    {
        var parses = Sources().SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("\"disputed_by_log_index\"", StringComparison.Ordinal) && !l.Contains("JsonPropertyName", StringComparison.Ordinal))
            .Select(_ => Path.GetFileName(f))).ToList();

        Assert.Equal(["ForumDocuments.cs"], parses);
    }

    /// <summary>The scanner's own canary: it counts a read and a call it is handed, and not one in a comment.</summary>
    [Fact]
    public void R11_172_TheScannerCounts()
    {
        const string Planted = "var a = provenance.DisputedByLogIndex; var b = DisputeMark.Of(p);\n// provenance.DisputedByLogIndex";

        Assert.Equal(1, CountIn(Planted, ".DisputedByLogIndex"));
        Assert.Equal(1, CountIn(Planted, "DisputeMark.Of("));
    }
}
