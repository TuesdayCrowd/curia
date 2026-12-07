using System.Globalization;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G108 (R10.110 words) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span
/// readers and never from the code a probe is about (RM9). A probe that needs one of these sentences reads it here and does not type it.
/// </summary>
internal static class PublishedMineWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.110 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string Statement() => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.110 words (rev.).**"), "The statement, once per page:");

    internal static string Replies(int n) => Span("The replies clause:").Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string RepliesNotStated() => Span("The replies clause, not stated:");

    internal static string Accepted(string instant) => Span("The accepted clause:").Replace("<instant>", instant, StringComparison.Ordinal);

    internal static string StandingLine() => Span("The standing line, the clauses joined by `; `:");

    internal static string CursorLabel() => Span("The cursor line:");

    internal static string PositionLabel(long n) => Span("The log position line:").Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string Empty() => Span("The empty page:");

    internal static string OlderForum() => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.110 words (rev.).**"), "The older Forum:");

    /// <summary>Every span a test source must not hold a copy of (RM9).</summary>
    internal static string[] AllSpans() => [Statement(), Empty(), OlderForum()];
}
