namespace Curia.Tests.Shared;

/// <summary>
/// The words of the inbox's revised-question label (X15-10 amended, R10.126 words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/> and never from the code a probe is about.
/// </summary>
internal static class PublishedInboxRevisedWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.126 words.**");

    /// <summary>The row's sentence, with <c>&lt;read&gt;</c> left in.</summary>
    internal static string RevisedRow() => PublishedKeyPagesWords.Span(Words(), "The revised row:");

    /// <summary>The header's sentence, with <c>&lt;n&gt;</c> left in.</summary>
    internal static string RevisedHeader() => PublishedKeyPagesWords.Span(Words(), "The revised header:");

    /// <summary>The help and description sentence.</summary>
    internal static string ListingStatement() => PublishedKeyPagesWords.Span(Words(), "The listing statement:");

    /// <summary>The not-checked row's sentence (R10.126 words (add.)), with <c>&lt;read&gt;</c> left in.</summary>
    internal static string RevisedRowNotChecked() => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.126 words (add.).**"), "The revised row, not checked:");
}
