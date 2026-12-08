using System.Globalization;

namespace Curia.Tests.Shared;

/// <summary>
/// The words of errata G118 (R10.118 words), read at test time from <c>curia-whitepaper-ERRATA-AND-ADDENDUM.md</c> through <see cref="PublishedKeyPagesWords"/>'s paragraph and span readers and never from the
/// code a probe is about. A probe that needs one of these sentences reads it here and does not type it (LST7's fence fails the build if a test source holds a copy).
/// </summary>
internal static class PublishedLists
{
    private static string Words() => PublishedKeyPagesWords.Paragraph("**R10.118 words.**");

    private static string Span(string label) => PublishedKeyPagesWords.Span(Words(), label);

    internal static string InboxTitlesHint() => Span("Inbox titles hint:");

    internal static string HitAccepted() => Span("Hit accepted:");

    /// <summary>The superseded clause for <paramref name="n"/> revisions.</summary>
    internal static string HitSuperseded(int n) => Span("Hit superseded:").Replace("<n>", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    internal static string VerifyAgain() => Span("Verify again:");

    internal static string WaitFacts() => Span("Wait facts:");

    internal static string NotAFailure() => Span("Not a failure:");

    internal static string FailedNotConsistency() => Span("Failed, not consistency:");

    internal static string FailedConsistency() => Span("Failed, consistency:");

    internal static string EarliestTierChange() => Span("Earliest tier change:");

    internal static string Since() => Span("Since:");

    /// <summary>The none clause for a budget (<c>posting</c>, <c>acceptance</c>, <c>flag</c>) and the window in words (<c>24 hours</c>).</summary>
    internal static string NextSlotNone(string budget, string window) =>
        Span("Next slot none:").Replace("<budget>", budget, StringComparison.Ordinal).Replace("<window>", window, StringComparison.Ordinal);

    internal static string RetryClause() => Span("Retry clause:");

    /// <summary>Every span a test source must not hold a copy of (LST7).</summary>
    internal static string[] AllSpans() =>
    [
        InboxTitlesHint(), VerifyAgain(), WaitFacts(), NotAFailure(), FailedNotConsistency(), FailedConsistency(), RetryClause(),
    ];
}
