using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G154 (R6.84, R11.172): two pinned censuses over the three client projects. <c>KeyRowReads.tsv</c> pins every method that reads one of a key row's five lifecycle members, from the IL, with whether that method
/// also asks which of them could not be read; a new reader, or one that stops asking, moves a row. <c>KeyKidSinks.tsv</c> pins every source line that writes a key's name into text, with whether it is a handle
/// (a name an agent acts on, which is cut only above the kid bound), incidental (bounded or signed elsewhere) or this client's own.
///
/// <para><b>What they are not.</b> Neither is data flow. The first says that a method asks, not that it asks before it reads; the probes over the pages hold that. The second finds a name by the spellings the clients use
/// (<c>kid</c> in an interpolation, <c>.Kid</c> in a display literal or a concatenation, <c>ServedValue.Kid</c>), so a sink written another way is not seen.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class KeyRowReadsFenceTests
{
    private const string ReadsFile = "tests/Curia.Architecture.Tests/KeyRowReads.tsv";

    private const string SinksFile = "tests/Curia.Architecture.Tests/KeyKidSinks.tsv";

    private const string Row = "Curia.Client.ForumJwk";

    private static readonly string[] Members = ["get_Status", "get_LogIndex", "get_RetiredLogIndex", "get_CompromisedLogIndex", "get_DisputedFrom"];

    private static readonly string[] Asks = ["get_LifecycleUnreadable", "IsFlagged", "HasUnreadableIndex", "WithReadableIndices"];

    private static readonly string[] Clients = ["curia.dll", "curia-mcp.dll", "Curia.Client.dll"];

    private static readonly string[] Projects = ["src/Curia.Client", "src/Curia.Client.Cli", "src/Curia.Mcp"];

    private static readonly string[] Roles = ["handle", "incidental", "own"];

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("no Curia.sln above " + AppContext.BaseDirectory);
        }
    }

    private static List<string[]> Pinned(string file) =>
        [.. File.ReadAllLines(Path.Combine(Root, file)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))];

    /// <summary>The reads of the five members on a key row, as <c>type::method  member  yes|no</c>.</summary>
    private static List<string> Reads()
    {
        var found = new List<string>();
        foreach (var name in Clients)
        {
            var path = Shipped.ShippedAssemblies().Single(p => Path.GetFileName(p) == name);
            var sites = IlCallSites.CallSites(path);
            var asking = sites.Where(s => Asks.Contains(s.CalleeMember)).Select(s => (s.CallerType, s.CallerMethod)).ToHashSet();
            found.AddRange(sites
                .Where(s => s.CalleeType == Row && Members.Contains(s.CalleeMember) && s.CallerType != Row)
                .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.CallerType}::{s.CallerMethod}\t{s.CalleeMember[4..]}\t{(asking.Contains((s.CallerType, s.CallerMethod)) ? "yes" : "no")}")));
        }

        return [.. found.Distinct().Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void R6_84_PCENSUS_EveryReaderOfAKeyRowsLifecycleMembersIsPinnedWithWhetherItAsks()
    {
        var pinned = Pinned(ReadsFile);

        Assert.Equal(pinned.Select(r => string.Join('\t', r.Take(3))).Order(StringComparer.Ordinal), Reads());
        Assert.All(pinned.Where(r => r[2] == "no"), r => Assert.True(r.Length == 4 && r[3].Length > 20, r[0] + " reads " + r[1] + " without asking and gives no reason"));
    }

    [GeneratedRegex(@"ServedValue\.Kid(Bounded)?\(|ServedValue\.Name\([^)]*[Kk]id|DisplayLiteral\.Of\([^()]*([Kk]id\b|\.Kid\))|\{[A-Za-z_.]*[Kk]id(\.Kid)?\}|\+ [A-Za-z_.]*\.Kid\b")]
    private static partial Regex KidWritten();

    private static List<string> Sinks(string file, IEnumerable<string> lines) =>
        [.. lines.Select(l => l.Trim()).Where(l => !l.StartsWith("//", StringComparison.Ordinal) && KidWritten().IsMatch(l)).Select(l => file + "\t" + l)];

    [Fact]
    public void R6_84_PKIDSINKS_EveryLineThatWritesAKeysNameIsPinnedWithItsRole()
    {
        var found = Projects.SelectMany(project => Directory.EnumerateFiles(Path.Combine(Root, project), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(f => Sinks(Path.GetRelativePath(Root, f).Replace('\\', '/'), File.ReadAllLines(f)))
            .Order(StringComparer.Ordinal).ToList();
        var pinned = Pinned(SinksFile);

        Assert.Equal(pinned.Select(r => r[0] + "\t" + r[1]).Order(StringComparer.Ordinal), found);
        Assert.All(pinned, r => Assert.Contains(r[2], Roles));

        // A handle is written by the one bound: through ServedValue.Kid on its own line, or, in the classic header, through the local the pinned `var kid = ServedValue.Kid(...)` line makes.
        Assert.All(pinned.Where(r => r[2] == "handle"), r => Assert.True(
            r[1].Contains("ServedValue.Kid", StringComparison.Ordinal) || (r[0].EndsWith("PassageHeader.cs", StringComparison.Ordinal) && r[1].Contains("{kid}", StringComparison.Ordinal)),
            r[0] + ": a handle that does not go through ServedValue.Kid: " + r[1]));
    }

    /// <summary>The canary: the scanner sees each spelling it is for and not a commented one, and the IL reader sees reads at all.</summary>
    [Fact]
    public void R6_84_PCENSUS_TheScannersSee()
    {
        string[] planted = ["a = DisplayLiteral.Of(k.Kid);", "frame.Line($\"key {kid}: x\");", "x = \"kid \" + passage.Verdict.Kid;", "// DisplayLiteral.Of(k.Kid)", "y = ServedValue.Kid(k.Kid);"];

        Assert.Equal(4, Sinks("f", planted).Count);
        Assert.Contains(Reads(), r => r.EndsWith("\tStatus\tyes", StringComparison.Ordinal));
    }
}
