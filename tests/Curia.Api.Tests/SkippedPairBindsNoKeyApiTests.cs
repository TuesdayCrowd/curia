using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Curia.Canon.Jws;
using Curia.Domain.Primitives;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// SPB9 (errata G125, R4.50): a Forum on a log whose seam rows (an orphan pair, then a root of the same identifier naming a second kid, whose pair the fold skips as broken-link) answers the root's key as it answers
/// a signature that does not verify, and lists none: the log binds the key by no honoured <c>agent.key-bound</c>, and the lifecycle could neither retire it nor declare it compromised.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class SkippedPairBindsNoKeyApiTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SPB9_ARootWhosePairIsSkippedMintsNoTokenAndPublishesNoKey()
    {
        var api = new OperatorActsApi(forum);
        var orphan = await api.ForgeAsync("spb9", TimeSpan.FromHours(1), attest: false, "owner:none", Ct, enrolRoot: false);
        var seam = ForumAgent.Create(orphan.Agent.AgentId, "spb9-second-" + OperatorActsApi.Suffix());
        var spki = seam.AssertionKey.ExportSubjectPublicKeyInfo();
        await using (var c = new NpgsqlConnection(api.RoleConn()))
        {
            await c.OpenAsync(Ct);
            await using var ins = new NpgsqlCommand("INSERT INTO agent_keys (kid, agent_id, alg, public_key, valid_from, valid_until) VALUES (@kid, @agent, 'ES256', @key, @from, NULL);", c);
            ins.Parameters.AddWithValue("kid", seam.Kid);
            ins.Parameters.AddWithValue("agent", seam.AgentId);
            ins.Parameters.AddWithValue("key", spki);
            ins.Parameters.AddWithValue("from", forum.Now);
            await ins.ExecuteNonQueryAsync(Ct);
        }

        var jwk = OperatorActsApi.ToJson(PublicJwk.Of(new PublicKeyMaterial("ES256", seam.Kid, spki)).Match(j => j, e => throw new InvalidOperationException(e.Type)));
        await api.InsertRowAsync("agent.enrolled", seam.AgentId, $"{{\"agent_id\":\"{seam.AgentId}\",\"kid\":\"{seam.Kid}\",\"reason\":\"Enrollment accepted\"}}", seam.AgentId, forum.Now, Ct);
        await api.InsertRowAsync("agent.key-bound", seam.AgentId, $"{{\"agent_id\":\"{seam.AgentId}\",\"jwk\":{jwk},\"kid\":\"{seam.Kid}\"}}", seam.AgentId, forum.Now, Ct);

        var (reply, _) = await api.TokenAsync(new OperatorActsApi.Actor(seam, DpopClient.For(seam, seam.AssertionKey)), Ct);
        var keySet = await forum.Client.GetFromJsonAsync<JsonElement>($"/v1/jwks?agent={Uri.EscapeDataString(seam.AgentId)}", Ct);

        Assert.Equal(
            "401 invalid_client; key set lists none",
            $"{reply.Status} {(reply.Body.Contains("invalid_client", StringComparison.Ordinal) ? "invalid_client" : reply.Body)}; key set {(keySet.GetProperty("keys").GetArrayLength() == 0 ? "lists none" : "lists " + keySet.GetProperty("keys").GetRawText())}");
        Assert.Equal(HttpStatusCode.Unauthorized, (HttpStatusCode)reply.Status);
    }
}
