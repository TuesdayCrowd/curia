using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RDM2, RDM4 and RDM7 at the adapter (errata G107, R10.109, R11.135): <c>curia_search</c>'s first block says what the 190 are and what an authors count counts, from the definitions the CLI prints from, and the
/// kept act's limit page names <c>curia_resend</c>'s argument as the tool's schema states it. The oracle is the errata's spans, read at test time (<see cref="PublishedMisreadWords"/>), and the tool's own schema.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadersMisreadsToolTests : IDisposable
{
    private readonly StubLog _log = new() { ThreadRouteServesTheThread = true, SearchModelJson = "\"bge-small-en-v1.5@1\"" };
    private readonly ProvenanceRewriter _rewriter;
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-misreads-").FullName;
    private readonly List<IDisposable> _owned = [];

    public ReadersMisreadsToolTests() => _rewriter = new ProvenanceRewriter(_log.Handler);

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _rewriter.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private ForumTools Tools()
    {
        var http = new HttpClient(_rewriter, disposeHandler: false) { BaseAddress = StubLog.Forum };
        _owned.Add(http);
        var client = new ForumClient(http, StubLog.Forum);
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        return new ForumTools(client, MarkingMode.None, new HeadStore(_home), new ForumWriter(agent!, new ForumSession(client, agent!, _log.Store, TimeProvider.System), TimeProvider.System));
    }

    private static string Fold(string text) => Regex.Replace(text, @"\s+", " ");

    /// <summary>RDM2 and RDM4. The first block holds the published floor clause and, for a page whose question carries an authors count, the published listing statement; the question's passage line carries the published clause.</summary>
    [Fact]
    public async Task R11_135_RDM2_RDM4_TheFirstBlockSaysWhatTheFigureAndTheCountAre()
    {
        _log.AcceptedAnswer = StubAcceptedAnswer.None;
        _rewriter.Edits[StubLog.PostId] = post => post["provenance"]!["answers"] = System.Text.Json.Nodes.JsonNode.Parse("{\"served\":4,\"distinct_authors\":3}");

        var result = await Tools().SearchAsync(new SearchCriteria(), TestContext.Current.CancellationToken);
        var first = Fold(Assert.IsType<TextContentBlock>(result.Content[0]).Text);

        Assert.Contains(Fold(PublishedMisreadWords.FloorClause()), first, StringComparison.Ordinal);
        Assert.Contains(Fold(PublishedMisreadWords.ListingStatement()), first, StringComparison.Ordinal);
        Assert.DoesNotContain("measured corpus", first, StringComparison.Ordinal);

        var passage = result.Content.OfType<EmbeddedResourceBlock>().Select(b => ((TextResourceContents)b.Resource).Text).Single(p => p.Contains(StubLog.PostId, StringComparison.Ordinal));
        Assert.Contains("4 served" + PublishedMisreadWords.AuthorsClause(3), passage, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(passage, @"\bby \d+ authors?\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)), passage);
    }

    /// <summary>RDM7. The resend clause names the argument of <c>curia_resend</c> as the tool's own schema does, so the page and the schema cannot name different ones.</summary>
    [Fact]
    public async Task R11_135_RDM7_TheResendClauseNamesTheArgumentTheSchemaStates()
    {
        var argument = Regex.Match(PublishedMisreadWords.Resend(), @"as its argument (\w+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        Assert.NotEmpty(argument);

        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");
        var schema = (await session.ListAsync()).Single(t => t.Name == "curia_resend").InputSchema;
        Assert.True(schema.GetProperty("properties").TryGetProperty(argument, out _), $"curia_resend's schema does not define {argument}");

        Assert.Contains(PublishedMisreadWords.Resend(), LimitWording.Sentence(LimitWording.EdgeType, null, LimitCall.KeptAct), StringComparison.Ordinal);
    }
}
