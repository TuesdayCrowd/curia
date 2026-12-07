using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Canon.Tests.Json;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// CCL1 (errata G110, R11.137, R10.111): <c>curia_ask</c> of a draft over a cap of R6.39 answers <c>NOT SENT</c> with R10.111's sentence (read from the errata, filled with R6.39's own numbers read from the white paper),
/// makes no request of the Forum at all (no board list, no token, no post), signs nothing the Forum sees and keeps no act. Compared to the errata and not to the adapter, so a copy of the words in it is caught.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AdmitRefusalToolTests : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly List<string> _homes = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        foreach (var home in _homes) Directory.Delete(home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long StringCap => PublishedAdmitLimits.StringLength.Bytes!.Value;

    private static long SubmissionCap => PublishedAdmitLimits.SubmissionSize.Bytes!.Value;

    private static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private ForumTools AliceTools(StubLog log)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var home = Directory.CreateTempSubdirectory("curia-mcp-g110-").FullName;
        _homes.Add(home);
        _owned.Add(agent!);
        var session = new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System);
        return new ForumTools(log.Client(), MarkingMode.Datamark, new HeadStore(home), new ForumWriter(agent!, session, TimeProvider.System));
    }

    /// <summary>The call's result and its text; a refusal thrown after a request was made is reported as the text and no result, so the assertions below fail by name and not by exception.</summary>
    private static async Task<(CallToolResult? Result, string Text)> AskAsync(ForumTools tools, string body, string[]? tags)
    {
        try
        {
            var result = await tools.AskAsync("b", "A title?", body, tags, null, cancellationToken: Ct);
            return (result, Text(result));
        }
        catch (ModelContextProtocol.McpException thrown)
        {
            return (null, "thrown: " + thrown.Message);
        }
    }

    private static string Words(long n) => new string('z', (int)n);

    [Fact]
    public async Task R11_137_CCL1_ABodyOverTheStringCapIsNotSentAndTheForumIsNeverAsked()
    {
        using var log = new StubLog();
        var tools = AliceTools(log);

        var (result, text) = await AskAsync(tools, Words(StringCap + 1), null);
        var acts = Text(await tools.ActsAsync(Ct));

        var problems = new List<string>();
        if (result?.IsError != true) problems.Add("not an error result (a request was made and its refusal was thrown, or the post was taken)");
        if (!text.StartsWith("NOT SENT", StringComparison.Ordinal)) problems.Add($"does not begin NOT SENT: {text}");
        if (!text.Contains(PublishedAdmitWords.StringCap("body", StringCap + 1, StringCap), StringComparison.Ordinal)) problems.Add($"R10.111's string-cap sentence is not on the page:{Environment.NewLine}{text}");
        if (!text.Contains("curia/admit/string-too-long", StringComparison.Ordinal)) problems.Add("the Forum's type is not on the page");
        if (log.Requests.Count != 0) problems.Add($"{log.Requests.Count} request(s) reached the Forum: {string.Join(", ", log.Requests)}");
        if (!acts.Contains("no act is kept", StringComparison.Ordinal)) problems.Add($"curia_acts lists an act: {acts}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task R11_137_CCL1_ASubmissionOverTheSizeCapIsNotSentAndTheForumIsNeverAsked()
    {
        using var log = new StubLog();
        var tools = AliceTools(log);
        var lengths = SizedTags(log, SubmissionCap + 1);

        var (result, text) = await AskAsync(tools, "x", [.. lengths.Select(n => new string('a', (int)n))]);

        var problems = new List<string>();
        if (result?.IsError != true) problems.Add("not an error result (a request was made and its refusal was thrown, or the post was taken)");
        if (!text.StartsWith("NOT SENT", StringComparison.Ordinal)) problems.Add($"does not begin NOT SENT: {text}");
        if (!text.Contains(PublishedAdmitWords.SubmissionCap(SubmissionCap + 1, SubmissionCap), StringComparison.Ordinal)) problems.Add($"R10.111's submission-cap sentence is not on the page:{Environment.NewLine}{text}");
        if (log.Requests.Count != 0) problems.Add($"{log.Requests.Count} request(s) reached the Forum: {string.Join(", ", log.Requests)}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// The four tag lengths that make a <c>curia_ask</c> of body "x" and title "A title?" by alice exactly <paramref name="wire"/> bytes: the length with four one-character tags is measured by building the same draft through
    /// the reference builder (nonce, instant and signature are fixed-width), then three tags take the string cap and the fourth the rest.
    /// </summary>
    private static long[] SizedTags(StubLog log, long wire)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        using var owned = agent;
        var draft = new PostDraft { Kind = Curia.Domain.Content.PostKind.Question, Board = "b", Title = "A title?", Body = "x", Tags = ["a", "a", "a", "a"] };
        Assert.True(SubmissionBuilder.Build(agent!, draft, DateTimeOffset.UtcNow).TryGetValue(out var probe, out var buildError), buildError?.Type);
        var spare = wire - probe!.Wire.Length + 4;
        return [StringCap, StringCap, StringCap, spare - (3 * StringCap)];
    }

    /// <summary>
    /// RDN3 (errata G113, R10.113, R11.140): the adapter's page of an over-cap body carries the remedy (how to split, what it costs) and the adapter's next step, read from the errata, and says neither redact nor retry.
    /// Red on the base: the page ends at "post it as more than one post".
    /// </summary>
    [Fact]
    public async Task R10_113_RDN3_TheToolPageSaysHowToSplitWhatItCostsAndWhatToDoNext()
    {
        using var log = new StubLog();
        var tools = AliceTools(log);

        var (result, text) = await AskAsync(tools, Words(StringCap + 1), null);

        var problems = new List<string>();
        if (result?.IsError != true) problems.Add("not an error result");
        if (!text.Contains(PublishedAdmitWords.StringCap("body", StringCap + 1, StringCap), StringComparison.Ordinal)) problems.Add("the string cap's page (with the remedy) is not on the page");
        if (!text.Contains(PublishedAdmitWords.McpNext(), StringComparison.Ordinal)) problems.Add("the adapter's next step is not on the page");
        if (text.Contains("redact", StringComparison.OrdinalIgnoreCase) || text.Contains("retry", StringComparison.OrdinalIgnoreCase)) problems.Add("the page says redact or retry");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems) + Environment.NewLine + text);
    }
}
