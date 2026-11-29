using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// What a search request asks of the reader (errata G88, R9.81, R11.113 (rev. 3)): the plans it reads, their stage counts, the whole reads it makes, and a hook that fires between two stages of the plan that carries it.
/// A hook probe asserts <see cref="Fired"/>: a hook at a read the route no longer makes does not fire, and a probe that cannot fire reads as a pass (trap 309).
/// </summary>
internal sealed class SearchPlanReader(IEventReader inner, IHttpContextAccessor requests, int beforeStage = -1, Func<Task>? hook = null) : IEventReader
{
    private int _fired;

    internal List<int> StageCounts { get; } = [];

    internal int WholeReads { get; private set; }

    internal bool Fired => Volatile.Read(ref _fired) == 1;

    internal void Reset()
    {
        StageCounts.Clear();
        WholeReads = 0;
    }

    private bool Mine => requests.HttpContext is { Request.Path.Value: "/v1/search" };

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) =>
        inner.ReadByAggregateAsync(aggregateId, cancellationToken);

    public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default)
    {
        if (Mine && afterSeq.Value == 0) WholeReads++;
        return inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);
    }

    public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!Mine) return inner.ReadAsync(plan, cancellationToken);

        var views = plan.ViewStages;
        StageCounts.Add(views.IsEmpty ? plan.Stages.Count : views.Length);
        if (hook is null || views.IsEmpty) return inner.ReadAsync(plan, cancellationToken);

        // The hook runs inside the plan's own transaction, between the stage before and the stage it is named for: a competing writer commits there, and a read that is one snapshot does not see it.
        var wrapped = views.Select((stage, i) => (Func<StageView, IReadOnlyList<ReadClause>>)(view =>
        {
            if (i == beforeStage && Interlocked.Exchange(ref _fired, 1) == 0) hook().GetAwaiter().GetResult();
            return stage(view);
        })).ToArray();
        return inner.ReadAsync(ReadPlan.StagedWithView(wrapped).WithActa(plan.ActaRendered!), cancellationToken);
    }
}

/// <summary>
/// SS4 / SA5 and SS9 / SA7 (errata G88): a search makes no whole read, takes one plan of five stages whatever it asks (and no other plan has more than three), and what commits between two of its stages is in none of them.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class SearchPlanTests(ParkingEmbedderForumFixture forum) : IClassFixture<ParkingEmbedderForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ParkScene Scene => new(forum);

    private (Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host, Func<SearchPlanReader> Reader) HostWith(int beforeStage = -1, Func<Task>? hook = null)
    {
        SearchPlanReader? made = null;
        var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => made = new SearchPlanReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), beforeStage, hook));
        }));
        return (host, () => made ?? throw new Xunit.Sdk.XunitException("the host never built its reader"));
    }

    private static async Task<(HttpStatusCode Status, JsonDocument Body)> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)));
    }

    /// <summary>SS4 / SA5: a query with terms, a listing, a vector-only query, one naming both filters and one at the term cap each take one plan of five stages and no whole read; a refusal reads nothing.</summary>
    [Fact]
    public async Task SS4_ASearchMakesNoWholeReadAndTakesOnePlanOfFiveStages()
    {
        var scene = Scene;
        var board = "board-" + ParkScene.Suffix();
        var term = "zplan" + ParkScene.Suffix();
        var p = await scene.AskAsync(board, $"First {term}", $"mentions {term}", Ct);
        var (host, reader) = HostWith();
        await using var _ = host;
        using var client = host.CreateClient();

        var many = string.Join('+', Enumerable.Range(0, 32).Select(i => "t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        (string Name, string Url, int Plans)[] requests =
        [
            ("terms", $"/v1/search?q={term}", 1),
            ("listing", $"/v1/search?board={board}", 1),
            ("empty query", "/v1/search", 1),
            ("vector only", "/v1/search?q=nothing+matches+zzqxvv", 1),
            ("both filters", $"/v1/search?q={term}&board={board}&author={Uri.EscapeDataString(p.Agent.AgentId)}", 1),
            ("at the cap", $"/v1/search?q={many}", 1),
            ("refusal: unknown parameter", "/v1/search?frobnicate=1", 0),
            ("refusal: too many terms", $"/v1/search?q={many}+t33", 0),
        ];

        var control = 0;
        foreach (var (name, url, plans) in requests)
        {
            reader().Reset();
            var (status, body) = await GetAsync(client, url);
            using (body)
            {
                Assert.Equal(plans, reader().StageCounts.Count);
                Assert.Equal(0, reader().WholeReads);
                Assert.All(reader().StageCounts, count => Assert.Equal(ReadPlan.SearchPlanStages, count));
                if (plans == 1) Assert.Equal(HttpStatusCode.OK, status);
                else Assert.Equal(HttpStatusCode.BadRequest, status);
                control += reader().StageCounts.Count;
            }
        }

        Assert.Equal(6, control);   // the control: the counter saw six plans over the requests above, so a zero is not a counter that cannot count
    }

    /// <summary>SS9 / SA7: a post, a withhold of a hit and a compromise declaration of a hit's author that commit between stages 3 and 4, between stages 1 and 2 and after the snapshot is taken and before stage 1 reads (the stage that reads the index: a docs statement on a connection of its own would see them), are in no stage: the page equals the page of the snapshot, and the next request has them all.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    [InlineData(0)]
    public async Task SS9_WhatCommitsBetweenTwoStagesOfThePlanIsInNoneOfThem(int beforeStage)
    {
        var scene = Scene;
        var board = "board-" + ParkScene.Suffix();
        var term = "zsnap" + ParkScene.Suffix();
        var p = await scene.AskAsync(board, $"Signed by the first author {term}", $"this post mentions {term} once", Ct);
        var q = await scene.AskAsync(board, $"Signed by the second author {term}", $"another post mentions {term} twice, {term}", Ct);
        var url = $"/v1/search?q={term}&board={board}";

        // The control, before any act: both posts are on the page, none disputed.
        Assert.Equal("P present; Q present; excluded_disputed 0", ParkScene.Observe(await scene.GetAsync(url, Ct), true, ("P", p.PostId), ("Q", q.PostId)));

        ParkScene.Seeded? added = null;
        var (host, reader) = HostWith(beforeStage, async () =>
        {
            added = await scene.AskAsync(board, $"Appended during the read {term}", $"appended while the search reads {term}", Ct);
            await forum.WithholdAsync(p.PostId, Ct);
            await scene.DeclareAsync(q.Agent.AgentId, q.Agent.Kid, q.LogIndex, Ct);
        });
        await using var _ = host;
        using var client = host.CreateClient();

        var during = await GetAsync(client, url);
        Assert.True(reader().Fired, "the hook never fired (a hook at a stage the plan no longer has does not fire, and a probe that cannot fire reads as a pass)");
        Assert.NotNull(added);

        // The page of the snapshot: the withhold, the declaration and the new post are all committed, and none is in this page.
        Assert.Equal("P present; Q present; excluded_disputed 0", ParkScene.Observe(during, true, ("P", p.PostId), ("Q", q.PostId)));
        Assert.DoesNotContain(added!.PostId, ParkScene.Ids(during.Body));

        // The next request has all three.
        var after = await scene.GetAsync(url, Ct);
        Assert.Equal("P absent; Q absent; excluded_disputed 1", ParkScene.Observe(after, true, ("P", p.PostId), ("Q", q.PostId)));
        Assert.Contains(added.PostId, ParkScene.Ids(after.Body));
    }
}
