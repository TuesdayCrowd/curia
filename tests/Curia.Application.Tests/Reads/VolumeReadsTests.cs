using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Reads;
using Curia.Tests.Shared;
using Curia.Application.Tests.InMemory;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// PL22 to PL27 over the reference reader (errata G94, amendment 3): search, the inbox and the duplicate refusal give the whole-log page for a scene whose candidates are withheld, restored, unhonoured and twinned, and what a request
/// costs in signatures and rows does not move with the number of moderation records that no request names. The Postgres twin is in <c>Curia.Infrastructure.Tests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class VolumeReadsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(InMemoryEventStore Store, VolumeScene Scene)> NewAsync(int seed)
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        return (store, await VolumeProbes.BuildAsync(store, seed, Ct).ConfigureAwait(false));
    }

    /// <summary>PL23 to PL27: the three readers equal the whole-log oracle at the page, with a withheld post as the top hit, a restored one, an unhonoured record, a twin of a named post and boards wholly and partly moderated.</summary>
    [Fact]
    public async Task PL23_PL27_TheThreeReadersEqualTheWholeLogOracleAtThePage()
    {
        var (store, scene) = await NewAsync(1);
        var differences = await VolumeProbes.DifferencesAsync(store, store, scene, 1, Ct);
        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
    }

    /// <summary>PL24 (the exact second statement): the page over a twin storm equals the whole-log page, with named docs between the 400th row and the 200th distinct digest.</summary>
    [Fact]
    public async Task PL24_TheTwinStormPageEqualsTheWholeLogPageWithNamedDocsBetweenTheCuts()
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var scene = await VolumeScene.CreateAsync(store, 5, Ct);
        var specs = await VolumeProbes.BuildStormAsync(scene);
        var differences = await SearchEquivalence.DifferencesAsync(store, store, specs, Ct, "storm ");
        Assert.True(differences.Count == 0, differences.Count + " difference(s); the first: " + (differences.Count > 0 ? differences[0] : null));
        var search = SearchEquivalence.SearcherOf(specs[0]);
        var prepared = (await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(specs[0], null), Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var read = await SearchRead.ReadAsync(store, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, Ct);
        var docs = Assert.Single(read.Slice.Docs.Values);
        Assert.True(docs.SecondPass, "the storm did not need the exact second statement");
        Assert.Equal(4, docs.Named.Length);
    }

    /// <summary>PL25 and PL26: the board's streams are read only when every discussion post of the board is moderated, and the existence probe returns its named docs only when no unnamed doc matches.</summary>
    [Fact]
    public async Task PL25_PL26_TheBoardStreamsAndTheExistenceProbeAreGuarded()
    {
        var (store, scene) = await NewAsync(3);
        var found = await VolumeProbes.GuardsAsync(store, scene, Ct);
        Assert.True(found.Count == 0, string.Join("; ", found));
    }

    /// <summary>
    /// PL29 (the guard): a question about a post the plan did not read is a fault of the Forum and never "served", a post whose stream was read is served as the verifier says, and a post a clause guarantees no record names is served.
    /// </summary>
    [Fact]
    public async Task PL29_AskingAboutAPostThePlanDidNotReadIsAFaultAndNeverServed()
    {
        var (store, scene) = await NewAsync(4);
        var withheld = scene.Made.First(m => m.Board == "vb" && m.Canonical.Contains("gazette", StringComparison.Ordinal));
        var served = scene.Made.First(m => m.Board == "vb" && m.Canonical.Contains("harbor", StringComparison.Ordinal));

        var slice = await ((Curia.Application.Ports.IPositionedEventReader)store).ReadAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.Aggregates([withheld.Id])), Ct);
        var servable = SearchRead.ServableOf(ReadScene.Verifier.OfSlice(slice), slice);
        Assert.False(servable(withheld.Id), "a withheld post whose stream was read is not served");
        _ = Assert.Throws<OutOfScopeException>(() => servable(served.Id));

        var viaClause = await ((Curia.Application.Ports.IPositionedEventReader)store).ReadAsync(ReadPlan.Of(ReadClause.Keys(), ReadClause.BoardDiscussionOutside("vb", 1)), Ct);
        var outside = SearchRead.ServableOf(ReadScene.Verifier.OfSlice(viaClause), viaClause);
        var found = viaClause.Rows.Select(r => r.Event.AggregateId.Value).First(id => scene.Made.Any(m => m.Id == id));
        Assert.True(outside(found), "the post the board probe found is served by the clause's guarantee");
        _ = Assert.Throws<OutOfScopeException>(() => outside(withheld.Id));
    }

    /// <summary>PL22: the signature count and the rows read of each reader, with a withheld candidate present, are the same at 0 and at 300 records on posts no request names.</summary>
    [Fact]
    public async Task PL22_TheCostOfARequestDoesNotMoveWithTheRecordsNoRequestNames()
    {
        var (store, scene) = await NewAsync(2);
        var parent = scene.Made.First(m => m.Kind == "question").Id;
        var before = await VolumeProbes.CostsAsync(store, store, scene, Ct);

        // The probe is not vacuous: the withheld candidate is decided (a signature), and a candidate that is no record's takes none.
        Assert.True(before.Search.Signatures > 0, "the search decided no record: the scene has no withheld candidate");
        Assert.True(before.Inbox.Signatures > 0, "the inbox decided no record");
        Assert.True(before.DuplicateBoard.Signatures > 0, "the duplicate refusal decided no record of the wholly moderated board");

        await scene.AddUnrelatedRecordsAsync(300, parent);
        var after = await VolumeProbes.CostsAsync(store, store, scene, Ct);
        var moved = VolumeProbes.FirstDifference(before, after);
        Assert.True(moved is null, "a request's cost moved with the records no request names: " + moved);
    }
}
