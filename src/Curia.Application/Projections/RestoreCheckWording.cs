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

    /// <summary>What reaches past the end (R10.120 words, cold-read round 1): the first level-0 index of the stored nodes, and the last row's index.</summary>
    public const string EvidenceNodes = "stored nodes reach level-0 index {0}, past the last row (index {1})";

    /// <summary>The posture cursor's seq and the log's last seq.</summary>
    public const string EvidencePostureCursor = "the posture cursor is at seq {0}, past the log's last seq {1}";

    /// <summary>How many ledger rows name a seq past the log's last, and that last seq.</summary>
    public const string EvidenceLedgerRows = "{0} ledger row(s) name a seq past the log's last seq {1}";

    public const string CutBack =
        "this copy appears to have been cut back from a longer log: its rows agree with its own heads, and that does not rule this out";

    public const string CutBackClosing =
        "find a newer backup, or the retained head of the longer log, and run restore-check again with --retained-head; do not start this Forum on this copy until then";

    public const string DamagedClosing =
        "do not start this Forum on a damaged copy, and keep every copy with this report; if you hold another copy, run restore-repair over every copy with the announced key, then run restore-check over the repaired database";

    public const string DamagedForkClosing =
        "do not start this Forum on a damaged copy, and keep every copy with this report; two verified heads of one size have different roots, so restore-repair will refuse: find which signed head is authentic before any repair";

    public const string RetainedClosing =
        "find a newer backup of the log that head belongs to and run restore-check again; do not start this Forum on this copy until then";

    /// <summary>
    /// R10.128 words (errata G135, the Phase D lead): the closing of a source that holds no signed head at all, as a log rebuilt by <c>restore-repair</c> does until it is signed (the repaired log is a new tree and
    /// carries none). It names the missing step. Where a source holds heads and none verifies under the announced key, <see cref="NothingProvedClosing"/>'s key-file advice is the one given.
    /// </summary>
    public const string NoHeadClosing =
        "this copy holds no signed head, so nothing in it was proven. If restore-repair made this copy, it carries none until you sign one: run curia-operator sign-head, then restore-check again. If restore-repair did not make it, do not sign it, because a head signed now would only vouch for the rows as they are: its heads are missing, so check another copy. Do not start this Forum on this copy until restore-check agrees";

    public const string NothingProvedClosing =
        "nothing in this copy was proven: check that the announced key file is the one this log was announced under, or check another copy; do not start this Forum on this copy until restore-check agrees";

    public const string DoNotBackfill =
        "do not run backfill-nodes or backfill-posture on this copy until the cut-back is resolved: neither removes the stored state past the end, and they would only make the copy look complete";

    /// <summary>A template with its numbered holes (<c>{0}</c>, <c>{1}</c>) filled by integers, culture-free.</summary>
    public static string NodesEvidence(long firstIndex, long lastIndex) => Fill(EvidenceNodes, firstIndex, lastIndex);

    public static string CursorEvidence(long cursor, long lastSeq) => Fill(EvidencePostureCursor, cursor, lastSeq);

    public static string LedgerEvidence(long rows, long lastSeq) => Fill(EvidenceLedgerRows, rows, lastSeq);

    private static string Fill(string template, params long[] values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        var text = template;
        for (var i = 0; i < values.Length; i++)
            text = text.Replace("{" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", values[i].ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return text;
    }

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
