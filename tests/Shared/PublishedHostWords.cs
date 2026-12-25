using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>Errata G164's words (R11.182) as the errata publishes them, read at test time and never from production.</summary>
internal static class PublishedHostWords
{
    private const string Errata = "curia-whitepaper-ERRATA-AND-ADDENDUM.md";

    internal static string Forum => Span("Forum");

    internal static string Client => Span("Client");

    /// <summary>R11.116's refusal of a host whose casing of letters is not the build's.</summary>
    internal static string Tokenizer => Span("Forum and operator", "**R11.116 words.**");

    private static string Span(string label, string anchor = "**R11.182 words.**")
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
