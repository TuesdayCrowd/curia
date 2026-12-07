using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR1's fault class (errata G91, R6.74, R11.71): an Acta route whose plan could not be read because the store failed answers 503 <c>curia/log/unreadable</c>, as today's handler does for a failed whole read, and never an
/// empty log, an empty key set or a fall-back that reads the same store again. A host whose plan reader throws what the Postgres reader throws for a fault of the store (R11.71) is asked each of the five routes.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesStoreFaultTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AR1_AFaultOfTheStoreIsA503OnEveryRouteAndNeverAnEmptyLogOrAFallBack()
    {
        using var host = forum.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton<IPositionedEventReader>(new FaultingReader())));
        using var client = host.CreateClient();
        foreach (var path in new[] { "/v1/log/head", "/v1/log/jwks", "/v1/log/proof/0", "/v1/log/consistency?from=1&to=1", "/v1/log/entries/0" })
        {
            var (status, body) = await ActaRouteProbe.GetAsync(client, path, Ct);
            Assert.True(status == 503, $"{path}: {status} {body}");
            using var problem = JsonDocument.Parse(body);
            Assert.Equal("curia/log/unreadable", problem.RootElement.GetProperty("type").GetString());
        }
    }

    private sealed class FaultingReader : IPositionedEventReader
    {
        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default) => throw new LogUnreadableException("TestFault");
    }
}
