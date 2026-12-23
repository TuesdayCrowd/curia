using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Curia.Api.Tests;

/// <summary>
/// The client half of §5: mints a <c>private_key_jwt</c> client assertion, obtains a DPoP-bound
/// access token, and produces a fresh DPoP proof per request.
///
/// <para><b>This exists because a token flow only works if both halves do.</b> A server-side test
/// that hand-built the claims it then validated would prove that a function agrees with itself. This
/// builds the assertions and proofs the way a real agent library must -- from the published RFCs, on
/// the client's own keys -- so a mismatch in either direction is a failure.</para>
///
/// <para>Two keys, deliberately. The <b>assertion</b> key is the one the Registrar has registered:
/// it answers "which agent is this". The <b>DPoP</b> key is separate and never registered: it
/// answers "is this the same client that got the token". Using one key for both would work and
/// would hide the distinction; RFC 9449 does not require them to differ, but the security argument
/// only becomes visible when they do.</para>
/// </summary>
internal sealed class DpopClient
{
    private readonly ECDsa _assertionKey;
    private readonly ECDsa _dpopKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private DpopClient(string agentId, string kid, ECDsa assertionKey)
    {
        AgentId = agentId;
        Kid = kid;
        _assertionKey = assertionKey;
    }

    internal string AgentId { get; }

    internal string Kid { get; }

    internal static DpopClient For(ForumAgent agent, ECDsa assertionKey) =>
        new(agent.AgentId, agent.Kid, assertionKey);

    /// <summary>The RFC 7638 thumbprint of this client's DPoP key: what its assertions name in <c>cnf.jkt</c> (R5.30).</summary>
    internal string DpopThumbprint => Fuzz.JwsBuilder.Thumbprint(_dpopKey);

