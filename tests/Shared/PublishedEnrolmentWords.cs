using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G139 (R10.132) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the
/// paragraph whose line begins <c>**R10.132 words.**</c>, by the name its bullet gives it. A bullet that is missing or duplicated fails by name, so an edit cannot shrink what a probe compares.
/// <c>&lt;command&gt;</c>, <c>&lt;directory&gt;</c>, <c>&lt;agent_id&gt;</c>, <c>&lt;kid&gt;</c> and <c>&lt;slug&gt;</c> are left in the spans that carry them; the probe fills them as the errata says.
/// </summary>
internal static class PublishedEnrolmentWords
{
    internal static string WhoamiLine => Span("Whoami line");

    internal static string AgentsMarker => Span("Agents marker");

    internal static string Footnote => Span("Footnote");

    internal static string FootnoteTool => Span("Footnote, tool");

    internal static string DifferentIdentifier => Span("Different identifier");

    internal static string Help => Span("Help");

    internal static string CommandUnprinted => Span("Command unprinted");

    /// <summary>The span the bullet <paramref name="name"/> publishes, between its double quotes. The paragraph is the one whose line begins <c>**R10.132 words.**</c>, read by line start (as PublishedEnrolWords reads R11.107's).</summary>
    internal static string Span(string name)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.132 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.132 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.132 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        // Lines are joined by one space and nothing inside a line is collapsed: the spans `Whoami line` and `Agents marker` hold a double space that is part of the words.
        var text = string.Join(' ', paragraph.Select(l => l.Trim()));

        var matches = Regex.Matches(text, "`" + Regex.Escape(name) + "`: \"(?<span>[^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.132 words yield {matches.Count} spans named {name}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
