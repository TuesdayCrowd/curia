using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words and the mark table of errata G154 as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: the spans of the
/// paragraphs that begin <c>**R6.84 words.**</c> and <c>**R10.145 words.**</c>, by the italic label that opens each, and the rows under <c>**Table of marks (G154).**</c>. A missing or duplicated label fails by name.
/// </summary>
internal static class PublishedLifecycleWords
{
    internal static string Title => Words("Signature title");

    internal static string Detail => Words("Signature detail");

    internal static string NotAString => Words("Form, not a string");

    internal static string UnknownStatus => Words("Form, unknown status");

    internal static string NotWhole => Words("Form, not whole");

    internal static string Negative => Words("Form, negative");

    internal static string Beyond => Words("Form, beyond");

    internal static string NotShown => Words("Not shown");

    internal static string NotShownMarked => Words("Not shown, marked");

    internal static string HeaderKeyRow => Words("Header key row");

    internal static string BoardKeyClause => Words("Board key clause");

    internal static string KeyLine => Words("Verify key line");

    internal static string LifecycleLine => Words("Verify lifecycle line");

    internal static string ReadBound => Words("Read bound clause");

    internal static string MarkNotBacked => Words("Mark not backed");

    internal static string Closing => Span("R10.145 words.", "Closing");

    internal static string ToolDescriptionTail => Span("R10.145 words.", "Tool description tail");

    /// <summary>The signature line of a post whose key is not evaluable: the title, then the detail quoted as the client quotes a detail.</summary>
    internal static string SignatureLine(string kid, string entries) =>
        $"curia/client/key-lifecycle-not-readable: {Title} ({Curia.Canon.Json.DisplayLiteral.Of(Fill(Detail, ("<kid>", Curia.Canon.Json.DisplayLiteral.Of(kid)), ("<entries>", entries)))})";

    internal static string Fill(string template, params (string Name, string Value)[] values) =>
        values.Aggregate(template, (text, v) => text.Replace(v.Name, v.Value, StringComparison.Ordinal));

    internal static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A row of the table of marks: its name, the served JSON (null for no member), and the three cells of each column.</summary>
    internal sealed record MarkRow(string Name, string? Served, string Read, string Before, string After);

    internal static IReadOnlyList<MarkRow> Marks()
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**Table of marks (G154).**", StringComparison.Ordinal));
        if (start < 0) throw new InvalidOperationException("the errata holds no table of marks");

        var rows = new List<MarkRow>();
        for (var i = start + 4; i < lines.Count && lines[i].StartsWith('|'); i++)
        {
            var cells = lines[i].Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            var served = cells[1].Split(',')[0].Trim();
            rows.Add(new MarkRow(cells[0], served.StartsWith('`') ? served.Trim('`') : null, cells[2], cells[3], cells[4]));
        }

        return rows;
    }

    private static string Words(string label) => Span("R6.84 words.", label);

    private static string Span(string paragraphName, string label)
    {
        var lines = ErrataLines();
        var opening = "**" + paragraphName + "**";
        var start = lines.FindIndex(l => l.StartsWith(opening, StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith(opening, StringComparison.Ordinal)) != start)
            throw new InvalidOperationException($"the errata does not hold exactly one paragraph whose line begins {opening}");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's {paragraphName} yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
