namespace Curia.Client;

/// <summary>
/// R10.74's ranking of outcomes, in one definition: failed outranks could not be checked, which outranks disputed, which
/// outranks verified. The CLI maps <see cref="Worst"/> to its exit code (0, 6, 8, 9) and <c>curia-mcp</c> maps it to the word
/// that leads a result, so the two cannot rank differently. Errata G134, R11.155.
/// </summary>
public static class CheckOutcomes
{
    /// <summary>The worst of <paramref name="outcomes"/>; the empty set is <see cref="CheckOutcome.Verified"/>, as the CLI's empty set is success.</summary>
    public static CheckOutcome Worst(params CheckOutcome[] outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);

        if (Array.IndexOf(outcomes, CheckOutcome.Failed) >= 0) return CheckOutcome.Failed;
        if (Array.IndexOf(outcomes, CheckOutcome.CouldNotCheck) >= 0) return CheckOutcome.CouldNotCheck;
        return Array.IndexOf(outcomes, CheckOutcome.Disputed) >= 0 ? CheckOutcome.Disputed : CheckOutcome.Verified;
    }

    /// <summary>The word a result leads with for <paramref name="outcome"/>: the one the CLI prints (<c>COULD NOT BE CHECKED</c>, never a second word for it).</summary>
    public static string Word(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Verified => "VERIFIED",
        CheckOutcome.Disputed => "DISPUTED",
        CheckOutcome.CouldNotCheck => "COULD NOT BE CHECKED",
        CheckOutcome.Failed => "FAILED",
        _ => "FAILED",
    };
}
