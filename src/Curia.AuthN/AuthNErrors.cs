using Curia.Domain.Primitives;

namespace Curia.AuthN;

/// <summary>
/// RFC 9457 problem-type slugs for Stage C, mirroring <c>Curia.Canon.Jws.JwsErrors</c>' and
/// <c>Curia.Domain.DomainErrors</c>' one-factory-per-condition shape. R5.12 requires that the
/// response an untrusted caller actually sees collapse these to a coarse category ("401") without
/// naming which check failed; that collapsing is a serving-boundary (Api/Gateway) concern outside
/// Stage C. What lives here is the specific, internally-logged reason -- the thing R5.12 also
/// requires ("SHALL log the specific reason internally") and the thing this module's own test
/// suite asserts on to prove *which* phase rejected a given input.
/// </summary>
public static class AuthNErrors
{
    public static Error MissingAuthorization() => new(
        "curia/authn/missing-authorization", "No bearer or DPoP-scheme Authorization header present");

    public static Error Malformed(string detail) => new(
        "curia/authn/malformed", "Malformed token", detail);

    public static Error AlgNotAllowed(string alg) => new(
        "curia/authn/alg-not-allowed", "Algorithm not in the allow-list", alg);

    public static Error TypMismatch(string expected, string actual) => new(
        "curia/authn/typ-mismatch", $"Expected typ '{expected}'", actual);

    /// <summary>
    /// The answer a key store gives a <c>kid</c> it holds no key under for an agent, byte-identical
    /// to <c>Curia.Application</c>'s <c>AuthorKeyErrors.NotRegisteredToAgent</c>, which this assembly
    /// cannot reference (CS-5). R11.34 (errata G18): a <c>kid</c> no store could hold, refused before
    /// any store is asked, is answered exactly as one the store does not hold (spec section 4.7).
    /// </summary>
    public static Error KeyNotRegistered(string agentId, string kid) => new(
        "curia/keys/not-registered-to-agent",
        "No key with that identifier is registered to that agent",
        $"agent={agentId} kid={kid}");

    /// <summary>R5.22: the token carries no usable <c>curia_akid</c>, so no key can be read as live for it.</summary>
    public static Error TokenNamesNoKey() => new(
        "curia/authn/token-names-no-key", "The token names no assertion key");

    /// <summary>R5.22: the key the token was issued on is no longer live. Names no key.</summary>
    public static Error TokenKeyNotLive() => new(
        "curia/authn/token-key-not-live", "The key this token was issued on is no longer live");

    public static Error KidNotFound(string kid) => new(
        "curia/authn/kid-not-found", "kid not found in the configured JWKS", kid);

    /// <summary>
    /// Errata A12/R6.31, at the port boundary: the <c>kid</c> exists in the agent's key history
    /// but was not valid at <paramref name="at"/> -- the governing <c>server_ts</c>, never
    /// submission time and never the envelope's own <c>created_at</c>. Distinct from
    /// <see cref="KidNotFound"/> so a caller (or a test) can tell "this kid was never registered"
    /// apart from "this kid was registered, but not at this instant" -- the same split
    /// <c>Curia.Domain.Keys.KeyErrors</c> makes between <c>KeyNotFound</c> and
    /// <c>KeyNotValidAt</c> for <c>AgentKeySet.ValidateAt</c>, mirrored here because
    /// <c>Curia.AuthN</c> cannot reference that type directly (CS-5).
    /// </summary>
    public static Error KeyNotValidAtServerTimestamp(string kid, ServerTimestamp at) => new(
        "curia/authn/key-not-valid-at-server-ts",
        "The resolved key was not valid for this agent at server_ts (R6.31); validity is never evaluated at created_at or submission time",
        $"kid={kid} server_ts={at}");

