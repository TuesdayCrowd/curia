using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// KPG17 (errata G102, R11.132), a fence read from source text and from the errata and not from the output: a gloss, the count line's addition, the keys help's exit sentence and the token sentence are written by
/// <c>SkippedWording</c> and <c>RefusedRequest</c> alone, so neither <c>curia</c> nor <c>curia-mcp</c> can word a key page differently (R10.74); every gloss sentence <c>SkippedWording</c> carries equals a span the errata
/// publishes (so a sentence that names a cause the errata does not fails the build); and the positive half asserts the files hold the words, so a build that writes none is red and not green by absence.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyPagesGlossFenceTests
{
    private static readonly string[] Projects = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];

    private static string[] Sources(string root, string project) =>
        [.. Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];

    private static string[] Words() =>
    [
        .. PublishedKeyPagesWords.Glosses().Select(g => g.Gloss),
        PublishedKeyPagesWords.CountAddition(),
        PublishedKeyPagesWords.HelpExit(),
        PublishedKeyPagesWords.TokenSentence(),
        PublishedKeyPagesWords.ExitSix(),
        PublishedKeyPagesWords.NextStepRetirement()[..PublishedKeyPagesWords.NextStepRetirement().IndexOf(" Key <", StringComparison.Ordinal)],
    ];

    private static string Own(string root, string file) => File.ReadAllText(Path.Combine(root, "src", "Curia.Client", file));

    /// <summary>KPG17, positive: the two files hold the errata's words and the bare group's names.</summary>
    [Fact]
    public void R11_132_KPG17_TheWordingFilesHoldTheErratasWords()
    {
        var root = PublishedKeyPagesWords.Root();
        var skipped = Own(root, "SkippedWording.cs");
        var refused = Own(root, "RefusedRequest.cs");

        string[] missing =
        [
            .. PublishedKeyPagesWords.Glosses().Select(g => g.Gloss).Concat([PublishedKeyPagesWords.CountAddition(), PublishedKeyPagesWords.HelpExit(), PublishedKeyPagesWords.ExitSix()]).Where(w => !skipped.Contains(w, StringComparison.Ordinal)).Select(w => "SkippedWording lacks: " + w),
            .. PublishedKeyPagesWords.BareGroup().Where(n => !skipped.Contains($"\"{n}\"", StringComparison.Ordinal)).Select(n => "SkippedWording lacks bare: " + n),
            .. new[] { PublishedKeyPagesWords.TokenSentence() }.Concat(PublishedKeyPagesWords.RefusedTypes()).Where(w => !refused.Contains(w, StringComparison.Ordinal)).Select(w => "RefusedRequest lacks: " + w),
        ];

        Assert.True(missing.Length == 0, string.Join(" | ", missing));
    }

    /// <summary>KPG17, negative: no other file of <c>Curia.Client</c>, <c>Curia.Client.Cli</c> or <c>Curia.Mcp</c> writes a gloss, the count addition, the exit sentence or the token sentence, or builds a gloss line of its own.</summary>
    [Fact]
    public void R11_132_KPG17_NoOtherFileWritesAGlossOrItsSentences()
    {
        var root = PublishedKeyPagesWords.Root();
        var sources = Projects.SelectMany(p => Sources(root, p)).ToArray();
        Assert.True(sources.Length > 60, $"NOT REACHED: only {sources.Length} source files were read");
        var own = new[] { "SkippedWording.cs", "RefusedRequest.cs" };

        var found = sources
            .Where(p => !own.Contains(Path.GetFileName(p), StringComparer.Ordinal))
            .SelectMany(p =>
            {
                var text = File.ReadAllText(p);
                return Words().Where(w => text.Contains(w, StringComparison.Ordinal)).Select(w => $"{Path.GetRelativePath(root, p)}: \"{w[..40]}...\"")
                    .Concat(text.Contains("} means: {", StringComparison.Ordinal) ? [$"{Path.GetRelativePath(root, p)}: builds a gloss line"] : []);
            })
            .ToArray();

        Assert.True(found.Length == 0, $"a file other than SkippedWording or RefusedRequest writes a gloss: {string.Join(" | ", found)}");
    }

    /// <summary>KPG17, the span rule: every gloss sentence in <c>SkippedWording.cs</c> (a <c>["predicate"] = "..."</c> entry) equals the errata's span for that predicate, and there are exactly six; a sentence the errata does not publish fails the build.</summary>
    [Fact]
    public void R11_132_KPG17_EveryGlossSentenceInTheSourceIsAnErrataSpan()
    {
        var text = Own(PublishedKeyPagesWords.Root(), "SkippedWording.cs");
        var inSource = Regex.Matches(text, @"\[""([a-z]+(?:-[a-z]+)+)""\] = ""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).OrderBy(x => x.Item1, StringComparer.Ordinal).ToArray();
        var errata = PublishedKeyPagesWords.Glosses().OrderBy(x => x.Predicate, StringComparer.Ordinal).Select(g => (g.Predicate, g.Gloss)).ToArray();

        var differing = inSource.Where(s => !errata.Contains(s)).Select(s => s.Item1).Concat(errata.Where(s => !inSource.Contains(s)).Select(s => s.Predicate)).Distinct(StringComparer.Ordinal).ToArray();
        Assert.True(inSource.Length == 6 && differing.Length == 0, $"{inSource.Length} glosses in the source; differing from the errata: {string.Join(", ", differing)}");
    }
}
