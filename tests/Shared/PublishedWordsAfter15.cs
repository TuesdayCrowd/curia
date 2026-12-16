namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G135 (R10.128 words) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span
/// readers and never from the code a probe is about (RM9). A probe that needs one of these sentences reads it here and does not type it.
/// </summary>
internal static class PublishedWordsAfter15
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.128 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string TierSentence(string tier) => tier switch
    {
        "T1" => Span("The T1 sentence:"),
        "T2" => Span("The T2 sentence:"),
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "the errata states a sentence for T1 and T2"),
    };

    internal static string Recorded() => Span("The recorded line:");

    internal static string AcceptedOne(string id) => Span("The accepted line, one accepted:").Replace("<id>", id, StringComparison.Ordinal);

    internal static string AcceptedNone(int n) => Span("The accepted line, none:").Replace("<n>", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string AcceptedNotStated(int unreadable) => Span("The accepted line, not stated:").Replace("<u>", unreadable.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string AddLine(string command) => Span("The add line:").Replace("<command>", command, StringComparison.Ordinal);

    internal static string Answering(string command) => Span("The answering clause:").Replace("<command>", command, StringComparison.Ordinal).Replace("<T1 sentence>", TierSentence("T1"), StringComparison.Ordinal);

    internal static string ExclusionsGloss() => Span("The exclusions gloss:");

    internal static string RevisionNotServed() => Span("The revision not served clause:");

    internal static string NoHeadClosing() => Span("The no-head closing:");
}
