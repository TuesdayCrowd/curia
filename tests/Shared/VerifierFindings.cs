using Curia.Client;
using Curia.Client.Cli;

namespace Curia.Tests.Shared;

/// <summary>
/// The findings a <c>Testis.Classify</c> test names, each built from a real <see cref="SignatureVerdict"/> through <see cref="ClientFinding.Of"/> (errata G144, R11.165) and never by hand, so the mapping
/// from a verdict to a finding is the code's and a test cannot spell a state the code does not produce. A state a test needs that is not here it builds from its own verdict.
/// </summary>
internal static class VerifierFindings
{
    /// <summary>The client's check verified the signature and the key set reports nothing against the key.</summary>
    internal static ClientFinding Verified => ClientFinding.Of(new SignatureVerdict(true, "k", "recanonicalized bytes are byte-identical to the served canonical form"));

    /// <summary>The client's check failed the signature under a key the key set names (a bad signature: never an absent key, trap 352).</summary>
    internal static ClientFinding Failed => ClientFinding.Of(new SignatureVerdict(false, "k", "curia/jws/signature-invalid: the signature does not verify"));

    /// <summary>The key set names no key with the signature's kid (G140): could not be checked, <c>KeyAbsent</c>.</summary>
    internal static ClientFinding NoKey => ClientFinding.Of(new SignatureVerdict(false, "k", "COULD NOT BE CHECKED", CouldNotCheck: true, KeyAbsent: true));
}
