using System.Globalization;
using Curia.Application.Ports;
using Curia.Application.Reads;
using Curia.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// The harness of AR1 to AR8 (errata G91): two hosts over the same database. The route host counts every read a request makes; the oracle host's plan reader always abandons the nodes, so each of the five routes runs the
/// whole-log handler it keeps, which is today's handler verbatim and the oracle the routes are held to. A route and its oracle are asked the same question of the same snapshot and their status and bytes are compared.
/// </summary>
internal sealed class ActaRouteProbe : IDisposable
{
    private readonly WebApplicationFactory<Program> _routeHost;
    private readonly WebApplicationFactory<Program> _oracleHost;

    internal ActaRouteProbe(ForumFixture forum)
    {
        Counter = new Counter();
        _routeHost = forum.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.CountRequestReads(Counter)));
        _oracleHost = forum.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton<IPositionedEventReader>(new AbandoningReader())));
        Route = _routeHost.CreateClient();
        Oracle = _oracleHost.CreateClient();
    }

    internal Counter Counter { get; }

    /// <summary>The route host's own fall-back counters (every host builds its own).</summary>
    internal ActaNodeDiagnostics Diagnostics => _routeHost.Services.GetRequiredService<ActaNodeDiagnostics>();

    internal HttpClient Route { get; }

    internal HttpClient Oracle { get; }

    /// <summary>One request: its status and its bytes.</summary>
    internal static async Task<(int Status, string Body)> GetAsync(HttpClient client, string path, CancellationToken ct)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>What a route's own request did: the oracle's answer, the route's, the one report its plan made and the whole-log reads it made.</summary>
    internal sealed record Outcome(int Status, string Body, string OracleBody, int OracleStatus, ActaReadReport? Report, int Reports, int Whole, int Plans);

    /// <summary>Asks <paramref name="path"/> of both hosts and reports both, with the route host's own counters for that one request.</summary>
    internal async Task<Outcome> AskAsync(string path, CancellationToken ct, bool withOracle = true)
    {
        var (oracleStatus, oracleBody) = withOracle ? await GetAsync(Oracle, path, ct) : (0, string.Empty);
        Counter.Reports.Clear();
        Counter.Whole = 0;
        Counter.Plans = 0;
        Counter.Count = 0;
        var (status, body) = await GetAsync(Route, path, ct);
        ActaReadReport? report;
        int reports;
        lock (Counter.Reports)
        {
            reports = Counter.Reports.Count;
            report = reports == 1 ? Counter.Reports[0] : null;
        }

        return new Outcome(status, body, oracleBody, oracleStatus, report, reports, Counter.Whole, Counter.Plans);
    }

    internal static string Q(long value) => value.ToString(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        Route.Dispose();
        Oracle.Dispose();
        _routeHost.Dispose();
        _oracleHost.Dispose();
    }

    /// <summary>A plan reader that answers every plan as a reader that could not use the nodes: the route then serves the whole-log handler.</summary>
    private sealed class AbandoningReader : IPositionedEventReader
    {
        public Task<LogSlice> ReadAsync(ReadPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LogSlice([], EventSequence.Zero, ReadScope.Whole, report: new ActaReadReport { NodesFellBack = 1, FallbackReason = "oracle" }));
    }
}
