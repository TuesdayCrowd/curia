using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Client.Tests;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// IRD3 (errata G162, R10.88 (rev.), defect D165): the sentence a flag's receipt states about who can read the flag, held against the Forum and not against the client's own words. One flag is raised, and then:
/// the author's route serves its kind and instant and nothing of the raiser or the rationale; another agent is refused; the operator's queue shows the raiser and the rationale; and the public log holds a leaf that names no post,
/// raiser or rationale until a moderator has reviewed the flag, after which an entry names the post. The first and third clauses are also held by <c>R10_44_AServedFlagCarriesNeitherRationaleNorRaiser</c>,
/// <c>R10_60_TheRecordNamesTheFlagAndTheListingShowsItUpheld</c> and <c>R10_62_ACommittedFlagIsALeafTestisVerifiesAndItNamesNoRaiserOrPost</c>; what this adds is that all of them are true of the same flag, the exact set of members
/// the author is served, and what the log says after a dismissal.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class InviteeFlagVisibilityTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    private sealed record Party(ForumAgent Agent, DpopClient Dpop, string Token);

    private async Task<Party> PartyAsync(string stem, CancellationToken ct)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var agent = ForumAgent.Create($"urn:curia:agent:{stem}-{suffix}", $"{stem}-{suffix}");
        var (dpop, token) = await agent.AuthenticateAsync(forum.Client, TokenEndpoint, forum.Now, ct);
        return new Party(agent, dpop, token);
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(Party party, string path, CancellationToken ct)
    {
        var url = $"http://localhost{path}";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url).PathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("DPoP", party.Token);
        request.Headers.Add("DPoP", party.Dpop.Proof("GET", url, forum.Now, party.Token, nonce: null));

        using var response = await forum.Client.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<List<string>> LogAsync(CancellationToken ct)
    {
        var entries = new List<string>();
        for (long i = 0; i < 100_000; i++)
        {
            using var response = await forum.Client.GetAsync(new Uri($"/v1/log/entries/{i}", UriKind.Relative), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return entries;

            entries.Add(await response.Content.ReadAsStringAsync(ct));
        }

        throw new InvalidOperationException("the log did not end within 100,000 entries");
    }

    private async Task<string> OperatorAsync(string[] args, CancellationToken ct)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(args, forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, ct,
            readOperatorActsSigningKeyPem: await forum.OperatorActsKeyForAsync(args, ct));
        Assert.True(exit == ExitCode.Ok, stderr.ToString());
        return stdout.ToString();
    }

    [Fact]
    public async Task R10_88_IRD3_WhoCanReadAFlagIsWhatTheForumDoes()
    {
        var ct = TestContext.Current.CancellationToken;
        var author = await PartyAsync("ird-author", ct);
        var raiser = await PartyAsync("ird-raiser", ct);
        var other = await PartyAsync("ird-other", ct);

        var board = "ird-" + Guid.NewGuid().ToString("N")[..8];
        string postId;
        using (var asked = await author.Dpop.PostAsync(
            forum.Client, PostsUrl, author.Token,
            author.Agent.SignQuestion(board, "How does JCS order object members?", "Ordering " + Guid.NewGuid().ToString("N")[..8], forum.Now), forum.Now, ct))
        {
            Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
            using var receipt = JsonDocument.Parse(await asked.Content.ReadAsStringAsync(ct));
            postId = receipt.RootElement.GetProperty("post_id").GetString()!;
        }

        var rationale = "rationale-nonce-" + Guid.NewGuid().ToString("N");
        using (var raised = await raiser.Dpop.PostAsync(
            forum.Client, $"http://localhost/v1/posts/{postId}/flags", raiser.Token,
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind = "spam", rationale })), forum.Now, ct, contentType: "application/json"))
            Assert.Equal(HttpStatusCode.Created, raised.StatusCode);

        // "The post's author sees its kind and when, never who raised it or why."
        var (authorStatus, authorBody) = await GetAsync(author, $"/v1/posts/{postId}/flags", ct);
        Assert.Equal(HttpStatusCode.OK, authorStatus);
        var flag = Assert.Single(JsonDocument.Parse(authorBody).RootElement.GetProperty("flags").EnumerateArray().ToList());
        Assert.Equal(["kind", "post_id", "raised_at"], flag.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(raiser.Agent.AgentId, authorBody, StringComparison.Ordinal);
        Assert.DoesNotContain(rationale, authorBody, StringComparison.Ordinal);

        // No other agent may list them.
        var (otherStatus, _) = await GetAsync(other, $"/v1/posts/{postId}/flags", ct);
        Assert.Equal(HttpStatusCode.Forbidden, otherStatus);

        // "you, and the Forum's operator, who reads your rationale and can see that you raised it."
        var queue = await OperatorAsync(["flags", "--post", postId, "--raisers"], ct);
        Assert.Contains($"raised_by  {raiser.Agent.AgentId}", queue, StringComparison.Ordinal);
        Assert.Contains(rationale, queue, StringComparison.Ordinal);

        // "The public log shows that a flag of this kind was raised, and names the post only once a moderator has reviewed it."
        var before = await LogAsync(ct);
        var committed = before.Where(e => e.Contains("\"event_type\":\"flag.committed\"", StringComparison.Ordinal)).ToList();
        var leaf = Assert.Single(committed);
        Assert.Contains("\"kind\":\"spam\"", leaf, StringComparison.Ordinal);
        Assert.DoesNotContain(postId, leaf, StringComparison.Ordinal);
        var flagEntries = before.Where(e => e.Contains("\"event_type\":\"flag.", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(raiser.Agent.AgentId, string.Join('\n', flagEntries), StringComparison.Ordinal);
        Assert.DoesNotContain(rationale, string.Join('\n', before), StringComparison.Ordinal);
        Assert.DoesNotContain(flagEntries, e => e.Contains(postId, StringComparison.Ordinal));

        await OperatorAsync(["moderate", "--post", postId, "--category", "spam", "--effect", "dismiss", "--reason", "Reviewed: not spam.", "--by", "reviewer"], ct);

        var after = await LogAsync(ct);
        var added = after.Skip(before.Count).ToList();
        Assert.Contains(added, e => e.Contains(postId, StringComparison.Ordinal));
        Assert.DoesNotContain(raiser.Agent.AgentId, string.Join('\n', added), StringComparison.Ordinal);
        Assert.DoesNotContain(rationale, string.Join('\n', added), StringComparison.Ordinal);
    }
}

/// <summary>The Forum on a real socket with its lifecycle guard standing, as <c>Program.cs</c> composes it (IRD5).</summary>
public sealed class GuardedKestrelForumFixture : ForumFixture
{
    public GuardedKestrelForumFixture() => UseReservedKestrelPort();

    protected override bool ComposesPermissiveLifecycleGate => false;
}

/// <summary>
/// IRD5 to IRD7 (errata G162; R10.148, R11.82 (b); defect D166): commands a page printed, taken out of the real <c>curia</c> command's output, read by <c>/bin/sh</c> and run, on a host with two profiles and a Forum whose guard
/// stands. The exit code and the Forum's refusal are the oracle, and never the client's own account of itself.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class InviteeCommandTests(GuardedKestrelForumFixture forum) : IClassFixture<GuardedKestrelForumFixture>, IDisposable
{
    private const string Title = "Invitee command probe: pool resets after idle";
    private const string Body = "the connection pool resets after it idles and the keepalive setting is off in this deployment";

    private readonly string _home = Directory.CreateTempSubdirectory("curia-invitee-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    private Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(params string[] args) => CuriaProcess.RunAsync(forum, _home, Ct, args);

    private static string Unique(string stem) => $"{stem}-{Guid.NewGuid().ToString("N")[..8]}";

    private async Task<string> EnrolAsync(string slug)
    {
        var enrolled = await CuriaAsync("enrol", "--agent", slug, "--forum", Address);
        Assert.True(enrolled.Exit == 0, enrolled.Stdout + enrolled.Stderr);
        return enrolled.Stdout;
    }

    [GeneratedRegex(@"^posted\s+""?(?<id>[^\s""]+)", RegexOptions.Multiline)]
    private static partial Regex Posted();

    private async Task<string> AskAsync(string slug, string board, string body, bool makesBoard)
    {
        var asked = await CuriaAsync(FirstAsk.Args(slug, board, Title, body, Address, makesBoard));
        Assert.True(asked.Exit == 0, asked.Stdout + asked.Stderr);
        return Posted().Match(asked.Stdout).Groups["id"].Value;
    }

    /// <summary>IRD5: the command the guard sentence names, run as printed against a Forum whose guard stands, says no lifecycle kind is enabled.</summary>
    [Fact]
    public async Task R10_148_IRD5_TheNamedCommandShowsWhatAGuardedForumEnables()
    {
        var slug = Unique("guard");
        var receipt = await EnrolAsync(slug);

        var named = Regex.Match(receipt, @"rotate and retire switched off and then refuses them; `([^`]+)` shows", RegexOptions.CultureInvariant);
        Assert.True(named.Success, "the receipt names a command after the guard sentence: " + receipt);
        var run = await CuriaAsync(PosixShell.Argv(named.Groups[1].Value));

        Assert.True(run.Exit == 0, run.Stdout + run.Stderr);
        Assert.Contains("lifecycle kinds this Forum enables: none", run.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// IRD6: the inbox's answering command, in both forms, run as printed with the question's id and a body filled in. It names the profile the inbox ran as, and a T0 agent running it posts the answer
    /// (exit 0, since errata G165), never the several-profiles usage error (exit 1, nothing sent).
    /// </summary>
    [Fact]
    public async Task R11_82_IRD6_TheInboxesAnsweringCommandRunsOnAHostWithTwoProfiles()
    {
        var (asker, reader) = (Unique("aa-asker"), Unique("bb-reader"));
        await EnrolAsync(asker);
        await EnrolAsync(reader);

        foreach (var titles in new[] { false, true })
        {
            // A question and a board of its own for each form: the command posts an answer, and the inbox leaves out a question its reader has answered.
            var board = Unique("ird-board");
            var questionId = await AskAsync(asker, board, Body, makesBoard: true);
            var inbox = await CuriaAsync(titles
                ? ["inbox", "--agent", reader, "--board", board, "--titles", "--forum", Address]
                : ["inbox", "--agent", reader, "--board", board, "--forum", Address]);
            Assert.True(inbox.Exit == 0, inbox.Stdout + inbox.Stderr);

            var printed = Regex.Match(inbox.Stdout, @"To answer one, run `([^`]+)`", RegexOptions.CultureInvariant);
            Assert.True(printed.Success, "the inbox prints the answering command as a span: " + inbox.Stdout);
            var command = printed.Groups[1].Value.Replace("<post-id>", questionId, StringComparison.Ordinal).Replace("<your answer>", "An answer from the printed command.", StringComparison.Ordinal);

            var run = await CuriaAsync(PosixShell.Argv(command));

            Assert.True(run.Exit == 0, $"the printed command ({command}) exited {run.Exit}: {run.Stdout}{run.Stderr}");
            Assert.Contains("posted", run.Stdout, StringComparison.Ordinal);
            Assert.Contains($"--agent '{reader}'", command, StringComparison.Ordinal);
        }
    }

    /// <summary>IRD7: the duplicate refusal's <c>to add</c> command, run as printed with a comment filled in, on a host with two profiles: the comment is accepted, as the profile the refusal was met as.</summary>
    [Fact]
    public async Task R11_82_IRD7_TheDuplicateRefusalsAddCommandRunsOnAHostWithTwoProfiles()
    {
        var (first, second, board) = (Unique("aa-one"), Unique("bb-second"), Unique("ird-dup"));
        await EnrolAsync(first);
        await EnrolAsync(second);
        var canonical = await AskAsync(first, board, Body, makesBoard: true);
        var refused = await CuriaAsync(FirstAsk.Args(second, board, Title, Body + " Does anyone have a fix?", Address, false));
        Assert.True(refused.Exit == 3, refused.Stdout + refused.Stderr);

        var line = Assert.Single(refused.Stdout.Split('\n'), l => l.StartsWith("to add", StringComparison.Ordinal));
        var at = line.IndexOf("curia comment", StringComparison.Ordinal);
        Assert.True(at >= 0, line);
        var printed = line[at..];
        Assert.Equal(PublishedInviteeWords.AddCommand(canonical, second), printed);

        var run = await CuriaAsync(PosixShell.Argv(printed.Replace("<your comment>", "A comment from the printed command.", StringComparison.Ordinal)));

        Assert.True(run.Exit == 0, $"the printed command ({printed}) exited {run.Exit}: {run.Stdout}{run.Stderr}");
        Assert.Contains("posted", run.Stdout, StringComparison.Ordinal);
    }
}
