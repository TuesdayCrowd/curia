using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Api.Adapters;
using Curia.Application.Credentials;
using Curia.Application.Reads;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.AuthN;
using Curia.AuthN.Dpop;
using Curia.AuthN.Jwt;
using Curia.AuthN.Ports;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.Domain.Authorization;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Api.Issuer;

/// <summary>
/// §5's token endpoint. <c>private_key_jwt</c> authenticates the client; a DPoP proof names the key
/// the resulting token is bound to.
///
/// <para><b>Why both, and why neither alone would do.</b> The client assertion proves the agent
/// holds its registered private key -- that is authentication. The DPoP proof names a (possibly
/// different) key the client will prove possession of on every subsequent request -- that is
/// sender constraint. Without the assertion anyone could ask for a token; without the proof the
/// token would be a bearer credential, and R5's whole point is that a captured token is useless. The two are
/// bound to each other: the assertion names the proof's key in <c>cnf.jkt</c> (R5.29, errata G158), so an
/// assertion held without that key obtains no token.</para>
/// </summary>
public static class TokenEndpoint
{
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Tokens and key sets carry no agent-authored content; classified so R14.9's gate
        // reaches them and reports them, rather than never hearing of them.
        app.MapPost("/oauth/token", IssueAsync).Serves(ServedContent.None);
        app.MapGet("/oauth/jwks", (TokenIssuer issuer) => Results.Ok(issuer.Jwks())).Serves(ServedContent.None);

