using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// R8.78, R8.86, RVO45's window made deterministic. An identical comment that commits after a request's authorization read and before the read its checks are decided on is in that read
/// and before its position, so the append's guard (which judges only what follows the position) cannot see it: the route must check the digest on the read it takes its
/// position from. Before that check, two events of one digest were stored when a twin landed in the window. Errata G87's sixth part (an H7 row, FRS2): the second read is the plan
/// <c>SubmitRead</c> (P2), no longer a whole-log read, so the hook fires at the first plan of kind <see cref="PlanKind.Submit"/> and the test asserts that it fired (a hook at a read the route no longer makes
/// does not fire, and a probe that cannot fire reads as a pass: trap 309).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class TwinBetweenReadsTests(PassThroughGateForumFixture forum) : IClassFixture<PassThroughGateForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task R8_86_TWB1_ATwinThatCommitsBetweenTheRoutesReadsIsRefusedAndTheDigestIsStoredOnce()
    {
        var board = Board();
        var author = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(author, board);
        var wire = author.Agent.Sign(Curia.Domain.Content.PostKind.Comment, board, "A comment " + Unrelated(), null, question.PostId, forum.Now);
        var token = await author.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);

        Sent? twin = null;
        HookAtPlanReader? hooked = null;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => hooked = new HookAtPlanReader(
                sp.GetRequiredService<IEventStore>(),
                sp.GetRequiredService<IHttpContextAccessor>(),
                PlanKind.Submit, nth: 1, after: false,
                async () => twin = await SendAsync(forum, author, wire, token, Ct)));
        }));
        using var client = host.CreateClient();

        var second = await SendViaAsync(forum, client, author, wire, token, Ct);
        if (hooked is not { Fired: true }) throw new Xunit.Sdk.XunitException("the hook never fired");
        var digest = twin!.Digest!;
        var events = await EventsWithDigestAsync(forum, digest);

        Said("201 | 409 curia/ingest/already-recorded | 1 events", $"{twin.Status} | {second.Says} | {events} events");
    }

    private Task<ScenePost> AskAsync(SceneActor actor, string board) => RevisionProbe.AskAsync(forum, actor, board, Ct);
}
