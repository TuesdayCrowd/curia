using System.Diagnostics.CodeAnalysis;
using Curia.AuthN.Dpop;
using Curia.AuthN.Tests.InMemory;
using Curia.AuthN.Tests.Support;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.AuthN.Tests;

/// <summary>
/// R5.29 (errata G158) at the validator: the assertion's <c>cnf.jkt</c> names the key of the DPoP proof on the same request, judged after the signature and before the <c>jti</c> is consumed.
/// Every key here is the test's own; a refusal is shown by an assertion naming another of the test's keys than the one the proof thumbprint is of.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AssertionBindingTests
{
    private const string Missing = "curia/authn/assertion-cnf-missing";

    private const string Mismatch = "curia/authn/assertion-cnf-mismatch";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, object> Cnf(object? jkt) => new() { ["jkt"] = jkt! };

    private static async Task<string> RefusedAsync(ClientAssertionScenario scenario, Dictionary<string, object?> payload)
    {
        var result = await ClientAssertionValidator.ValidateAsync(scenario.SignValid(payload: payload), scenario.Context, Ct).ConfigureAwait(true);
        Assert.False(result.TryGetValue(out _, out var error), "the assertion was accepted");
        return error!.Type;
    }

    [Fact]
    public async Task R5_29_AB1_AnAssertionNamingAnotherKeyThanTheProofsIsRefused()
    {
        var scenario = new ClientAssertionScenario();
        var another = TestKeys.Es256("another-proof-key");
        Assert.Equal(Mismatch, await RefusedAsync(scenario, scenario.ValidPayload().WithClaim("cnf", Cnf(another.Thumbprint))));
    }

    [Theory]
    [InlineData("upper")]
    [InlineData("swapped")]
    [InlineData("prefix")]
    [InlineData("extended")]
    [InlineData("padded")]
    public async Task R5_29_AB1_TheComparisonIsOrdinalAndWhole(string spelling)
    {
        var scenario = new ClientAssertionScenario();
        var right = scenario.ProofKey.Thumbprint;
        var wrong = spelling switch
        {
            "upper" => right.ToUpperInvariant(),
            "swapped" => string.Concat(right.Select(c => char.IsUpper(c) ? char.ToLower(c, System.Globalization.CultureInfo.InvariantCulture) : char.ToUpperInvariant(c))),
            "prefix" => right[..^1],
            "extended" => right + "A",
            _ => right + "=",
        };
        Assert.NotEqual(right, wrong);
        Assert.Equal(Mismatch, await RefusedAsync(scenario, scenario.ValidPayload().WithClaim("cnf", Cnf(wrong))));
    }

    [Theory]
    [InlineData("no cnf", Missing)]
    [InlineData("cnf a string", Missing)]
    [InlineData("cnf an array", Missing)]
    [InlineData("cnf null", Missing)]
    [InlineData("cnf a number", Missing)]
    [InlineData("no jkt", Missing)]
    [InlineData("jkt a number", Missing)]
    [InlineData("jkt an object", Missing)]
    [InlineData("jkt an array", Missing)]
    [InlineData("jkt null", Missing)]
    [InlineData("jkt empty", Mismatch)]
    public async Task R5_29_AB2_AnAbsentOrMisshapenConfirmationIsRefused(string shape, string slug)
    {
        var scenario = new ClientAssertionScenario();
        var right = scenario.ProofKey.Thumbprint;
        var payload = scenario.ValidPayload();
        payload = shape switch
        {
            "no cnf" => payload.WithoutClaim("cnf"),
            "cnf a string" => payload.WithClaim("cnf", right),
            "cnf an array" => payload.WithClaim("cnf", new[] { right }),
            "cnf null" => payload.WithClaim("cnf", null),
            "cnf a number" => payload.WithClaim("cnf", 1),
            "no jkt" => payload.WithClaim("cnf", new Dictionary<string, object> { ["jwk"] = right }),
            "jkt a number" => payload.WithClaim("cnf", Cnf(1)),
            "jkt an object" => payload.WithClaim("cnf", Cnf(new Dictionary<string, object> { ["jkt"] = right })),
            "jkt an array" => payload.WithClaim("cnf", Cnf(new[] { right })),
            "jkt null" => payload.WithClaim("cnf", Cnf(null)),
            _ => payload.WithClaim("cnf", Cnf(string.Empty)),
        };

        Assert.Equal(slug, await RefusedAsync(scenario, payload));
    }

    /// <summary>R5.29: other members of <c>cnf</c> are ignored.</summary>
    [Fact]
    public async Task R5_29_AB2_OtherMembersOfCnfAreIgnored()
    {
        var scenario = new ClientAssertionScenario();
        var cnf = new Dictionary<string, object> { ["jkt"] = scenario.ProofKey.Thumbprint, ["kid"] = "anything" };
        var result = await ClientAssertionValidator.ValidateAsync(scenario.SignValid(payload: scenario.ValidPayload().WithClaim("cnf", cnf)), scenario.Context, Ct);
        Assert.True(result.TryGetValue(out _, out var error), error?.Detail);
    }

    [Fact]
    public async Task R5_29_AB3_ARefusalForTheConfirmationSpendsNoJti()
    {
        var scenario = new ClientAssertionScenario();
        var another = TestKeys.Es256("another-proof-key");
        Assert.Equal(Mismatch, await RefusedAsync(scenario, scenario.ValidPayload("one-jti").WithClaim("cnf", Cnf(another.Thumbprint))));

        var second = await ClientAssertionValidator.ValidateAsync(scenario.SignValid(payload: scenario.ValidPayload("one-jti")), scenario.Context, Ct);
        Assert.True(second.TryGetValue(out _, out var error), error?.Detail);
        Assert.Equal("curia/authn/replay", await RefusedAsync(scenario, scenario.ValidPayload("one-jti")));
    }

    /// <summary>AB5, a guard: the checks before the confirmation's answer as they did when the confirmation is wrong as well.</summary>
    [Theory]
    [InlineData("signature", "curia/authn/signature-invalid")]
    [InlineData("expired", "curia/authn/expired")]
    [InlineData("audience", "curia/authn/audience-mismatch")]
    public async Task R5_29_AB5_TheEarlierRefusalsAnswerFirst(string fault, string slug)
    {
        var scenario = new ClientAssertionScenario();
        var payload = scenario.ValidPayload().WithClaim("cnf", Cnf(TestKeys.Es256("another-proof-key").Thumbprint));
        if (fault == "audience") payload = payload.WithClaim("aud", "https://elsewhere.example/oauth2/token");
        if (fault == "expired") payload = payload.WithClaim("exp", TestJwt.ToUnixSeconds(scenario.Iat)).WithClaim("iat", TestJwt.ToUnixSeconds(scenario.Iat) - 30);

        var assertion = fault == "signature"
            ? TestJwt.SignWithTamperedSignature(scenario.ValidHeader(), payload, scenario.AgentKey)
            : scenario.SignValid(payload: payload);
        var result = await ClientAssertionValidator.ValidateAsync(assertion, scenario.Context, Ct);

        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal(slug, error!.Type);
    }

    /// <summary>AB8, a guard: either algorithm for the assertion's key with either for the proof's. The thumbprint the context holds is the proof validator's own over a real signed proof; the assertion names the test's own computation.</summary>
    [Theory]
    [InlineData("EdDSA", "ES256")]
    [InlineData("EdDSA", "EdDSA")]
    [InlineData("ES256", "ES256")]
    [InlineData("ES256", "EdDSA")]
    public async Task R5_29_AB8_AMatchingConfirmationIsAcceptedForEitherAlgorithm(string agentAlg, string proofAlg)
    {
        const string Url = "https://auth.curia.example/oauth2/token";
        var scenario = new ClientAssertionScenario();
        var agentKey = agentAlg == "EdDSA" ? scenario.AgentKey : TestKeys.Es256("agent-es256");
        var proofKey = proofAlg == "EdDSA" ? TestKeys.Ed25519("proof-ed") : TestKeys.Es256("proof-es");

        var proof = TestJwt.Sign(
            new Dictionary<string, object> { ["alg"] = proofKey.Alg, ["typ"] = "dpop+jwt", ["jwk"] = proofKey.Jwk },
            new Dictionary<string, object?> { ["htm"] = "POST", ["htu"] = Url, ["iat"] = TestJwt.ToUnixSeconds(scenario.Iat), ["jti"] = Guid.NewGuid().ToString("N") },
            proofKey);
        Assert.True(
            DpopProofValidator.Validate(proof, new DpopExpectation("POST", Url, null, null), TestKeys.Verifiers(), scenario.Clock.GetUtcNow()).TryGetValue(out var validated, out var proofError),
            proofError?.Detail);

        var context = scenario.Context with
        {
            AgentKeyResolver = new InMemoryAgentKeyResolver(ClientAssertionScenario.AgentId, agentKey.Kid, agentKey.PublicKey),
            ProofThumbprint = validated!.Thumbprint,
        };
        var header = scenario.ValidHeader().With("alg", agentKey.Alg).With("kid", agentKey.Kid);
        var assertion = scenario.SignValid(header, scenario.ValidPayload().WithClaim("cnf", Cnf(proofKey.Thumbprint)), agentKey);

        var result = await ClientAssertionValidator.ValidateAsync(assertion, context, Ct);
        Assert.True(result.TryGetValue(out _, out var error), error?.Detail);
    }
}
