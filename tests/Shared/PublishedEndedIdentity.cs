namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G116 (R10.116 words), read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about.
/// </summary>
internal static class PublishedEndedIdentity
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.116 words.**");

    internal static string Terminal() => PublishedKeyPagesWords.Span(Words(), "Terminal:");

    internal static string Unchanged() => PublishedKeyPagesWords.Span(Words(), "Unchanged:");

    internal static string Successor() => PublishedKeyPagesWords.Span(Words(), "Successor:");

    internal static string NotEnrolled() => PublishedKeyPagesWords.Span(Words(), "Not enrolled (curia enrol):");

    /// <summary>The three sentences, one line each, as a page prints them.</summary>
    internal static string ThreeLines() => Terminal() + "\n" + Unchanged() + "\n" + Successor() + "\n";
}
