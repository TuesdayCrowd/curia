using System.Globalization;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G110 (R10.111 words) as the errata publishes them, read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers
/// and never from the code a probe is about. A figure is formatted the way the clients format it (an integer with thousands separators), and the four caps' figures are R6.39's own numbers, read by
/// <c>PublishedAdmitLimits</c> from the white paper and not from <c>AdmitLimits</c>, so a probe that fills a span fills it with what the published text says.
/// </summary>
internal static class PublishedAdmitWords
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.111 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string Figure(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static string Rev() => PublishedKeyPagesWords.Paragraph("**R10.111 words (rev.).**");

    private static string RevSpan(string label) => PublishedKeyPagesWords.Span(Rev(), label);

    /// <summary>The remedy sentence the string cap and the submission cap end with (R10.111 words (rev.)).</summary>
    internal static string Remedy() => RevSpan("The remedy, in the string cap and the submission cap:");

    /// <summary>The CLI's next step, printed after the page (the command exits 3).</summary>
    internal static string CliNext() => RevSpan("The next step, curia, printed after the page and exit 3:");

    /// <summary>The adapter's next step, printed after the page.</summary>
    internal static string McpNext() => RevSpan("The next step, curia-mcp, after the page:");

    private static string Fill(string template, long n, long figure, string? member = null) =>
        template
            .Replace("<remedy>", Remedy(), StringComparison.Ordinal)
            .Replace("<n>", Figure(n), StringComparison.Ordinal)
            .Replace("<figure>", Figure(figure), StringComparison.Ordinal)
            .Replace("<member>", member ?? "<member>", StringComparison.Ordinal);

    internal static string StringCap(string member, long n, long figure) => Fill(RevSpan("The string cap:"), n, figure, member);

    internal static string SubmissionCap(long n, long figure) => Fill(RevSpan("The submission cap:"), n, figure);

    internal static string DepthCap(long n, long figure) => Fill(RevSpan("The depth cap:"), n, figure);

    internal static string MembersCap(long n, long figure) => Fill(Span("The members cap:"), n, figure);

    internal static string Other() => Span("Any other refusal of the admission check:");

    /// <summary>The five templates, unfilled, for the probes that hold a source out of them (RM9) and for the vacuity check (five, none empty).</summary>
    internal static string[] Templates()
    {
        string[] revised = ["The string cap:", "The submission cap:", "The depth cap:"];
        string[] kept = ["The members cap:", "Any other refusal of the admission check:"];
        return [.. revised.Select(RevSpan), .. kept.Select(Span)];
    }
}
