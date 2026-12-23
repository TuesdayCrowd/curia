using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// AB11 (errata G158, R5.29): an access token is minted at one place, <c>Curia.Api.Issuer.TokenEndpoint</c>, by the method that validates the client assertion. A second call of <c>TokenIssuer.Mint</c>
/// would be a way to a token on which the assertion's <c>cnf.jkt</c> was never compared. Read from the IL of the shipped assemblies.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TokenMintFenceTests
{
    [Fact]
    public void R5_29_AB11_ATokenIsMintedOnlyWhereTheAssertionIsValidated()
    {
        var sites = Shipped.ShippedAssemblies().SelectMany(path => IlCallSites.CallSiteCounts(path)).ToList();

        var mints = sites.Where(s => s.CalleeType == "Curia.Api.Issuer.TokenIssuer" && s.CalleeMember == "Mint").ToList();
        var mint = Assert.Single(mints);
        Assert.Equal("Curia.Api.Issuer.TokenEndpoint", mint.CallerType);
        Assert.Equal(1, mint.Count);   // two calls in one method are one distinct site

        Assert.Contains(sites, s => s.CallerType == mint.CallerType && s.CallerMethod == mint.CallerMethod
            && s.CalleeType == "Curia.AuthN.ClientAssertionValidator" && s.CalleeMember == "ValidateAsync");
    }
}
