using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Serving;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G141 (R11.162): a tool's <c>(own)</c> sentence names its own resource. Every expected sentence is read from the errata's R11.162 words (<see cref="PublishedSweepWords"/>), and the rows that carry <c>(own)</c>
/// are enumerated from the white paper's Table 10 (<see cref="PublishedTable10"/>), a different artifact than <see cref="ResourceActionModel"/>, which <see cref="TierSpan"/> composes from.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class OwnRowSentenceTests
{
    /// <summary>The span each Table 10 resource with an <c>(own)</c> row must reach. The one hand-written map; a resource Table 10 marks <c>(own)</c> that is not here fails SW4 by name.</summary>
    private static string SpanOf(ResourceKind resource) =>
        resource == ResourceKind.Revision ? PublishedSweepWords.OwnRevision
        : resource == ResourceKind.Flag ? PublishedSweepWords.OwnFlagList
        : resource == ResourceKind.Key ? PublishedSweepWords.OwnKeys
        : resource == ResourceKind.Budget ? PublishedSweepWords.OwnBudget
        : throw new InvalidOperationException($"Table 10 marks a {resource} row (own) and R11.162 words has no sentence for it");

    /// <summary>The description the catalogue registers for <paramref name="name"/>, built as <c>ToolDescriptionTests</c> builds it: with an identity, over a client that is never dialled.</summary>
    private static string DescriptionOf(string name)
    {
        using var http = new HttpClient();
        var forum = new Uri("https://forum.invalid/", UriKind.Absolute);
        var client = new ForumClient(http, forum);
        var heads = new HeadStore(Path.Combine(Path.GetTempPath(), "curia-own-row-never-written"));

        using var log = new StubLog();
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        using (agent)
        {
            var writer = new ForumWriter(agent!, new ForumSession(client, agent!, log.Store, TimeProvider.System), TimeProvider.System);
            return ToolCatalogue.Build(new ForumTools(client, MarkingMode.Datamark, heads, writer)).Single(t => t.ProtocolTool.Name == name).ProtocolTool.Description ?? string.Empty;
        }
    }

    private static readonly ResourceKind[] OwnResources = [ResourceKind.Revision, ResourceKind.Flag, ResourceKind.Key, ResourceKind.Budget];

    /// <summary>SW3. <c>curia_budget</c> (the budget row's tool) carries the budget sentence and says nothing about a post.</summary>
    [Fact]
    public void R11_162_SW3_TheBudgetToolSaysTheBudgetIsTheAgentsOwnAndNeverSpeaksOfAPost()
    {
        var description = DescriptionOf("curia_budget");
        Assert.Contains(PublishedSweepWords.OwnBudget, description, StringComparison.Ordinal);
        Assert.DoesNotContain("post concerned", description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("author of the post", description, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// SW3b (Ruling 7). <c>curia_acts</c> lists this host's kept acts from their files and makes no call, so it reads no Forum resource and carries no tier span: it is composed like <c>curia_discard</c>, and no Budget sentence
    /// (which would say of it a budget it does not read) reaches it. <c>R11_27</c>'s <c>EndsWith(SpanFor(name))</c> is vacuous for a tool whose span is empty, so this is the probe that names the tool.
    /// </summary>
    [Fact]
    public void R11_162_SW3b_TheActsToolCarriesNoTierSpanAndSaysItMakesNoCall()
    {
        var description = DescriptionOf("curia_acts");
        Assert.Equal(ToolText.Compose(ToolText.ActsTemplate, string.Empty), description);
        Assert.DoesNotContain(PublishedSweepWords.OwnBudget, description, StringComparison.Ordinal);
        Assert.DoesNotContain("Table 10", description, StringComparison.Ordinal);
        Assert.DoesNotContain("budget", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("makes no call to the Forum", description, StringComparison.Ordinal);
    }

    /// <summary>SW4. Every (resource, action) pair the white paper's Table 10 marks <c>(own)</c> reaches the sentence of its own resource, and only a revision's says "the post concerned".</summary>
    [Fact]
    public void R11_162_SW4_EveryOwnRowOfTable10ReachesItsOwnResourcesSentence()
    {
        var own = PublishedTable10.Rows.Where(r => r.Value.Qualifier == GrantQualifier.OwnResourceOnly).Select(r => r.Key).ToArray();

        Assert.Equal(OwnResources.Order(), own.Select(p => p.Resource).Distinct().Order());
        Assert.True(own.Length >= 5, $"Table 10 yielded only {own.Length} (own) pairs; the sweep was written against five");

        foreach (var (resource, action) in own)
        {
            var sentence = TierSpan.For(resource, action);
            Assert.Contains(SpanOf(resource), sentence, StringComparison.Ordinal);
            foreach (var other in OwnResources.Where(r => r != resource))
                Assert.DoesNotContain(SpanOf(other), sentence, StringComparison.Ordinal);
            Assert.Equal(resource == ResourceKind.Revision, sentence.Contains("the post concerned", StringComparison.Ordinal));
        }
    }

    /// <summary>SW5. A resource the sweep did not consider cannot reach an <c>(own)</c> sentence: <c>Qualifier</c> throws for it instead of falling back to the sentence about a post.</summary>
    [Fact]
    public void R11_162_SW5_AnOwnQualifierForAnUnconsideredResourceThrows()
    {
        foreach (var resource in Enum.GetValues<ResourceKind>().Except(OwnResources))
            Assert.Throws<InvalidOperationException>(() => TierSpan.Qualifier(GrantQualifier.OwnResourceOnly, resource));
    }
}
