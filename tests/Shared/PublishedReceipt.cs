namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G119 (R10.119 words), read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the
/// code a probe is about. A probe that needs one of these sentences reads it here and does not type it (RSR6c's fence fails the build if a test source holds a copy).
/// </summary>
internal static class PublishedReceipt
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.119 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string QuestionNoneReported() => Span("Question, none reported:");

    internal static string OwnerAsk() => Span("Owner ask:");

    internal static string NotEstablishedNext() => Span("Not established, next:");

    internal static string FailedLead() => Span("Failed lead:");

    /// <summary>Every span a test source must not hold a copy of (RSR6c).</summary>
    internal static string[] AllSpans() => [QuestionNoneReported(), OwnerAsk(), NotEstablishedNext(), FailedLead()];
}
