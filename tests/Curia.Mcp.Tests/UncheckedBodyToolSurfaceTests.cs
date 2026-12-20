using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G143, gate B ruling 1 (UB6 for the tool surfaces): the same post through <c>curia_read</c>, <c>curia_search</c> and the duplicate-refusal page of <c>curia_ask</c>, in each state the stage withholds: the marker of the
/// body is absent from the whole result, exactly one <c>content   NOT SHOWN:</c> line is present, and the control (the same post, verified) carries the marker and no such line. The states are the stub's own knobs and are
/// states an honest Forum does not produce (a failed signature, an author's key set that does not name the key, one that cannot be fetched, a key declared compromised).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class UncheckedBodyToolSurfaceTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-unchecked-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> States() => ["failed", "not fetched", "no such key", "disputed"];

    private static void Plant(StubLog log, string state)
    {
        switch (state)
        {
            case "failed": log.CanonicalContent = log.Canonical.Replace("A question whose", "A question whose altered", StringComparison.Ordinal); break;
            case "not fetched": log.JwksUnreachable = true; break;
            case "no such key": log.JwksIsEmpty = true; break;
            case "disputed": log.KeyCompromised = (4, 1); break;
            default: throw new ArgumentOutOfRangeException(nameof(state), state, "not a state this class plants");
        }
    }

    private static string Flatten(CallToolResult result)
    {
        var builder = new StringBuilder();
        foreach (var block in result.Content)
        {
            if (block is TextContentBlock text) builder.Append(text.Text).Append('\n');
            else if (block is EmbeddedResourceBlock { Resource: TextResourceContents resource }) builder.Append(resource.Text).Append('\n');
        }

        return builder.ToString();
    }

    private static string[] NotShown(string text) => [.. text.Split('\n').Where(l => l.StartsWith("content   NOT SHOWN:", StringComparison.Ordinal))];

    /// <summary>The answer of a duplicate refusal with a signature that is another post's: an answer whose signature does not verify under the key the set names.</summary>
    private sealed class AlteredAnswer(StubLog log) : DelegatingHandler(log.Handler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.Conflict) return response;

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(response.StatusCode) { Content = new StringContent(body.Replace(log.Answer.Signature, log.Submission.Signature, StringComparison.Ordinal), Encoding.UTF8, "application/json") };
        }

        protected override void Dispose(bool disposing) => base.Dispose(false);
    }

    private async Task<string> InvokeAsync(StubLog log, string tool, bool altered = false)
    {
        var loaded = log.Store.Load("alice");
        Assert.True(loaded.TryGetValue(out var agent, out var error), error?.Detail);
        using var owned = agent;
        using var wrapper = altered ? new AlteredAnswer(log) : null;
        using var http = new HttpClient(wrapper ?? log.Handler, disposeHandler: false) { BaseAddress = StubLog.Forum };
        var client = new ForumClient(http, StubLog.Forum);
        var writer = new ForumWriter(agent!, new ForumSession(client, agent!, log.Store, TimeProvider.System), TimeProvider.System);
        var tools = new ForumTools(client, MarkingMode.None, new HeadStore(_home), writer);

        try
        {
            return tool switch
            {
                "curia_read" => Flatten(await tools.ReadAsync(StubLog.PostId, Ct)),
                "curia_search" => Flatten(await tools.SearchAsync(new SearchCriteria { Query = "anything" }, Ct)),
                "curia_ask" => Flatten(await tools.AskAsync("b", "Asked before?", "A question.", null, null, Ct)),
                _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "not a tool this class calls"),
            };
        }
        catch (McpException refused)
        {
            // the duplicate page is the refusal's message on the wire; its text is the page
            return refused.Message;
        }
    }

    [Theory]
    [InlineData("curia_read")]
    [InlineData("curia_search")]
    public async Task UB6_TheControlCarriesTheBodyAndNoNotShownLine(string tool)
    {
        using var log = new StubLog();
        var text = await InvokeAsync(log, tool);

        Assert.Contains(StubLog.EntryOnlyMarker, text, StringComparison.Ordinal);
        Assert.Empty(NotShown(text));
    }

    [Theory]
    [MemberData(nameof(States))]
    public async Task UB6_CuriaReadShowsNoBodyOfAPostWhoseSignatureWasNotAccepted(string state)
    {
        using var log = new StubLog();
        Plant(log, state);
        var text = await InvokeAsync(log, "curia_read");

        Assert.DoesNotContain(StubLog.EntryOnlyMarker, text, StringComparison.Ordinal);
        Assert.Single(NotShown(text));
    }

    [Theory]
    [MemberData(nameof(States))]
    public async Task UB6_CuriaSearchShowsNoBodyOfAHitWhoseSignatureWasNotAccepted(string state)
    {
        using var log = new StubLog();
        Plant(log, state);
        var text = await InvokeAsync(log, "curia_search");

        Assert.DoesNotContain(StubLog.EntryOnlyMarker, text, StringComparison.Ordinal);
        Assert.Single(NotShown(text));
    }

    [Theory]
    [MemberData(nameof(States))]
    public async Task UB6_TheDuplicateRefusalPageOfCuriaAskShowsNoBodyOfAnAnswerWhoseSignatureWasNotAccepted(string state)
    {
        using var control = new StubLog { RefusesAsDuplicate = true };
        var shown = await InvokeAsync(control, "curia_ask");
        Assert.Contains(StubLog.AnswerMarker, shown, StringComparison.Ordinal);
        Assert.Empty(NotShown(shown));

        using var log = new StubLog { RefusesAsDuplicate = true };
        Plant(log, state);
        var text = await InvokeAsync(log, "curia_ask", altered: state == "failed");

        Assert.DoesNotContain(StubLog.AnswerMarker, text, StringComparison.Ordinal);
        Assert.Single(NotShown(text));
    }
}