        // RFC 8414. A client that must be told its issuer's URLs out of band is a client that will
        // be told them wrongly.
        app.MapGet("/.well-known/oauth-authorization-server", (TokenIssuer issuer) => Results.Ok(new JsonObject
        {
            ["issuer"] = issuer.Issuer,
            ["token_endpoint"] = issuer.Issuer + "/oauth/token",
            ["jwks_uri"] = issuer.Issuer + "/oauth/jwks",
            ["token_endpoint_auth_methods_supported"] = new JsonArray("private_key_jwt"),
            ["dpop_signing_alg_values_supported"] = new JsonArray("ES256", "EdDSA"),
            ["grant_types_supported"] = new JsonArray("client_credentials"),
        })).Serves(ServedContent.None);
    }

    private static async Task<IResult> IssueAsync(
        HttpRequest http,
        PublicOrigin origin,
        TokenIssuer issuer,
        IAgentKeyResolver agentKeys,
        LogBoundKeys keys,
        IReplayCache replayCache,
        IReadOnlyDictionary<string, IContentVerifier> verifiers,
        IPositionedEventReader events,
        LifecycleVerifier lifecycle,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // A body that is not a form, a form value holding U+0000 percent-encoded, which the form
        // reader refuses with InvalidDataException, and a multipart form cut off before its closing
        // boundary, on which it throws IOException, each answered 500 to a caller holding no
        // credential (register D25's sweep; R11.33, errata G17). Each is a request this endpoint
        // cannot read: RFC 6749 §5.2's invalid_request. Multipart stays readable: a token request
        // may be one, and R5.20's refusal of a NUL identifier is tested through one. A charset the
        // platform will not decode (UTF-7 and its aliases; SYSLIB0001), declared on the form or on
        // any multipart part, throws NotSupportedException from MediaTypeHeaderValue.Encoding inside
        // the form reader, and answered 500 to anyone too (the stage's final gate, second round).
        // JsonCharset exempts /oauth, so this catch is the only refusal.
        if (!http.HasFormContentType)
            return new OAuthRefusal("invalid_request", "The request body is not a form this endpoint can read", null);

        IFormCollection form;
        try
        {
            form = await http.ReadFormAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return new OAuthRefusal("invalid_request", "The request body is not a form this endpoint can read", null);
        }
        // BadHttpRequestException is an IOException. One the host or the body bound (errata G84) throws is the body's own refusal (413, 408, 400 by what the host chose), answered once by
        // UseBodyBound and UseUnreadableRequests in RFC 6749's shape; caught here it would be a 400 that names a malformed form for a body that was too large.
        catch (IOException e) when (e is not BadHttpRequestException)
        {
            return new OAuthRefusal("invalid_request", "The request body is not a form this endpoint can read", null);
        }
        catch (NotSupportedException)
        {
            return new OAuthRefusal("invalid_request", "The request body is not a form this endpoint can read", null);
        }

        var assertion = form["client_assertion"].ToString();
        var assertionType = form["client_assertion_type"].ToString();
        var clientId = form["client_id"].ToString();
        var scope = form["scope"].ToString();

        if (assertionType != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer")
            return new OAuthRefusal("invalid_request", "client_assertion_type must be jwt-bearer", null);

        if (string.IsNullOrWhiteSpace(assertion) || string.IsNullOrWhiteSpace(clientId))
            return new OAuthRefusal("invalid_request", "client_assertion and client_id are required", null);

        // The DPoP proof on the token request names the key the token will be bound to (RFC 9449
        // §5). Required here, not optional: a token issued without one would be a bearer token, and
        // there would be no later point at which it could acquire a binding.
        var proof = http.Headers["DPoP"].ToString();
        if (string.IsNullOrWhiteSpace(proof))
            return new OAuthRefusal("invalid_dpop_proof", OAuthRefusal.ProofNotAccepted, null);

        var proofResult = DpopProofValidator.Validate(proof, new DpopExpectation("POST", origin.UrlOf(http), null, null), verifiers, clock.GetUtcNow());
        if (!proofResult.TryGetValue(out var validatedProof, out var proofError))
            return new OAuthRefusal("invalid_dpop_proof", OAuthRefusal.ProofNotAccepted, proofError);

        // R5.20 (errata G15): the assertion's key is resolved for client_id, and its sub must name it.
        var expectedSubject = AgentId.Parse(clientId, "client_id");
        var context = new ClientAssertionValidationContext(
            origin.UrlOf(http),
            ExpectedSubject: expectedSubject,
            agentKeys,
            replayCache,
            verifiers,
            clock,
            ProofThumbprint: validatedProof!.Thumbprint);

        var validated = await ClientAssertionValidator
            .ValidateAsync(assertion, context, cancellationToken)
            .ConfigureAwait(false);

        // The validator verifies under the key the Registrar's key store holds and reads no log
        // (R5.25, errata G72), so its failure is an assertion's: a bad signature, a bad claim, a key
        // the store does not hold, a replayed jti. A fault of the key store is a fault of a store the
        // Forum owns, answered as RFC 6749's temporarily_unavailable (R5.23, errata G52) and never
        // invalid_client. server_error stays the Forum's own fault (below), not a store's.
        if (!validated.TryGetValue(out var claims, out var error))
            return RefuseAssertion(error!);

        var consumed = await DpopProofValidator.ConsumeAsync(validatedProof!, replayCache, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (!consumed.TryGetValue(out _, out var consumeError))
            return new OAuthRefusal("invalid_dpop_proof", OAuthRefusal.ProofNotAccepted, consumeError);

        // Both jtis are spent before the log is read (R5.23 (rev.), R5.25): the assertion has verified,
        // so its use is the caller's, and a log that then cannot be read costs the caller both
        // credentials and answers 503. Only now is the key the store holds bound by the log (R4.35):
        // one whole-log read of the identity's stream, the first the request makes. A log that could not
        // be read decides nothing about the key, and is answered temporarily_unavailable, not
        // invalid_client. IssueAsync catches nothing: a thrown store fault is the middleware's 503.
        // The validator refuses an assertion whose client_id is no AgentId, and one whose sub is not
        // client_id, so the subject here is the parsed client_id (R11.34, errata G18).
        if (!expectedSubject.TryGetValue(out var subject, out _))
            return new OAuthRefusal("invalid_client", OAuthRefusal.ClientNotAuthenticated, null);

        // A value the validator already parsed; unreachable as a failure.
        if (!Kid.Parse(claims!.Kid).TryGetValue(out var kid, out _))
            return new OAuthRefusal("invalid_client", OAuthRefusal.ClientNotAuthenticated, null);

        // The validator sets the key with the kid; a claim set without one is the Forum's own fault,
        // never a token (unreachable, and no probe reaches it).
        if (claims.Key is null)
            return new OAuthRefusal("server_error", OAuthRefusal.CouldNotIssue, null);

        // One read set, in one snapshot, for a request whose assertion verified (R5.28, errata G87, R11.113): the identity's stream, the published keys, its posts and what bears on them. The key's
        // binding, the credential's status and the agent's standing are all decided from it, so the two cannot straddle an append and decide on two states (register item 314: two whole reads before).
        // A fault of the log is thrown (R11.71) and answered temporarily_unavailable by the middleware, the answer a failed read had.
        AgentRead read;
        try
        {
            // The stamped tier needs no budget window: the bound is the instant itself, so no window row is read (errata G94).
            read = await AgentRead.ReadAsync(events, lifecycle, subject!, AgentReadOptions.PostureOnly, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }
        catch (LogUnreadableException e) when (e.Refusal is { } refused)
        {
            // A reader that answers with a refusal and not a fault: answered as a failed read always was, and logged under the reader's own error.
            return new OAuthRefusal("temporarily_unavailable", OAuthRefusal.StoreUnavailable, refused);
        }

        var bound = LogBoundKeys.RequireBound(read, kid!, claims.Key);
        if (!bound.TryGetValue(out _, out var bindError))
            return RefuseAssertion(bindError!);

        // The owner and the flags that stand are those of the operator acts the Forum honours (errata G70, R4.43, R6.67), from the one read.
        if (read.Standing is null)
            return new OAuthRefusal("invalid_client", OAuthRefusal.ClientNotAuthenticated, null);

        // R4.56: no token is issued to a suspended agent. After the key is found bound and live, so only who has proved one is told; a history that does not project refuses, and is never "not suspended".
        if (!AgentSuspension.Of(read.Verified, subject!).TryGetValue(out var suspended, out var suspensionError))
            return new OAuthRefusal("server_error", OAuthRefusal.CouldNotIssue, suspensionError);

        if (suspended)
            return new OAuthRefusal("invalid_client", SuspendedProblem.TokenDescription, SuspendedProblem.Error());

        // The tier is stamped for observability only; R7.7 forbids relying on a token claim, and
        // the resource server recomputes from live posture on every request. Recomputing it here
        // too would suggest the token's copy mattered.
        //
        // It is computed from the same fold rather than from a stub posture, which is a change from
        // the directory this replaced: that one passed cleanQuestions: 0 because it had no view of
        // the post log, so the stamped tier was wrong for every agent above T0. An observability
        // field that is reliably wrong is worse than one that is absent. The verified-findings arm
        // is not read (the claim is for observability, and the signals on a finding are not the caller's rows).
        var posture = read.Posture;
        if (!posture.TryGetValue(out var facts, out var postureError))
            return new OAuthRefusal("server_error", OAuthRefusal.CouldNotIssue, postureError);

        var tier = TierPolicy.Evaluate(facts!, clock.GetUtcNow());

        var token = issuer.Mint(
            claims.Sub,
            validatedProof!.Thumbprint,
            owner: claims.Sub,
            tier: tier.Tier.ToString(),
            scope: string.IsNullOrWhiteSpace(scope) ? "question:create answer:create" : scope,
            assertionKid: claims.Kid);

        return Results.Ok(new
        {
            access_token = token.AccessToken,
            token_type = token.TokenType,
            expires_in = token.ExpiresInSeconds,
            scope = token.Scope,
        });
    }

    /// <summary>
    /// A refusal of the assertion, whether the validator's or the binding's, written once: a log or key store
    /// that could not be read is RFC 6749's <c>temporarily_unavailable</c> (R5.23, errata G52), everything else
    /// <c>invalid_client</c>. The error is the logged detail and reaches no caller; a <c>cnf.jkt</c> that is absent or
    /// another key's has its own fixed description (R5.29, errata G158).
    /// </summary>
    private static OAuthRefusal RefuseAssertion(Error error) => error.Type switch
    {
        LogBoundKeys.LogUnreadableType => new OAuthRefusal("temporarily_unavailable", OAuthRefusal.StoreUnavailable, error),
        AuthNErrors.AssertionConfirmationMissingType or AuthNErrors.AssertionConfirmationMismatchType =>
            new OAuthRefusal("invalid_client", OAuthRefusal.AssertionNamesNoProofKey, error),
        _ => new OAuthRefusal("invalid_client", OAuthRefusal.ClientNotAuthenticated, error),
    };
}
