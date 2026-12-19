using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G140 (R10.133) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the
/// paragraph whose line begins <c>**R10.133 words.**</c>, by the italic label that opens it (<c>*The detail suffix:* `...`</c>). A label that is missing or duplicated fails by name, so an edit cannot shrink what a probe compares.
/// <c>&lt;id&gt;</c> is left in the span that carries it; the probe fills it.
/// </summary>
internal static class PublishedMissingKeyWords
{
    internal static string DetailSuffix => Span("The detail suffix");

    internal static string ReadFirstLine => Span("`curia_read`'s first line");

    internal static string VerifyFirstLine => Span("`curia_verify`'s first line");

    internal static string Closing => Span("The closing, here and in `curia verify`'s exit-8 line");

    internal static string NoTitle => Span("A titled row's no-title line");

    internal static string VerifierNoKey => Span("The verifier's line, no key");

    internal static string VerifierDisagreement => Span("The verifier's line, disagreement");

    internal static string Exit8Help => Span("Exit 8's help");

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.133 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.133 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.133 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.133 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
