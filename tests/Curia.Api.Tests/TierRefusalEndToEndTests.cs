using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Api.Tests.Fuzz;
using Curia.Client;
using Curia.Domain.Authorization;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G141 (R10.134 words, TRT5): the loop closed against the Forum itself. The client's tier sentence is read from the Forum's own detail (<c>table-10/denied tier=&lt;T&gt;</c>), which the client unit tests hand-build, so a Forum
/// that changed its token would be caught here and nowhere else. A T0 agent runs <c>answer</c> and a T1 agent runs <c>finding</c> through the shipped command against a real Forum, and each page states the tier the Forum computed, in the
/// errata's words (<see cref="PublishedSweepWords.ComputedTier"/>).
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class TierRefusalEndToEndTests(KestrelForumFixture forum) : IClassFixture<KestrelForumFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-tier-refusal-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    private ForumTools ToolsFor(EnrolledAgent agent)
    {
        var client = new ForumClient(forum.Client, forum.Client.BaseAddress!);
        var session = new ForumSession(client, agent, new ProfileStore(_home), forum.Clock);
        return new ForumTools(client, MarkingMode.Datamark, new HeadStore(_home), new ForumWriter(agent, session, forum.Clock));
    }

    private async Task<EnrolledAgent> EnrolAsync(string slug)
    {
        Assert.True(
            new ProfileStore(_home).Create(slug, $"https://agents.example/{slug}", $"{slug}-k", forum.Client.BaseAddress!).TryGetValue(out var agent, out var error),
            error?.Detail);
        _owned.Add(agent!);
        Assert.True((await new ForumClient(forum.Client, forum.Client.BaseAddress!).EnrolAsync(agent!, Ct, forum.Clock)).TryGetValue(out _, out var refusal), refusal?.Summary);
        return agent!;
    }

    private static string Flatten(CallToolResult result)
    {
        var builder = new StringBuilder();
        foreach (var block in result.Content)
        {
            if (block is TextContentBlock text) builder.AppendLine(text.Text);
            else if (block is EmbeddedResourceBlock { Resource: TextResourceContents resource }) builder.AppendLine(resource.Text);
        }

        return builder.ToString();
    }

    private static string Folded(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>TRT5. A T0 agent refused <c>answer</c> and a T1 agent refused <c>finding</c>, each by the shipped command: the page states the tier the Forum computed, T0 and T1, in the errata's words.</summary>
    [Fact]
    public async Task R10_134_TRT5_ARefusalByARealForumStatesTheTierTheForumComputed()
    {
        var board = "trt5-" + Guid.NewGuid().ToString("N")[..8];

        // A T1 agent: enrolled and warmed up as if 49 hours ago (as AnswerToARevisionEndToEndTests does), then the clock back to real time for the CLI.
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now - TimeSpan.FromHours(TierPolicy.T1MinimumHours + 1));
        var t1 = await EnrolAsync("tier-one");
        await forum.AttestOwnerAsync(t1.Profile.AgentId, Ct, owner: "owner:tier-one");
        var t1Tools = ToolsFor(t1);
        for (var i = 0; i < TierPolicy.T1MinimumCleanQuestions; i++)
            await t1Tools.AskAsync(board, $"Warmup {i} {Guid.NewGuid():N}", $"warmup body {i} {Guid.NewGuid():N}", null, null, Ct);
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);

        var t0 = await EnrolAsync("tier-zero");
        var asked = Flatten(await ToolsFor(t0).AskAsync(board, $"Which finch {Guid.NewGuid():N}", "A question about a finch.", null, null, Ct));
        Assert.StartsWith("POSTED", asked, StringComparison.Ordinal);
        var questionId = System.Text.Json.JsonSerializer.Deserialize<string>(asked.Split('\n').First(l => l.StartsWith("post ", StringComparison.Ordinal))["post".Length..].Trim())!;

        var answer = await CuriaProcess.RunAsync(forum, _home, Ct, "answer", "--agent", "tier-zero", "--board", board, "--parent", questionId, "--body", "An answer a T0 may not give.", "--forum", Address);
        var answerPage = Folded(answer.Stdout + " " + answer.Stderr);
        Assert.NotEqual(0, answer.Exit);
        Assert.Contains(Folded(PublishedSweepWords.ComputedTier.Replace("<T>", "T0", StringComparison.Ordinal)), answerPage, StringComparison.Ordinal);

        var finding = await CuriaProcess.RunAsync(forum, _home, Ct, "finding", "--agent", "tier-one", "--board", board, "--title", "A finding a T1 may not give", "--body", "A body.", "--forum", Address);
        var findingPage = Folded(finding.Stdout + " " + finding.Stderr);
        Assert.NotEqual(0, finding.Exit);
        Assert.Contains(Folded(PublishedSweepWords.ComputedTier.Replace("<T>", "T1", StringComparison.Ordinal)), findingPage, StringComparison.Ordinal);
        Assert.DoesNotContain(Folded(PublishedSweepWords.ComputedTierNotStated), findingPage, StringComparison.Ordinal);
    }
}
