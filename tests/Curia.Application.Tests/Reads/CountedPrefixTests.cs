using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Application.Tests.InMemory;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// PL2's combined arm, PL9 and PL14 over the Application's reader (errata G94, R11.125): at every prefix of a seeded run at which an act occurred, the counted read decides Table 11's facts and the instant T1 was reached as the whole-log fold
/// decides them (the oracle is the fold, shaped differently from the ledger's arithmetic), with and without the findings arm. The classes the run produced are asserted nonzero before the equality means anything; the Postgres twin runs the same
/// scenes over the real ledger (<c>CountedStandingPostgresTests.PL2_AtEveryPrefix...</c>), where the ledger is a table and not the reference reader's own derivation.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountedPrefixTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task PL2_PL9_PL14_TheCountedReadIsTheFoldsAtEveryPrefix(int seed)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var differences = new List<string>();
        var compared = 0;
        var acts = 0;
        var model = new CountedModel();
        var classes = await CountedScene.RunAsync(store, seed, async act =>
        {
            acts++;
            var (found, _, n) = await CountedScene.CompareAsync(store, store, seed, $"after {act} #{acts}", ct, model).ConfigureAwait(true);
            differences.AddRange(found);
            compared += n;
        }, ct, model).ConfigureAwait(true);

        Assert.True(compared >= 8 * 30, $"{compared} comparisons over {acts} acts");
        Assert.True(differences.Count == 0, differences.Count + " differ; the first: " + differences.FirstOrDefault());
        Assert.True(classes["question"] >= 3 && classes["answer"] >= 1, "the run made no questions and answers");
    }

    /// <summary>The classes are the premise of every equality above: over a few seeds each is produced at least once, so no equality is vacuous for one the generator cannot make.</summary>
    [Fact]
    public async Task PL2_EveryClassOfTheGeneratorIsProducedOverTheSeeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var total = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var seed = 1; seed <= 12; seed++)
        {
            var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
            var classes = await CountedScene.RunAsync(store, seed, _ => Task.CompletedTask, ct).ConfigureAwait(true);
            foreach (var (name, n) in classes.All) total[name] = total.GetValueOrDefault(name) + n;
        }

        var missing = CountedScene.Expected.Where(c => total.GetValueOrDefault(c) == 0).ToArray();
        Assert.True(missing.Length == 0, "classes never produced: " + string.Join(", ", missing) + " (produced: " + string.Join(", ", total.Select(kv => kv.Key + "=" + kv.Value)) + ")");
    }

    /// <summary>
    /// PL2 class 11 (a bad signature, an unsigned row) against the scene's own bookkeeping: the restores a holder of INSERT forges for every upheld post decide nothing, so every agent's counts are still the hand model's. The oracle is the
    /// model, not a fold: a defect common to the counted read and the fold (a record honoured because it exists) would leave them equal and the model unequal.
    /// </summary>
    [Fact]
    public async Task PL2_ForgedRestoresDecideNothingAgainstTheScenesOwnBookkeeping()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var model = new CountedModel();
        _ = await CountedScene.RunAsync(store, 6, _ => Task.CompletedTask, ct, model).ConfigureAwait(true);
        Assert.True(CountedScene.AgentsOf(6).Sum(model.UpheldFlags) >= 1, "the scene upheld nothing: a forged restore has nothing to lift");

        var forged = await CountedScene.ForgeRestoresAsync(store, ct).ConfigureAwait(true);
        Assert.True(forged >= 2, $"{forged} forged rows");
        var (differences, _, compared) = await CountedScene.CompareAsync(store, store, 6, "after the forgeries", ct, model).ConfigureAwait(true);
        Assert.True(compared > 0 && differences.Count == 0, differences.Count > 0 ? differences[0] : string.Empty);
    }
}
