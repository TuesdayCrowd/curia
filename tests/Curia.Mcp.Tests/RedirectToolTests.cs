using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Tests.Shared;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RD6 (errata G157, R11.174): the shipped <c>curia-mcp</c>, run as its own process over stdio so that the handler is the one its composition root builds, answered with a redirect by a
/// Forum on a real socket: the host named is never connected to, and the tool error says what <c>curia</c> says.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RedirectToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(bool IsError, string Text)> CallAsync(Uri forum, string home, string? agent, string tool, Dictionary<string, object?> arguments)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["CURIA_FORUM"] = forum.ToString(),
            ["CURIA_CLIENT_HOME"] = home,
            ["CURIA_MCP_AGENT"] = agent,
            ["CURIA_MCP_MARKING"] = null,
        };

        await using var client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "curia-redirect-probe",
                Command = "dotnet",
                Arguments = [Path.Combine(AppContext.BaseDirectory, "curia-mcp.dll")],
                EnvironmentVariables = environment,
            }),
            cancellationToken: Ct);

        var result = await client.CallToolAsync(tool, arguments, cancellationToken: Ct);
        return (result.IsError ?? false, string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text)));
    }

    [Theory]
    [InlineData("curia_read")]
    [InlineData("curia_ask")]
    public async Task R11_174_RD6_TheMcpAdapterFollowsNoRedirectAndSaysWhatTheCliSays(string tool)
    {
        using var forum = new RedirectStandIn();
        using var witness = new RedirectStandIn();
        using var log = new StubLog(forum: forum.Address);
        using var backend = new HttpMessageInvoker(log.Handler, disposeHandler: false);
        var writing = tool == "curia_ask";
        var act = writing ? "/v1/posts" : "/v1/posts/" + StubLog.PostId;
        forum.Answer = async r => r.Path == act
            ? Answered.Redirect(307, witness.Origin + r.Path)
            : await RedirectStandIn.ForwardAsync(backend, r, Ct);

        var arguments = writing
            ? new Dictionary<string, object?> { ["board"] = "b", ["title"] = "A title?", ["body"] = "A body." }
            : new Dictionary<string, object?> { ["postId"] = StubLog.PostId };

        var (isError, text) = await CallAsync(forum.Address, log.Home, writing ? "alice" : null, tool, arguments);

        Assert.Equal(0, witness.Connections);
        Assert.True(isError, text);
        Assert.Contains(
            PublishedRedirectWords.Summary(307, forum.Origin, PublishedTarget.Other, witness.Origin, unknown: writing),
            text,
            StringComparison.Ordinal);
        // A read carried no act: the line must not go on to say that one may have been recorded.
        if (!writing) Assert.DoesNotContain(PublishedRedirectWords.Unknown, text, StringComparison.Ordinal);
    }
}
