namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G115 (R10.115 words), read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about. Built on <see cref="PublishedKeyPagesWords"/>, which finds a
/// paragraph by its anchor and a span by its italic label and asserts the count of each.
/// </summary>
internal static class PublishedOperatorContact
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.115 words.**");

    internal static string Published() => PublishedKeyPagesWords.Span(Words(), "The line, published:");

    internal static string NotPublished() => PublishedKeyPagesWords.Span(Words(), "The line, none published:");

    internal static string NotStated() => PublishedKeyPagesWords.Span(Words(), "The line, not stated:");

    /// <summary>The published line for a value, as a client prints it: the value as a display literal where the template holds <c>&lt;value&gt;</c>.</summary>
    internal static string PublishedFor(string value) => Published().Replace("<value>", Curia.Canon.Json.DisplayLiteral.Of(value), StringComparison.Ordinal);
}
