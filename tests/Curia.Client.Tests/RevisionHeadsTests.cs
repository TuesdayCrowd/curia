using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G138 (R10.126 (rev.), R10.131, R11.159; defect D139): the head of each branch of the chain behind an inbox row, resolved by the client. <b>Oracles.</b> The ids are constants of each fixture (the
/// chain the test served, written by hand), never an output of the walk; the reads are the requests the stub recorded, the in-flight count is a handler's own. Each chain is three posts deep or more:
/// a fixture one hop deep cannot tell the first revision from the last (trap 345).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class RevisionHeadsTests : IDisposable
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Q = "01IHDQUESTION00000000000Q1";
    private const string R1 = "01IHDREVISION00000000000R1";
    private const string R2 = "01IHDREVISION00000000000R2";
    private const string R1A = "01IHDREVISION0000000000R1A";
    private const string R1B = "01IHDREVISION0000000000R1B";
    private const string R2A = "01IHDREVISION0000000000R2A";

    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImmutableArray<Successor> Served(params string[] ids) => [.. ids.Select(i => new Successor(Digest, i))];

    private static readonly ImmutableArray<Successor> DigestOnly = [new Successor(Digest, null)];

    private void Serve(string id, ImmutableArray<Successor> list, PostKind kind = PostKind.Revision)
    {
        var draft = new PostDraft
        {
            Kind = kind,
            Board = "b",
            Title = kind == PostKind.Question ? "T " + id : null,
            Parent = kind == PostKind.Question ? null : Q,
            Prev = kind == PostKind.Revision ? Digest : null,
            Body = "Body of " + id,
        };
        _log.ServePost(id, draft, _log.SignDraft(draft), list);
    }

    private static async Task<ProvenancePost> RowAsync(ForumClient client, string id)
    {
        var read = await client.GetPostAsync(id, MarkingMode.None, Ct);
        Assert.True(read.TryGetValue(out var post, out var refusal), refusal?.Summary);
        return post!;
    }

    private int PostReads => _log.Requests.Count(r => r.StartsWith("GET /v1/posts/", StringComparison.Ordinal));

    /// <summary>Reads the rows over the stub's own handler, then resolves them over <paramref name="handler"/> (the stub's too where null), so a counting or throwing handler sees the walk's requests alone.</summary>
    private async Task<ImmutableArray<RowRevision>> ResolveAsync(HttpMessageHandler? handler, params string[] questions)
    {
        using var plain = new HttpClient(_log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        var rowClient = new ForumClient(plain, StubLog.Forum);
        var rows = ImmutableArray.CreateBuilder<ProvenancePost>();
        foreach (var q in questions) rows.Add(await RowAsync(rowClient, q));
        _log.Requests.Clear();

        using var http = new HttpClient(handler ?? _log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        return await RevisionHeads.ResolveAsync(new ForumClient(http, StubLog.Forum), rows.ToImmutable(), MarkingMode.None, Ct);
    }

    private static void AssertNamed(RowRevision row, params string[] heads)
    {
        Assert.Equal(RevisionState.Named, row.State);
        Assert.Equal(heads, row.HeadIds);
    }

    /// <summary>IHD1: Q to R1 to R2, all served: the row names R2 and not R1.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD1_AChainOfThreeNamesTheLastRevisionAndNotTheFirst()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, []);

        var rows = await ResolveAsync(null, Q);

        AssertNamed(rows[0], R2);
        Assert.DoesNotContain(R1, rows[0].HeadIds);
        Assert.Equal(1, rows.Count(r => r.State == RevisionState.Named));
    }

    /// <summary>IHD2: R2 listed by digest alone: the row names nothing, counts nothing, and R1 is nowhere in it.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD2_AHeadListedByDigestAloneNamesNothingAndNotTheRevisionBeforeIt()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, DigestOnly);

        var rows = await ResolveAsync(null, Q);

        Assert.Equal(RevisionState.NotServed, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
        Assert.Equal(0, rows.Count(r => r.State == RevisionState.Named));
    }

    /// <summary>IHD3: a fork names each branch's head in the Forum's order; a broken branch is silent while its sibling is named.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD3_AForkNamesTheHeadOfEachBranchInTheForumsOrder()
    {
        Serve(Q, Served(R1A, R1B), PostKind.Question);
        Serve(R1A, []);
        Serve(R1B, Served(R2));
        Serve(R2, []);

        AssertNamed((await ResolveAsync(null, Q))[0], R1A, R2);

        Serve(R1A, DigestOnly);
        Serve(R1B, Served(R2));
        var broken = await ResolveAsync(null, Q);
        AssertNamed(broken[0], R2);
        Assert.Equal(1, broken.Count(r => r.State == RevisionState.Named));

        // The other way round: the first branch resolves and the second ends in a digest-only head (R2A is never served).
        Serve(R1A, Served(R2A));
        Serve(R2A, []);
        Serve(R1B, DigestOnly);
        AssertNamed((await ResolveAsync(null, Q))[0], R2A);
    }

    /// <summary>IHD4: the control, a question revised once: R1 lists none and is named, after one read.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD4_AQuestionRevisedOnceNamesItsRevisionAfterOneRead()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, []);

        var rows = await ResolveAsync(null, Q);

        AssertNamed(rows[0], R1);
        Assert.Equal(1, PostReads);
    }

    /// <summary>IHD5: a hop the Forum answers 404 is a revision it does not serve: nothing named, and not NOT CHECKED.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD5_AHopThatIsNotFoundNamesNothingAndIsNotNotChecked()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        _log.RefusedPosts[R2] = (HttpStatusCode.NotFound, "curia/posts/withheld");

        var rows = await ResolveAsync(null, Q);

        Assert.Equal(RevisionState.NotServed, rows[0].State);
        Assert.NotEqual(RevisionState.NotChecked, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
    }

    /// <summary>IHD6: a hop that faults (503, 429, a dropped connection) is NOT CHECKED, names nothing, counts nothing.</summary>
    [Theory(Timeout = 30000)]
    [InlineData(503)]
    [InlineData(429)]
    [InlineData(0)]
    public async Task IHD6_AHopThatFaultsIsNotCheckedAndNamesNothing(int status)
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, []);

        using var throwing = new ThrowingHandler(_log.Handler, R2);
        if (status != 0) _log.RefusedPosts[R2] = ((HttpStatusCode)status, "curia/test/fault");

        var rows = await ResolveAsync(status == 0 ? throwing : null, Q);

        Assert.Equal(RevisionState.NotChecked, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
        Assert.Equal(0, rows.Count(r => r.State == RevisionState.Named));
    }

    /// <summary>IHD6 (fork): where one branch is read and its sibling faults, the row is NOT CHECKED and names neither.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD6_AForkWithAFaultedBranchIsNotChecked()
    {
        Serve(Q, Served(R1A, R1B), PostKind.Question);
        Serve(R1A, []);
        Serve(R1B, []);
        _log.RefusedPosts[R1B] = (HttpStatusCode.ServiceUnavailable, "curia/test/fault");

        var rows = await ResolveAsync(null, Q);

        Assert.Equal(RevisionState.NotChecked, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
    }

    /// <summary>IHD7: a cycle R1 to R2 to R1 terminates, is NOT CHECKED, and reads no more than the bound.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD7_ACycleTerminatesAsNotChecked()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, Served(R1));

        var rows = await ResolveAsync(null, Q);

        Assert.Equal(RevisionState.NotChecked, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
        // Q, R1, R2, then R1 again: the revisit is refused before it is read, so two reads and not the bound's eight.
        Assert.Equal(2, PostReads);
    }

    private void ServeChain(string question, string prefix, int revisions)
    {
        string Id(int i) => i == 0 ? question : $"{prefix}{i:D2}";
        for (var i = 0; i <= revisions; i++)
            Serve(Id(i), i == revisions ? [] : Served(Id(i + 1)), i == 0 ? PostKind.Question : PostKind.Revision);
    }

    /// <summary>IHD8 (a): eight served revisions resolve; nine are NOT CHECKED, and the stub saw at most eight reads.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD8_AChainOfEightResolvesAndOfNineIsNotChecked()
    {
        ServeChain(Q, "01IHDEIGHT0000000000000", 8);
        var eight = await ResolveAsync(null, Q);
        AssertNamed(eight[0], "01IHDEIGHT000000000000008");
        Assert.Equal(8, PostReads);

        const string Q9 = "01IHDNINEQUESTION000000Q9";
        ServeChain(Q9, "01IHDNINE00000000000000", 9);
        var nine = await ResolveAsync(null, Q9);
        Assert.Equal(RevisionState.NotChecked, nine[0].State);
        Assert.Empty(nine[0].HeadIds);
        Assert.True(PostReads <= 8, $"read {PostReads}");
    }

    /// <summary>IHD8 (b): thirty rows, each a chain of eight, read at most a hundred posts for the page and report the rest as NOT CHECKED.</summary>
    [Fact(Timeout = 60000)]
    public async Task IHD8_ThirtyRowsReadAtMostAHundredPosts()
    {
        var questions = new List<string>();
        for (var r = 0; r < 30; r++)
        {
            var q = $"01IHDPAGEQUESTION0000{r:D5}";
            ServeChain(q, $"01IHDPAGE{r:D2}0000000000", 8);
            questions.Add(q);
        }

        var rows = await ResolveAsync(null, [.. questions]);

        Assert.True(PostReads <= 100, $"read {PostReads}");
        Assert.Contains(rows, r => r.State == RevisionState.NotChecked);
        Assert.All(rows.Where(r => r.State == RevisionState.NotChecked), r => Assert.Empty(r.HeadIds));
    }

    /// <summary>IHD8 (c): at most four reads are in flight at once.</summary>
    [Fact(Timeout = 60000)]
    public async Task IHD8_AtMostFourReadsAreInFlight()
    {
        var questions = new List<string>();
        for (var r = 0; r < 20; r++)
        {
            var q = $"01IHDFLYQUESTION0000{r:D5}";
            Serve(q, Served($"01IHDFLYREVISION0000{r:D5}"), PostKind.Question);
            Serve($"01IHDFLYREVISION0000{r:D5}", []);
            questions.Add(q);
        }

        using var counting = new CountingHandler(_log.Handler);
        var rows = await ResolveAsync(counting, [.. questions]);

        Assert.All(rows, r => Assert.Equal(RevisionState.Named, r.State));
        Assert.Equal(20, counting.Total);
        Assert.InRange(counting.MaxInFlight, 1, 4);
    }

    /// <summary>IHD9: a revision whose own superseded_by the Forum did not state is NOT CHECKED, not the head.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD9_ARevisionWhoseListIsNotStatedIsNotCheckedAndNotTheHead()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, default);

        var rows = await ResolveAsync(null, Q);

        Assert.Equal(RevisionState.NotChecked, rows[0].State);
        Assert.Empty(rows[0].HeadIds);
    }

    /// <summary>IHD10: an unrevised row causes no read, a page of them makes no GET of /v1/posts, and the inbox request is the base's.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD10_UnrevisedRowsCauseNoReadAndTheInboxRequestIsUnchanged()
    {
        Serve(Q, [], PostKind.Question);
        Serve(R1, default, PostKind.Question);
        Serve(R2, DigestOnly, PostKind.Question);

        var rows = await ResolveAsync(null, Q, R1, R2);

        Assert.Equal(RevisionState.None, rows[0].State);
        Assert.Equal(RevisionState.None, rows[1].State);
        Assert.Equal(RevisionState.NotServed, rows[2].State);
        Assert.Equal(0, PostReads);
        Assert.Empty(_log.Requests);
    }

    /// <summary>IHD10: the request the session sends for the inbox is the base's: exactly the same path and query as before, and the walk adds no request to it.</summary>
    [Fact(Timeout = 30000)]
    public async Task IHD10_TheInboxRequestIsByteForByteTheBases()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, []);
        _log.InboxJson = "{\"results\":[" + _log.ServedPosts[Q] + "],\"next_cursor\":null,\"open_before_exclusions\":1,\"excluded_as_own\":0,\"excluded_as_already_answered\":0}";

        using var http = new HttpClient(_log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        var client = new ForumClient(http, StubLog.Forum);
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        using (agent)
        {
            var session = new ForumSession(client, agent!, _log.Store, TimeProvider.System);
            _log.Requests.Clear();
            _log.Queries.Clear();
            var read = await session.InboxAsync(new InboxRequest { Board = "b", Tags = ["x"], Limit = 5 }, MarkingMode.Datamark, Ct);
            Assert.True(read.TryGetValue(out var inbox, out var refusal), refusal?.Summary);

            var inboxRequests = _log.Requests.Select((r, i) => (r, i)).Where(x => x.r == "GET /v1/inbox").ToArray();
            Assert.Single(inboxRequests);
            Assert.Equal("board=b&tags=x&limit=5&marking=datamark", _log.Queries[inboxRequests[0].i].TrimStart('?'));

            // The walk is a separate call after the read: the read itself made no GET of a post.
            Assert.Equal(0, PostReads);
            var heads = await session.RevisionHeadsAsync(inbox!, MarkingMode.Datamark, Ct);
            AssertNamed(heads[0], R1);
            Assert.Equal(1, PostReads);
            Assert.Single(_log.Requests, r => r == "GET /v1/inbox");
        }
    }

    private sealed class CountingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _inFlight;
        private int _max;
        private int _total;
        private readonly SemaphoreSlim _stub = new(1);

        internal int MaxInFlight => Volatile.Read(ref _max);

        internal int Total => Volatile.Read(ref _total);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref _inFlight);
            Interlocked.Increment(ref _total);
            int seen;
            while ((seen = Volatile.Read(ref _max)) < now && Interlocked.CompareExchange(ref _max, now, seen) != seen) { }

            try
            {
                await Task.Delay(15, cancellationToken);

                // The stub's own request log is a plain list: the in-flight count above is taken before the stub is entered, and the stub is entered one at a time.
                await _stub.WaitAsync(cancellationToken);
                try
                {
                    return await base.SendAsync(request, cancellationToken);
                }
                finally
                {
                    _stub.Release();
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _stub.Dispose();
            base.Dispose(false);
        }
    }

    private sealed class ThrowingHandler(HttpMessageHandler inner, string postId) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.AbsolutePath.EndsWith("/" + postId, StringComparison.Ordinal)
                ? throw new HttpRequestException("connection dropped")
                : base.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing) => base.Dispose(false);
    }

    private const string R2P = "01IHDREVISION0000000000R2P";
    private const string R3 = "01IHDREVISION00000000000R3";
    private const string R1C = "01IHDREVISION0000000000R1C";
    private const string R2B = "01IHDREVISION0000000000R2B";

    private static void AssertPlain(RowRevision row, RevisionState state)
    {
        Assert.Equal(state, row.State);
        Assert.Empty(row.HeadIds);
        Assert.False(row.FirstHopSuperseded);
        Assert.Equal(0, row.UnservedBranches);
    }

    private static void AssertNamedWith(RowRevision row, bool firstHopSuperseded, int unservedBranches, params string[] heads)
    {
        AssertNamed(row, heads);
        Assert.Equal(firstHopSuperseded, row.FirstHopSuperseded);
        Assert.Equal(unservedBranches, row.UnservedBranches);
    }

    /// <summary>N1 (errata G142, R11.163): a chain three revisions deep whose third is listed by digest alone ends unserved: NotServed, never Named(R2), and the flag is not carried by a state that does not print it.</summary>
    [Fact(Timeout = 30000)]
    public async Task N1_AThreeDeepChainWhoseThirdRevisionIsDigestOnlyIsNotServedAndNeverNamesTheSecond()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, Served(R3));
        Serve(R3, DigestOnly);

        var rows = await ResolveAsync(null, Q);

        AssertPlain(rows[0], RevisionState.NotServed);
        Assert.Equal(3, PostReads);
    }

    /// <summary>N2: the same chain with its last revision answered 404 is NotServed and not NotChecked.</summary>
    [Fact(Timeout = 30000)]
    public async Task N2_ARevisionAnswered404IsNotServedAndNotNotChecked()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, Served(R3));
        _log.RefusedPosts[R3] = (HttpStatusCode.NotFound, "curia/posts/withheld");

        var rows = await ResolveAsync(null, Q);

        AssertPlain(rows[0], RevisionState.NotServed);
        Assert.Equal(3, PostReads);
    }

    /// <summary>N3: a question that lists a digest alone is NotServed with no read at all and no request at all.</summary>
    [Fact(Timeout = 30000)]
    public async Task N3_AQuestionWhoseFirstRevisionIsDigestOnlyIsNotServedAfterNoRead()
    {
        Serve(Q, DigestOnly, PostKind.Question);

        var rows = await ResolveAsync(null, Q);

        AssertPlain(rows[0], RevisionState.NotServed);
        Assert.Equal(0, PostReads);
        Assert.Empty(_log.Requests);
    }

    /// <summary>N4: the control, a question revised once, is named with neither the flag nor a count.</summary>
    [Fact(Timeout = 30000)]
    public async Task N4_AQuestionRevisedOnceIsNamedWithNoFlagAndNoCount()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, []);

        AssertNamedWith((await ResolveAsync(null, Q))[0], false, 0, R1);
    }

    /// <summary>N5: a fork of one head and a branch whose first hop is served and ends unserved names the head, counts the branch and sets the flag, in either order of the branches.</summary>
    [Fact(Timeout = 30000)]
    public async Task N5_AForkOfAHeadAndABranchThatEndsUnservedNamesTheHeadAndCountsTheBranch()
    {
        Serve(Q, Served(R1A, R1B), PostKind.Question);
        Serve(R1A, []);
        Serve(R1B, Served(R2B));
        Serve(R2B, DigestOnly);
        AssertNamedWith((await ResolveAsync(null, Q))[0], true, 1, R1A);

        Serve(Q, Served(R1B, R1A), PostKind.Question);
        AssertNamedWith((await ResolveAsync(null, Q))[0], true, 1, R1A);
    }

    /// <summary>N5b: a fork whose second first hop is itself unserved (answered 404, or listed by digest alone) names the head, counts the branch and does NOT set the flag; the digest-only entry costs no read.</summary>
    [Fact(Timeout = 30000)]
    public async Task N5b_AnUnservedFirstHopIsCountedAndDoesNotSetTheFlag()
    {
        Serve(R1A, []);
        Serve(Q, Served(R1A, R1B), PostKind.Question);
        _log.RefusedPosts[R1B] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        var notFound = await ResolveAsync(null, Q);
        AssertNamedWith(notFound[0], false, 1, R1A);

        _log.RefusedPosts.Clear();
        Serve(Q, [new Successor(Digest, R1A), new Successor(Digest, null)], PostKind.Question);
        var digestOnly = await ResolveAsync(null, Q);
        AssertNamedWith(digestOnly[0], false, 1, R1A);
        Assert.Equal(1, PostReads);
    }

    /// <summary>N5c: Q to R1 to {R2 unserved, R2' head} names R2', counts one and sets the flag (the first hop was served and listed successors).</summary>
    [Fact(Timeout = 30000)]
    public async Task N5c_AServedFirstHopWhoseListHasAnUnservedAndAServedSuccessorNamesTheServedOne()
    {
        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, [new Successor(Digest, R2), new Successor(Digest, R2P)]);
        Serve(R2P, []);
        _log.RefusedPosts[R2] = (HttpStatusCode.NotFound, "curia/posts/withheld");

        AssertNamedWith((await ResolveAsync(null, Q))[0], true, 1, R2P);
    }

    /// <summary>N5d: Q to {R1a to R2a head, R1b unserved}, the unserved branch digest-only and then answered 404.</summary>
    [Fact(Timeout = 30000)]
    public async Task N5d_AServedTwoHopBranchBesideAnUnservedOneNamesTheHeadAndCountsOne()
    {
        Serve(R1A, Served(R2A));
        Serve(R2A, []);
        Serve(Q, [new Successor(Digest, R1A), new Successor(Digest, null)], PostKind.Question);
        AssertNamedWith((await ResolveAsync(null, Q))[0], true, 1, R2A);

        Serve(Q, Served(R1A, R1B), PostKind.Question);
        _log.RefusedPosts[R1B] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        AssertNamedWith((await ResolveAsync(null, Q))[0], true, 1, R2A);
    }

    /// <summary>N6: a fork in which every branch ends unserved is NotServed, with no head, no flag and no count.</summary>
    [Fact(Timeout = 30000)]
    public async Task N6_AForkInWhichEveryBranchEndsUnservedIsNotServed()
    {
        Serve(Q, Served(R1A, R1B), PostKind.Question);
        Serve(R1A, Served(R2A));
        Serve(R2A, DigestOnly);
        _log.RefusedPosts[R1B] = (HttpStatusCode.NotFound, "curia/posts/withheld");

        AssertPlain((await ResolveAsync(null, Q))[0], RevisionState.NotServed);
    }

    /// <summary>N7: a fork of a head, an unserved branch and a branch that faults is NotChecked: the fault wins, and it carries neither the flag nor a count.</summary>
    [Fact(Timeout = 30000)]
    public async Task N7_AFaultedBranchBesideAHeadAndAnUnservedBranchIsNotChecked()
    {
        Serve(Q, Served(R1A, R1B, R1C), PostKind.Question);
        Serve(R1A, []);
        _log.RefusedPosts[R1B] = (HttpStatusCode.NotFound, "curia/posts/withheld");
        _log.RefusedPosts[R1C] = (HttpStatusCode.ServiceUnavailable, "curia/test/fault");

        AssertPlain((await ResolveAsync(null, Q))[0], RevisionState.NotChecked);
    }

    /// <summary>N8: a page of the N1 chain, the one-hop control, an unrevised row and a digest-first row resolves each in its own state, reads exactly what the rows read alone, and sends no request but those reads.</summary>
    [Fact(Timeout = 30000)]
    public async Task N8_APageResolvesEachRowInItsOwnStateAndReadsOnlyWhatTheRowsRead()
    {
        const string deep = "01IHDQUESTION0000000000DEEP";
        const string once = "01IHDQUESTION0000000000ONCE";
        const string none = "01IHDQUESTION0000000000NONE";
        const string first = "01IHDQUESTION0000000000FRST";
        Serve(deep, Served(R1), PostKind.Question);
        Serve(R1, Served(R2));
        Serve(R2, Served(R3));
        Serve(R3, DigestOnly);
        Serve(once, Served(R1B), PostKind.Question);
        Serve(R1B, []);
        Serve(none, [], PostKind.Question);
        Serve(first, DigestOnly, PostKind.Question);

        var rows = await ResolveAsync(null, deep, once, none, first);

        Assert.Equal([RevisionState.NotServed, RevisionState.Named, RevisionState.None, RevisionState.NotServed], rows.Select(r => r.State));
        Assert.Equal(4, PostReads);
        Assert.All(_log.Requests, r => Assert.StartsWith("GET /v1/posts/", r, StringComparison.Ordinal));
    }

    /// <summary>
    /// NSD (errata G142, the cold read's ruling): the not-served row is one string at every depth and fork shape. Chains of depth 1 (the question's own first revision unserved: no read), 2 and 3 with the last revision
    /// listed by digest alone, and a fork with unserved branches at depths 1 and 2, each resolved by the real walk, print a byte-identical row on every form, and the walk reads what it read before (0, 1, 2 and 3 posts).
    /// </summary>
    [Fact(Timeout = 30000)]
    public async Task NSD_TheNotServedRowIsOneStringAtEveryDepthAndForkShape()
    {
        var rows = new List<string>();
        var reads = new List<int>();

        async Task AddAsync()
        {
            var resolved = (await ResolveAsync(null, Q))[0];
            Assert.Equal(RevisionState.NotServed, resolved.State);
            reads.Add(PostReads);
            foreach (var listsFirstHop in new[] { false, true })
                rows.Add(InboxWording.RowLine(resolved, Q, id => "curia read '" + id + "'", listsFirstHop)!.Value.Text);
        }

        Serve(Q, DigestOnly, PostKind.Question);
        await AddAsync();

        Serve(Q, Served(R1), PostKind.Question);
        Serve(R1, DigestOnly);
        await AddAsync();

        Serve(R1, Served(R2));
        Serve(R2, DigestOnly);
        await AddAsync();

        Serve(Q, Served(R1A, R1B), PostKind.Question);
        Serve(R1A, DigestOnly);
        Serve(R1B, Served(R3));
        Serve(R3, DigestOnly);
        await AddAsync();

        Assert.Equal([0, 1, 2, 3], reads);
        Assert.Single(rows.Distinct(StringComparer.Ordinal));
        Assert.Equal(PublishedNotServedWords.NotServedRow, rows[0]);
    }
}
