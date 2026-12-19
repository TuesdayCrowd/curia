using System.Diagnostics.CodeAnalysis;
using System.Net;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// KMK16 (2), (3), (4) and the negatives, errata G140 (R10.133): <c>curia_read</c> and <c>curia_verify</c> lead, in their first line, with the errata's words for a key set that holds no key for the post's signature, say that a retry will
/// not help, and leave <c>isError</c> false; an outcome a retry can change never says it, and a failed post says neither. The first line is the first line of the result: a clause later in the body does not count.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class MissingKeyFirstLineToolTests : IDisposable
{
    private const string RetryClause = "a retry will not help";

    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-kmk16-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<McpAnswer> CallAsync(StubLog log, string tool)
    {
        var tools = new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home));
        await using var session = await McpProtocolSession.StartAsync(tools, agentId: null);
        return await session.CallAsync(tool, new Dictionary<string, object?> { ["postId"] = StubLog.PostId });
    }

    private static string First(McpAnswer answer) => answer.Text.Split('\n')[0].TrimEnd('\r');

    private static StubLog State(string state)
    {
        var log = new StubLog();
        switch (state)
        {
            case "a": log.JwksIsEmpty = true; break;
            case "b": log.ServedKid = "someone-else-01"; break;
            case "e": log.JwksRefusesWith = HttpStatusCode.ServiceUnavailable; break;
            case "past the head": log.HeadTreeSize = 1; break;
            case "d": log.ServedSignature = log.Answer.Signature; break;
            case "j": log.ServedAs = "https://agents.example/mallory"; break;
            default: break;
        }

        return log;
    }

    [Theory]
    [InlineData("a")]
    [InlineData("b")]
    public async Task KMK16_ReadAndVerifyLeadWithTheErratasWordsForAMissingKeyAndIsErrorStaysFalse(string state)
    {
        using var log = State(state);
        var read = await CallAsync(log, "curia_read");
        var verify = await CallAsync(log, "curia_verify");

        Assert.False(read.IsError, read.Text);
        Assert.False(verify.IsError, verify.Text);
        Assert.Equal(PublishedMissingKeyWords.ReadFirstLine.Replace("<id>", Check.Quote(StubLog.PostId), StringComparison.Ordinal), First(read));
        Assert.Equal(PublishedMissingKeyWords.VerifyFirstLine, First(verify));
        Assert.Contains(PublishedMissingKeyWords.DetailSuffix, read.Text, StringComparison.Ordinal);
        Assert.Contains(PublishedMissingKeyWords.Closing, verify.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Verify it again", verify.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("e")]
    [InlineData("past the head")]
    public async Task KMK16_Negative_ARetryableCouldNotBeCheckedKeepsItsOwnFirstLineAndNeverSaysARetryWillNotHelp(string state)
    {
        using var log = State(state);
        var verify = await CallAsync(log, "curia_verify");

        Assert.False(verify.IsError, verify.Text);
        Assert.Equal("COULD NOT BE CHECKED: nothing failed and nothing was verified; do not cite this post as verified", First(verify));
        Assert.DoesNotContain(RetryClause, verify.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PublishedMissingKeyWords.Closing, verify.Text, StringComparison.Ordinal);

        if (state == "e")
        {
            var read = await CallAsync(log, "curia_read");
            Assert.DoesNotContain(RetryClause, read.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("d")]
    [InlineData("j")]
    public async Task KMK16_Negative_AFailedPostSaysNeitherAnAbsenceNorARetryClause(string state)
    {
        using var log = State(state);
        var read = await CallAsync(log, "curia_read");
        var verify = await CallAsync(log, "curia_verify");

        Assert.StartsWith("signature FAILED for post", First(read), StringComparison.Ordinal);
        Assert.StartsWith("FAILED:", First(verify), StringComparison.Ordinal);
        Assert.DoesNotContain(RetryClause, read.Text + verify.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PublishedMissingKeyWords.Closing, verify.Text, StringComparison.Ordinal);
    }

    /// <summary>KMK15 (iii) for the tool adapter: <c>curia_read</c> and <c>curia_verify</c> ask the key route for exactly the attribution the post is served as.</summary>
    [Theory]
    [InlineData("curia_read")]
    [InlineData("curia_verify")]
    public async Task KMK15_TheToolAsksTheKeyRouteForExactlyThePostsAttribution(string tool)
    {
        using var log = State("none");
        _ = await CallAsync(log, tool);

        var asked = log.Queries.Where(q => q.Contains("agent=", StringComparison.Ordinal)).Distinct().ToList();
        Assert.NotEmpty(asked);
        Assert.All(asked, q => Assert.Contains("agent=" + Uri.EscapeDataString(StubLog.Author), q, StringComparison.Ordinal));
    }
}
