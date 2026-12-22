using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G150 (R10.142) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the paragraph whose line begins
/// <c>**R10.142 words.**</c>, by the italic label that opens it (<c>*Contradiction count:* `...`</c>). A label that is missing or duplicated fails by name, so an edit cannot shrink what a probe compares. <c>&lt;N&gt;</c> and
/// <c>&lt;M&gt;</c> are left in the spans that carry them; the helpers below fill them with integers, never from the code.
/// </summary>
internal static class PublishedHeaderListWords
{
    /// <summary>Span 1: the contradictions' count clause, with <c>&lt;N&gt;</c> left in.</summary>
    internal static string ContradictionCount => Span("Contradiction count");

    /// <summary>Span 2: the reproductions' count clause, with <c>&lt;M&gt;</c> left in.</summary>
    internal static string ReproductionCount => Span("Reproduction count");

    /// <summary>Span 3: what joins a clause to the row, the two characters semicolon and space, untrimmed.</summary>
    internal static string Joining => Span("Joining");

    /// <summary>Span 1 with <paramref name="count"/> for <c>&lt;N&gt;</c>.</summary>
    internal static string Contradicted(long count) =>
        ContradictionCount.Replace("<N>", count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>Span 2 with <paramref name="count"/> for <c>&lt;M&gt;</c>.</summary>
    internal static string Reproduced(long count) =>
        ReproductionCount.Replace("<M>", count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.142 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.142 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.142 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.142 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
