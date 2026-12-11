using System.Globalization;
using System.Text;
using Curia.Canon.Canonical;
using Curia.Api.Tests.ReadCost;
using Curia.Domain.Acta;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.RestoreCheck;

/// <summary>
/// Errata G120: a restored copy to damage. One throwaway database (the fixture's, owner connection), a log key it publishes, filler rows and signed heads, built through the Forum's own append, and the owner's
/// connection as the only way the rows are changed behind it, as a restore or a plant would. <see cref="Connection"/> is the owner's string: the verb's own read-only session is what keeps it from writing.
/// </summary>
internal sealed class RestoreWorld : IAsyncDisposable
{
    private readonly ForumFixture _forum = new();

    private RestoreWorld(LogSigningKey key) => Key = key;

    internal LogSigningKey Key { get; }

    internal ActaLogBuilder Log { get; private set; } = null!;

    internal string Connection => _forum.ConnectionString;

    internal static async Task<RestoreWorld> CreateAsync(LogSigningKey? key = null, bool publish = true)
    {
        var world = new RestoreWorld(key ?? ActaLogBuilder.NewKey());
        await world._forum.InitializeAsync();
        world.Log = new ActaLogBuilder(world._forum, TestContext.Current.CancellationToken);
        if (publish) await world.Log.PublishKeyAsync(LogEntries.KeyType, world.Key);
        return world;
    }

    internal ForumFixture Forum => _forum;

    internal Task FillAsync(int count) => Log.FillAsync(count);

    internal Task SignAsync(long? size = null, byte[]? wrongRoot = null) => Log.SignHeadAsync(Key, size, wrongRoot: wrongRoot);

    /// <summary>Runs <paramref name="sql"/> as the database owner with the table's user triggers off, as a restore or a plant would.</summary>
    internal async Task DamageAsync(string sql)
    {
        await Log.OwnerAsync("ALTER TABLE events DISABLE TRIGGER USER");
        try { await Log.OwnerAsync(sql); }
        finally { await Log.OwnerAsync("ALTER TABLE events ENABLE TRIGGER USER"); }
    }

    internal Task<long> ScalarAsync(string sql) => Log.OwnerScalarAsync(sql);

    /// <summary>The body of <c>GET /v1/log/head</c> for the latest head row: the stored payload, which has the same members.</summary>
    internal async Task<string> LatestHeadBodyAsync()
    {
        await using var source = new NpgsqlDataSourceBuilder(Connection).Build();
        await using var command = source.CreateCommand("SELECT payload::text FROM events WHERE event_type = 'log.head' ORDER BY seq DESC LIMIT 1");
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>A content fingerprint of the tables the verb reads, so "nothing was written" is a comparison and not a promise.</summary>
    internal async Task<string> FingerprintAsync()
    {
        var text = new StringBuilder();
        await using var source = new NpgsqlDataSourceBuilder(Connection).Build();
        foreach (var table in new[] { "events", "acta_nodes", "agent_posture", "agent_posture_cursor" })
        {
            await using var command = source.CreateCommand($"SELECT count(*)::text || ':' || coalesce(md5(string_agg(t::text, '|' ORDER BY t::text)), '') FROM {table} t");
            text.Append(table).Append('=').Append(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Append(';');
        }

        return text.ToString();
    }

    /// <summary>The announced file: the body of <c>GET /v1/log/jwks</c> for <paramref name="key"/>.</summary>
    internal static string AnnouncedJson(LogSigningKey key)
    {
        var jwk = key.PublicJwk();
        return "{\"keys\":[" + Encoding.UTF8.GetString(CanonicalJson.Canonicalize(jwk).Match(b => b.ToArray(), e => throw new InvalidOperationException(e.Type))) + "]}";
    }

    public async ValueTask DisposeAsync() => await _forum.DisposeAsync();

    internal static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
}
