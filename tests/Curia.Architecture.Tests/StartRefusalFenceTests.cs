using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G99, R11.130, SR6. A start refusal is a <c>StartRefusedException</c> and no other type: <c>Curia.Api</c> constructs a bare <c>InvalidOperationException</c> only at a reasoned row, so a new start check that copies
/// the nearest old one fails the build. A row is a (type, method) the source wrote, with the reason it is a fault or not a start site; the fence is read in both configurations (D16). SR6b runs the same decision over
/// synthetic sites, in both directions: a bare construction in a start site is an offender, a reasoned row is not. SR9b: the two hosted services that hand an error to <c>Main</c> decide by the one function.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StartRefusalFenceTests
{
    private const string Bare = "System.InvalidOperationException";

    /// <summary>Every bare construction in <c>Curia.Api</c> and why it is not a refusal. Adding a row needs a reason.</summary>
    private static readonly (string Type, string Method, string Reason)[] Rows =
    [
        ("Curia.Api.Jwks", "*", "request-time: a key set decided from a read that holds no log index for its own key is a defect of the Forum, not a start"),
        ("Curia.Api.Adapters.LifecycleEntryScan", "StartAsync", "a fault: the log could not be read (curia/store/unavailable), not the operator's mistake"),
        ("Curia.Api.StartRefusedException", "*", "the type's own base-constructor call, and For: the one function that makes the fault branch of a start check that is also a refusal by the error's type (IsRefusal)"),
        ("Curia.Api.Issuer.IssuerSigningKey", "FromPem", "the library-level parser: the one start site (Program's issuer-key registration) catches it and throws StartRefusedException with its own words"),
    ];

    private static string ApiAssembly() =>
        Shipped.ShippedAssemblies().Single(p => string.Equals(Path.GetFileName(p), "Curia.Api.dll", StringComparison.Ordinal));

    private static string[] Offenders(IEnumerable<(string CallerType, string CallerMethod, string CalleeType, string CalleeMember)> sites) =>
        [.. sites
            .Where(s => s.CalleeType == Bare && s.CalleeMember == ".ctor")
            .Where(s => !Rows.Any(r => r.Type == s.CallerType && (r.Method == "*" || r.Method == s.CallerMethod)))
            .Select(s => $"{s.CallerType}.{s.CallerMethod}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void R11_130_SR6_NoStartSiteConstructsABareInvalidOperationException()
    {
        var offenders = Offenders(IlCallSites.CallSites(ApiAssembly()));
        Assert.True(offenders.Length == 0, "a start site constructs a bare InvalidOperationException instead of StartRefusedException (R11.130): " + string.Join("; ", offenders));
        Assert.All(Rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));
    }

    [Fact]
    public void R11_130_SR6b_TheFenceGoesRedForABareConstructionAndNotForAReasonedRow()
    {
        var bareInStartSite = new[] { ("Curia.Api.Adapters.NewStartCheck", "StartAsync", Bare, ".ctor") };
        var reasoned = new[] { ("Curia.Api.Adapters.LifecycleEntryScan", "StartAsync", Bare, ".ctor") };
        var typed = new[] { ("Curia.Api.Adapters.NewStartCheck", "StartAsync", "Curia.Api.StartRefusedException", ".ctor") };
        Assert.Single(Offenders(bareInStartSite));
        Assert.Empty(Offenders(reasoned));
        Assert.Empty(Offenders(typed));
    }

    [Fact]
    public void R11_130_SR9b_BothServicesThatHandAnErrorToMainDecideByTheOneFunction()
    {
        var sites = IlCallSites.CallSites(ApiAssembly());
        foreach (var service in new[] { "Curia.Api.Adapters.SearchIndexStartService", "Curia.Api.Adapters.EmbeddingReconcileService" })
            Assert.True(sites.Any(s => s.CallerType == service && s.CalleeType == "Curia.Api.StartRefusedException" && s.CalleeMember == "For"), $"{service} does not call StartRefusedException.For");
    }
}
