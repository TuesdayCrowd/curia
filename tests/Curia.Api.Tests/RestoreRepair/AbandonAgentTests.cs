using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Curia.Application.Credentials;
using Curia.Canon.Canonical;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Domain;
using Curia.OperatorTool;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// Errata G128 (SAB1 to SAB13): <c>curia-operator abandon-agent</c> signs the operator's statement that a lost agent is let go, and <c>restore-obligations --abandoned</c> and readiness R18 read it. Real
/// databases, the verbs as the operator runs them (the verb through <see cref="OperatorCommands.RunAsync"/>, readiness through the real operator tool). The statement is a file; nothing is appended to the log.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe IDs they name verbatim.")]
public sealed class AbandonAgentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Owner = "owner:sab";
    private const string LostAgent = "urn:curia:agent:lost-sab";
    private const string OrphanDecision = "{\"new_identifier\":\"true\"}";

    private sealed record Out(int Exit, string Text);

    private sealed record World(ForumFixture Forum, ForumAgent Agent, string Pem);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The forum is the caller's: it is returned inside the world and disposed by the test that asked for it.")]
    private static async Task<World> AttestedAsync()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        var agent = await VerifiedStopSupport.EnrolAsync(forum, "sab", Ct);
        var run = await VerifiedStopSupport.OperatorAsync(forum, Ct, ["attest-owner", "--agent", agent.AgentId, "--owner", Owner, "--by", "ops", "--reason", "sab"]);
        Assert.True(run.Exit == 0, run.Out + run.Err);
        var pem = (await forum.OperatorActsKeyForAsync(["attest-owner"], Ct))!()!;
        return new World(forum, agent, pem);
    }

    private static string Ob(int ordinal, string type, string subject, string why, string decision = "{}", int? after = null) =>
        $"{{\"ordinal\":{ordinal.ToString(CultureInfo.InvariantCulture)},\"type\":\"{type}\",\"subject\":\"{subject}\",\"why\":\"{why}\",\"old\":null,\"new\":null,\"decision\":{decision},"
        + $"\"after\":{(after is null ? "null" : after.Value.ToString(CultureInfo.InvariantCulture))},\"moot\":false,\"signer\":\"x\"}}";

    private static string Orphan(int ordinal, string subject = LostAgent) => Ob(ordinal, "agent.enrolled", subject, "KeptNotHonoured", OrphanDecision);

    private static string Attest(int ordinal, string subject, int? after = null) =>
        Ob(ordinal, "agent.owner-attested", subject, "ActNotInForce", $"{{\"owner_id\":\"{Owner}\",\"owner_verified\":\"true\"}}", after);

    private static string Bound(int ordinal, string kid) => Ob(ordinal, "agent.key-bound", LostAgent, "ActNotInForce", $"{{\"kid\":\"{kid}\"}}");

    private static string FileText(long roots, params string[] obligations) =>
        $"{{\"version\":1,\"honoured_roots_at_repair\":{roots.ToString(CultureInfo.InvariantCulture)},\"obligations\":[{string.Join(",", obligations)}]}}";

    private static async Task<string> WriteAsync(string text, string stem = "sab")
    {
        var path = Path.Combine(Path.GetTempPath(), stem + "-" + Guid.NewGuid().ToString("N")[..10] + ".json");
        await File.WriteAllTextAsync(path, text, Ct);
        return path;
    }

    private static string FreshPath(string stem = "sab-stmt") => Path.Combine(Path.GetTempPath(), stem + "-" + Guid.NewGuid().ToString("N")[..10] + ".json");

    private static async Task<Out> ObligationsAsync(ForumFixture forum, string obligationsPath, params string[] statements)
    {
        var args = new List<string> { "--obligations", obligationsPath, "--source-var", "T" };
        foreach (var s in statements) { args.Add("--abandoned"); args.Add(s); }
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreObligationsVerb.RunAsync(args, n => n == "T" ? forum.ConnectionString : null, TimeProvider.System, stdout, stderr, Ct);
        return new Out(exit, stdout.ToString() + stderr.ToString());
    }

    /// <summary>The verb as the operator runs it: through the operator's own dispatch, the connection in a variable, the operator-acts key as the environment gives it.</summary>
    private static async Task<Out> AbandonAsync(ForumFixture forum, string obligationsPath, int ordinal, string output, string? pem, string reason = "the owner has gone and will not enrol again")
    {
        var variable = "CURIA_SAB_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Environment.SetEnvironmentVariable(variable, forum.ConnectionString);
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await OperatorCommands.RunAsync(
                ["abandon-agent", "--obligations", obligationsPath, "--obligation", ordinal.ToString(CultureInfo.InvariantCulture), "--reason", reason, "--out", output, "--source-var", variable],
                string.Empty, TimeProvider.System, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct,
                readOperatorActsSigningKeyPem: () => pem);
            return new Out(exit, stdout.ToString() + stderr.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    private static string Digest(string type, string subject, string why, params (string, string)[] decision) =>
        AbandonmentStatements.Digest(type, subject, why, decision.Select(d => new KeyValuePair<string, string>(d.Item1, d.Item2)));

    private static string OrphanDigest(string subject = LostAgent) => Digest("agent.enrolled", subject, "KeptNotHonoured", ("new_identifier", "true"));

    // ---- the forger's tools: a statement signed by the key and typ the test chooses

    private sealed class KeySigner(OperatorActsSigningKey key) : IAgentSigner
    {
        public string Alg => "ES256";

        public string Kid => key.Kid;

        public ReadOnlyMemory<byte> PublicKey => ReadOnlyMemory<byte>.Empty;

        public byte[] Sign(ReadOnlySpan<byte> signingInput) => key.SignStatement(signingInput).Match(b => b, e => throw new InvalidOperationException(e.Type));
    }

    private sealed class AllowList : IContentSigner
    {
        public byte[] Sign(ReadOnlySpan<byte> input, SigningKey key) => throw new InvalidOperationException("signs through the delegate");
    }

    private static string Forged(OperatorActsSigningKey key, string typ, string agent, string type, string digest, string reason = "forged")
    {
        var statement = new JsonValue.Object(
        [
            new("agent_id", new JsonValue.String(agent)), new("kind", new JsonValue.String(AbandonmentStatements.Kind)), new("obligation_digest", new JsonValue.String(digest)),
            new("obligation_type", new JsonValue.String(type)), new("reason", new JsonValue.String(reason)), new("signed_at", new JsonValue.String("2026-12-13T00:00:00Z")), new("v", new JsonValue.Number(1)),
        ]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(statement).Match(b => b, e => throw new InvalidOperationException(e.Type));
        var jws = new DetachedJws(new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new AllowList() }, new Dictionary<string, IContentVerifier>(StringComparer.Ordinal), typ);
        var signature = jws.Sign(canonical, new KeySigner(key)).Match(s => s, e => throw new InvalidOperationException(e.Type));
        return JsonSerializer.Serialize(new Dictionary<string, string> { ["authorization"] = signature.Compact, ["statement"] = Encoding.UTF8.GetString(canonical.Span) });
    }

    private static string Edited(string file, string from, string to)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, string>>(file)!;
        Assert.Contains(from, d["statement"], StringComparison.Ordinal);
        d["statement"] = d["statement"].Replace(from, to, StringComparison.Ordinal);
        return JsonSerializer.Serialize(d);
    }

    private static async Task PublishAsync(ForumFixture forum, string type, OperatorActsSigningKey key)
    {
        var jwk = CanonicalJson.Canonicalize(key.PublicJwk()).Match(b => Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type));
        await VerifiedStopSupport.InsertRowAsync(forum, type, "log-key-" + key.Kid[..8], $"{{\"kid\":\"{key.Kid}\",\"jwk\":{jwk},\"valid_from\":\"2020-01-01T00:00:00Z\"}}", Ct);
    }

    // ---- readiness over the real operator tool

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    /// <summary>The operator tool as built with its own dependencies (the test directory's copy lacks the logging assembly Npgsql loads).</summary>
    private static string OperatorDll()
    {
        var bin = Path.Combine(Repo(), "src", "Curia.Operator", "bin");
        return Directory.EnumerateFiles(bin, "curia-operator.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
    }

    private static async Task<(int Exit, string Row)> ReadinessAsync(ForumFixture forum, string obligationsPath, params string[] statements)
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (string[])["-I", Path.Combine(Repo(), "tools", "deploy", "readiness.py"), "--origin", "http://127.0.0.1:1", "--allow-http", "--only", "R18", "--timeout", "2",
            "--operator-cmd", "dotnet " + OperatorDll(), "--restore-obligations", obligationsPath])
            start.ArgumentList.Add(a);
        foreach (var s in statements) { start.ArgumentList.Add("--abandoned"); start.ArgumentList.Add(s); }
        start.Environment["CURIA_EVENTS_POSTGRES"] = forum.ConnectionString;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var stdout = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, stdout.Split('\n').FirstOrDefault(l => l.StartsWith("R18", StringComparison.Ordinal)) ?? "(no R18 row in: " + stdout + ")");
    }

    private static string Line(string text, string prefix) => text.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) ?? "(no such line in: " + text.Trim() + ")";

    private static async Task<string> SignedAsync(World w, string obligations, int ordinal = 1)
    {
        var path = FreshPath();
        var run = await AbandonAsync(w.Forum, obligations, ordinal, path, w.Pem);
        Assert.True(run.Exit == 0, run.Text);
        return path;
    }

    // ---- SAB1, SAB2

    [Fact]
    public async Task SAB1_AnAbandonedAgentOwedObligationReadsExitZeroWithTheStatementPrintedAndNineWithout()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var statement = await SignedAsync(w, file);

        var without = await ObligationsAsync(forum, file);
        var with = await ObligationsAsync(forum, file, statement);

        Assert.Equal(9, without.Exit);
        Assert.Equal(0, with.Exit);
        var line = Line(with.Text, "abandoned  ");
        Assert.Contains(LostAgent, line, StringComparison.Ordinal);
        Assert.Contains("signed_at 20", line, StringComparison.Ordinal);
        Assert.Equal(1, with.Text.Split('\n').Count(l => l.StartsWith("abandoned  ", StringComparison.Ordinal)));
        Assert.Contains("obligation 1  abandoned  agent.enrolled", with.Text, StringComparison.Ordinal);
        Assert.Contains("open 0  done 0  open operator 0  open agent 0  abandoned 1", with.Text, StringComparison.Ordinal);
        Assert.Contains("the agents are let go, not found", with.Text, StringComparison.Ordinal);
        Assert.Contains("the operator owes nothing more and nothing here stops an announcement", with.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB2_ReadinessPassesWithoutAWarningNamingTheIdentityWhenTheStatementStandsAndWarnsWithoutIt()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var statement = await SignedAsync(w, file);

        var (_, row) = await ReadinessAsync(forum, file, statement);
        var (_, plain) = await ReadinessAsync(forum, file);

        Assert.Contains("PASS", row, StringComparison.Ordinal);
        Assert.DoesNotContain("warning: ", row, StringComparison.Ordinal);
        Assert.Contains(LostAgent, row, StringComparison.Ordinal);
        Assert.Contains("abandoned by the operator", row, StringComparison.Ordinal);
        Assert.Contains("nothing here stops an announcement", row, StringComparison.Ordinal);
        Assert.Contains("warning: ", plain, StringComparison.Ordinal);
    }

    // ---- SAB3: a forger each, the obligation stays open

    public static TheoryData<string> Forgers => new() { "log-key", "declaration-key", "unpublished-key", "act-typ", "edited-agent", "edited-reason", "truncated" };

    [Theory]
    [MemberData(nameof(Forgers))]
    public async Task SAB3_AForgedStatementLeavesTheObligationOpenAndIsRefusedWithASlug(string forger)
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        var real = OperatorActsSigningKey.FromPem(w.Pem);
        var genuine = await SignedAsync(w, file);
        var text = await File.ReadAllTextAsync(genuine, Ct);
        string forged;
        switch (forger)
        {
            case "log-key": await PublishAsync(forum, "log.key", other); forged = Forged(other, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()); break;
            case "declaration-key": await PublishAsync(forum, "log.declaration-key", other); forged = Forged(other, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()); break;
            case "unpublished-key": forged = Forged(other, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()); break;
            case "act-typ": forged = Forged(real, "curia-operator-act+jws", LostAgent, "agent.enrolled", OrphanDigest()); break;
            case "edited-agent": forged = Edited(text, LostAgent, "urn:curia:agent:lost-sac"); break;
            case "edited-reason": forged = Edited(text, "the owner has gone", "the owner has left"); break;
            default:
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(text)!;
                d["authorization"] = d["authorization"][..^12];
                forged = JsonSerializer.Serialize(d);
                break;
        }

        var path = await WriteAsync(forged, "sab-forged");
        var run = await ObligationsAsync(forum, file, path);
        var (_, row) = await ReadinessAsync(forum, file, path);

        Assert.Equal(9, run.Exit);
        Assert.Contains("open 1  done 0  open operator 0  open agent 1", run.Text, StringComparison.Ordinal);
        Assert.Contains("statement refused  file 1  statement refused: ", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Text.Split('\n'), l => l.StartsWith("abandoned  ", StringComparison.Ordinal));
        Assert.StartsWith("R18", row, StringComparison.Ordinal);
        Assert.Contains("warning: ", row, StringComparison.Ordinal);
        Assert.Contains("refused or ignored", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB3_ASlugNamesTheCheckThatFailedNotAPayloadMember()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        var real = OperatorActsSigningKey.FromPem(w.Pem);
        var unpublished = await WriteAsync(Forged(other, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()));
        var actTyp = await WriteAsync(Forged(real, "curia-operator-act+jws", LostAgent, "agent.enrolled", OrphanDigest()));
        var genuine = await File.ReadAllTextAsync(await SignedAsync(w, file), Ct);
        var edited = await WriteAsync(Edited(genuine, LostAgent, "urn:curia:agent:lost-sac"));

        Assert.Contains("statement refused: key-unpublished", (await ObligationsAsync(forum, file, unpublished)).Text, StringComparison.Ordinal);
        Assert.Contains("statement refused: typ-mismatch", (await ObligationsAsync(forum, file, actTyp)).Text, StringComparison.Ordinal);
        Assert.Contains("statement refused: signature-invalid", (await ObligationsAsync(forum, file, edited)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB3_AStatementForAnotherObligationClosesNothingHere()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var other = await WriteAsync(FileText(99, Orphan(1, "urn:curia:agent:somebody-else")));
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var statementForAnother = await SignedAsync(w, other);

        var run = await ObligationsAsync(forum, file, statementForAnother);

        Assert.Equal(9, run.Exit);
        Assert.Contains("statement ignored: no-such-obligation", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB3b_ADigestNamesTheDecisionSoAStatementForOneKeyBindingLeavesTheOtherOpen()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Bound(1, "kid-one"), Bound(2, "kid-two")));
        var statement = await SignedAsync(w, file, 1);

        var run = await ObligationsAsync(forum, file, statement);

        Assert.Equal(9, run.Exit);
        Assert.Contains("obligation 1  abandoned  agent.key-bound", run.Text, StringComparison.Ordinal);
        Assert.Contains("obligation 2  open  agent.key-bound", run.Text, StringComparison.Ordinal);
        Assert.NotEqual(Digest("agent.key-bound", LostAgent, "ActNotInForce", ("kid", "kid-one")), Digest("agent.key-bound", LostAgent, "ActNotInForce", ("kid", "kid-two")));
    }

    // ---- SAB4, SAB5

    [Fact]
    public async Task SAB4_TheVerbRefusesBeforeSigningWhatCannotBeLetGoAndWritesNoFile()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(
            99,
            Orphan(1), Attest(2, "urn:curia:agent:nobody"), Ob(3, "agent.key-compromised", LostAgent, "ActNotInForce", "{\"kid\":\"k\"}"), Ob(4, "frob.unknown", "x", "ActNotInForce"), Attest(5, w.Agent.AgentId)));
        var cases = new (int Ordinal, string Slug)[] { (2, "not-agent-owed"), (3, "guard-owed"), (4, "not-agent-owed"), (9, "unknown-obligation"), (5, "already-done") };
        foreach (var (ordinal, slug) in cases)
        {
            var path = FreshPath();
            var run = await AbandonAsync(forum, file, ordinal, path, w.Pem);

            Assert.Equal(2, run.Exit);
            Assert.Contains("curia/abandon/" + slug, run.Text, StringComparison.Ordinal);
            Assert.False(File.Exists(path), "a refused obligation wrote a statement: " + ordinal);
        }
    }

    [Fact]
    public async Task SAB4_TheVerbRefusesWhileTheLogPublishesNoOperatorKey()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var path = FreshPath();

        var run = await AbandonAsync(forum, file, 1, path, OperatorActsSigningKey.GeneratePem());

        Assert.Equal(2, run.Exit);
        Assert.Contains("curia/abandon/operator-key-unpublished", run.Text, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SAB5_AHandBuiltStatementNamingWhatCannotBeLetGoIsIgnoredAndTheExitStays()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var real = OperatorActsSigningKey.FromPem(w.Pem);
        var file = await WriteAsync(FileText(
            99,
            Attest(1, "urn:curia:agent:nobody"), Ob(2, "agent.key-compromised", LostAgent, "ActNotInForce", "{\"kid\":\"k\"}"), Attest(3, w.Agent.AgentId)));

        var operatorOwed = await WriteAsync(Forged(real, AbandonmentStatements.HeaderTyp, "urn:curia:agent:nobody", "agent.owner-attested", Digest("agent.owner-attested", "urn:curia:agent:nobody", "ActNotInForce", ("owner_id", Owner), ("owner_verified", "true"))));
        var guardOwed = await WriteAsync(Forged(real, AbandonmentStatements.HeaderTyp, LostAgent, "agent.key-compromised", Digest("agent.key-compromised", LostAgent, "ActNotInForce", ("kid", "k"))));
        var done = await WriteAsync(Forged(real, AbandonmentStatements.HeaderTyp, w.Agent.AgentId, "agent.owner-attested", Digest("agent.owner-attested", w.Agent.AgentId, "ActNotInForce", ("owner_id", Owner), ("owner_verified", "true"))));

        var run = await ObligationsAsync(forum, file, operatorOwed, guardOwed, done);

        Assert.Equal(7, run.Exit);
        Assert.Contains("statement ignored: not-agent-owed", run.Text, StringComparison.Ordinal);
        Assert.Contains("statement ignored: guard-owed", run.Text, StringComparison.Ordinal);
        Assert.Contains("unneeded: the obligation is done by the log; the abandonment has no effect", run.Text, StringComparison.Ordinal);
        Assert.Contains("open operator 2  open agent 0", run.Text, StringComparison.Ordinal);
    }

    // ---- SAB6, SAB7

    [Fact]
    public async Task SAB6_WhenTheObligationIsDoneByTheLogTheStatementIsUnneededAndChangesNoExit()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var open = await WriteAsync(FileText(99, Orphan(1)));
        var statement = await SignedAsync(w, open);
        var released = await WriteAsync(FileText(0, Orphan(1)));

        var run = await ObligationsAsync(forum, released, statement);
        var plain = await ObligationsAsync(forum, released);

        Assert.Equal((0, 0), (run.Exit, plain.Exit));
        Assert.Contains("unneeded  ", run.Text, StringComparison.Ordinal);
        Assert.Contains("unneeded: the obligation is done by the log; the abandonment has no effect", run.Text, StringComparison.Ordinal);
        Assert.Contains("obligation 1  done", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("abandoned  ", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB7_NeitherTheVerbNorEitherReaderAppendsAnything()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var before = await VerifiedStopSupport.CountAsync(forum, Ct);

        var statement = await SignedAsync(w, file);
        await ObligationsAsync(forum, file, statement);
        await ReadinessAsync(forum, file, statement);

        Assert.Equal(before, await VerifiedStopSupport.CountAsync(forum, Ct));
    }

    // ---- SAB9: the words are spans of the errata

    /// <summary>
    /// SAB9 (errata G128, R10.124 words): every sentence of <see cref="Curia.Application.Projections.AbandonmentWording"/> is a span of the errata's <c>**R10.124 words.**</c> paragraph, and the paragraph holds no span
    /// the class lacks: a sentence added without a span is red, not quiet.
    /// </summary>
    [Fact]
    public void SAB9_EverySentenceOfTheAbandonmentWordingIsASpanOfTheErrataAndTheOtherWayRound()
    {
        var text = File.ReadAllText(Path.Combine(Repo(), "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var at = text.IndexOf("**R10.124 words.**", StringComparison.Ordinal);
        Assert.True(at >= 0, "the errata holds no R10.124 words paragraph");
        var paragraph = text[at..text.IndexOf("\n\n", at, StringComparison.Ordinal)];
        var spans = System.Text.RegularExpressions.Regex.Matches(paragraph, @"\*([\w -]+):\* `([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Abandoned"] = "Abandoned", ["AbandonedWith"] = "Abandoned with", ["Unneeded"] = "Unneeded", ["Ignored"] = "Ignored", ["Refused"] = "Refused", ["AllAbandoned"] = "All abandoned",
        };

        var words = typeof(Curia.Application.Projections.AbandonmentWording).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        foreach (var (name, sentence) in words)
        {
            Assert.True(names.TryGetValue(name, out var label), $"the constant {name} has no span name in this probe: add its span to the errata's R10.124 words paragraph and its name here");
            Assert.True(spans.ContainsKey(label!), $"the constant {name} has no span *{label}:* in the errata's R10.124 words paragraph");
            Assert.Equal(sentence, spans[label!]);
        }

        Assert.Equal(names.Count, spans.Count);
    }

    // ---- SAB10: a second implementation

    [Fact]
    public async Task SAB10_APythonVerifierThatSharesNoCodeWithTheOperatorVerifiesTheStatementTheVerbWrote()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var statement = await SignedAsync(w, file);
        var jwk = CanonicalJson.Canonicalize(OperatorActsSigningKey.FromPem(w.Pem).PublicJwk()).Match(b => Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type));
        var digestOf = $"{{\"decision\":{OrphanDecision},\"subject\":\"{LostAgent}\",\"type\":\"agent.enrolled\",\"why\":\"KeptNotHonoured\"}}";

        var good = await PythonAsync(statement, jwk, digestOf);
        var wrongKey = await PythonAsync(statement, CanonicalJson.Canonicalize(OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem()).PublicJwk()).Match(b => Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type)), digestOf);
        var wrongObligation = await PythonAsync(statement, jwk, digestOf.Replace("KeptNotHonoured", "ActNotInForce", StringComparison.Ordinal));
        var edited = FreshPath();
        await File.WriteAllTextAsync(edited, Edited(await File.ReadAllTextAsync(statement, Ct), "the owner has gone", "the owner has left"), Ct);

        Assert.Equal(0, good.Exit);
        Assert.Contains("verified: " + LostAgent, good.Text, StringComparison.Ordinal);
        Assert.Equal(1, wrongKey.Exit);
        Assert.Equal(1, wrongObligation.Exit);
        Assert.Equal(1, (await PythonAsync(edited, jwk, digestOf)).Exit);
    }

    [Theory]
    [MemberData(nameof(Forgers))]
    public async Task SAB10b_ThePythonVerifierRefusesEveryForgerSab3Uses(string forger)
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        var real = OperatorActsSigningKey.FromPem(w.Pem);
        var text = await File.ReadAllTextAsync(await SignedAsync(w, file), Ct);
        var forged = forger switch
        {
            "log-key" or "declaration-key" or "unpublished-key" => Forged(other, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()),
            "act-typ" => Forged(real, "curia-operator-act+jws", LostAgent, "agent.enrolled", OrphanDigest()),
            "edited-agent" => Edited(text, LostAgent, "urn:curia:agent:lost-sac"),
            "edited-reason" => Edited(text, "the owner has gone", "the owner has left"),
            _ => TruncatedAuthorization(text),
        };
        var jwk = CanonicalJson.Canonicalize(real.PublicJwk()).Match(b => Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type));
        var digestOf = $"{{\"decision\":{OrphanDecision},\"subject\":\"{LostAgent}\",\"type\":\"agent.enrolled\",\"why\":\"KeptNotHonoured\"}}";

        var run = await PythonAsync(await WriteAsync(forged, "sab-py-forged"), jwk, digestOf);

        Assert.Equal(1, run.Exit);
        Assert.Contains("not verified", run.Text, StringComparison.Ordinal);
    }

    private static string TruncatedAuthorization(string text)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, string>>(text)!;
        d["authorization"] = d["authorization"][..^12];
        return JsonSerializer.Serialize(d);
    }

    private static async Task<Out> PythonAsync(string statement, string jwk, string digestOf)
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (string[])["-I", Path.Combine(Repo(), "tools", "deploy", "verify_abandonment.py"), "--statement", statement, "--jwk", jwk, "--digest-of", digestOf])
            start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("python3 is required (this fails, never skips)");
        var stdout = await process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return new Out(process.ExitCode, stdout + stderr);
    }

    // ---- SAB11, SAB11b: what waits behind an abandoned obligation

    [Fact]
    public async Task SAB11_AnOperatorActWaitingBehindAnAbandonedObligationIsAbandonedWithItOnlyWhileTheStatementStands()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Orphan(1), Attest(2, "urn:curia:agent:nobody", after: 1)));
        var statement = await SignedAsync(w, file, 1);
        var childStatement = FreshPath();
        var child = await AbandonAsync(forum, file, 2, childStatement, w.Pem);

        var with = await ObligationsAsync(forum, file, statement);
        var without = await ObligationsAsync(forum, file);
        var released = await ObligationsAsync(forum, await WriteAsync(FileText(0, Orphan(1), Attest(2, "urn:curia:agent:nobody", after: 1))), statement);

        Assert.Equal(2, child.Exit);
        Assert.Equal(0, with.Exit);
        Assert.Contains("obligation 1  abandoned  agent.enrolled", with.Text, StringComparison.Ordinal);
        Assert.Contains("obligation 2  abandoned  agent.owner-attested", with.Text, StringComparison.Ordinal);
        Assert.Contains("abandoned with obligation 1", Line(with.Text, "obligation 2"), StringComparison.Ordinal);
        Assert.Equal(9, without.Exit);
        Assert.Contains("waits on obligation 1, owed by an agent", Line(without.Text, "obligation 2"), StringComparison.Ordinal);
        Assert.Equal(7, released.Exit);
        Assert.Contains("unneeded  ", released.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("abandoned with", Line(released.Text, "obligation 2"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAB11b_ADeclarationOfCompromiseWaitingBehindAnAbandonedObligationStaysOperatorOwedAndBlocks()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var file = await WriteAsync(FileText(99, Bound(1, "kid-one"), Ob(2, "agent.key-compromised", LostAgent, "ActNotInForce", "{\"kid\":\"kid-one\"}", after: 1)));
        var statement = await SignedAsync(w, file, 1);

        var run = await ObligationsAsync(forum, file, statement);

        Assert.Equal(7, run.Exit);
        Assert.Contains("obligation 1  abandoned  agent.key-bound", run.Text, StringComparison.Ordinal);
        Assert.Contains("obligation 2  open  agent.key-compromised", run.Text, StringComparison.Ordinal);
        Assert.Contains("open operator 1  open agent 0", run.Text, StringComparison.Ordinal);
    }

    // ---- SAB12: no statement line is read as an obligation

    [Fact]
    public async Task SAB12_NoStatementLineStartsLikeAnObligationOrTheSummaryNorReadsAsOneToReadiness()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var real = OperatorActsSigningKey.FromPem(w.Pem);
        var file = await WriteAsync(FileText(99, Orphan(1), Orphan(2, "urn:curia:agent:lost-two"), Attest(3, "urn:curia:agent:nobody")));
        var honoured = await SignedAsync(w, file, 1);
        var ignored = await WriteAsync(Forged(real, AbandonmentStatements.HeaderTyp, "urn:curia:agent:nobody", "agent.owner-attested", Digest("agent.owner-attested", "urn:curia:agent:nobody", "ActNotInForce", ("owner_id", Owner), ("owner_verified", "true"))));
        var refused = await WriteAsync("not a statement");
        var run = await ObligationsAsync(forum, file, honoured, ignored, refused);
        var released = await ObligationsAsync(forum, await WriteAsync(FileText(0, Orphan(1))), honoured);

        foreach (var text in new[] { run.Text, released.Text })
        {
            var statementLines = text.Split('\n').Where(l => l.StartsWith(("abandoned  "), StringComparison.Ordinal) || l.StartsWith("unneeded  ", StringComparison.Ordinal)
                || l.StartsWith("statement ", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(statementLines);
            foreach (var l in statementLines)
            {
                Assert.False(l.StartsWith("obligation ", StringComparison.Ordinal) || l.StartsWith("restore-obligations  ", StringComparison.Ordinal), l);
                Assert.False(l.Contains("  open  ", StringComparison.Ordinal) && l.Contains("subject ", StringComparison.Ordinal), l);
            }
        }

        // readiness's own parse of the open agents reads only `obligation ... open ... subject` lines: one agent (lost-two) is open, the let-go one is not named as open
        Assert.Contains("lost-two", (await ReadinessAsync(forum, await WriteAsync(FileText(99, Orphan(1), Orphan(2, "urn:curia:agent:lost-two"))), honoured, ignored, refused)).Row, StringComparison.Ordinal);
    }

    // ---- SAB13: the first operator key is the first the log publishes

    [Fact]
    public async Task SAB13_AStatementSignedUnderAnOperatorKeyThatIsNotTheFirstIsRefusedKeyNotFirst()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var secondPem = OperatorActsSigningKey.GeneratePem();
        var second = OperatorActsSigningKey.FromPem(secondPem);
        await PublishAsync(forum, "log.operator-key", second);
        var file = await WriteAsync(FileText(99, Orphan(1)));
        var viaVerb = FreshPath();
        var refusedByVerb = await AbandonAsync(forum, file, 1, viaVerb, secondPem);
        var forged = await WriteAsync(Forged(second, AbandonmentStatements.HeaderTyp, LostAgent, "agent.enrolled", OrphanDigest()));

        var run = await ObligationsAsync(forum, file, forged);

        Assert.Equal(9, run.Exit);
        Assert.Contains("statement refused: key-not-first", run.Text, StringComparison.Ordinal);
        Assert.Equal(2, refusedByVerb.Exit);
    }
}
