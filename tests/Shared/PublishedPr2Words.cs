namespace Curia.Tests.Shared;

/// <summary>
/// The words of the client words and readers stage after the fifteenth exercise (errata G130, R10.125 words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/>'s paragraph
/// and span readers and never from the code a probe is about. Each span is found by its italic label, exactly one.
/// </summary>
internal static class PublishedPr2Words
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.125 words.**");

    internal static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string CredentialTitleInstruction() => Span("The credential title instruction:");

    internal static string CredentialOffsetNote() => Span("The credential offset note:");

    internal static string AuthorFilter() => Span("The author filter:");

    internal static string WholeText() => Span("The whole text:");

    internal static string ThreadPointer() => Span("The thread pointer, on an answer's row:");

    internal static string AuthorRow() => Span("The author row:");

    internal static string OwnerVerified() => Span("The owner clause, verified:");

    internal static string OwnerNotVerified() => Span("The owner clause, not verified:");

    /// <summary>Every label, in the order the errata publishes them; a label removed turns a probe red by name.</summary>
    internal static readonly string[] Labels =
    [
        "The credential title instruction:", "The credential offset note:", "The author filter:", "The whole text:", "The thread pointer, on an answer's row:",
        "The author row:", "The owner clause, verified:", "The owner clause, not verified:",
    ];
}
