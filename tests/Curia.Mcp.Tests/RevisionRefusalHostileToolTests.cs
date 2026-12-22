using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RV3 (errata G152, R11.47 (rev.); defect D156, its second site): <c>curia_revise</c> of a post the stub serves as superseded by a successor whose post id is not of the store's form prints the
/// not-an-id sentence of R11.47 words (rev.), no command and no code span, the value only as its one display literal, and sends nothing; a store id prints the honest sentence with <c>curia read '&lt;id&gt;'</c>.
/// (The tool is registered only for a session with an agent, so there is no read-only configuration to drive.)
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RevisionRefusalHostileToolTests : IDisposable
{
    private static readonly string Digest = "sha256:" + new string('7', 64);
    private readonly List<IDisposable> _owned = [];
    private readonly List<string> _homes = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        foreach (var home in _homes) Directory.Delete(home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Shorten(string text) => text.Length <= 220 ? text : text[..220] + "...";

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private async Task<(CallToolResult Result, StubLog Log)> ReviseAsync(string id)
    {
        var log = new StubLog();
        _owned.Add(log);
        log.SupersededBy = [new Successor(Digest, id)];
        Assert.True(log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var home = Directory.CreateTempSubdirectory("curia-mcp-rv3-").FullName;
        _homes.Add(home);
        var session = new ForumSession(log.Client(), agent!, log.Store, TimeProvider.System);
        var tools = new ForumTools(log.Client(), MarkingMode.Datamark, new HeadStore(home), new ForumWriter(agent!, session, TimeProvider.System));
        return (await tools.ReviseAsync(StubLog.PostId, "A corrected body.", null, null, null, TestContext.Current.CancellationToken), log);
    }

    [Fact]
    public async Task R11_47_RV3_ReviseOfAPostWithAHostileSuccessorPrintsNoCommand()
    {
        var problems = new List<string>();
        var values = HostileDigestValues.HostilePostIds().Append(("1 MiB", new string('a', 1_048_000))).ToList();
        var ran = 0;
        var skipped = new List<string>();
        foreach (var (name, value) in values)
        {
            if (HostileDigestValues.Sendable(value) is not { } sendable || sendable != value)
            {
                skipped.Add(name);
                continue;
            }

            ran++;
            var (result, log) = await ReviseAsync(value);
            var text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));
            var literal = PublishedRecheckFormWords.Shown(value);
            var expected = PublishedRecheckFormWords.RevisionNotAnId.Replace("<value>", literal, StringComparison.Ordinal);
            if (result.IsError != true) problems.Add($"{name}: not an error");
            if (!string.Equals(text, expected, StringComparison.Ordinal)) problems.Add($"{name}: not the published sentence: {Shorten(text)}");
            var rest = text.Replace(literal, string.Empty, StringComparison.Ordinal);
            if (rest.Contains("curia read", StringComparison.Ordinal) || rest.Contains('`', StringComparison.Ordinal)) problems.Add($"{name}: a command or a span is printed outside the literal");
            if (text.Length > 1000) problems.Add($"{name}: the sentence is {text.Length} characters, not bounded");
            if (Occurrences(text, literal) != 1) problems.Add($"{name}: the literal is written {Occurrences(text, literal)} times");
            if (log.WrittenBodies.Count != 0 || log.Requests.Contains("POST /v1/posts")) problems.Add($"{name}: a write reached the Forum");
        }

        HostileDigestValues.AssertRanAgainstTheList("RV3 (curia_revise)", values.Count, ran, skipped, "empty", "unpaired surrogate");

        foreach (var id in new[] { HostileDigestValues.StoreId })
        {
            var (result, log) = await ReviseAsync(id);
            var text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));
            var honest = result.IsError == true && string.Equals(text, PublishedRecheckFormWords.RevisionHonest(DisplayLiteral.Of(id), id), StringComparison.Ordinal);
            if (!honest) problems.Add($"control {id}: {Shorten(text)}");
            if (log.WrittenBodies.Count != 0) problems.Add($"control {id}: a write reached the Forum");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }
}
