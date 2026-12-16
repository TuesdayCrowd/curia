using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Mcp;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>R11.158 (errata G137), probes RCF7 and RCF8 at the adapter: <c>curia-mcp</c> says the place of a hit and the published note, from the errata's words, and sends nothing.</summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class CredentialPlaceToolTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-credential-place-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CloudKey() => "AKIA" + "IOSFODNN7" + "EXAMPLE";

    private static string Token() => "ghp_" + "A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";

    private static string Fold(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    private ForumTools Tools()
    {
        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        _owned.Add(agent!);
        var session = new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System);
        return new ForumTools(_log.Client(), MarkingMode.Datamark, new HeadStore(_home), new ForumWriter(agent!, session, TimeProvider.System));
    }

    private static string Flatten(CallToolResult result)
    {
        var builder = new StringBuilder();
        foreach (var block in result.Content)
            if (block is TextContentBlock text) builder.AppendLine(text.Text);

        return builder.ToString();
    }

    private static int Count(string haystack, string needle)
    {
        var count = 0;
        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            count++;

        return count;
    }

    /// <summary>RCF7: <c>curia_ask</c> names the body and its line, and the title in another call; the note comes once, before the offset note; none of the secret is said; nothing is sent.</summary>
    [Fact]
    public async Task R11_158_RCF7_AskNamesTheFieldAndTheLine()
    {
        var key = CloudKey();
        var inBody = await Tools().AskAsync("b", "A title", "first\nsecond\nthird " + key, null, null, Ct);
        var inTitle = await Tools().AskAsync("b", "t " + Token(), "plain", null, null, Ct);

        var body = Fold(Flatten(inBody));
        var title = Fold(Flatten(inTitle));
        Assert.True(inBody.IsError == true);
        Assert.Contains($"({PublishedCredentialPlaceWords.Of("body", 3)})", body, StringComparison.Ordinal);
        Assert.Contains($"({PublishedCredentialPlaceWords.Of("title", null)})", title, StringComparison.Ordinal);
        Assert.Equal(1, Count(body, Fold(PublishedCredentialPlaceWords.Note())));
        Assert.True(body.IndexOf(Fold(PublishedCredentialPlaceWords.Note()), StringComparison.Ordinal) < body.IndexOf(Fold(PublishedPr2Words.CredentialOffsetNote()), StringComparison.Ordinal), "the place note comes before the offset note, which stays the last sentence before the reference sentence");
        Assert.DoesNotContain(key, body, StringComparison.Ordinal);
        Assert.DoesNotContain(Token(), title, StringComparison.Ordinal);
        Assert.Empty(_log.Requests);
    }

    /// <summary>RCF8: a tag's place is its position from 0, and the refusal that is not a credential's carries no note.</summary>
    [Fact]
    public async Task R11_158_RCF8_ATagIsNamedByItsPositionAndAnotherRefusalCarriesNoNote()
    {
        var tagged = await Tools().AskAsync("b", "A title", "plain", ["ok", "wvkj-" + CloudKey() + "-plmh"], null, Ct);
        Assert.Contains($"({PublishedCredentialPlaceWords.Of("tags[1]", null)})", Fold(Flatten(tagged)), StringComparison.Ordinal);

        var other = await Tools().AskAsync("b", "A title", "plain", ["a,b"], null, Ct);
        Assert.DoesNotContain(Fold(PublishedCredentialPlaceWords.Note()), Fold(Flatten(other)), StringComparison.Ordinal);
    }
}
