namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G105 (R10.108 words) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through
/// <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the code a probe is about. The sentence is composed here from its spans, so a
/// probe compares what a client prints with a different artifact from <c>LimitWording</c>.
/// </summary>
internal static class PublishedLimitWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.108 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    /// <summary>The Forum's own key-act limit's type, the edge's, and the token route's, in the order the errata gives them.</summary>
    internal static string[] Types()
    {
        var types = Span("The types:").Split(", ");
        return types.Length == 3 ? types : throw new InvalidOperationException($"R10.108 words names {types.Length} types, expected three");
    }

    /// <summary>The limiter's name for a problem type, as the errata gives it.</summary>
    internal static string Limiter(string type)
    {
        var types = Types();
        if (string.Equals(type, types[0], StringComparison.Ordinal)) return Span("The limiter, a key act:");
        if (string.Equals(type, types[1], StringComparison.Ordinal)) return Span("The limiter, the edge:");
        if (string.Equals(type, types[2], StringComparison.Ordinal)) return Span("The limiter, a token request:");
        return Span("The limiter, any other limit:");
    }

    /// <summary>The wait clause for a stated wait of <paramref name="seconds"/> (already capped at 60), or empty for none stated or zero.</summary>
    internal static string Wait(int? seconds) => seconds switch
    {
        null or <= 0 => string.Empty,
        1 => Span("The wait clause, 1 second:"),
        >= 60 => Span("The wait clause, 60 or more seconds:"),
        _ => Span("The wait clause, 2 to 59 seconds:").Replace("<n>", seconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
    };

    /// <summary>The whole sentence for a problem type and a stated wait.</summary>
    internal static string Sentence(string type, int? seconds) =>
        Span("The sentence, with the limiter and the wait clause where the answer stated one:")
            .Replace("<limiter>", Limiter(type), StringComparison.Ordinal)
            .Replace("<wait>", Wait(seconds), StringComparison.Ordinal);
}
