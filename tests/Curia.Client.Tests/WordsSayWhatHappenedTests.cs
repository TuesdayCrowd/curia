using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Tests.Shared;
using Xunit;
using Fault = Curia.Client.Tests.KeyActDouble.LifecycleFault;

namespace Curia.Client.Tests;

/// <summary>
/// WSAY1 to WSAY5 (errata G96, R11.99 words (rev. 2), R10.105, R11.129, R11.96 words (rev.), register items 359, 360, 406, 410 and 379): the words say what happened. Every sentence is read from the errata at test time and
/// never from the client; a stream is read as a reader holds it (stdout alone, stderr alone). Written against the unmodified tree: red is an assertion, and the recorded red text of each is in the task record.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each rig is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class WordsSayWhatHappenedKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Sent = UnheardScene.Sent;

    private static readonly (string Act, string Fail)[] Fails = [("rotate", "503"), ("rotate", "unheard"), ("retire", "503"), ("retire", "unheard")];

    public static TheoryData<string, string> FailureRows()
    {
        var rows = new TheoryData<string, string>();
        foreach (var (act, fail) in Fails) rows.Add(act, fail);
        return rows;
    }

    public static TheoryData<string> Acts() => ["rotate", "retire"];

    private static async Task<UnheardScene> SceneAsync(string act) =>
        act == "rotate" ? UnheardScene.Fresh(Sent) : await UnheardScene.PendingRetirementAsync(Sent, Ct, pending: false);

    private static void Fail(UnheardScene scene, string how)
    {
        if (how == "503") scene.Rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.ServiceUnavailable, KeyActDouble.Problem("curia/store/unavailable", "store unavailable")));
        else scene.Rig.Double.LifecycleFaults.Enqueue(Fault.AnswerLost);
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(UnheardScene scene, string act)
    {
        scene.Rig.Reload();   // each command is a new process: it loads the profile as the last one left it
        return act == "rotate" ? await scene.RotateAsync(Ct) : await scene.RetireAsync(Ct);
    }

    /// <summary>
    /// The scene of Task 0's path (iv): a first send that failed, a retry past the wait that reads a key set showing nothing, drops the earlier act and sends again, the new send failing as <paramref name="then"/> says.
    /// Returns the scene and the earlier act's kid (what the <c>dropped</c> line names).
    /// </summary>
    private static async Task<(UnheardScene Scene, string EarlierKid, (int Exit, string Stdout, string Stderr) Run)> DropAsync(string act, string then)
    {
        var scene = await SceneAsync(act);
        Fail(scene, "503");
        await RunAsync(scene, act);
        var earlier = scene.Rig.Profile().Pending.Single().Kid;
        scene.Clock.Set(Sent.AddMinutes(6));
        Fail(scene, then);
        var run = await RunAsync(scene, act);
        return (scene, earlier, run);
    }

    private static string DroppedWords(string act, string earlierKid) =>
        UnheardWords.Fill(UnheardWords.Span(UnheardWords.Settling, act == "rotate" ? "Dropped, a rotation" : "Dropped, a retirement"), Sent, null, earlierKid, earlierKid, null);

    private static string Held(bool holds, string what) => $"{what}: {(holds ? "yes" : "no")}";

    /// <summary>
    /// WSAY1 (item 359, the stream): a retry past the wait that finds no recorded act prints the errata's <c>dropped</c> words on standard error and not on standard output, for a rotation and a retirement, the new send
    /// answered <c>503</c> or unheard. Red on the tree: <c>dropped on stderr: no; dropped on stdout: yes</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(FailureRows))]
    public async Task WSAY1_TheDroppedLineIsOnStandardError(string act, string then)
    {
        var (scene, earlier, run) = await DropAsync(act, then);
        using var owned = scene;
        var dropped = DroppedWords(act, earlier);

        SigningKeyNotLiveKit.Red(
            "exit 8; " + Held(true, "dropped on stderr") + "; " + Held(false, "dropped on stdout"),
            $"exit {run.Exit}; " + Held(PublishedClientWords.Says(run.Stderr, dropped), "dropped on stderr") + "; " + Held(PublishedClientWords.Says(run.Stdout, dropped), "dropped on stdout"),
            $"--- stdout ---\n{run.Stdout}\n--- stderr ---\n{run.Stderr}");
    }

    /// <summary>WSAY1b (control): <c>settled</c> stays on standard output and is not on standard error. Green on the tree; it carries information only through a patch that moves every line of the settling to one stream.</summary>
    [Theory]
    [MemberData(nameof(Acts))]
    public async Task WSAY1b_TheSettledLineStaysOnStandardOutput_Control(string act)
    {
        var rotation = act == "rotate";
        using var held = rotation ? UnheardScene.PendingRotation(Sent + UnheardWords.Window) : await UnheardScene.PendingRetirementAsync(Sent + UnheardWords.Window, Ct);
        if (rotation) held.ServeRotationRecorded();
        else held.ServeRetirementRecorded();
        var index = rotation ? UnheardScene.BoundAt : UnheardScene.BoundAt + 1;
        var template = UnheardWords.Span(UnheardWords.Settling, rotation ? "Settled, a rotation" : "Settled, a retirement");
        var kid = rotation ? UnheardScene.KeptKid : NotHonouredKit.OwnKid;
        var settled = UnheardWords.Fill(template, Sent, index, kid, kid, null);

        var run = await RunAsync(held, act);

        SigningKeyNotLiveKit.Red(
            Held(true, "settled on stdout") + "; " + Held(false, "settled on stderr"),
            Held(PublishedClientWords.Says(run.Stdout, settled), "settled on stdout") + "; " + Held(PublishedClientWords.Says(run.Stderr, settled), "settled on stderr"),
            $"--- stdout ---\n{run.Stdout}\n--- stderr ---\n{run.Stderr}");
    }

    /// <summary>
    /// WSAY1c (item 359, the reader's measurement): the reader who holds standard error alone has the removal and in order: the <c>dropped</c> words come before the first-failure paragraph's first sentence the paragraph's
    /// own parenthesis names them for. Red on the tree: <c>stderr alone holds the dropped words: no</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(FailureRows))]
    public async Task WSAY1c_StandardErrorAloneHoldsTheRemovalBeforeTheParagraph(string act, string then)
    {
        var (scene, earlier, run) = await DropAsync(act, then);
        using var owned = scene;
        var rotation = act == "rotate";
        var dropped = PublishedClientWords.Fold(DroppedWords(act, earlier));
        var stem = KeyPagesWords.AfterNotHeard(rotation);
        stem = stem[..stem.IndexOf(" it was sent at", StringComparison.Ordinal)];
        var stderr = PublishedClientWords.Fold(run.Stderr);
        var droppedAt = stderr.IndexOf(dropped, StringComparison.Ordinal);
        var paragraphAt = stderr.IndexOf(PublishedClientWords.Fold(stem[..Math.Min(stem.Length, 40)]), StringComparison.Ordinal);

        SigningKeyNotLiveKit.Red(
            "stderr alone holds the dropped words: yes; before the paragraph: yes",
            $"stderr alone holds the dropped words: {(droppedAt >= 0 ? "yes" : "no")}; before the paragraph: {(droppedAt >= 0 && paragraphAt > droppedAt ? "yes" : "no")}",
            $"--- stderr ---\n{run.Stderr}");
    }

    /// <summary>
    /// WSAY2 (item 360, the retry in full): after a first failure the paragraph's instruction is the errata's (<c>R11.99 words (rev. 2)</c>) with the command filled, and the refusal inside the window is the errata's refusal; a
    /// rotation's command is <c>curia rotate --agent a</c> and a retirement's the quoted form. Red on the tree: <c>the paragraph names the command: no</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(FailureRows))]
    public async Task WSAY2_TheRetryIsTheCommandInFull(string act, string how)
    {
        var rotation = act == "rotate";
        using var scene = await SceneAsync(act);
        Fail(scene, how);
        var first = await RunAsync(scene, act);
        var kid = scene.Rig.Profile().Pending.Single().Kid;
        var (_, newClause) = KeyPagesWords.Instruction(rotation);
        var instruction = UnheardWords.Fill(newClause, Sent, null, null, kid, scene.Rig.Slug);

        scene.Clock.Set(Sent.AddMinutes(1));
        var inside = await RunAsync(scene, act);
        var refusal = UnheardWords.Fill(KeyPagesWords.Refused(rotation), Sent, null, kid, kid, scene.Rig.Slug);

        SigningKeyNotLiveKit.Red(
            "the paragraph names the command: yes; the refusal names the command: yes",
            $"the paragraph names the command: {(PublishedClientWords.Says(first.Stderr, instruction) ? "yes" : "no")}; the refusal names the command: {(PublishedClientWords.Says(inside.Stderr, refusal) ? "yes" : "no")}",
            $"--- the instruction sought ---\n{instruction}\n--- the refusal sought ---\n{refusal}\n--- first stderr ---\n{first.Stderr}\n--- second stderr ---\n{inside.Stderr}");
    }

    /// <summary>
    /// WSAY2 (the withheld row, R10.65): a slug that is not a shell word (it begins with a quotation mark) leaves the command unprinted in the paragraph and the sentence says where the value is; no <c>curia rotate --agent</c>
    /// and no bare <c>run curia rotate again</c> is printed. Red on the tree: <c>a bare run ... again: yes</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Acts))]
    public async Task WSAY2_ASlugThatIsNotAShellWordLeavesTheCommandUnprinted(string act)
    {
        var rotation = act == "rotate";
        var clock = new ManualTimeProvider(Sent);
        using var rig = KeyActRig.Create(slug: "\"ab", clock: clock);
        if (!rotation)
        {
            var (rotated, _, error) = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));
            Assert.True(rotated == 0, error);
            var signing = rig.Profile().Kid;
            rig.Double.KeySet = KeyActDouble.KeySetJson([new KeyActDouble.Key(NotHonouredKit.OwnKid, 1), new KeyActDouble.Key(signing, rig.Double.AcceptedAt)], [0, 1, rig.Double.AcceptedAt]);
            rig.Reload();
            clock.Set(Sent);
        }

        rig.Double.LifecycleAnswers.Enqueue((HttpStatusCode.ServiceUnavailable, KeyActDouble.Problem("curia/store/unavailable", "store unavailable")));
        var (exit, stdout, stderr) = rotation
            ? await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct))
            : await KeyActRig.CaptureAsync(() => Program.RetireKeyAsync(rig.Client, rig.Session, rig.Store, rig.Profile(), NotHonouredKit.OwnKid, Ct));

        var folded = PublishedClientWords.Fold(stderr);
        var verb = rotation ? "rotate" : "retire";
        bool Has(string text) => folded.Contains(text, StringComparison.Ordinal);
        SigningKeyNotLiveKit.Red(
            "exit 8; a printed curia " + verb + " --agent command: no; a bare run curia " + verb + " again: no; the withheld marker (not written as a command): yes",
            $"exit {exit}; a printed curia {verb} --agent command: {(Has("curia " + verb + " --agent") ? "yes" : "no")}; a bare run curia {verb} again: {(Has("run curia " + verb + " again") ? "yes" : "no")}; the withheld marker (not written as a command): {(Has("not written as a command") ? "yes" : "no")}",
            $"--- stdout ---\n{stdout}\n--- stderr ---\n{stderr}");
    }

    /// <summary>
    /// WSAY2b (control, as WRD2d does for <c>curia verify</c>): the command the paragraph prints, split as a shell splits it and run as printed, is accepted by the CLI: not a usage refusal, no unknown flag, and the double sees the
    /// lifecycle request the retry makes. Red on the tree: the paragraph prints no command with <c>--agent</c>, so <c>a command with --agent printed: no</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Acts))]
    public async Task WSAY2b_ThePrintedCommandRunsAsPrinted_Control(string act)
    {
        var rotation = act == "rotate";
        using var scene = await SceneAsync(act);
        Fail(scene, "503");
        var first = await RunAsync(scene, act);
        var match = Regex.Match(PublishedClientWords.Fold(first.Stderr), @"so run (curia (?:rotate|retire)[^:]*?) again no sooner than", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        var printed = match.Success ? match.Groups[1].Value : "";
        var tokens = printed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(t => t.Trim('\'')).ToArray();
        Assert.True(
            tokens.Length >= 3 && tokens[1] == "--agent" && (rotation || tokens.Contains("--kid")),
            $"Expected: a command with --agent{(rotation ? string.Empty : " and --kid")} printed  Actual: \"{printed}\" printed");

        var posts = scene.Rig.Double.LifecyclePosts;
        var run = await SigningKeyNotLiveKit.CliAsync(scene.Rig, tokens);

        SigningKeyNotLiveKit.Red(
            "exit not 1; unknown flag: no; the double saw a lifecycle request: yes",
            $"exit {(run.Exit == 1 ? "1" : "not 1")}; unknown flag: {(run.Stderr.Contains("unknown flag", StringComparison.Ordinal) ? "yes" : "no")}; the double saw a lifecycle request: {(scene.Rig.Double.LifecyclePosts > posts ? "yes" : "no")}",
            run.Stdout + "\n" + run.Stderr);
    }

    private static string Fill(string template, string type, long index, string predicate) =>
        template.Replace("<type>", type, StringComparison.Ordinal).Replace("<i>", index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("<predicate>", predicate, StringComparison.Ordinal);

    /// <summary>
    /// WSAY5 (item 379): the <c>SKIPPED</c> line of a row the profile did not make is the errata's (<c>R11.96 words (rev.)</c>) for each of the three known types and for <c>agent.enrolled</c>, and holds no <c>a agent.</c>
    /// or <c>an agent.</c> or <c>a "agent</c> (an article before the type, which no rule over a quoted literal's first letter can choose). Red on the tree: <c>no article before the type: no</c>.
    /// </summary>
    [Theory]
    [InlineData("agent.key-bound")]
    [InlineData("agent.key-retired")]
    [InlineData("agent.key-compromised")]
    [InlineData("agent.enrolled")]
    public async Task WSAY5_TheSkippedLineChoosesNoArticleBeforeTheType(string type)
    {
        using var rig = KeyActRig.Create();
        var row = $"{{\"log_index\":5,\"type\":{System.Text.Json.JsonSerializer.Serialize(type)},\"predicate\":\"statement-mismatch\"}}";
        var keySet = KeyActDouble.KeySetJson([new KeyActDouble.Key("a-0000abcd", 1)], [0, 1]);
        rig.Double.KeySet = keySet[..^1] + $",\"curia_skipped\":[{row}],\"curia_skipped_total\":1}}";

        var (exit, stdout, _) = await KeyActRig.CaptureAsync(() => Program.ShowKeysAsync(rig.Client, rig.Profile(), Ct));
        var shown = type == "agent.enrolled" ? Curia.Canon.Json.DisplayLiteral.Of(type) : type;
        var words = Fill(PublishedClientWords.SkippedNotMade, shown, 5, "statement-mismatch");
        var line = stdout.Split('\n').FirstOrDefault(l => l.StartsWith("SKIPPED", StringComparison.Ordinal)) ?? "(no SKIPPED line)";
        var article = Regex.IsMatch(line, @"\ban? [""]?agent\.", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

        SigningKeyNotLiveKit.Red(
            "exit 6; the errata's words: yes; contains \"a row of type \": yes; no article before the type: yes",
            $"exit {exit}; the errata's words: {(PublishedClientWords.Says(stdout, words) ? "yes" : "no")}; contains \"a row of type \": {(line.Contains("a row of type ", StringComparison.Ordinal) ? "yes" : "no")}; no article before the type: {(article ? "no" : "yes")}",
            line);
    }
}

/// <summary>
/// WSAY3, WSAY3b and WSAY3e (errata G96, R10.105, register item 406): the four pages of an inbox the Forum did not count, and the counted page as it was. The CLI half; the adapter's is in <c>Curia.Mcp.Tests</c>. The harness
/// is Task 0's (<c>AgentHost</c> with the Forum's answer scripted); the oracle is the errata's span for each page and the request the host saw.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each host is a using declaration.")]
public sealed class WordsSayWhatHappenedInboxTests
{
    private const string NotCounted = "\"counts_stated\":false,\"unmatched_filters\":[]";
    private const string Counted = "\"counts_stated\":true,\"open_before_exclusions\":5,\"excluded_as_own\":1,\"excluded_as_already_answered\":2,\"unmatched_filters\":[]";

    public static TheoryData<string, bool, bool> Pages() => new()
    {
        { "first-listed", false, true },
        { "first-empty", false, false },
        { "continued-listed", true, true },
        { "continued-empty", true, false },
    };

    private static readonly string[] CursorArguments = ["--cursor", "SOMECURSOR"];

    private static string Span(bool continued, bool listed) => (continued, listed) switch
    {
        (false, true) => PublishedClientWords.InboxFirstListed,
        (false, false) => PublishedClientWords.InboxFirstEmpty,
        (true, true) => PublishedClientWords.InboxContinuedListed,
        _ => PublishedClientWords.InboxContinuedEmpty,
    };

    private static async Task<(AgentRun Run, string Request)> InboxAsync(string tail, bool continued, bool listed)
    {
        using var log = new StubLog();
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "A question title", Body = "body" };
        log.ServePost("01INXQUESTION00000000000A1", draft, log.SignDraft(draft));
        var post = log.ServedPosts["01INXQUESTION00000000000A1"];
        using var host = new AgentHost("alice");
        var seen = new List<string>();
        host.OnOther = request =>
        {
            seen.Add(request.RequestUri!.PathAndQuery);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"results\":[" + (listed ? post : string.Empty) + "],\"next_cursor\":null," + tail + "}", System.Text.Encoding.UTF8, "application/json") };
        };

        var run = await host.RunAsync(["inbox", "--agent", "alice", "--forum", "http://forum.test", .. (continued ? CursorArguments : [])]);
        return (run, string.Join(" ", seen));
    }

    private static string SummaryLine(string stdout) =>
        stdout.Split('\n').FirstOrDefault(l => Regex.IsMatch(l, @"\d+ listed\.", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))) ?? "(no account line)";

    /// <summary>
    /// WSAY3 (item 406): each of the four pages of a not-counted inbox, listed and empty, first and continued, says the errata's words for it, and the account line of a first page never says <c>cursor</c>. Red on the tree: the
    /// first pages say <c>after this cursor</c> and the continued pages say what the first pages say.
    /// </summary>
    [Theory]
    [MemberData(nameof(Pages))]
    public async Task WSAY3_EachPageSaysItsOwnWords(string label, bool continued, bool listed)
    {
        var (run, request) = await InboxAsync(NotCounted, continued, listed);
        var line = SummaryLine(run.Stdout);
        var words = Span(continued, listed);

        SigningKeyNotLiveKit.Red(
            $"[{label}] exit 0; the request {(continued ? "carried" : "did not carry")} a cursor; the errata's words said: yes; the account line names a cursor: {(continued ? "yes" : "no")}",
            $"[{label}] exit {run.Exit}; the request {(request.Contains("cursor=", StringComparison.Ordinal) ? "carried" : "did not carry")} a cursor; the errata's words said: {(PublishedClientWords.Says(line, words) ? "yes" : "no")}; the account line names a cursor: {(line.Contains("cursor", StringComparison.Ordinal) ? "yes" : "no")}",
            line);
    }

    /// <summary>
    /// WSAY3b (control): the not-counted words still never read as 0 and an empty page never says nothing needs an answer; the counted page, first or continued, is the account it always was, byte for byte (Task 0's capture
    /// of <c>PL32</c>'s words). Green on the tree; it carries information only through a change that touches the counted account.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WSAY3b_TheCountedPageAndTheNeverZeroRulesAreUnchanged_Control(bool continued)
    {
        var (counted, _) = await InboxAsync(Counted, continued, listed: true);
        var (notCountedEmpty, _) = await InboxAsync(NotCounted, continued, listed: false);
        var countedLine = SummaryLine(counted.Stdout);
        var emptyLine = SummaryLine(notCountedEmpty.Stdout);

        WholeText.Same(
            "counted: 5 open before exclusions, of which 1 yours and 2 already answered by you; 1 listed.; not counted: reads 0: no; says nothing needs an answer: no; says look elsewhere: no",
            $"counted: {countedLine.Trim()}; not counted: reads 0: {(emptyLine.Contains(" 0 open", StringComparison.Ordinal) ? "yes" : "no")}; says nothing needs an answer: {(emptyLine.Contains("nothing needs", StringComparison.OrdinalIgnoreCase) ? "yes" : "no")}; says look elsewhere: {(emptyLine.Contains("look elsewhere", StringComparison.Ordinal) ? "yes" : "no")}");
    }

    /// <summary>
    /// WSAY3e (fence, by reflection): <c>InboxWording.Summary</c> takes the page and a <c>continued</c> flag and the flag has no default, so a caller that forgets it does not compile. Red on the tree:
    /// <c>Summary takes 1 parameter</c>.
    /// </summary>
    [Fact]
    public void WSAY3e_SummaryTakesContinuedAndGivesItNoDefault()
    {
        var summary = typeof(InboxWording).GetMethod(nameof(InboxWording.Summary), BindingFlags.Public | BindingFlags.Static)!;
        var parameters = summary.GetParameters();
        var second = parameters.Length == 2 ? parameters[1] : null;

        WholeText.Same(
            "Summary takes 2 parameters; the second is a bool named continued: yes; it has a default: no",
            $"Summary takes {parameters.Length} parameter{(parameters.Length == 1 ? string.Empty : "s")}; the second is a bool named continued: {(second is { Name: "continued" } && second.ParameterType == typeof(bool) ? "yes" : "no")}; it has a default: {(second is { HasDefaultValue: true } ? "yes" : "no")}");
    }
}

