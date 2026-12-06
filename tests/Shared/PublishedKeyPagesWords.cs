using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G102 (R11.132 words, R10.107 words, R6.75 words (rev.)) and R6.64's predicates, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and from
/// <c>rust/curia-testis/src/lifecycle.rs</c>, never from the code a probe is about. Each span is found in its own paragraph by its italic label and parsed to exactly one reading, so an edit that removes
/// or duplicates one turns a probe red by name and does not shrink what it compares. Self-contained.
/// </summary>
internal static partial class PublishedKeyPagesWords
{
    private const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";

    /// <summary>The repository root: the directory above the test's base directory that holds the errata.</summary>
    internal static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException($"{Errata} is not above {AppContext.BaseDirectory}");
    }

    private static string[] ErrataLines() => File.ReadAllLines(Path.Combine(Root(), Errata));

    /// <summary>The paragraph whose first line begins <paramref name="anchor"/> (to the blank line that ends it), exactly one.</summary>
    internal static string Paragraph(string anchor)
    {
        var lines = ErrataLines();
        var starts = lines.Select((l, i) => (l, i)).Where(x => x.l.StartsWith(anchor, StringComparison.Ordinal)).Select(x => x.i).ToArray();
        if (starts.Length != 1) throw new InvalidOperationException($"{Errata} has {starts.Length} paragraphs that begin \"{anchor}\", expected one");
        var end = starts[0];
        while (end < lines.Length && lines[end].Length > 0) end++;
        return string.Join('\n', lines[starts[0]..end]);
    }

    /// <summary>The code span after the italic <paramref name="label"/> (the label includes its colon), exactly one in <paramref name="paragraph"/>.</summary>
    internal static string Span(string paragraph, string label)
    {
        var matches = Regex.Matches(paragraph, @"\*" + Regex.Escape(label) + @"\* `([^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1 ? matches[0].Groups[1].Value : throw new InvalidOperationException($"{Errata} yields {matches.Count} spans for \"{label}\", expected one");
    }

    private static string KeyWords() => Paragraph("**R11.132 words.**");

    internal static string RefusalWords() => Paragraph("**R10.107 words.**");

    /// <summary>The gloss line's template, <c>&lt;predicate&gt; means: &lt;gloss&gt;</c>.</summary>
    internal static string GlossTemplate() => Span(KeyWords(), "The gloss line, written beneath its `SKIPPED` line:");

    /// <summary>The six glossed predicates and their sentences, in the order the errata gives them. The count is asserted.</summary>
    internal static (string Predicate, string Gloss)[] Glosses()
    {
        var found = GlossLabel().Matches(KeyWords()).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
        return found.Length == 6 ? found : throw new InvalidOperationException($"{Errata}'s R11.132 words yield {found.Length} glossed predicates, expected six");
    }

    /// <summary>The six predicates of the bare group. The count is asserted.</summary>
    internal static string[] BareGroup()
    {
        var names = Span(KeyWords(), "The bare group, named with no gloss:").Split(", ");
        return names.Length == 6 ? names : throw new InvalidOperationException($"{Errata}'s bare group names {names.Length} predicates, expected six");
    }

    internal static string BareReason() => Span(KeyWords(), "The bare group's reason:");

    internal static string CountLine() => Span(KeyWords(), "The count line:");

    internal static string CountLineNoLifecycle() => Span(KeyWords(), "The count line, no lifecycle:");

    internal static string CountAddition() => Span(KeyWords(), "The count line's addition, where the key set names a skipped row:");

    internal static string CountJoin() => Span(KeyWords(), "The count line's join, between the count line and its addition:");

    internal static string CountIndices() => Span(KeyWords(), "The count line's indices, after the count and only where the profile holds an act:");

    internal static string NextStepRetirement() => Span(KeyWords(), "The own-act next step, a retirement:");

    internal static string NextStepRotation() => Span(KeyWords(), "The own-act next step, a rotation:");

    /// <summary>The exit-six sentence as errata G111's <c>R11.132 words (rev.)</c> reads it (it replaces G102's, which named four causes).</summary>
    internal static string ExitSix() => Span(Paragraph("**R11.132 words (rev.).**"), "The exit-six sentence, the last line of a page that exits 6 because of one of the five:");

    // ----- R10.112 words (errata G111): the compromise declaration the page says as the operator's act -----

    private static string DeclaredWords() => Paragraph("**R10.112 words.**");

    internal static string DeclaredLine() => Span(DeclaredWords(), "The declaration line:");

    internal static string DeclaredOneKey() => Span(DeclaredWords(), "One key:");

    internal static string DeclaredSeveralKeys() => Span(DeclaredWords(), "Several keys:");

    internal static string DeclaredNotStated() => Span(DeclaredWords(), "The start, where the key set does not state it:");

    internal static string DeclaredConsequence() => Span(DeclaredWords(), "The consequence, the start stated:");

    internal static string DeclaredConsequenceNotStated() => Span(DeclaredWords(), "The consequence, the start not stated:");

    internal static string DeclaredLiveKeys() => Span(DeclaredWords(), "The live keys:");

    internal static string DeclaredNoLiveKey() => Span(DeclaredWords(), "No live key:");

    internal static string DeclaredCanSign() => Span(DeclaredWords(), "A profile that can sign:");

    internal static string DeclaredHelpSentence() => Span(DeclaredWords(), "The help sentence, in `curia keys --help` and `curia_keys`'s description:");

    internal static string OtherVerbName() => Span(RefusalWords(), "Any other verb, a name the Forum does not serve:");

    internal static string OtherVerbSize() => Span(RefusalWords(), "Any other verb, a request that is too large:");

    internal static string HelpExit() => Span(KeyWords(), "The keys help's exit sentence:");

    internal static string TokenSentence() => Span(KeyWords(), "The token sentence:");

    /// <summary>R10.107 words' two types, in the order the errata gives them.</summary>
    internal static string[] RefusedTypes() => [Span(RefusalWords(), "Type, a name:"), Span(RefusalWords(), "Type, a size:")];

    internal static string NameRefused() => Span(RefusalWords(), "A name the Forum does not serve:");

    internal static string TooLarge() => Span(RefusalWords(), "A request that is too large:");

    /// <summary>The note and the help's sentence of R6.75 words (rev.), by their labels.</summary>
    internal static string PositionlessNote() => Span(Paragraph("**R6.75 words (rev.).**"), "The audit's note, printed once after the last `positionless` line and never when none was printed:");

    internal static string PositionlessHelpSentence() => Span(Paragraph("**R6.75 words (rev.).**"), "The `lifecycle-audit` help's sentence, which replaces \"and that is no finding: the exit and the head signer are unchanged\":");

    /// <summary>R6.64's twelve predicates, parsed from its text: the code spans of kebab-case words in R6.64's paragraph and its numbered steps. The count is asserted.</summary>
    internal static string[] R664Predicates()
    {
        var lines = ErrataLines();
        var start = Array.FindIndex(lines, l => l.StartsWith("**R6.64** ", StringComparison.Ordinal));
        if (start < 0) throw new InvalidOperationException($"{Errata} has no R6.64");
        var end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("**R", StringComparison.Ordinal)) end++;
        var names = Kebab().Matches(string.Join('\n', lines[start..end])).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return names.Length == 12 ? names : throw new InvalidOperationException($"{Errata}'s R6.64 yields {names.Length} predicate names, expected twelve");
    }

    /// <summary><c>curia-testis</c>'s own list of R6.64's predicates (its <c>predicate</c> module), a second artifact the twelve are read against.</summary>
    internal static string[] RustPredicates()
    {
        var text = File.ReadAllText(Path.Combine(Root(), "rust", "curia-testis", "src", "lifecycle.rs"));
        var from = text.IndexOf("pub mod predicate {", StringComparison.Ordinal);
        if (from < 0) throw new InvalidOperationException("lifecycle.rs has no predicate module");
        var to = text.IndexOf("pub const ALL", from, StringComparison.Ordinal);
        var names = RustConst().Matches(text[from..to]).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        return names.Length == 12 ? names : throw new InvalidOperationException($"lifecycle.rs names {names.Length} predicates, expected twelve");
    }

    [GeneratedRegex(@"\*([a-z]+(?:-[a-z]+)+):\* `([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex GlossLabel();

    [GeneratedRegex(@"`([a-z]+(?:-[a-z]+)+)`", RegexOptions.CultureInvariant)]
    private static partial Regex Kebab();

    [GeneratedRegex(@"pub const [A-Z_]+: &str = ""([a-z-]+)"";", RegexOptions.CultureInvariant)]
    private static partial Regex RustConst();
}
