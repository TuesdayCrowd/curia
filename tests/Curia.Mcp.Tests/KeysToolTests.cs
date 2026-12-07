using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// LRV24 and LRV28 (errata G68, rulings 17 and 30, R11.95, R11.96): <c>curia-mcp</c> is bumped to 0.12.0 (and to 0.12.1 by errata G73, R11.96 (add.), which the one reader now reads) and its catalogue gains <c>curia_keys</c>, a tool with no argument that reads the configured identity's key
/// set, read-only and idempotent, absent without an identity, and named by the server instructions. The equality of its result with <c>curia keys</c>' (one definition, <c>ShowKeysAsync</c> moved into
/// <c>Curia.Client</c>) is Task 5's leg: neither exists to call from this assembly yet, so this probe holds the registration, the bump and the sentence. Red on the seam:
/// <c>Expected: tool curia_keys registered  Actual: not found</c>.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeysToolTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-keys-").FullName;

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<McpProtocolSession> StartAsync(bool withIdentity)
    {
        if (!withIdentity)
            return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer: null), agentId: null);

        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer), writer.Agent.Profile.AgentId, agent);
    }

    [Fact]
    public async Task LRV28_CuriaKeysIsRegisteredReadOnlyIdempotentAndTakesNoArgument()
    {
        await using var session = await StartAsync(withIdentity: true);
        var tool = (await session.ListAsync()).FirstOrDefault(t => t.Name == "curia_keys");

        Assert.True(tool is not null, "Expected: tool curia_keys registered  Actual: not found (registered: " + string.Join(", ", (await session.ListAsync()).Select(t => t.Name).Order(StringComparer.Ordinal)) + ")");
        var properties = tool.InputSchema.TryGetProperty("properties", out var p) ? p.EnumerateObject().Select(m => m.Name).ToArray() : [];
        WholeText.Same(
            "read-only True; idempotent True; arguments none",
            $"read-only {tool.Annotations?.ReadOnlyHint}; idempotent {tool.Annotations?.IdempotentHint}; arguments {(properties.Length == 0 ? "none" : string.Join(", ", properties))}");
    }

    [Fact]
    public async Task LRV28_CuriaKeysIsAbsentWithoutAnIdentity()
    {
        await using var session = await StartAsync(withIdentity: false);
        var names = (await session.ListAsync()).Select(t => t.Name).ToArray();

        Assert.DoesNotContain("curia_keys", names);
        Assert.NotEmpty(names);
    }

    [Fact]
    public void LRV28_TheServerInstructionsNameCuriaKeys()
    {
        var instructions = ToolText.ServerInstructions("urn:curia:agent:alice", []);

        Assert.True(instructions.Contains("curia_keys", StringComparison.Ordinal), "Expected: the server instructions name curia_keys  Actual: they do not");
    }

    /// <summary>LRV24: <c>ToolCatalogue.Version</c> is the number R11.95 names (the one reader of an errata version, <c>PublishedReadersLastWords.Version()</c>, re-pointed at it, and at G73's R11.96 (add.) since 0.12.1): 0.12.1.</summary>
    [Fact]
    public void LRV24_TheCatalogueIsBumpedToWhatR1195Names()
    {
        var published = PublishedReadersLastWords.Version();
        WholeText.Same($"version {published}; the catalogue reports {published}", $"version {published}; the catalogue reports {ToolCatalogue.Version}");
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Curia.sln not found"), relative));
    }

    /// <summary>
    /// LRV28, the text-equality leg: the tool's result text is what <c>curia keys</c> reports for the same document and the same profile. The report is <see cref="KeysReport"/>'s, the one definition the CLI's
    /// <c>ShowKeysAsync</c> and the tool both call; this fact calls that definition over the document the tool read and compares, and the next fact holds that nothing else words a line of it. The document
    /// lists two skipped rows, one at an index this host recorded no act at.
    /// </summary>
    [Fact]
    public async Task LRV28_TheResultTextIsWhatCuriaKeysReportsForTheSameDocument()
    {
        _log.SkippedMembersJson = "\"curia_skipped\":[{\"log_index\":7,\"type\":\"agent.key-retired\",\"predicate\":\"statement-mismatch\"},{\"log_index\":9,\"type\":\"agent.key-bound\\nSKIPPED: forged\",\"predicate\":\"broken-link\"}],\"curia_skipped_total\":2";
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        var reported = await KeysReport.ReadAsync(_log.Client(), profile!, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(reported.TryGetValue(out var reading, out var refusal), refusal?.Summary);

        await using var session = await StartAsync(withIdentity: true);
        var answer = await session.CallAsync("curia_keys", []);

        WholeText.Same(reading!.Render(), answer.Text.TrimEnd('\n') + "\n");
        Assert.Contains("SKIPPED: the Forum does not act on a row of type agent.key-retired at log index 7 (statement-mismatch)", answer.Text, StringComparison.Ordinal);
        Assert.False(answer.IsError);
    }

    /// <summary>
    /// NHR11 (errata G73, R11.96 (add.), register item 290): <c>curia_keys</c> says what <c>curia keys</c> says for an act this host recorded as not in force that the Forum now acts on. The profile
    /// records a rotation not in force at the index the stub's key set binds its key (the stub binds one key, so the act names that key's kid: the one scene this stub can serve in which the
    /// lifecycle holds the index and the key set binds the act's own kid there); the tool's text equals <see cref="KeysReport"/>'s, the one definition, and holds the <c>NOW IN FORCE</c> line.
    /// Red on the tree: <c>Expected: ...it holds a NOW IN FORCE line  Actual: ...it holds no NOW IN FORCE line</c> (the member <c>in_force</c> is read by nothing).
    ///
    /// <para>The scene is degenerate (Amendment 2, ruling 3): a rotation recorded at the enrolment's own index for the enrolment's own kid, which the Forum cannot produce. The stub binds one key, and the
    /// condition for the line is NHR9's (a hand-written key set with a rotation's key bound after the enrolment, in <c>Curia.Client.Tests</c>); this probe is about the tool's wiring, that its text is
    /// <see cref="KeysReport"/>'s. The control is in the same method: the same profile with the act's <c>in_force</c> member removed, a second session, whose text equals <see cref="KeysReport"/>'s and holds
    /// no <c>NOW IN FORCE</c> line, so the tool's line is shown to depend on the member.</para>
    /// </summary>
    [Fact]
    public async Task R11_96_NHR11_CuriaKeysSaysWhenAnActNotInForceIsNowInForce()
    {
        var identity = Path.Combine(_log.Store.DirectoryFor("alice"), "identity.json");
        var document = JsonNode.Parse(await File.ReadAllTextAsync(identity, TestContext.Current.CancellationToken))!.AsObject();
        document["lifecycle_acts"] = new JsonArray(new JsonObject
        {
            ["kid"] = StubLog.AgentKid,
            ["kind"] = "rotation",
            ["log_index"] = _log.KeyIndex,
            ["in_force"] = false,
        });
        await File.WriteAllTextAsync(identity, document.ToJsonString(), TestContext.Current.CancellationToken);

        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        var reported = await KeysReport.ReadAsync(_log.Client(), profile!, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(reported.TryGetValue(out var reading, out var refusal), refusal?.Summary);

        await using var session = await StartAsync(withIdentity: true);
        var answer = await session.CallAsync("curia_keys", []);

        var same = string.Equals(reading!.Render(), answer.Text.TrimEnd('\n') + "\n", StringComparison.Ordinal);
        WholeText.Same(
            "the tool's text is what KeysReport renders; it holds a NOW IN FORCE line",
            $"the tool's text {(same ? "is" : "is not")} what KeysReport renders; it holds {(answer.Text.Contains("NOW IN FORCE:", StringComparison.Ordinal) ? "a" : "no")} NOW IN FORCE line");

        // Control: the member removed. A tool that printed the line whatever the profile says would pass the check above and fail this one.
        document["lifecycle_acts"]![0]!.AsObject().Remove("in_force");
        await File.WriteAllTextAsync(identity, document.ToJsonString(), TestContext.Current.CancellationToken);
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var controlProfile, out var controlError), controlError?.Detail);
        var controlReported = await KeysReport.ReadAsync(_log.Client(), controlProfile!, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(controlReported.TryGetValue(out var controlReading, out var controlRefusal), controlRefusal?.Summary);

        await using var controlSession = await StartAsync(withIdentity: true);
        var controlAnswer = await controlSession.CallAsync("curia_keys", []);

        var controlSame = string.Equals(controlReading!.Render(), controlAnswer.Text.TrimEnd('\n') + "\n", StringComparison.Ordinal);
        WholeText.Same(
            "control, the act's in_force removed: the tool's text is what KeysReport renders; it holds no NOW IN FORCE line",
            $"control, the act's in_force removed: the tool's text {(controlSame ? "is" : "is not")} what KeysReport renders; it holds {(controlAnswer.Text.Contains("NOW IN FORCE:", StringComparison.Ordinal) ? "a" : "no")} NOW IN FORCE line");
    }

    /// <summary>
    /// CMP7 (errata G111, R11.138): <c>curia_keys</c> says a declaration as <c>curia keys</c> does: the stub serves the agent's one key <c>compromised</c> at the declaration's index from an index it states, the lifecycle holds
    /// that index, and the tool's text is what <see cref="KeysReport"/> renders, holds the errata's line once and no FOREIGN line, and its description carries the errata's help sentence. Red on the base: a FOREIGN line.
    /// </summary>
    [Fact]
    public async Task R11_138_CMP7_CuriaKeysSaysTheDeclarationAsTheOperatorsAct()
    {
        _log.KeyCompromised = (Declaration: _log.KeyIndex + 3, From: _log.KeyIndex);
        _log.ForeignLifecycleIndex = _log.KeyIndex + 3;
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        var reported = await KeysReport.ReadAsync(_log.Client(), profile!, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(reported.TryGetValue(out var reading, out var refusal), refusal?.Summary);

        await using var session = await StartAsync(withIdentity: true);
        var answer = await session.CallAsync("curia_keys", []);
        var description = (await session.ListAsync()).Single(t => t.Name == "curia_keys").Description ?? string.Empty;

        var line = PublishedKeyPagesWords.DeclaredLine()
            .Replace("<keys>", PublishedKeyPagesWords.DeclaredOneKey().Replace("<kid>", Curia.Canon.Json.DisplayLiteral.Of(StubLog.AgentKid), StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("<from>", _log.KeyIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<index>", (_log.KeyIndex + 3).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var same = string.Equals(reading!.Render(), answer.Text.TrimEnd('\n') + "\n", StringComparison.Ordinal);
        var lines = answer.Text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        WholeText.Same(
            "the text is KeysReport's; the declaration line 1; FOREIGN lines 0; the description carries the help sentence",
            $"the text {(same ? "is" : "is not")} KeysReport's; the declaration line {lines.Count(l => l == line)}; FOREIGN lines {lines.Count(l => l.StartsWith("FOREIGN:", StringComparison.Ordinal))}; "
            + $"the description {(description.Contains(PublishedKeyPagesWords.DeclaredHelpSentence(), StringComparison.Ordinal) ? "carries" : "does not carry")} the help sentence");
    }

    /// <summary>One definition: no line of the report is worded anywhere but <c>KeysReport</c>, and the CLI and the tool both read it from there.</summary>
    [Fact]
    public void LRV28_NothingButKeysReportWordsALineOfTheReport()
    {
        string[] wording = ["\"MISSING: this profile's", "\"FOREIGN: a ", "SKIPPED: the Forum does not act on", "SKIPPED: this profile's"];
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        var holders = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => wording.Any(w => File.ReadAllText(f).Contains(w, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        WholeText.Same(
            "KeysReport.cs; the CLI reads KeysReport; the tool's session reads KeysReport",
            $"{string.Join(", ", holders)}; {(RepoFile("src/Curia.Client.Cli/Program.cs").Contains("KeysReport.ReadAsync(", StringComparison.Ordinal) ? "the CLI reads KeysReport" : "the CLI does not")}; "
            + $"{(RepoFile("src/Curia.Client/ForumSession.cs").Contains("KeysReport.ReadAsync(", StringComparison.Ordinal) ? "the tool's session reads KeysReport" : "the tool's session does not")}");
    }

    /// <summary>
    /// Ruling 42 (errata G68, R11.30 (rev.)): <c>curia_keys</c>'s description carries <c>curia_verify</c>'s tier sentence by shared constant and not by a copy: both registrations compose from
    /// <see cref="ToolCatalogue.PairlessTierSentence"/>, and neither calls <c>TierSpan.For</c> itself. The <c>ToolDescriptionTests.PairFor</c> half is that class's: it throws for a registered tool with no row, so
    /// deleting <c>curia_keys</c>'s row turns every tier-span theory red (shown by a temporary patch, recorded in the Task 5 report).
    /// </summary>
    [Fact]
    public async Task R11_30_CuriaKeysCarriesCuriaVerifiesTierSentenceByTheSharedConstant()
    {
        await using var session = await StartAsync(withIdentity: true);
        var descriptions = (await session.ListAsync()).ToDictionary(t => t.Name, t => t.Description ?? string.Empty, StringComparer.Ordinal);
        var source = RepoFile("src/Curia.Mcp/ToolCatalogue.cs");
        string Registration(string name)
        {
            var from = source.IndexOf($"Name = \"{name}\"", StringComparison.Ordinal);
            Assert.True(from >= 0, $"ToolCatalogue.cs registers no {name}");
            return source[from..source.IndexOf("});", from, StringComparison.Ordinal)];
        }

        var keys = Registration("curia_keys");
        var verify = Registration("curia_verify");
        WholeText.Same(
            "curia_keys ends with the sentence; curia_verify ends with the sentence; both registrations name PairlessTierSentence; neither calls TierSpan.For",
            $"curia_keys {(descriptions["curia_keys"].EndsWith(ToolCatalogue.PairlessTierSentence, StringComparison.Ordinal) ? "ends with the sentence" : "does not end with the sentence")}; "
            + $"curia_verify {(descriptions["curia_verify"].EndsWith(ToolCatalogue.PairlessTierSentence, StringComparison.Ordinal) ? "ends with the sentence" : "does not end with the sentence")}; "
            + (keys.Contains("PairlessTierSentence", StringComparison.Ordinal) && verify.Contains("PairlessTierSentence", StringComparison.Ordinal) ? "both registrations name PairlessTierSentence" : "a registration does not name PairlessTierSentence")
            + "; " + (keys.Contains("TierSpan.For", StringComparison.Ordinal) || verify.Contains("TierSpan.For", StringComparison.Ordinal) ? "a registration calls TierSpan.For" : "neither calls TierSpan.For"));
    }

    /// <summary>The server instructions' sentence names the tool and says when to call it, and says nothing stronger than that (ruling 30: a pull).</summary>
    [Fact]
    public void LRV28_TheInstructionsSentenceSaysWhenToCallItAndNothingStronger()
    {
        var withIdentity = ToolText.ServerInstructions("urn:curia:agent:alice", []);

        Assert.Contains(ToolText.KeysSentence, withIdentity, StringComparison.Ordinal);
        Assert.DoesNotContain("curia_keys", ToolText.ServerInstructions(null, []), StringComparison.Ordinal);
        Assert.DoesNotContain("automatically", ToolText.KeysSentence, StringComparison.OrdinalIgnoreCase);
    }
}