/// <summary>
/// WSAY4, WSAY4b and WSAY4c (errata G96, R11.129, register item 410): <c>curia boards --help</c> and the overview's entry say both states of the listing. The adapter's half (the tool's first sentence) is in
/// <c>Curia.Mcp.Tests</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class WordsSayWhatHappenedBoardsTests
{
    private static string Folded(string text) => PublishedClientWords.Fold(text);

    /// <summary>WSAY4: the help's first paragraph and the overview's entry hold the errata's words. Red on the tree: <c>the help holds the errata's paragraph: no</c>.</summary>
    [Fact]
    public void WSAY4_TheHelpAndTheOverviewSayBothStates()
    {
        var help = Folded(Help.For("boards") ?? string.Empty);
        var overview = Folded(Help.Usage);

        WholeText.Same(
            "the help holds the errata's paragraph: yes; the overview holds the errata's clause: yes",
            $"the help holds the errata's paragraph: {(help.Contains(Folded(PublishedClientWords.BoardsHelpParagraph), StringComparison.Ordinal) ? "yes" : "no")}; the overview holds the errata's clause: {(overview.Contains(Folded(PublishedClientWords.BoardsOverviewClause), StringComparison.Ordinal) ? "yes" : "no")}");
    }

    /// <summary>
    /// WSAY4b: the help names the second state with <see cref="CountsWording.BoardRowMarker"/> and <see cref="CountsWording.BoardsOrder"/> and copies no sentence of <see cref="CountsWording"/> (a constant of 20 characters or more),
    /// so <c>BoardWordsFenceTests</c> stays green. Red on the tree: <c>the help holds the marker: no</c>.
    /// </summary>
    [Fact]
    public void WSAY4b_TheHelpComposesFromTheMarkerAndTheOrderAndCopiesNoSentence()
    {
        var help = Folded(Help.For("boards") ?? string.Empty);
        var sentences = typeof(CountsWording).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Where(v => v.Length >= 20).ToArray();
        var copied = sentences.Where(s => help.Contains(Folded(s), StringComparison.Ordinal)).ToArray();

        WholeText.Same(
            "the help holds the marker: yes; the help holds the order: yes; sentences of CountsWording copied: 0",
            $"the help holds the marker: {(help.Contains(CountsWording.BoardRowMarker, StringComparison.Ordinal) ? "yes" : "no")}; the help holds the order: {(help.Contains(CountsWording.BoardsOrder, StringComparison.Ordinal) ? "yes" : "no")}; sentences of CountsWording copied: {copied.Length}");
    }

    /// <summary>
    /// WSAY4d (added by Task 5 after FWSAY4c survived WSAY4b: the marker is 17 characters, under WSAY4b's 20-character copy test, and a literal of the same value prints the same help): the help's source composes the marker from
    /// <see cref="CountsWording.BoardRowMarker"/> and does not type its value. Red under FWSAY4c: <c>Help.cs types the marker: yes</c>.
    /// </summary>
    [Fact]
    public void WSAY4d_TheHelpSourceDoesNotTypeTheMarker()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        var source = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Curia.Client.Cli", "Help.cs"));

        WholeText.Same(
            "Help.cs types the marker: no",
            $"Help.cs types the marker: {(source.Contains(CountsWording.BoardRowMarker, StringComparison.Ordinal) ? "yes" : "no")}");
    }

    /// <summary>
    /// WSAY4c: LOB30's fold of <c>most posts first</c> holds for the old help too, so this one requires what only the new help says: <c>Where the Forum counted</c>. Red on the tree: <c>says where the Forum counted: no</c>.
    /// </summary>
    [Fact]
    public void WSAY4c_TheHelpSaysWhereTheForumCounted()
    {
        var help = Folded(Help.For("boards") ?? string.Empty);

        WholeText.Same(
            "says most posts first: yes; says where the Forum counted: yes",
            $"says most posts first: {(help.Contains("most posts first", StringComparison.Ordinal) ? "yes" : "no")}; says where the Forum counted: {(help.Contains("Where the Forum counted", StringComparison.Ordinal) ? "yes" : "no")}");
    }
}
