namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G152 (R10.95 words (rev.); R11.79 (rev. 2) words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from
/// the code a probe is about. Each span is found by its italic label, exactly one.
/// </summary>
internal static class PublishedRecheckFormWords
{
    private const string UnknownAnchor = "**R10.95 words (rev.).**";

    private const string KeptActAnchor = "**R11.79 (rev. 2) words (a kept act whose header names no kind this client writes).**";

    /// <summary>The instant sentence of the <c>unknown</c> line, <c>&lt;instant&gt;</c> left in (R10.95 words (rev.); unchanged from R10.95 words).</summary>
    internal static string InstantSentence => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(UnknownAnchor), "The instant sentence:");

    /// <summary>The one constant sentence an <c>unknown</c> line for a value that is not a digest holds after the instant sentence (R10.95 words (rev.)).</summary>
    internal static string SentenceAfterTheInstant => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(UnknownAnchor), "The sentence after it:");

    /// <summary>The whole text after the quoted value: the instant sentence at <paramref name="instant"/>, a space, and the sentence after it.</summary>
    internal static string LineAfterTheValue(string instant) => InstantSentence.Replace("<instant>", instant, StringComparison.Ordinal) + " " + SentenceAfterTheInstant;

    /// <summary>The reason a kept act whose header names a kind the client does not write is refused for (R11.79 (rev. 2) words).</summary>
    internal static string KeptActKindReason => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(KeptActAnchor), "The refusal's reason:");

    private const string RevisionAnchor = "**R11.47 words (rev.).**";

    /// <summary>R11.47 words (rev.): the honest refusal's sentence before its command, <c>&lt;id&gt;</c> left in.</summary>
    internal static string RevisionBeforeTheCommand => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(RevisionAnchor), "The sentence before the command:");

    /// <summary>R11.47 words (rev.): the command, <c>&lt;id&gt;</c> left in.</summary>
    internal static string RevisionCommand => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(RevisionAnchor), "The command:");

    /// <summary>R11.47 words (rev.): what follows the command.</summary>
    internal static string RevisionAfterTheCommand => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(RevisionAnchor), "The sentence after it:");

    /// <summary>R11.47 words (rev.): the refusal for an id that is not of the form, <c>&lt;value&gt;</c> left in.</summary>
    internal static string RevisionNotAnId => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(RevisionAnchor), "The sentence for an id that is not of the form:");

    /// <summary>The honest refusal for <paramref name="id"/>: the sentence, the command in a code span, and what follows it.</summary>
    internal static string RevisionHonest(string literal, string id) =>
        RevisionBeforeTheCommand.Replace("<id>", literal, StringComparison.Ordinal) + " `" + RevisionCommand.Replace("<id>", id, StringComparison.Ordinal) + "`" + RevisionAfterTheCommand;

    /// <summary>The code span after the italic <paramref name="label"/> written between double backticks (a span that holds code spans of its own), exactly one in <paramref name="paragraph"/>.</summary>
    private static string DoubleSpan(string paragraph, string label)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*" + System.Text.RegularExpressions.Regex.Escape(label) + @"\* ``(.+?)``(?!`)", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        return matches.Count == 1 ? matches[0].Groups[1].Value : throw new InvalidOperationException($"the errata yields {matches.Count} spans for \"{label}\", expected one");
    }

    private const string ResendAnchor = "**R11.81 words (rev.).**";

    private const string PointerAnchor = "**R10.125 words (rev.).**";

    /// <summary>R11.81 words (rev.): the first line of a resend's already-recorded answer, <c>&lt;value&gt;</c> left in.</summary>
    internal static string ResendFirstLine => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(ResendAnchor), "The first line:");

    /// <summary>R11.81 words (rev.): the second sentence for a post id of the form, <c>&lt;id&gt;</c> left in.</summary>
    internal static string ResendSentenceForAnId => DoubleSpan(PublishedKeyPagesWords.Paragraph(ResendAnchor), "The sentence for a post id of the form:");

    /// <summary>R11.81 words (rev.): the second sentence for a value that is not of the form, <c>&lt;value&gt;</c> left in.</summary>
    internal static string ResendSentenceNotAnId => DoubleSpan(PublishedKeyPagesWords.Paragraph(ResendAnchor), "The sentence for a value that is not of the form:");

    /// <summary>R10.125 words (rev.): the command line's thread pointer for a parent of the form, <c>&lt;id&gt;</c> left in.</summary>
    internal static string PointerForAnId => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(PointerAnchor), "The pointer on the command line for a parent of the form:");

    /// <summary>R10.125 words (rev.): the tool's thread pointer for a parent of the form, <c>&lt;id&gt;</c> left in.</summary>
    internal static string ToolPointerForAnId => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(PointerAnchor), "The pointer on the tool for a parent of the form:");

    /// <summary>R10.125 words (rev.): the thread pointer, on the command line and on the tool, for a parent that is not of the form, <c>&lt;value&gt;</c> left in.</summary>
    internal static string PointerNotAnId => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(PointerAnchor), "The pointer, on the command line and on the tool, for a parent that is not of the form:");

    /// <summary>A value as the sentences show it: a display literal, cut at 80 code units with the count of those not shown where it was longer (<c>ServedValue.NameCap</c>, written out here).</summary>
    internal static string Shown(string value)
    {
        const int Cap = 80;
        if (value.Length <= Cap) return Curia.Canon.Json.DisplayLiteral.Of(value);
        var keep = Cap;
        if (char.IsHighSurrogate(value[keep - 1])) keep--;
        return Curia.Canon.Json.DisplayLiteral.Of(value[..keep]) + " (characters not shown: " + (value.Length - keep).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
    }
}