    /// <summary>The DPoP public key as an RFC 7517 JWK, embedded in every proof header.</summary>
    private JsonObject DpopJwk()
    {
        var p = _dpopKey.ExportParameters(includePrivateParameters: false);
        return new JsonObject
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["x"] = Base64Url.EncodeToString(p.Q.X!),
            ["y"] = Base64Url.EncodeToString(p.Q.Y!),
        };
    }

    /// <summary>RFC 7523 §2.2: a JWT the agent signs with its registered key, audience the token endpoint.</summary>
    internal string ClientAssertion(string tokenEndpoint, DateTimeOffset now) =>
        ClientAssertion(tokenEndpoint, now.ToUnixTimeSeconds(), now.AddSeconds(60).ToUnixTimeSeconds());

    /// <summary>
    /// The same assertion with its <c>iat</c> and <c>exp</c> as written, signed by the registered key:
    /// for a NumericDate no honest client would send, such as one the runtime cannot represent (R11.33).
    /// </summary>
    internal string ClientAssertion(string tokenEndpoint, long iat, long exp) =>
        ClientAssertion(tokenEndpoint, iat, exp, _ => { });

    /// <summary>
    /// The assertion with its payload edited as <paramref name="edit"/> says, then signed by the
    /// registered key: for a claim no honest client would send, such as a <c>jti</c> no store can hold
    /// (R11.33).
    /// </summary>
    internal string ClientAssertion(string tokenEndpoint, DateTimeOffset now, Action<JsonObject> edit) =>
        ClientAssertion(tokenEndpoint, now.ToUnixTimeSeconds(), now.AddSeconds(60).ToUnixTimeSeconds(), edit);

    private string ClientAssertion(string tokenEndpoint, long iat, long exp, Action<JsonObject> edit)
    {
        var header = new JsonObject { ["alg"] = "ES256", ["kid"] = Kid, ["typ"] = "JWT" };
        var payload = new JsonObject
        {
            ["iss"] = AgentId,
            ["sub"] = AgentId,
            ["aud"] = tokenEndpoint,
            ["iat"] = iat,
            ["exp"] = exp,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["cnf"] = new JsonObject { ["jkt"] = DpopThumbprint },
        };
        edit(payload);

        return Sign(_assertionKey, header, payload);
    }

    /// <summary>
    /// RFC 9449 §4.2: a proof bound to this method and URL, carrying the DPoP public key.
    /// </summary>
    /// <param name="accessToken">
    /// When present, its SHA-256 goes in <c>ath</c>, binding the proof to that specific token. A
    /// proof without <c>ath</c> is valid on the token request and useless on a resource request.
    /// </param>
    internal string Proof(string method, string url, DateTimeOffset now, string? accessToken = null, string? nonce = null) =>
        Proof(method, url, now.ToUnixTimeSeconds(), accessToken, nonce);

    /// <summary>The same proof with its <c>iat</c> as written: for a NumericDate no honest client would send (R11.33).</summary>
    internal string Proof(string method, string url, long iat, string? accessToken = null, string? nonce = null) =>
        Proof(method, url, iat, accessToken, nonce, _ => { });

    /// <summary>
    /// The proof with its payload edited as <paramref name="edit"/> says, then signed by the bound
    /// DPoP key: for a claim no honest client would send, such as a <c>jti</c> or <c>nonce</c> no store
    /// can hold (R11.33).
    /// </summary>
    internal string Proof(string method, string url, DateTimeOffset now, string? accessToken, string? nonce, Action<JsonObject> edit) =>
        Proof(method, url, now.ToUnixTimeSeconds(), accessToken, nonce, edit);

    /// <summary>
    /// The proof with its header and its payload edited as written, then signed by the bound DPoP key:
    /// for a proof no honest client would send, such as one whose <c>typ</c> or <c>alg</c> is not its
    /// own, or whose <c>jwk</c> is no point on the curve.
    /// </summary>
    internal string Proof(string method, string url, DateTimeOffset now, Action<JsonObject> editHeader, Action<JsonObject> editPayload) =>
        Proof(method, url, now.ToUnixTimeSeconds(), accessToken: null, nonce: null, editPayload, editHeader);

    private string Proof(string method, string url, long iat, string? accessToken, string? nonce, Action<JsonObject> edit) =>
        Proof(method, url, iat, accessToken, nonce, edit, _ => { });

    private string Proof(string method, string url, long iat, string? accessToken, string? nonce, Action<JsonObject> edit, Action<JsonObject> editHeader)
    {
        var header = new JsonObject
        {
            ["alg"] = "ES256",
            ["typ"] = "dpop+jwt",
            ["jwk"] = DpopJwk(),
        };
        editHeader(header);

        var payload = new JsonObject
        {
            ["htm"] = method,
            ["htu"] = url,
            ["iat"] = iat,
            ["jti"] = Guid.NewGuid().ToString("N"),
        };

        if (accessToken is not null)
            payload["ath"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken)));

        if (nonce is not null) payload["nonce"] = nonce;
        edit(payload);

        return Sign(_dpopKey, header, payload);
    }

    /// <summary>
    /// Runs the whole token flow: assertion plus proof in, access token out.
    /// </summary>
    internal async Task<string> GetTokenAsync(HttpClient client, string tokenEndpoint, DateTimeOffset now, CancellationToken ct)
    {
        var (status, body) = await RequestTokenAsync(client, tokenEndpoint, now, AgentId, ct);

        if ((int)status is < 200 or > 299)
            throw new InvalidOperationException($"Token request failed ({(int)status}): {body}");

        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    /// <summary>
    /// One token request, answered as the Forum answered it: the status and the body, a refusal
    /// included. <paramref name="clientId"/> is the form's <c>client_id</c>, which a test can set to
    /// another agent than the assertion's <c>iss</c> and <c>sub</c> (R5.20).
    /// </summary>
    internal Task<(System.Net.HttpStatusCode Status, string Body)> RequestTokenAsync(
        HttpClient client, string tokenEndpoint, DateTimeOffset now, string clientId, CancellationToken ct) =>
        RequestTokenAsync(client, tokenEndpoint, now, clientId, ClientAssertion(tokenEndpoint, now), ct);

    /// <summary>
    /// One token request carrying <paramref name="assertion"/> as written, with this client's DPoP
    /// proof: for an assertion no honest client would sign, such as one whose header names another
    /// algorithm than its key's.
    /// </summary>
    internal Task<(System.Net.HttpStatusCode Status, string Body)> RequestTokenAsync(
        HttpClient client, string tokenEndpoint, DateTimeOffset now, string clientId, string assertion, CancellationToken ct) =>
        RequestTokenWithProofAsync(client, clientId, assertion, Proof("POST", tokenEndpoint, now), ct);

    /// <summary>
    /// One token request carrying <paramref name="assertion"/> and <paramref name="proof"/> as
    /// written: for a proof no honest client would send, or one sent twice.
    /// </summary>
    internal static async Task<(System.Net.HttpStatusCode Status, string Body)> RequestTokenWithProofAsync(
        HttpClient client, string clientId, string assertion, string proof, CancellationToken ct)
    {
        using var request = TokenRequest(clientId, assertion, proof);
        using var response = await client.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>As <see cref="RequestTokenWithProofAsync"/>, answered as a <see cref="Reply"/> that also names the headers the Forum sent (D95's no-Retry-After facts).</summary>
    internal static async Task<Reply> RequestTokenReplyAsync(HttpClient client, string clientId, string assertion, string proof, CancellationToken ct)
    {
        using var request = TokenRequest(clientId, assertion, proof);
        using var response = await client.SendAsync(request, ct);
        return new Reply(
            (int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync(ct), null,
            response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key)).ToList());
    }

    private static HttpRequestMessage TokenRequest(string clientId, string assertion, string proof)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = assertion,
            ["scope"] = "question:create answer:create",
        });

        var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token") { Content = form };
        request.Headers.TryAddWithoutValidation("DPoP", proof);
        return request;
    }

    /// <summary>
    /// Posts a signed submission with a DPoP-bound token, retrying once on the nonce challenge.
    ///
    /// <para>The retry is not a workaround: RFC 9449 §8 makes <c>use_dpop_nonce</c> the normal way a
    /// server tells a client which nonce to use, and a client that could not handle it would fail
    /// against any server that required one. Handling it here is what makes the nonce requirement
    /// testable rather than merely configured.</para>
    /// </summary>
    /// <summary>
    /// Posts to <paramref name="absoluteUrl"/> with a DPoP-bound token, retrying once when the
    /// Forum answers RFC 9449 §8's nonce challenge.
    /// </summary>
    /// <param name="contentType">
    /// Set for endpoints that bind a JSON body. The submission path deliberately leaves it unset:
    /// it reads the raw wire bytes, and a submission is canonical JSON that no binder may reshape.
    /// </param>
    /// <param name="htu">
    /// The URL the proof is signed over, when it is not the URL sent: the key routes' <c>htu</c> is the
    /// path form the host reads (see <c>KeyActRequests.RotateHtu</c>), which differs from the sent URL for an
    /// identifier holding a percent sign. Unset, the proof is over <paramref name="absoluteUrl"/>.
    /// </param>
    internal async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string absoluteUrl,
        string accessToken,
        byte[] wire,
        DateTimeOffset now,
        CancellationToken ct,
        string? contentType = null,
        string? htu = null)
    {
        var response = await Send(nonce: null);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
            && response.Headers.TryGetValues("DPoP-Nonce", out var values))
        {
            response.Dispose();
            response = await Send(values.First());
        }

        return response;

        async Task<HttpResponseMessage> Send(string? nonce)
        {
            using var content = new ByteArrayContent(wire);
            if (contentType is not null)
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);

            // The path comes from the same URL the DPoP proof's `htu` is built over. Two independent
            // spellings of one route is how a proof comes to be signed over a URL the request never
            // went to -- which would fail as an authentication error and read as a Forum bug.
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(absoluteUrl).PathAndQuery)
            {
                Content = content,
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", accessToken);
            request.Headers.Add("DPoP", Proof("POST", htu ?? absoluteUrl, now, accessToken, nonce));

            // Read the body before the request is disposed: HttpClient does not buffer by default,
            // and a response whose content stream outlives its request reads as an empty body --
            // which looks exactly like a server that returned nothing.
            var sent = await client.SendAsync(request, ct);
            var buffered = new HttpResponseMessage(sent.StatusCode)
            {
                Content = new StringContent(await sent.Content.ReadAsStringAsync(ct)),
            };

            // The buffered copy keeps the content type the Forum sent: a StringContent defaults to text/plain, and a fact about a
            // problem document's media type (PR 1's RVO14, RVO49) reads it from here.
            buffered.Content.Headers.ContentType = sent.Content.Headers.ContentType;

            foreach (var header in sent.Headers)
                buffered.Headers.TryAddWithoutValidation(header.Key, header.Value);

            sent.Dispose();
            return buffered;
        }
    }

    private static string Sign(ECDsa key, JsonObject header, JsonObject payload)
    {
        var input =
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." +
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()));

        var signature = key.SignData(
            Encoding.ASCII.GetBytes(input),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return $"{input}.{Base64Url.EncodeToString(signature)}";
    }
}
