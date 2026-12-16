using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G135 (R10.128 words, part b; probe WAT7, the adapter's leg): <c>curia_ask</c>'s duplicate text carries the three lines of the one definition, equal to the errata's spans, in the states the Forum's own flags
/// say: the Forum is <see cref="StubLog"/> behind a handler that rewrites the 409's <c>answers</c> array, and the oracle is the array the probe wrote (accepted, none, unreadable), never the code.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class DuplicateWordsToolTests : IDisposable
{
    private readonly StubLog _log = new() { RefusesAsDuplicate = true };
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-duplicate-served-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Rewrites the body of a <c>409</c> duplicate refusal with <see cref="Edit"/>; every other response passes as it came.</summary>
    private sealed class RefusalEditing(HttpMessageHandler inner, Action<JsonObject> edit) : DelegatingHandler(inner)
    {
        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response is handed to the caller, which owns and disposes it.")]
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Conflict) return response;

            var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!.AsObject();
            edit(document);
            response.Content = new StringContent(document.ToJsonString(), Encoding.UTF8, "application/json");
            return response;
        }
    }

    private ForumTools ToolsEditing(Action<JsonObject> edit)
    {
        var editing = new RefusalEditing(_log.Handler, edit);
        _owned.Add(editing);
        var http = new HttpClient(editing, disposeHandler: false) { BaseAddress = StubLog.Forum };
        _owned.Add(http);
        var client = new ForumClient(http, StubLog.Forum);
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        return new ForumTools(client, MarkingMode.None, new HeadStore(_home), new ForumWriter(agent!, new ForumSession(client, agent!, _log.Store, TimeProvider.System), TimeProvider.System));
    }

    private static string Preamble(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static string Line(string text, string label) => text.Split('\n').Single(l => l.StartsWith(label, StringComparison.Ordinal))[label.Length..].Trim();

    private static void Accept(JsonObject d, bool accepted) => d["answers"]!.AsArray()[0]!.AsObject()["accepted"] = accepted;

    private static void Unreadable(JsonObject d) => d["answers"]!.AsArray().Add(JsonNode.Parse("{\"post_id\":7}"));

    /// <summary>WAT7 (MCP): the three lines equal the errata's spans in the four states of WAT9.</summary>
    [Fact]
    public async Task WAT7_TheThreeLinesEqualTheErratasSpansInEveryState()
    {
        var states = new (Action<JsonObject> Edit, string Accepted)[]
        {
            (d => Accept(d, true), PublishedWordsAfter15.AcceptedOne(Curia.Canon.Json.DisplayLiteral.Of(StubLog.AnswerPostId))),
            (d => Accept(d, false), PublishedWordsAfter15.AcceptedNone(1)),
            (d => { Accept(d, false); Unreadable(d); }, PublishedWordsAfter15.AcceptedNotStated(1)),
            (d => { Accept(d, true); Unreadable(d); }, PublishedWordsAfter15.AcceptedOne(Curia.Canon.Json.DisplayLiteral.Of(StubLog.AnswerPostId))),
        };

        foreach (var (edit, accepted) in states)
        {
            var preamble = Preamble(await ToolsEditing(edit).AskAsync("b", "Seen before?", "Probably.", null, null, TestContext.Current.CancellationToken));
            Assert.Equal(PublishedWordsAfter15.Recorded(), Line(preamble, "recorded"));
            Assert.Equal(accepted, Line(preamble, "accepted"));
            Assert.Equal(PublishedWordsAfter15.AddLine("curia_comment with parentPostId " + Curia.Canon.Json.DisplayLiteral.Of(StubLog.PostId)), Line(preamble, "to add"));
        }
    }
}
