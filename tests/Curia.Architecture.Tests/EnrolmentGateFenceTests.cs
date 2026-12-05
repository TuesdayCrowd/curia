using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// R7.37 (errata G95): the gate decides by the endpoint the router chose, so the marker is the control and a route that enrols without it is the defect. ENR10: exactly two endpoints carry the marker
/// (<c>POST /v1/agents</c> and <c>GET /v1/enroll/nonce</c>), no other route does, no sibling endpoint (a <c>MapMethods</c> or a method-less <c>Map</c>) is registered for either path (Amendment 1, ruling 1: each broke a table
/// outside this stage), and no endpoint whose handler is the enrolment's or the nonce's is unmarked. ENR12: the gate reads no configuration and no process variable per request, and the setting is read at one call site, at
/// start. Written red first: <c>EnrolmentGate</c> and <c>EnrolmentSetting</c> are read by name, so a missing type is an assertion. Held in both configurations (D16).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class EnrolmentGateFenceTests
{
    private const string MarkerName = "EnrolmentClosure";
    private const string Gate = "Curia.Api.EnrolmentGate";
    private const string Setting = "Curia.Api.EnrolmentSetting";

    private static string ApiAssembly() =>
        Shipped.ShippedAssemblies().Single(p => string.Equals(Path.GetFileName(p), "Curia.Api.dll", StringComparison.Ordinal));

    private static (WebApplication App, List<RouteEndpoint> Endpoints) Build()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration[Curia.Api.PublicOrigin.ConfigurationKey] = "http://localhost";
        // R11.130 (errata G99): the issuer key is resolved at start, so a host built here holds one (a key the fence never uses).
        builder.Configuration["Curia:IssuerSigningKeyPem"] = Curia.Api.Issuer.IssuerSigningKey.GeneratePem();
        builder.Services.AddSingleton<Curia.Application.Ports.ITextEmbedder, Curia.Application.Retrieval.HashedNGramEmbedder>();
        var app = Curia.Api.Program.Build(builder);
        return (app, [.. ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()]);
    }

    private static string Describe(RouteEndpoint e) =>
        $"{string.Join('|', e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {e.RoutePattern.RawText}";

    private static bool Marked(RouteEndpoint e) => e.Metadata.Any(m => m.GetType().Name == MarkerName);

    private static bool Acting(RouteEndpoint e) =>
        (e.DisplayName ?? string.Empty).Contains("EnrollAsync", StringComparison.Ordinal) || (e.DisplayName ?? string.Empty).Contains("GetEnrollmentNonceAsync", StringComparison.Ordinal);

    [Fact]
    public async Task R7_37_ENR10_ExactlyTheTwoActingEndpointsCarryTheMarkerAndNothingShadowsThem()
    {
        var (app, endpoints) = Build();
        await using (app.ConfigureAwait(false))
        {
            var problems = new List<string>();
            var marked = endpoints.Where(Marked).Select(Describe).Order(StringComparer.Ordinal).ToList();
            if (!marked.SequenceEqual(["GET /v1/enroll/nonce", "POST /v1/agents"]))
                problems.Add($"the endpoints that carry the marker {MarkerName} are [{string.Join("; ", marked)}], expected exactly [GET /v1/enroll/nonce; POST /v1/agents]");

            foreach (var e in endpoints.Where(Acting).Where(e => !Marked(e)))
                problems.Add($"{Describe(e)} reaches an enrolment handler and carries no marker");

            foreach (var path in new[] { "/v1/agents", "/v1/enroll/nonce" })
            {
                var onPath = endpoints.Where(e => string.Equals(e.RoutePattern.RawText, path, StringComparison.Ordinal)).Select(Describe).ToList();
                if (onPath.Count != 1) problems.Add($"{path} is registered {onPath.Count} times ([{string.Join("; ", onPath)}]); a sibling endpoint steals requests the acting one declined");
            }

            Assert.True(problems.Count == 0, "R7.37: the enrolment gate's marker:\n" + string.Join('\n', problems));
        }
    }

    [Fact]
    public void R7_37_ENR10_TheMarkerIsAppliedAtExactlyTwoRegistrationsInTheRouteTable()
    {
        var sites = IlCallSites.CallSites(ApiAssembly());
        var applied = sites.Where(s => s.CalleeType == "Curia.Api.EnrolmentGateExtensions" && s.CalleeMember == "ClosedUnlessOpen").ToArray();
        Assert.True(applied.Length == 1 && applied[0].CallerType == "Curia.Api.ForumEndpoints", $"the marker extension is called from {applied.Length} distinct call sites ({string.Join("; ", applied.Select(a => a.CallerType + "." + a.CallerMethod))}), expected the route table's registrations");
        var handlers = sites.Where(s => s.CalleeType == "Curia.Api.ForumEndpoints" && s.CalleeMember is "EnrollAsync" or "GetEnrollmentNonceAsync").ToArray();
        Assert.True(handlers.Select(h => h.CalleeMember).Distinct(StringComparer.Ordinal).Count() == 2 && handlers.All(h => h.CallerMethod == "Map"), $"the enrolment handlers are taken at {string.Join("; ", handlers.Select(h => h.CallerType + "." + h.CallerMethod + "->" + h.CalleeMember))}, expected the one registration of each in ForumEndpoints.Map");
    }

    [Fact]
    public void R7_37_ENR12_TheGateReadsNoConfigurationAndNoProcessVariable_AndTheSettingIsReadOnce()
    {
        var sites = IlCallSites.CallSites(ApiAssembly());
        var inGate = sites.Where(s => s.CallerType == Gate || s.CallerType.StartsWith(Gate + "/", StringComparison.Ordinal) || s.CallerType.StartsWith(Gate + "+", StringComparison.Ordinal)).ToArray();
        Assert.True(inGate.Length > 0, $"{Gate} has no calls at all: the type does not exist or does nothing");
        var offenders = inGate
            .Where(s => s.CalleeType.StartsWith("Microsoft.Extensions.Configuration", StringComparison.Ordinal)
                || (s.CalleeType == "System.Environment" && s.CalleeMember.Contains("Variable", StringComparison.Ordinal)))
            .Select(s => $"{s.CallerMethod} calls {s.CalleeType}.{s.CalleeMember}")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.True(offenders.Length == 0, "the gate reads a setting or a variable per request, which is a door that opens it (R7.37, R11.128): " + string.Join("; ", offenders));

        var reads = sites.Where(s => s.CalleeType == Setting && s.CalleeMember == "Read").ToArray();
        Assert.True(reads.Length == 1, $"Curia.Api reads the enrolment setting at {reads.Length} call sites, expected the one registration: {string.Join("; ", reads.Select(r => r.CallerType + "." + r.CallerMethod))}");
    }
}
