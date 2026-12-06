using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RDM1 (errata G107, R10.109, R11.135), a fence read from source text and not from output: no old literal of a sentence this stage changed remains in <c>src/</c>, <c>tests/</c> or <c>README.md</c>, and
/// no test holds a copy of a published span (a test reads its sentences from the errata). The census of Task 0e named every site before any edit; this fence is what keeps a later edit from leaving one.
/// The wire member <c>corpus_bound</c> is not an old literal (R9.58), only the printed label <c>corpus_bound N</c> is, and the derivation record under <c>conformance/</c> and <c>tools/</c> is not scanned.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadersMisreadsFenceTests
{
    private static readonly (string Name, Regex Pattern)[] OldLiterals =
    [
        ("the floor sentence's measured-corpus phrase", new Regex(@"measured corpus of about 190", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the search page's bare corpus_bound label", new Regex(@"corpus_bound (\{|\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the authors clause's old 'by N authors' form", new Regex(@"\bby (N|1|\d+) authors?\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the key-act budget counted over a day", new Regex(@"counted over a day", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
    ];

    private static string Root() => PublishedKeyPagesWords.Root();

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>A line of prose that happens to say "by 400 authors" (a test comment about a filler corpus) is not the clause: only a line that is about answers is judged.</summary>
    private static bool AboutAnswers(string line) => line.Contains("served", StringComparison.Ordinal) || line.Contains("answers", StringComparison.Ordinal) || line.Contains("authors clause", StringComparison.Ordinal);

    /// <summary>RDM1a. No old literal remains in the source, the tests or the README.</summary>
    [Fact]
    public void R11_135_RDM1_NoOldLiteralRemains()
    {
        var root = Root();
        var files = Files("src").Concat(Files("tests")).Append(Path.Combine(root, "README.md")).Where(f => !f.EndsWith("ReadersMisreadsFenceTests.cs", StringComparison.Ordinal)).ToArray();
        Assert.True(files.Length > 500, $"NOT REACHED: only {files.Length} files were read");

        var found = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                foreach (var (name, pattern) in OldLiterals)
                {
                    if (!pattern.IsMatch(lines[i])) continue;
                    if (name.Contains("authors", StringComparison.Ordinal) && !AboutAnswers(lines[i])) continue;
                    found.Add($"{Path.GetRelativePath(root, file)}:{i + 1} {name}");
                }
        }

        Assert.True(found.Count == 0, "Expected: no old literal  Actual: " + string.Join("; ", found));
    }

    /// <summary>RDM1b. No test source holds a copy of a published span: the sentences are read from the errata, so a test cannot agree with a client by holding the same typo.</summary>
    [Fact]
    public void R11_135_RDM1_NoTestHoldsACopyOfAPublishedSpan()
    {
        var spans = PublishedMisreadWords.AllSpans().Where(s => s.Length >= 25).ToArray();
        Assert.True(spans.Length >= 9, $"NOT REACHED: only {spans.Length} spans were read");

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
}
