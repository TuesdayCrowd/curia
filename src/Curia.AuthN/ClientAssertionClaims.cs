using System.Text.Json;
using Curia.AuthN.Jwt;
using Curia.Canon.Jws;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.AuthN;

/// <summary>Appendix C.1's client assertion claim set (RFC 7523 private_key_jwt).
/// <c>aud</c> is a single string here (the token endpoint URL), not the array
/// <see cref="AccessTokenClaims.Aud"/> allows -- Appendix C.1's example and R5.1's "the assertion
/// SHALL specify the token endpoint as aud" both describe one URL, not a set.</summary>
public sealed record ClientAssertionClaims(
    string Iss,
    string Sub,
    string Aud,
    DateTimeOffset Iat,
    DateTimeOffset Exp,
    Jti Jti)
{
    /// <summary>The assertion header's <c>kid</c>, set by the validator once the key resolved (R5.22 puts it in the token).</summary>
    public string Kid { get; init; } = "";

    /// <summary>
    /// The key the Registrar's key store holds for the agent and <see cref="Kid"/> and the assertion verified under, set by the
    /// validator with <see cref="Kid"/>. It is <b>not yet bound by the log</b> (R5.25): the token endpoint binds it afterwards,
    /// once both <c>jti</c>s are consumed. Null only on a claim set the validator did not make.
    /// </summary>
    public PublicKeyMaterial? Key { get; init; }

    /// <summary>
    /// The payload's <c>cnf.jkt</c> (R5.29, errata G158): the thumbprint of the DPoP key the signer says this assertion is for. Null when <c>cnf</c> is absent or no object, or <c>jkt</c> is absent
    /// or no string; the validator refuses that, and any value but the proof key's thumbprint.
    /// </summary>
    public string? ConfirmationThumbprint { get; init; }

    internal static Result<ClientAssertionClaims> Parse(JsonElement root)
    {
        if (!NumericDate.ReadRequired(root, "iat").TryGetValue(out var iat, out var iatError))
            return Result<ClientAssertionClaims>.Fail(iatError!);

        if (!NumericDate.ReadRequired(root, "exp").TryGetValue(out var exp, out var expError))
            return Result<ClientAssertionClaims>.Fail(expError!);

        // R11.33 (errata G17): the replay cache is asked about this jti, and an absent, blank,
        // NUL-holding or overlong one threw there, at the token endpoint. R11.34 (errata G18): it
        // reaches the cache only as a Jti.
        if (!Jti.Parse(CompactJws.ReadString(root, "jti")).TryGetValue(out var jti, out var jtiError))
            return Result<ClientAssertionClaims>.Fail(CompactJws.AsMalformed(jtiError!, "jti", Jti.MaxUtf8Bytes));

        return Result<ClientAssertionClaims>.Ok(new ClientAssertionClaims(
            Iss: CompactJws.ReadString(root, "iss"),
            Sub: CompactJws.ReadString(root, "sub"),
            Aud: CompactJws.ReadString(root, "aud"),
            Iat: iat,
            Exp: exp,
            Jti: jti!)
        {
            ConfirmationThumbprint = ReadConfirmation(root),
        });
    }

    /// <summary>Reads <c>cnf.jkt</c> and nothing else of <c>cnf</c>, the string through the guarded reader. The kind is asked first, so an absent <c>jkt</c> and an empty one stay two answers.</summary>
    private static string? ReadConfirmation(JsonElement root) =>
        root.TryGetProperty("cnf", out var cnf) && cnf.ValueKind == JsonValueKind.Object
            && cnf.TryGetProperty("jkt", out var jkt) && jkt.ValueKind == JsonValueKind.String
            ? CompactJws.ReadString(cnf, "jkt")
            : null;
}
