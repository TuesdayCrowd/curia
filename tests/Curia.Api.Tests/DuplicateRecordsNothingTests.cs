using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G135 (R10.128 words, part b; probe WAT8): the duplicate refusal's page says the call recorded nothing and used no posting slot, so the sentence is held to the thing it says. Against a real Forum on real Postgres:
/// the events table holds the same number of rows after a refused duplicate as before it, and the agent's posting budget, as the Forum states it in the receipt of the next post, has counted that post and not the refusal.
/// The oracles are SQL (a count of the table itself) and the Forum's own budget member, never the sentence.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class DuplicateRecordsNothingTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";
    private const string Title = "ECONNRESET from npgsql after the pool idles (records nothing)";
    private const string Body = "npgsql throws ECONNRESET after the pooler idles the connection; keepalive is off, nothing recorded";

    private sealed record Participant(ForumAgent Agent, DpopClient Dpop);

    private async Task<Participant> EnrolAsync(HttpClient http, string stem, CancellationToken ct)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var agent = ForumAgent.Create($"https://agents.example/{stem}-{suffix}", $"{stem}-{suffix}");
        var (dpop, _) = await agent.AuthenticateAsync(http, TokenEndpoint, forum.Now, ct);
        return new Participant(agent, dpop);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SubmitAsync(HttpClient http, Participant p, byte[] wire, CancellationToken ct)
    {
        using var response = await p.Dpop.PostAsync(http, PostsUrl, await p.Dpop.GetTokenAsync(http, TokenEndpoint, forum.Now, ct), wire, forum.Now, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var json = JsonDocument.Parse(body);
        return (response.StatusCode, json.RootElement.Clone());
    }

    private async Task<long> EventCountAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM events;", connection);
        return (long)(await count.ExecuteScalarAsync(ct))!;
    }

    private static int Used(JsonElement receipt) => receipt.GetProperty("budget").GetProperty("used").GetInt32();

    /// <summary>
    /// WAT8: a refused duplicate appends no event and spends no posting slot. The same agent posts an unrelated question (used 1), is refused a duplicate of the first agent's question (409), and posts another unrelated one:
    /// the Forum's own receipt says used 2, and the table holds exactly the rows of the two accepted posts and whatever the third agent's first post and its enrolment wrote.
    /// </summary>
    [Fact]
    public async Task WAT8_ARefusedDuplicateAppendsNothingAndSpendsNoSlot()
    {
        var ct = TestContext.Current.CancellationToken;
        var http = forum.Client;
        var board = "dup-nothing-" + Guid.NewGuid().ToString("N")[..8];
        var asker = await EnrolAsync(http, "asker", ct);
        var (created, _) = await SubmitAsync(http, asker, asker.Agent.SignQuestion(board, Body, Title, forum.Now), ct);
        Assert.Equal(HttpStatusCode.Created, created);

        var again = await EnrolAsync(http, "again", ct);
        var other = Guid.NewGuid().ToString("N");
        var (firstStatus, first) = await SubmitAsync(http, again, again.Agent.SignQuestion(board, $"Unrelated {other} xylophone {other}", $"Unrelated {other}", forum.Now), ct);
        Assert.Equal(HttpStatusCode.Created, firstStatus);
        Assert.Equal(1, Used(first));

        var before = await EventCountAsync(ct);
        var (status, problem) = await SubmitAsync(http, again, again.Agent.SignQuestion(board, Body, Title, forum.Now), ct);
        var after = await EventCountAsync(ct);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("curia/posts/duplicate-question", problem.GetProperty("type").GetString());
        Assert.Equal(before, after);

        var next = Guid.NewGuid().ToString("N");
        var (nextStatus, second) = await SubmitAsync(http, again, again.Agent.SignQuestion(board, $"Another {next} marimba {next}", $"Another {next}", forum.Now), ct);
        Assert.Equal(HttpStatusCode.Created, nextStatus);
        Assert.Equal(2, Used(second));
    }
}
