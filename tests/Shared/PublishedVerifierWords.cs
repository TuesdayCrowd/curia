using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G144 (R10.137) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the paragraph
/// whose line begins <c>**R10.137 words.**</c>, by the italic label that opens it (<c>*The plain line:* `...`</c>). A label that is missing or duplicated fails by name. A placeholder (<c>&lt;author&gt;</c>,
/// <c>&lt;n&gt;</c>) is left in the span that carries it; the probe fills it.
/// </summary>
internal static class PublishedVerifierWords
{
    internal static string Mismatch(string quotedAuthor) => Span("The verifier verified, author mismatch").Replace("<author>", quotedAuthor, StringComparison.Ordinal);

    internal static string MismatchNoAuthor => Span("The verifier verified, no author named");

    internal static string ClientFailed => Span("The verifier verified, client failed it");

    internal static string ClientCouldNotCheck => Span("The verifier verified, client could not check it");

    internal static string OutputWithheld(int length) => Span("The verifier's output, withheld").Replace("<n>", length.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string NotRun => Span("The verifier was not run");

    internal static string Plain => Span("The plain line");

    internal static string NotCleared => Span("The key set reports compromise");

    internal static string Remainder(int count) => Span("The remainder of a quoted report").Replace("<n>", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string ScopeClaim => Span("The scope claim");

    /// <summary>The 240 the errata's R10.136 states as the bound of a whole signature-line detail, read from its prose (a probe's authored figure is checked against it).</summary>
    internal static bool ErrataStatesTheDetailBound240() =>
        ErrataLines().Any(l => l.StartsWith("**R10.136** ", StringComparison.Ordinal) && l.Contains("with 240 as the bound of the whole detail", StringComparison.Ordinal));

    /// <summary>The span the label <paramref name="label"/> publishes, between its backticks.</summary>
    internal static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.137 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.137 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.137 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.137 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
