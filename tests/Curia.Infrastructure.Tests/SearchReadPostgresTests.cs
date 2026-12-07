using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Tests;
using Curia.Application.Tests.Reads;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// S2 over the database (errata G88, R9.81, R11.119): SS1's third way, the plan over Postgres, whose index rows the real append wrote, held to the oracle over the same log, with identity values burnt between appends so that
/// a log index is never a <c>seq</c> minus one; and SS10, the partition's exactness at the sizes where an implementation that reads one chunk is right until the 201st or the 1,001st.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "xUnit discovers a concrete test class only when it is public.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every interpolated identifier is a schema name this fixture generated from a GUID's hex digits.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SearchReadPostgresTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(PostgresEventStore Store, SearchSceneBuilt Built, string Schema)> SceneAsync(int seed, int namedLarge = 60, int twinHeavy = 450)
    {
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var store = new PostgresEventStore(fixture.AppRoleDataSource, TimeProvider.System, fixture.PermissiveLifecycleGate(), schema);

        async Task Burn()
        {
            await using var connection = await fixture.AdminDataSource.OpenConnectionAsync(Ct);
            await using var command = new NpgsqlCommand($"SELECT nextval(pg_get_serial_sequence('\"{schema}\".events', 'seq'));", connection);
            await command.ExecuteScalarAsync(Ct);
        }

        var built = await SearchScene.BuildAsync(store, seed, Burn, Ct, namedLarge: namedLarge, twinHeavy: twinHeavy);
        return (store, built, schema);
    }

    [Fact]
    public async Task SS1_ThePageOfThePlanOverPostgresEqualsTheWholeLogPage()
    {
        var (store, built, _) = await SceneAsync(1);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        Assert.Empty(SearchSceneManifest.Missing(all));
        Assert.True(all[^1].Seq.Value > all.Count, "the scene burnt no identity value");

        var tally = new SearchTally();
        var differences = await SearchEquivalence.DifferencesAsync(store, store, SearchEquivalenceTests.SpecsOf(built), Ct, "postgres ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Pages > 100 && tally.Hits > 400 && tally.Unmatched > 0 && tally.Cursors > 20 && tally.Channels > 0 && tally.Deferred > 0, $"the run compared too little: {tally.Pages} pages, {tally.Hits} hits, {tally.Unmatched} unmatched, {tally.Cursors} cursors, {tally.Channels} both-channel hits, {tally.Deferred} deferred");
        Assert.True(tally.Disputed > 0, "no page counted a disputed post");
        Assert.True((await store.ReadAllAsync(Ct)).Match(v => v.Count, e => throw new InvalidOperationException(e.Type)) > all.Count + 20, "the hooks that change a board between two pages did not run");
    }

    /// <summary>SS1's cap mode over the database (R9.77): the post of 4,097 keys is absent for the term past the cutoff, its first 4,096 keys are found, and the post of exactly 4,096 is found by its last key.</summary>
    [Fact]
    public async Task SS1_APostOverTheCapIsAbsentForATermOnlyPastTheCutoffOverPostgres()
    {
        var (store, built, _) = await SceneAsync(4);
        var differences = await SearchEquivalence.DifferencesAsync(store, store, [new SearchSpec("cap-tail", "captail", Limit: 100)], Ct, "postgres ");
        var difference = Assert.Single(differences);
        var parts = difference.Split("--- read", 2);
        Assert.Contains(built.Roles["cap-over"].Id, parts[0], StringComparison.Ordinal);
        Assert.DoesNotContain(built.Roles["cap-over"].Id, parts[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\n  01SQ", parts[1], StringComparison.Ordinal);
        Assert.Empty(await SearchEquivalence.DifferencesAsync(store, store, [new SearchSpec("cap-last", "cap04096", Limit: 100), new SearchSpec("cap-first-repeated", "cap00001", Limit: 100)], Ct, "postgres "));
    }

    /// <summary>
    /// SS10 / FSS24: the named side at the sizes where a one-chunk implementation is right until the 201st and an array limit until the 1,001st: 1,500 withheld posts, every one of them a match for "zeta" (more than 200 withheld
    /// matches in all), with a restored one among them. The page of each query equals the oracle's.
    /// </summary>
    [Fact]
    public async Task SS10_FifteenHundredNamedDocsAreAnsweredAsTheOracleAnswersThem()
    {
        var (store, built, _) = await SceneAsync(2, namedLarge: 1500, twinHeavy: 24);
        var all = (await store.ReadAllAsync(Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        Assert.Empty(SearchSceneManifest.Missing(all, namedLarge: 1500, twinHeavy: 24));

        var wanted = new[] { "zeta", "zeta-repeated", "zeta-limit-100", "twinword", "empty-listing", "vector-and-words", "board-alpha-zeta", "kind-answer", "namedword" };
        var specs = SearchEquivalenceTests.SpecsOf(built).Where(s => wanted.Contains(s.Name, StringComparer.Ordinal)).ToArray();
        Assert.Equal(wanted.Length, specs.Length);
        var tally = new SearchTally();
        var differences = await SearchEquivalence.DifferencesAsync(store, store, specs, Ct, "named-1500 ", tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Pages > 10 && tally.Hits > 100, $"the run compared too little: {tally.Pages} pages, {tally.Hits} hits");
    }

    /// <summary>SA11 over the database: the keyword list is the depth in distinct digests and not the fetch.</summary>
    [Fact]
    public async Task SA11_TheKeywordListStageTwoNamesIsTheDepthAndNotTheFetch()
    {
        var (store, _, _) = await SceneAsync(5);
        await SearchEquivalence.AssertTheListIsTheDepthAsync(store, Ct);
    }

    /// <summary>SA1 over the database: the second statement is taken for the twin-heavy query and for no other of the generated list, and the page equals the oracle's whichever statement made it.</summary>
    [Fact]
    public async Task SA1_TheSecondStatementIsTakenForATwinHeavyQueryAndForNoOther()
    {
        var (store, built, _) = await SceneAsync(3);
        var verifier = Curia.Application.Tests.Reads.ReadScene.Verifier;
        var taken = new List<string>();
        foreach (var spec in SearchEquivalenceTests.SpecsOf(built).Where(s => s.BetweenPages is null))
        {
            var search = SearchEquivalence.SearcherOf(spec);
            var prepared = (await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
            var read = await SearchRead.ReadAsync(store, verifier, search, SearchEquivalence.Rules, prepared, spec.Board, spec.Author, Ct);
            if (read.Slice.Docs.Values.Any(d => d.SecondPass)) taken.Add(spec.Name);
        }

        Assert.Equal(["heavyword"], taken);
    }
}