    /// <summary>
    /// R5.21 (errata G16): the header's <c>alg</c> is not the algorithm of the key the signature is to
    /// be verified under -- the resolved agent key for a client assertion, the embedded <c>jwk</c> for
    /// a DPoP proof. Names both algorithms and nothing else.
    /// </summary>
    public static Error AlgKeyMismatch(string headerAlg, string keyAlg) => new(
        "curia/authn/alg-key-mismatch", "The header names another algorithm than its key", $"header={headerAlg} key={keyAlg}");

    public static Error SignatureInvalid() => new(
        "curia/authn/signature-invalid", "Signature does not verify");

    public static Error IssuerMismatch() => new(
        "curia/authn/issuer-mismatch", "iss does not match the configured issuer");

    public static Error AudienceMismatch() => new(
        "curia/authn/audience-mismatch", "aud does not contain the expected audience");

    public static Error ClientIdMismatch() => new(
        "curia/authn/client-id-mismatch", "client_id does not match sub (Table 8 consistency check)");

    public static Error SubjectMismatch() => new(
        "curia/authn/subject-mismatch", "sub does not match the agent the key resolver was scoped for");

    public static Error IssuerSubjectMismatch() => new(
        "curia/authn/issuer-subject-mismatch", "Client assertion iss must equal sub (RFC 7523 §3)");

    /// <summary>The type of <see cref="AssertionConfirmationMissing"/>.</summary>
    public const string AssertionConfirmationMissingType = "curia/authn/assertion-cnf-missing";

    /// <summary>The type of <see cref="AssertionConfirmationMismatch"/>.</summary>
    public const string AssertionConfirmationMismatchType = "curia/authn/assertion-cnf-mismatch";

    /// <summary>R5.29 (errata G158): the client assertion names no DPoP key.</summary>
    public static Error AssertionConfirmationMissing() => new(
        AssertionConfirmationMissingType, "The client assertion carries no cnf.jkt");

    /// <summary>R5.29 (errata G158): the client assertion names another key than the DPoP proof's.</summary>
    public static Error AssertionConfirmationMismatch() => new(
        AssertionConfirmationMismatchType, "The client assertion's cnf.jkt is not the DPoP proof key's thumbprint");

    public static Error Expired() => new(
        "curia/authn/expired", "Token has expired");

    public static Error IssuedInFuture() => new(
        "curia/authn/issued-in-future", "iat is beyond the permitted clock skew");

    public static Error NotYetValid() => new(
        "curia/authn/not-yet-valid", "nbf is beyond the permitted clock skew");

    public static Error TtlExceeded() => new(
        "curia/authn/ttl-exceeded", "exp - iat exceeds the maximum permitted lifetime");

    public static Error MissingDpopProof() => new(
        "curia/authn/missing-dpop-proof", "No DPoP proof header present (R5.11: unbound tokens are never accepted)");

    public static Error MalformedJwk(string detail) => new(
        "curia/authn/malformed-jwk", "Malformed jwk header parameter", detail);

    public static Error BindingMismatch() => new(
        "curia/authn/binding-mismatch", "DPoP proof key thumbprint does not match cnf.jkt");

    public static Error MethodMismatch() => new(
        "curia/authn/method-mismatch", "DPoP proof htm does not match the request method");

    public static Error UrlMismatch() => new(
        "curia/authn/url-mismatch", "DPoP proof htu does not match the request URL");

    public static Error ProofWindowExceeded() => new(
        "curia/authn/proof-window-exceeded", "DPoP proof iat is outside the permitted freshness window");

    public static Error AthMismatch() => new(
        "curia/authn/ath-mismatch", "DPoP proof ath does not match the access token");

    public static Error NonceMissing() => new(
        "curia/authn/nonce-missing", "DPoP proof carries no nonce (R5.19 requires one on this path)");

    public static Error NonceStale() => new(
        "curia/authn/nonce-stale", "DPoP proof nonce is not the currently issued value");

    public static Error Replay() => new(
        "curia/authn/replay", "jti has already been used");
}
