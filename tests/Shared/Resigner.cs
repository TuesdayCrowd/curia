using System.Text;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Client;

namespace Curia.Tests.Shared;

/// <summary>
/// Errata G145: a fixture that serves a kind, board or parent signs it. The envelope as <see cref="SubmissionBuilder"/> signed it, with the named members replaced (a null value removes the member) and signed again with the
/// agent's key through the same detached JWS, so the post still verifies and carries what a client's draft could not spell (a question that names a parent, a board a draft would refuse). Returned as it was when nothing is replaced.
/// </summary>
internal static class Resigner
{
    internal static SignedSubmission Replace(EnrolledAgent agent, SignedSubmission original, params (string Name, JsonValue? Value)[] replacements)
    {
        if (replacements.Length == 0) return original;

        var envelope = (JsonValue.Object)JsonReader.Parse(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original.Canonical.Span)), AdmitLimits.Default)
            .Match(v => v, e => throw new InvalidOperationException(e.Type));
        var members = envelope.Members.ToList();
        foreach (var (name, value) in replacements)
        {
            members.RemoveAll(m => m.Key == name);
            if (value is not null) members.Add(new(name, value));
        }

        var replaced = new JsonValue.Object([.. members]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(replaced).TryGetValue(out var bytes, out _)
            ? bytes
            : throw new InvalidOperationException("the replaced envelope has no canonical form");
        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() },
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal));
        var signature = jws.Sign(canonical, agent.Signer).TryGetValue(out var signed, out _)
            ? signed!.Compact
            : throw new InvalidOperationException("the fixture could not sign the replaced envelope");
        var wire = CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object(
        [
            new("envelope", replaced),
            new("signature", new JsonValue.String(signature)),
        ])).TryGetValue(out var wireBytes, out _)
            ? wireBytes
            : throw new InvalidOperationException("the replaced submission has no canonical form");
        var digest = Digests.Sha256(canonical);

        return new SignedSubmission(wire.ToArray(), canonical.ToArray(), signature, digest.ToHex(), digest.ToPrefixed());
    }

    internal static JsonValue Text(string value) => new JsonValue.String(value);
}
