using System.Buffers.Text;
using System.Security.Cryptography;
using Curia.Canon.Json;

namespace Curia.Application.Tests.Credentials;

/// <summary>A P-256 public key whose bytes no <c>InMemoryLifecycleStatementSigner</c> has (those all hold one fixed test key), in R6.62's closed form under a kid of the caller's choosing. Public half only; nothing signs with it.</summary>
internal static class FreshKey
{
    internal static JsonValue.Object Jwk(string kid)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var q = key.ExportParameters(includePrivateParameters: false).Q;
        return new JsonValue.Object(
        [
            new("alg", new JsonValue.String("ES256")),
            new("crv", new JsonValue.String("P-256")),
            new("kid", new JsonValue.String(kid)),
            new("kty", new JsonValue.String("EC")),
            new("use", new JsonValue.String("sig")),
            new("x", new JsonValue.String(Base64Url.EncodeToString(q.X!))),
            new("y", new JsonValue.String(Base64Url.EncodeToString(q.Y!))),
        ]);
    }

    /// <summary>The public key <paramref name="jwk"/> states, under <paramref name="kid"/>.</summary>
    internal static JsonValue.Object Under(JsonValue.Object jwk, string kid) =>
        new([.. jwk.Members.Select(m => m.Key == "kid" ? new KeyValuePair<string, JsonValue>("kid", new JsonValue.String(kid)) : m)]);
}
