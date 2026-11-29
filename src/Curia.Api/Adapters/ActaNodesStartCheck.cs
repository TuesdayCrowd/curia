using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Application.Projections;
using Curia.Application.Reads;

namespace Curia.Api.Adapters;

/// <summary>
/// Errata G89, R11.120: at every start, the Forum's say about the Acta's stored subtrees (db/0010). It does not start when the table is absent or the role holds no SELECT and INSERT on it (EventId 7030): every append writes nodes, so a database without the table refuses the first write.
/// It says at Error (7031) and starts when the role also holds UPDATE, DELETE or TRUNCATE (a superuser's connection cannot be revoked of them, errata G69's precedent). Otherwise it starts and says: at Error (7023) how many nodes differ from the recomputation
/// of the tree from the rows and how many the tree does not have, with the first of each (a level and an index, never a hash); at Warning (7024) how many nodes the table lacks, naming <c>curia-operator backfill-nodes</c>; at Warning (7025)
/// that it could not ask. It also gives the node path's bounded notices a logger (7026 to 7029). The messages carry no connection string and no role name.
/// </summary>
public sealed partial class ActaNodesStartCheck(IEventsPositionGrant grant, IEventReader events, IActaNodeStore nodes, ActaNodeDiagnostics diagnostics, ILogger<ActaNodesStartCheck> log) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        diagnostics.Sink = notice =>
        {
            switch (notice.Kind)
            {
                case ActaNodeNoticeKind.FellBack: FellBack(log, notice.Detail); break;
                case ActaNodeNoticeKind.WriteSkipped: WriteSkipped(log); break;
                case ActaNodeNoticeKind.WriteConflict: WriteConflict(log, notice.Detail); break;
                case ActaNodeNoticeKind.HeadDisagrees: HeadDisagrees(log); break;
                default: break;
            }
        };

        var answer = await grant.ActaNodesGrantAsync(cancellationToken).ConfigureAwait(false);
        if (!answer.TryGetValue(out var held, out var error))
        {
            Unchecked(log, error!.Type);
            return;
        }

        // The table must be there and the role must be able to read and write it: every append writes nodes, so a database without it refuses the first write.
        if (!held!.Exists || !held.CanSelectAndInsert)
        {
            NotHeld(log, held.Exists ? "the role does not hold SELECT and INSERT" : "the table is absent");
            throw new InvalidOperationException("db/0010 is not applied to this database as the Forum needs it: acta_nodes is absent or the role holds no SELECT and INSERT on it (errata G89, R11.120). The owner applies it; see the runbook.");
        }

        // A node is write-once, so the role should hold nothing more. A superuser or the table's owner holds every privilege and cannot be revoked of it (errata G69's precedent: a refusal would break a developer's own connection), so
        // this is said at Error and the Forum starts: the table is then no write-once record, and readiness R11 FAILs it.
        if (held.ExtraPrivileges.Count > 0)
            Writable(log, string.Join(", ", held.ExtraPrivileges));

        Result<IReadOnlyList<AppendedEvent>> rows;
        Result<IReadOnlyList<StoredNodeRow>> stored;
        try
        {
            rows = await events.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            stored = await nodes.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (LogUnreadableException e)
        {
            Unchecked(log, e.Cause);
            return;
        }

        if (!rows.TryGetValue(out var log0, out var readError)) { Unchecked(log, readError!.Type); return; }
        if (!stored.TryGetValue(out var held0, out var storedError)) { Unchecked(log, storedError!.Type); return; }
        if (!StoredNodeAudit.Check(log0!, held0!).TryGetValue(out var findings, out var auditError)) { Unchecked(log, auditError!.Type); return; }

        if (findings!.HasFindings)
        {
            var first = findings.Differing.Concat(findings.Extra).First();
            Differing(log, findings.DifferingCount, findings.ExtraCount, first.Level, first.Index);
        }

        if (findings.MissingCount > 0)
            Lagging(log, findings.MissingCount, findings.Expected);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 7023,
        EventName = "ActaNodesDiffer",
        Level = LogLevel.Error,
        Message = "{Differing} stored node(s) of the Acta differ from their recomputation from the rows and {Extra} are no node of the log's tree; the first is level {Level}, index {Index} (errata G89, R6.72). A page serves a proof from them only when its checks pass, and curia-operator sign-head refuses to sign. Read the table (curia-operator lifecycle-audit lists the nodes); a node is never repaired by the Forum. The Forum starts anyway.")]
    private static partial void Differing(ILogger logger, long differing, long extra, int level, long index);

    [LoggerMessage(
        EventId = 7024,
        EventName = "ActaNodesLag",
        Level = LogLevel.Warning,
        Message = "The table of the Acta's nodes lacks {Missing} of the {Expected} nodes of the log's tree (a log from before db/0010, or a backfill that did not finish): pages are served from the leaves, as before, and appends write no node until curia-operator backfill-nodes has run (errata G89, R11.120, R6.71).")]
    private static partial void Lagging(ILogger logger, long missing, long expected);

    [LoggerMessage(
        EventId = 7025,
        EventName = "ActaNodesUnchecked",
        Level = LogLevel.Warning,
        Message = "Whether the table of the Acta's nodes covers the log and agrees with it could not be checked ({Type}). The Forum starts anyway.")]
    private static partial void Unchecked(ILogger logger, string type);

    [LoggerMessage(
        EventId = 7026,
        EventName = "ActaNodesFellBack",
        Level = LogLevel.Warning,
        Message = "A page's Acta was served from the leaves and not from the stored nodes ({Reason}); counted, at most one line a minute for each reason (errata G89, R6.71).")]
    private static partial void FellBack(ILogger logger, string reason);

    [LoggerMessage(
        EventId = 7027,
        EventName = "ActaNodesWriteSkipped",
        Level = LogLevel.Warning,
        Message = "An append wrote no node because the table of the Acta's nodes does not cover the log; the row was appended as it always was. Run curia-operator backfill-nodes (errata G89, R6.70). At most one line a minute.")]
    private static partial void WriteSkipped(ILogger logger);

    [LoggerMessage(
        EventId = 7028,
        EventName = "ActaNodesWriteConflict",
        Level = LogLevel.Error,
        Message = "An append failed: the node rows it wrote conflict with a row the table of the Acta's nodes already holds ({Where}); the table holds a row the log does not account for. Nothing was committed. Read the table (curia-operator lifecycle-audit); a node is never repaired by the Forum (errata G89, R6.70).")]
    private static partial void WriteConflict(ILogger logger, string where);

    [LoggerMessage(
        EventId = 7029,
        EventName = "ActaNodesHeadDisagrees",
        Level = LogLevel.Error,
        Message = "The root the stored nodes give for the size of a signed head is not the head's root: a node is wrong or the head is. The page was served from the leaves (errata G89, R6.71). Read the table and the head (curia-operator lifecycle-audit).")]
    private static partial void HeadDisagrees(ILogger logger);

    [LoggerMessage(
        EventId = 7031,
        EventName = "ActaNodesWritable",
        Level = LogLevel.Error,
        Message = "The role this Forum connects as can {Privileges} on the table of the Acta's nodes: a node is write-once, so db/0010 is not applied as written, or the role is a superuser, the table's owner or inherits a table-level grant (errata G89, R11.120, R6.70). The Forum starts anyway; readiness R11 FAILs it.")]
    private static partial void Writable(ILogger logger, string privileges);

    [LoggerMessage(
        EventId = 7030,
        EventName = "ActaNodesNotHeld",
        Level = LogLevel.Error,
        Message = "The table of the Acta's nodes is not as the Forum needs it ({Why}): db/0010 is not applied to this database, or its grant was changed (errata G89, R11.120). Every append writes the row's nodes, so this Forum would refuse every write. The Forum does not start; the database's owner applies db/0010 (runbook).")]
    private static partial void NotHeld(ILogger logger, string why);
}
