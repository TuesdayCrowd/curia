using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.Domain.Retrieval;
using Curia.Domain.Search;
using Curia.Domain.Verification;

namespace Curia.Application.Tests.Reads;

/// <summary>
/// The oracle of S2 (errata G88, H2(e)): <c>HybridSearch.Search</c> as the base (the tip of <c>class-c-write-path</c>) had it, byte for byte, over a whole log, moved into the test project when the route stopped reading a
/// whole log. It folds the corpus from <see cref="VerifiedLog"/> with <see cref="SearchProjector.FoldHonoured"/> and ranks it with <see cref="LexicalSearch.Rank(IReadOnlyList{SearchablePost}, LexicalQuery, QueryTerms)"/>, so what it
/// holds the production read to is the read sets and the SQL and never the folds, which both sides call. The production type keeps no member that takes a whole log (a fence reads the signature).
/// </summary>
[SuppressMessage("Design", "CA1515:Consider making public types internal", Justification = "Shared by the Application and Infrastructure test assemblies.")]
public static class WholeLogSearch
{
    /// <summary>The base's search over the whole log <paramref name="verified"/> holds.</summary>
    public static Result<SearchPage> Search(HybridSearch search, VerifiedLog verified, PreparedSearch prepared, VerificationFold verification)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(verified);
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(verification);

        var query = prepared.Query;
        var surface = prepared.Surface;
        var floor = prepared.Floor;
        var limit = prepared.Limit;
        var binding = prepared.Binding;
        var clamped = prepared.Clamped;
        var log = verified.Log;

        // R9.7: the corpus a page is cut from is the corpus as of the cursor's bound, and a first
        // page fixes that bound at the newest event it can see. Posts appended afterwards join on
        // the next fresh query, never mid-page.
        var bound = query.Cursor?.CorpusBound ?? (log.Count == 0 ? 0 : log[^1].Seq.Value);
        var offset = query.Cursor?.Offset ?? 0;

        // R9.47: a digest is one result. A log that holds two posts of one digest (the same bytes stored twice, before R8.78 refused it)
        // is read, not repaired: the digest resolves to the first post in log order, and the second copy is served by its id alone.
        var seenDigests = new HashSet<string>(StringComparer.Ordinal);
        var corpus = SearchProjector.FoldHonoured(verified).Where(p => p.Sequence <= bound && seenDigests.Add(p.Digest)).ToImmutableArray();
        var lexicalQuery = new LexicalQuery(query.Text, query.Board?.Value, query.Kinds, query.Tags, query.Author?.Value, Cursor: null, Limit: LexicalSearch.MaximumLimit);
        // R9.72: the channel ranks the query's terms, and says which tokens it ignored. The switch is the terms' HadToken and not their count: a query of only listed words lists no post.
        var searchTerms = LexicalSearch.SearchTerms(query.Text);
        var lexical = LexicalSearch.Rank(corpus, lexicalQuery, searchTerms);

        var vectorHits = VectorHits(search, corpus, lexicalQuery, prepared.Neighbours);

        var fused = HybridRanking.Rank(lexical, vectorHits, p => verification.LevelOf(p.Digest));

        // R6.57 is judged over the whole log the caller holds, not the cursor's corpus bound: R9.7
        // fixes which posts a page is cut from, it does not make a declaration appended after page 1
        // invisible to page 2. The offset indexes a list fixed by the cursor's CorpusBound, the query
        // and the floor, so Admit and Diversify run over the unfiltered fused list, disputed posts
        // included, and a post the current log disputes is dropped from the PAGE after the offset is
        // applied (a current-log fact is applied to a page's content, never to the list an offset
        // indexes, or a declaration between pages would silently skip a kept post). A page may
        // therefore come back short, and a continuation empty with a cursor still present, on a fresh
        // query as well as on a continuation; that is visible because `excluded_disputed` is stated.
        // It counts the disputed posts in the diversified list (those that survive the floor and
        // take a diversification slot), so it is equal on every page of one query and can be 0 while
        // a disputed post below the floor exists. `read` by id still serves a disputed post.
        var disputed = DisputedPosts.Fold(verified, PostProjector.Fold(log));

        // R9.67: the mark is read from the ranks fusion holds, and only for a query with a term: a filter alone, or a text with no term, ran no channel to name.
        var hasTerm = !string.IsNullOrWhiteSpace(query.Text) && LexicalSearch.Tokenize(query.Text).Length > 0;
        if (hasTerm)
            fused = [.. fused.Select(r => r with { MatchedBy = r.LexicalRank > 0 && r.VectorRank > 0 ? ChannelMark.WordsAndMeaning : r.LexicalRank > 0 ? ChannelMark.Words : ChannelMark.Meaning })];

        var admitted = HybridRanking.Admit(fused, floor);
        var excludedByFloor = fused.Length - admitted.Length;   // R9.30: the floor's removals alone, before dispute
        var diversified = HybridRanking.Diversify(admitted, limit);

        var window = diversified.Skip(offset).Take(limit);
        var page = window.Where(r => !disputed.IsDisputed(r.Post)).ToImmutableArray();
        var next = offset + limit < diversified.Length ? new RetrievalCursor(bound, offset + limit, binding) : null;
        var excludedDisputed = diversified.Count(r => disputed.IsDisputed(r.Post));

        // R9.68: how many posts the page's windows moved later, over the whole list and before the dispute drop, so it is equal on every page of one query.
        var diversifiedCount = diversified.Count(r => r.Deferred);
        var byChannel = hasTerm
            ? new ChannelCounts(
                page.Count(r => r.MatchedBy == ChannelMark.Words),
                page.Count(r => r.MatchedBy == ChannelMark.Meaning),
                page.Count(r => r.MatchedBy == ChannelMark.WordsAndMeaning))
            : null;

        return Result<SearchPage>.Ok(new SearchPage(
            page,
            next,
            surface,
            floor,
            prepared.FloorSource,
            search.Model,
            bound,
            HybridRanking.CandidateDepth,
            RankFusion.DefaultK,
            search.MinimumCosine,
            excludedByFloor,
            excludedDisputed,
            RetrievalFloorPolicy.PublishedFloor(surface),
            query.RequestedFloor,
            clamped,
            byChannel,
            diversifiedCount,
            searchTerms.Ignored,
            searchTerms.Terms.Distinct(StringComparer.Ordinal).Count()));
    }

    /// <summary>The neighbours kept where they are in the filtered corpus, at or above the cosine line.</summary>
    private static ImmutableArray<VectorHit> VectorHits(HybridSearch search, ImmutableArray<SearchablePost> corpus, LexicalQuery filters, ImmutableArray<VectorMatch> matches)
    {
        // R9.47: two stored posts of one digest resolve to the first in log order; a repeat never throws.
        var byDigest = new Dictionary<string, SearchablePost>(StringComparer.Ordinal);
        foreach (var post in corpus.Where(p => LexicalSearch.Matches(p, filters)))
            byDigest.TryAdd(post.Digest, post);

        var hits = ImmutableArray.CreateBuilder<VectorHit>();
        foreach (var match in matches)
        {
            var cosine = 1.0 - match.Distance;
            if (cosine < search.MinimumCosine) break;   // nearest first: nothing after this is closer
            if (byDigest.TryGetValue(match.Digest, out var post))
                hits.Add(new VectorHit(post, cosine));
        }

        return hits.ToImmutable();
    }
}
