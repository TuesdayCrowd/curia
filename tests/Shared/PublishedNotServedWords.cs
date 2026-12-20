using System.Text.RegularExpressions;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G142 (R10.135, R12.27) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/> and never from the code a probe
/// is about: each span of the paragraph whose line begins <c>**R10.135 words.**</c> by the italic label that opens it, and R12.27's one sentence, the first code span after <c>**R12.27 words.**</c> (the paragraph's italic note
/// after it is not part of the sentence). A paragraph or a label that is missing or duplicated fails by name. <c>&lt;read&gt;</c> and <c>&lt;m&gt;</c> are left in the spans that carry them.
/// </summary>
internal static class PublishedNotServedWords
{
    private const string WordsParagraph = "**R10.135 words.**";
    private const string OperatorParagraph = "**R12.27 words.**";

    /// <summary>R10.135 words: the row of a question whose every revision is not served, with <c>&lt;read&gt;</c> left in.</summary>
    internal static string NotServedRow => Span("The not-served row:");

    /// <summary>R10.135 words: the clause appended to a revised row that has another branch the Forum lists and does not serve.</summary>
    internal static string BranchClause => Span("A branch not served, after the revised row:");

    /// <summary>R10.135 words: the header's sentence, with <c>&lt;m&gt;</c> left in.</summary>
    internal static string NotServedHeader => Span("The not-served header:");

    /// <summary>R10.135 words: the sentence the help of <c>curia inbox</c> and the description of <c>curia_inbox</c> carry.</summary>
    internal static string ListingStatement => Span("The listing statement (add.):");

    /// <summary>R10.135 words: the exit statement the help and the description carry.</summary>
    internal static string ExitStatement => Span("The exit statement (add.):");

    /// <summary>R12.27 words: the one sentence the operator's <c>moderate</c> help and the hosted-instance runbook carry.</summary>
    internal static string OperatorSentence
    {
        get
        {
            var paragraph = PublishedKeyPagesWords.Paragraph(OperatorParagraph);
            var matches = Regex.Matches(paragraph, @"^\*\*R12\.27 words\.\*\* `([^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            return matches.Count == 1 ? matches[0].Groups[1].Value : throw new InvalidOperationException($"the errata yields {matches.Count} sentences after {OperatorParagraph}, expected one");
        }
    }

    private static string Span(string label) => PublishedKeyPagesWords.Span(PublishedKeyPagesWords.Paragraph(WordsParagraph), label);
}
