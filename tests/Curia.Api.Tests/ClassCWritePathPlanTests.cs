using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// RS9 (errata G87, sixth part, R8.93, R14.15): one probe per pair of reads of section 5, each built like TWB1, with a hook that fires at the plan the pair names (<see cref="PlanKinds"/>) and an assertion that it fired. They need the
/// plan types, so they do not compile on the base. The competing act is sent through the primary host, whose revision gate is not the request's own (the gate is the fast path and not the guarantee, errata G57), and the agent gate is
/// the pass-through double, so what lands is what lands when a commit the Forum gave up on lands later.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class ClassCWritePathPlanTests(PassThroughGateForumFixture forum) : IClassFixture<PassThroughGateForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host, Func<HookAtPlanReader> Hook) HostWith(PlanKind at, bool after, Func<Task> hook)
    {
        HookAtPlanReader? made = null;
        var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => made = new HookAtPlanReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), at, 1, after, hook));
        }));
        return (host, () => made ?? throw new Xunit.Sdk.XunitException("the host never built its reader"));
    }

    private static void Fired(Func<HookAtPlanReader> hook)
    {
        if (!hook().Fired) throw new Xunit.Sdk.XunitException("the hook never fired (a hook at a read the route no longer makes does not fire, and a probe that cannot fire reads as a pass)");
    }

    /// <summary>RS9a (TWB1, in <c>TwinBetweenReadsTests</c>) is the pair R0 to P2. RS9a2: the same twin, landing after P2, is the guard's: <c>409 already-recorded</c> and one event of the digest.</summary>
    [Fact]
    public async Task RS9c_ATwinThatCommitsAfterTheChecksReadIsRefusedByTheGuardsDigestLeg()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var wire = author.Agent.Sign(PostKind.Comment, board, "A comment " + Unrelated(), null, question.PostId, forum.Now);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        Sent? twin = null;
        var (host, hook) = HostWith(PlanKind.Submit, after: true, async () => twin = await SendAsync(forum, author, wire, token, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var second = await SendViaAsync(forum, client, author, wire, token, Ct);

        Fired(hook);
        Said("201 | 409 curia/ingest/already-recorded | 1 events", $"{twin!.Status} | {second.Says} | {await EventsWithDigestAsync(forum, twin.Digest!)} events");
    }

    /// <summary>RS9c, the one-vote leg: a vote for the same target by the same author that commits after P2 is refused by the guard, and one stands. (A post created after the read has no stream in it: the guard decides it from the delta.)</summary>
    [Fact]
    public async Task RS9c_ACompetingVoteThatCommitsAfterTheChecksReadIsRefusedByTheGuardsVoteLeg()
    {
        var board = Board();
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var voter = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
        var token = await voter.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        Sent? competing = null;
        var (host, hook) = HostWith(PlanKind.Submit, after: true, async () =>
            competing = await SendAsync(forum, voter, voter.Agent.SignVote(board, finding.Digest, forum.Now), token, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var ours = await SendViaAsync(forum, client, voter, voter.Agent.SignVote(board, finding.Digest, forum.Now), token, Ct);

        Fired(hook);
        Said("201 | 409 curia/verification/already-voted", $"{competing!.Status} | {ours.Says}");
    }

    /// <summary>
    /// RS9b (the revision gate's read) and RS9c (the successor leg, by a restore: a revision gate is a row of the database and shared by every host, so a second revision cannot land while the gate is held, and the leg is reached by a withheld successor restored after the read): a competing revision that lands before the read under the gate is seen by it and refused <c>already-revised</c>; the same competing revision
    /// withheld before it, and restored after it, is refused by the guard; one successor stands in each.
    /// </summary>
    [Fact]
    public async Task RS9b_ACompetingRevisionThatLandsBeforeTheGatesReadIsRefusedByIt()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        Sent? competing = null;
        var (host, hook) = HostWith(PlanKind.Twin, after: true, async () =>
            competing = await SendAsync(forum, author, author.Agent.SignRevision(board, "Competing " + Unrelated(), question.PostId, question.Digest, forum.Now), token, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var ours = await SendViaAsync(forum, client, author, author.Agent.SignRevision(board, "Ours " + Unrelated(), question.PostId, question.Digest, forum.Now), token, Ct);

        Fired(hook);
        Said("201 | 409 curia/ingest/already-revised | 1", $"{competing!.Status} | {ours.Says} | {await RevisionsOfAsync(forum, question.Digest)}");
    }

    [Fact]
    public async Task RS9c_ARestoredSuccessorInTheDeltaIsRefusedByTheGuardsSuccessorLeg()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        var held = await ReviseAsync(forum, author, board, question, "Withheld successor " + Unrelated(), token, Ct);
        await forum.WithholdAsync(held.PostId!, Ct);
        var (host, hook) = HostWith(PlanKind.Submit, after: true, () => forum.RestoreAsync(held.PostId!, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var ours = await SendViaAsync(forum, client, author, author.Agent.SignRevision(board, "Ours " + Unrelated(), question.PostId, question.Digest, forum.Now), token, Ct);

        Fired(hook);
        Said("409 curia/ingest/already-revised | 1", $"{ours.Says} | {await RevisionsOfAsync(forum, question.Digest)}");
    }

    /// <summary>
    /// RS9d. Between P2 and P3a: the nearest neighbour withheld is not offered as canonical (the question is admitted, where without the hook it is refused), and a parent withheld is judged as before the wait: an answer under it
    /// is admitted (<b>the write path does not authorise again after the wait except the admission, R7.35, as on the base</b>).
    /// </summary>
    [Fact]
    public async Task RS9d_ANeighbourWithheldBetweenTheChecksAndTheNearDuplicateReadIsNotOfferedAndAParentWithheldIsJudgedAsBefore()
    {
        var board = Board();
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "rs9d", Ct);
        const string Body = "npgsql throws ECONNRESET after the pooler idles the connection; keepalive is off";
        var canonical = await PostAsync(forum, asker, asker.Agent.SignQuestion(board, Body, "ECONNRESET from npgsql after the pool idles", forum.Now), Ct);
        var again = await AcceptedAnswerScene.EnrolAsync(forum, "rs9d-again", Ct);
        var control = await SendAsync(forum, again, again.Agent.SignQuestion(board, Body + " ", "ECONNRESET from npgsql after the pool idles", forum.Now), cancellationToken: Ct);
        var (host, hook) = HostWith(PlanKind.Submit, after: true, () => forum.WithholdAsync(canonical.PostId, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var ours = await SendViaAsync(forum, client, again, again.Agent.SignQuestion(board, Body + "  ", "ECONNRESET from npgsql after the pool idles", forum.Now), null, Ct);

        Fired(hook);
        Said("409 curia/posts/duplicate-question | 201", $"{control.Says} | {ours.Status}");
    }

    [Fact]
    public async Task RS9d_AParentWithheldAfterTheChecksReadIsAdmittedAsOnTheBase()
    {
        await forum.CoverLedgerAsync(Ct);
        var board = Board();
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "rs9d-parent", Ct);
        var helper = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await PostAsync(forum, asker, asker.Agent.SignQuestion(board, Unrelated(), "About " + Unrelated(), forum.Now), Ct);
        var (host, hook) = HostWith(PlanKind.Submit, after: true, () => forum.WithholdAsync(question.PostId, Ct));
        await using var _ = host;
        using var client = host.CreateClient();

        var ours = await SendViaAsync(forum, client, helper, helper.Agent.SignAnswer(board, "An answer " + Unrelated(), question.PostId, forum.Now), null, Ct);

        Fired(hook);
        Said("201", ours.Says);
    }

    /// <summary>
    /// RS5 (register item 315's lesson): each read of a submission fails in turn, and the route answers the store's own <c>503</c> (the log is unreadable), never a refusal of the checks, never a <c>201</c>, stores nothing, and the next
    /// request recovers. P0 (a revision's early digest read), P2 and P3a are the plans a fault is injected into.
    /// </summary>
    [Theory]
    [InlineData("Submit", "comment")]
    [InlineData("Duplicate", "comment")]
    [InlineData("Twin", "revision")]
    [InlineData("Submit", "revision")]
    [InlineData("Submit", "vote")]
    public async Task RS5_AFaultOfAnyReadOfASubmissionIsAnUnreadableLogAndStoresNothing(string plan, string kind)
    {
        var failing = Enum.Parse<PlanKind>(plan);
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var question = await AskAsync(forum, author, board, Ct);
        var finding = await PostAsync(forum, wise, wise.Agent.Sign(PostKind.Finding, board, Unrelated(), "Finding " + Unrelated(), null, forum.Now), Ct);
        byte[] Wire() => kind switch
        {
            "comment" => author.Agent.Sign(PostKind.Comment, board, "A comment " + Unrelated(), null, question.PostId, forum.Now),
            "revision" => author.Agent.SignRevision(board, "Corrected " + Unrelated(), question.PostId, question.Digest, forum.Now),
            _ => author.Agent.SignVote(board, finding.Digest, forum.Now),
        };

        var broken = true;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => new FailingPlanReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<IHttpContextAccessor>(), failing, () => broken));
        }));
        using var client = host.CreateClient();
        var token = await author.Dpop.GetTokenAsync(client, TokenEndpoint, forum.Now, Ct);
        var wire = Wire();

        var refused = await SendViaAsync(forum, client, author, wire, token, Ct);
        broken = false;
        var recovered = await SendViaAsync(forum, client, author, wire, token, Ct);

        Said("503 curia/log/unreadable | 201", $"{refused.Says} | {recovered.Status}");
    }

    private sealed class FailingPlanReader(IEventReader inner, IHttpContextAccessor requests, PlanKind failing, Func<bool> broken) : IEventReader
    {
        public Task<Result<IReadOnlyList<AppendedEvent>>> ReadByAggregateAsync(AggregateId aggregateId, CancellationToken cancellationToken = default) => inner.ReadByAggregateAsync(aggregateId, cancellationToken);

        public Task<Result<IReadOnlyList<AppendedEvent>>> ReadForwardAsync(EventSequence afterSeq, int? maxCount = null, CancellationToken cancellationToken = default) => inner.ReadForwardAsync(afterSeq, maxCount, cancellationToken);

        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default)
        {
            if (broken() && requests.HttpContext is { Request.Path.Value: "/v1/posts" } && PlanKinds.Of(plan) == failing)
            {
                var error = new Error("test/log-unreadable", "The test's reader refused the read");
                throw new LogUnreadableException(error.Type) { Refusal = error };
            }

            return inner.ReadAsync(plan, cancellationToken);
        }
    }
}
