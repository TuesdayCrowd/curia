using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// R10.129 (errata G136), NQR3, NQR8 and NQR9 at the adapter: the receipt of <c>curia_ask</c> and of <c>curia_resend</c> carries the near-duplicate line in each state in the published words, with the adapter's own
/// read call, and a receipt that said nothing says <c>NOT STATED</c>; no other tool carries it; a title and a body a Forum plants beside the member are not printed. The words are the errata's
/// (<see cref="PublishedNearWords"/>), compared whitespace-folded; the receipt is the stub's (<see cref="StubLog.ReceiptNearDuplicateJson"/>).
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class NearWordsToolTests : IDisposable
{
    private const string NearId = "01HXNQR8NEARPOST00000000A";
    private const string Model = "bge-small-en-v1.5@1";

    private readonly List<IDisposable> _owned = [];
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-g136-").FullName;

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fold(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    private static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static string[] Folded(string text) => [.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(Fold)];

    private static string Annotated(string extra = "") =>
        $$"""{"state":"annotated","model":"{{Model}}","post_id":"{{NearId}}","digest":"sha256:0000000000000000000000000000000000000000000000000000000000000001","cosine_bp":8841,"annotate_cosine_bp":8500{{extra}}}""";

    private static string None => $$"""{"state":"none","model":"{{Model}}","annotate_cosine_bp":8500}""";

    private static string NotRun => $$"""{"state":"not_run","model":"{{Model}}"}""";

    private static (string? Json, string Line)[] Rows(string kind)
    {
        var id = DisplayLiteral.Of(NearId);
        return
        [
            (Annotated(), Fold(PublishedNearWords.Annotated(id, kind, 8841, 8500, DisplayLiteral.Of(Model), PublishedNearWords.ToolRead(NearId)))),
            (None, Fold(PublishedNearWords.None(kind, 8500, DisplayLiteral.Of(Model)))),
            (NotRun, Fold(PublishedNearWords.NotRun(kind, DisplayLiteral.Of(Model)))),
            (null, Fold(PublishedNearWords.NotStated())),
        ];
    }

    private ForumTools ToolsOver(StubLog log)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var writer = new ForumWriter(agent!, new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System), TimeProvider.System);
        return new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home), writer);
    }

    private static string NearLineOf(string text) =>
        Folded(text).FirstOrDefault(l => l.StartsWith("near_duplicate", StringComparison.Ordinal)) ?? "(no near_duplicate line)";

    private static void Said(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var (e, a) = (string.Join(" | ", expected), string.Join(" | ", actual));
        if (!string.Equals(e, a, StringComparison.Ordinal)) throw new Xunit.Sdk.XunitException($"Expected: {e}{Environment.NewLine}Actual:   {a}");
    }

    /// <summary>NQR8 and NQR3 (adapter half). <c>curia_ask</c>'s receipt carries the line of each state; the not-run receipt says NOT RUN; <c>curia_answer</c>, <c>curia_comment</c> and <c>curia_revise</c> carry none.</summary>
    [Fact]
    public async Task R10_129_NQR8_TheReceiptOfAQuestionCarriesTheNearLineInEveryStateAndNoOtherToolDoes()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (json, line) in Rows("question"))
        {
            using var log = new StubLog { ReceiptNearDuplicateJson = json };
            var result = await ToolsOver(log).AskAsync("b", "A title?", "A body.", null, null, Ct);
            expected.Add($"curia_ask {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: {line}");
            actual.Add($"curia_ask {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: {NearLineOf(Text(result))}");
        }

        using var other = new StubLog { ReceiptNearDuplicateJson = Annotated() };
        var tools = ToolsOver(other);
        var others = new (string Name, CallToolResult Result)[]
        {
            ("curia_answer", await tools.AnswerAsync(StubLog.PostId, "An answer.", null, Ct)),
            ("curia_comment", await tools.CommentAsync(StubLog.PostId, "A comment.", null, Ct)),
            ("curia_revise", await tools.ReviseAsync(StubLog.PostId, "A corrected body.", null, null, null, Ct)),
        };
        foreach (var (name, result) in others)
        {
            expected.Add($"{name}: no near_duplicate line");
            actual.Add($"{name}: {(Text(result).Contains("near_duplicate", StringComparison.Ordinal) ? "a near_duplicate line" : "no near_duplicate line")}");
        }

        Said(expected, actual);
    }

    /// <summary>NQR9 (adapter half). A Forum that plants a title and a body in the member has neither printed.</summary>
    [Fact]
    public async Task R10_129_NQR9_NoTitleOrTextAPostIsPlantedWithIsPrinted()
    {
        const string Title = "Zanzibar-title-4f9c1d";
        const string Body = "Quokka-body-71aa30";
        using var log = new StubLog { ReceiptNearDuplicateJson = Annotated(",\"title\":\"" + Title + "\",\"body\":\"" + Body + "\"") };
        var text = Text(await ToolsOver(log).AskAsync("b", "A title?", "A body.", null, null, Ct));

        Said(
            ["neither planted string is printed", "the annotated line is printed"],
            [text.Contains(Title, StringComparison.Ordinal) || text.Contains(Body, StringComparison.Ordinal) ? "a planted string is printed" : "neither planted string is printed", NearLineOf(text).StartsWith("near_duplicate annotated", StringComparison.Ordinal) ? "the annotated line is printed" : NearLineOf(text)]);
    }

    private static string PlantKept(StubLog log, string kind)
    {
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var loadError), loadError?.Detail);
        using (agent)
        {
            var draft = new PostDraft
            {
                Kind = kind == "question" ? PostKind.Question : PostKind.Finding,
                Board = "b",
                Title = "A title?",
                Body = "A kept body " + Guid.NewGuid().ToString("N"),
            };
            Assert.True(SubmissionBuilder.Build(agent!, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
            KeptActFiles.Plant(Path.Combine(log.Store.DirectoryFor("alice"), "acts"), signed!, kind, HeadStore.Origin(StubLog.Forum), agent!.Profile.AgentId, attempts: 1, lastAnswer: "503", board: "b");
            return signed!.PrefixedDigest;
        }
    }

    private async Task<string> ResentTextAsync(string kind, string? nearJson)
    {
        using var log = new StubLog { ReceiptNearDuplicateJson = nearJson };
        var digest = PlantKept(log, kind);
        return Text(await ToolsOver(log).ResendAsync(digest, Ct));
    }

    /// <summary>NQR8, the resend. <c>curia_resend</c> of a kept question and of a kept finding carries the same line in each state, from the same definition as the first send's.</summary>
    [Fact]
    public async Task R10_129_NQR8_TheReceiptOfAResendCarriesTheSameLineInEveryState()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var kind in new[] { "question", "finding" })
        {
            foreach (var (json, line) in Rows(kind))
            {
                var text = await ResentTextAsync(kind, json);
                expected.Add($"resend {kind} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: {line}");
                actual.Add($"resend {kind} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: {NearLineOf(text)}");
            }
        }

        Said(expected, actual);
    }
}
