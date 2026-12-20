using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G145 (R10.138) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the paragraph whose line
/// begins <c>**R10.138 words.**</c>, by the italic label that opens it (<c>*The signed as line:* `...`</c>). A label that is missing or duplicated fails by name. A placeholder is left in the span that carries it; the probe fills it.
/// </summary>
internal static class PublishedColumnWords
{
    internal static string SignatureLine(string servedList, string signedList) =>
        Span("The signature line, a column differs").Replace("<served list>", servedList, StringComparison.Ordinal).Replace("<signed list>", signedList, StringComparison.Ordinal);

    internal static string NotShown => Span("NOT SHOWN, a column differs");

    internal static string BrowseReason => Span("Browse reason, a column differs");

    internal static string LogSentence(string servedList, string entryList) =>
        Span("The log's sentence, a member differs").Replace("<served list>", servedList, StringComparison.Ordinal).Replace("<entry list>", entryList, StringComparison.Ordinal);

    internal static string IdSentence(long leaf, string member, string entryValue, string servedId) =>
        Span("The log's id sentence").Replace("<n>", leaf.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("<member>", member, StringComparison.Ordinal)
            .Replace("<entry value>", entryValue, StringComparison.Ordinal).Replace("<served id>", servedId, StringComparison.Ordinal);

    internal static string IdSentenceAbsent(long leaf, string member, string servedId) =>
        Span("The log's id sentence, absent member").Replace("<n>", leaf.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("<member>", member, StringComparison.Ordinal)
            .Replace("<served id>", servedId, StringComparison.Ordinal);

    internal static string VerifiedIndexServed => Span("The verified line, a log index served");

    internal static string VerifiedNoIndex => Span("The verified line, no log index served");

    internal static string ScreenIndexServed => Span("The verified line on a screen, a log index served");

    internal static string ScreenNoIndex => Span("The verified line on a screen, no log index served");

    internal static string SignedAs(string kind, string board, string parent) =>
        Span("The signed as line").Replace("<k>", kind, StringComparison.Ordinal).Replace("<b>", board, StringComparison.Ordinal).Replace("<p>", parent, StringComparison.Ordinal);

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.138 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.138 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.138 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.138 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
