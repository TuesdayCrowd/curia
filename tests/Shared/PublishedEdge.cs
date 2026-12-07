using System.Globalization;
using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The edge's published figures (errata G83, R7.33's table; R6.39's submission size), read at test time from the documents that publish them and never from the recipe a probe is about
/// (the Table 10 pattern: the check derives from the white paper and the errata, the configuration from the recipe). Each parse asserts its count before it returns, so an edit that removes or
/// duplicates a row turns a probe red by name and does not shrink what it compares.
/// </summary>
internal static partial class PublishedEdge
{
    internal sealed record Zone(string Name, string Route, double RatePerSecond, int Burst);

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository root (a 'src' directory) above " + AppContext.BaseDirectory);
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(RepoRoot(), name));

    /// <summary>The tables of R7.33 (G83's two zones) and R7.33 (rev.) (G86's third): the zones, their routes, rates and bursts.</summary>
    internal static IReadOnlyList<Zone> Zones()
    {
        var errata = Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md");
        var rows = new List<Zone>();
        foreach (var anchor in new[] { "**R7.33**", "**R7.33 (rev.)**" })
        {
            var start = errata.IndexOf(anchor, StringComparison.Ordinal);
            if (start < 0) throw new InvalidOperationException($"the errata has no {anchor}");
            var section = errata[start..Math.Min(errata.Length, start + 4000)];
            rows.AddRange(ZoneRow().Matches(section)
                .Select(m => new Zone(
                    m.Groups[1].Value,
                    m.Groups[2].Value,
                    double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                    int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture))));
        }

        if (rows.Count != 3) throw new InvalidOperationException($"G83's and G86's tables should hold 3 zones and hold {rows.Count}");
        return rows;
    }

    /// <summary>The problem type R7.33 (rev.) (G86) names for the closed enrolment route, read from the errata.</summary>
    internal static string EnrolmentClosedType()
    {
        var errata = Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md");
        var start = errata.IndexOf("**R7.33 (rev.)**", StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException("the errata has no R7.33 (rev.) (G86)");
        var end = errata.IndexOf("\n\n", start, StringComparison.Ordinal);
        var m = ClosedType().Matches(errata[start..end]);
        if (m.Count != 1) throw new InvalidOperationException($"R7.33 (rev.) should name the closed route's problem type once and names it {m.Count} times");
        return m[0].Groups[1].Value;
    }

    /// <summary>The paragraph that states the log's event ceiling and warning figure: R11.110 (rev. 4) (errata G90 re-run through G94), else (rev. 2), else R11.110 (add.) as G86 revised it.</summary>
    private static readonly string[] EventBandAnchors = ["**R11.110 (rev. 4)**", "**R11.110 (rev. 2)**", "**R11.110 (add.)**"];

    /// <summary>R11.110's ceiling (a log above it FAILs) and warning figure, read from the errata: the (rev. 2) paragraph when the errata has one, else (add.).</summary>
    internal static (int Ceiling, int Warn) EventBand() => EventBandOf(Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md"));

    /// <summary>
    /// The two figures of the paragraph an errata text states them in. Each is read by a phrase that must occur exactly once in that paragraph (a paragraph with a second figure, or whose sentence changed shape, is refused and not read
    /// as its first match), so an edit that restates the ceiling turns a probe red by name and does not move what it compares.
    /// </summary>
    internal static (int Ceiling, int Warn) EventBandOf(string errata)
    {
        ArgumentNullException.ThrowIfNull(errata);
        var anchor = EventBandAnchors.FirstOrDefault(a => errata.Contains(a, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("the errata has none of R11.110 (rev. 4), (rev. 2) and (add.)");
        var start = errata.IndexOf(anchor, StringComparison.Ordinal);
        var end = errata.IndexOf("\n\n", start, StringComparison.Ordinal);
        var text = end < 0 ? errata[start..] : errata[start..end];
        var ceiling = EventCeiling().Matches(text);
        var warn = EventWarn().Matches(text);
        if (ceiling.Count != 1 || warn.Count != 1) throw new InvalidOperationException($"{anchor} should state the ceiling once and the warning figure once; it states {ceiling.Count} and {warn.Count}");
        return (int.Parse(ceiling[0].Groups[1].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture), int.Parse(warn[0].Groups[1].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture));
    }

    /// <summary>The certified size of shape (c) (30 KB posts), when the paragraph of <see cref="EventBandOf"/> states one: the phrase "shape (c)) is **N**" once; null when it states none.</summary>
    internal static int? ShapeCFigureOf(string errata)
    {
        ArgumentNullException.ThrowIfNull(errata);
        var anchor = EventBandAnchors.FirstOrDefault(a => errata.Contains(a, StringComparison.Ordinal));
        if (anchor is null) return null;
        var start = errata.IndexOf(anchor, StringComparison.Ordinal);
        var end = errata.IndexOf("\n\n", start, StringComparison.Ordinal);
        var matches = ShapeC().Matches(end < 0 ? errata[start..] : errata[start..end]);
        if (matches.Count > 1) throw new InvalidOperationException($"{anchor} states the shape (c) figure {matches.Count} times");
        return matches.Count == 0 ? null : int.Parse(matches[0].Groups[1].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
    }

    internal static bool HasRevisionTwo() => EventBandAnchors[..2].Any(a => Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md").Contains(a, StringComparison.Ordinal));

    /// <summary>True when the errata's figure paragraph is R11.110 (rev. 4): the owner's figure is restated and may be below what the grid certifies.</summary>
    internal static bool HasRevisionFour() => Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md").Contains(EventBandAnchors[0], StringComparison.Ordinal);

    /// <summary>The size the figure paragraph says the committed grid certifies for shape (b): the phrase "certifies **N** events for 2 KB posts" once; null when it says none.</summary>
    internal static int? GridCertifiesOf(string errata)
    {
        ArgumentNullException.ThrowIfNull(errata);
        var anchor = EventBandAnchors.FirstOrDefault(a => errata.Contains(a, StringComparison.Ordinal));
        if (anchor is null) return null;
        var start = errata.IndexOf(anchor, StringComparison.Ordinal);
        var end = errata.IndexOf("\n\n", start, StringComparison.Ordinal);
        var matches = GridCertifies().Matches(end < 0 ? errata[start..] : errata[start..end]);
        if (matches.Count > 1) throw new InvalidOperationException($"{anchor} states what the grid certifies {matches.Count} times");
        return matches.Count == 0 ? null : int.Parse(matches[0].Groups[1].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
    }

    /// <summary>The four spans of G98's <c>**R11.110 words.**</c> paragraph, in order: the report's last-line form, the <c>--only</c> help sentence, R12's reason from the head route, and the sentence printed once when the code is 9. Each probe reads its words from here.</summary>
    internal static IReadOnlyList<string> ReadinessWords()
    {
        var errata = Read("curia-whitepaper-ERRATA-AND-ADDENDUM.md");
        const string anchor = "**R11.110 words.**";
        var start = errata.IndexOf(anchor, StringComparison.Ordinal);
        if (start < 0 || errata.IndexOf(anchor, start + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException("the errata should hold G98's '**R11.110 words.**' paragraph once");
        var end = errata.IndexOf("\n\n", start, StringComparison.Ordinal);
        var spans = Regex.Matches(errata[start..end], "`([^`]+)`", RegexOptions.None, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Value).ToList();
        if (spans.Count != 4) throw new InvalidOperationException($"G98's R11.110 words paragraph should hold four spans and holds {spans.Count}");
        return spans;
    }

    /// <summary>R6.39's submission size in bytes, as the white paper states it (1 MiB, 1,048,576 bytes).</summary>
    internal static long SubmissionCapBytes()
    {
        var paper = Regex.Replace(Read("curia-agent-forum-WHITEPAPER.md"), @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(5));
        var m = CapPhrase().Matches(paper);
        if (m.Count != 1) throw new InvalidOperationException($"R6.39's submission size should be stated once and is stated {m.Count} times");
        return long.Parse(m[0].Groups[1].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"\| `(curia_[a-z]+)` \| `[A-Z]+ ([^`]+)` \| [^|]+ \| (\d+(?:\.\d+)?) r/s \| (\d+) \|")]
    private static partial Regex ZoneRow();

    [GeneratedRegex(@"of type `([a-z/-]+)` unless")]
    private static partial Regex ClosedType();

    [GeneratedRegex(@"no more than \*\*([\d,]+)\*\* events")]
    private static partial Regex EventCeiling();

    [GeneratedRegex(@"above \*\*([\d,]+)\*\* as a warning")]
    private static partial Regex EventWarn();

    [GeneratedRegex(@"certifies \*\*([\d,]+)\*\* events for 2 KB posts")]
    private static partial Regex GridCertifies();

    [GeneratedRegex(@"shape \(c\)\) is \*\*([\d,]+)\*\*")]
    private static partial Regex ShapeC();

    [GeneratedRegex(@"maximum submission size \*\*1 MiB\*\* \(([\d,]+) bytes\)")]
    private static partial Regex CapPhrase();
}
