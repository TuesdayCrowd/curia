using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Reads;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Retrieval;
using Curia.Domain.Search;
using Curia.Domain.Verification;
using Xunit;

namespace Curia.Application.Tests.Reads;

/// <summary>One search the equivalence runs: the request as the route builds it and the vector neighbours the index would answer (digest and cosine, nearest first).</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed record SearchSpec(
    string Name, string? Text, string? Board = null, IReadOnlyList<string>? Kinds = null, IReadOnlyList<string>? Tags = null, string? Author = null, string? Floor = null,
    int Limit = 25, IReadOnlyList<(string Digest, double Cosine)>? Neighbours = null, Func<Task>? BetweenPages = null);

/// <summary>What an equivalence run compared, so a green run that compared nothing is not read as a pass.</summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public sealed class SearchTally
{
    public int Pages { get; set; }

    public int Hits { get; set; }

    public int Unmatched { get; set; }

    public int Cursors { get; set; }

    public int Channels { get; set; }

    public int Deferred { get; set; }

    public int Disputed { get; set; }
}

internal sealed record Whole(
    VerifiedLog Verified, ImmutableArray<PostView> Views, Dictionary<string, PostView> ById, Func<string, bool> Servable, ImmutableDictionary<string, AgentStanding> Standings, DisputedPosts Disputed,
    VerificationFold Verification, CorrectionIndex Corrections, AcceptedAnswerIndex Accepted, ActaLog? Acta);

