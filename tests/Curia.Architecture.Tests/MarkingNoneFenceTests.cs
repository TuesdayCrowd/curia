using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// R11.156 (errata G135, probe WAT6): <c>curia</c>'s verbs ask the serving boundary for the marking its read verbs default to, and a site that asks for none is a decision with a reason. Every use of
/// <c>MarkingMode.None</c> in the source of <c>src/Curia.Client.Cli</c> is a line of <see cref="Allowed"/>: a site that prints no stranger's words, or the parse of the flag a human typed. A new site, or a
/// line edited, fails the fact until it has a row; a row that names no line fails it too. The scan is of source text (a mode passed as a constant is not a call the IL scan sees), and a line is matched
/// by its trimmed text, so moving code does not fail it and changing what it says does.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MarkingNoneFenceTests
{
    private const string Needle = "MarkingMode.None";

    /// <summary>The trimmed line, and why the site prints no stranger's words.</summary>
    private static readonly ImmutableArray<(string Line, string Reason)> Allowed =
    [
        ("var read = await client.GetPostAsync(parent, MarkingMode.None, ct).ConfigureAwait(false);",
            "reads the parent a revision, a comment or an answer names, to verify it and to take its board and digest; it prints the verdict, the ids and the board and no span of the post (two sites, one for the revision's chain and one for the reply's board check)"),
        ("var post = await client.GetPostAsync(args.Positional[0], MarkingMode.None, ct).ConfigureAwait(false);",
            "curia verify: prints the verification lines (post id, author, verdicts), never the post's words; the comment above it says it is unmarked on purpose"),
        ("\"none\" => MarkingMode.None,",
            "the parse of --marking none, which a human typed to read a thread unmarked"),
    ];

    /// <summary>WAT6: every `MarkingMode.None` in the CLI's source is a row of the list, each row is used, and nothing else is.</summary>
    [Fact]
    public void WAT6_EveryNoneInTheCliIsOnAReasonedList()
    {
        var root = Path.Combine(PublishedKeyPagesWords.Root(), "src", "Curia.Client.Cli");
        var lines = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select(l => (File: Path.GetRelativePath(root, f), Text: l.Trim())))
            .Where(x => x.Text.Contains(Needle, StringComparison.Ordinal) && !x.Text.StartsWith("//", StringComparison.Ordinal))
            .ToArray();

        var allowed = Allowed.Select(a => a.Line).ToHashSet(StringComparer.Ordinal);
        var unreasoned = lines.Where(l => !allowed.Contains(l.Text)).Select(l => $"{l.File}: {l.Text}").ToArray();
        Assert.True(unreasoned.Length == 0, "MarkingMode.None at a site with no reasoned row (R11.156): " + string.Join(" | ", unreasoned));

        var used = lines.Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        var stale = Allowed.Where(a => !used.Contains(a.Line)).Select(a => a.Line).ToArray();
        Assert.True(stale.Length == 0, "a row names no line of the source (stale): " + string.Join(" | ", stale));
        Assert.All(Allowed, a => Assert.True(a.Reason.Length > 40, "a row without a reason: " + a.Line));
    }
}
