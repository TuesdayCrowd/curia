using System.Diagnostics.CodeAnalysis;
using Curia.Application.Credentials;
using Curia.Application.Tests.InMemory;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Application.Tests.OperatorActs;

/// <summary>
/// Errata G164, T7 (R6.88): every writer of a signed statement refuses a string holding a code point Unicode 16.0 does not assign, naming the member and never the value, and signs nothing. The declaration's
/// writer is in <c>DeclareCompromiseTests</c>, the key-act route's probe in the Forum's tests, and the clients' builders in theirs. That folds do not apply the rule is held by the two vectors
/// <c>operator-acts/moderation-rationale-holds-an-unassigned-code-point</c> and <c>honoured/rotation-to-a-kid-holding-an-unassigned-code-point</c>.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class UnassignedCodePointWritersTests
{
    private const string Agent = "agent://curia.example/tuesdaycrowd/scriptor";
    private const string Actor = "operator:ops";

    private static readonly string Text = "why " + char.ConvertFromUtf32(0x1ACF);

    private sealed class CountingSigner : IOperatorActSigner, IDisposable
    {
        private readonly InMemoryOperatorActSigner _inner = new();

        internal int Signed { get; private set; }

        public string Kid => _inner.Kid;

        public Curia.Canon.Json.JsonValue.Object PublicJwk() => _inner.PublicJwk();

        public Result<byte[]> SignStatement(ReadOnlySpan<byte> signingInput)
        {
            Signed++;
            return _inner.SignStatement(signingInput);
        }

        public void Dispose() => _inner.Dispose();
    }

    private static void Refused<T>(Result<T> result, string path, CountingSigner signer)
    {
        Assert.False(result.TryGetValue(out _, out var error));
        Assert.Equal("curia/admit/unassigned-code-point", error!.Type);
        Assert.Equal(path, error.Detail);
        Assert.Equal(0, signer.Signed);
    }

    [Fact]
    public void G164_T7_AnAttestationIsRefused()
    {
        using var signer = new CountingSigner();
        Refused(OperatorActStatements.SignAttestation(Actor, Agent, "manual", "owner:alice", true, 0, Text, signer), "reason", signer);
    }

    [Fact]
    public void G164_T7_AModerationRecordIsRefused()
    {
        using var signer = new CountingSigner();
        Refused(OperatorActStatements.SignModeration(Actor, [], "spam", "sha256:00", "withhold", "01K4CQ4B0000000000000000P1", 3, Text, signer), "rationale", signer);
    }

    [Fact]
    public void G164_T7_ASuspensionIsRefused()
    {
        using var signer = new CountingSigner();
        Refused(OperatorActStatements.SignSuspension(Actor, Agent + Text, "suspend", 0, "sha256:00", "moderation", signer), "agent_id", signer);
    }

    [Fact]
    public void G164_T7_AnAbandonmentIsRefused()
    {
        using var signer = new CountingSigner();
        Refused(AbandonmentStatements.Sign(Agent, "moderation", "00", Text, "2026-12-24T00:00:00Z", signer), "reason", signer);
    }
}
