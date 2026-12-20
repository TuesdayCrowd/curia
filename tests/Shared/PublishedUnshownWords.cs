using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G143 (R10.136) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the
/// paragraph whose line begins <c>**R10.136 words.**</c>, by the italic label that opens it (<c>*The detail suffix:* `...`</c>). A label that is missing or duplicated fails by name, so an edit cannot shrink what a probe compares.
/// <c>&lt;id&gt;</c> is left in the span that carries it; the probe fills it.
/// </summary>
internal static class PublishedUnshownWords
{
    internal static string Failed => Span("Failed");

    internal static string Disputed => Span("Disputed");

    internal static string NoSuchKey => Span("Could not be checked, no such key");

    internal static string NotFetched => Span("Could not be checked, key set not fetched");

    internal static string Window => Span("Could not be checked, window");

    internal static string NoCause => Span("Could not be checked, no cause recorded");

    internal static string SpanLine => Span("The span line beside a withheld post");

    internal static string ReadFirstLineNotShown => Span("`curia_read`'s first line, content not shown");

    internal static string BrowseSentence => Span("The browse screen's no-content sentence");

    internal static string ToolSentence => Span("The tool-description sentence (`curia_read`, `curia_search`, `curia_ask`)");

    internal static string HelpSentence => Span("The help sentence (clause 8)");

    internal static string ShapeStatement => Span("A value that fails its shape");

    /// <summary>The statement the errata publishes for a value that fails its shape, with the alternation of what a shape can be and the length filled; one place that knows the placeholders.</summary>
    internal static string ShapeStatementOf(string what, int length) =>
        Regex.Replace(ShapeStatement, "<a post id[^>]*>", what.Replace("$", "$$", StringComparison.Ordinal), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))
            .Replace("<n>", length.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string CappedName => Span("A capped name (an author, owner or key id on a frame whose signature is not verified; each value quoted in a signature line)");

    /// <summary>The errata's capped form of <paramref name="value"/> (longer than 80 UTF-16 code units, none of them a surrogate pair at the cut): the display literal of its first 80 and the count of the rest.</summary>
    internal static string CappedNameOf(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return CappedName
            .Replace("<display literal of the first 80 UTF-16 code units>", Curia.Canon.Json.DisplayLiteral.Of(value[..80]), StringComparison.Ordinal)
            .Replace("<n>", (value.Length - 80).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    internal static string WarningDiffers => Span("A served warning or caveat that differs");

    internal static string CaveatWhereNone => Span("A served caveat where the published text has none");

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.136 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.136 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.136 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.136 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
