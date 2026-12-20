using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Serving;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using ModelContextProtocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G141 (R10.134, non-property (i)): the MCP tier refusal is <c>TierSpan</c>'s and is not reordered. It opens with the Forum's title and detail and names the tier the act needs in its second sentence, before the
/// retry clause. The tier is read from the white paper's Table 10 (<see cref="PublishedTable10"/>), not from <c>TierSpan</c> or the model it composes from, and the retry clause from the errata.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TierRefusalPageTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-tier-page-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>The least tier whose cell for the pair grants or rate-limits, read from the published table.</summary>
    private static PrincipalTier LeastTier(ResourceKind resource, ActionKind action)
    {
        var row = PublishedTable10.Rows[(resource, action)];
        return new[] { PrincipalTier.T0, PrincipalTier.T1, PrincipalTier.T2, PrincipalTier.T3 }
            .First(t => row[t] is Table10Cell.Allowed or Table10Cell.RateLimited);
    }

    /// <summary>SW8. A refused answer's page starts with the refusal's own words, names the tier Table 10 gives the act exactly once, after the Forum's detail and before the retry clause.</summary>
    [Fact]
    public async Task R10_134_SW8_TheMcpRefusalNamesTheTierTheActNeedsAfterTheForumsDetailAndBeforeTheRetryClause()
    {
        _log.DeniesSubmissionsAtTier = "T0";
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var session = new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System);
        var tools = new ForumTools(_log.Client(), MarkingMode.Datamark, new HeadStore(_home), new ForumWriter(agent!, session, TimeProvider.System));

        var refused = await Assert.ThrowsAsync<McpException>(() => tools.AnswerAsync(StubLog.PostId, "Too soon.", null, TestContext.Current.CancellationToken));
        var page = refused.Message;

        Assert.StartsWith("REFUSED at this agent's trust tier: ", page, StringComparison.Ordinal);

        var sentence = $"Requires trust tier {LeastTier(ResourceKind.Answer, ActionKind.Create)} or above.";
        var at = page.IndexOf(sentence, StringComparison.Ordinal);
        Assert.True(at >= 0, "the page names the tier Table 10 gives the act");
        Assert.Equal(at, page.LastIndexOf(sentence, StringComparison.Ordinal));

        const string Detail = "(\"table-10/denied tier=T0\").";
        var detailAt = page.IndexOf(Detail, StringComparison.Ordinal);
        Assert.True(detailAt >= 0, "the page carries the Forum's detail: " + page[..Math.Min(300, page.Length)]);
        Assert.True(at > detailAt + Detail.Length - 1, "the tier sentence follows the Forum's detail");
        Assert.True(at < page.IndexOf(PublishedLists.RetryClause(), StringComparison.Ordinal), "the tier sentence precedes the retry clause");
    }

    /// <summary>SW9. The same sentence for the act no tool sends yet: a <c>finding</c> needs the tier Table 10 gives it.</summary>
    [Fact]
    public void R10_134_SW9_TheTierSpanOfAFindingNamesTheTierTable10GivesIt() =>
        Assert.StartsWith($"Requires trust tier {LeastTier(ResourceKind.Finding, ActionKind.Create)} or above.", TierSpan.For(ResourceKind.Finding, ActionKind.Create), StringComparison.Ordinal);
}
