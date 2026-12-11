using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Jws;

namespace Curia.Api.Adapters;

/// <summary>
/// Errata G120, R11.147: at start the Forum reads the log once and refuses to start when the rows contradict the latest <c>log.head</c> that verifies under a key the log itself publishes: fewer rows than the
/// head's size, or a root recomputed from the rows (never read from <c>leaf_hash</c> or the stored nodes) that is not the head's. Everything else starts: a log with no verified head, rows past the latest head
/// (the normal tail), and missing or wrong derived state, of which the stored leaf column is said once, by count (EventId 7039), because the Forum serves an inclusion proof from it. The Forum detects here and
/// never repairs. The key is the log's own, so this check cannot see a whole log substituted under another key by someone who holds the database; <c>curia-operator restore-check</c> with the announced key can.
/// </summary>
public sealed partial class LogHeadStartCheck(IEventReader events, IReadOnlyDictionary<string, IContentVerifier> verifiers, ILogger<LogHeadStartCheck> log) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // A log that cannot be read is a fault with its own type and not a refusal: it is thrown as the unreadable log is by the other start scans.
        var read = await events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var rows, out var error))
        {
            // A fault with its own type, never a refusal: the site's words and the type's own decision (R11.130).
            var fault = error!;
            throw StartRefusedException.For(
                fault,
                $"The log could not be read to hold it to its latest signed head ({fault.Type}: {fault.Title}). The Forum does not start without knowing whether its log agrees with it.");
        }

        var keys = PublishedKeys.OfLog(rows!).LogKeys;
        var report = LogHeadAgreement.Check(rows!, head => ActaEndpoints.SignatureValid(keys, head, verifiers), HeadScope.LatestVerified);
        if (report.LatestContradicted)
            throw new StartRefusedException(RestoreCheckWording.StartRefusal);

        if (report.StoredLeafMissing + report.StoredLeafMismatched > 0)
            StoredLeavesDisagree(log, report.StoredLeafMissing, report.RowCount, report.StoredLeafMismatched);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 7039,
        EventName = "StoredLeavesDisagree",
        Level = LogLevel.Error,
        Message = "{Missing} of {Rows} row(s) have no stored leaf hash and {Mismatched} hold one that is not their row's leaf (errata G120, R11.147): the Forum serves an inclusion proof from the stored leaf, so a client's check of a proof for such a row fails until the column is rebuilt. Run curia-operator lifecycle-audit and curia-operator backfill-leaves with the database owner's connection, and curia-operator restore-check against the restored copy. The Forum starts anyway.")]
    private static partial void StoredLeavesDisagree(ILogger logger, long missing, long rows, long mismatched);
}
