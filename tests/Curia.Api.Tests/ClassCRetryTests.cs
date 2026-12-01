using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>RS17 (errata G87, sixth part), in a fixture of its own: the second host it builds takes the contention decorator's place, which the sibling class's facts must not see.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class ClassCRetryTests(ContendedForumFixture forum) : IClassFixture<ContendedForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    /// <summary>
    /// RS17. A condition conflict on the author's stream decides the whole attempt again, <b>the read the checks and the guard are decided on included</b>: a post whose append loses one race reads two plans of that kind and two of the
    /// near-duplicate check's, the second of each on a new snapshot, and lands once.
    /// </summary>
    [Fact]
    public async Task RS17_ALostRaceDecidesAgainOnAReadOfItsOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        await forum.CoverLedgerAsync(ct);
        PlanCountingReader? counting = null;
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddSingleton<IEventReader>(sp => counting = new PlanCountingReader(sp.GetRequiredService<IEventStore>(), sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()));
        }));
        using var client = host.CreateClient();
        var agent = ForumAgent.Create($"https://agents.example/retry-plan-{Guid.NewGuid().ToString("N")[..8]}", "retry-plan-" + Guid.NewGuid().ToString("N")[..8]);
        var (dpop, token) = await agent.AuthenticateAsync(client, TokenEndpoint, forum.Now, ct);
        var board = "board-" + Guid.NewGuid().ToString("N")[..8];
        var wire = agent.SignQuestion(board, "How many reads does a lost race make?", "Lost race reads " + board, forum.Now);
        _ = counting ?? throw new Xunit.Sdk.XunitException("the host never built its reader");
        counting.Reset();
        var stream = AggregateId.Create(agent.AgentId).Match(v => v, e => throw new InvalidOperationException(e.Type));
        forum.Contention.Arm(stream, 1, token2 => forum.AttestOwnerAsync(agent.AgentId, token2, verified: false));

        using var posted = await dpop.PostAsync(client, PostsUrl, token, wire, forum.Now, ct);
        forum.Contention.Disarm();

        long accepted;
        await using (var admin = new NpgsqlConnection(forum.ConnectionString))
        {
            await admin.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT count(*) FROM events WHERE event_type = 'post.accepted' AND payload->>'board' = @board;", admin);
            command.Parameters.AddWithValue("board", board);
            accepted = (long)(await command.ExecuteScalarAsync(ct))!;
        }

        Assert.Equal(
            "201; 2 plan(s) of the checks' read, 2 of the near-duplicate check's; accepted 1",
            $"{(int)posted.StatusCode}; {counting.Count(PlanKind.Submit)} plan(s) of the checks' read, {counting.Count(PlanKind.Duplicate)} of the near-duplicate check's; accepted {accepted}");
    }
}
