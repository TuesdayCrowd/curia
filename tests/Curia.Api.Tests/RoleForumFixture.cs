using Microsoft.AspNetCore.Hosting;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>The collection of the one fixture whose host connects as the application role and whose facts revoke its grants: serial, in a database of its own.</summary>
[CollectionDefinition("role-forum", DisableParallelization = true)]
public sealed class RoleForumGroup;

/// <summary>
/// The D95 PR's Task 0b, ruling 13: the Forum hosted in process the way <see cref="ForumFixture"/> hosts it, except that the host <b>connects as the application
/// role</b> (so a <c>REVOKE</c> from it reaches the host: R11.6's grants are exercised, which no other Api fixture does) and runs in the <b>Production</b>
/// environment (so an unhandled exception is the body-less <c>500</c> the deployed Forum answers, and not Development's developer page; ruling 11).
///
/// <para>The role string is built on an <see cref="NpgsqlConnectionStringBuilder"/> with <see cref="NpgsqlConnectionStringBuilder.Username"/> and
/// <see cref="NpgsqlConnectionStringBuilder.Password"/> set explicitly: a string read back from a data source drops the password. Every fault is made on this
/// fixture's own database, by the administrator's connection (<see cref="ForumFixture.ConnectionString"/>), and is restored in the fact's <c>finally</c>;
/// <see cref="AssertRestoredAsync"/> checks the restoration from the catalogue (<c>has_table_privilege</c>, <c>pg_policies</c>, <c>relrowsecurity</c>), and
/// the poison row an RLS fault needs is deleted again by the owner.</para>
/// </summary>
public sealed class RoleForumFixture : ForumFixture
{
    /// <summary>The aggregate of the row only a whole-log scan reaches (Task 0's M2).</summary>
    internal const string PoisonAggregate = "n12-poison";

    private const string PolicyName = "n12_poison_policy";
    private const string FunctionName = "n12_poison_check";

    /// <summary>
    /// The host listens on a real socket (Kestrel), because a store fault in Production is the body-less <c>500</c> a client sees on the wire, which an in-process
    /// host does not give (it rethrows the exception to its caller). DPoP proofs are signed over <c>http://localhost</c>, which the Forum compares with the request's
    /// own host, so every request carries <c>Host: localhost</c> (see <see cref="ConfigureClient"/>).
    /// </summary>
    public RoleForumFixture() => UseKestrel(0);

