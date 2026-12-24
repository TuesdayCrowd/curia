using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R4.56 and R10.149 (errata G163, second part): what <c>curia</c> says and does when the Forum answers that the operator has suspended this agent, run as the real command against a Forum on a loopback
/// socket. Every sentence is read from the errata.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class SuspensionWordsTests
{
    private const string Retrying = "Retrying will not change this";

    public enum Where { Token, Route }

    private static void Suspend(ListenerForum forum, Where where)
    {
        if (where == Where.Token)
            forum.Token = () => (401, $$"""{"error":"invalid_client","error_description":"{{PublishedSuspensionWords.TokenDescription}}"}""");
        else
            forum.Answer = (method, path) => Route(method, path, 403, "curia/agent/suspended");
    }

    private static (int, string) Route(string method, string path, int status, string type) =>
        method == "GET" && path is "/v1/boards" or "/v1/jwks"
            ? (404, """{"type":"curia/request/no-route","title":"No route","detail":null}""")
            : (status, $$"""{"type":"{{type}}","title":"A title","detail":"a detail"}""");

    private static string[] Ask(ListenerForum forum) =>
        ["ask", "--forum", forum.Address.ToString().TrimEnd('/'), "--board", "b", "--title", "A title?", "--body", "A body."];

    private static string ActsOf(CliHome home) => Path.Combine(new ProfileStore(home.Path).DirectoryFor("alice"), "acts");

    private static string[] Kept(CliHome home) => Directory.Exists(ActsOf(home)) ? Directory.GetFiles(ActsOf(home)) : [];

    private static void Holds(List<string> problems, string name, string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal)) problems.Add($"{name}: expected \"{expected}\"");
    }

    private static void Lacks(List<string> problems, string name, string unwanted, string actual)
    {
        if (actual.Contains(unwanted, StringComparison.Ordinal)) problems.Add($"{name}: holds \"{unwanted}\"");
    }

    private static void None(List<string> problems, string printed)
    {
        if (problems.Count > 0) Assert.Fail(string.Join(Environment.NewLine, problems) + Environment.NewLine + "--- printed ---" + Environment.NewLine + printed);
    }

    [Theory]
    [InlineData(Where.Token)]
    [InlineData(Where.Route)]
    public async Task R10_149_CLS1_ARefusedFirstSendSaysItAndKeepsNoAct(Where where)
    {
        using var forum = new ListenerForum { Boards = ["b"] };
        using var home = new CliHome(forum.Address);
        Suspend(forum, where);

        var (exit, stdout, stderr) = await home.RunAsync(Ask(forum));

        var problems = new List<string>();
        if (exit != 4) problems.Add($"exit {exit}, expected 4");
        Holds(problems, "the line", PublishedSuspensionWords.Line, stderr);
        Holds(problems, "not kept", PublishedSuspensionWords.NotKept, stderr);
        Holds(problems, "the status", where == Where.Token ? "HTTP 401, problem type \"invalid_client\"" : "HTTP 403, problem type \"curia/agent/suspended\"", stderr);
        Lacks(problems, "retrying", Retrying, stderr);
        Lacks(problems, "a resend", "curia resend", stdout + stderr);
        if (Kept(home).Length != 0) problems.Add($"{Kept(home).Length} acts kept");
        None(problems, stdout + stderr);
    }

    [Theory]
    [InlineData(Where.Token)]
    [InlineData(Where.Route)]
    public async Task R10_149_CLS2_ARefusedResendKeepsTheActAndSaysWhichCommandSendsIt(Where where)
    {
        using var forum = new ListenerForum { Boards = ["b"] };
        using var home = new CliHome(forum.Address);
        forum.Answer = (method, path) => Route(method, path, 503, "curia/store/unavailable");
        var first = await home.RunAsync(Ask(forum));
        var file = Assert.Single(Kept(home));
        var bytes = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
        var digest = "sha256:" + Path.GetFileNameWithoutExtension(file)[^64..];
        Assert.Contains(digest, first.Stdout + first.Stderr, StringComparison.Ordinal);

        Suspend(forum, where);
        // A token in hand is refused by the route; one asked for is refused by the token endpoint, so the cached one is removed for that case.
        if (where == Where.Token) File.Delete(Path.Combine(new ProfileStore(home.Path).DirectoryFor("alice"), "token.json"));
        var (exit, stdout, stderr) = await home.RunAsync("resend", digest);

        var problems = new List<string>();
        if (exit != 4) problems.Add($"exit {exit}, expected 4");
        Holds(problems, "the line", PublishedSuspensionWords.Line, stderr);
        Holds(problems, "still kept", PublishedSuspensionWords.StillKept(digest, "alice"), stderr);
        Lacks(problems, "not kept", "was not kept", stderr);
        Lacks(problems, "nothing recorded", "Nothing was recorded", stderr);
        Lacks(problems, "retrying", Retrying, stderr);
        var after = Assert.Single(Kept(home));
        if (!(await File.ReadAllLinesAsync(after, TestContext.Current.CancellationToken))[1].Equals(bytes[1], StringComparison.Ordinal)) problems.Add("the kept bytes changed");
        None(problems, stdout + stderr);
    }

    [Theory]
    [InlineData(Where.Token)]
    [InlineData(Where.Route)]
    public async Task R10_149_CLS3_ARefusedReadAndAFlagSayItAndSayNothingWasKept(Where where)
    {
        using var forum = new ListenerForum { Boards = ["b"] };
        using var home = new CliHome(forum.Address);
        Suspend(forum, where);
        var at = forum.Address.ToString().TrimEnd('/');

        var problems = new List<string>();
        var printed = new StringBuilder();
        foreach (var args in new string[][] { ["budget", "--forum", at], ["flag", "01TESTPOSTID0000000000000A", "--forum", at, "--kind", "spam", "--rationale", "A rationale."] })
        {
            var (exit, stdout, stderr) = await home.RunAsync(args);
            printed.Append(args[0]).AppendLine().Append(stdout).Append(stderr);
            if (exit != 4) problems.Add($"{args[0]}: exit {exit}, expected 4");
            Holds(problems, args[0], PublishedSuspensionWords.Line, stderr);
            Lacks(problems, args[0], Retrying, stderr);
            Lacks(problems, args[0], "signed act", stderr);
        }

        None(problems, printed.ToString());
    }

    [Theory]
    [InlineData("A description of something else")]
    [InlineData("This agent is suspended by the Forum's operator.")]
    public async Task R10_149_CLS4_OnlyTheOneDescriptionIsASuspension(string description)
    {
        using var forum = new ListenerForum { Boards = ["b"] };
        using var home = new CliHome(forum.Address);
        forum.Token = () => (401, $$"""{"error":"invalid_client","error_description":"{{description}}"}""");

        var (exit, _, stderr) = await home.RunAsync(Ask(forum));

        Assert.Equal(8, exit);
        Assert.DoesNotContain("SUSPENDED", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Where.Token)]
    [InlineData(Where.Route)]
    public async Task R10_149_CLS5_ARotationRefusedForASuspensionKeepsTheNewKey(Where where)
    {
        using var rig = KeyActRig.Create();
        if (where == Where.Token)
            rig.Double.Token = (HttpStatusCode.Unauthorized, $$"""{"error":"invalid_client","error_description":"{{PublishedSuspensionWords.TokenDescription}}"}""");
        else
            rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.Forbidden, KeyActDouble.Problem("curia/agent/suspended", PublishedSuspensionWords.ProblemTitle, PublishedSuspensionWords.ProblemDetail)));

        var (exit, stdout, stderr) = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, TestContext.Current.CancellationToken));

        var profile = rig.Profile();
        var problems = new List<string>();
        if (exit != 4) problems.Add($"exit {exit}, expected 4");
        Holds(problems, "the line", PublishedSuspensionWords.Line, stderr);
        Lacks(problems, "retrying", Retrying, stderr);
        var pending = profile.Pending;
        if (pending.Length != 1 || pending[0].Kind != LifecycleAct.Rotation) problems.Add($"{pending.Length} pending acts kept, expected one rotation");
        else
        {
            Holds(problems, "the kept key", PublishedSuspensionWords.KeptKey("\"" + pending[0].Kid + "\"", "\"a-0000abcd\""), stderr);
            if (!profile.Retained.Any(k => k.Kid == pending[0].Kid)) problems.Add("the new key is not held");
        }

        if (profile.Kid != "a-0000abcd") problems.Add($"the profile signs with {profile.Kid}");
        None(problems, stdout + stderr);
    }
}
