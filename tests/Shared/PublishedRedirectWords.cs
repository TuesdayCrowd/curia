using System.Text.RegularExpressions;
using Curia.Canon.Json;

namespace Curia.Tests.Shared;

/// <summary>Which target span of errata G157 a redirect is worded with.</summary>
internal enum PublishedTarget
{
    Other,
    SameOrigin,
    Unreadable,
}

/// <summary>
/// The words of errata G157 (R10.146) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about: each span of the
/// paragraph whose line begins <c>**R10.146 words.**</c>, by the italic label that opens it. A label that is missing or duplicated fails by name. <see cref="Summary"/> composes the line a
/// <c>curia</c> page prints as the entry's Words section states it: <i>Title</i>, a colon, <i>Detail</i>, then each further span that applies, separated by one space, each origin a display literal.
/// </summary>
internal static class PublishedRedirectWords
{
    internal static string Title => Span("Title");

    internal static string Next => Span("Next");

    internal static string NextHttps => Span("Next, https");

    internal static string Unknown => Span("Unknown");

    internal static string Enrolment => Span("Enrolment");

    internal static string Detail(int status, string from, PublishedTarget target, string? locationOrigin = null)
    {
        var span = target == PublishedTarget.Other
            ? Span("Target, other").Replace("<location-origin>", DisplayLiteral.Of(locationOrigin!), StringComparison.Ordinal)
            : Span(target == PublishedTarget.SameOrigin ? "Target, same origin" : "Target, unreadable");

        return Span("Detail")
            .Replace("<status>", status.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<origin>", DisplayLiteral.Of(from), StringComparison.Ordinal)
            .Replace("<target>", span, StringComparison.Ordinal);
    }

    internal static string Summary(int status, string from, PublishedTarget target, string? locationOrigin = null, bool https = false, bool unknown = false, bool enrolment = false) =>
        string.Join(' ', new[]
        {
            $"{Title}: {Detail(status, from, target, locationOrigin)}",
            https ? NextHttps : Next,
            unknown ? Unknown : null,
            enrolment ? Enrolment : null,
        }.Where(part => part is not null));

    private static string Span(string label)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith("**R10.146 words.**", StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith("**R10.146 words.**", StringComparison.Ordinal)) != start)
            throw new InvalidOperationException("the errata does not hold exactly one paragraph whose line begins **R10.146 words.**");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        var text = string.Join(' ', paragraph.Select(l => l.Trim()));
        var matches = Regex.Matches(text, @"\*" + Regex.Escape(label) + @":\*\s+`(?<span>[^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's R10.146 words yield {matches.Count} spans labelled {label}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