    /// <summary>Sets <c>Host: localhost</c> on every request of every client, so the <c>htu</c> a proof is signed over is the address the Forum rebuilds.</summary>
    protected override void ConfigureClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Host = "localhost";
    }

    protected override string HostConnectionString =>
        new NpgsqlConnectionStringBuilder(ConnectionString) { Username = RoleName, Password = RolePassword }.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Production");
    }

    internal Task RevokeSelectOnEventsAsync(CancellationToken ct) => AdminAsync($"REVOKE SELECT ON events FROM \"{RoleName}\";", ct);

    internal Task GrantSelectOnEventsAsync(CancellationToken ct) => AdminAsync($"GRANT SELECT ON events TO \"{RoleName}\";", ct);

    /// <summary>The connection string the host uses, which is the application role's: the attacker of errata G69 is a holder of exactly this credential.</summary>
    internal string RoleConnectionString => HostConnectionString;

    internal Task RevokeInsertOnEventsAsync(CancellationToken ct) => AdminAsync($"REVOKE INSERT ON events FROM \"{RoleName}\";", ct);

    /// <summary>The table-level grant of <c>db/0001</c>: the shape errata G69 closes, which a restore from an older backup or a harness that heals at table level re-opens.</summary>
    internal Task GrantInsertOnEventsTableLevelAsync(CancellationToken ct) => AdminAsync($"GRANT INSERT ON events TO \"{RoleName}\";", ct);

    /// <summary>The grants of <c>db/0006</c> and <c>db/0007</c>: the six columns the Forum supplies and the leaf and the signal target it writes beside them, never <c>seq</c> (R11.6 (add.), R6.69).</summary>
    internal Task GrantInsertOnEventsColumnsAsync(CancellationToken ct) => AdminAsync(
        $"GRANT INSERT (event_id, event_type, aggregate_id, actor_id, payload, server_ts, leaf_hash, signal_target, moderated_author_md5) ON events TO \"{RoleName}\";", ct);

    /// <summary>Whether the role holds <c>INSERT</c> on the whole of <c>events</c>, so a fact can put the grant back as it found it.</summary>
    internal async Task<bool> HoldsTableLevelInsertOnEventsAsync(CancellationToken ct)
    {
        await using var admin = new NpgsqlConnection(ConnectionString);
        await admin.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT has_table_privilege(@role, 'events', 'INSERT');", admin);
        command.Parameters.AddWithValue("role", RoleName);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>Puts <c>INSERT</c> on <c>events</c> back as a fact found it: the whole table, or the Forum's six columns.</summary>
    internal async Task RestoreInsertOnEventsAsync(bool tableLevel, CancellationToken ct)
    {
        await RevokeInsertOnEventsAsync(ct);
        if (tableLevel) await GrantInsertOnEventsTableLevelAsync(ct);
        else await GrantInsertOnEventsColumnsAsync(ct);
    }

    /// <summary>Deletes the rows a fact planted, by the prefix of their event ids, as the owner (the application role cannot).</summary>
    internal Task RemovePlantedRowsAsync(string eventIdPrefix, CancellationToken ct) => AdminAsync($"DELETE FROM events WHERE event_id LIKE '{eventIdPrefix}%';", ct);

    /// <summary>
    /// A row-level-security fault on the role's reads: a poison row exists that only a whole-log scan reaches, and a select policy for the role calls a function
    /// that raises for it. A read of one aggregate (an index on <c>aggregate_id</c>) never evaluates the function on the row.
    /// </summary>
    internal Task CreatePoisonPolicyAsync(CancellationToken ct) => AdminAsync(
        $"""
        INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts)
        VALUES ('{PoisonAggregate}-1', 'poison.row', '{PoisonAggregate}', 'poison', jsonb_build_object(), now());
        CREATE FUNCTION {FunctionName}(agg text) RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER AS $f$
        BEGIN
            IF agg = '{PoisonAggregate}' THEN RAISE EXCEPTION 'poison row reached by a scan'; END IF;
            RETURN true;
        END $f$;
        ALTER TABLE events ENABLE ROW LEVEL SECURITY;
        CREATE POLICY {PolicyName} ON events FOR SELECT TO "{RoleName}" USING ({FunctionName}(aggregate_id));
        CREATE POLICY n12_insert_policy ON events FOR INSERT TO "{RoleName}" WITH CHECK (true);
        """,
        ct);

    internal Task DropPoisonPolicyAsync(CancellationToken ct) => AdminAsync(
        $"""
        DROP POLICY IF EXISTS {PolicyName} ON events;
        DROP POLICY IF EXISTS n12_insert_policy ON events;
        ALTER TABLE events DISABLE ROW LEVEL SECURITY;
        DROP FUNCTION IF EXISTS {FunctionName}(text);
        DELETE FROM events WHERE aggregate_id = '{PoisonAggregate}';
        """,
        ct);

    /// <summary>
    /// The state of every fault this fixture makes, from the catalogue: whether the role may select from <c>events</c> and from the other tables, whether any
    /// policy or row security remains, whether the poison row is gone. Empty where everything is restored; otherwise the words of what is not.
    /// </summary>
    internal async Task<string> RestorationProblemsAsync(CancellationToken ct)
    {
        await using var admin = new NpgsqlConnection(ConnectionString);
        await admin.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT has_table_privilege(@role, 'events', 'SELECT'),
                   (SELECT bool_and(has_column_privilege(@role, 'public.events', c, 'INSERT'))
                      FROM unnest(ARRAY['event_id', 'event_type', 'aggregate_id', 'actor_id', 'payload', 'server_ts']) AS c),
                   has_column_privilege(@role, 'public.events', 'seq', 'INSERT'),
                   (SELECT count(*) FROM pg_policies WHERE tablename = 'events'),
                   (SELECT relrowsecurity FROM pg_class WHERE relname = 'events' AND relnamespace = 'public'::regnamespace),
                   (SELECT count(*) FROM events WHERE aggregate_id = @poison);
            """,
            admin);
        command.Parameters.AddWithValue("role", RoleName);
        command.Parameters.AddWithValue("poison", PoisonAggregate);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var problems = new List<string>();
        if (!reader.GetBoolean(0)) problems.Add("SELECT on events is not granted to the role");
        if (!reader.GetBoolean(1)) problems.Add("INSERT on the columns the Forum supplies is not granted to the role");
        if (reader.GetBoolean(2)) problems.Add("INSERT on events.seq is granted to the role");
        if (reader.GetInt64(3) != 0) problems.Add("a policy remains on events");
        if (reader.GetBoolean(4)) problems.Add("row security remains enabled on events");
        if (reader.GetInt64(5) != 0) problems.Add("the poison row remains");
        return string.Join("; ", problems);
    }

    /// <summary>Fails with the words of what is not restored.</summary>
    internal async Task AssertRestoredAsync(CancellationToken ct)
    {
        var problems = await RestorationProblemsAsync(ct);
        Assert.True(problems.Length == 0, "the role fixture's faults are not restored: " + problems);
    }

    /// <summary>
    /// The users the database reports connected through a client connection, by name, so a fact can say the host's connections are the role's and not the administrator's. Only client backends are
    /// asked: <c>pg_stat_activity</c> also lists the server's own processes that attach to a database (an autovacuum worker is one, which can start in the middle of a run), and their <c>usename</c> is
    /// null, since no user connected them.
    /// </summary>
    internal async Task<string[]> ConnectedUsersAsync(CancellationToken ct)
    {
        await using var admin = new NpgsqlConnection(ConnectionString);
        await admin.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT DISTINCT usename FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid() ORDER BY usename;", admin);
        var users = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) users.Add(reader.GetString(0));
        return [.. users];
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every statement is built in this class from the fixture's own generated role name and constants; no caller text reaches it.")]
    private async Task AdminAsync(string sql, CancellationToken ct)
    {
        await using var admin = new NpgsqlConnection(ConnectionString);
        await admin.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync(ct);
    }
}
