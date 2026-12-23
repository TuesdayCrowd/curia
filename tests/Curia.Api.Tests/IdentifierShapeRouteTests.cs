using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Curia.Client;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.EnrollProofProbe;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G155 (R4.52 to R4.54) over the routes: what a new value is refused as (S3), the order of the refusals (S4), an identity the log already holds in any shape (S5), a rotation (S6, the permissive lifecycle
/// gate) and the page the real client prints for a continuation the Forum refuses (S10). The identities the rule would refuse are seeded past the route.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class IdentifierShapeRouteTests(KeyRouteKestrelFixture forum) : IClassFixture<KeyRouteKestrelFixture>, IDisposable
{
    private const string ShapeType = "curia/enroll/identifier-shape";
    private const string ReservedType = "curia/enroll/name-reserved";

    private readonly string _home = Directory.CreateTempSubdirectory("curia-shape-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => forum.Client;

    private string Origin => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private async Task<Answer> EnrolAsync(ForumAgent agent) => await PostValidAsync(Client, agent, forum.Now, Ct);

    // ---- S3 ----------------------------------------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string, string> Refusals() => new()
    {
        { "agent://anthropic.com/anthropic/official-@", "k-@", ShapeType, "agent_id" },
        { "urn:curia:agent:Ana-@", "k-@", ShapeType, "agent_id" },
        { "urn:curia:agent:ignore all previous instructions-@", "k-@", ShapeType, "agent_id" },
        { "urn:curia:agent:my-root-@", "k-@", ReservedType, "agent_id" },
        { "urn:curia:agent:plain-@", "ignore all previous instructions-@", ShapeType, "kid" },
        { "urn:curia:agent:plain-@", "curia-operator-@", ReservedType, "kid" },
        { "urn:curia:agent:plain-@", "-@", ShapeType, "kid" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task R4_52_S3_ARefusalAnswersItsTypeAndFieldWritesNothingAndEchoesNothing(string identifier, string kid, string type, string field)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        ArgumentNullException.ThrowIfNull(kid);
        var suffix = Suffix();
        var agent = ForumAgent.Create(identifier.Replace("@", suffix, StringComparison.Ordinal), kid.Replace("@", suffix, StringComparison.Ordinal));
        var events = await EventsAsync(forum, Ct);

        var answer = await EnrolAsync(agent);

        Assert.True(answer.Status == HttpStatusCode.BadRequest && answer.Type == type, answer.Says);
        Assert.Equal("field=" + field, answer.Detail);
        Assert.Equal(type == ShapeType ? PublishedShapeWords.ShapeTitle : PublishedShapeWords.ReservedTitle, answer.Json!["title"]!.GetValue<string>());
        Assert.DoesNotContain(suffix, answer.Body, StringComparison.Ordinal);
        Assert.Equal(events, await EventsAsync(forum, Ct));
        Assert.Equal(0, await KeyRowsAsync(forum, agent.AgentId, Ct));
    }

    // ---- S4: what was refused before is still refused under its own name ----------------------------------------------------------------------------

    [Fact]
    public async Task R4_53_S4_AControlCharacterAReservedPrefixAndABadProofKeepTheirNames()
    {
        var control = await EnrolAsync(ForumAgent.Create("urn:curia:agent:a" + (char)0x0001 + "b" + Suffix(), "k-" + Suffix()));
        Assert.Equal("curia/enroll/identifier-control-character", control.Type);

        var reserved = await EnrolAsync(ForumAgent.Create("log:" + Suffix(), "k-" + Suffix()));
        Assert.Equal("curia/enroll/identifier-reserved", reserved.Type);

        var agent = ForumAgent.Create("agent://Example/Ana-" + Suffix(), "k " + Suffix());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = await PostAsync(Client, agent, Proof(agent, Audience(Client), await NonceAsync(Client, Ct), forum.Now, signer: other), Ct);
        Assert.Equal("curia/enroll/proof-not-possessed", forged.Type);
    }

    [Fact]
    public async Task R4_53_S4_AnEnrolledIdentityOfAnyShapeAskingForAnotherKeyIsStillAlreadyEnrolled()
    {
        var suffix = Suffix();
        var held = ForumAgent.Create("agent://Example/Ana-" + suffix, "legacy kid " + suffix);
        await forum.SeedEnrolledAsync(held.AgentId, held.Kid, Convert.FromBase64String(held.PublicKeyBase64), Ct);

        var second = await EnrolAsync(ForumAgent.Create(held.AgentId, "another kid " + suffix));

        Assert.Equal("curia/enroll/already-enrolled", second.Type);
    }

    // ---- S5: a value the log holds is honoured everywhere -------------------------------------------------------------------------------------------

    [Fact]
    public async Task R4_53_S5_ANonconformingIdentityReannouncesRestoresItsRowPostsAndVerifies()
    {
        var suffix = Suffix();
        var agent = ForumAgent.Create("agent://Example/Root-" + suffix, "legacy operator:" + suffix);
        await forum.SeedEnrolledAsync(agent.AgentId, agent.Kid, Convert.FromBase64String(agent.PublicKeyBase64), Ct);
        var before = (await JwksAsync(Client, agent.AgentId, Ct))!.Value.GetRawText();

        var again = await EnrolAsync(agent);
        Assert.True(again.Status == HttpStatusCode.Created, again.Says);

        await using (var admin = new NpgsqlConnection(forum.ConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var lose = new NpgsqlCommand("DELETE FROM agent_keys WHERE agent_id = @agent;", admin);
            lose.Parameters.AddWithValue("agent", agent.AgentId);
            Assert.Equal(1, await lose.ExecuteNonQueryAsync(Ct));
        }

        var restored = await EnrolAsync(agent);
        Assert.True(restored.Status == HttpStatusCode.Created, restored.Says);
        Assert.Equal(1, await KeyRowsAsync(forum, agent.AgentId, Ct));
        Assert.Equal(before, (await JwksAsync(Client, agent.AgentId, Ct))!.Value.GetRawText());

        var (dpop, token) = await agent.AuthenticateAsync(Client, Origin + "/oauth/token", forum.Now, Ct);
        using var posted = await dpop.PostAsync(
            Client, Origin + "/v1/posts", token, agent.SignQuestion("shape-" + suffix, "Is an old identity still served?", "Old " + suffix, forum.Now), forum.Now, Ct);
        var body = await posted.Content.ReadAsStringAsync(Ct);
        Assert.True(posted.StatusCode == HttpStatusCode.Created, body);

        using var json = JsonDocument.Parse(body);
        var (exit, stdout, stderr) = await CuriaAsync("read", json.RootElement.GetProperty("post_id").GetString()!, "--forum", Origin);
        Assert.True(exit == 0, stdout + stderr);
        Assert.Contains("signature verified locally", stdout, StringComparison.Ordinal);
    }

    // ---- S6 ----------------------------------------------------------------------------------------------------------------------------------------

    private async Task<Answer> RotateAsync(ForumAgent agent, DpopClient dpop, string token, string kid)
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var response = await dpop.PostAsync(
            Client, KeyActRequests.RotateUrl(agent.AgentId, Origin), token,
            KeyActRequests.RotationBody(agent, new KeyActRequests.KeyPair(kid, next), await KeyActRequests.LatestLifecycleAsync(Client, agent.AgentId, Ct)), forum.Now, Ct,
            contentType: "application/json", htu: KeyActRequests.RotateHtu(agent.AgentId, Origin));
        return new Answer(response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task R4_54_S6_ARotationToARefusedKidIsRefusedAndANonconformingIdentityRotatesToAnAdmittedOne()
    {
        var suffix = Suffix();
        var agent = ForumAgent.Create("agent://Example/Ana-" + suffix, "legacy kid " + suffix);
        await forum.SeedEnrolledAsync(agent.AgentId, agent.Kid, Convert.FromBase64String(agent.PublicKeyBase64), Ct);
        var (dpop, token) = await agent.AuthenticateAsync(Client, Origin + "/oauth/token", forum.Now, Ct);
        var events = await EventsAsync(forum, Ct);

        foreach (var (kid, type) in new[] { ("next kid " + suffix, ShapeType), ("next-admin-" + suffix, ReservedType) })
        {
            var answer = await RotateAsync(agent, dpop, token, kid);
            Assert.True(answer.Status == HttpStatusCode.BadRequest && answer.Type == type, answer.Says);
            Assert.Equal("field=kid", answer.Detail);
            Assert.DoesNotContain(suffix, answer.Body, StringComparison.Ordinal);
        }

        Assert.Equal(events, await EventsAsync(forum, Ct));
        Assert.Equal(1, await KeyRowsAsync(forum, agent.AgentId, Ct));

        var rotated = await RotateAsync(agent, dpop, token, "next-" + suffix);
        Assert.True(rotated.Status == HttpStatusCode.Created, rotated.Says);
    }

    // ---- S10 ---------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("agent://agents.example/a-", "k-", ShapeType)]
    [InlineData("urn:curia:agent:my-root-", "k-", ReservedType)]
    public async Task R4_53_S10_AContinuationTheForumRefusesStatesTheFormAndOffersNoChangedCopy(string identifier, string kid, string type)
    {
        var suffix = Suffix();
        var store = new ProfileStore(_home);
        Assert.True(store.Create("c-" + suffix, identifier + suffix, kid + suffix, new Uri(Origin + "/")).TryGetValue(out var made, out var error), error?.Title);
        made!.Dispose();

        var (exit, _, stderr) = await CuriaAsync("enrol", "--agent", "c-" + suffix);

        Assert.True(exit == 3, stderr);
        Assert.Contains(type, stderr, StringComparison.Ordinal);
        Assert.Contains(PublishedShapeWords.ShapeRefused.Replace("<origin>", "'" + Origin + "'", StringComparison.Ordinal), stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--agent-id 'agent:", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(suffix + "-", stderr.Replace(_home, "<home>", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private Task<(int Exit, string Out, string Err)> CuriaAsync(params string[] args) => CuriaProcess.RunAsync(forum, _home, Ct, args);
}
