using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Canon.Json;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G148 (R6.31 (rev. 2)) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the paragraph whose line begins
/// <c>**R6.31 words.**</c>, by the italic label that opens it (<c>*The instant, title:* `...`</c>). A label that is missing or duplicated fails by name. <c>&lt;kid&gt;</c>, <c>&lt;from&gt;</c>, <c>&lt;until&gt;</c>,
/// <c>&lt;member&gt;</c> and <c>&lt;served&gt;</c> are left in the span that carries them; the probe fills them here, with this file's own cut (never the code's).
/// </summary>
internal static class PublishedInstantWords
{
    internal const string Slug = "curia/client/validity-not-evaluable";

    /// <summary>G143's published whole-detail cap (R10.136), in UTF-16 code units; the code's <c>ServedValue.DetailCap</c> is held equal to it by the probes of this file's callers.</summary>
    internal const int DetailCap = 240;

    internal static string InstantTitle => Span("The instant, title");

    internal static string BoundTitle => Span("The bound, title");

    private static string LogRouteTemplate => Span("The log route, line");

    /// <summary>The key line of a logged key whose window this client could not read: <paramref name="quotedAuthor"/> is the display literal of the author, <paramref name="leaf"/> the key's log index.</summary>
    internal static string LogRouteLine(string quotedAuthor, long leaf) =>
        LogRouteTemplate
            .Replace("<author>", quotedAuthor, StringComparison.Ordinal)
            .Replace("<index>", leaf.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string InstantDetailTemplate => Span("The instant, detail");

    private static string BoundDetailTemplate => Span("The bound, detail");

    /// <summary>The instant's detail with the placeholders filled: <paramref name="from"/> and <paramref name="until"/> null where the member is absent; <paramref name="served"/> null or empty for the instant that is absent.</summary>
    internal static string InstantDetail(string kid, string? from, string? until, string? served) =>
        InstantDetailTemplate
            .Replace("<kid>", Cut80(kid), StringComparison.Ordinal)
            .Replace("<from>", from is null ? "(unbounded)" : Cut80(from), StringComparison.Ordinal)
            .Replace("<until>", until is null ? "(unbounded)" : Cut80(until), StringComparison.Ordinal)
            .Replace("<served>", string.IsNullOrEmpty(served) ? "absent" : "'" + Cut80(served) + "'", StringComparison.Ordinal);

    /// <summary>The bound's detail: <paramref name="served"/> is the value clause as the errata gives it (a quoted text, <c>an empty string</c> or <c>a member that is not a string</c>), built by <see cref="BoundServed"/>.</summary>
    internal static string BoundDetail(string kid, string member, string served) =>
        BoundDetailTemplate
            .Replace("<kid>", Cut80(kid), StringComparison.Ordinal)
            .Replace("<member>", member, StringComparison.Ordinal)
            .Replace("<served>", served, StringComparison.Ordinal);

    internal static string BoundServedString(string text) => text.Length == 0 ? "an empty string" : "'" + Cut80(text) + "'";

    internal const string BoundServedNotAString = "a member that is not a string";

    /// <summary>The whole line <c>SignatureCheck.Describe</c> composes: slug, title and the display literal of the detail under the 240 backstop.</summary>
    internal static string Line(string title, string detail) => Slug + ": " + title + " (" + DisplayLiteral.Of(Cap(detail)) + ")";

    /// <summary>A value cut to 80 UTF-16 code units (one fewer where the cut would split a surrogate pair) and followed by <c> (characters not shown: n)</c>; within 80, as it is.</summary>
    internal static string Cut80(string value) => CutAt(value, 80);

    /// <summary>The backstop on a whole detail: 240 code units, the same cut.</summary>
    internal static string Cap(string detail) => CutAt(detail, DetailCap);

    private static string CutAt(string value, int cap)
    {
        if (value.Length <= cap) return value;
        var keep = cap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return value[..keep] + string.Create(CultureInfo.InvariantCulture, $" (characters not shown: {value.Length - keep})");
    }

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R6.31 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R6.31 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R6.31 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R6.31 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
