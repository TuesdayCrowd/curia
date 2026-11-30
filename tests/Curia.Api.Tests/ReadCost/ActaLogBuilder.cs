using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon;
using Curia.Canon.Acta;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.OperatorTool;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// Builds the logs of AR1 to AR6 (errata G91): filler rows of any count, burnt identity values, signed heads of any size, log keys, declaration keys and operator keys of any class, and the planted columns and deleted nodes a
/// check must see. Every row goes through the host's own <see cref="IEventStore"/>, so the stored leaf and the nodes are the append's, and the owner's connection (the fixture's database owner) is the only way the
/// table is changed behind the Forum's back. The shape is counted from the table's rows by <see cref="ManifestAsync"/>, never from what the builder meant to write (stage D's SS16 form).
/// </summary>
internal sealed class ActaLogBuilder(ForumFixture forum, CancellationToken ct)
{
    private readonly UlidGenerator _ids = new(TimeProvider.System);
    private long _fillCounter;
    private readonly Dictionary<string, long> _versions = new(StringComparer.Ordinal);

    private static T Req<T>(Result<T> r) => r.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private IEventStore Store => forum.Services.GetRequiredService<IEventStore>();

    internal async Task<IReadOnlyList<AppendedEvent>> ReadAllAsync() => Req(await forum.Services.GetRequiredService<IEventReader>().ReadAllAsync(ct));

    internal async Task<long> CountAsync() => (await ReadAllAsync()).Count;

    /// <summary>Appends <paramref name="count"/> rows no route reads, a batch at a time (one aggregate each, so the batch is one append).</summary>
    internal async Task FillAsync(int count)
    {
        var remaining = count;
        while (remaining > 0)
        {
            var batch = Math.Min(remaining, 200);
            var events = Enumerable.Range(0, batch).Select(_ => Event("test.note", new JsonValue.Object([new("n", new JsonValue.Number(Interlocked.Increment(ref _fillCounter)))]))).ToArray();
            _ = Req(await Store.AppendAsync(Req(AggregateId.Create("fill:" + Guid.NewGuid().ToString("N"))), AggregateVersion.New, events, ct));
            remaining -= batch;
        }
    }

    /// <summary>Appends one row of <paramref name="type"/> to the one aggregate <paramref name="aggregate"/>.</summary>
    internal async Task AppendAsync(string aggregate, string type, JsonValue payload)
    {
        var version = _versions.TryGetValue(aggregate, out var known) ? known : await OwnerScalarAsync($"SELECT count(*) FROM events WHERE aggregate_id = '{aggregate}'");
        _ = Req(await Store.AppendAsync(Req(AggregateId.Create(aggregate)), Req(AggregateVersion.From(version)), [Event(type, payload)], ct));
        _versions[aggregate] = version + 1;
    }

    private DomainEvent Event(string type, JsonValue payload) =>
        new(Req(EventId.Create(Req(_ids.Next()).ToString())), Req(EventType.Create(type)), Req(ActorId.Create("operator:ops")), payload);

    /// <summary>Burns <paramref name="count"/> identity values, so <c>seq</c> has a gap and a rank is not a <c>seq</c>.</summary>
    internal async Task BurnAsync(int count) => await OwnerAsync($"SELECT nextval(pg_get_serial_sequence('events','seq')) FROM generate_series(1, {count.ToString(CultureInfo.InvariantCulture)})");

