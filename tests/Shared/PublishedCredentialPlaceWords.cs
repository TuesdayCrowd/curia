namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G137 (R10.130 words), read at test time from the errata through <see cref="PublishedKeyPagesWords"/>'s readers and never from the code a probe is about.
/// </summary>
internal static class PublishedCredentialPlaceWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.130 words.**");

    internal static string Place() => PublishedKeyPagesWords.Span(Words(), "The credential place:");

    internal static string PlaceWithLine() => PublishedKeyPagesWords.Span(Words(), "The credential place, with a line:");

    internal static string NotStated() => PublishedKeyPagesWords.Span(Words(), "The credential place, not stated:");

    internal static string Note() => PublishedKeyPagesWords.Span(Words(), "The credential place note:");

    /// <summary>The place a refusal prints for <paramref name="field"/>, from the published templates; <paramref name="line"/> null means no line is stated.</summary>
    internal static string Of(string field, int? line) => (line is { } n ? PlaceWithLine().Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) : Place())
        .Replace("{field}", field, StringComparison.Ordinal);
}
