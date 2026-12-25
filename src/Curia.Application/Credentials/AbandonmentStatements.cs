using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Unicode;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;

namespace Curia.Application.Credentials;

/// <summary>An abandonment statement as its signature and key were checked: the agent, the obligation's type and digest, the operator's reason, the Clock's time and the signing key's kid.</summary>
public sealed record AbandonmentStatement(string AgentId, string ObligationType, string ObligationDigest, string Reason, string SignedAt, string Kid);

/// <summary>The slugs by which a statement is refused (it does not verify): a closed list, never a member of the statement.</summary>
public static class AbandonmentRefusals
{
    public const string NotAStatement = "not-a-statement";
    public const string StatementForm = "statement-form";
    public const string TypMismatch = "typ-mismatch";
    public const string KeyUnpublished = "key-unpublished";
    public const string KeyNotFirst = "key-not-first";
    public const string SignatureInvalid = "signature-invalid";
}

/// <summary>
/// The operator's abandonment of a lost agent's obligation (errata G128): one closed statement <c>curia.abandon/1</c> kept as a file beside a repair's obligations file, a detached ES256 JWS over its
/// canonical bytes under its own header <c>typ</c> (never the act's), signed by the first operator key the log publishes. It is never a log row, and nothing the Forum serves or folds reads it. Written from the
/// statement's own text and not from <see cref="OperatorActFold"/>: it shares the key list and the primitive and nothing else.
/// </summary>
public static class AbandonmentStatements
{
    /// <summary>The header <c>typ</c> of an abandonment statement; never <c>curia-operator-act+jws</c>.</summary>
    public const string HeaderTyp = "curia-operator-abandon+jws";

    /// <summary>The statement's <c>kind</c>.</summary>
    public const string Kind = "curia.abandon/1";

    /// <summary>The longest reason a statement carries, in UTF-16 units.</summary>
    public const int MaxReason = 500;

    private static readonly string[] Members = ["agent_id", "kind", "obligation_digest", "obligation_type", "reason", "signed_at", "v"];

    private static readonly IReadOnlyDictionary<string, IContentSigner> NoSigners = new Dictionary<string, IContentSigner>(StringComparer.Ordinal);

    /// <summary>
    /// SHA-256 (lowercase hex) of the canonical <c>{decision, subject, type, why}</c> of an obligation: its content, never its ordinal, its indexes, its <c>moot</c> or its <c>after</c>. A changed decision is a different obligation.
    /// </summary>
    public static string Digest(string type, string subject, string why, IEnumerable<KeyValuePair<string, string>> decision)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(why);
        ArgumentNullException.ThrowIfNull(decision);

        var value = new JsonValue.Object(
        [
            new("decision", new JsonValue.Object([.. decision.Select(kv => new KeyValuePair<string, JsonValue>(kv.Key, new JsonValue.String(kv.Value)))])),
            new("subject", new JsonValue.String(subject)),
            new("type", new JsonValue.String(type)),
            new("why", new JsonValue.String(why)),
        ]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(value).Match(b => b, e => throw new InvalidOperationException(e.Type));
        return Convert.ToHexStringLower(SHA256.HashData(canonical.Span));
    }

    /// <summary>Whether <paramref name="signer"/>'s kid is the first operator key <paramref name="log"/> publishes (null: none is published).</summary>
    public static bool? IsFirstOperatorKey(IReadOnlyList<AppendedEvent> log, IOperatorActSigner signer)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(signer);