    internal async Task OwnerAsync(string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<long> OwnerScalarAsync(string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(forum.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
    }

    internal static JsonValue.Object KeyPayload(string kid, JsonValue jwk, string validFrom) =>
        new([new(LogEntries.KidMember, new JsonValue.String(kid)), new(LogEntries.JwkMember, jwk), new(LogEntries.ValidFromMember, new JsonValue.String(validFrom))]);

    /// <summary>A key entry of <paramref name="type"/> naming <paramref name="key"/>'s public half, under <paramref name="kid"/> (the key's own when null).</summary>
    internal async Task PublishKeyAsync(string type, LogSigningKey key, string? kid = null, string validFrom = "2026-11-30T00:00:00.000000Z")
    {
        var aggregate = type switch { LogEntries.KeyType => LogEntries.KeysAggregate, LogEntries.DeclarationKeyType => LogEntries.DeclarationKeysAggregate, _ => LogEntries.OperatorKeysAggregate };
        // The jwk carries the kid the entry lists (R6.62's closed form: an entry whose jwk names another kid does not read as a key and holds no position, which is a class of its own: PublishMismatchedKeyAsync).
        var jwk = key.PublicJwk();
        if (kid is not null) jwk = new JsonValue.Object([.. jwk.Members.Where(m => m.Key != "kid"), new("kid", new JsonValue.String(kid))]);
        await AppendAsync(aggregate, type, KeyPayload(kid ?? key.Kid, jwk, validFrom));
    }

    /// <summary>A key entry listing <paramref name="kid"/> whose jwk is <paramref name="key"/>'s own (so it carries another kid): structurally a key, and not one that reads as a key by R6.62, so it holds no position and publishes no key.</summary>
    internal Task PublishMismatchedKeyAsync(string type, LogSigningKey key, string kid) =>
        AppendAsync(type switch { LogEntries.KeyType => LogEntries.KeysAggregate, LogEntries.DeclarationKeyType => LogEntries.DeclarationKeysAggregate, _ => LogEntries.OperatorKeysAggregate }, type, KeyPayload(kid, key.PublicJwk(), "2026-11-30T00:00:00.000000Z"));

    /// <summary>A key entry whose jwk is any object at all (it passes <c>ReadKey</c> and is not R6.62's closed form).</summary>
    internal Task PublishLooseKeyAsync(string type, string kid, JsonValue.Object jwk) =>
        AppendAsync(type switch { LogEntries.KeyType => LogEntries.KeysAggregate, LogEntries.DeclarationKeyType => LogEntries.DeclarationKeysAggregate, _ => LogEntries.OperatorKeysAggregate }, type, KeyPayload(kid, jwk, "2026-11-30T00:00:00.000000Z"));

    /// <summary>
    /// A head over the first <paramref name="size"/> leaves of the log as it stands (the current length when null), signed by <paramref name="key"/> under <paramref name="kid"/> (the key's own when null) and appended.
    /// A root of <paramref name="wrongRoot"/> is signed instead when given: a head that disagrees with the nodes.
    /// </summary>
    internal async Task SignHeadAsync(LogSigningKey key, long? size = null, string? kid = null, byte[]? wrongRoot = null)
    {
        var log = await ReadAllAsync();
        var acta = Req(ActaLog.FoldRecomputed(log));
        var n = size ?? acta.TreeSize;
        var root = wrongRoot is null ? acta.RootAt(n) : [.. wrongRoot];
        var head = LogEntries.HeadDocument(root, "2026-11-30T00:00:00.000000Z", n);
        var canonical = Req(LogEntries.HeadCanonical(head));
        var es256 = new Es256Adapter();
        var jws = new DetachedJws(new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = es256 }, new Dictionary<string, IContentVerifier>(StringComparer.Ordinal) { ["ES256"] = es256 }, DetachedJws.HeadTyp);
        var signature = Req(jws.Sign(canonical, key.AsSigningKey())).Compact;
        await AppendAsync(LogEntries.HeadsAggregate, LogEntries.HeadType, new JsonValue.Object(
        [
            new(LogEntries.HeadMember, head),
            new(LogEntries.KidMember, new JsonValue.String(kid ?? key.Kid)),
            new(LogEntries.SignatureMember, new JsonValue.String(signature)),
        ]));
    }

    /// <summary>A <c>log.head</c> row with any payload at all (a malformed head).</summary>
    internal Task AppendMalformedHeadAsync(JsonValue payload) => AppendAsync(LogEntries.HeadsAggregate, LogEntries.HeadType, payload);

    internal static LogSigningKey NewKey() => LogSigningKey.FromPem(LogSigningKey.GeneratePem());

    /// <summary>
    /// What the table holds, counted from its rows: how many rows, how many heads and keys of each type, how many gaps in <c>seq</c>, how many rows carry no stored leaf and how many nodes there are. A class a log was
    /// meant to have and does not fails the test that reads this, so a generator that quietly stopped writing it is red and not a quiet pass.
    /// </summary>
    internal async Task<LogManifest> ManifestAsync()
    {
        var rows = await OwnerScalarAsync("SELECT count(*) FROM events WHERE seq > 0");
        var gaps = await OwnerScalarAsync("SELECT COALESCE(max(seq), 0) - count(*) FROM events WHERE seq > 0");
        return new LogManifest(
            rows,
            gaps,
            await OwnerScalarAsync($"SELECT count(*) FROM events WHERE seq > 0 AND event_type = '{LogEntries.HeadType}'"),
            await OwnerScalarAsync($"SELECT count(*) FROM events WHERE seq > 0 AND event_type = '{LogEntries.KeyType}'"),
            await OwnerScalarAsync($"SELECT count(*) FROM events WHERE seq > 0 AND event_type = '{LogEntries.DeclarationKeyType}'"),
            await OwnerScalarAsync($"SELECT count(*) FROM events WHERE seq > 0 AND event_type = '{LogEntries.OperatorKeyType}'"),
            await OwnerScalarAsync("SELECT count(*) FROM events WHERE seq > 0 AND leaf_hash IS NULL"),
            await OwnerScalarAsync("SELECT count(*) FROM acta_nodes"));
    }
}

internal sealed record LogManifest(long Rows, long SeqGaps, long Heads, long LogKeys, long DeclarationKeys, long OperatorKeys, long RowsWithoutLeaf, long Nodes);
