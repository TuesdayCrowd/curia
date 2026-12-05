using Curia.Application.Ports;

namespace Curia.Api.Adapters;

/// <summary>
/// Errata G94, R11.126: at every start, the Forum's say about the counted standing (db/0011): the ledger's two tables and the key column on a moderation row. It does not start when either table is absent or the role holds no SELECT and INSERT on
/// both (EventId 7032): every question and every acceptance appends a ledger row, so a database without them would refuse the first write, and a decision reads the ledger. It says at Error (7033) and starts when the role also holds UPDATE,
/// DELETE or TRUNCATE on either table or UPDATE on the key column (a superuser's connection cannot be revoked of them, errata G69's precedent). Otherwise it starts and, at Warning (7034), says how many events the ledger's cursor is behind the
/// log (the Forum serves a decision by the fold meanwhile and appends no ledger row, and <c>curia-operator backfill-posture</c> fills it) and how many moderation records on a rooted stream hold no key (decided by their streams, and
/// <c>curia-operator backfill-leaves</c> keys them); at Warning (7035) that it could not ask. The messages carry no connection string and no role name. The key column's absence is refused here and not by the db/0007 check (errata G99: a database missing db/0011 is named db/0011).
/// </summary>
public sealed partial class PostureStartCheck(IEventsPositionGrant grant, ILogger<PostureStartCheck> log) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var answer = await grant.PostureStandingAsync(cancellationToken).ConfigureAwait(false);
        if (!answer.TryGetValue(out var held, out var error))
        {
            Unchecked(log, error!.Type);
            return;
        }

        if (!held!.ServerEncodingIsUtf8)
        {
            NotUtf8(log);
            throw new StartRefusedException("The database's server_encoding is not UTF8: the list of boards orders names by the code points of their UTF-8 bytes, and in another encoding the database would order a different list (errata G94, fourth part, R9.90). Create the database with UTF8; see the runbook.");
        }

        if (!held.TablesExist || !held.CanSelectAndInsert || !held.ModeratedAuthorColumnWritable)
        {
            NotHeld(log, !held.TablesExist ? "a table is absent" : !held.CanSelectAndInsert ? "the role does not hold SELECT and INSERT" : "events.moderated_author_md5 is absent or not insertable");
            throw new StartRefusedException("db/0011 is not applied to this database as the Forum needs it: agent_posture or agent_posture_cursor is absent or the role holds no SELECT and INSERT on it, or events.moderated_author_md5 is absent or the role holds no INSERT on it (errata G94, R11.126). The owner applies it; see the runbook.");
        }

        if (held.ExtraPrivileges.Count > 0)
            Writable(log, string.Join(", ", held.ExtraPrivileges));

        if (held.EventsBehind > 0 || held.UnkeyedRooted > 0)
            Lagging(log, held.EventsBehind, held.UnkeyedRooted);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 7032,
        EventName = "PostureNotHeld",
        Level = LogLevel.Error,
        Message = "The counted standing's tables are not as the Forum needs them ({Why}): db/0011 is not applied to this database, or its grant was changed (errata G94, R11.126). Every question and acceptance appends a ledger row, so this Forum would refuse every write. The Forum does not start; the database's owner applies db/0011 (runbook).")]
    private static partial void NotHeld(ILogger logger, string why);

    [LoggerMessage(
        EventId = 7036,
        EventName = "PostureEncodingNotUtf8",
        Level = LogLevel.Error,
        Message = "The database's server_encoding is not UTF8 (errata G94, fourth part, R9.90): the list of boards cuts a page by the code-point order of a name, which is the order of its UTF-8 bytes (COLLATE \"C\") only in a UTF8 database. The Forum does not start; the database is created with UTF8 (runbook).")]
    private static partial void NotUtf8(ILogger logger);

    [LoggerMessage(
        EventId = 7033,
        EventName = "PostureWritable",
        Level = LogLevel.Error,
        Message = "The role this Forum connects as can {Privileges} on the counted standing (errata G94, R11.126): a ledger row and a moderation key are write-once, so db/0011 is not applied as written, or the role is a superuser, the table's owner or inherits a table-level grant. The Forum starts anyway; a changed row is found only by curia-operator lifecycle-audit.")]
    private static partial void Writable(ILogger logger, string privileges);

    [LoggerMessage(
        EventId = 7034,
        EventName = "PostureLags",
        Level = LogLevel.Warning,
        Message = "The counted standing lags the log: the ledger's cursor is {Behind} event(s) behind it (a log from before db/0011, or a backfill that did not finish: a decision is served by the fold and an append writes no ledger row until curia-operator backfill-posture has run) and {Unkeyed} moderation record(s) on a rooted stream hold no key (decided by their streams; curia-operator backfill-leaves, with the database owner's connection, keys them) (errata G94, R11.126).")]
    private static partial void Lagging(ILogger logger, long behind, long unkeyed);

    [LoggerMessage(
        EventId = 7035,
        EventName = "PostureUnchecked",
        Level = LogLevel.Warning,
        Message = "Whether the counted standing's tables are held as the Forum needs them, and whether they cover the log, could not be checked ({Type}). The Forum starts anyway.")]
    private static partial void Unchecked(ILogger logger, string type);
}
