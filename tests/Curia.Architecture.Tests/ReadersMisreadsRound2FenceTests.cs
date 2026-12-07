using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RDN1 (errata G113, R10.113, R11.140), a fence read from source text and not from output: no old literal of a sentence this stage changed remains in <c>src/</c>, <c>tests/</c> or <c>README.md</c>; no test source holds
/// a copy of a published span of G113 (a test reads its sentences from the errata); and each sentence of the stage is written in exactly the one source file that owns it, so the second client, the adapter and the operator
/// call it and never type it (the older-Forum sentence among them). The census of Task 0f named every site before any edit.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadersMisreadsRound2FenceTests
{
    private static readonly (string Name, Regex Pattern)[] OldLiterals =
    [
        ("the size pages' remedy that ends at 'more than one post'", new Regex(@"more than one post\.""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the positionless note's 'find out which'", new Regex(@"find out which", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the mine statement's old tail", new Regex(@"replies counts the comments the Forum serves directly on the post\.", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the cross-class note's 'two roles'", new Regex(@"one key in two roles", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
    ];

    private static string Root() => PublishedKeyPagesWords.Root();

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>RDN1a. No old literal remains in the source, the tests or the README.</summary>
    [Fact]
    public void R11_140_RDN1_NoOldLiteralRemains()
    {
        var root = Root();
        var files = Files("src").Concat(Files("tests")).Append(Path.Combine(root, "README.md")).Where(f => !f.EndsWith("ReadersMisreadsRound2FenceTests.cs", StringComparison.Ordinal)).ToArray();
        Assert.True(files.Length > 500, $"NOT REACHED: only {files.Length} files were read");

        var found = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                foreach (var (name, pattern) in OldLiterals)
                    if (pattern.IsMatch(lines[i]))
                        found.Add($"{Path.GetRelativePath(root, file)}:{i + 1} {name}");
        }

        Assert.True(found.Count == 0, "Expected: no old literal  Actual: " + string.Join("; ", found));
    }

    /// <summary>RDN1b. No test source holds a copy of a published span of G113.</summary>
    [Fact]
    public void R11_140_RDN1_NoTestHoldsACopyOfAPublishedSpan()
    {
        var spans = PublishedRound2Words.AllSpans().Where(s => s.Length >= 25).ToArray();
        Assert.True(spans.Length >= 11, $"NOT REACHED: only {spans.Length} spans were read");

        var found = new List<string>();
        foreach (var file in Files("tests"))
        {
            var text = File.ReadAllText(file);
            foreach (var span in spans)
                if (text.Contains(span, StringComparison.Ordinal))
                    found.Add($"{Path.GetRelativePath(Root(), file)} holds \"{span[..25]}...\"");
        }

        Assert.True(found.Count == 0, "Expected: no copy of a span  Actual: " + string.Join("; ", found));
    }

    /// <summary>
    /// RDN1c. Each sentence is typed in the one file that owns it: the statement and the older-Forum sentence in <c>MineWording.cs</c>, the remedy and the two next steps in <c>AdmitWording.cs</c>, the class glossary and the operator's
    /// begin sentence in the operator's <c>Program.cs</c>. A second client, the adapter or a helper that types one is a second place it can disagree with the first.
    /// </summary>
    [Fact]
    public void R11_140_RDN1_EachSentenceIsTypedInTheOneFileThatOwnsIt()
    {
        var older = PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.110 words (rev.).**"), "The older Forum:");
        (string Name, string Sentence, string Owner)[] owned =
        [
            ("the mine statement", PublishedRound2Words.MineStatement(), "MineWording.cs"),
            ("the older-Forum sentence", older, "MineWording.cs"),
            ("the remedy", PublishedAdmitWords.Remedy(), "AdmitWording.cs"),
            ("the CLI's next step", PublishedAdmitWords.CliNext(), "AdmitWording.cs"),
            ("the adapter's next step", PublishedAdmitWords.McpNext(), "AdmitWording.cs"),
            ("the class glossary", PublishedRound2Words.ClassGlossary(), "Program.cs"),
            ("the operator's begin sentence", PublishedRound2Words.OperatorBegin(), "Program.cs"),
        ];

        var problems = new List<string>();
        var sources = Files("src").Select(f => (File: f, Text: Regex.Replace(File.ReadAllText(f), @"""\s*\+\s*\r?\n\s*""", string.Empty, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)))).ToArray();
        foreach (var (name, sentence, owner) in owned)
        {
            var probe = sentence[..40];
            var holders = sources.Where(s => s.Text.Contains(probe, StringComparison.Ordinal)).Select(s => Path.GetFileName(s.File)).Distinct().Order().ToArray();
            if (holders.Length != 1 || holders[0] != owner) problems.Add($"{name} is typed in [{string.Join(", ", holders)}], expected only {owner}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
