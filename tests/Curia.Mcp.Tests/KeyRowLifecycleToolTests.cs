using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G154 (R6.84, R10.145) through the tools: a key row the client cannot read makes <c>curia_read</c> show no content and <c>curia_verify</c> report could not be checked on the three lines, and the
/// <c>curia_verify</c> description and closing say of the lifecycle only what was read. The sentences are read from the errata.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyRowLifecycleToolTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-keyrow-mcp-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static string Flag(string keySet) => keySet.Replace("\"curia_status\":\"active\"", "\"curia_status\":7", StringComparison.Ordinal);

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.Select(block => block switch
    {
        TextContentBlock text => text.Text,
        EmbeddedResourceBlock { Resource: TextResourceContents resource } => resource.Text,
        _ => string.Empty,
    })).Replace("\r\n", "\n", StringComparison.Ordinal);

    private async Task<string> RunAsync(StubLog log, Func<ForumTools, Task<CallToolResult>> call)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        using var owned = agent;
        var writer = new ForumWriter(agent!, new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System), TimeProvider.System);
        return Text(await call(new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home), writer)));
    }

    [Fact]
    public async Task R6_84_CuriaReadShowsNoContentOfAPostUnderAnUnreadableKeyRow()
    {
        using var log = new StubLog { KeySetEdit = Flag };

        var text = await RunAsync(log, tools => tools.ReadAsync(StubLog.PostId, TestContext.Current.CancellationToken));

        Assert.Contains(PublishedLifecycleWords.NotShown, text, StringComparison.Ordinal);
        Assert.DoesNotContain(StubLog.EntryOnlyMarker, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R6_84_CuriaVerifyReportsTheCauseOnTheSignatureKeyAndLifecycleLines()
    {
        using var log = new StubLog { KeySetEdit = Flag };

        var text = await RunAsync(log, tools => tools.VerifyAsync(StubLog.PostId, null, TestContext.Current.CancellationToken));

        var entry = "curia_status (" + PublishedLifecycleWords.NotAString + ")";
        var kid = Curia.Canon.Json.DisplayLiteral.Of("alice-1");
        foreach (var line in new[]
        {
            PublishedLifecycleWords.SignatureLine("alice-1", entry),
            PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeyLine, ("<entries>", entry), ("<kid>", kid)),
            PublishedLifecycleWords.Fill(PublishedLifecycleWords.LifecycleLine, ("<entries>", entry), ("<kid>", kid)),
        })
            Assert.Contains(line, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R10_145_TheClosingSaysWhatWasRead()
    {
        using var log = new StubLog();

        var text = await RunAsync(log, tools => tools.VerifyAsync(StubLog.PostId, null, TestContext.Current.CancellationToken));

        Assert.Contains(PublishedLifecycleWords.Closing, text, StringComparison.Ordinal);
    }

    [Fact]
    public void R10_145_TheToolDescriptionSaysWhatIsRead() =>
        Assert.Contains(PublishedLifecycleWords.ToolDescriptionTail, ToolText.VerifyTemplate, StringComparison.Ordinal);
}
