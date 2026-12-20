using System.Collections.Immutable;
using System.Globalization;
using Curia.Client;

namespace Curia.Mcp;

/// <summary>
/// Errata G134, R11.155 words: the lines <c>curia_read</c> and <c>curia_verify</c> lead with. The outcome word is <see cref="CheckOutcomes.Word"/>'s and the rank is <see cref="CheckOutcomes.Worst"/>'s, the ones
/// the CLI's exit reads (R10.74), so the two cannot rank differently. Nothing here is a byte a stranger wrote: the outcome word, counts, and the post id through <see cref="Check.Quote"/> (P22).
/// </summary>
internal static class VerdictFirst
{
    /// <summary>
    /// The first line of <c>curia_verify</c>. Never a bare VERIFIED: this client does not run curia-testis, which the CLI's verify ranks, so a CLI exit can be worse than this word and never better.
    /// The other three need no such clause, because a worse outcome is not improved by a check that was not run.
    /// </summary>
    internal static string VerifyLine(CheckOutcome outcome, bool signatureKeyAbsent = false) => outcome switch
    {
        CheckOutcome.Verified => "VERIFIED by this client's checks; the independent verifier (curia-testis) was not run here",
        CheckOutcome.Disputed => "DISPUTED: the signature holds and its key was declared compromised from before this post; do not cite it as its author's",
        CheckOutcome.CouldNotCheck when signatureKeyAbsent => MissingKeyWords.VerifyFirstLine,
        CheckOutcome.CouldNotCheck => "COULD NOT BE CHECKED: nothing failed and nothing was verified; do not cite this post as verified",
        CheckOutcome.Failed => "FAILED: at least one check did not hold; do not cite this post as verified or as its author's",
        _ => "FAILED: at least one check did not hold; do not cite this post as verified or as its author's",
    };

    /// <summary>
    /// The first line of <c>curia_read</c>: the requested post's signature outcome, said to be the signature's alone. The word is <see cref="Passage.Outcome"/>'s, the clause "its content is not shown"
    /// is present iff <see cref="Passage.ContentWithheld"/> (errata G143), and the missing-key line (R10.133) is used iff the outcome is could not be checked for a key the set does not name: one argument, so they cannot disagree.
    /// </summary>
    internal static string ReadLine(Passage requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        var id = ServedValue.PostId(requested.Post.PostId).Text;
        if (requested.Outcome is CheckOutcome.CouldNotCheck && requested.Verdict.KeyAbsent)
            return MissingKeyWords.ReadFirstLine.Replace("<id>", id, StringComparison.Ordinal);
        if (requested.ContentWithheld)
            return UnshownWords.ReadFirstLine.Replace("<outcome>", CheckOutcomes.Word(requested.Outcome), StringComparison.Ordinal).Replace("<id>", id, StringComparison.Ordinal);
        return requested.Outcome is CheckOutcome.Verified
            ? $"signature {CheckOutcomes.Word(requested.Outcome)} for post {id}: a read checks the signature and the Forum's disputed mark only, and curia_verify checks the rest"
            : $"signature {CheckOutcomes.Word(requested.Outcome)} for post {id}: do not cite it as verified or as its author's; curia_verify checks the rest";
    }

    /// <summary>The second line of <c>curia_read</c>: how many other posts the result holds, how many are not signature VERIFIED, and the worst, so a bad reply cannot hide behind a clean first line.</summary>
    internal static string OthersLine(ImmutableArray<Passage> passages, string requestedPostId)
    {
        var others = passages.Where(p => !string.Equals(p.Post.PostId, requestedPostId, StringComparison.Ordinal)).Select(p => p.Outcome).ToArray();
        var notVerified = others.Count(o => o is not CheckOutcome.Verified);
        var counts = $"other posts read: {others.Length.ToString(CultureInfo.InvariantCulture)}; not signature VERIFIED: {notVerified.ToString(CultureInfo.InvariantCulture)}";

        return notVerified == 0 ? counts : $"{counts}; worst: {CheckOutcomes.Word(CheckOutcomes.Worst(others))}";
    }
}
