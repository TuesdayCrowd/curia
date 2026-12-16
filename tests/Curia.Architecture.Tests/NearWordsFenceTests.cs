using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// R10.129 and R8.101 (errata G136), NQR8's fence, read from source text and not from names: the near-duplicate receipt line's words are written by one file, <c>Curia.Client/NearWording.cs</c>, for <c>curia</c>,
/// <c>curia-mcp</c> and both resend receipts, and no other client file holds their opening words; and the member <c>near_duplicate</c> is in no domain, canon, infrastructure or application file, so that it is in no stored
/// event, canonical form or leaf (R8.101: stored nowhere).
///
/// <para><b>Oracles.</b> The fragments are the stretches of the published spans between their placeholders, each asserted to be at least 20 characters long before it is searched for (a fence over no words is vacuous
/// and says so), and the one file must hold every one (the positive half), so a build that never writes the words is red and not green by absence.</para>
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class NearWordsFenceTests
{
    private static readonly string[] ClientProjects = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];

    private static readonly string[] StoredProjects = ["Curia.Domain", "Curia.Domain.Primitives", "Curia.Canon", "Curia.Infrastructure", "Curia.Application"];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("no 'src' above " + AppContext.BaseDirectory);
    }

    private static string Between(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException($"no \"{from}\" in \"{text}\"");
        start += from.Length;
        var end = to.Length == 0 ? text.Length : text.IndexOf(to, start, StringComparison.Ordinal);
        if (end < 0) throw new InvalidOperationException($"no \"{to}\" after \"{from}\" in \"{text}\"");
        return text[start..end];
    }

    private static string[] Fragments()
    {
        var none = PublishedNearWords.None("<kind>", 0, "<model>");
        var notRun = PublishedNearWords.NotRun("<kind>", "<model>");
        string[] fragments =
        [
            "by the Forum's measure: cosine ",
            Between(none, "<kind> ", "0"),
            Between(notRun, "   ", "<kind>"),
            PublishedNearWords.NotStated()[(PublishedNearWords.NotStated().IndexOf("   ", StringComparison.Ordinal) + 3)..],
        ];

        Assert.True(fragments.Count(f => f.Length >= 20) >= 4, $"NOT REACHED: the published words yield too few fragments of 20 characters: {string.Join(" | ", fragments)}");
        return [.. fragments.Where(f => f.Length >= 20)];
    }

    private static IEnumerable<string> Sources(string root, string[] projects) =>
        projects
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>NQR8, the positive half: <c>Curia.Client/NearWording.cs</c> exists and holds every fragment.</summary>
    [Fact]
    public void R10_129_NQR8_TheOneFileHoldsTheWords()
    {
        var path = Path.Combine(Root(), "src", "Curia.Client", "NearWording.cs");
        Assert.True(File.Exists(path), "Curia.Client/NearWording.cs does not exist: the near-duplicate receipt line is written by no file");

        var text = File.ReadAllText(path);
        var missing = Fragments().Where(f => !text.Contains(f, StringComparison.Ordinal)).ToArray();
        Assert.True(missing.Length == 0, $"NearWording.cs does not hold: {string.Join(" | ", missing)}");
    }

    /// <summary>NQR8, the negative half: no other client file holds a fragment, so <c>curia</c>, <c>curia-mcp</c> and the resends cannot drift apart.</summary>
    [Fact]
    public void R10_129_NQR8_NoOtherClientFileWritesTheWords()
    {
        var root = Root();
        var fragments = Fragments();
        var sources = Sources(root, ClientProjects).Where(p => !p.EndsWith(Path.Combine("Curia.Client", "NearWording.cs"), StringComparison.Ordinal)).ToArray();
        Assert.True(sources.Length > 50, $"NOT REACHED: only {sources.Length} client source files were read");

        var found = sources
            .SelectMany(path => fragments.Where(f => File.ReadAllText(path).Contains(f, StringComparison.Ordinal)).Select(f => $"{Path.GetRelativePath(root, path)}: \"{f}\""))
            .ToArray();
        Assert.True(found.Length == 0, $"a client file writes the words itself: {string.Join(" | ", found)}");
    }

    /// <summary>R8.101: the member is stored nowhere. No source file of the domain, the canon, the infrastructure or the application layer names <c>near_duplicate</c>, so it is in no event payload, canonical form or leaf.</summary>
    [Fact]
    public void R8_101_NQR8_TheMemberIsInNoStoredEventAndNoCanonicalForm()
    {
        var root = Root();
        var sources = Sources(root, StoredProjects).ToArray();
        Assert.True(sources.Length > 50, $"NOT REACHED: only {sources.Length} source files were read");

        var found = sources.Where(p => File.ReadAllText(p).Contains("near_duplicate", StringComparison.Ordinal)).Select(p => Path.GetRelativePath(root, p)).ToArray();
        Assert.True(found.Length == 0, $"the receipt's member is named in a file that stores or canonicalizes: {string.Join(" | ", found)}");
    }
}
