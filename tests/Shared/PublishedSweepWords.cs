using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G141 (R8.102, R10.134, R11.162) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the
/// paragraph whose line begins <c>**R8.102 words.**</c>, <c>**R10.134 words.**</c> or <c>**R11.162 words.**</c>, by the italic label that opens it (<c>*The duplicate title:* `...`</c>). A paragraph that is missing or
/// duplicated, and a label that is missing or duplicated, fails by name, so an edit cannot shrink what a probe compares. <c>&lt;lead&gt;</c>, <c>&lt;read&gt;</c>, <c>&lt;n&gt;</c> and
/// <c>&lt;check command&gt;</c> and the other angle-bracket names are left in the spans that carry them; the probe fills them as the errata says.
/// </summary>
internal static class PublishedSweepWords
{
    private const string DuplicateParagraph = "**R8.102 words.**";
    private const string SweepParagraph = "**R10.134 words.**";
    private const string OwnParagraph = "**R11.162 words.**";

    /// <summary>R8.102 words: the title of a near-duplicate refusal.</summary>
    internal static string DuplicateTitle => Span(DuplicateParagraph, "The duplicate title");

    /// <summary>R10.134 words: the first two sentences of a tier refusal.</summary>
    internal static string Lead => Span(SweepParagraph, "The lead");

    /// <summary>R10.134 words: the sentence that states the tier the Forum computed, with <c>&lt;T&gt;</c> left in (one of T0, T1, T2, T3).</summary>
    internal static string ComputedTier => Span(SweepParagraph, "The computed tier");

    /// <summary>R10.134 words: the sentence that says the refusal does not state the caller's tier in a form this client reads.</summary>
    internal static string ComputedTierNotStated => Span(SweepParagraph, "The computed tier, not stated");

    /// <summary>R10.134 words: the order of a tier refusal, with <c>&lt;lead&gt;</c>, the computed-tier sentence, the lists, the sentences, the retry clause and the standing pointer left as names.</summary>
    internal static string RefusalInOrder => Span(SweepParagraph, "The refusal, in order");

    /// <summary>R10.134 words: <c>curia whoami</c>'s opening lines.</summary>
    internal static string WhoamiOpening => Span(SweepParagraph, "Whoami's opening");

    /// <summary>R10.134 words: the receipt's budget sentence, with <c>&lt;n&gt;</c> left in; it says "that command" and names no command of its own.</summary>
    internal static string ReceiptBudgetSentence => Span(SweepParagraph, "The receipt's budget sentence");

    /// <summary>R10.134 words: a revised row whose first-hop revision the Forum lists as itself superseded, with <c>&lt;read&gt;</c> left in.</summary>
    internal static string RowWithEarlierRevision => Span(SweepParagraph, "The row, with an earlier revision");

    /// <summary>R10.134 words: the sentence that says how to check the tier, with <c>&lt;check command&gt;</c> left in.</summary>
    internal static string TierCheck => Span(SweepParagraph, "The tier check");

    /// <summary>R11.162 words: the own-row sentence of a revision.</summary>
    internal static string OwnRevision => Span(OwnParagraph, "Own, a revision");

    /// <summary>R11.162 words: the own-row sentence of a flag list.</summary>
    internal static string OwnFlagList => Span(OwnParagraph, "Own, a flag list");

    /// <summary>R11.162 words: the own-row sentence of keys.</summary>
    internal static string OwnKeys => Span(OwnParagraph, "Own, keys");

    /// <summary>R11.162 words: the own-row sentence of a budget.</summary>
    internal static string OwnBudget => Span(OwnParagraph, "Own, a budget");

    /// <summary>
    /// The span the label <paramref name="label"/> publishes in the paragraph whose line begins <paramref name="paragraphStart"/>, between its backticks. The paragraph is read by line start and ends at the first blank line;
    /// its lines are joined by one space and nothing inside a line is collapsed.
    /// </summary>
    internal static string Span(string paragraphStart, string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith(paragraphStart, StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith(paragraphStart, StringComparison.Ordinal)) != start)
            throw new InvalidOperationException($"the errata does not hold exactly one paragraph whose line begins {paragraphStart}");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's {paragraphStart} paragraph yields {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
