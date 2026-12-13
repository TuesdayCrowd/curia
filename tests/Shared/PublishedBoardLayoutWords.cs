namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G121 (R10.121 words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the
/// code a probe is about (BDL7). Each span is found by its italic label, exactly one.
/// </summary>
internal static class PublishedBoardLayoutWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.121 words.**");

    internal static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    /// <summary>Every label of R10.121 words, in the order the errata publishes them; a label removed turns a probe red by name.</summary>
    internal static readonly string[] Labels =
    [
        "The pinned row:", "Outcome, signature held:", "Outcome, disputed:", "Outcome, not checked:", "Outcome, failed:", "The key clause:",
        "The key clause where the key set states no status:", "The key clause where the key set was not read:", "The acceptance:", "A comment's place:",
        "A revision's place:", "A revision the Forum does not place:", "The original's clause:", "A comment whose parent names no card:", "A failed card:",
        "An unchecked card:", "A disputed card:", "The order:", "The continued mark:", "The window too small:", "Its way out:", "An unknown layout variable:",
    ];
}
