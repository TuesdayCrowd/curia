namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G113 (R10.113, R11.140: R6.75 words (rev. 3), R6.77 words (rev. 2), R12.11 (add.) (rev. 3) words, R10.110 words (rev.), R10.111 words (rev.)) as the errata publishes them, read at test time from
/// <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the code a probe is about. A probe that needs one of these sentences reads it
/// here and does not type it (RDN1 fails the build if a test source holds a copy).
/// </summary>
internal static class PublishedRound2Words
{
    private static string Positionless() => PublishedKeyPagesWords.Paragraph("**R6.75 words (rev. 3).**");

    private static string CrossClass() => PublishedKeyPagesWords.Paragraph("**R6.77 words (rev. 2).**");

    private static string Begin() => PublishedKeyPagesWords.Paragraph("**R12.11 (add.) (rev. 3) words.**");

    /// <summary>The class glossary, said at the head of each note and once in the <c>lifecycle-audit</c> help.</summary>
    internal static string ClassGlossary() => PublishedKeyPagesWords.Span(Positionless(), "The class glossary, said at the head of each note and in the help:");

    internal static string PositionlessNote() => PublishedKeyPagesWords.Span(Positionless(), "The audit's note, printed once after the last `positionless` line and never when none was printed:");

    internal static string PositionlessHelp() => PublishedKeyPagesWords.Span(Positionless(), "The `lifecycle-audit` help's sentence, which replaces R6.75 words (rev. 2)'s and follows the class glossary in the paragraph:");

    internal static string CrossClassNote() => PublishedKeyPagesWords.Span(CrossClass(), "The audit's note, printed once after the last `cross-class` line and never when none was printed:");

    internal static string OperatorBegin() => PublishedKeyPagesWords.Span(Begin(), "Beneath the title line:");

    internal static string OperatorConnection() => PublishedKeyPagesWords.Span(Begin(), "After \"(required)\" in the `CURIA_EVENTS_POSTGRES` entry:");

    internal static string OperatorLifecycle() => PublishedKeyPagesWords.Span(Begin(), "At the end of the `Curia__Lifecycle__Enabled` entry:");

    internal static string MineStatement() => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph("**R10.110 words (rev.).**"), "The statement, once per page:");

    /// <summary>Every span of the paragraphs of G113 a test source must not hold a copy of (RDN1).</summary>
    internal static string[] AllSpans() =>
    [
        ClassGlossary(), PositionlessNote(), PositionlessHelp(), CrossClassNote(), OperatorBegin(), OperatorConnection(), OperatorLifecycle(),
        MineStatement(), PublishedAdmitWords.Remedy(), PublishedAdmitWords.CliNext(), PublishedAdmitWords.McpNext(),
    ];
}
