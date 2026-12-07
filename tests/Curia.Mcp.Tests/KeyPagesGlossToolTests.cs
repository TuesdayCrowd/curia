using System.Diagnostics.CodeAnalysis;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// KPG12 and KPG13 (errata G102, R11.132): <c>curia_keys</c> prints the gloss lines and the count line of <c>curia keys</c> from the same definition (a text equality with <see cref="KeysReport"/>'s render over the
/// same document, and the errata's sentences held in it, not a re-derivation), and <c>curia-mcp</c> is the version R11.132's paragraph names. Red before: no gloss line, "published through", and the older version.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyPagesGlossToolTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-kpg-").FullName;

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<McpProtocolSession> StartAsync()
    {
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer), writer.Agent.Profile.AgentId, agent);
    }

    /// <summary>KPG12: the tool's text is <see cref="KeysReport"/>'s byte for byte for a key set naming a glossed and a bare row, and holds the errata's gloss line for the first, none for the second, and the count line's addition.</summary>
    [Fact]
    public async Task R11_132_KPG12_CuriaKeysPrintsTheGlossesAndTheCountLineOfCuriaKeys()
    {
        var bare = PublishedKeyPagesWords.BareGroup()[0];
        var gloss = PublishedKeyPagesWords.Glosses().Single(g => g.Predicate == "statement-mismatch").Gloss;
        _log.SkippedMembersJson = $"\"curia_skipped\":[{{\"log_index\":7,\"type\":\"agent.key-retired\",\"predicate\":\"statement-mismatch\"}},{{\"log_index\":9,\"type\":\"agent.key-bound\",\"predicate\":\"{bare}\"}}],\"curia_skipped_total\":2";
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        var reported = await KeysReport.ReadAsync(_log.Client(), profile!, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(reported.TryGetValue(out var reading, out var refusal), refusal?.Summary);

        await using var session = await StartAsync();
        var answer = await session.CallAsync("curia_keys", []);

        var line = PublishedKeyPagesWords.GlossTemplate().Replace("<predicate>", "statement-mismatch", StringComparison.Ordinal).Replace("<gloss>", gloss, StringComparison.Ordinal);
        var lines = answer.Text.Split('\n').Select(l => l.TrimEnd('\r').Trim()).ToArray();
        WholeText.Same(
            "the text is KeysReport's; the glossed row's gloss line; no line for the bare one; the count line's addition; no 'published through'",
            $"{(string.Equals(reading!.Render(), answer.Text.TrimEnd('\n') + "\n", StringComparison.Ordinal) ? "the text is KeysReport's" : "the text differs from KeysReport's")}; "
            + $"{(lines.Contains(line) ? "the glossed row's gloss line" : "no gloss line")}; {(lines.Count(l => l.Contains(" means: ", StringComparison.Ordinal)) == 1 ? "no line for the bare one" : "a line for the bare one, or none for the glossed")}; "
            + $"{(answer.Text.Contains(PublishedKeyPagesWords.CountAddition(), StringComparison.Ordinal) ? "the count line's addition" : "no addition")}; "
            + $"{(answer.Text.Contains("published through", StringComparison.Ordinal) ? "'published through' printed" : "no 'published through'")}");
    }

    /// <summary>KPG4b, the tool's half: the whole count line of <c>curia_keys</c> ends with the errata's join and addition, so two sentences are never run together.</summary>
    [Fact]
    public async Task R11_132_KPG4b_CuriaKeysCountLineJoinsItsAdditionAsPublished()
    {
        _log.SkippedMembersJson = "\"curia_skipped\":[{\"log_index\":7,\"type\":\"agent.key-retired\",\"predicate\":\"broken-link\"}],\"curia_skipped_total\":1";
        await using var session = await StartAsync();
        var answer = await session.CallAsync("curia_keys", []);
        var line = answer.Text.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Contains("of this profile recorded", StringComparison.Ordinal)) ?? "no count line";

        WholeText.Same("ends with: of this profile recorded" + PublishedKeyPagesWords.CountJoin() + PublishedKeyPagesWords.CountAddition(), "ends with: " + line[(line.IndexOf("of this profile recorded", StringComparison.Ordinal))..]);
    }

    /// <summary>KPG13: the catalogue is the version the errata's newest R11.n paragraph names (the hand-written twin is <c>BudgetToolTests</c>'s SEB47, which moves with it).</summary>
    [Fact]
    public void R11_132_KPG13_TheCatalogueIsTheVersionTheErrataNames()
    {
        var published = PublishedReadersLastWords.Version();

        WholeText.Same($"errata {published}; catalogue {published}", $"errata {published}; catalogue {ToolCatalogue.Version}");
    }
}
