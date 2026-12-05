using Curia.Domain.Primitives;

namespace Curia.Application.Ports;

/// <summary>
/// Errata G69, R11.6 (add.): whether the role the Forum connects as can name an event's <c>seq</c>, which the database alone assigns. True means a placed row is possible
/// (the migration is not applied, the connection is a superuser's or the table owner's, or a table-level <c>INSERT</c> was restored); false means the grant holds. A
/// failed result is a store that could not be asked, never an answer about the grant.
/// </summary>
public interface IEventsPositionGrant
{
    /// <summary>True where the connected role holds <c>INSERT</c> on <c>events.seq</c>.</summary>
    Task<Result<bool>> RoleCanNameSeqAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// R6.69, db/0007: true where <c>events.leaf_hash</c> and <c>events.signal_target</c> exist and the connected role holds <c>INSERT</c> on both, which every append of this build needs: its one INSERT writes
    /// the row's leaf and a vote's or verification's signal target (R11.6 (add.)). False means db/0007 is not applied to this database (or its grant was lost); the append would fail on the first request, so the Forum does not start. A failed result is a
    /// store that could not be asked.
    /// </summary>
    Task<Result<bool>> RoleCanWriteLeafAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Errata G87, fifth part, R11.117: the indexes a read clause names (<see cref="Curia.Application.Reads.ReadClause.ReadIndexes"/>) that this database does not hold, each by name. Empty means every one is there. A Forum
    /// without one is correct and reads without its bound, so the answer is said at every start and never refuses it. A failed result is a store that could not be asked; the default (a fake) names none.
    /// </summary>
    Task<Result<IReadOnlyList<string>>> MissingReadIndexesAsync(IReadOnlyList<string> indexes, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<IReadOnlyList<string>>.Ok([]));

    /// <summary>
    /// Errata G89, R11.120: how the connected role stands to <c>acta_nodes</c> (db/0010): whether the table exists, whether the role holds SELECT and INSERT on it, and whether it also holds any of UPDATE, DELETE or TRUNCATE (which a node, being
    /// write-once, must not). The default (a fake with no such table) says every property holds. A failed result is a store that could not be asked.
    /// </summary>
    Task<Result<ActaNodesGrant>> ActaNodesGrantAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<ActaNodesGrant>.Ok(new ActaNodesGrant(Exists: true, CanSelectAndInsert: true, ExtraPrivileges: [])));

    /// <summary>
    /// Errata G94, R11.126: how the connected role stands to the counted standing (db/0011): whether <c>agent_posture</c> and <c>agent_posture_cursor</c> exist and the role holds SELECT and INSERT on both, which of UPDATE, DELETE and TRUNCATE it
    /// also holds on either (and UPDATE on <c>events.moderated_author_md5</c>), how many events the ledger's cursor is behind the log, and how many moderation records on a rooted stream hold no key. The default (a fake with no such tables) says
    /// every property holds and nothing lags. A failed result is a store that could not be asked.
    /// </summary>
    Task<Result<PostureStanding>> PostureStandingAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<PostureStanding>.Ok(new PostureStanding(TablesExist: true, CanSelectAndInsert: true, ExtraPrivileges: [], EventsBehind: 0, UnkeyedRooted: 0)));
}

/// <summary>What the role may do with the counted standing's tables and column, whether the database's <c>server_encoding</c> is UTF8 (errata G94, fourth part: the board list's code-point order is the order of UTF-8 bytes), and how far the ledger and the key column lag the log (each lag is a notice, never a refusal: the Forum serves exactly meanwhile).</summary>
public sealed record PostureStanding(bool TablesExist, bool CanSelectAndInsert, IReadOnlyList<string> ExtraPrivileges, long EventsBehind, long UnkeyedRooted, bool ServerEncodingIsUtf8 = true, bool ModeratedAuthorColumnWritable = true)
{
    /// <summary>True when the tables are there, are read and inserted into, and nothing more is granted.</summary>
    public bool Holds => TablesExist && CanSelectAndInsert && ExtraPrivileges.Count == 0;
}

/// <summary>What the role may do with <c>acta_nodes</c>: the table is there, it can be read and inserted into, and which of UPDATE, DELETE and TRUNCATE it can also do (each is a finding).</summary>
public sealed record ActaNodesGrant(bool Exists, bool CanSelectAndInsert, IReadOnlyList<string> ExtraPrivileges)
{
    /// <summary>True when the table is there, is read and inserted into, and is not updated, deleted from or truncated.</summary>
    public bool Holds => Exists && CanSelectAndInsert && ExtraPrivileges.Count == 0;
}
