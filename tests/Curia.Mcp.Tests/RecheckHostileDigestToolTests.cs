using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// RH4 (errata G152, R10.95 (rev.), R11.171; defect D156): <c>curia_recheck</c> of a value that is not a digest, over a stub Forum that answers <c>unknown</c> for it (an honest Forum answers <c>malformed</c>, R9.18, so
/// no honest Forum reproduces this), on a session with an agent and on a session with none, through the protocol. The result holds the sentence after the instant (read from R10.95 words (rev.)), no <c>curia resend</c>
/// followed by anything but the closing line's placeholder, no code span holding the value and no raw hostile character; a plain value is written once.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class RecheckHostileDigestToolTests : IDisposable
{
    private readonly StubLog _log = new();
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-hostile-digest-").FullName;

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<McpProtocolSession> SessionAsync(bool identity)
    {
        if (!identity) return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home)), null);

        Assert.True(_log.Store.Load("alice").TryGetValue(out var agent, out var error), error?.Detail);
        var writer = new ForumWriter(agent!, new ForumSession(_log.Client(), agent!, _log.Store, TimeProvider.System), TimeProvider.System);
        return await McpProtocolSession.StartAsync(new ForumTools(_log.Client(), MarkingMode.None, new HeadStore(_home), writer), writer.Agent.Profile.AgentId, agent);
    }

    private static bool HoldsHostileCharacter(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return true;
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) return true;
        }

        return false;
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200] + "...";

    [GeneratedRegex(@"curia resend (?!<digest>)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex ResendWithAValue();

    [GeneratedRegex(@"`([^`\r\n]*)`", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex CodeSpan();

    [Fact]
    public async Task R11_171_RH4_RecheckOfAValueThatIsNotADigestPrintsNoCommandHoldingIt()
    {
        var problems = new List<string>();
        var instantStart = PublishedRecheckFormWords.InstantSentence.Split("<instant>")[0];
        var values = HostileDigestValues.Values();
        values.Add(HostileDigestValues.NearOneMebibyte());
        var sentValues = 0;

        foreach (var identity in new[] { false, true })
        {
            await using var session = await SessionAsync(identity);
            foreach (var (name, original) in values)
            {
                if (HostileDigestValues.Sendable(original) is not { } value) continue;
                sentValues++;
                _log.BatchAnswer = digests => [StubLog.BatchItem(digests[0], "unknown")];
                var answer = await session.CallAsync("curia_recheck", new() { ["digests"] = new[] { value } });
                var label = $"{name} ({(identity ? "agent" : "no agent")})";
                var text = answer.Text;

                if (answer.IsError) problems.Add($"{label}: an error: {Shorten(text)}");
                if (!text.Contains(PublishedRecheckFormWords.SentenceAfterTheInstant, StringComparison.Ordinal)) problems.Add($"{label}: the published sentence is not printed");
                if (!text.Contains(instantStart, StringComparison.Ordinal)) problems.Add($"{label}: the instant sentence is not printed");
                if (ResendWithAValue().IsMatch(text)) problems.Add($"{label}: a command with a value follows curia resend");
                if (CodeSpan().Matches(text).Any(m => value.Length >= 2 && m.Groups[1].Value.Contains(value, StringComparison.Ordinal))) problems.Add($"{label}: a code span holds the value");
                if (HoldsHostileCharacter(text.Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal))) problems.Add($"{label}: a raw hostile character is written");
                var plain = Curia.Canon.Json.DisplayLiteral.Of(value) == "\"" + value + "\"" && !value.Contains('`', StringComparison.Ordinal) && value.Length >= 2;
                var withoutTheSentence = text.Replace(PublishedRecheckFormWords.SentenceAfterTheInstant, string.Empty, StringComparison.Ordinal);
                if (plain && Occurrences(withoutTheSentence, value) != 1) problems.Add($"{label}: the value is written {Occurrences(withoutTheSentence, value)} times, not once");
            }
        }

        Assert.True(sentValues >= 50, $"only {sentValues} calls were made");
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s) over {sentValues} calls: {Shorten(string.Join("; ", problems.Take(6)))}");
    }
}
