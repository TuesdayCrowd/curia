using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RSR6 (errata G119, R10.119, R11.146), a fence read from source text and not from output: no old literal of a sentence this stage changed remains in <c>src/</c>, <c>tests/</c> or <c>README.md</c>; the dropped sibling's
/// literal (R11.47) stays exactly once, so the fence cannot be met by renaming both; no test holds a copy of a published span; and the source holds each span in one constant.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReceiptSaysRevisionFenceTests
{
    private const string ThisFile = "ReceiptSaysRevisionFenceTests.cs";

    private static readonly (string Name, Regex Pattern)[] OldLiterals =
    [
        ("the question line's old empty arm", new Regex(@"none was reported \(the Forum's word on the question at the read before this answer", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the question line printed as a literal", new Regex(@"question    none was reported", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the answer tool's old description clause", new Regex(@", none was reported, or NOT STATED", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the inbox hint on a line of its own", new Regex(@"if \(!titled\) Output\.Line\(\$""\{new OwnText\(InboxWording\.TitlesHint\)\}""\);", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
    ];

    private static string Root() => PublishedKeyPagesWords.Root();

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>RSR6a. No old literal remains in the source, the tests or the README.</summary>
    [Fact]
    public void R11_146_RSR6a_NoOldLiteralRemains()
    {
        var root = Root();
        var files = Files("src").Concat(Files("tests")).Append(Path.Combine(root, "README.md")).Where(f => !f.EndsWith(ThisFile, StringComparison.Ordinal)).ToArray();
        Assert.True(files.Length > 500, $"NOT REACHED: only {files.Length} files were read");

        var found = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                foreach (var (name, pattern) in OldLiterals)
                    if (pattern.IsMatch(lines[i])) found.Add($"{Path.GetRelativePath(root, file)}:{i + 1} {name}");
        }

        Assert.True(found.Count == 0, "Expected: no old literal  Actual: " + string.Join("; ", found));
    }

    /// <summary>
    /// RSR6b. The positive control: the dropped sibling's words (<c>ReceiptLine</c>, R11.47) occur exactly once in <c>src/</c>, so the old-literal patterns of RSR6a are not satisfied by renaming both lines; and each
    /// pattern matches a sample of the line it is about (a fence that matches nothing is not a fence).
    /// </summary>
    [Fact]
    public void R11_146_RSR6b_TheSiblingKeepsItsWordsOnceAndEachPatternMatchesItsOwnSample()
    {
        var source = string.Join('\n', Files("src").Select(File.ReadAllText));
        const string Sibling = "none was reported (the Forum's word at the read; a revision that landed since is not seen)";
        Assert.Equal(1, Regex.Count(source, Regex.Escape(Sibling), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10)));

        string[] samples =
        [
            "new OwnText(\"none was reported (the Forum's word on the question at the read before this answer; x)\")",
            "Assert.Equal(\"question    none was reported (x)\", line);",
            "..., none was reported, or NOT STATED; answering",
            "            if (!titled) Output.Line($\"{new OwnText(InboxWording.TitlesHint)}\");",
        ];
        for (var i = 0; i < OldLiterals.Length; i++)
            Assert.True(OldLiterals[i].Pattern.IsMatch(samples[i]), $"the pattern for {OldLiterals[i].Name} matches nothing it is about");
    }

    /// <summary>RSR6c. No test source holds a copy of a published span of R10.119 words (a test reads its sentences from the errata).</summary>
    [Fact]
    public void R11_146_RSR6c_NoTestHoldsACopyOfAPublishedSpan()
    {
        var spans = PublishedReceipt.AllSpans().Where(s => s.Length >= 25).ToArray();
        Assert.True(spans.Length >= 4, $"NOT REACHED: only {spans.Length} spans were read");

        var found = new List<string>();
        foreach (var file in Files("tests"))
        {
            if (file.EndsWith(ThisFile, StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(file);
            foreach (var span in spans)
                if (text.Contains(span, StringComparison.Ordinal))
                    found.Add($"{Path.GetRelativePath(Root(), file)} holds \"{span[..25]}...\"");
        }

        Assert.True(found.Count == 0, "Expected: no copy of a span  Actual: " + string.Join("; ", found));
    }

    /// <summary>RSR6d and RSR6e. The source holds each span's text in exactly one constant, and the empty question line's span names the word "revision".</summary>
    [Fact]
    public void R11_146_RSR6d_TheSourceHoldsEachSpanOnce()
    {
        var source = string.Join('\n', Files("src").Select(File.ReadAllText));
        foreach (var span in PublishedReceipt.AllSpans().Where(s => s.Length >= 25))
        {
            var needle = span.Replace("\"", "\\\"", StringComparison.Ordinal);
            var count = Regex.Count(source, Regex.Escape(needle), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
            Assert.True(count == 1, $"Expected: one constant holds \"{span[..25]}...\"  Actual: {count}");
        }

        Assert.Contains("revision", PublishedReceipt.QuestionNoneReported(), StringComparison.Ordinal);
    }
}