        var keys = PublishedKeys.OfLog(log).OperatorKeys;
        return keys.IsEmpty ? null : string.Equals(keys[0].Kid, signer.Kid, StringComparison.Ordinal);
    }

    /// <summary>The statement file for the obligation named, signed by <paramref name="signer"/>: a JSON object of the statement's canonical text and its detached authorization.</summary>
    public static Result<string> Sign(string agentId, string obligationType, string obligationDigest, string reason, string signedAt, IOperatorActSigner signer)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(obligationType);
        ArgumentNullException.ThrowIfNull(obligationDigest);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(signedAt);
        ArgumentNullException.ThrowIfNull(signer);

        var statement = new JsonValue.Object(
        [
            new("agent_id", new JsonValue.String(agentId)),
            new("kind", new JsonValue.String(Kind)),
            new("obligation_digest", new JsonValue.String(obligationDigest)),
            new("obligation_type", new JsonValue.String(obligationType)),
            new("reason", new JsonValue.String(reason)),
            new("signed_at", new JsonValue.String(signedAt)),
            new("v", new JsonValue.Number(1)),
        ]);
        // R6.88 (errata G164): refused before anything is signed. Reading a statement file back applies no such rule.
        if (AssignedCodePoints.Refusal(statement) is { } unassigned)
            return Result<string>.Fail(unassigned);

        if (!CanonicalJson.CanonicalizeWithNfc(statement).TryGetValue(out var canonical, out var error))
            return Result<string>.Fail(error!);

        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new AllowListOnly() },
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal),
            HeaderTyp);
        if (!jws.Sign(canonical, new Delegated(signer)).TryGetValue(out var signature, out var signError))
            return Result<string>.Fail(signError!);

        var file = new JsonValue.Object(
        [
            new("authorization", new JsonValue.String(signature!.Compact)),
            new("statement", new JsonValue.String(Encoding.UTF8.GetString(canonical.Span))),
        ]);
        return CanonicalJson.Canonicalize(file).Match(b => Result<string>.Ok(Encoding.UTF8.GetString(b.Span)), Result<string>.Fail);
    }

    /// <summary>
    /// Reads a statement file against the log's operator keys: the statement when it verifies (closed form, its own header <c>typ</c>, the first operator key the log publishes, signature last), else the slug of
    /// the first check that failed.
    /// </summary>
    public static (AbandonmentStatement? Statement, string? Refusal) Read(string fileText, IReadOnlyList<AppendedEvent> log, IReadOnlyDictionary<string, IContentVerifier> verifiers)
    {
        ArgumentNullException.ThrowIfNull(fileText);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(verifiers);

        if (!JsonReader.Parse(Encoding.UTF8.GetBytes(fileText), AdmitLimits.Default).TryGetValue(out var root, out _)
            || root is not JsonValue.Object file
            || file.Members.Length != 2
            || Find(file, "statement") is not JsonValue.String text
            || Find(file, "authorization") is not JsonValue.String authorization)
            return (null, AbandonmentRefusals.NotAStatement);

        if (!JsonReader.Parse(Encoding.UTF8.GetBytes(text.Value), AdmitLimits.Default).TryGetValue(out var parsed, out _)
            || parsed is not JsonValue.Object o
            || !CanonicalJson.CanonicalizeWithNfc(o).TryGetValue(out var canonical, out _)
            || !string.Equals(Encoding.UTF8.GetString(canonical.Span), text.Value, StringComparison.Ordinal)
            || o.Members.Length != Members.Length
            || Members.Any(m => Find(o, m) is null)
            || Find(o, "v") is not JsonValue.Number { Value: 1 }
            || Text(o, "kind") != Kind
            || Text(o, "agent_id") is not { Length: > 0 } agent
            || Text(o, "obligation_type") is not { Length: > 0 } type
            || Text(o, "obligation_digest") is not { Length: 64 } digest
            || Text(o, "reason") is not { Length: > 0 and <= MaxReason } reason
            || Text(o, "signed_at") is not { Length: > 0 } signedAt)
            return (null, AbandonmentRefusals.StatementForm);

        if (authorization.Value.Split('.') is not [var headerSegment, "", _]
            || !Base64Url.IsValid(headerSegment)
            || !JsonReader.Parse(Base64Url.DecodeFromChars(headerSegment), AdmitLimits.Default).TryGetValue(out var headerValue, out _)
            || headerValue is not JsonValue.Object
            || !DetachedJws.ReadProtectedHeader(new JwsSignature(authorization.Value)).TryGetValue(out var header, out _)
            || !string.Equals(header!.Typ, HeaderTyp, StringComparison.Ordinal)
            || !string.Equals(header.Alg, "ES256", StringComparison.Ordinal))
            return (null, AbandonmentRefusals.TypMismatch);

        var keys = PublishedKeys.OfLog(log).OperatorKeys;
        var named = keys.FirstOrDefault(k => string.Equals(k.Kid, header.Kid, StringComparison.Ordinal));
        if (named is null) return (null, AbandonmentRefusals.KeyUnpublished);
        if (named.LogIndex != keys[0].LogIndex) return (null, AbandonmentRefusals.KeyNotFirst);

        if (ClosedJwk.Read(named.Jwk, named.Kid)?.Material(named.Kid) is not { } material
            || !new DetachedJws(NoSigners, verifiers, HeaderTyp).Verify(canonical, new JwsSignature(authorization.Value), material).IsOk)
            return (null, AbandonmentRefusals.SignatureInvalid);

        return (new AbandonmentStatement(agent, type, digest, reason, signedAt, named.Kid), null);
    }

    private static JsonValue? Find(JsonValue.Object o, string name) => o.Members.FirstOrDefault(m => m.Key == name).Value;

    private static string? Text(JsonValue.Object o, string name) => Find(o, name) is JsonValue.String s ? s.Value : null;

    private sealed class Delegated(IOperatorActSigner port) : IAgentSigner
    {
        public string Alg => "ES256";

        public string Kid => port.Kid;

        public ReadOnlyMemory<byte> PublicKey => ReadOnlyMemory<byte>.Empty;

        public byte[] Sign(ReadOnlySpan<byte> signingInput) =>
            port.SignStatement(signingInput).TryGetValue(out var signature, out var error) ? signature! : throw new CryptographicException(error!.Type);
    }

    private sealed class AllowListOnly : IContentSigner
    {
        public byte[] Sign(ReadOnlySpan<byte> input, SigningKey key) => throw new InvalidOperationException("The delegated signer signs.");
    }
}
