using System.Globalization;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G107 (R10.109 words, R10.108 words (rev.)) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through
/// <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the code a probe is about. A probe that needs one of these sentences reads it here and does not
/// type it (RDM1 fails the build if a test source holds a copy).
/// </summary>
internal static class PublishedMisreadWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.109 words.**");

    private static string Rev() => PublishedKeyPagesWords.Paragraph("**R10.108 words (rev.).**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    private static string RevSpan(string label) => PublishedKeyPagesWords.Span(Rev(), label);

    /// <summary>The clause that replaces the base's measured-corpus phrase in the floor sentence.</summary>
    internal static string FloorClause() => Span("The floor clause, in place of the base's measured-corpus phrase:");

    /// <summary>The CLI's label for the page's position, with its number.</summary>
    internal static string PositionLabel(long n) => Span("The position label:").Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string PositionStatement() => Span("The position statement:");

    /// <summary>The shipped authors clause (candidate B) for <paramref name="n"/> authors.</summary>
    internal static string AuthorsClause(int n) => Span("The authors clause, shipped (candidate B):").Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>A line template in which <c>{AUTHORS:n}</c> stands for the shipped authors clause of <c>n</c> authors, so a probe that states a whole line need not type the clause.</summary>
    internal static string Fill(string template) =>
        System.Text.RegularExpressions.Regex.Replace(
            template, @"\{AUTHORS:(\d+)\}", m => AuthorsClause(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    internal static string AuthorsNotStated() => Span("The authors clause, not stated (unchanged):");

    internal static string ListingStatement() => Span("The listing statement, authors:");

    internal static string InboxNameSentence() => Span("The inbox name sentence:");

    internal static string HitStatement() => Span("The hit statement:");

    /// <summary>The act kinds line for acts given as (log index, kind word).</summary>
    internal static string ActKindsLine(IEnumerable<(long Index, string Kind)> acts) =>
        Span("The act kinds line, where the profile holds an act:").Replace(
            "<list>",
            string.Join(
                Span("The act kinds line, the join:"),
                acts.Select(a => Span("The act kinds line, one act:").Replace("<i>", a.Index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("<kind>", a.Kind, StringComparison.Ordinal))),
            StringComparison.Ordinal);

    internal static string KeyActWait() => RevSpan("The wait clause, none stated, the Forum's key-act budget:");

    internal static string Repeat(bool waitStated) => waitStated ? RevSpan("The repeat clause, the answer stated a wait:") : RevSpan("The repeat clause, the answer stated no wait:");

    internal static string Address() => RevSpan("The address clause, the edge's limit and the token route's:");

    internal static string Resend() => RevSpan("The resend clause, a signed act kept:");

    internal static string ExitClause() => RevSpan("The exit clause, the CLI only:");

    internal static string SentenceTemplate() => RevSpan("The sentence, with the limiter, the wait clause where the answer stated one and the clauses a limit adds:");

    /// <summary>Every span of the two paragraphs a test source must not hold a copy of (RDM1).</summary>
    internal static string[] AllSpans() =>
    [
        FloorClause(), PositionStatement(), PositionLabel(0).Replace("0", "<n>", StringComparison.Ordinal), ListingStatement(), InboxNameSentence(), HitStatement(),
        KeyActWait(), Repeat(false), Repeat(true), Address(), Resend(), ExitClause(),
    ];
}
