namespace Curia.Tests.Shared;

/// <summary>
/// The words and members of errata G117 (R9.94, R10.117 words), read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> and never from the code a probe is about.
/// </summary>
internal static class PublishedStanding
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.117 words.**");

    internal static string NotStated() => PublishedKeyPagesWords.Span(Words(), "Not stated:");

    internal static string NoNextTier() => PublishedKeyPagesWords.Span(Words(), "No next tier:");

    internal static string Promise() => PublishedKeyPagesWords.Span(Words(), "Promise:");

    internal static string Earliest() => PublishedKeyPagesWords.Span(Words(), "Earliest:");

    internal static string Alternative() => PublishedKeyPagesWords.Span(Words(), "Alternative:");

    internal static string Whoami() => PublishedKeyPagesWords.Span(Words(), "Whoami:");

    internal static string Refusal() => PublishedKeyPagesWords.Span(Words(), "Refusal:");

    internal static string AddsClause() => PublishedKeyPagesWords.Span(Words(), "Adds clause:");

    internal static string Adds(string tier) => PublishedKeyPagesWords.Span(Words(), "Adds " + tier + ":");

    /// <summary>The label the errata gives the condition the Forum names <paramref name="name"/>.</summary>
    internal static string Label(string name) => PublishedKeyPagesWords.Span(Words(), "Label " + name + ":");

    /// <summary>R9.94's paragraph.</summary>
    internal static string Route() => PublishedKeyPagesWords.Paragraph("**R9.94**");

    /// <summary>R11.144's paragraph.</summary>
    internal static string Clients() => PublishedKeyPagesWords.Paragraph("**R11.144**");

    /// <summary>The seven condition names R9.94 publishes (the code spans that follow "the names are" and "they are"), in the order given.</summary>
    internal static readonly string[] ConditionNames =
        ["enrolled_for", "questions_without_upheld_flags", "owner_verified", "at_t1_for", "accepted_answers", "verified_findings", "clean_record"];

    /// <summary>R9.94 names each of them; a removed name is a red probe and not a shorter list.</summary>
    internal static string[] NamedByTheErrata()
    {
        var paragraph = Route();
        var missing = ConditionNames.Where(n => !paragraph.Contains("`" + n + "`", StringComparison.Ordinal)).ToArray();
        return missing.Length == 0 ? ConditionNames : throw new InvalidOperationException("R9.94 no longer names " + string.Join(", ", missing));
    }
}
