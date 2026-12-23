using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G159 (R11.177, defect D162): a receipt for an enrolment, a rotation or a retirement is believed only where its <c>agent_id</c> and <c>kid</c> equal those the request carried. The verbs
/// are driven in process against <see cref="KeyActDouble"/>, whose lifecycle and enrolment answers a probe scripts. The Forum's words are read from the errata.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReceiptNamesWhatWasSentTests
{
    private const string Kid0 = "a-0000abcd";

    private const string Enrolled = "urn:curia:agent:receipt-probe";

    private const string EnrolKid = "receipt-probe-1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static KeyActDouble.Key Key(string kid, long at, string status = "active", long? retiredAt = null) => new(kid, at, status, retiredAt);

    /// <summary>The title and, filled for <paramref name="member"/>, the detail of <c>R11.177 words</c>.</summary>
    private static (string Title, string Detail) Published(string member)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        var line = File.ReadAllLines(Path.Combine(dir!.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")).Single(l => l.StartsWith("**R11.177 words.**", StringComparison.Ordinal));
        string Span(string label) => Regex.Match(line, $@"\*{label}:\* `([^`]+)`", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        var (title, detail) = (Span("Title"), Span("Detail"));
        Assert.False(title.Length == 0 || detail.Length == 0, line);
        return (title, detail.Replace("<member>", member, StringComparison.Ordinal));
    }

    private static void SaysMismatch(string page, string member)
    {
        var (title, detail) = Published(member);
        Assert.Contains(title, page, StringComparison.Ordinal);
        Assert.Contains(detail, page, StringComparison.Ordinal);
        Assert.Contains("curia/client/receipt-mismatch", page, StringComparison.Ordinal);
    }

    private static string Receipt(string agentId, string kid) => JsonSerializer.Serialize(new Dictionary<string, object> { ["agent_id"] = agentId, ["kid"] = kid, ["log_index"] = 9 });

    private static void Answer(KeyActDouble forum, string agentId, string kid) => forum.LifecycleAnswers.Enqueue((HttpStatusCode.Created, Receipt(agentId, kid)));

    private static Task<(int Exit, string Stdout, string Stderr)> RotateAsync(KeyActRig rig) =>
        KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));

    private static Task<(int Exit, string Stdout, string Stderr)> RetireAsync(KeyActRig rig, string kid) =>
        KeyActRig.CaptureAsync(() => Program.RetireKeyAsync(rig.Client, rig.Session, rig.Store, rig.Profile(), kid, Ct));

    /// <summary>Two accepted rotations, so that two retired-from keys are retained: <see cref="Kid0"/> and the first new one. The double then serves all three.</summary>
    private static async Task<(string Retained, string Signing)> TwoRetainedAsync(KeyActRig rig)
    {
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1)], [0, 1]);
        var first = await RotateAsync(rig);
        Assert.True(first.Exit == 0, first.Stderr);
        var second = rig.Profile().Kid;
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1), Key(second, 3)], [0, 1, 3]);
        rig.Reload();
        rig.Double.AcceptedAt = 4;
        var again = await RotateAsync(rig);
        Assert.True(again.Exit == 0, again.Stderr);
        var third = rig.Profile().Kid;
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1), Key(second, 3), Key(third, 4)], [0, 1, 3, 4]);
        rig.Double.Requests.Clear();
        rig.Double.LifecycleBodies.Clear();
        rig.Reload();
        return (second, third);
    }

    private static void RetirementUnheard(KeyActRig rig, string kid, (int Exit, string Stdout, string Stderr) run)
    {
        Assert.Equal(ExitCode.ForumFault, run.Exit);
        var profile = rig.Profile();
        Assert.All(profile.Retained, k => Assert.False(k.Retired, k.Kid));
        var pending = Assert.Single(profile.Pending);
        Assert.Equal(kid, pending.Kid);
        Assert.DoesNotContain(profile.Acts, a => a.Kind == LifecycleAct.Retirement);
        Assert.Contains(KeyActWords.AfterNotHeard(pending, pending.SentAt, profile.Kid, profile.Slug).ToString(), run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_177_RC1_ARetirementReceiptNamingAnotherRetainedKeyMarksNeither()
    {
        using var rig = KeyActRig.Create();
        var (other, _) = await TwoRetainedAsync(rig);
        Answer(rig.Double, KeyActRig.AgentId, other);

        var run = await RetireAsync(rig, Kid0);

        SaysMismatch(run.Stderr, "kid");
        RetirementUnheard(rig, Kid0, run);
        TestContext.Current.TestOutputHelper?.WriteLine($"exit {run.Exit}\n{run.Stdout}{run.Stderr}");
    }

    [Theory]
    [InlineData("agent_id", "https://agents.example/b", Kid0)]
    [InlineData("kid", KeyActRig.AgentId, "A-0000ABCD")]
    [InlineData("agent_id", "https://agents.example/A", Kid0)]
    public async Task R11_177_RC2_ARetirementReceiptNamingAnotherIdentityOrAnotherCaseIsNotBelieved(string member, string agentId, string kid)
    {
        using var rig = KeyActRig.Create();
        await TwoRetainedAsync(rig);
        Answer(rig.Double, agentId, kid);

        var run = await RetireAsync(rig, Kid0);

        SaysMismatch(run.Stderr, member);
        RetirementUnheard(rig, Kid0, run);
    }

    [Theory]
    [InlineData("kid", null, "stranger-1")]
    [InlineData("agent_id", "https://agents.example/b", null)]
    [InlineData("kid", null, "UPPER")]
    public async Task R11_177_RC3_ARotationReceiptNamingAnotherKeyOrIdentityKeepsTheSigningKeyAndThePendingKey(string member, string? agentId, string? kid)
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1)], [0, 1]);
        var pem = await File.ReadAllTextAsync(Path.Combine(rig.Directory, "signing-key.pem"), Ct);
        rig.Double.OnLifecycleRequest = body =>
        {
            using var request = JsonDocument.Parse(body);
            using var statement = JsonDocument.Parse(request.RootElement.GetProperty("statement").GetString()!);
            var sentKid = statement.RootElement.GetProperty("kid").GetString()!;
            Answer(rig.Double, agentId ?? KeyActRig.AgentId, kid switch { null => sentKid, "UPPER" => sentKid.ToUpperInvariant(), _ => kid });
        };

        var run = await RotateAsync(rig);

        Assert.Equal(ExitCode.ForumFault, run.Exit);
        SaysMismatch(run.Stderr, member);
        var profile = rig.Profile();
        Assert.Equal(Kid0, profile.Kid);
        Assert.Equal(pem, await File.ReadAllTextAsync(Path.Combine(rig.Directory, "signing-key.pem"), Ct));
        var pending = Assert.Single(profile.Pending);
        Assert.Equal(LifecycleAct.Rotation, pending.Kind);
        Assert.True(File.Exists(rig.Store.RetainedKeyFile("a", pending.Kid)));
        Assert.DoesNotContain(profile.Acts, a => a.Kind == LifecycleAct.Rotation);
        Assert.Contains(KeyActWords.AfterNotHeard(pending, pending.SentAt, Kid0, "a").ToString(), run.Stderr, StringComparison.Ordinal);
    }

    private static string EnrolReceipt(string agentId, string kid) =>
        JsonSerializer.Serialize(new Dictionary<string, object> { ["agent_id"] = agentId, ["kid"] = kid, ["enrolled_at"] = "2026-01-01T00:00:00Z", ["owner_verified"] = false });

    /// <summary>A client home and the double as the Forum of <c>curia enrol</c>, which answers the enrolment with the scripted receipt.</summary>
    private sealed class EnrolScene : IDisposable
    {
        private const string Origin = "https://forum.test";

        private readonly string _home = Directory.CreateTempSubdirectory("curia-g159-").FullName;

        internal KeyActDouble Forum { get; } = new();

        internal ProfileStore Store => new(_home);

        internal EnrolScene() =>
            Forum.Routes["GET /v1/enroll/nonce"] = (HttpStatusCode.OK, """{"nonce":"g159-nonce","expires_at":"2099-01-01T00:00:00.0000000+00:00"}""");

        internal void Answer(string agentId, string kid) => Forum.Routes["POST /v1/agents"] = (HttpStatusCode.Created, EnrolReceipt(agentId, kid));

        internal AgentProfile Profile()
        {
            Assert.True(Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Title);
            return profile!;
        }

        internal async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string agentId = Enrolled, string kid = EnrolKid)
        {
            var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
            var savedFactory = Program.HttpClientFactory;
            try
            {
                Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", _home);
                Program.HttpClientFactory = forum => new HttpClient(Forum, disposeHandler: false) { BaseAddress = forum };
                return await KeyActRig.CaptureAsync(() => Program.RunAsync(["enrol", "--agent", "alice", "--agent-id", agentId, "--kid", kid, "--forum", Origin]));
            }
            finally
            {
                Program.HttpClientFactory = savedFactory;
                Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
            }
        }

        public void Dispose()
        {
            Forum.Dispose();
            Directory.Delete(_home, recursive: true);
        }
    }

    [Theory]
    [InlineData("kid", Enrolled, "stranger-1")]
    [InlineData("agent_id", "urn:curia:agent:somebody-else", EnrolKid)]
    [InlineData("kid", Enrolled, "RECEIPT-PROBE-1")]
    public async Task R11_177_RC4_AnEnrolmentReceiptNamingAnotherKeyOrIdentityRecordsNothingAndASecondRunCompletes(string member, string agentId, string kid)
    {
        using var scene = new EnrolScene();
        scene.Answer(agentId, kid);

        var run = await scene.RunAsync();

        Assert.Equal(ExitCode.ForumFault, run.Exit);
        SaysMismatch(run.Stderr, member);
        Assert.Null(scene.Profile().EnrolledAt);
        Assert.DoesNotContain("enrolled  ", run.Stdout, StringComparison.Ordinal);
        Assert.Contains(ProfileEnrolment.Unreached(scene.Profile()), run.Stderr, StringComparison.Ordinal);
        TestContext.Current.TestOutputHelper?.WriteLine($"exit {run.Exit}\n{run.Stdout}{run.Stderr}");

        scene.Answer(Enrolled, EnrolKid);
        scene.Forum.KeySet = KeyActDouble.KeySetJson([Key(EnrolKid, 1)], [0, 1]);   // the continuation reads it: the key it enrolled is listed live
        var again = await scene.RunAsync();

        Assert.True(again.Exit == ExitCode.Ok, again.Stderr);
        Assert.NotNull(scene.Profile().EnrolledAt);
    }

    [Fact]
    public async Task R11_177_RC5_MatchingReceiptsCompleteAfterANonceChallengeToo()
    {
        using var rig = KeyActRig.Create();
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1)], [0, 1]);
        rig.Double.Challenge = true;

        var rotated = await RotateAsync(rig);
        Assert.True(rotated.Exit == 0, rotated.Stderr);
        var next = rig.Profile().Kid;
        Assert.NotEqual(Kid0, next);
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1), Key(next, 3)], [0, 1, 3]);
        rig.Reload();

        var retired = await RetireAsync(rig, Kid0);
        Assert.True(retired.Exit == 0, retired.Stderr);
        Assert.True(Assert.Single(rig.Profile().Retained).Retired);
        Assert.Empty(rig.Profile().Pending);

        using var scene = new EnrolScene();
        scene.Answer(Enrolled, EnrolKid);
        var enrolled = await scene.RunAsync();
        Assert.True(enrolled.Exit == 0, enrolled.Stderr);
        Assert.NotNull(scene.Profile().EnrolledAt);
    }

    /// <summary>A profile whose identifier and kid are held decomposed: the signed statement carries them in NFC, the double echoes the statement, and that echo is not a mismatch.</summary>
    [Fact]
    public async Task R11_177_RC6_AProfileHoldingDecomposedNamesIsNotRefusedByTheNfcEcho()
    {
        const string AgentId = "urn:curia:agent:cafe\u0301-probe";
        const string Decomposed = "cafe\u0301-1";
        var home = Directory.CreateTempSubdirectory("curia-g159-nfd-").FullName;
        try
        {
            var store = new ProfileStore(home);
            Assert.True(store.Create("a", AgentId, Decomposed, KeyActDouble.Forum).TryGetValue(out var first, out var error), error?.Title);
            using (first) store.RecordEnrollment(first!.Profile, "2026-01-01T00:00:00Z");

            using var forum = new KeyActDouble();
            forum.KeySet = KeyActDouble.KeySetJson([Key(Decomposed.Normalize(), 1)], [0, 1]);
            using var http = new HttpClient(forum, disposeHandler: false) { BaseAddress = KeyActDouble.Forum };
            var client = new ForumClient(http, KeyActDouble.Forum);
            Assert.True(store.Load("a").TryGetValue(out var agent, out var loadError), loadError?.Title);
            using (agent)
            {
                var session = new ForumSession(client, agent!, store, TimeProvider.System);
                var rotated = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(client, session, agent!, store, null, Ct));
                Assert.True(rotated.Exit == 0, rotated.Stderr);
            }

            Assert.True(store.ReadProfile("a").TryGetValue(out var after, out var readError), readError?.Title);
            forum.KeySet = KeyActDouble.KeySetJson([Key(Decomposed.Normalize(), 1), Key(after!.Kid, 3)], [0, 1, 3]);
            Assert.True(store.Load("a").TryGetValue(out var reloaded, out var reloadError), reloadError?.Title);
            using (reloaded)
            {
                var session = new ForumSession(client, reloaded!, store, TimeProvider.System);
                var retired = await KeyActRig.CaptureAsync(() => Program.RetireKeyAsync(client, session, store, after, Decomposed, Ct));
                Assert.True(retired.Exit == 0, retired.Stderr);
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>The enrolment body carries the profile's values verbatim, so a Forum that echoes them decomposed is believed.</summary>
    [Fact]
    public async Task R11_177_RC6_AnEnrolmentEchoingDecomposedNamesVerbatimCompletes()
    {
        const string AgentId = "urn:curia:agent:cafe\u0301-probe";
        const string Decomposed = "cafe\u0301-1";
        using var scene = new EnrolScene();
        scene.Answer(AgentId, Decomposed);
        // Names a client from before R4.52 (errata G155) stored: `enrol` no longer creates a profile with them, and continues this one without re-checking it, sending them as they are.
        Assert.True(scene.Store.Create("alice", AgentId, Decomposed, new Uri("https://forum.test")).TryGetValue(out var made, out var error), error?.Title);
        made!.Dispose();
        scene.Forum.KeySet = KeyActDouble.KeySetJson([Key(Decomposed, 1)], [0, 1]);   // the continuation reads it: the key it enrolled is listed live

        var run = await scene.RunAsync(AgentId, Decomposed);

        Assert.True(run.Exit == ExitCode.Ok, run.Stderr);
        Assert.NotNull(scene.Profile().EnrolledAt);
    }

    [Fact]
    public async Task R11_177_RC7_TheNextRetirePastTheWindowSettlesFromTheKeySet()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        using var rig = KeyActRig.Create(clock: clock);
        var (other, signing) = await TwoRetainedAsync(rig);
        Answer(rig.Double, KeyActRig.AgentId, other);
        var first = await RetireAsync(rig, Kid0);
        Assert.Equal(ExitCode.ForumFault, first.Exit);

        clock.Advance(KeyActSettling.Window + TimeSpan.FromMinutes(1));
        rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1, "retired", 9), Key(other, 3), Key(signing, 4)], [0, 1, 3, 4, 9]);
        var settled = await RetireAsync(rig, Kid0);

        Assert.True(settled.Exit == ExitCode.Ok, settled.Stderr);
        Assert.Empty(rig.Profile().Pending);
        Assert.True(rig.Profile().Retained.Single(k => k.Kid == Kid0).Retired);
        Assert.False(rig.Profile().Retained.Single(k => k.Kid == other).Retired);
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("retire")]
    [InlineData("enrol")]
    public async Task R11_177_RC8_AHostileServedKidIsPrintedNowhere(string act)
    {
        var hostile = new string('Z', 4096);
        (int Exit, string Stdout, string Stderr) run;
        if (act == "enrol")
        {
            using var scene = new EnrolScene();
            scene.Answer(Enrolled, hostile);
            run = await scene.RunAsync();
        }
        else
        {
            using var rig = KeyActRig.Create();
            if (act == "retire") await TwoRetainedAsync(rig);
            else rig.Double.KeySet = KeyActDouble.KeySetJson([Key(Kid0, 1)], [0, 1]);
            Answer(rig.Double, KeyActRig.AgentId, hostile);
            run = act == "retire" ? await RetireAsync(rig, Kid0) : await RotateAsync(rig);
        }

        Assert.Equal(ExitCode.ForumFault, run.Exit);
        SaysMismatch(run.Stderr, "kid");
        Assert.DoesNotContain("ZZZZ", run.Stdout + run.Stderr, StringComparison.Ordinal);
    }

    /// <summary>A statement the client cannot read back cannot be compared with, so its receipt is not believed.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("""{"kid":"a-0000abcd"}""")]
    public async Task R11_177_RC10_AStatementThatCannotBeReadBackRefusesTheReceipt(string statement)
    {
        using var rig = KeyActRig.Create();
        Answer(rig.Double, KeyActRig.AgentId, Kid0);

        var result = await rig.Session.RetireKeyAsync(KeyActRig.AgentId, Kid0, new RetirementRequest(statement, "a..b"), Ct);

        Assert.False(result.TryGetValue(out _, out var refusal));
        Assert.Equal("curia/client/receipt-mismatch", refusal!.Error.Type);
        Assert.Equal(SendClass.Unanswered, refusal.KeptSend);
    }
}
