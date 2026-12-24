using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G163's words (R4.56, R10.149, R11.181) as the errata publishes them, read from the errata at test time and never from production, so a word the errata names and the code drops turns a probe red,
/// and a word the code changes cannot move its own expectation. Each parse asserts that it found exactly one span under its label.
/// </summary>
internal static class PublishedSuspensionWords
{
    private const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";

    internal static string TokenDescription => Span("**R4.56 words.**", "Token description");
    internal static string ProblemTitle => Span("**R4.56 words.**", "Problem title");
    internal static string ProblemDetail => Span("**R4.56 words.**", "Problem detail");
    internal static string Line => Span("**R10.149 words.**", "Line");
    internal static string ToolLine => Span("**R10.149 words.**", "Tool line");
    internal static string NotKept => Span("**R10.149 words.**", "Not kept");
    internal static string ToolNotKept => Span("**R10.149 words.**", "Tool not kept");

    /// <summary>The resend's refusal by <c>curia</c>, its commands the printed re-check and resend of <paramref name="digest"/> for <paramref name="slug"/>.</summary>
    internal static string StillKept(string digest, string slug) =>
        Span("**R10.149 words.**", "Still kept").Replace("<recheck>", "`curia recheck " + digest + " --agent '" + slug + "'`", StringComparison.Ordinal).Replace("<command>", "`curia resend " + digest + " --agent '" + slug + "'`", StringComparison.Ordinal);

    internal static string ToolStillKept(string digest) => Span("**R10.149 words.**", "Tool still kept").Replace("<digest>", digest, StringComparison.Ordinal);

    internal static string KeptKey(string newKid, string kid) =>
        Span("**R10.149 words.**", "Kept key").Replace("<new kid>", newKid, StringComparison.Ordinal).Replace("<kid>", kid, StringComparison.Ordinal);

    private static string Span(string anchor, string label)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, Errata)))
            dir = dir.Parent;
        var text = dir is null
            ? throw new InvalidOperationException($"{Errata} not found above {AppContext.BaseDirectory}")
            : File.ReadAllText(Path.Combine(dir.FullName, Errata));

        var start = text.IndexOf(anchor, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException($"{Errata} has no paragraph that begins \"{anchor}\"");

        var end = text.IndexOf("\n\n", start, StringComparison.Ordinal);
        var paragraph = text[start..(end < 0 ? text.Length : end)];
        var found = Regex.Matches(paragraph, @"\*" + Regex.Escape(label) + @":\* `([^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

        return found.Count == 1 ? found[0].Groups[1].Value : throw new InvalidOperationException($"{Errata} holds {found.Count} spans \"{label}\" after {anchor}; expected 1");
    }
}
