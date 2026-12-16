using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Xunit;

namespace Curia.Api.Tests.RestoreCheck;

/// <summary>
/// RST11 (errata G120, R10.120 words, R11.147 words): the sentences the Forum refuses with and the verb reports are published spans, read from the errata at test time, and each is typed once, in
/// <see cref="RestoreCheckWording"/>. An edit to either side is a red build; a literal of a sentence typed anywhere else in the sources fails.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RestoreCheckWordsTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    /// <summary>The span after the italic label in the errata paragraph that begins with <paramref name="paragraphStart"/>: the text between the backticks that follow <c>*label:*</c>.</summary>
    private static string Span(string paragraphStart, string label)
    {
        var paragraph = File.ReadAllText(Path.Combine(Root(), "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Split('\n').Single(l => l.StartsWith(paragraphStart, StringComparison.Ordinal));
        var at = paragraph.IndexOf("*" + label + ":*", StringComparison.Ordinal);
        Assert.True(at >= 0, "label " + label);
        var open = paragraph.IndexOf('`', at);
        var close = paragraph.IndexOf('`', open + 1);
        return paragraph[(open + 1)..close];
    }

    [Fact]
    public void RST11_EverySentenceTheCodePrintsEqualsItsSpanInTheErrata()
    {
        const string words = "**R10.120 words.**";
        Assert.Equal(RestoreCheckWording.FewerRows, Span(words, "Fewer rows"));
        Assert.Equal(RestoreCheckWording.RootDiffers, Span(words, "Root differs"));
        Assert.Equal(RestoreCheckWording.NotVerifiedReason, Span(words, "Not verified"));
        Assert.Equal(RestoreCheckWording.NotDetermined, Span(words, "Not determined"));
        Assert.Equal(RestoreCheckWording.Rollback, Span(words, "Rollback"));
        Assert.Equal(RestoreCheckWording.TailNote, Span(words, "Tail note"));
        Assert.Equal(RestoreCheckWording.EvidenceNodes, Span(words, "Evidence nodes"));
        Assert.Equal(RestoreCheckWording.EvidencePostureCursor, Span(words, "Evidence cursor"));
        Assert.Equal(RestoreCheckWording.EvidenceLedgerRows, Span(words, "Evidence ledger"));
        Assert.Equal(RestoreCheckWording.CutBack, Span(words, "Cut back"));
        Assert.Equal(RestoreCheckWording.CutBackClosing, Span(words, "Cut back closing"));
        Assert.Equal(RestoreCheckWording.DoNotBackfill, Span(words, "Do not backfill"));
        Assert.Equal(RestoreCheckWording.StartRefusal, Span("**R11.147 words.**", "Start refusal"));
    }

    /// <summary>RDW4 (errata G124, R10.120 words (rev.)): the four closings are published spans, in a paragraph whose start differs from G120's so RST11's <c>Single</c> holds.</summary>
    [Fact]
    public void RDW4_EveryClosingTheCodePrintsEqualsItsSpanInTheErrata()
    {
        const string words = "**R10.120 words (rev.).**";
        Assert.Equal(RestoreCheckWording.DamagedClosing, Span(words, "Damaged closing"));
        Assert.Equal(RestoreCheckWording.DamagedForkClosing, Span(words, "Damaged closing, fork"));
        Assert.Equal(RestoreCheckWording.RetainedClosing, Span(words, "Retained closing"));
        Assert.Equal(RestoreCheckWording.NothingProvedClosing, Span(words, "Nothing proven closing"));
    }

    /// <summary>WAT15b (errata G135): the no-head closing is a published span of R10.128 words, in a paragraph whose start differs from every earlier closing's.</summary>
    [Fact]
    public void WAT15b_TheNoHeadClosingEqualsItsSpanInTheErrata() =>
        Assert.Equal(RestoreCheckWording.NoHeadClosing, Curia.Tests.Shared.PublishedWordsAfter15.NoHeadClosing());

    /// <summary>RDW6: the runbook holds the damaged closing verbatim, read from the file at test time, in the paragraph of the exit codes.</summary>
    [Fact]
    public void RDW6_TheRunbookQuotesTheDamagedClosing()
    {
        var runbook = File.ReadAllText(Path.Combine(Root(), "docs", "runbooks", "backup-restore.md"));
        var paragraph = runbook.Split('\n').Single(l => l.StartsWith("Exit 0 means every source holds a head that verifies", StringComparison.Ordinal));
        Assert.Contains("`" + RestoreCheckWording.DamagedClosing + "`", paragraph, StringComparison.Ordinal);
    }

    /// <summary>The old-literal fence: no sentence of a span is typed in the sources outside its one definition, and no test holds a copy of one.</summary>
    [Fact]
    public void RST11_NoSentenceIsTypedOutsideItsOneDefinition()
    {
        var root = Root();
        string[] sentences = [RestoreCheckWording.StartRefusal, RestoreCheckWording.NotDetermined, RestoreCheckWording.Rollback, RestoreCheckWording.TailNote, RestoreCheckWording.CutBack, RestoreCheckWording.CutBackClosing, RestoreCheckWording.DoNotBackfill, RestoreCheckWording.FewerRows, RestoreCheckWording.RootDiffers, RestoreCheckWording.NotVerifiedReason, RestoreCheckWording.DamagedClosing, RestoreCheckWording.DamagedForkClosing, RestoreCheckWording.RetainedClosing, RestoreCheckWording.NothingProvedClosing];
        var problems = new List<string>();
        foreach (var directory in new[] { "src", "tests" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)
                    || relative == "src/Curia.Application/Projections/RestoreCheckWording.cs" || relative == "tests/Curia.Api.Tests/RestoreCheck/RestoreCheckWordsTests.cs") continue;
                var text = File.ReadAllText(file);
                foreach (var sentence in sentences)
                    if (text.Contains("\"" + sentence, StringComparison.Ordinal) || text.Contains(sentence + "\"", StringComparison.Ordinal))
                        problems.Add($"{relative} types: {sentence[..Math.Min(40, sentence.Length)]}");
            }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
