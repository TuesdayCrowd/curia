using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// R4.15 and R4.28 for key rows written before the enrollment route checked a key's bytes. Before
/// that check, the route registered whatever material it was sent under <c>ES256</c> or
/// <c>EdDSA</c>. The rows cannot be removed or repaired: R4.19 forbids deleting a key, and R4.32
/// forbids changing its material. Such a row made its agent's key set and its token requests
/// answer 500 for good. A P-384 key under <c>ES256</c> did worse: it was issued a token, and its key
/// set published it as <c>crv: "P-256"</c> with 48-byte coordinates, a shape the independent
/// verifier refuses.
///
/// <para>Each row is made as those enrollments left it: an honest enrollment, whose
/// <c>agent.enrolled</c> the log keeps, and then, as the provisioning role, the key row replaced
/// under the same <c>kid</c>, agent and <c>valid_from</c> by the material under test. The key set
/// must omit what it cannot publish, and the token endpoint must answer such a key as it answers
/// any signature that does not verify.</para>
///
/// <para><b>Since errata G16 the log carries an enrollment's key (R4.34)</b>, and a replaced row is
/// not the key it carries, so for an identity enrolled since then the row is refused before any
/// signature is checked (R4.35), which <see cref="R4_35_ARowReplacedUnderAKeyTheLogBindsMintsNoToken"/>
/// holds. The rows R4.15's and R4.28's rules still decide are those of identities enrolled before
/// G16, whose log named the <c>kid</c> and no key; the token theory's two replaced rows are made under such identities
/// (<see cref="ForumFixture.EnrollBeforeKeyBindingAsync"/>). Since errata G125 (R4.50) such an identity holds no key at all, so the log refuses a
/// root-only identity's every row before the verifier's rule or the renderer's is reached: the token theory still refuses (by the log's own word, the same answer), and the key
/// set serves none (R4_28, flipped).</para>
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class StoredKeyFormTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    /// <summary>What the token endpoint answers an assertion that does not verify under the named agent's own key; why is in the log (M5).</summary>
    private const string SignatureDoesNotVerify =
        "{\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}";

    private static readonly byte[] Message = Encoding.UTF8.GetBytes("stored key form");

    /// <summary>What the token endpoint answers a stored key the log does not bind to the agent named (R4.35); why is in the log (M5).</summary>
    private const string NotBoundByTheLog =
        "{\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}";

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>An identity enrolled as before errata G16: the log names its <c>kid</c> and binds no key (errata G125, R4.50), so the Forum refuses every key it presents.</summary>
    private async Task<ForumAgent> EnrolledBeforeKeyBindingAsync(string name, CancellationToken ct)
    {
        var agent = ForumAgent.Create($"https://agents.example/{name}", name);
        await forum.EnrollBeforeKeyBindingAsync(agent.AgentId, agent.Kid, agent.AssertionKey.ExportSubjectPublicKeyInfo(), ct);
        return agent;
    }

    private async Task<ForumAgent> EnrolledAsync(string name, CancellationToken ct)
    {
        var agent = ForumAgent.Create($"https://agents.example/{name}", name);
        using var enrolled = await agent.EnrollAsync(forum.Client, ct);
        Assert.True(enrolled.StatusCode == HttpStatusCode.Created, $"{name} was not enrolled, so this test proves nothing: {(int)enrolled.StatusCode}");
        return agent;
    }

    /// <summary>
    /// The row for <paramref name="kid"/> replaced, as the provisioning role, by <paramref name="material"/>
    /// under <paramref name="alg"/>: same <c>kid</c>, agent and <c>valid_from</c>.
    /// </summary>
    private async Task ReplaceAsync(string kid, string alg, byte[] material, CancellationToken ct)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(ct);
        await using var replace = new NpgsqlCommand(
            "WITH gone AS (DELETE FROM agent_keys WHERE kid = @kid RETURNING kid, agent_id, valid_from) " +
            "INSERT INTO agent_keys (kid, agent_id, alg, public_key, valid_from, valid_until) " +
            "SELECT kid, agent_id, @alg, @material, valid_from, NULL FROM gone;",
            admin);
        replace.Parameters.AddWithValue("kid", kid);
        replace.Parameters.AddWithValue("alg", alg);
        replace.Parameters.AddWithValue("material", material);
        Assert.Equal(1, await replace.ExecuteNonQueryAsync(ct));
    }

    /// <summary>
    /// The served key set as one line: the status, then for a 200 the kids served and each key's
    /// coordinate lengths in bytes (<c>-</c> for a key with no <c>y</c>); otherwise the body's first line.
    /// </summary>
    private async Task<string> KeySetAsync(string agentId, CancellationToken ct)
    {
        using var response = await forum.Client.GetAsync(new Uri($"/v1/jwks?agent={Uri.EscapeDataString(agentId)}", UriKind.Relative), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var line = body.Split('\n')[0];
            return $"{(int)response.StatusCode} {line[..Math.Min(line.Length, 160)]}";
        }

        var keys = JsonNode.Parse(body)!["keys"]!.AsArray();
        static string Length(JsonNode? coordinate) =>
            coordinate is null ? "-" : Base64Url.DecodeFromChars(coordinate.GetValue<string>()).Length.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return $"200 kids=[{string.Join(",", keys.Select(k => k!["kid"]!.GetValue<string>()))}]"
            + $" x={string.Join(",", keys.Select(k => Length(k!["x"])))}"
            + $" y={string.Join(",", keys.Select(k => Length(k!["y"])))}";
    }

    /// <summary>
    /// R4.28, flipped by errata G125 (R4.50): the key set serves only the keys the log binds. Since errata G16 a row the log does not bind is refused before it is rendered, and since G125
    /// an identity enrolled before R4.34 (a root and no honoured binding) is bound to no key, so the rows that once reached the renderer through the kid-only clause (32 raw bytes and a P-384
    /// key under <c>ES256</c>, a P-256 key under <c>EdDSA</c>, and the honest control, which was served on P-256's 32-byte coordinates) are all held and none published. Each key set is
    /// empty, not 404, because the store holds a row, and none answers 500.
    /// </summary>
    [Fact]
    public async Task R4_28_AKeySetServesOnlyTheStoredKeysItCanPublish()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Suffix();
        var honest = await EnrolledBeforeKeyBindingAsync($"stored-honest-{suffix}", ct);
        var raw = await EnrolledBeforeKeyBindingAsync($"stored-raw-{suffix}", ct);
        var p384 = await EnrolledBeforeKeyBindingAsync($"stored-p384-{suffix}", ct);
        var spkiAsEddsa = await EnrolledBeforeKeyBindingAsync($"stored-spki-as-eddsa-{suffix}", ct);

        await ReplaceAsync(raw.Kid, "ES256", KeyMaterials.Build("32-raw-bytes", Message).Material, ct);
        await ReplaceAsync(p384.Kid, "ES256", KeyMaterials.Build("p384-spki", Message).Material, ct);
        await ReplaceAsync(spkiAsEddsa.Kid, "EdDSA", KeyMaterials.Build("p256-spki", Message).Material, ct);

        Assert.Equal(
            "honest: 200 kids=[] x= y=; raw: 200 kids=[] x= y=; p384: 200 kids=[] x= y=; spki-as-eddsa: 200 kids=[] x= y=",
            $"honest: {await KeySetAsync(honest.AgentId, ct)}; raw: {await KeySetAsync(raw.AgentId, ct)}; "
            + $"p384: {await KeySetAsync(p384.AgentId, ct)}; spki-as-eddsa: {await KeySetAsync(spkiAsEddsa.AgentId, ct)}");
    }

    /// <summary>
    /// R4.35 (errata G16), the second kind of row G16 found: another holder's valid P-256 key under the
    /// <c>kid</c> an identity enrolled since G16 bound, as a lost row's recovery registered it before
    /// R4.31 (revised). The log carries the identity's own key, and this is not it, so its holder mints
    /// no token as the identity, a question signed under it in the identity's name is refused, and the
    /// key set does not publish it, which only a comparison of the key's bytes, not its <c>kid</c>, can
    /// tell. The damage is asserted first, then each refusal by name.
    /// </summary>
    [Fact]
    public async Task R4_35_AnotherHoldersKeyUnderABoundKidSignsNothingMintsNothingAndIsNotPublished()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var captured = new CapturedForum(forum);
        var client = captured.Client;
        var suffix = Suffix();
        var victim = ForumAgent.Create($"https://agents.example/stored-victim-{suffix}", $"stored-victim-{suffix}");
        var (dpop, token) = await victim.AuthenticateAsync(client, TokenEndpoint, forum.Now, ct);

        var impostor = ForumAgent.Create(victim.AgentId, victim.Kid);
        await ReplaceAsync(victim.Kid, "ES256", impostor.AssertionKey.ExportSubjectPublicKeyInfo(), ct);

        var mark = captured.Log.Mark();
        var (tokenStatus, tokenBody) = await DpopClient.For(impostor, impostor.AssertionKey)
            .RequestTokenAsync(client, TokenEndpoint, forum.Now, victim.AgentId, ct);
        using var forged = await dpop.PostAsync(
            client, PostsUrl, token,
            impostor.SignQuestion("board-" + suffix, "Signed under another holder's key.", "Impostor " + suffix, forum.Now),
            forum.Now, ct);
        var forgedBody = await forged.Content.ReadAsStringAsync(ct);
        var keySet = await KeySetAsync(victim.AgentId, ct);

        Assert.True(
            tokenStatus != HttpStatusCode.OK && forged.StatusCode != HttpStatusCode.Created && keySet == "200 kids=[] x= y=",
            $"another holder's key under {victim.Kid} acted as {victim.AgentId}: token request {(int)tokenStatus}, question {(int)forged.StatusCode} {forgedBody}, key set {keySet}");
        Assert.Equal($"401 {NotBoundByTheLog}", $"{(int)tokenStatus} {tokenBody}");
        Assert.Equal("curia/keys/not-bound-by-the-log", captured.Log.SingleType(mark, 5001));
        Assert.Equal(
            "401 curia/keys/not-bound-by-the-log",
            $"{(int)forged.StatusCode} {JsonNode.Parse(forgedBody)!["type"]!.GetValue<string>()}");
    }

    /// <summary>
    /// R4.15 at the token endpoint, for a stored key that is not a key of its algorithm. Each row names
    /// an agent enrolled under its own identifier, with its own <c>kid</c>, and must be answered
    /// byte for byte as the control is: an honest agent's own <c>kid</c> under an assertion signed by
    /// a stranger's key, which is a signature that does not verify.
    /// <list type="bullet">
    /// <item><c>es256-32-raw-bytes</c>: the row holds 32 raw bytes, under an identity enrolled before
    /// errata G16. It answered 500.</item>
    /// <item><c>es256-p384-spki</c>: the row holds a P-384 key, under an identity enrolled before errata
    /// G16, and the assertion is genuinely signed by it under <c>ES256</c>. It was issued a token.</item>
    /// </list>
    /// The third row this theory held, an assertion whose header says <c>EdDSA</c> over an honest
    /// <c>ES256</c> key, is refused by name since errata G16 (R5.21), and is
    /// <see cref="R5_21_AnAssertionWhoseHeaderNamesAnotherAlgorithmThanItsKeyIsRefusedByName"/>.
    /// </summary>
    [Theory]
    [InlineData("es256-32-raw-bytes")]
    [InlineData("es256-p384-spki")]
    public async Task R4_15_AStoredKeyThatIsNotAKeyOfItsAlgorithmMintsNoTokenAndIsAnsweredAsABadSignatureIs(string row)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var captured = new CapturedForum(forum);
        var client = captured.Client;
        var suffix = Suffix();

        var honest = await EnrolledAsync($"stored-control-{suffix}", ct);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var controlMark = captured.Log.Mark();
        var (controlStatus, controlBody) = await DpopClient.For(honest, stranger)
            .RequestTokenAsync(client, TokenEndpoint, forum.Now, honest.AgentId, ct);
        Assert.Equal($"401 {SignatureDoesNotVerify}", $"{(int)controlStatus} {controlBody}");
        Assert.Equal("curia/authn/signature-invalid", captured.Log.SingleType(controlMark, 5001));

        var agent = await EnrolledBeforeKeyBindingAsync($"stored-{row}-{suffix}", ct);
        var mark = captured.Log.Mark();
        HttpStatusCode status;
        string body;
        switch (row)
        {
            case "es256-32-raw-bytes":
                await ReplaceAsync(agent.Kid, "ES256", KeyMaterials.Build("32-raw-bytes", Message).Material, ct);
                (status, body) = await DpopClient.For(agent, agent.AssertionKey)
                    .RequestTokenAsync(client, TokenEndpoint, forum.Now, agent.AgentId, ct);
                break;

            case "es256-p384-spki":
            {
                using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                await ReplaceAsync(agent.Kid, "ES256", p384.ExportSubjectPublicKeyInfo(), ct);
                (status, body) = await DpopClient.For(agent, p384)
                    .RequestTokenAsync(client, TokenEndpoint, forum.Now, agent.AgentId, ct);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "no such row");
        }

        var line = body.Split('\n')[0];
        Assert.Equal($"{(int)controlStatus} {controlBody}", $"{(int)status} {line[..Math.Min(line.Length, 200)]}");
        Assert.Equal("curia/authn/signature-invalid", captured.Log.SingleType(mark, 5001));
    }

    /// <summary>
    /// R4.35 (errata G16) and VBR10 (register item 282, errata G72, R5.25): the same replaced rows under an
    /// identity enrolled since G16, whose log entry carries its key (R4.34). The row is not the key the log
    /// bound and is not a key that can verify the assertion (32 raw bytes; a P-384 key under <c>ES256</c>),
    /// so the token endpoint, which verifies under the key the store holds before it reads the log, refuses
    /// it as a bad signature and mints no token: the answer is <c>401</c> and byte for byte the refusal it
    /// gave when it refused the row as not bound (R5.12), and the log's slug is the signature's
    /// (<c>curia/authn/signature-invalid</c>, as <c>AuthNErrors.SignatureInvalid</c> and the sibling above
    /// state it) and no longer <c>curia/keys/not-bound-by-the-log</c>. Before the fix the endpoint read the
    /// log first and refused the row as not bound, before any signature was checked. Before R4.35 the
    /// P-384 row was issued a token and the raw-bytes row answered as a bad signature.
    /// </summary>
    [Theory]
    [InlineData("32-raw-bytes")]
    [InlineData("p384-spki")]
    public async Task R4_35_ARowReplacedUnderAKeyTheLogBindsMintsNoToken(string material)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var captured = new CapturedForum(forum);
        var client = captured.Client;
        var agent = await EnrolledAsync($"stored-bound-{material}-{Suffix()}", ct);

        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var replaced = material == "p384-spki" ? p384.ExportSubjectPublicKeyInfo() : KeyMaterials.Build(material, Message).Material;
        await ReplaceAsync(agent.Kid, "ES256", replaced, ct);

        var mark = captured.Log.Mark();
        var (status, body) = await DpopClient.For(agent, material == "p384-spki" ? p384 : agent.AssertionKey)
            .RequestTokenAsync(client, TokenEndpoint, forum.Now, agent.AgentId, ct);

        Assert.Equal($"401 {NotBoundByTheLog}", $"{(int)status} {body}");
        Assert.Equal("curia/authn/signature-invalid", captured.Log.SingleType(mark, 5001));
    }

    /// <summary>
    /// R5.21 (errata G16): an honest agent's row, and an assertion whose header says <c>EdDSA</c> over
    /// 64 zero bytes, naming that agent's <c>ES256</c> <c>kid</c>. Anyone could send it, naming any
    /// agent. Before errata G15's key rule it answered 500; after it, 401 as a bad signature, which is
    /// what the header's choice of verifier made it. It is now refused by name before any verifier is
    /// chosen.
    /// </summary>
    [Fact]
    public async Task R5_21_AnAssertionWhoseHeaderNamesAnotherAlgorithmThanItsKeyIsRefusedByName()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var captured = new CapturedForum(forum);
        var agent = await EnrolledAsync($"stored-eddsa-header-{Suffix()}", ct);

        var dpop = DpopClient.For(agent, agent.AssertionKey);
        var header = new JsonObject { ["alg"] = "EdDSA", ["kid"] = agent.Kid, ["typ"] = "JWT" };
        var claims = new JsonObject
        {
            ["iss"] = agent.AgentId,
            ["sub"] = agent.AgentId,
            ["aud"] = TokenEndpoint,
            ["iat"] = forum.Now.ToUnixTimeSeconds(),
            ["exp"] = forum.Now.AddSeconds(60).ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["cnf"] = new JsonObject { ["jkt"] = dpop.DpopThumbprint },
        };
        var assertion =
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." +
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString())) + "." +
            Base64Url.EncodeToString(new byte[64]);

        var mark = captured.Log.Mark();
        var (status, body) = await dpop.RequestTokenAsync(captured.Client, TokenEndpoint, forum.Now, agent.AgentId, assertion, ct);

        Assert.Equal(
            "401 {\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}",
            $"{(int)status} {body}");
        Assert.Equal("curia/authn/alg-key-mismatch", captured.Log.SingleType(mark, 5001));
    }
}
