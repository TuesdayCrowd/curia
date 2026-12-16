namespace Curia.Tests.Shared;

/// <summary>
/// R10.129 words (errata G136) as the errata publishes them, read at test time through <see cref="PublishedKeyPagesWords"/> and never from the code a probe is about: the receipt's lines for a question's and a finding's
/// near-duplicate check, in each state the Forum can leave it in. A probe that needs a line builds it here from the published span and the values it planted.
/// </summary>
internal static class PublishedNearWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.129 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    /// <summary>The command <c>curia</c> names for reading <paramref name="id"/>'s thread, as published.</summary>
    internal static string CliRead(string id) => Span("The read command, `curia`:").Replace("<id>", id, StringComparison.Ordinal);

    /// <summary>The call <c>curia-mcp</c> names for reading <paramref name="id"/>'s thread, as published.</summary>
    internal static string ToolRead(string id) => Span("The read command, `curia-mcp`:").Replace("<id>", id, StringComparison.Ordinal);

    internal static string Annotated(string id, string kind, int cosine, int line, string model, string read) =>
        Span("The annotated line:")
            .Replace("<id>", id, StringComparison.Ordinal).Replace("<kind>", kind, StringComparison.Ordinal)
            .Replace("<cosine>", cosine.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<line>", line.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<model>", model, StringComparison.Ordinal).Replace("<read>", read, StringComparison.Ordinal);

    /// <summary>The none line followed by the paraphrase sentence, as published.</summary>
    internal static string None(string kind, int line, string model) =>
        Span("The none line:")
            .Replace("<kind>", kind, StringComparison.Ordinal)
            .Replace("<line>", line.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<model>", model, StringComparison.Ordinal)
        + " " + ParaphraseSentence();

    internal static string ParaphraseSentence() => Span("The paraphrase sentence, after the none line:");

    internal static string NotRun(string kind, string model) =>
        Span("The not-run line:").Replace("<kind>", kind, StringComparison.Ordinal).Replace("<model>", model, StringComparison.Ordinal);

    internal static string NotStated() => Span("The not-stated line:");

    /// <summary>The member name of the receipt, the one span of the entry that begins <c>near_duplicate</c> and holds no space.</summary>
    internal const string Member = "near_duplicate";
}
