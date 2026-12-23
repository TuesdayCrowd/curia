using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words and the mark table of errata G154 as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: the spans of the
/// paragraphs that begin <c>**R6.84 words.**</c>, <c>**R6.86 words.**</c> (errata G160) and <c>**R10.145 words.**</c>, by the italic label that opens each, and the rows under <c>**Table of marks (G154).**</c>. A missing or duplicated label fails by name.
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

    /// <summary>Errata G160: the two sentences of a declaration index the key row names, from <c>**R6.86 words.**</c>.</summary>
    internal static string RowPastHead => Span("R6.86 words.", "Row past head");

    internal static string RowNotBacked => Span("R6.86 words.", "Row not backed");

    internal static string KeysLine => Words("Keys line");

    internal static string UseKeyRefusal => Words("Use-key refusal");

    internal static string KeyActRefusal => Words("Key-act refusal");

    internal static string SigningKeyNotRead => Words("Signing key not read");

    internal static string RefusedTokenNotRead => Words("Refused-token page, signing key not read");

    internal static string KidBeyondBound => Words("Kid beyond bound");

    internal static string HeldUnread => Words("Held keys not read");

    internal static string HostHeldUnread => Words("Held keys not read, tool page");

    internal static string HostHeldUnreadRemedy => Words("Held keys not read, tool remedy");

    internal static string KeysDescriptionNotRead => Words("Keys description, signing key not read");

    internal static string KeptRotationKept => Words("Kept rotation, nothing removed");

    internal static string KeptRetirementKept => Words("Kept retirement, nothing removed");

    internal static string KeptRotationNotChecked => Words("Kept rotation, not checked");

    internal static string KeptRetirementNotChecked => Words("Kept retirement, not checked");

    internal static string KeptRotationNotCompared => Words("Kept rotation, not compared");

    internal static string KeptRetirementNotCompared => Words("Kept retirement, not compared");

    internal static string KeptWhomToTell => Words("Kept act, whom to tell");

    internal static string NotCompared => Words("Entry not compared");

    internal static string HeldUnreadAdopted => Words("Held keys after adoption");

    internal static string Closing => Span("R10.145 words.", "Closing");

    internal static string ToolDescriptionTail => Span("R10.145 words.", "Tool description tail");

    /// <summary>The signature line of a post whose key is not evaluable: the title, then the detail quoted as the client quotes a detail.</summary>
    internal static string SignatureLine(string kid, string entries) =>
        $"curia/client/key-lifecycle-not-readable: {Title} ({Curia.Canon.Json.DisplayLiteral.Of(Fill(Detail, ("<kid>", Curia.Canon.Json.DisplayLiteral.Of(kid)), ("<entries>", entries)))})";

    /// <summary>One pass over the template, so a value that looks like a placeholder is written as it is.</summary>
    internal static string Fill(string template, params (string Name, string Value)[] values)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < template.Length;)
        {
            var hole = Array.FindIndex(values, v => template.AsSpan(i).StartsWith(v.Name, StringComparison.Ordinal));
            if (hole < 0) text.Append(template[i++]);
            else
            {
                text.Append(values[hole].Value);
                i += values[hole].Name.Length;
            }
        }

        return text.ToString();
    }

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
