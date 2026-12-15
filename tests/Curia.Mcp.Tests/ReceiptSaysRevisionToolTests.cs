using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RSR1b, RSR2c and RSR5b (errata G119, R10.119, R11.146) through the MCP tools: the question line of <c>curia_answer</c> and its description, <c>curia_budget</c>'s owner ask and contact line, and the closing
/// of <c>curia_verify</c> over a log that has signed no head. Every sentence is read from the errata and R10.115's spans.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReceiptSaysRevisionToolTests : IDisposable
{
    private const string QuestionId = "01RSRQUESTION00000000000002";

    private static readonly string Open = StubLog.BudgetWithStandingJson.Replace("\"have\":1,\"need\":1,\"met\":true", "\"have\":0,\"need\":1,\"met\":false", StringComparison.Ordinal);

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-rsr-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private ForumTools Tools()
    {
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var writer = new ForumWriter(agent!, new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer);
    }

    /// <summary>
    /// RSR1b. <c>curia_answer</c> to an unrevised question prints exactly one question line, equal to the errata's span; the tool's description says "no revision of the question was reported" and not
    /// <c>, none was reported,</c>; a revised question's line is the SUPERSEDED form. Red on the base: line and description say <c>none was reported</c>.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR1b_TheToolSaysNoRevisionOfTheQuestionWasReported()
    {
        var question = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question about finches", Body = "Which finch is this?" };
        _log.ServePost(QuestionId, question, _log.SignDraft(question), ImmutableArray<Successor>.Empty);
        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");

        var answer = await session.CallAsync("curia_answer", new() { ["parentPostId"] = QuestionId, ["body"] = "It is a goldfinch." });
        Assert.False(answer.IsError, answer.Text);
        var line = Assert.Single(answer.Text.Split('\n'), l => l.StartsWith("question", StringComparison.Ordinal));
        Assert.Equal("question    " + PublishedReceipt.QuestionNoneReported(), line);

        var description = ToolCatalogue.Build(Tools()).Single(t => t.ProtocolTool.Name == "curia_answer").ProtocolTool.Description ?? string.Empty;
        Assert.Contains("no revision of the question was reported", description, StringComparison.Ordinal);
        Assert.DoesNotContain(", none was reported,", description, StringComparison.Ordinal);
    }

    /// <summary>
    /// RSR2c. <c>curia_budget</c> prints the owner ask and then the contact line after the condition rows and before the standing sentence, and reads the contact route once; where the owner is met it reads none and
    /// prints neither. Red on the base: no sentence.
    /// </summary>
    [Fact]
    public async Task R10_119_RSR2c_TheBudgetToolAsksWhereTheOwnerIsUnverifiedAndReadsOnlyThen()
    {
        _log.ContactBody = "{\"operator_contact\":\"mailto:operator@example.org\",\"form\":\"mailto\"}";
        _log.BudgetBody = Open;
        await using var session = await McpProtocolSession.StartAsync(Tools(), "https://agents.example/alice");

        _log.Requests.Clear();
        var open = await session.CallAsync("curia_budget", []);
        Assert.False(open.IsError, open.Text);
        var lines = open.Text.Split('\n').Select(l => l.TrimStart()).ToList();
        var ask = lines.IndexOf(PublishedReceipt.OwnerAsk());
        Assert.True(ask > 0 && lines[ask + 1] == PublishedOperatorContact.PublishedFor("mailto:operator@example.org") && lines[ask + 2].StartsWith("This is today's standing", StringComparison.Ordinal), open.Text);
        Assert.Equal(1, _log.Requests.Count(r => r == "GET /.well-known/curia-operator/v1"));

        _log.BudgetBody = StubLog.BudgetWithStandingJson;
        _log.Requests.Clear();
        var met = await session.CallAsync("curia_budget", []);
        Assert.DoesNotContain(PublishedReceipt.OwnerAsk(), met.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("operator contact", met.Text, StringComparison.Ordinal);
        Assert.Equal(0, _log.Requests.Count(r => r == "GET /.well-known/curia-operator/v1"));
    }

    /// <summary>
    /// RSR5b. <c>curia_verify</c> over a log that has signed no head (a cause other than the head's age) ends with the errata's next-step sentence. Red on the base: it ends with "the line above says what was
    /// missing".
    /// </summary>
    [Fact]
    public async Task R10_119_RSR5b_CuriaVerifyOfANotEstablishedPostSaysWhatToDoNext()
    {
        _log.NoSignedHead = true;
        var text = string.Join(' ', (await new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home)).VerifyAsync(StubLog.PostId, null, TestContext.Current.CancellationToken))
            .Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text).SelectMany(t => t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

        Assert.Contains("COULD NOT BE CHECKED", text, StringComparison.Ordinal);
        Assert.EndsWith(string.Join(' ', PublishedReceipt.NotEstablishedNext().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), text, StringComparison.Ordinal);
    }
}
