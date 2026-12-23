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

    // ---- errata G146 (R10.139 words): the Forum an enrolment names, the refusals of an address and of a name, the next command ----

    internal static string ForumNamedRecorded => Span139("Forum named, recorded");

    internal static string ForumNamedTyped => Span139("Forum named, typed");

    internal static string ForumNamedAmbient => Span139("Forum named, ambient");

    internal static string ForumNamedEnvironmentUnused => Span139("Forum named, environment unused");

    internal static string ForumUnnamed => Span139("Forum unnamed");

    internal static string NothingCreated => Span139("Nothing created");

    internal static string SlugNotAccepted => Span139("Slug not accepted");

    internal static string WhoamiNoAgent => Span139("Whoami, no agent");

    internal static string ProfileUnreadable => Span139("Profile unreadable");

    internal static string ProfileCredential => Span139("Profile credential");

    internal static string ForumDiffers => Span139("Forum differs");

    internal static string ForumDiffersNewName => Span139("Forum differs, new name");

    internal static string NewNameSigner => Span139("New name, signer");

    internal static string ForumDiffersVerb => Span139("Forum differs, verb");

    internal static string RecordedHttp => Span139("Recorded http");

    internal static string SignerPlaceholder => Span("Signer placeholder");

    internal static string NextCommand => Span139("Next command");

    internal static string NextCommandSigner => Span139("Next command, signer");

    internal static string NextCommandNewName => Span139("Next command, new name");

    internal static string NextCommandNewIdentity => Span139("Next command, new identity");

    internal static string NextCommandIdentifierRefused => Span139("Next command, identifier refused").Replace("<name rule>", PublishedShapeWords.NameRule, StringComparison.Ordinal);

    internal static string NextCommandNone => Span139("Next command, none");

    internal static string NextCommandIdentifierRefusedNoStart => Span139("Next command, identifier refused, no start").Replace("<name rule>", PublishedShapeWords.NameRule, StringComparison.Ordinal);

    internal static string RefusedForumReason => Span139("Refused Forum, reason");

    internal static string RefusedForumStep => Span139("Refused Forum, step");

    internal static string WhoamiLineNotContinuable => Span139("Whoami line, not continuable");

    internal static string FootnoteNotContinuable => Span139("Footnote, not continuable");

    internal static string UnreachedNotContinuable => Span139("Unreached, not continuable");

    internal static string NextCommandNotContinuable => Span139("Next command, not continuable");

    internal static string Unreached => Span139("Unreached");

    internal static string HelpForum => Span139("Help, Forum");

    /// <summary>The span of <c>Forum not accepted, &lt;cause&gt;</c>: <c>credential</c>, <c>shape</c>, <c>scheme</c>, <c>http</c> or <c>unreadable</c>.</summary>
    internal static string ForumNotAccepted(string cause) => Span139("Forum not accepted, " + cause);

    /// <summary>The span the bullet <paramref name="name"/> of the paragraph <c>**R10.139 words.**</c> publishes (errata G146).</summary>
    internal static string Span139(string name) => SpanOf("**R10.139 words.**", name);

    /// <summary>The span the bullet <paramref name="name"/> publishes, between its double quotes. The paragraph is the one whose line begins <c>**R10.132 words.**</c>, read by line start (as PublishedEnrolWords reads R11.107's).</summary>
    internal static string Span(string name) => SpanOf("**R10.132 words.**", name);

    private static string SpanOf(string anchor, string name)
    {
        var lines = ErrataLines();
        var start = lines.FindIndex(l => l.StartsWith(anchor, StringComparison.Ordinal));
        if (start < 0 || lines.FindLastIndex(l => l.StartsWith(anchor, StringComparison.Ordinal)) != start)
            throw new InvalidOperationException($"the errata does not hold exactly one paragraph whose line begins {anchor}");

        var paragraph = new List<string>();
        for (var i = start; i < lines.Count && lines[i].Length > 0; i++) paragraph.Add(lines[i]);

        // Lines are joined by one space and nothing inside a line is collapsed: the spans `Whoami line` and `Agents marker` hold a double space that is part of the words.
        var text = string.Join(' ', paragraph.Select(l => l.Trim()));

        var matches = Regex.Matches(text, "`" + Regex.Escape(name) + "`: \"(?<span>[^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1
            ? matches[0].Groups["span"].Value
            : throw new InvalidOperationException($"the errata's {anchor} paragraph yields {matches.Count} spans named {name}, expected one");
    }

    private static List<string> ErrataLines()
    {
        const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}") : [.. File.ReadAllLines(Path.Combine(dir.FullName, Errata))];
    }
}
