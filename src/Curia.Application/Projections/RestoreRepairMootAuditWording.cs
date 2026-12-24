namespace Curia.Application.Projections;

/// <summary>
/// Errata G161, R10.147 words: the sentence <c>lifecycle-audit --obligations</c> says after its moot lines. A class of its own, so that the paragraphs of
/// <see cref="RestoreRepairReadsCleanWording"/> and <see cref="RestoreRepairMootWording"/> and the probes that read them are not edited.
/// </summary>
public static class RestoreRepairMootAuditWording
{
    public const string MootRow = "moot: the Forum skips each row above for good and nothing is owed for it, because the post or agent it names is not in this log; the row stays because the log is append-only";
}
