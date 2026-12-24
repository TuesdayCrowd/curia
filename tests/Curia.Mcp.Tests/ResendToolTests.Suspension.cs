using System.Net;
using System.Text;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// R4.56 and R10.149 (errata G163, second part): what <c>curia-mcp</c> says and does when the Forum answers that the operator has suspended this agent. The words are read from the errata.
/// </summary>
public sealed partial class ResendToolTests
{
    private const string Retrying = "Retrying will not change this";

    private static HttpResponseMessage? Suspended(HttpRequestMessage request, bool atToken)
    {
        if (atToken)
        {
            return request.RequestUri!.AbsolutePath == "/oauth/token"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent($$"""{"error":"invalid_client","error_description":"{{PublishedSuspensionWords.TokenDescription}}"}""", Encoding.UTF8, "application/json"),
                }
                : null;
        }

        return request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal)
            ? Problem(403, "curia/agent/suspended", PublishedSuspensionWords.ProblemTitle, PublishedSuspensionWords.ProblemDetail)
            : null;
    }

    private static void Says(List<string> problems, string name, string expected, string actual)
    {
        if (!actual.Contains(Fold(expected), StringComparison.Ordinal)) problems.Add($"{name}: expected \"{expected}\" in \"{actual}\"");
    }

    private static void Never(List<string> problems, string name, string unwanted, string actual)
    {
        if (actual.Contains(unwanted, StringComparison.Ordinal)) problems.Add($"{name}: \"{unwanted}\" in \"{actual}\"");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R10_149_MCS1_ARefusedFirstSendNamesToolsAndKeepsNoAct(bool atToken)
    {
        var problems = new List<string>();
        foreach (var tool in PostTools.Where(t => t != "curia_revise"))
        {
            using var log = new StubLog();
            var kit = KitOver(log);
            kit.Handler.Intercept = (r, _) => Task.FromResult(Suspended(r, atToken));
            var (isError, text) = await CallAsync(PostTool(tool, kit.Tools));

            if (!isError) problems.Add($"{tool}: not an error");
            Says(problems, tool, PublishedSuspensionWords.ToolLine, text);
            Says(problems, tool, PublishedSuspensionWords.ToolNotKept, text);
            Never(problems, tool, Retrying, text);
            Never(problems, tool, "curia resend", text);
            if (Directory.Exists(kit.ActsDirectory) && Directory.GetFiles(kit.ActsDirectory).Length != 0) problems.Add($"{tool}: an act is kept");
        }

        None(problems, "the tool line and the not-kept sentence, and no kept act");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R10_149_MCS2_ARefusedResendKeepsTheActAndNamesTheTools(bool atToken)
    {
        using var log = new StubLog();
        var kit = KitOver(log);
        kit.Handler.Intercept = (r, _) => Task.FromResult(IsSubmission(r) ? Problem(503, "curia/store/unavailable") : null);
        await CallAsync(PostTool("curia_ask", kit.Tools));
        var file = Assert.Single(Directory.GetFiles(kit.ActsDirectory));
        var digest = "sha256:" + Path.GetFileNameWithoutExtension(file)[^64..];

        // A second kit for a token asked for: the first one holds the token it was issued.
        var resending = atToken ? KitOver(log) : kit;
        if (atToken)
        {
            var token = Path.Combine(Path.GetDirectoryName(kit.ActsDirectory)!, "token.json");
            if (File.Exists(token)) File.Delete(token);
        }

        resending.Handler.Intercept = (r, _) => Task.FromResult(Suspended(r, atToken));
        var (isError, text) = await CallAsync(() => resending.Tools.ResendAsync(digest, Ct));

        var problems = new List<string>();
        if (!isError) problems.Add("not an error");
        Says(problems, "resend", PublishedSuspensionWords.ToolLine, text);
        Says(problems, "resend", PublishedSuspensionWords.ToolStillKept(digest), text);
        Never(problems, "resend", "was not kept", text);
        Never(problems, "resend", "Nothing was recorded", text);
        Never(problems, "resend", Retrying, text);
        if (Directory.GetFiles(kit.ActsDirectory).Length != 1) problems.Add("the act is not kept");
        None(problems, "the tool line and the still-kept sentence, and the act kept");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R10_149_MCS3_ARefusedFlagAndKeyReadingSayIt(bool atToken)
    {
        using var log = new StubLog();
        var kit = KitOver(log);
        kit.Handler.Intercept = (r, _) => Task.FromResult(Suspended(r, atToken));
        var (isError, text) = await CallAsync(() => kit.Tools.FlagAsync(StubLog.PostId, "spam", "a rationale", Ct));

        var problems = new List<string>();
        if (!isError) problems.Add("not an error");
        Says(problems, "flag", PublishedSuspensionWords.ToolLine, text);
        Never(problems, "flag", Retrying, text);
        Never(problems, "flag", "signed act", text);
        None(problems, "the tool line");
    }
}
