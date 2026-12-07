#pragma warning disable CA1416 // the profile and kept-act files are mode 0600 and 0700: the probes read and set Unix modes, as PrivateFiles does

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Curia.Canon.Json;
using Curia.Canon.Tests.Json;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// CCL1 to CCL8 (errata G110, R11.137, R10.111): the client runs ADMIT's own check on the exact bytes of a post before it signs, keeps or sends it. The four caps' figures are R6.39's own numbers read from the white
/// paper (<c>PublishedAdmitLimits</c>) and never from <c>AdmitLimits</c> or from a constant in the client, and the words are read from the errata (<see cref="PublishedAdmitWords"/>). The false-positive ceiling is the first
/// assertion: a draft exactly at each cap is built (CCL2), and the Forum's own answer to the same bytes is CCL4's, in the Api suite.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each host is a using declaration; the analyzer loses the ownership across the awaits.")]
[Collection("console")]
public sealed class AdmitRefusalClientTests
{
    private static long StringCap => PublishedAdmitLimits.StringLength.Bytes!.Value;

    private static long SubmissionCap => PublishedAdmitLimits.SubmissionSize.Bytes!.Value;

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static string Words(long n)
    {
        var parts = new[] { "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta" };
        var sb = new StringBuilder((int)n + 16);
        for (var i = 0; sb.Length < n; i++) sb.Append(parts[i % parts.Length]).Append(' ');
        return sb.ToString(0, (int)n).TrimEnd() + new string('z', (int)(n - sb.ToString(0, (int)n).TrimEnd().Length));
    }

    private static PostDraft Question(string body, params string[] tags) =>
        new() { Kind = PostKind.Question, Board = "b", Title = "A question about the limits", Body = body, Tags = [.. tags] };

    /// <summary>A question whose whole submission is exactly <paramref name="wireBytes"/> long for <paramref name="agent"/>: four tags carry the length, the length of a draft with one-character tags being measured by building it.</summary>
    private static PostDraft ExactSubmission(EnrolledAgent agent, long wireBytes)
    {
        Assert.True(SubmissionBuilder.Build(agent, Question("x", "a", "a", "a", "a"), Now).TryGetValue(out var probe, out var error), error?.Type);
        var spare = wireBytes - probe!.Wire.Length + 4;
        long[] each = [StringCap, StringCap, StringCap, spare - (3 * StringCap)];
        Assert.InRange(each[3], 1, StringCap);
        return Question("x", [.. each.Select(n => new string('a', (int)n))]);
    }

    // ----- CCL1: over each cap, refused before anything is signed, kept or sent -----

