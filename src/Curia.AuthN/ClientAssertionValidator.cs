using Curia.AuthN.Jwt;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.AuthN;

/// <summary>
/// The client-assertion half of R5.13's "one module": RFC 7523 private_key_jwt validation for
/// the token endpoint (Figure 5, step 3: "resolve agent JWKS by iss, verify sig, aud, exp,
/// jti"), built from the same <see cref="CompactJws"/> core <see cref="AccessTokenValidator"/>
/// uses -- pin the algorithm before any signature work, resolve the key without ever fetching a
/// URL from the token, verify, then validate claims -- so a bug fixed in one artifact type's
/// parsing or algorithm-pinning is fixed in both, which is the entire point of R5.13 rather than
/// an accident of shared file layout.
///
/// One deliberate divergence from that shared shape: resolving the agent's key here is not just
/// "look up this kid" the way <see cref="AccessTokenValidator"/>'s issuer-JWKS resolve is --
/// errata A12/R6.31 requires that an agent key's validity be evaluated at <c>server_ts</c>, so
/// <see cref="Ports.IAgentKeyResolver.ResolveAsync"/> takes that instant as a parameter, not an
/// afterthought. That is why the clock is read here, ahead of resolution -- earlier than
/// <see cref="AccessTokenValidator"/> reads it for its own (timestamp-independent) resolve --
/// rather than later alongside the other claim-freshness checks. It does not change R5.9's
/// ordering: the algorithm is still pinned, and <c>typ</c> still checked, before either the clock
/// is read or any signature work happens.
///
/// The key this validator resolves is the key store's and nothing more (R5.25, errata G72): it verifies the
/// signature under that key, checks the claims, consumes the assertion's <c>jti</c> and returns the key it
/// verified under in <see cref="ClientAssertionClaims.Key"/>. Whether the event log binds that key (R4.35) is
/// the token endpoint's question, asked after this method returns and after the proof's <c>jti</c> is consumed
/// too, so a request whose assertion does not verify makes no read of the log.
///
/// Deliberately excludes Phase 4 (DPoP proof of possession) and Phases 5-6: a client assertion
/// authenticates the token *request*, not a resource-server call, so it carries no DPoP proof
/// and there is no live agent/owner state or PDP decision at the token endpoint's assertion-
/// verification step (issuance-time PDP consultation, R5.5, is a separate Issuer concern, not
/// part of this artifact's own validity).
/// </summary>
public static class ClientAssertionValidator
{
    public static async Task<Result<ClientAssertionClaims>> ValidateAsync(
        string? assertion,
        ClientAssertionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!CompactJws.Split(assertion).TryGetValue(out var parts, out var splitError))
            return Result<ClientAssertionClaims>.Fail(splitError!);

        if (!CompactJws.DecodeHeader(parts).TryGetValue(out var header, out var headerError))
            return Result<ClientAssertionClaims>.Fail(headerError!);

