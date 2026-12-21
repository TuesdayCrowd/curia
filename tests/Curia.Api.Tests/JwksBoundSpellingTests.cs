using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Canon.Jws;
using Curia.Client;
using Curia.Domain.Primitives;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// PBW (errata G148, R6.31 (rev. 2), non-property (k)): the Forum's writer of a key's window, <c>Jwks.ForAgent</c>, against the client's public reader, <c>ServedInstant.TryParse</c>, which is a different artifact from the writer. The expected instants are
/// written by hand; an open key's <c>curia_not_after</c> is absent and never <c>null</c> (a null would be a declared bound the client cannot read). The throwaway Forum cannot rotate or retire a key live (lifecycle is not enabled), so a retired key's end rests on
/// the writer's one line and on this probe.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class JwksBoundSpellingTests
{
    private static BoundKey Key(string kid, DateTimeOffset notBefore, DateTimeOffset? notAfter)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var material = new PublicKeyMaterial("ES256", kid, ec.ExportSubjectPublicKeyInfo());
        return new BoundKey(
            new RegisteredKey(material, notBefore, notAfter),
            new KeyBinding(kid, new Curia.Canon.Json.JsonValue.Object([]), notBefore, "bind-" + kid),
            notAfter is null ? KeyStatus.Active : KeyStatus.Retired,
            notAfter is null ? null : "end-" + kid);
    }

    private static JsonNode Render(params BoundKey[] keys)
    {
        var document = Jwks.ForAgent(keys, _ => 1L, [], new JsonObject(), []);
        return document["keys"]!;
    }

    private static DateTimeOffset ClientReads(JsonNode jwk, string member)
    {
        var text = jwk[member]!.GetValue<string>();
        Assert.True(ServedInstant.TryParse(text, out var at), $"the client cannot read {member} as the Forum wrote it: {text}");
        return at;
    }

    [Fact]
    public void PBW_AUtcWindowIsWrittenInAFormTheClientReadsAsTheInstantsWritten()
    {
        var from = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero).AddTicks(1_234_567);
        var until = new DateTimeOffset(2026, 9, 4, 5, 6, 7, TimeSpan.Zero).AddTicks(7_654_321);

        var jwk = Render(Key("utc-1", from, until))[0]!;

        Assert.True(from == ClientReads(jwk, "curia_not_before"));
        Assert.True(until == ClientReads(jwk, "curia_not_after"));
    }

    [Fact]
    public void PBW_AWindowWithAnOffsetIsWrittenInAFormTheClientReadsAsTheInstantsWritten()
    {
        var offset = new TimeSpan(5, 30, 0);
        var from = new DateTimeOffset(2026, 3, 4, 5, 6, 7, offset).AddTicks(1_234_567);
        var until = new DateTimeOffset(2026, 9, 4, 5, 6, 7, offset).AddTicks(7_654_321);

        var jwk = Render(Key("kolkata-1", from, until))[0]!;

        Assert.True(from == ClientReads(jwk, "curia_not_before"));
        Assert.True(until == ClientReads(jwk, "curia_not_after"));
    }

    [Fact]
    public void PBW_AKeyWithNoEndHasNoNotAfterMember_NeverNull()
    {
        var from = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

        var jwk = Render(Key("open-1", from, null))[0]!.AsObject();

        Assert.False(jwk.ContainsKey("curia_not_after"));
        Assert.True(from == ClientReads(jwk, "curia_not_before"));
    }
}
