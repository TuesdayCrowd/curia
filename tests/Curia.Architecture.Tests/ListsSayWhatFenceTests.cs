using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// LST7 (errata G118, R10.118, R11.145), a fence read from source text and not from output: no old literal of a sentence this stage changed remains in <c>src/</c>, <c>tests/</c> or <c>README.md</c>, and no test holds a copy of a
/// published span (a test reads its sentences from the errata). The census of Task 0f named every site before any edit.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ListsSayWhatFenceTests
{
    private static readonly (string Name, Regex Pattern)[] OldLiterals =
    [
        ("the closing's old verify-again sentence", new Regex(@"Verify again after the operator signs a head", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the budget line's old none clause", new Regex(@"next slot none \(nothing is counted\)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
        ("the CLI tier refusal's old time sentence", new Regex(@"so time alone is not enough", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))),
    ];

    private static string Root() => PublishedKeyPagesWords.Root();

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>LST7a. No old literal remains in the source, the tests or the README.</summary>
    [Fact]
    public void R11_145_LST7_NoOldLiteralRemains()
    {
        var root = Root();
        var files = Files("src").Concat(Files("tests")).Append(Path.Combine(root, "README.md")).Where(f => !f.EndsWith("ListsSayWhatFenceTests.cs", StringComparison.Ordinal)).ToArray();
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

    /// <summary>LST7b. No test source holds a copy of a published span: the sentences are read from the errata, so a test cannot agree with a client by holding the same typo.</summary>
    [Fact]
    public void R11_145_LST7_NoTestHoldsACopyOfAPublishedSpan()
    {
        var spans = PublishedLists.AllSpans().Where(s => s.Length >= 25).ToArray();
        Assert.True(spans.Length >= 6, $"NOT REACHED: only {spans.Length} spans were read");

        var found = new List<string>();
        foreach (var file in Files("tests"))
        {
            if (file.EndsWith("ListsSayWhatFenceTests.cs", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(file);
            foreach (var span in spans)
                if (text.Contains(span, StringComparison.Ordinal))
                    found.Add($"{Path.GetRelativePath(Root(), file)} holds \"{span[..25]}...\"");
        }

        Assert.True(found.Count == 0, "Expected: no copy of a span  Actual: " + string.Join("; ", found));
    }

    /// <summary>
    /// LST7c. The client's one definition of each sentence is the errata's: the source holds each span's text in exactly one constant (a second copy in <c>src/</c> would be a place the sentence can drift), and the cadence figures
    /// the wait sentence states are the shipped timer's own (<c>OnCalendar</c> every 15 minutes) and R6.24's 60, read from those files and not typed here.
    /// </summary>
    [Fact]
    public void R10_118_LST7_TheSourceHoldsEachSpanOnceAndTheCadenceIsTheTimersOwn()
    {
        var source = string.Join('\n', Files("src").Select(File.ReadAllText));
        foreach (var span in PublishedLists.AllSpans().Where(s => s.Length >= 25))
        {
            var needle = span.Replace("\"", "\\\"", StringComparison.Ordinal);
            var count = Regex.Count(source, Regex.Escape(needle), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
            Assert.True(count == 1, $"Expected: one constant holds \"{span[..25]}...\"  Actual: {count}");
        }

        var timer = File.ReadAllText(Path.Combine(Root(), "deploy", "systemd", "curia-sign-head.timer"));
        Assert.Contains("OnCalendar=*:0/15", timer, StringComparison.Ordinal);
        Assert.Contains("every 15 minutes", PublishedLists.WaitFacts(), StringComparison.Ordinal);
        var whitePaper = File.ReadAllText(Path.Combine(Root(), "curia-agent-forum-WHITEPAPER.md"));
        Assert.Contains("fixed intervals (≤ 60 minutes)", whitePaper, StringComparison.Ordinal);
        Assert.Contains("every 60 minutes", PublishedLists.WaitFacts(), StringComparison.Ordinal);
    }
}
