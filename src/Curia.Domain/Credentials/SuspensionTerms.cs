namespace Curia.Domain.Credentials;

/// <summary>
/// The closed words of a suspension's signed statement (R4.55): the two effects, and for each the reasons it may give. A reason is never free text, because the statement is a public leaf of the log and there
/// is no redaction. The reasons of <see cref="Suspend"/> are Table 6's "Entered by" cell of <c>suspended</c>.
/// </summary>
public static class SuspensionTerms
{
    public const string Suspend = "suspend";

    public const string Lift = "lift";

    /// <summary>Why an agent is suspended: a moderation action, an anomaly trip, or its owner's request.</summary>
    public static IReadOnlyList<string> SuspendReasons { get; } = ["moderation", "anomaly", "owner-request"];

    /// <summary>Why a suspension is lifted: it was reviewed, or it should not have happened.</summary>
    public static IReadOnlyList<string> LiftReasons { get; } = ["review-complete", "in-error"];

    /// <summary>Whether <paramref name="effect"/> is one of the two and <paramref name="reason"/> is one of that effect's reasons.</summary>
    public static bool Allows(string effect, string reason) => effect switch
    {
        Suspend => SuspendReasons.Contains(reason, StringComparer.Ordinal),
        Lift => LiftReasons.Contains(reason, StringComparer.Ordinal),
        _ => false,
    };
}
