using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G114 (R10.114 words) and the list of refusals R11.101 says a client reads the key set after, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the
/// code a probe is about. Built on <see cref="PublishedKeyPagesWords"/>, which finds a paragraph by its anchor and a span by its italic label and asserts the count of each.
/// </summary>
internal static partial class PublishedRefusedTokenPage
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.114 words.**");

    internal static string NoneHeldLine() => PublishedKeyPagesWords.Span(Words(), "The line, no key held that the Forum serves:");

    internal static string HeldLine() => PublishedKeyPagesWords.Span(Words(), "The line, a held key the Forum serves:");

    internal static string Meaning() => PublishedKeyPagesWords.Span(Words(), "What it means:");

    internal static string RemedyHeld() => PublishedKeyPagesWords.Span(Words(), "The remedy, a held key:");

    internal static string RemedyNone() => PublishedKeyPagesWords.Span(Words(), "The remedy, none held:");

    internal static string NoToken() => PublishedKeyPagesWords.Span(Words(), "The tools that need no token:");

    internal static string Closing() => PublishedKeyPagesWords.Span(Words(), "The closing sentence:");

    internal static string Unreadable() => PublishedKeyPagesWords.Span(Words(), "The key set could not be read:");

    /// <summary>The refusals R11.101 says a client reads the key set after: the code spans of the clause "a client that reads the key set after ... (R4.39)". The count is asserted.</summary>
    internal static string[] Triggers()
    {
        var paragraph = PublishedKeyPagesWords.Paragraph("**R11.101**");
        var clause = Clause().Match(paragraph);
        if (!clause.Success) throw new InvalidOperationException("the errata's R11.101 no longer holds the clause \"a client that reads the key set after ... (R4.39)\"");
        var spans = Regex.Matches(clause.Groups[1].Value, "`([^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Value).ToArray();
        return spans.Length == 3 ? spans : throw new InvalidOperationException($"the errata's R11.101 clause lists {spans.Length} refusals, expected three");
    }

    [GeneratedRegex(@"a client that reads the key set after (.+?) \(R4\.39\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Clause();
}
