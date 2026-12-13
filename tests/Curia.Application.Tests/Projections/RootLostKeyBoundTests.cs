using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// RKB1 to RKB3 (the architect's ruling of 2026-12-12 on an enrolment key binding whose enrolment root was lost; errata G122). Each probe runs the real fold (<see cref="LifecycleVerifier"/>) and the real
/// log-bound-key reader (<see cref="LogBoundKeys"/>) over rows the repair would write, not a model of them: the ruling's claims are about what those two readers do with the orphan.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RootLostKeyBoundTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} {e.Detail}"));

    private static async Task<IReadOnlyList<AppendedEvent>> LogAsync(KeyActHarness h) => Require(await h.Events.ReadAllAsync(Ct).ConfigureAwait(false));

    /// <summary>A store holding exactly <paramref name="rows"/>, as the repaired log would: the same events, in order, one aggregate version each.</summary>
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

    [Fact]
    public async Task RKB1_AKeyBindingWhoseRootIsLostIsSkippedBindsNoKeyAndAnotherIdentityMayBindTheSameBytes()
    {
        var h = new KeyActHarness();
        var key = TestIdentity.New("k-orphan");
        // The same public bytes under another kid (the registry refuses one kid for two agents, and a second identity holding the bytes is an accepted non-property).
        var sameBytes = new TestIdentity(new Curia.Canon.Jws.PublicKeyMaterial("ES256", "k-bob", key.Material.Public.ToArray()), new Curia.Canon.Jws.SigningKey("ES256", "k-bob", key.Signing.Private.ToArray()));
        Curia.Application.Tests.KnownKeys.Remember(sameBytes.Material, sameBytes.Signing.Private.ToArray());
        await h.EnrollAsync(KeyActHarness.Alice, key);
        await h.EnrollAsync(KeyActHarness.Bob, sameBytes);
        var rows = (await LogAsync(h)).Skip(1).ToList();
        Assert.Equal(["agent.key-bound", "agent.enrolled", "agent.key-bound"], rows.Select(r => r.Event.Type.Value));

        var verified = new LifecycleVerifier(h.Verifiers).OfLog(rows);
        var skipped = Assert.Single(verified.Skipped());
        Assert.Equal((0, "agent.key-bound", LifecyclePredicates.BrokenLink), (skipped.LogIndex, skipped.Type, skipped.Predicate));
        Assert.Null(verified.For(Typed.Agent(KeyActHarness.Alice)).Binding);

        Assert.Null(verified.For(Typed.Agent(KeyActHarness.Alice)).Binding);

        var keys = KeysOver(h, await StoreOfAsync(h, rows));
        var refused = await keys.RequireBoundAsync(Typed.Agent(KeyActHarness.Alice), Typed.Kid("k-orphan"), KeyActHarness.Copy(key.Material), Ct);
        Assert.False(refused.TryGetValue(out _, out _), "the orphan binds no key");
        var other = await keys.RequireBoundAsync(Typed.Agent(KeyActHarness.Bob), Typed.Kid("k-bob"), KeyActHarness.Copy(sameBytes.Material), Ct);
        Assert.True(other.TryGetValue(out _, out var otherError), otherError?.Type);
    }

    /// <summary>
    /// Seam_RKB2, a characterisation (register item 448's lead; expected to flip when that item lands), as measured: a root appended under the SAME identifier after the orphan has its pair skipped as broken-link, as the ruling says, and the real
    /// log-bound-key reader still answers for the root's own <c>kid</c> (a kid-only binding, which answers on the kid alone), so a re-enrolment under the old identifier is not provably barred from a live key.
    /// The words of the obligation ("a new identifier") are therefore cautious and not necessary; the architect has this finding (the probe pins what the readers do, not what the ruling expects).
    /// </summary>
    [Fact]
    public async Task Seam_RKB2_ALaterRootUnderTheSameIdentifierHasItsPairSkippedButItsRootsKidIsStillBoundByTheReader()
    {
        var first = new KeyActHarness();
        await first.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-first"));
        var second = new KeyActHarness();
        var again = TestIdentity.New("k-second");
        await second.EnrollAsync(KeyActHarness.Alice, again);
        var rows = (await LogAsync(first)).Skip(1).Concat(await LogAsync(second)).ToList();
        Assert.Equal(["agent.key-bound", "agent.enrolled", "agent.key-bound"], rows.Select(r => r.Event.Type.Value));

        var verified = new LifecycleVerifier(first.Verifiers).OfLog(rows);
        Assert.Contains(verified.Skipped(), s => s is { LogIndex: 2, Type: "agent.key-bound", Predicate: LifecyclePredicates.BrokenLink });
        Assert.DoesNotContain(verified.Skipped(), s => s.LogIndex == 1);

        var keys = KeysOver(first, await StoreOfAsync(first, rows));
        var answered = await keys.RequireBoundAsync(Typed.Agent(KeyActHarness.Alice), Typed.Kid("k-second"), KeyActHarness.Copy(again.Material), Ct);
        Assert.True(answered.TryGetValue(out _, out var error), "the reader binds the root's kid: " + error?.Type);
    }

    [Fact]
    public async Task RKB3_TheRepairOwesOneObligationPerIdentityWhoseRootIsLostAndTheCountEqualsWhatTheFoldSkips()
    {
        var h = new KeyActHarness();
        await h.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-a"));
        await h.EnrollAsync(KeyActHarness.Bob, TestIdentity.New("k-b"));
        var rows = await LogAsync(h);
        var entries = rows.Select((r, i) => (ProvenEntry)(r.Event.Type.Value == "agent.enrolled"
            ? new ProvenLostEntry(i, Require(LogLeaf.Hash(r)))
            : new ProvenRow(i, r))).ToImmutableArray();
        var verifier = new LifecycleVerifier(h.Verifiers);

        var plan = Assert.IsType<ClosurePlanned>(GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), verifier)).Plan;

        // The expected count is the fold's, over the rows the repair writes: the identities whose key binding the Forum will skip as broken-link.
        var folded = verifier.OfLog([.. plan.Proven.Rows]).Skipped()
            .Where(s => s is { Type: "agent.key-bound", Predicate: LifecyclePredicates.BrokenLink })
            .Select(s => s.Aggregate).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var owed = plan.Obligations.Where(o => o.Why == RowFateKind.KeptNotHonoured).Select(o => o.Subject).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, folded.Length);
        Assert.Equal(folded, owed);
        Assert.All(plan.Obligations.Where(o => o.Why == RowFateKind.KeptNotHonoured), o => Assert.Equal(ObligationSigner.Agent, o.Signer));
        Assert.Equal(2, plan.Fates.Count(f => f.Kind == RowFateKind.KeptNotHonoured));
    }

    [Fact]
    public async Task RKB3b_AnIdentityWithTwoOrphanBindingsOwesOneObligationNotTwo()
    {
        var first = new KeyActHarness();
        await first.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-one"));
        var second = new KeyActHarness();
        await second.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-two"));
        var one = await LogAsync(first);
        var two = await LogAsync(second);
        // The root is lost; two bindings of the one identity survive it.
        var rows = new List<AppendedEvent> { one[0], one[1], two[1] };
        var entries = rows.Select((r, i) => (ProvenEntry)(i == 0 ? new ProvenLostEntry(0, Require(LogLeaf.Hash(r))) : new ProvenRow(i, r))).ToImmutableArray();

        var plan = Assert.IsType<ClosurePlanned>(GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), new LifecycleVerifier(first.Verifiers))).Plan;

        Assert.Single(plan.Obligations, o => o.Why == RowFateKind.KeptNotHonoured);
        Assert.Equal(2, plan.Fates.Count(f => f.Kind == RowFateKind.KeptNotHonoured));
    }

    /// <summary>
    /// RKB2' (the architect's ruling, 2026-12-12): through the real <see cref="EnrollIdentity"/>, an enrolment of an identifier whose log holds only the orphan is refused <c>IdentifierReserved</c>, whether the key store holds
    /// nothing or holds the key, appends nothing, and the log-bound-key reader answers <c>NotBoundByTheLog</c> for the orphan's kid.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RKB2prime_TheRouteRefusesAnEnrolmentOfAnIdentifierWhoseOnlyRowIsTheOrphan(bool storeHoldsTheKey)
    {
        var first = new KeyActHarness();
        var key = TestIdentity.New("k-orphan");
        await first.EnrollAsync(KeyActHarness.Alice, key);
        var orphanOnly = (await LogAsync(first)).Skip(1).ToList();
        var store = await StoreOfAsync(first, orphanOnly);
        var registry = storeHoldsTheKey ? first.Registry : new InMemoryAuthorKeyRegistry();
        var verifier = new LifecycleVerifier(first.Verifiers);
        var enroll = new EnrollIdentity(store, registry, new EnrollAgent(store, verifier, first.Clock), verifier, first.Clock);

        var refused = await enroll.EnrollAsync(Typed.Agent(KeyActHarness.Alice), KeyActHarness.Copy(key.Material), Ct);
        Assert.False(refused.TryGetValue(out _, out var error));
        Assert.Equal(EnrollmentErrors.IdentifierReservedType, error!.Type);
        Assert.Single(Require(await store.ReadAllAsync(Ct)));

        var bound = await KeysOver(first, store).RequireBoundAsync(Typed.Agent(KeyActHarness.Alice), Typed.Kid("k-orphan"), KeyActHarness.Copy(key.Material), Ct);
        Assert.False(bound.TryGetValue(out _, out var notBound));
        Assert.Equal(AuthorKeyErrors.NotBoundByTheLogType, notBound!.Type);
    }

    /// <summary>RKB4: sources that make an orphan followed by a root for the same identity are refused, and no row is planned.</summary>
    [Fact]
    public async Task RKB4_AnOrphanFollowedByARootForTheSameIdentityIsRefusedAndNoRowIsPlanned()
    {
        var first = new KeyActHarness();
        await first.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-first"));
        var second = new KeyActHarness();
        await second.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-second"));
        var rows = (await LogAsync(first)).Skip(1).Concat(await LogAsync(second)).ToList();
        var entries = rows.Select((r, i) => (ProvenEntry)new ProvenRow(i, r)).ToImmutableArray();

        var outcome = GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), new LifecycleVerifier(first.Verifiers));

        var refused = Assert.IsType<ClosureOrphanThenRoot>(outcome);
        Assert.Equal(KeyActHarness.Alice, refused.Identity);
    }

    /// <summary>RKB4 control: the same two enrolments in the order the Forum writes them (root, pair, then nothing) are planned.</summary>
    [Fact]
    public async Task RKB4b_ARootBeforeItsPairIsPlannedAndNothingIsRefused()
    {
        var h = new KeyActHarness();
        await h.EnrollAsync(KeyActHarness.Alice, TestIdentity.New("k-a"));
        var rows = await LogAsync(h);
        var entries = rows.Select((r, i) => (ProvenEntry)new ProvenRow(i, r)).ToImmutableArray();
        Assert.IsType<ClosurePlanned>(GapClosure.Plan(new ProvenLog(rows.Count, entries, [], [], [], null, []), new LifecycleVerifier(h.Verifiers)));
    }
}
