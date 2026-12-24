using System.Buffers.Text;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.AuthN.Dpop;
using Curia.Canon.Envelope;
using Curia.Canon.Jws;
using Curia.Canon.Json;
using Curia.Canon.Sodium;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.OperatorTool;

/// <summary>
/// Errata G120, R12.23: the log's public key as the owner announced it, read from a file and never from a source. The file is the body of <c>GET /v1/log/jwks</c> (<c>{"keys":[...]}</c>) or one bare JWK; only
/// <c>keys</c> verifies a head (a declaration key never signs one; <see cref="ActKeys"/> are read apart, for acts alone), only ES256 on P-256 is accepted, and a key's kid is the RFC 7638 thumbprint computed from its coordinates and never the file's own <c>kid</c>
/// member. The file is read through the guarded JSON reader (R11.34).
/// </summary>
public sealed class AnnouncedLogKeys
{
    private const int MaximumKeys = 16;
    private const long MaximumBytes = 64 * 1024;

    private readonly IReadOnlyDictionary<string, PublicKeyMaterial> _byKid;
    private readonly DetachedJws _jws = new(
        new Dictionary<string, IContentSigner>(StringComparer.Ordinal),
        new Dictionary<string, IContentVerifier>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
        DetachedJws.HeadTyp);

    private AnnouncedLogKeys(IReadOnlyDictionary<string, PublicKeyMaterial> byKid, PublishedKeys acts)
    {
        _byKid = byKid;
        ActKeys = acts;
    }

    /// <summary>The file's operator and declaration keys (errata G163, third part), empty for an older saved body or a bare key. They check acts and never a head.</summary>
    public PublishedKeys ActKeys { get; }

    /// <summary>The thumbprint kids the file holds, ordered.</summary>
    public IReadOnlyList<string> Kids => [.. _byKid.Keys.Order(StringComparer.Ordinal)];

    /// <summary>Whether <paramref name="head"/> names a kid of the file and verifies under that key.</summary>
    public bool Verifies(SignedHead head)
    {
        ArgumentNullException.ThrowIfNull(head);
        return _byKid.TryGetValue(head.Kid, out var material)
            && LogEntries.HeadCanonical(head.Document).TryGetValue(out var canonical, out _)
            && _jws.Verify(canonical, new JwsSignature(head.Signature), material).Match(_ => true, _ => false);
    }

    /// <summary>Reads the file. The refusal's words name the file's failing property and never its content.</summary>
    public static Result<AnnouncedLogKeys> Read(string path)
    {
        byte[] bytes;
        try
        {
            if (new FileInfo(path).Length > MaximumBytes) return Fail("the announced key file is larger than 64 KiB");
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail("the announced key file could not be read");
        }

        if (!JsonReader.Parse(bytes, AdmitLimits.Default).TryGetValue(out var root, out _) || root is not JsonValue.Object document)
            return Fail("the announced key file is not a JSON object");

        var entries = Member(document, "keys") is JsonValue.Array array ? array.Items.ToList() : Member(document, "kty") is not null ? [document] : null;
        if (entries is null || entries.Count == 0) return Fail("the announced key file holds no key");
        if (entries.Count > MaximumKeys) return Fail("the announced key file holds more keys than a log publishes");

        var byKid = new Dictionary<string, PublicKeyMaterial>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is not JsonValue.Object jwk
                || Member(jwk, "kty") is not JsonValue.String { Value: "EC" }
                || Member(jwk, "crv") is not JsonValue.String { Value: "P-256" }
                || Member(jwk, "alg") is JsonValue.String { Value: not "ES256" }
                || Member(jwk, "x") is not JsonValue.String x || Member(jwk, "y") is not JsonValue.String y
                || !Base64Url.IsValid(x.Value) || !Base64Url.IsValid(y.Value))
                return Fail("the announced key file holds a key that is not an ES256 key on P-256");

            var xs = Base64Url.DecodeFromChars(x.Value);
            var ys = Base64Url.DecodeFromChars(y.Value);
            if (xs.Length != 32 || ys.Length != 32) return Fail("the announced key file holds a key that is not an ES256 key on P-256");

            var parsed = new Jwk.EcP256(xs, ys);
            var kid = JwkThumbprint.Compute(parsed);
            if (!parsed.ToPublicKeyMaterial(kid).TryGetValue(out var material, out _)) return Fail("the announced key file holds a key that is not an ES256 key on P-256");
            byKid[kid] = material!;
        }

        // Errata G163, third part: an act key's kid is what the operator compares with the announced one, so it has to be the key's own.
        foreach (var member in new[] { "operator_keys", "declaration_keys" })
        {
            if (Member(document, member) is not JsonValue.Array actKeys) continue;
            foreach (var entry in actKeys.Items)
            {
                if (entry is not JsonValue.Object jwk || Thumbprint(jwk) is not { } thumbprint)
                    return Fail("the announced key file holds an operator or declaration key that is not a key");
                if (Member(jwk, "kid") is not JsonValue.String stated || !string.Equals(stated.Value, thumbprint, StringComparison.Ordinal))
                    return Fail("the announced key file holds an operator or declaration key whose kid is not the thumbprint of its coordinates");
            }
        }

        return Result<AnnouncedLogKeys>.Ok(new AnnouncedLogKeys(byKid, new PublishedKeys(document)));
    }

    /// <summary>The RFC 7638 thumbprint of an ES256 or Ed25519 key's coordinates, or null where the object is neither.</summary>
    private static string? Thumbprint(JsonValue.Object jwk)
    {
        static byte[]? Coordinate(JsonValue.Object o, string name) =>
            Member(o, name) is JsonValue.String s && Base64Url.IsValid(s.Value) && Base64Url.DecodeFromChars(s.Value) is { Length: 32 } octets ? octets : null;

        var kty = (Member(jwk, "kty") as JsonValue.String)?.Value;
        var crv = (Member(jwk, "crv") as JsonValue.String)?.Value;
        if (kty == "EC" && crv == "P-256" && Coordinate(jwk, "x") is { } x && Coordinate(jwk, "y") is { } y) return JwkThumbprint.Compute(new Jwk.EcP256(x, y));
        return kty == "OKP" && crv == "Ed25519" && Coordinate(jwk, "x") is { } ox ? JwkThumbprint.Compute(new Jwk.OkpEd25519(ox)) : null;
    }

    private static Result<AnnouncedLogKeys> Fail(string words) => Result<AnnouncedLogKeys>.Fail(new Error("curia/restore/announced-keys", "The announced log key could not be used", words));

    private static JsonValue? Member(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value;
}
