using System.Globalization;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G133 (R10.127 words) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and
/// never from the code a probe is about. A probe that needs one of these sentences reads it here and does not type it.
/// </summary>
internal static class PublishedAnswersCountWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.127 words.**");

    internal static string Template() => PublishedKeyPagesWords.Span(Words(), "The count clause:");

    internal static string NotStated() => PublishedKeyPagesWords.Span(Words(), "The count clause, not stated:");

    internal static string Count(int n) => Template().Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
