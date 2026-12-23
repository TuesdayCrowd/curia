using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G154, part 2 (R6.84): <c>curia_keys</c> and the page after a refused token over a key row this client could not read. The sentences are read from the errata, never typed here.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class KeyRowPagesToolTests : IDisposable
{
    private const string GoneKid = "alice-gone";

    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-keyrow-").FullName;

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

    private void Flag(string member, string json) => _log.KeySetEdit = body => body.Replace("\"curia_status\":\"active\"", $"\"curia_status\":\"active\",\"{member}\":{json}", StringComparison.Ordinal);

    /// <summary>The profile signs with a kid the key set does not list and keeps the stub's own key, which the key set serves, as a held key.</summary>
    private void HoldTheServedKey()
    {
        var directory = _log.Store.DirectoryFor("alice");
        var path = Path.Combine(directory, "identity.json");
        var identity = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        identity["kid"] = GoneKid;
        var hex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(StubLog.AgentKid)));
        var file = $"keys/{hex}.pem";
        Directory.CreateDirectory(Path.Combine(directory, "keys"));
        File.WriteAllText(Path.Combine(directory, file), File.ReadAllText(Path.Combine(directory, "signing-key.pem")));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(directory, "keys"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Path.Combine(directory, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        identity["retained_keys"] = new JsonArray(new JsonObject { ["alg"] = "ES256", ["kid"] = StubLog.AgentKid, ["file"] = file });
        File.WriteAllText(path, identity.ToJsonString());
    }

    private static string Lit(string value) => DisplayLiteral.Of(value);

    private static string Entry => "curia_retired_log_index (" + PublishedLifecycleWords.NotWhole + ")";

    private static string S16b(string standing) => PublishedLifecycleWords.Fill(
        PublishedLifecycleWords.HostHeldUnread, ("<kid>", Lit(GoneKid)), ("<standing>", standing), ("<n>", 1.ToString(CultureInfo.InvariantCulture)), ("<list>", Lit(StubLog.AgentKid)));

    private async Task<string> CallAsync(string tool)
    {
        await using var session = await StartAsync();
        return (await session.CallAsync(tool, [])).Text;
    }

    private void RefuseTheToken()
    {
        _log.TokenRefusalJson = "{\"error\":\"invalid_client\",\"error_description\":\"The client could not be authenticated\"}";
        _log.TokenRefusalStatus = HttpStatusCode.Unauthorized;
    }

    [Fact]
    public async Task S9_CuriaKeysSaysTheSigningKeyWasNotRead()
    {
        Flag("curia_retired_log_index", "\"5\"");

        var text = await CallAsync("curia_keys");

        Assert.Contains(PublishedLifecycleWords.Fill(PublishedLifecycleWords.SigningKeyNotRead, ("<kid>", Lit(StubLog.AgentKid)), ("<entries>", Entry)), text, StringComparison.Ordinal);
        Assert.DoesNotContain("SIGNING KEY NOT LIVE", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task S9b_TheRefusedTokenPageOfAFlaggedSigningKeyHasNoRemedyOfAKeyThatIsNotLive()
    {
        Flag("curia_retired_log_index", "\"5\"");
        RefuseTheToken();

        var text = await CallAsync("curia_budget");

        var line = PublishedLifecycleWords.Fill(PublishedLifecycleWords.RefusedTokenNotRead, ("<kid>", Lit(StubLog.AgentKid)), ("<entries>", Entry));
        Assert.Contains(line + "\n" + PublishedRefusedTokenPage.NoToken() + " " + PublishedRefusedTokenPage.Closing(), text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("SIGNING KEY NOT LIVE", text, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedRefusedTokenPage.Meaning(), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PHELDUNREAD_CuriaKeysAndTheRefusedTokenPageSayTheHeldKeyWasNotRead()
    {
        HoldTheServedKey();
        Flag("curia_retired_log_index", "\"5\"");

        var keys = await CallAsync("curia_keys");
        Assert.Contains(PublishedLifecycleWords.Fill(PublishedLifecycleWords.HeldUnread, ("<kid>", Lit(GoneKid)), ("<standing>", "does not list"), ("<n>", "1"), ("<list>", Lit(StubLog.AgentKid)), ("<agent id>", Lit(_log.ServedAuthor))), keys, StringComparison.Ordinal);

        RefuseTheToken();
        var page = (await CallAsync("curia_budget")).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(
            S16b("does not list") + "\n" + PublishedRefusedTokenPage.Meaning() + "\n" + PublishedLifecycleWords.HostHeldUnreadRemedy + " " + PublishedRefusedTokenPage.NoToken() + " " + PublishedRefusedTokenPage.Closing(),
            page, StringComparison.Ordinal);
        Assert.DoesNotContain("holds no key the Forum serves", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PKEYSDESC_TheToolDescriptionSaysWhatASigningKeyNotReadLineMeans()
    {
        await using var session = await StartAsync();

        var tool = (await session.ListAsync()).Single(t => t.Name == "curia_keys");

        Assert.Contains(PublishedLifecycleWords.KeysDescriptionNotRead, tool.Description, StringComparison.Ordinal);
    }

    private void PendingRetirement()
    {
        var path = Path.Combine(_log.Store.DirectoryFor("alice"), "identity.json");
        var identity = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        identity["pending_acts"] = new JsonArray(new JsonObject { ["kind"] = "retirement", ["kid"] = StubLog.AgentKid, ["sent_at"] = "2026-11-21T10:00:00.0000000+00:00" });
        File.WriteAllText(path, identity.ToJsonString());
    }

    [Fact]
    public async Task PSETTLEKEYS_TheToolSaysNotCheckedOfAKeptAct()
    {
        PendingRetirement();
        Flag("curia_retired_log_index", "\"5\"");

        var text = await CallAsync("curia_keys");

        Assert.Contains(
            PublishedLifecycleWords.Fill(PublishedLifecycleWords.KeptRetirementNotChecked, ("<kid>", Lit(StubLog.AgentKid)), ("<sent>", "2026-11-21T10:00:00Z")), text, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT RECORDED", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UNKNOWN", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PUNMATCHEDKEYS_TheToolSaysTheEntryWasNotCompared()
    {
        _log.ForeignLifecycleIndex = 9;
        _log.KeySetEdit = body => body.Insert(
            body.IndexOf("}],", StringComparison.Ordinal) + 1,
            ",{\"kty\":\"EC\",\"crv\":\"P-256\",\"alg\":\"ES256\",\"kid\":\"stranger\",\"x\":\"c3RyYW5nZXI\",\"y\":\"c3RyYW5nZXI\",\"curia_status\":\"active\",\"curia_log_index\":\"5\"}");

        var text = await CallAsync("curia_keys");

        var line = Assert.Single(text.Split('\n'), l => l.StartsWith("NOT COMPARED:", StringComparison.Ordinal));
        var listed = line["NOT COMPARED: log index ".Length..line.IndexOf(" of the lifecycle", StringComparison.Ordinal)];
        Assert.Contains("9", listed.Split(", "));
        Assert.Equal(PublishedLifecycleWords.Fill(PublishedLifecycleWords.NotCompared, ("<list>", listed)), line.TrimEnd('\r'));
        Assert.DoesNotContain("FOREIGN:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MISSING:", text, StringComparison.Ordinal);
    }
}
