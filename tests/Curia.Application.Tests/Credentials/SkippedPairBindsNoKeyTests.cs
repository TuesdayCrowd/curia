#pragma warning disable CA2007 // test helpers and lambdas: no synchronization context in a test host, as in the [Fact] methods the analyzer already exempts
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.InMemory;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using CsCheck;
using Xunit;
using static Curia.Application.Tests.Credentials.LifecycleProbeSupport;

namespace Curia.Application.Tests.Credentials;

/// <summary>
/// SPB1 to SPB7 (errata G125, R4.50, R4.35 (rev. 2); decision D134): the log binds a key only by an <c>agent.key-bound</c> row the lifecycle fold honours, and an <c>agent.enrolled</c> row names a kid and binds none.
/// Every probe runs the real <see cref="LifecycleVerifier"/> and the real <see cref="LogBoundKeys"/> over <see cref="InMemoryEventStore"/> rows, so the claim is about what the two readers do with the same log.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SkippedPairBindsNoKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    /// <summary>A store holding exactly <paramref name="rows"/>, in order, one aggregate version each.</summary>
    private static async Task<InMemoryEventStore> StoreOfAsync(KeyActHarness h, IEnumerable<AppendedEvent> rows)
    {
        var store = new InMemoryEventStore(h.Clock, new PermissiveLifecycleAppendGate());
        var versions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            versions.TryGetValue(row.AggregateId.Value, out var version);
            Require(await store.AppendAsync(row.AggregateId, Require(AggregateVersion.From(version)), [row.Event], Ct).ConfigureAwait(false));
            versions[row.AggregateId.Value] = version + 1;
        }

        return store;
    }

    private static LogBoundKeys KeysOver(KeyActHarness h, InMemoryEventStore store) =>
        new(new KeyActHarness.RegistryResolver(h.Registry), h.Registry, store, new LifecycleVerifier(h.Verifiers));

    private static AgentId Alice => Typed.Agent(KeyActHarness.Alice);

    /// <summary>Shape (4), the seam: an orphan pair, a later root of the same identifier naming <c>k-second</c>, and that root's pair (skipped as broken-link).</summary>
    private static async Task<(KeyActHarness H, IReadOnlyList<AppendedEvent> Rows, TestIdentity Second)> SeamAsync()
    {
        var first = new KeyActHarness();
        await first.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-first"));
        var second = new KeyActHarness();
        var again = TestIdentity.New("k-second");
        await second.EnrollAsync(KeyActHarness.Alice, again);
        var rows = (await LogAsync(first)).Skip(1).Concat(await LogAsync(second)).ToList();
        Assert.Equal(["agent.key-bound", "agent.enrolled", "agent.key-bound"], rows.Select(r => r.Event.Type.Value));
        await first.Registry.AddAsync(Alice, again.Material, KeyActHarness.Start, Ct);
        return (first, rows, again);
    }

    /// <summary>Shape (3): a root, a second root of the same identifier, and the first root's pair.</summary>
    private static async Task<(KeyActHarness H, IReadOnlyList<AppendedEvent> Rows, TestIdentity First)> SecondRootAsync()
    {
        var h1 = new KeyActHarness();
        var k1 = TestIdentity.New("k-one");
        await h1.EnrollAsync(KeyActHarness.Alice, k1);
        var h2 = new KeyActHarness();
        await h2.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-two"));
        var r1 = await LogAsync(h1);
        var r2 = await LogAsync(h2);
        return (h1, [r1[0], r2[0], r1[1]], k1);
    }

    /// <summary>Shape (2): the root alone.</summary>
    private static async Task<(KeyActHarness H, IReadOnlyList<AppendedEvent> Rows, TestIdentity Key)> RootAloneAsync()
    {
        var h = new KeyActHarness();
        // Not "k-root": since R4.52 (errata G155) no new kid holds a reserved word, and the harness enrols through the rule.
        var k = TestIdentity.New("k-alone");
        await h.EnrollAsync(KeyActHarness.Alice, k);
        return (h, (await LogAsync(h)).Take(1).ToList(), k);
    }

    /// <summary>The refusal of a kid the log never saw, for the same agent: what R5.20 says every unbound kid is told.</summary>
    private static async Task<(string Type, string Title)> NeverSeenAsync(LogBoundKeys keys)
    {
        var never = TestIdentity.New("k-never-seen");
        var refused = await keys.RequireBoundAsync(Alice, Typed.Kid("k-never-seen"), KeyActHarness.Copy(never.Material), Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        return (error!.Type, error.Title);
    }

    private static async Task AssertHoldsNoKeyAsync(KeyActHarness h, IReadOnlyList<AppendedEvent> rows, TestIdentity key)
    {
        var keys = KeysOver(h, await StoreOfAsync(h, rows));
        var refused = await keys.RequireBoundAsync(Alice, Typed.Kid(key.Kid), KeyActHarness.Copy(key.Material), Ct);
        Assert.False(refused.TryGetValue(out _, out var error), "the reader binds a kid the fold binds no key to");
        Assert.Equal(AuthorKeyErrors.NotBoundByTheLogType, error!.Type);
        Assert.Equal(KeyStatus.Unbound, Require(await keys.StatusAsync(Alice, Typed.Kid(key.Kid), Ct)).Key);
        var set = Require(await keys.KeySetAsync(Alice, Ct));
        Assert.Empty(set.Bound);
    }

    [Fact]
    public async Task SPB1_TheSeamRootsKidBindsNoKeyAndIsRefusedAsAKidTheLogNeverSaw()
    {
        var (h, rows, second) = await SeamAsync();
        var keys = KeysOver(h, await StoreOfAsync(h, rows));

        var refused = await keys.RequireBoundAsync(Alice, Typed.Kid(second.Kid), KeyActHarness.Copy(second.Material), Ct);

        Assert.False(refused.TryGetValue(out _, out var error), "the reader binds the seam root's kid");
        Assert.Equal(await NeverSeenAsync(keys), (error!.Type, error.Title));
        Assert.Equal(AuthorKeyErrors.NotBoundByTheLogType, error.Type);
    }

    [Fact]
    public async Task SPB2_TheSeamRootsKidIsUnboundForEveryLaterRequestAndListedInNoKeySet()
    {
        var (h, rows, second) = await SeamAsync();

        await AssertHoldsNoKeyAsync(h, rows, second);
    }

    [Fact]
    public async Task SPB3_ARootWhoseLaterPairIsSkippedBindsNoKeyYetKeepsItsEnrolmentInstant()
    {
        var (h, rows, first) = await SecondRootAsync();

        var verified = new LifecycleVerifier(h.Verifiers).OfLog(rows).For(Alice);
        Assert.Equal(["agent.enrolled", "agent.key-bound"], verified.Skipped.Select(s => s.Type).ToArray());
        Assert.NotNull(verified.Binding);
        Assert.Empty(verified.Binding!.Keys);
        Assert.Equal(rows[0].ServerTimestamp.Value, verified.Binding.EnrolledAt);
        await AssertHoldsNoKeyAsync(h, rows, first);
    }

    [Fact]
    public async Task SPB4_ARootAloneTheTrueLegacyShapeBindsNoKey()
    {
        var (h, rows, key) = await RootAloneAsync();

        await AssertHoldsNoKeyAsync(h, rows, key);
    }

    [Fact]
    public async Task SPB4b_ARootAlonePlusASkippedRotationRowBindsNoKey()
    {
        var h = new KeyActHarness();
        var a = TestIdentity.New("k-a");
        var b = TestIdentity.New("k-b");
        await h.EnrollAsync(KeyActHarness.Alice, a);
        Require(await h.RotateAsync(KeyActHarness.Alice, a, b));
        var all = await LogAsync(h);
        var rows = new[] { all[0] }.Concat(all.Skip(2)).ToList();
        Assert.Equal(["agent.enrolled", "agent.key-bound"], rows.Select(r => r.Event.Type.Value));
        Assert.Contains(new LifecycleVerifier(h.Verifiers).OfLog(rows).Skipped(), s => s.LogIndex == 1);

        await AssertHoldsNoKeyAsync(h, rows, a);
    }

    [Fact]
    public async Task SPB4c_APairWhoseJwkIsNoKeyIsSkippedAndTheRootBindsNoKey()
    {
        var h = new KeyActHarness();
        var k = TestIdentity.New("k-seven");
        await AppendRowAsync(h, KeyActHarness.Alice, "agent.enrolled", new JsonValue.Object([new("agent_id", S(KeyActHarness.Alice)), new("kid", S(k.Kid))]));
        await AppendRowAsync(h, KeyActHarness.Alice, "agent.key-bound", new JsonValue.Object([new("agent_id", S(KeyActHarness.Alice)), new("jwk", S("not-a-key")), new("kid", S(k.Kid))]));
        var rows = await LogAsync(h);
        Assert.Equal(LifecyclePredicates.StatementMismatch, Assert.Single(new LifecycleVerifier(h.Verifiers).OfLog(rows).Skipped()).Predicate);

        await AssertHoldsNoKeyAsync(h, rows, k);
    }

    /// <summary>SPB6: the controls that must stay green on both builds, so the change cannot be "remove all binding".</summary>
    [Fact]
    public async Task SPB6_TheHonouredPairAndTheHonouredRotationStillBindExactlyTheirKeys()
    {
        var h = new KeyActHarness();
        var a = TestIdentity.New("k-a");
        var b = TestIdentity.New("k-b");
        await h.EnrollAsync(KeyActHarness.Alice, a);
        var keys = h.KeysOver();
        Assert.True((await keys.RequireBoundAsync(Alice, Typed.Kid(a.Kid), KeyActHarness.Copy(a.Material), Ct)).TryGetValue(out _, out var e1), e1?.Type);
        var otherBytes = new Curia.Canon.Jws.PublicKeyMaterial(a.Material.Alg, a.Kid, TestIdentity.New("k-x").Material.Public.ToArray());
        Assert.False((await keys.RequireBoundAsync(Alice, Typed.Kid(a.Kid), otherBytes, Ct)).TryGetValue(out _, out _), "other bytes under a bound kid are bound");

        Require(await h.RotateAsync(KeyActHarness.Alice, a, b));
        var verified = new LifecycleVerifier(h.Verifiers).OfLog(await LogAsync(h)).For(Alice);
        Assert.Equal(["k-a", "k-b"], verified.Binding!.Keys.Select(k => k.Kid).ToArray());
        Assert.All(verified.Binding.Keys, k => Assert.NotEmpty(k.Jwk!.Members));
    }

    /// <summary>
    /// SPB7, the property: over streams built from the fold's own vocabulary (a root, a pair, a pair of another kid, a second root, a pair with no key, a row of another type), the kids the reader binds are the kids of the
    /// <c>agent.key-bound</c> rows the fold honours, in order, and each binding carries a key. The reader and the verifier are one decision.
    /// </summary>
    [Fact]
    public async Task SPB7_TheReadersBindingsAreTheKeysOfTheRowsTheFoldHonours()
    {
        await Gen.Int[0, 5].List[0, 6].SampleAsync(async ops =>
        {
            var h = new KeyActHarness();
            var ka = TestIdentity.New("k-a");
            var kb = TestIdentity.New("k-b");
            foreach (var op in ops)
            {
                var (type, payload) = op switch
                {
                    0 => ("agent.enrolled", Root(ka.Kid)),
                    1 => ("agent.key-bound", Pair(ka)),
                    2 => ("agent.key-bound", Pair(kb)),
                    3 => ("agent.enrolled", Root(kb.Kid)),
                    4 => ("agent.key-bound", Junk(ka.Kid)),
                    _ => ("test.note", new JsonValue.Object([new("agent_id", S(KeyActHarness.Alice)), new("n", S("x"))])),
                };
                await AppendRowAsync(h, KeyActHarness.Alice, type, payload);
            }

            var verified = new LifecycleVerifier(h.Verifiers).OfLog(await LogAsync(h)).For(Alice);
            var honoured = verified.Honoured.Entries.Where(e => e.Type == AgentStandingProjector.KeyBoundType && e.Kid is not null).Select(e => e.Kid!).ToArray();
            var bound = verified.Binding?.Keys.Select(k => k.Kid).ToArray() ?? [];
            Assert.True(honoured.SequenceEqual(bound), $"ops [{string.Join(",", ops)}] fold [{string.Join(",", honoured)}] reader [{string.Join(",", bound)}]");
            Assert.All(verified.Binding?.Keys ?? [], k => Assert.NotEmpty(k.Jwk!.Members));
        }, iter: 150);
    }

    private static JsonValue.Object Root(string kid) => new([new("agent_id", S(KeyActHarness.Alice)), new("kid", S(kid))]);

    private static JsonValue.Object Pair(TestIdentity key) =>
        new([new("agent_id", S(KeyActHarness.Alice)), new("jwk", Require(PublicJwk.Of(key.Material))), new("kid", S(key.Kid))]);

    private static JsonValue.Object Junk(string kid) => new([new("agent_id", S(KeyActHarness.Alice)), new("jwk", S("not-a-key")), new("kid", S(kid))]);
}
