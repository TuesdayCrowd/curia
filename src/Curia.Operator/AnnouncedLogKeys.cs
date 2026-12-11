using System.Buffers.Text;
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
/// <c>keys</c> is read (a declaration key never signs a head), only ES256 on P-256 is accepted, and a key's kid is the RFC 7638 thumbprint computed from its coordinates and never the file's own <c>kid</c>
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

    private AnnouncedLogKeys(IReadOnlyDictionary<string, PublicKeyMaterial> byKid) => _byKid = byKid;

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

        return Result<AnnouncedLogKeys>.Ok(new AnnouncedLogKeys(byKid));
    }

    private static Result<AnnouncedLogKeys> Fail(string words) => Result<AnnouncedLogKeys>.Fail(new Error("curia/restore/announced-keys", "The announced log key could not be used", words));

    private static JsonValue? Member(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value;
}
