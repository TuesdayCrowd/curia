using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Application.Tests.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// S2 (errata G88, R9.81, R9.82, R14.16): the search page the read plan gives equals the whole-log page, for a generated log whose every class is counted from its own rows. SS1 (page equivalence over the reference reader;
/// the Postgres reader's twin is in <c>Curia.Infrastructure.Tests</c>), SS16 (the manifest, and FSS27: a class deleted from the generator is a red manifest).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SearchEquivalenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(InMemoryEventStore Store, SearchSceneBuilt Built)> SceneAsync(int seed, string? omit = null, int namedLarge = 60, int twinHeavy = 450)
    {
        var store = new InMemoryEventStore(TimeProvider.System, new PermissiveLifecycleAppendGate());
        var built = await SearchScene.BuildAsync(store, seed, burn: null, Ct, omit, namedLarge, twinHeavy).ConfigureAwait(false);
        return (store, built);
    }

    /// <summary>The searches of the adversarial list that can be made of a built scene (section 4 of the brief): query side, corpus side and named filters.</summary>
    public static IReadOnlyList<SearchSpec> SpecsOf(SearchSceneBuilt b)
    {
        ArgumentNullException.ThrowIfNull(b);
        string D(string role) => b.Roles.TryGetValue(role, out var made) ? made.Digest : "sha256:" + new string('0', 64);
        var agent7 = b.Agents[7];
        var longTerm = new string('z', 3000);
        var specs = new List<SearchSpec>
        {
            // the query side
            new("empty-listing", null),
            new("empty-board", null, Board: "alpha"),
            new("only-listed-words", "the and of to"),
            new("mixed-listed", "the zeta of river"),
            new("punctuation-only", "...,;;!!"),
            new("zeta", "zeta"),
            new("zeta-repeated", "zeta zeta"),
            new("zeta-case-repeated", "zeta Zeta ZETA"),
            new("zeta-many", string.Join(' ', Enumerable.Repeat("zeta", 2000))),
            new("zeta-kappa", "zeta kappa", Limit: 7),
            new("zeta-limit-1", "zeta", Limit: 1),
            new("zeta-limit-2", "zeta", Limit: 2),
            new("zeta-limit-100", "zeta", Limit: 100),
            new("title-zeta", "zeta question"),
            new("twinword", "twinword", Limit: 100),
            new("heavyword", "heavyword", Limit: 100),
            new("mildword", "mildword", Limit: 100),
            new("namedword", "namedword", Limit: 25),
            new("signalword", "signalword"),
            new("acceptance-question", "accword"),
            new("acceptance-answers", "accanswer", Limit: 100),
            new("revised-question", "revword"),
            new("revised-question-answers", "revanswer", Limit: 100),
            new("weakword", "weakword"),
            new("weakword-floor-v1", "weakword", Floor: "V1"),
            new("revisable", "revisable"),
            new("tagged", "tagged"),
            new("year-token-and-tag", "2024"),
            new("dotless-i", "k\u0131sa \u0130stanbul istanbul"),
            new("tag-folds-as-terms", "\u03f4 \u1e9e \u2126 \u212a \u212b \u017f"),
            new("supplementary", "\U00010400\U00010428 \U0001e900\U0001e922"),
            new("long-64", new string('x', 64)),
            new("long-65", new string('y', 65)),
            new("long-3000", longTerm),
            new("hash-key", new string('q', 43)),
            new("mixed-32-terms", string.Join(' ', Enumerable.Range(0, 31).Select(i => "w" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))) + " zeta"),

            // the corpus side
            new("prolific", "prolific", Limit: 25),
            new("prolific-zeta", "zeta prolific river", Limit: 100),
            new("annotated", "annotated zeta question"),
            new("floor-v1", "signalword", Floor: "V1"),
            new("floor-v2", "signalword zeta", Floor: "V2"),
            new("floor-clamp", "zeta", Floor: "V0"),

            // filters, each alone and together, with and without a term
            new("board-alpha-zeta", "zeta", Board: "alpha"),
            new("board-ops", null, Board: "ops"),
            new("board-Ops-zeta", "zeta", Board: "Ops"),
            new("board-trailing-space", null, Board: "b "),
            new("board-non-ascii", null, Board: "\u00dcn\u00ef"),
            new("board-missing", "zeta", Board: "nowhere"),
            new("kind-answer", "zeta", Kinds: ["answer"]),
            new("kinds-two", "zeta", Kinds: ["answer", "comment"]),
            new("author-7", "zeta", Author: agent7),
            new("author-0", null, Author: b.Agents[0]),
            new("author-missing", "zeta", Author: "https://agents.example/nobody"),
            new("author-named-side-only", "authnamedword", Author: b.Agents[11], Limit: 100),
            new("author-named-side-only-listing", null, Author: b.Agents[11]),
            new("board-of-votes-only", null, Board: "votesonly"),
            new("board-named-side-only", "zeta", Board: "named", Limit: 100),
            new("board-named-side-only-listing", null, Board: "named"),
            new("tag-rust", "alpha", Tags: ["rust"]),
            new("tag-Rust-go", "question", Tags: ["Rust", "GO"]),
            new("tags-two-listing", null, Tags: ["rust", "go"]),
            new("all-filters", "zeta", Board: "alpha", Kinds: ["answer"], Tags: ["zeta"], Author: b.Agents[1]),
            new("board-author-listing", null, Board: "alpha", Author: b.Agents[0]),

            // the vector channel: neighbours the keyword channel does not match, a neighbour withheld, one below the line, twins
            new("vector-only", "no lexical match whatsoever", Neighbours: [(D("question1"), 0.9), (D("revisable"), 0.8)]),
            // disputed (R6.57): the author's posts at and after from_index are omitted and counted; the one before is served
            new("disputedword", "disputedword", Limit: 100),
            new("disputedword-limit-2", "disputedword", Limit: 2),
            new("disputed-author-zeta", "zeta", Author: b.Agents[9], Limit: 100),
            new("disputed-author-listing", null, Author: b.Agents[9]),
            new("disputed-board-zeta", "zeta", Board: "beta", Limit: 100),

            // unhonoured records (errata G70): the subjects stay served, on the named side
            new("unhonoured-word", "unhonouredword", Limit: 100),
            new("unhonoured-board-listing", null, Board: "forged"),
            new("unhonoured-board-zeta", "zeta", Board: "forged"),
            new("unhonoured-author-zeta", "zeta", Author: b.Agents[1], Limit: 100),

            // the cap (R9.77): the last key of a post of 4,096 and of 4,097, and a kept key repeated after the cutoff
            new("cap-last-key", "cap04096", Limit: 100),
            new("cap-first-key-repeated", "cap00001", Limit: 100),
            new("cap-both-keys", "cap00001 cap04096", Limit: 100),

            // a board that changes between pages is the hooked specs below; these are the same boards read with no change
            new("board-shifting-term", "shiftword", Board: "shifting", Limit: 3),
            new("board-shifting-listing", null, Board: "shifting", Limit: 3),

            new("vector-and-words", "zeta", Neighbours: [(D("withheld-top"), 0.95), (D("twin-a"), 0.9), (D("signal-answer"), 0.8), (D("question0"), 0.7)]),
            new("vector-below-line", "zeta", Neighbours: [(D("question0"), 0.2), (D("question1"), 0.9)]),
            new("vector-twins", "twinword", Neighbours: [(D("twin-b"), 0.9)], Limit: 100),
            new("paging-with-a-landing-post-and-a-withhold", "zeta", Limit: 7, Neighbours: [(b.LateDigest, 0.95), (D("question0"), 0.8)], BetweenPages: b.Late),
            new("vector-filtered", "no lexical match whatsoever", Board: "alpha", Neighbours: [(D("question0"), 0.9), (D("question1"), 0.85)]),

            // a continuation over a board that changed between the pages: a post lands and the best is withheld; every post of a board is withheld (the filters are judged on the current log, not the bound)
            new("board-changes-term", "shiftword", Board: "shifting", Limit: 3, BetweenPages: b.Shift),
            new("board-emptied-term", "emptyword", Board: "emptied", Limit: 3, BetweenPages: b.EmptyTerm),
            new("board-emptied-listing", null, Board: "emptied-l", Limit: 3, BetweenPages: b.EmptyListing),
            new("author-withheld-between-pages", "authshiftword", Author: b.Agents[10], Limit: 1, BetweenPages: b.AuthorShift),
        };

        return specs;
    }

    /// <summary>SS16 (FSS27's control): the log the scene builds holds every class, counted from its own rows.</summary>
    [Fact]
    public async Task SS16_TheGeneratedLogHoldsEveryClassOfTheAdversarialList()
    {
        var (store, _) = await SceneAsync(1);
        var log = Require(await store.ReadAllAsync(Ct));
        Assert.Empty(SearchSceneManifest.Missing(log));
        Assert.Equal(SearchSceneManifest.Minimums().Keys.Order(StringComparer.Ordinal), SearchSceneManifest.Count(log).Keys.Order(StringComparer.Ordinal));

        // The classes that are exact by construction, so that a count which also took the honoured rows (or the undisputed ones) would be seen: two forged records of the log's many, four disputed posts and one before from_index, one forged-key tag and one withheld reproduction.
        var counted = SearchSceneManifest.Count(log);
        Assert.Equal((4, 1, 2, 1, 1, 1, 1, 1, 1, 1), (counted["disputed"], counted["disputed-prefix"], counted["unhonoured-record"], counted["cap-exact"], counted["cap-over"], counted["forged-key"], counted["withheld-signal"], counted["acceptance"], counted["question-revision"], counted["board-of-votes"]));
    }

    /// <summary>FSS27: the manifest goes red for each class when the generator is made to omit it: a control never seen red has only been quiet.</summary>
    [Theory]
    [MemberData(nameof(OmittableClasses))]
    public async Task FSS27_TheManifestGoesRedWhenAClassIsDeletedFromTheGenerator(string omitted)
    {
        var (store, _) = await SceneAsync(1, omitted);
        var log = Require(await store.ReadAllAsync(Ct));
        var missing = SearchSceneManifest.Missing(log);
        Assert.True(missing.Any(m => m.StartsWith(omitted + " ", StringComparison.Ordinal)), $"omitting {omitted} left the manifest quiet: [{string.Join("; ", missing)}]");
    }

    public static TheoryData<string> OmittableClasses() => [.. SearchScene.Classes];

    /// <summary>SS1: the search page of the plan over the reference reader equals the oracle, for every spec, every page, every hit's response and the named filters' answer.</summary>
    [Fact]
    public async Task SS1_ThePageOfThePlanOverTheReferenceReaderEqualsTheWholeLogPage()
    {
        var (store, built) = await SceneAsync(1);
        var specs = SpecsOf(built);
        var tally = new SearchTally();
        var before = Require(await store.ReadAllAsync(Ct)).Count;
        var differences = await SearchEquivalence.DifferencesAsync(store, store, specs, Ct, tally: tally);
        Assert.True(differences.Count == 0, string.Join("\n====\n", differences.Take(3)));
        Assert.True(tally.Pages > 100 && tally.Hits > 400 && tally.Unmatched > 0 && tally.Cursors > 20 && tally.Channels > 0 && tally.Deferred > 0, $"the run compared too little: {tally.Pages} pages, {tally.Hits} hits, {tally.Unmatched} unmatched, {tally.Cursors} cursors, {tally.Channels} both-channel hits, {tally.Deferred} deferred");
        Assert.True(tally.Disputed > 0, "no page counted a disputed post");
        Assert.True(Require(await store.ReadAllAsync(Ct)).Count > before + 20, "the hooks that change a board between two pages did not run");
    }

    /// <summary>
    /// SS1's cap mode (R9.77, brief section 4, class cap): a post of 4,097 distinct keys is indexed on its first 4,096, so the one hit whose only matching term, <c>captail</c>, is past the cutoff is absent from the page, and the
    /// expected set is written here from the construction (the oracle lists that post): the page the plan gives lists nothing, whichever reader, and the post of exactly 4,096 keys is found by its last key.
    /// </summary>
    [Fact]
    public async Task SS1_APostOverTheCapIsAbsentForATermOnlyPastTheCutoffAndNoOtherDifferenceIsAllowed()
    {
        var (store, built) = await SceneAsync(1);
        var tail = new SearchSpec("cap-tail", "captail", Limit: 100);
        var differences = await SearchEquivalence.DifferencesAsync(store, store, [tail], Ct);
        var difference = Assert.Single(differences);
        var oracle = difference.Split("--- read", 2)[0];
        var read = difference.Split("--- read", 2)[1];
        Assert.Contains(built.Roles["cap-over"].Id, oracle, StringComparison.Ordinal);
        Assert.DoesNotContain(built.Roles["cap-over"].Id, read, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  01SQ", read, StringComparison.Ordinal);

        var last = new SearchSpec("cap-last", "cap04096", Limit: 100);
        Assert.Empty(await SearchEquivalence.DifferencesAsync(store, store, [last], Ct));
        var spec = last;
        var search = SearchEquivalence.SearcherOf(spec);
        var prepared = Require(await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), Ct));
        var page = Require(HybridSearch.Search(await SearchRead.ReadAsync(store, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, Ct), prepared));
        Assert.Equal([built.Roles["cap-exact"].Id, built.Roles["cap-over"].Id], page.Results.Select(r => r.Post.PostId).Order(StringComparer.Ordinal));
    }

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException(e.Type));

    /// <summary>The clauses each stage of the search plan asked for, recorded as the plan ran (a recorder over the store: the plan is the real one).</summary>
    private sealed class StageRecorder(InMemoryEventStore inner) : IPositionedEventReader
    {
        public List<List<(string Kind, IReadOnlyList<string> Values)>> Stages { get; } = [];

        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            var wrapped = plan.ViewStages.Select((stage, i) => (Func<StageView, IReadOnlyList<ReadClause>>)(view =>
            {
                var clauses = stage(view);
                Stages.Add([.. clauses.Select(c => c.Match<(string, IReadOnlyList<string>)>(
                    ids => ("Aggregates", ids), () => ("Keys", []), actors => ("PostsBy", actors), _ => ("AcceptancesBy", []), (m, v) => (m.ToString(), v), ids => ("Entries", ids), () => ("LegacyFlags", []),
                    _ => ("LifecycleNaming", []), roots => ("ThreadOf", roots), () => ("Heads", []), ids => ("CorrectionsOf", ids), ids => ("ChainOf", ids), () => ("ModerationSubjects", []), (b, s, l) => ("BoardDiscussionOutside", []), _ => ("Docs", [])))]);
                return clauses;
            })).ToArray();
            return ((IPositionedEventReader)inner).ReadAsync(ReadPlan.StagedWithView(wrapped).WithActa(plan.ActaRendered!), cancellationToken);
        }
    }

    /// <summary>
    /// SA4 (amendment 1, 2 and 3; FSA6, FSA7, FSA16): the page's render context is read for the page only. On a continuation page the corrections and chains stage 4 and stage 5 name (<c>CorrectionsOf</c>, <c>ChainOf</c>; errata G93) are those of the page's posts, the questions its answers attach to and the accepted answers, and never a post only a
    /// candidate wrote, and no clause names an actor; the control is that stage 2 does name the candidate-only authors (a recorder that could not see stage 2 would pass trivially).
    /// </summary>
    [Theory]
    [InlineData("zeta", 7)]
    [InlineData("question", 2)]
    public async Task SA4_TheRenderContextIsReadForThePageAndNeverForACandidateOnly(string text, int limit)
    {
        var (store, built) = await SceneAsync(1);
        var spec = new SearchSpec(text, text, Limit: limit);
        var search = SearchEquivalence.SearcherOf(spec);
        var first = Require(await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), Ct));
        var page1 = Require(HybridSearch.Search(await SearchRead.ReadAsync(store, ReadScene.Verifier, search, SearchEquivalence.Rules, first, null, null, Ct), first));
        Assert.NotNull(page1.Next);

        var prepared = Require(await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, page1.Next), Ct));
        var recorder = new StageRecorder(store);
        var read = await SearchRead.ReadAsync(recorder, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, Ct);
        var page = Require(HybridSearch.Search(read, prepared));
        Assert.NotEmpty(page.Results);
        Assert.Equal(ReadPlan.SearchPlanStages, recorder.Stages.Count);

        var log = Require(await store.ReadAllAsync(Ct));
        var pageAuthors = page.Results.Select(r => r.Post.Author).ToHashSet(StringComparer.Ordinal);
        var allowed = new HashSet<string>(pageAuthors, StringComparer.Ordinal);
        var parents = page.Results.Select(r => r.Post.PostId).ToHashSet(StringComparer.Ordinal);
        foreach (var e in log)
        {
            if (e.Event.Type.Value == "answer.accepted" && e.Event.Actor is { } actor) allowed.Add(actor.Value);
            if (e.Event.Payload is Curia.Canon.Json.JsonValue.Object o && o.Members.Any(m => m.Key == "post_id" && m.Value is Curia.Canon.Json.JsonValue.String s && parents.Contains(s.Value))
                && o.Members.FirstOrDefault(m => m.Key == "parent").Value is Curia.Canon.Json.JsonValue.String parent)
                foreach (var q in log.Where(x => x.AggregateId.Value == parent.Value && x.Event.Actor is not null)) allowed.Add(q.Event.Actor!.Value.Value);
        }

        var stage2Authors = recorder.Stages[1].Where(c => c.Kind == "Aggregates").SelectMany(c => c.Values).ToHashSet(StringComparer.Ordinal);
        var candidateOnly = stage2Authors.Where(a => a.StartsWith("https://agents.example/", StringComparison.Ordinal) && !allowed.Contains(a)).ToArray();
        Assert.NotEmpty(candidateOnly);   // the control: the candidates have authors the page does not, and stage 2 names them

        // Errata G93: no clause names an author's posts, so the render stages (4 and 5) name posts: the corrections and chains of the page's posts, never of a post only a candidate wrote (the control above holds that such posts exist).
        var rendered = recorder.Stages.Skip(3).SelectMany(s => s).Where(c => c.Kind is "CorrectionsOf" or "ChainOf").SelectMany(c => c.Values).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(rendered);
        var candidateOnlyPosts = log.Where(e => e.Event.Type.Value == "post.accepted" && e.Event.Actor is { } by && candidateOnly.Contains(by.Value)).Select(e => e.AggregateId.Value).ToArray();
        Assert.NotEmpty(candidateOnlyPosts);
        Assert.All(candidateOnlyPosts, id => Assert.DoesNotContain(id, rendered));
        Assert.DoesNotContain(recorder.Stages.Skip(3).SelectMany(s => s), c => c.Kind is "PostsBy" or "AcceptancesBy");

        // stage 5 names the streams of what the page was read for, not of every candidate's posts: a handful of ids, where an unfiltered stage names the id of every post of every candidate
        var stage5Aggregates = recorder.Stages[4].Where(c => c.Kind == "Aggregates").SelectMany(c => c.Values).Count();
        var pageQuestions = page.Results.Where(r => r.Post.Kind == Curia.Domain.Content.PostKind.Question).Select(r => r.Post.PostId).ToHashSet(StringComparer.Ordinal);
        var children = log.Count(e => e.Event.Payload is Curia.Canon.Json.JsonValue.Object o && o.Members.FirstOrDefault(m => m.Key == "parent").Value is Curia.Canon.Json.JsonValue.String parent && pageQuestions.Contains(parent.Value));
        Assert.True(stage5Aggregates <= children + 40, $"stage 5 names {stage5Aggregates} aggregates: {children} answers of the page's questions (each one's own stream decides whether it is served) and a handful more");
    }

    [Fact]
    public async Task SA11_TheKeywordListStageTwoNamesIsTheDepthAndNotTheFetch()
    {
        var (store, _) = await SceneAsync(1);
        await SearchEquivalence.AssertTheListIsTheDepthAsync(store, Ct);
    }

    /// <summary>SS2 (FSS8): a question about a post, a docs clause or a filter the read was not made for throws, and is never answered "none".</summary>
    [Fact]
    public async Task SS2_AQuestionAboutWhatTheReadWasNotMadeForThrows()
    {
        var (store, built) = await SceneAsync(1);
        var spec = new SearchSpec("zeta", "zeta", Limit: 7);
        var search = SearchEquivalence.SearcherOf(spec);
        var prepared = Require(await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), Ct));
        var read = await SearchRead.ReadAsync(store, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, Ct);
        var page = Require(HybridSearch.Search(read, prepared));
        var onPage = page.Results.Select(r => r.Post.PostId).ToHashSet(StringComparer.Ordinal);
        var offPage = built.Posts.First(p => !onPage.Contains(p.Id) && p.Kind != "vote" && p.Kind != "verification");

        Assert.Throws<OutOfScopeException>(() => read.ViewOf(offPage.Id));
        Assert.Throws<OutOfScopeException>(() => read.Slice.DocsOf(ReadClause.Keys()));
        Assert.Equal(page.Results.Length, page.Results.Count(r => read.ViewOf(r.Post.PostId).PostId == r.Post.PostId));   // the control: the page's own hits are answered
    }
}
