namespace Curia.Application.Projections;

/// <summary>
/// Errata G120, R10.120 words and R11.147 words: the one definition of every sentence of the restore check and of the Forum's refusal to start on a log its own signed head contradicts, so the two are not
/// two spellings. A probe reads the errata's spans and compares them with these. No sentence here carries a payload member, a key, a root or a connection.
/// </summary>
public static class RestoreCheckWording
{
    /// <summary>The Forum's refusal to start (R11.147): it names the verb and quotes no row, key, root or size.</summary>
    public const string StartRefusal =
        "the log disagrees with its own signed head; run curia-operator restore-check against the restored copy and the heads you kept off this host, and do not start this Forum on it";

    public const string FewerRows = "fewer rows than the head states";

    public const string RootDiffers = "the rows' root is not the head's root";

    public const string NotVerifiedReason = "not verified under the announced key";

    public const string NotDetermined = "which positions inside this interval are missing is not determined: the interval is exact, the hole inside it is not";

    public const string Rollback =
        "a source whose rows agree with every head it holds can still be a restore to an earlier point: only a retained head larger than its rows says so, and none was given";

    public const string TailNote = "not an error; a head is signed at most every 15 minutes with the shipped timer and R6.24 allows 60";

    public static string Reason(HeadVerdictKind kind) => kind switch
    {
        HeadVerdictKind.FewerRowsThanTheHeadStates => FewerRows,
        HeadVerdictKind.RootDiffers => RootDiffers,
        HeadVerdictKind.NotVerified => NotVerifiedReason,
        HeadVerdictKind.Malformed => "not a head",
        HeadVerdictKind.LeafUncomputable => "a row inside its range has no computable leaf",
        HeadVerdictKind.Agrees => "agrees",
        _ => "agrees",
    };
}
