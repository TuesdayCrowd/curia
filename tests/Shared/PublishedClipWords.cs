namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G151 (R10.143 words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the code a probe is about. The one span is found by its
/// italic label, exactly one.
/// </summary>
internal static class PublishedClipWords
{
    /// <summary>The help sentence the board's help draws for the clip's mark (R10.143 words, the one span).</summary>
    internal static string HelpSentence => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.143 words.**"), "The clip's help sentence:");

    /// <summary>The one-row legend the board's footer draws where the index draws the mark (R10.143 words, the second span).</summary>
    internal static string Legend => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.143 words.**"), "The clip's legend:");
}