        // R5.9's principle applied to this artifact type too: pin alg before any signature work,
        // and before resolving a key or reading typ.
        if (!AuthNConstants.AllowedAlgorithms.Contains(header.Alg))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AlgNotAllowed(header.Alg));

        // Appendix C.1's header example: {"typ": "JWT"} -- RFC 7523 client assertions use the
        // ordinary JWT type, not a Forum-specific one the way the access token's "at+jwt" is.
        if (header.Typ != "JWT")
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.TypMismatch("JWT", header.Typ));

        // Detail text only. The token endpoint serves only RFC 6749's error code and a constant description (OAuthRefusal: fixed per code,
        // except invalid_request's form-check texts; UnreadableRequests: the status title), and OAuthRefusal logs a 4xx's code and slug only,
        // so no Title, Type or Detail reaches a caller; even so, a caller's unparsable client_id is not echoed into one.
        var subjectText = context.ExpectedSubject.TryGetValue(out var parsedSubject, out _) ? parsedSubject!.Value : "(client_id is no agent id)";

        // R11.33 (errata G17): CompactJws.ReadString makes an absent or non-string kid "", and the
        // key store refuses a blank one by throwing, so the token endpoint answered 500 to anyone
        // before any signature was checked. A kid no store can be asked about is malformed here; the
        // store keeps its own guard, as a bug signal rather than a request path. R11.34 (errata
        // G18): the kid reaches the store only as a Kid. One no store could hold because it is longer
        // than any enrolled kid is answered as a kid the store does not hold, which is what the store
        // answered it before (spec section 4.7); every other refusal keeps R11.33's text.
        var kidParse = Kid.Parse(header.Kid);
        if (!kidParse.TryGetValue(out var kid, out var kidError))
        {
            return Result<ClientAssertionClaims>.Fail(string.Equals(kidError!.Type, StorableText.TooLongType, StringComparison.Ordinal)
                ? AuthNErrors.KeyNotRegistered(subjectText, header.Kid)
                : CompactJws.AsMalformed(kidError, "kid", null));
        }

        // R11.34 (errata G18): client_id reaches the key resolver only as an AgentId. The host parsed it where it read the request, and a refusal is answered here, at the step where the store first used the value, after alg, typ and kid, exactly as the store answered it before the rule existed: no key registered to that agent (spec section 4.7).
        if (!context.ExpectedSubject.TryGetValue(out var expectedSubject, out _))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.KeyNotRegistered(subjectText, kid!.Value));

        // R6.31/A12: an agent key's validity is evaluated at server_ts, never at submission time
        // and never at the assertion's own iat -- so the governing instant has to exist before
        // resolution can even be attempted. Reading it here, immediately after the alg/typ pins
        // and before resolving anything, is what makes IAgentKeyResolver's signature satisfiable:
        // there is no later point in this method where "resolve, then separately check validity"
        // could be reintroduced, because resolution itself already requires the instant.
        var serverTimestamp = ServerTimestamp.At(context.Clock.GetUtcNow());
        var now = serverTimestamp.Value;

        // R5.20 (errata G15): the key is resolved for the agent the request names as its client, by
        // that agent and the kid together, never by the kid alone. A signature shows its signer holds
        // some registered key, and only the store knows whose, so a key registered to another agent is
        // refused here exactly as a kid registered to none is. R5.10's principle holds as well: this
        // call passes an agent identifier, the kid and server_ts, never a URL.
        // R5.25 (errata G72): this resolve is the store's lookup and reads no log. The log's binding of
        // the key (R4.35) is the token endpoint's, after this method has verified the signature and
        // consumed the jti.
        var keyResult = await context.AgentKeyResolver.ResolveAsync(expectedSubject!, kid!, serverTimestamp, cancellationToken).ConfigureAwait(false);
        if (!keyResult.TryGetValue(out var key, out var keyError))
            return Result<ClientAssertionClaims>.Fail(keyError!);

        // R5.21 (errata G16): the verifier is chosen by the header's alg, so the header must name the
        // resolved key's own algorithm. Without this, a header naming the other algorithm handed an
        // agent's key to a verifier it is not a key of, and the refusal read as a bad signature.
        if (!string.Equals(header.Alg, key!.Alg, StringComparison.Ordinal))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AlgKeyMismatch(header.Alg, key.Alg));

        if (!context.VerifiersByAlg.TryGetValue(header.Alg, out var verifier))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AlgNotAllowed(header.Alg));

        if (!CompactJws.VerifySignature(parts, verifier, key))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.SignatureInvalid());

        if (!CompactJws.ParsePayload(parts, ClientAssertionClaims.Parse).TryGetValue(out var claims, out var claimsError))
            return Result<ClientAssertionClaims>.Fail(claimsError!);

        // RFC 7523 §3: both iss and sub MUST carry the client's own identifier for this profile.
        if (claims.Iss != claims.Sub)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.IssuerSubjectMismatch());

        // R5.20's other half: the token goes only to the agent the key was resolved for, so sub must
        // name that agent too.
        if (claims.Sub != expectedSubject!.Value)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.SubjectMismatch());

        // R5.1: "The issuer SHALL reject assertions whose aud does not exactly match its own
        // token endpoint URL."
        if (claims.Aud != context.TokenEndpoint)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AudienceMismatch());

        // now/serverTimestamp were already read above, ahead of key resolution -- reused here
        // rather than re-read, so every check in this method judges the request against the
        // exact same instant.
        if (now >= claims.Exp)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.Expired());

        if (claims.Iat > now + AuthNConstants.MaxSkew)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.IssuedInFuture());

        // R5.1: "The client assertion SHALL have a lifetime <= 60 seconds."
        if (claims.Exp - claims.Iat > AuthNConstants.MaxClientAssertionTtl)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.TtlExceeded());

        // R5.29 (errata G158): the assertion names the key of the DPoP proof on this request. Judged after the signature, so only the agent's own assertion is told which check refused it, and
        // before the jti is consumed, so a refusal spends nothing. The thumbprint is the proof validator's, never the assertion's.
        if (claims.ConfirmationThumbprint is not { } named)
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AssertionConfirmationMissing());
        if (!string.Equals(named, context.ProofThumbprint, StringComparison.Ordinal))
            return Result<ClientAssertionClaims>.Fail(AuthNErrors.AssertionConfirmationMismatch());

        // R5.14: the jti replay cache is shared with DPoP proofs (same IReplayCache instance,
        // wired by the caller) -- this is that requirement's other half.
        var expiresAt = claims.Exp + AuthNConstants.MaxSkew;
        var insertResult = await context.ReplayCache
            .TryInsertAsync(claims.Jti, expiresAt, cancellationToken)
            .ConfigureAwait(false);
        if (!insertResult.TryGetValue(out var inserted, out var insertError))
            return Result<ClientAssertionClaims>.Fail(insertError!);

        return inserted
            ? Result<ClientAssertionClaims>.Ok(claims with { Kid = kid!.Value, Key = key })
            : Result<ClientAssertionClaims>.Fail(AuthNErrors.Replay());
    }
}