    [Fact]
    public async Task R11_137_CCL1_ABodyOverTheStringCapIsRefusedByCuriaBeforeAnythingIsSignedKeptOrSent()
    {
        using var signer = TestSigner.Create("ccl1-held");
        using var host = new AgentHost("a-one");
        host.AddHeld("held", signer);
        var bodyFile = Path.Combine(host.Home, "long.txt");
        await File.WriteAllTextAsync(bodyFile, Words(StringCap + 1), TestContext.Current.CancellationToken);
        var before = host.Fingerprint();

        var run = await host.RunAsync("ask", "--agent", "held", "--board", "b", "--title", "A question about the limits", "--body-file", bodyFile);

        var problems = new List<string>();
        if (run.Exit != 3) problems.Add($"exit {run.Exit}, expected 3 (a refusal of the content)");
        if (run.Requests.Count != 0) problems.Add($"{run.Requests.Count} request(s) reached the Forum: {string.Join(", ", run.Requests.Select(r => r.Method + " " + r.Path))}");
        if (signer.Signatures != 0) problems.Add($"the signer signed {signer.Signatures} time(s)");
        if (!host.Fingerprint().SequenceEqual(before)) problems.Add("a profile's directory changed (an act was kept, or a token cached)");
        if (!run.Text.Contains("curia/admit/string-too-long", StringComparison.Ordinal)) problems.Add("the Forum's type is not on the page");
        if (!run.Text.Contains(PublishedAdmitWords.StringCap("body", StringCap + 1, StringCap), StringComparison.Ordinal)) problems.Add($"R10.111's string-cap sentence is not on the page:{Environment.NewLine}{run.Text}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void R11_137_CCL1_ASubmissionOverTheSizeCapIsRefusedBeforeASignatureIsAsked()
    {
        using var signer = TestSigner.Create("ccl1-size");
        using var host = new AgentHost("a-one");
        host.AddHeld("held", signer);
        var agent = host.AgentOf("held");
        var over = ExactSubmission(agent, SubmissionCap + 1);
        var signedForTheProbe = signer.Signatures;

        var built = SubmissionBuilder.Build(agent, over, Now);

        var problems = new List<string>();
        if (built.IsOk) problems.Add("a submission one byte over the cap was built (and signed)");
        else
        {
            if (built.TryGetValue(out _, out var error) || error is null) problems.Add("no error");
            else
            {
                if (!string.Equals(error.Type, "curia/admit/size-exceeded", StringComparison.Ordinal)) problems.Add($"type {error.Type}, expected the Forum's curia/admit/size-exceeded");
                if (!string.Equals(error.Detail, PublishedAdmitWords.SubmissionCap(SubmissionCap + 1, SubmissionCap), StringComparison.Ordinal)) problems.Add($"detail is not R10.111's submission-cap sentence: {error.Detail}");
            }
        }

        if (signer.Signatures != signedForTheProbe) problems.Add($"the signer was asked to sign the over-cap draft ({signer.Signatures - signedForTheProbe} signature(s))");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void R11_137_CCL1_ALocalRefusalOfAnAuthorAloneNamesTheSameCap()
    {
        var error = SubmissionBuilder.LocalRefusal("https://agents.example/alice", Question(Words(StringCap + 1000)), Now);

        Assert.NotNull(error);
        Assert.Equal("curia/admit/string-too-long", error.Type);
    }

    // ----- CCL2: the false-positive ceiling, a draft exactly at each cap is built -----

    [Fact]
    public void R11_137_CCL2_ADraftExactlyAtEachCapIsAccepted()
    {
        using var host = new AgentHost("a-one");
        var agent = host.AgentOf("a-one");
        var rows = new (string Name, PostDraft Draft)[]
        {
            ("a body of exactly the string cap, ASCII", Question(Words(StringCap))),
            ("a body of exactly the string cap in two-byte characters", Question(new string('\u00e9', (int)(StringCap / 2)))),
            ("a body of exactly the string cap in three-byte characters", Question(new string('\u20ac', (int)(StringCap / 3)) + "a")),
            ("a body of exactly the string cap in four-byte characters", Question(string.Concat(Enumerable.Repeat("\U0001F600", (int)(StringCap / 4))))),
            ("a body of exactly the string cap made of quotes (two bytes each on the wire, one decoded)", Question(new string('"', (int)StringCap))),
            ("a submission of exactly the size cap", ExactSubmission(agent, SubmissionCap)),
            ("a submission of the size cap less one", ExactSubmission(agent, SubmissionCap - 1)),
        };

        var problems = new List<string>();
        foreach (var (name, draft) in rows)
        {
            var built = SubmissionBuilder.Build(agent, draft, Now);
            if (!built.TryGetValue(out var submission, out var error)) problems.Add($"{name}: refused with {error!.Type}");
            else if (name.Contains("exactly the size cap", StringComparison.Ordinal) && submission!.Wire.Length != SubmissionCap) problems.Add($"{name}: the wire is {submission.Wire.Length} bytes, the row did not reach the cap");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void R11_137_CCL2_ADraftOneByteOverEachCapIsRefusedWithTheForumsType()
    {
        using var host = new AgentHost("a-one");
        var agent = host.AgentOf("a-one");
        var rows = new (string Name, PostDraft Draft, string Type)[]
        {
            ("a body of the string cap and one byte, ASCII", Question(Words(StringCap + 1)), "curia/admit/string-too-long"),
            ("a body of the string cap and one byte in two-byte characters", Question("a" + new string('\u00e9', (int)(StringCap / 2))), "curia/admit/string-too-long"),
            ("a body of quotes, one over", Question(new string('"', (int)StringCap + 1)), "curia/admit/string-too-long"),
            ("a body whose NFC form is over the cap and whose written form is under it", Question(new string('\u0344', (int)(StringCap / 4) + 1)), "curia/admit/string-too-long"),
            ("a tag over the string cap", Question("x", new string('a', (int)StringCap + 1)), "curia/admit/string-too-long"),
            ("a submission of the size cap and one byte", ExactSubmission(agent, SubmissionCap + 1), "curia/admit/size-exceeded"),
        };

        var problems = new List<string>();
        foreach (var (name, draft, type) in rows)
        {
            var built = SubmissionBuilder.Build(agent, draft, Now);
            if (built.TryGetValue(out _, out var error)) problems.Add($"{name}: built");
            else if (!string.Equals(error!.Type, type, StringComparison.Ordinal)) problems.Add($"{name}: type {error.Type}, expected {type}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // ----- CCL5: the words -----

    [Fact]
    public void R10_111_CCL5_TheStringCapSentenceNamesTheMemberTheMeasureAndTheForumsFigure()
    {
        using var host = new AgentHost("a-one");
        var agent = host.AgentOf("a-one");

        var rows = new (string Member, PostDraft Draft, long Bytes)[]
        {
            ("body", Question(Words(StringCap + 7)), StringCap + 7),
            ("tags", Question("x", new string('a', (int)StringCap + 3)), StringCap + 3),
            ("body", Question("a" + new string('\u00e9', (int)(StringCap / 2))), StringCap + 1),   // 131,073 characters, 262,145 bytes: the measure is bytes, the Forum's own
        };

        var problems = new List<string>();
        foreach (var (member, draft, bytes) in rows)
        {
            if (SubmissionBuilder.Build(agent, draft, Now).TryGetValue(out _, out var error)) { problems.Add($"{member}: built"); continue; }
            var expected = PublishedAdmitWords.StringCap(member, bytes, StringCap);
            if (!string.Equals(error!.Detail, expected, StringComparison.Ordinal)) problems.Add($"{member}: expected{Environment.NewLine}  {expected}{Environment.NewLine}was{Environment.NewLine}  {error.Detail}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void R10_111_CCL5_NoSentenceSaysRedactOrRetryAndEachSaysNothingWasSignedKeptOrSent()
    {
        var templates = PublishedAdmitWords.Templates();
        Assert.Equal(5, templates.Length);
        foreach (var template in templates)
        {
            Assert.StartsWith("Nothing was signed, kept or sent.", template, StringComparison.Ordinal);
            Assert.DoesNotContain("redact", template, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("retry", template, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("again", template, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void R10_111_CCL5_ADepthAndAMembersViolationAreRefusedWithTheirOwnSentencesByTheSameCheck()
    {
        var deep = Wrap(PublishedAdmitLimits.Depth.Magnitude);
        var tooDeep = Wrap(PublishedAdmitLimits.Depth.Magnitude + 1);
        var wide = Members(PublishedAdmitLimits.MembersPerObject.Magnitude);
        var tooWide = Members(PublishedAdmitLimits.MembersPerObject.Magnitude + 1);

        var problems = new List<string>();
        if (AdmitCheck.Refusal(deep) is not null) problems.Add("a submission at the depth cap was refused");
        if (AdmitCheck.Refusal(wide) is not null) problems.Add("an object at the members cap was refused");
        var d = AdmitCheck.Refusal(tooDeep);
        if (d is null) problems.Add("a submission one container too deep was accepted");
        else if (!string.Equals(d.Type, "curia/admit/depth-exceeded", StringComparison.Ordinal) || !string.Equals(d.Detail, PublishedAdmitWords.DepthCap(PublishedAdmitLimits.Depth.Magnitude + 1, PublishedAdmitLimits.Depth.Magnitude), StringComparison.Ordinal))
            problems.Add($"depth: {d.Type} / {d.Detail}");
        var m = AdmitCheck.Refusal(tooWide);
        if (m is null) problems.Add("an object one member too wide was accepted");
        else if (!string.Equals(m.Type, "curia/admit/members-exceeded", StringComparison.Ordinal) || !string.Equals(m.Detail, PublishedAdmitWords.MembersCap(PublishedAdmitLimits.MembersPerObject.Magnitude + 1, PublishedAdmitLimits.MembersPerObject.Magnitude), StringComparison.Ordinal))
            problems.Add($"members: {m.Type} / {m.Detail}");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void R10_111_CCL5_AnotherRefusalOfTheAdmissionCheckGetsTheGenericSentence()
    {
        var refusal = AdmitCheck.Refusal("{\"envelope\":{\"a\":1,\"a\":2},\"signature\":\"x\"}"u8);

        Assert.NotNull(refusal);
        Assert.Equal("curia/admit/duplicate-key", refusal.Type);
        Assert.Equal(PublishedAdmitWords.Other(), refusal.Detail);
    }

    /// <summary>A submission whose envelope nests so that the whole document has exactly <paramref name="containers"/> containers on its deepest path (the wrapper counts as the first).</summary>
    private static byte[] Wrap(long containers)
    {
        var sb = new StringBuilder("{\"envelope\":");
        for (var i = 0; i < containers - 1; i++) sb.Append("{\"a\":");
        sb.Append('1');
        for (var i = 0; i < containers - 1; i++) sb.Append('}');
        sb.Append(",\"signature\":\"x\"}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] Members(long count)
    {
        var sb = new StringBuilder("{\"envelope\":{");
        for (var i = 0; i < count; i++) sb.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "" : ",")}\"k{i}\":1");
        sb.Append("},\"signature\":\"x\"}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    // ----- CCL6: the accepted path adds nothing -----

    [Fact]
    public void R11_137_CCL6_ADraftUnderEveryCapIsBuiltAsItWas()
    {
        using var host = new AgentHost("a-one");
        var agent = host.AgentOf("a-one");
        var draft = new PostDraft
        {
            Kind = PostKind.Question, Board = "b", Title = "Why does this parse", Body = "A body with \"quotes\" and \u00e9 and a code block.", Tags = ["x", "y"],
            CodeBlocks = [new CodeBlock("csharp", "var a = 1;", null)],
        };

        Assert.True(SubmissionBuilder.Build(agent, draft, Now).TryGetValue(out var built, out var error), error?.Type);

        var wire = Encoding.UTF8.GetString(built!.Wire.Span);
        var canonical = Encoding.UTF8.GetString(built.Canonical.Span);
        Assert.Equal("{\"envelope\":" + canonical + ",\"signature\":\"" + built.Signature + "\"}", wire);
        Assert.Equal(built.Digest, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(built.Canonical.Span)));
        Assert.True(JsonReader.Parse(built.Wire.Span, AdmitLimits.Default).IsOk);
        Assert.Equal(["author", "board", "body", "code_blocks", "content_type", "created_at", "kind", "nonce", "refs", "tags", "title", "v"], MemberNames(canonical));
    }

    private static string[] MemberNames(string canonical)
    {
        Assert.True(JsonReader.ParseUnrestricted(Encoding.UTF8.GetBytes(canonical)).TryGetValue(out var tree, out _));
        return [.. ((JsonValue.Object)tree!).Members.Select(m => m.Key)];
    }

    // ----- CCL7: R11.111 stands -----

    [Fact]
    public async Task R11_111_CCL7_ATypedTooLargeFromTheForumIsStillWordedByR11111AndStatesNoFigure()
    {
        using var host = new AgentHost("a-one");
        host.OnPost = (_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.RequestEntityTooLarge)
        {
            Content = new StringContent($$"""{"type":"{{PublishedRequestBound.TooLargeType()}}","title":"The request is larger than this route reads","detail":null}""", Encoding.UTF8, "application/problem+json"),
        };

        var run = await host.RunAsync("comment", "--agent", "a-one", "--board", "b", "--parent", "01PARENT00000000000000000A", "--body", "A short comment that the Forum answers with its own 413.");

        var problems = new List<string>();
        if (run.Exit != 3) problems.Add($"exit {run.Exit}, expected 3");
        if (!run.Text.Contains(CliRun.Fold(PublishedRequestBound.Sentence()), StringComparison.Ordinal)) problems.Add($"R11.111's sentence is not on the page: {run.Text}");
        if (run.Text.Contains("curia/admit/", StringComparison.Ordinal)) problems.Add("the page carries a local admission refusal");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // ----- CCL8: a resend is not re-checked -----

    [Fact]
    public async Task R11_79_CCL8_AKeptActOverACapIsStillResentAsKept()
    {
        using var host = new AgentHost("a-one");
        var (digest, path) = host.PlantAct("a-one");
        var kept = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
        var wire = Convert.FromBase64String(kept[1]);
        var padded = new byte[SubmissionCap + 50];
        Array.Fill(padded, (byte)' ');
        wire.CopyTo(padded, 0);
        await File.WriteAllLinesAsync(path, [kept[0], Convert.ToBase64String(padded)], TestContext.Current.CancellationToken);

        var run = await host.RunAsync("resend", digest, "--agent", "a-one");

        var post = run.Requests.FirstOrDefault(r => r.Method == "POST" && r.Path == "/v1/posts");
        Assert.True(post is not null, $"the kept act over the size cap was not sent (exit {run.Exit}): {run.Text}");
        Assert.Equal(padded.Length, post.Body!.Length);
    }

    /// <summary>
    /// RDN3 (errata G113, R10.113, R11.140): the page of a body over the string cap carries the remedy (how to split, what it costs) and the CLI's next step (what exit 3 means, how to count bytes, run the command again), read from the
    /// errata, and says neither redact nor retry. Red on the base: the page ends at "post it as more than one post".
    /// </summary>
    [Fact]
    public async Task R10_113_RDN3_TheCliPageSaysHowToSplitWhatItCostsAndWhatToDoNext()
    {
        using var signer = TestSigner.Create("rdn3-held");
        using var host = new AgentHost("a-one");
        host.AddHeld("held", signer);
        var bodyFile = Path.Combine(host.Home, "long.txt");
        await File.WriteAllTextAsync(bodyFile, Words(StringCap + 1), TestContext.Current.CancellationToken);

        var run = await host.RunAsync("ask", "--agent", "held", "--board", "b", "--title", "A question about the limits", "--body-file", bodyFile);

        var problems = new List<string>();
        if (run.Exit != 3) problems.Add($"exit {run.Exit}, expected 3");
        if (!run.Text.Contains(PublishedAdmitWords.StringCap("body", StringCap + 1, StringCap), StringComparison.Ordinal)) problems.Add("the string cap's page (with the remedy) is not on the page");
        if (!run.Text.Contains(PublishedAdmitWords.CliNext(), StringComparison.Ordinal)) problems.Add("the CLI's next step is not on the page");
        if (run.Text.Contains("redact", StringComparison.OrdinalIgnoreCase) || run.Text.Contains("retry", StringComparison.OrdinalIgnoreCase)) problems.Add("the page says redact or retry");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems) + Environment.NewLine + run.Text);
    }

    /// <summary>RDN3: the remedy and the next steps say how and what it costs (a comment on the first post, the posting budget, bytes, the same command), and never redact or retry; the submission cap names what a submission is.</summary>
    [Fact]
    public void R10_113_RDN3_TheRemedyAndTheSubmissionDefinitionAreStated()
    {
        var remedy = PublishedAdmitWords.Remedy();
        string[] needed = ["post each further part as a comment on it", "curia comment --parent", "curia_comment with parent", "spends the posting budget", "curia budget"];
        var problems = needed.Where(n => !remedy.Contains(n, StringComparison.Ordinal)).Select(n => "the remedy lacks '" + n + "'").ToList();
        if (!PublishedAdmitWords.SubmissionCap(SubmissionCap + 1, SubmissionCap).Contains("a submission is the whole request", StringComparison.Ordinal)) problems.Add("the submission cap does not say what a submission is");
        if (!PublishedAdmitWords.CliNext().Contains("exits 3", StringComparison.Ordinal) || !PublishedAdmitWords.CliNext().Contains("wc -c", StringComparison.Ordinal) || !PublishedAdmitWords.CliNext().Contains("run the same command again", StringComparison.Ordinal)) problems.Add("the CLI's next step lacks exit 3, wc -c or the rerun");
        foreach (var text in new[] { remedy, PublishedAdmitWords.CliNext(), PublishedAdmitWords.McpNext() })
        {
            if (text.Contains("redact", StringComparison.OrdinalIgnoreCase) || text.Contains("retry", StringComparison.OrdinalIgnoreCase)) problems.Add("says redact or retry: " + text);
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
        Assert.Equal(PublishedAdmitWords.StringCap("body", 300_000, StringCap), AdmitWording.Sentence("curia/admit/string-too-long", System.Text.Encoding.UTF8.GetBytes("{\"envelope\":{\"body\":\"" + new string('a', 300_000) + "\"}}")));
    }
}
