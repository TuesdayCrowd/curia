using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G149 (R10.141) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the paragraph whose line begins
/// <c>**R10.141 words.**</c>, by the italic label that opens it (<c>*Stub, board:* `...`</c>). A label that is missing or duplicated fails by name, so an edit cannot shrink what a probe compares. <c>&lt;window&gt;</c>,
/// <c>&lt;rows&gt;</c> and <c>&lt;command&gt;</c> are left in the spans that carry them; the helpers below fill them from the spans, never from the code.
/// </summary>
internal static class PublishedStubWords
{
    /// <summary>Span 1: a classic stub of a passage with no outcome word.</summary>
    internal static string ClassicAccepted => Span("Stub, classic, no outcome word");

    /// <summary>Span 2: a classic stub of a passage whose first row ends in an outcome word.</summary>
    internal static string ClassicMarked => Span("Stub, classic, outcome word");

    /// <summary>Span 3: the board's stub.</summary>
    internal static string Board => Span("Stub, board");

    /// <summary>Span 4: the rows clause.</summary>
    internal static string WindowRows => Span("Stub window, rows");

    /// <summary>Span 5: the rows clause where the rows are over a thousand.</summary>
    internal static string WindowOver => Span("Stub window, over a thousand");

    /// <summary>Span 6: the door's sentence for an id the store does not issue.</summary>
    internal static string NotAStoreId => Span("Id not a store id");

    /// <summary>The window clause for <paramref name="rows"/> rows: span 4 with the integer, or span 5 where it is over a thousand.</summary>
    internal static string Window(int rows) =>
        rows > 1000 ? WindowOver : WindowRows.Replace("<rows>", rows.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>Span 1 or 2 with its window clause filled, up to and including <c>Read it whole with:</c>.</summary>
    internal static string ClassicSentence(bool marked, int rows) =>
        (marked ? ClassicMarked : ClassicAccepted).Replace("<window>", Window(rows), StringComparison.Ordinal);

    /// <summary>Span 3 with its window clause filled, up to and including <c>to read it whole run:</c>.</summary>
    internal static string BoardSentence(int rows) => Board.Replace("<window>", Window(rows), StringComparison.Ordinal);

    /// <summary>Rows as one text: the continuation prefix of a wrapped row taken off and the rows joined by single spaces, as a reader reads a sentence the screen wrapped.</summary>
    internal static string Joined(IEnumerable<string> rows, string continuationPrefix) =>
        string.Join(" ", rows.Select((row, i) => i > 0 && row.StartsWith(continuationPrefix, StringComparison.Ordinal) ? row[continuationPrefix.Length..] : row));

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.141 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.141 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.141 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.141 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
