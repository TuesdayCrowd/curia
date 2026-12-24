using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G162's words (R10.148; R11.82 (b) for the two commands) as the errata publishes them, read from the errata at test time and never from production, so a word the errata names and the code drops
/// turns a probe red, and a word the code changes cannot move its own expectation. Each parse asserts that it found exactly one span.
/// </summary>
internal static partial class PublishedInviteeWords
{
    private const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";

    /// <summary>R10.148's guard sentence, <c>&lt;command&gt;</c> the client's own <c>curia keys</c> command.</summary>
    internal static string GuardSentence(string command) =>
        One("**R10.148 words.**", "A Forum can have").Replace("<command>", command, StringComparison.Ordinal);

    /// <summary>The inbox's answering command for the profile <paramref name="slug"/>, as <c>run `curia answer … --agent '&lt;slug&gt;'`</c>.</summary>
    internal static string AnswerCommand(string slug)
    {
        const string Open = "<span of: ";
        var template = One("**R11.82 (b) words for the two commands.**", "run ");
        var at = template.IndexOf(Open, StringComparison.Ordinal);
        if (at < 0 || !template.EndsWith('>')) throw new InvalidOperationException($"{Errata}'s answering command no longer holds \"{Open}…>\"");

        return template[..at] + "`" + template[(at + Open.Length)..^1].Replace("<slug>", "'" + slug + "'", StringComparison.Ordinal) + "`";
    }

    /// <summary>The duplicate refusal's adding command for <paramref name="postId"/> and the profile <paramref name="slug"/>, each a shell word.</summary>
    internal static string AddCommand(string postId, string slug) =>
        One("**R11.82 (b) words for the two commands.**", "curia comment ")
            .Replace("<id>", "'" + postId + "'", StringComparison.Ordinal).Replace("<slug>", "'" + slug + "'", StringComparison.Ordinal);

    private static string One(string anchor, string beginning)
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
        var found = Span().Matches(paragraph).Select(m => m.Groups[1].Value).Where(t => t.StartsWith(beginning, StringComparison.Ordinal)).ToArray();

        return found.Length == 1 ? found[0] : throw new InvalidOperationException($"{Errata} holds {found.Length} spans after {anchor} that begin \"{beginning}\"; expected 1");
    }

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex Span();
}