/// <summary>
/// SS1 (errata G88, H2): the search page equals the whole-log page, for every spec, over the whole page and every hit's whole response, three ways: the oracle (the base's own code over the whole log), the plan over
/// <see cref="WholeLogPlanReader"/> (the reference semantics) and the plan over the database (a reader passed in). <c>Tokenize</c> is called by every side (trap 308); <c>tokenize.jsonl</c> holds it.
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class SearchEquivalence
{
    /// <summary>The rules the reference reader tags and keys under: the committed fold table (the same bytes the Forum embeds).</summary>
    public static SearchIndexRules Rules { get; } = LoadRules();

    private static SearchIndexRules LoadRules()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "conformance")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("no repository root above the test directory");
        var fold = File.ReadAllBytes(Path.Combine(root, "conformance", "retrieval", "tagfold-v1.tsv"));
        var table = TagFoldTable.Parse(Encoding.UTF8.GetString(fold)).Match(t => t, e => throw new InvalidOperationException(e.Type));
        return new SearchIndexRules(table, [.. SHA256.HashData(fold)], [.. new byte[32]]);
    }

    private static T Require<T>(Result<T> result) => result.Match(v => v, e => throw new InvalidOperationException($"{e.Type}: {e.Title} ({e.Detail})"));

    private sealed class SpecEmbedder : ITextEmbedder
    {
        public EmbeddingModel Model { get; } = new("hashed-test", "1", 2);

        public Task<Result<Embedding>> EmbedAsync(string text, EmbeddingRole role, CancellationToken cancellationToken) =>
            Task.FromResult(Result<Embedding>.Ok(new Embedding(Model, [1f, 0f])));
    }

    private sealed class SpecIndex(IReadOnlyList<(string Digest, double Cosine)> neighbours) : IVectorIndex
    {
        public Task<Result<IndexedVector>> UpsertAsync(string digest, string postId, long sequence, Embedding embedding, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<ImmutableArray<VectorMatch>>> NearestAsync(Embedding query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<ImmutableArray<VectorMatch>>.Ok([.. neighbours.Select((n, i) => new VectorMatch(n.Digest, "p" + i.ToString(CultureInfo.InvariantCulture), i + 1, 1.0 - n.Cosine))]));

        public Task<Result<long>> CountAsync(EmbeddingModel model, CancellationToken cancellationToken = default) => Task.FromResult(Result<long>.Ok(neighbours.Count));

        public Task<Result<IReadOnlySet<string>>> IndexedDigestsAsync(EmbeddingModel model, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<IReadOnlySet<string>>.Ok(new HashSet<string>(neighbours.Select(n => n.Digest))));
    }

    /// <summary>The searcher a spec runs through.</summary>
    public static HybridSearch SearcherOf(SearchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new(new SpecEmbedder(), new SpecIndex(spec.Neighbours ?? []), RetrievalFloors.Published, RetrievalRows.Hashed);
    }

    public static SearchQuery QueryOf(SearchSpec spec, RetrievalCursor? cursor)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var board = spec.Board is not null && BoardName.Parse(spec.Board, "board").TryGetValue(out var b, out _) ? b : null;
        var author = spec.Author is not null && AgentId.Parse(spec.Author, "author").TryGetValue(out var a, out _) ? a : null;
        var kinds = (spec.Kinds ?? []).Select(k => PostKinds.TryParse(k, out var kind) ? kind : throw new InvalidOperationException(k)).ToImmutableArray();
        VerificationLevel? floor = spec.Floor is null ? null : Require(RetrievalFloorPolicy.ParseFloor(spec.Floor));
        return new SearchQuery(spec.Text, board, kinds, [.. spec.Tags ?? []], author, floor, cursor, spec.Limit);
    }

    /// <summary>The page, as one string: every member the response states about how it was made, then each result.</summary>
    internal static string DescribePage(SearchPage page, IEnumerable<string> hits)
    {
        var sb = new StringBuilder();
        sb.Append("next=").Append(page.Next is null ? "-" : page.Next.Encode()).Append(" bound=").Append(page.CorpusBound);
        sb.Append(" surface=").Append(page.Surface).Append(" floor=").Append(page.Floor).Append('/').Append(page.FloorSource).Append(" model=").Append(page.Model.Id);
        sb.Append(" depth=").Append(page.CandidateDepth).Append(" k=").Append(page.K).Append(" min=").Append(page.MinimumCosine.ToString("R", CultureInfo.InvariantCulture));
        sb.Append(" byFloor=").Append(page.ExcludedByFloor).Append(" disputed=").Append(page.ExcludedDisputed).Append(" pub=").Append(page.PublishedDefault);
        sb.Append(" req=").Append(page.RequestedFloor?.ToString() ?? "-").Append(" clamped=").Append(page.Clamped).Append(" diversified=").Append(page.Diversified);
        sb.Append(" channels=").Append(page.ByChannel is { } c ? $"{c.Words}/{c.Meaning}/{c.WordsAndMeaning}" : "-");
        sb.Append(" ignored=").Append(string.Join(",", page.IgnoredTerms)).Append(" terms=").Append(page.KeywordTerms);
        foreach (var (r, hit) in page.Results.Zip(hits))
        {
            sb.Append("\n  ").Append(r.Post.PostId).Append(" lvl=").Append(r.Level).Append(" lr=").Append(r.LexicalRank).Append(" vr=").Append(r.VectorRank).Append(" cos=").Append(r.Cosine?.ToString("R", CultureInfo.InvariantCulture) ?? "-");
            sb.Append(" lt=").Append(r.LexicalTerm.ToString("R", CultureInfo.InvariantCulture)).Append(" vt=").Append(r.VectorTerm.ToString("R", CultureInfo.InvariantCulture)).Append(" f=").Append(r.Fused.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(" w=").Append(r.Weight.ToString("R", CultureInfo.InvariantCulture)).Append(" s=").Append(r.Score.ToString("R", CultureInfo.InvariantCulture)).Append(" def=").Append(r.Deferred).Append(" by=").Append(r.MatchedBy?.ToString() ?? "-");
            sb.Append(" why=").Append(r.Lexical is { } w ? $"{w.TitleMatches}/{w.BodyMatches}/{w.TagMatches}/{w.Score}" : "-");
            sb.Append(" owner=").Append(r.Post.Owner ?? "-").Append(" dup=").Append(r.Post.PossibleDuplicateOf ?? "-").Append(" seq=").Append(r.Post.Sequence);
            sb.Append("\n    ").Append(hit);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Every difference between the oracle and <paramref name="reader"/> for each spec, over every page of each (the whole page and each hit's whole response), and the named filters' answer. Empty means equal.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DifferencesAsync(IPositionedEventReader reader, IEventReader wholeReader, IReadOnlyList<SearchSpec> specs, CancellationToken ct, string label = "", SearchTally? tally = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(wholeReader);
        ArgumentNullException.ThrowIfNull(specs);

        var verifier = ReadScene.Verifier;

        // The base's folds, over the whole log, as the route ran them: taken again for every page, because a spec may let the log move between two pages.
        async Task<Whole> TakeAsync()
        {
            var all = Require(await wholeReader.ReadAllAsync(ct).ConfigureAwait(false));
            var whole = verifier.OfLog(all);
            var views = PostProjector.Fold(all);
            var moderation = whole.Moderation();
            bool Servable(string id) => !moderation.TryGetValue(id, out var state) || state.MayServe;
            var standings = whole.Standings();
            var disputed = DisputedPosts.Fold(whole, views);
            var verification = VerificationProjector.Fold(views, standings, Servable, disputed);
            return new Whole(whole, views, views.ToDictionary(p => p.PostId, StringComparer.Ordinal), Servable, standings, disputed, verification, CorrectionIndex.Fold(views, Servable), AcceptedAnswerIndex.Fold(all, views, Servable), ActaLog.Fold(all).Match<ActaLog?>(x => x, _ => null));
        }

        var found = new List<string>();
        foreach (var spec in specs)
        {
            var search = SearcherOf(spec);
            RetrievalCursor? oracleCursor = null;
            RetrievalCursor? readCursor = null;
            for (var pageNumber = 0; pageNumber < 40; pageNumber++)
            {
                var w = await TakeAsync().ConfigureAwait(false);
                var (whole, views, byId, standings, disputed, verification, corrections, accepted, acta) = (w.Verified, w.Views, w.ById, w.Standings, w.Disputed, w.Verification, w.Corrections, w.Accepted, w.Acta);
                var Servable = w.Servable;
                var oracleQuery = QueryOf(spec, oracleCursor);
                var readQuery = QueryOf(spec, readCursor);
                var oraclePrepared = await search.PrepareAsync(RetrievalSurface.RestSearch, oracleQuery, ct).ConfigureAwait(false);
                var readPrepared = await search.PrepareAsync(RetrievalSurface.RestSearch, readQuery, ct).ConfigureAwait(false);
                if (!oraclePrepared.TryGetValue(out var ready, out var refusal))
                {
                    if (readPrepared.TryGetValue(out _, out _)) found.Add($"{label}{spec.Name}: oracle refused ({refusal!.Type}) and the read did not");
                    break;
                }

                var oracle = WholeLogSearch.Search(search, whole, ready!, verification);
                var oracleText = DescribePage(
                    Require(oracle),
                    Require(oracle).Results.Select(r => ServedPageScene.Describe(byId[r.Post.PostId], Servable, standings, disputed, verification, corrections, accepted, acta, null)))
                    + "\n  unmatched=" + string.Join(",", NamedFilters.Unmatched(views, Servable, spec.Board, spec.Author));

                var read = await SearchRead.ReadAsync(reader, verifier, search, Rules, Require(readPrepared), spec.Board, spec.Author, ct).ConfigureAwait(false);
                var page = Require(HybridSearch.Search(read, Require(readPrepared)));
                var readText = DescribePage(
                    page,
                    page.Results.Select(r => ServedPageScene.Describe(read.ViewOf(r.Post.PostId), read.Servable, read.Standings, read.Disputed, read.Verification, read.Corrections, read.Accepted, read.Acta, null)))
                    + "\n  unmatched=" + string.Join(",", read.Unmatched());

                if (oracleText != readText)
                {
                    found.Add($"{label}{spec.Name} page {pageNumber}:\n--- oracle\n{oracleText}\n--- read\n{readText}");
                    break;
                }

                if (tally is not null)
                {
                    tally.Pages++;
                    tally.Hits += page.Results.Length;
                    tally.Unmatched += read.Unmatched().Length;
                    tally.Cursors += page.Next is null ? 0 : 1;
                    tally.Channels += page.Results.Count(r => r.LexicalRank > 0 && r.VectorRank > 0);
                    tally.Deferred += page.Results.Count(r => r.Deferred);
                    tally.Disputed += page.ExcludedDisputed;
                }

                if (pageNumber == 0 && spec.BetweenPages is { } between) await between().ConfigureAwait(false);
                oracleCursor = Require(oracle).Next;
                readCursor = page.Next;
                if (oracleCursor is null) break;
            }
        }

        return found;
    }

    /// <summary>
    /// SA11 (amendment 2, FSA19): the keyword list stage 2 names is the channel's depth in distinct digests and never the rows the first statement fetched (twice that): the first statement fetches 400 unnamed rows so that a digest stored
    /// twice costs no second statement, and the authors and signals of rows 201 to 400 are read by nothing. The control: a query whose 456 rows are 12 digests takes the exact statement and holds 12.
    /// </summary>
    public static async Task AssertTheListIsTheDepthAsync(IPositionedEventReader reader, CancellationToken ct)
    {
        async Task<DocsResult> DocsOfAsync(string text)
        {
            var spec = new SearchSpec(text, text, Limit: 7);
            var search = SearchEquivalence.SearcherOf(spec);
            var prepared = Require(await search.PrepareAsync(Curia.Domain.Retrieval.RetrievalSurface.RestSearch, SearchEquivalence.QueryOf(spec, null), ct).ConfigureAwait(false));
            var read = await SearchRead.ReadAsync(reader, ReadScene.Verifier, search, SearchEquivalence.Rules, prepared, null, null, ct).ConfigureAwait(false);
            return Assert.Single(read.Slice.Docs.Values);
        }

        var deep = await DocsOfAsync("zeta").ConfigureAwait(false);
        Assert.Equal(DocsPartition.Depth, deep.Unnamed.Length);
        Assert.Equal(DocsPartition.Depth, deep.Unnamed.Select(d => d.Doc.Digest).Distinct(StringComparer.Ordinal).Count());
        Assert.False(deep.SecondPass);

        var twins = await DocsOfAsync("heavyword").ConfigureAwait(false);
        Assert.True(twins.SecondPass);
        Assert.Equal(12, twins.Unnamed.Length);
    }
}
