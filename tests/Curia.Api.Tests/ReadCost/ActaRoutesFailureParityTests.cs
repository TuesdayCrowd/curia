using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Xunit;
using static Curia.Api.Tests.ReadCost.ActaRouteProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// AR5 (errata G91, R6.74; G87's non-property (h): "the Acta's routes still fail closed on such a row"): a <c>log.head</c> row or a published-key row the operator tool wrote malformed makes each of the five routes answer what today's
/// handler answers (a 500 naming the same row), and the route reads no log whole to say it: the heads and the keys are in its plan. One class per kind of row, because the first malformed row of any kind fails the fold for every
/// route that follows it and the next kind would then be indistinguishable.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public abstract class ActaRoutesFailureParityTests(ForumFixture forum, string aggregate, string type)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Routes = ["/v1/log/head", "/v1/log/jwks", "/v1/log/proof/0", "/v1/log/consistency?from=1&to=2", "/v1/log/entries/0"];

    [Fact]
    public async Task AR5_AMalformedRowOfTheKindFailsEveryRouteAsTodaysHandlerDoesAndReadsNoLogWhole()
    {
        var log = new ActaLogBuilder(forum, Ct);
        await log.FillAsync(5);
        using var probe = new ActaRouteProbe(forum);

        // The control: before the row, every route answers from the plan (the 200 or 404 of a healthy log).
        foreach (var path in Routes)
        {
            var healthy = await probe.AskAsync(path, Ct);
            Assert.NotEqual(500, healthy.Status);
            Assert.Equal(0, healthy.Whole);
        }

        await log.AppendAsync(aggregate, type, new JsonValue.Object([new("not", new JsonValue.String("a key or a head"))]));
        await log.FillAsync(2);

        foreach (var path in Routes)
        {
            var o = await probe.AskAsync(path, Ct);
            Assert.Equal(500, o.OracleStatus);
            Assert.Equal(o.OracleStatus, o.Status);
            Assert.Equal(o.OracleBody, o.Body);
            Assert.True(o.Whole == 0, $"{path}: read the log whole {o.Whole} time(s) to say what its own plan says");
            Assert.Equal(1, o.Reports);
        }
    }
}

/// <summary>AR5 for <c>log.head</c>.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesMalformedHeadTests(ForumFixture forum) : ActaRoutesFailureParityTests(forum, LogEntries.HeadsAggregate, LogEntries.HeadType), IClassFixture<ForumFixture>;

/// <summary>AR5 for <c>log.key</c>.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesMalformedLogKeyTests(ForumFixture forum) : ActaRoutesFailureParityTests(forum, LogEntries.KeysAggregate, LogEntries.KeyType), IClassFixture<ForumFixture>;

/// <summary>AR5 for <c>log.declaration-key</c>.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesMalformedDeclarationKeyTests(ForumFixture forum) : ActaRoutesFailureParityTests(forum, LogEntries.DeclarationKeysAggregate, LogEntries.DeclarationKeyType), IClassFixture<ForumFixture>;

/// <summary>AR5 for <c>log.operator-key</c>.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaRoutesMalformedOperatorKeyTests(ForumFixture forum) : ActaRoutesFailureParityTests(forum, LogEntries.OperatorKeysAggregate, LogEntries.OperatorKeyType), IClassFixture<ForumFixture>;
