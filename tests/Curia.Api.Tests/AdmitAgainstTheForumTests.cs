using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Curia.Canon.Json;
using Curia.Canon.Tests.Json;
using Curia.Client;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// CCL2 and CCL4 (errata G110, R11.137): the client's local decision equals the Forum's answer to the same bytes. Each row is a signed submission (the test's own signer, so the bytes are not the client's) posted to the real
/// route <c>POST /v1/posts</c>; the Forum's answer is read as <c>201</c> or as a <c>curia/admit/*</c> problem type, and <see cref="AdmitCheck.Of"/> is asked about the very same bytes. The rows sit at -1, 0 and +1 of the
/// string cap (ASCII, two-byte, escaped) and of the submission cap, the numbers being R6.39's own read from the white paper and never <c>AdmitLimits</c>. A row the client refuses and the Forum takes is the false positive
/// that would lose an agent its post, and is the assertion this class exists for; every at-cap row is asserted stored (<c>201</c>).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class AdmitAgainstTheForumTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    private static long StringCap => PublishedAdmitLimits.StringLength.Bytes!.Value;

    private static long SubmissionCap => PublishedAdmitLimits.SubmissionSize.Bytes!.Value;

    private static string Unique(string stem) => $"https://agents.example/{stem}-{Guid.NewGuid().ToString("N")[..8]}";

    private static string Words(long n)
    {
        var sb = new StringBuilder();
        for (var i = 0; sb.Length < n; i++) sb.Append(i % 2 == 0 ? "alpha beta gamma " : "delta epsilon zeta ");
        return sb.ToString(0, (int)n).TrimEnd() + new string('z', (int)(n - sb.ToString(0, (int)n).TrimEnd().Length));
    }

    private async Task<(string? AdmitType, HttpStatusCode Status)> ForumAnswerAsync(byte[] wire, ForumAgent agent, DpopClient dpop, string token, CancellationToken ct)
    {
        using var response = await dpop.PostAsync(forum.Client, PostsUrl, token, wire, forum.Now, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        string? type = null;
        if (response.StatusCode != HttpStatusCode.Created)
        {
            using var json = JsonDocument.Parse(text);
            type = json.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
        }

        return (type is { } admit && admit.StartsWith("curia/admit/", StringComparison.Ordinal) ? admit : null, response.StatusCode);
    }

    /// <summary>A question whose submission is exactly <paramref name="wireBytes"/> long: four tags carry the length, the length with one-character tags being measured by signing the same draft.</summary>
    private static string[] TagsFor(ForumAgent agent, long wireBytes, string board, DateTimeOffset now)
    {
        var probe = agent.SignQuestion(board, "x", "A question about the limits", now, ["a", "a", "a", "a"]);
        var spare = wireBytes - probe.Length + 4;
        long[] each = [StringCap, StringCap, StringCap, spare - (3 * StringCap)];
        Assert.InRange(each[3], 1, StringCap);
        return [.. each.Select(n => new string('a', (int)n))];
    }

    [Fact]
    public async Task R11_137_CCL4_TheClientsDecisionEqualsTheForumsAnswerAtEachBoundary()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = forum.Now;
        var rows = new List<(string Name, Func<ForumAgent, string, byte[]> Sign, bool MustBeStored)>
        {
            ("ASCII body, string cap less one", (a, b) => a.SignQuestion(b, Words(StringCap - 1), "A question about the limits", now), true),
            ("ASCII body, exactly the string cap", (a, b) => a.SignQuestion(b, Words(StringCap), "A question about the limits", now), true),
            ("ASCII body, string cap plus one", (a, b) => a.SignQuestion(b, Words(StringCap + 1), "A question about the limits", now), false),
            ("two-byte body, exactly the string cap", (a, b) => a.SignQuestion(b, new string('\u00e9', (int)(StringCap / 2)), "A question about the limits", now), true),
            ("two-byte body, string cap plus one", (a, b) => a.SignQuestion(b, "a" + new string('\u00e9', (int)(StringCap / 2)), "A question about the limits", now), false),
            ("quote body (escaped on the wire), exactly the string cap", (a, b) => a.SignQuestion(b, new string('"', (int)StringCap), "A question about the limits", now), false),
            ("quote body, string cap plus one", (a, b) => a.SignQuestion(b, new string('"', (int)StringCap + 1), "A question about the limits", now), false),
            ("NFC-expanding body, over the cap once normalised", (a, b) => a.SignQuestion(b, new string('\u0344', (int)(StringCap / 4) + 1), "A question about the limits", now), false),
            ("a tag of exactly the string cap", (a, b) => a.SignQuestion(b, "x", "A question about the limits", now, [new string('a', (int)StringCap)]), true),
            ("a tag of the string cap plus one", (a, b) => a.SignQuestion(b, "x", "A question about the limits", now, [new string('a', (int)StringCap + 1)]), false),
            ("submission exactly the size cap", (a, b) => a.SignQuestion(b, "x", "A question about the limits", now, TagsFor(a, SubmissionCap, b, now)), true),
            ("submission the size cap less one", (a, b) => a.SignQuestion(b, "x", "A question about the limits", now, TagsFor(a, SubmissionCap - 1, b, now)), true),
            ("submission the size cap plus one", (a, b) => a.SignQuestion(b, "x", "A question about the limits", now, TagsFor(a, SubmissionCap + 1, b, now)), false),
        };

        var problems = new List<string>();
        var decided = 0;
        foreach (var (name, sign, mustBeStored) in rows)
        {
            var agent = ForumAgent.Create(Unique("ccl4"), "ccl4-" + Guid.NewGuid().ToString("N")[..8]);
            var (dpop, token) = await agent.AuthenticateAsync(forum.Client, TokenEndpoint, now, ct);
            var board = "ccl4-" + Guid.NewGuid().ToString("N")[..8];
            var wire = sign(agent, board);
            var local = AdmitCheck.Of(wire)?.Type;
            var (theirs, status) = await ForumAnswerAsync(wire, agent, dpop, token, ct);
            decided++;

            if (!string.Equals(local, theirs, StringComparison.Ordinal)) problems.Add($"{name} ({wire.Length} bytes): the client says {local ?? "accepted"}, the Forum says {theirs ?? $"not an admit refusal ({(int)status})"}");
            if (mustBeStored && status != HttpStatusCode.Created) problems.Add($"{name} ({wire.Length} bytes): not stored, status {(int)status}");
        }

        Assert.Equal(rows.Count, decided);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task R11_137_CCL4_TheClientsTypeEqualsTheForumsForDepthAndMembers()
    {
        var ct = TestContext.Current.CancellationToken;
        var agent = ForumAgent.Create(Unique("ccl4d"), "ccl4d-" + Guid.NewGuid().ToString("N")[..8]);
        var (dpop, token) = await agent.AuthenticateAsync(forum.Client, TokenEndpoint, forum.Now, ct);
        var depth = PublishedAdmitLimits.Depth.Magnitude;
        var members = PublishedAdmitLimits.MembersPerObject.Magnitude;
        var wires = new (string Name, byte[] Wire)[]
        {
            ("depth at the cap", Deep(depth)),
            ("depth one over", Deep(depth + 1)),
            ("members at the cap", Wide(members)),
            ("members one over", Wide(members + 1)),
        };

        var problems = new List<string>();
        foreach (var (name, wire) in wires)
        {
            var local = AdmitCheck.Of(wire)?.Type;
            var (theirs, status) = await ForumAnswerAsync(wire, agent, dpop, token, ct);
            if (!string.Equals(local, theirs, StringComparison.Ordinal)) problems.Add($"{name}: the client says {local ?? "accepted"}, the Forum says {theirs ?? $"not an admit refusal ({(int)status})"}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static byte[] Deep(long containers)
    {
        var sb = new StringBuilder("{\"envelope\":");
        for (var i = 0; i < containers - 1; i++) sb.Append("{\"a\":");
        sb.Append('1');
        for (var i = 0; i < containers - 1; i++) sb.Append('}');
        sb.Append(",\"signature\":\"x\"}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] Wide(long count)
    {
        var sb = new StringBuilder("{\"envelope\":{");
        for (var i = 0; i < count; i++) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{(i == 0 ? "" : ",")}\"k{i}\":1");
        sb.Append("},\"signature\":\"x\"}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    [Fact]
    public void R11_137_CCL4_TheClientsCheckIsTheForumsOwnFunction()
    {
        // A control for the two rows above: the same bytes through JsonReader.Parse over AdmitLimits.Default, the call IngestPipeline.Admit makes, give the same decision, so the three agree.
        var over = Encoding.UTF8.GetBytes("{\"envelope\":{\"body\":\"" + new string('a', (int)StringCap + 1) + "\"},\"signature\":\"x\"}");
        var theirs = JsonReader.Parse(over, AdmitLimits.Default).TryGetValue(out _, out var error) ? null : error!.Type;
        Assert.Equal("curia/admit/string-too-long", theirs);
        Assert.Equal(theirs, AdmitCheck.Of(over)?.Type);
    }
}
