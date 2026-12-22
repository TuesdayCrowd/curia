using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// RS2 and RS3 (errata G152; defect D156, its third and fourth sites): a value the Forum served is written into a command only where it is a post id of the store's form that a shell reads back as itself.
/// RS2: <c>curia resend</c> answered <c>409 already-recorded</c> (<see cref="ResendWording.AlreadyRecorded"/>, the Forum's detail). RS3: the thread pointer of an answer's row on <c>curia mine</c>
/// (<see cref="MineWording.StandingLine"/>, the served <c>parent</c>). The words are read from the errata (<see cref="PublishedRecheckFormWords"/>); an honest Forum serves store ids, so every probe serves the hostile value
/// through a stub.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each kit is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class CommandValueHostileSitesTests
{
    private static string Fold(string text) => CliRun.Fold(text);

    private static string Shorten(string text) => text.Length <= 240 ? text : text[..240] + "...";

    private static List<(string Name, string Value)> Values()
    {
        var all = HostileDigestValues.HostilePostIds();
        all.Add(("1 MiB", new string('a', 1_048_000)));
        return all;
    }

    /// <summary>
    /// RS2. A resend answered <c>409 already-recorded</c> whose detail is <c>post=&lt;value&gt;</c>: for a value that is not a store id the printed first line and sentence are the published ones with the capped literal, and no
    /// command and no code span is written outside the literal; for a store id they are the published honest ones, <c>curia read '&lt;id&gt;'</c>. Exit 0 either way (the answer a resend wants).
    /// </summary>
    [Fact]
    public async Task R11_81_RS2_AResendTheForumAnswersAlreadyRecordedNamesNoCommandForAValueThatIsNotAnId()
    {
        var problems = new List<string>();
        var ran = 0;
        var skipped = new List<string>();
        var values = Values().Append(("control", HostileDigestValues.StoreId)).ToList();
        foreach (var (name, value) in values)
        {
            if (HostileDigestValues.Sendable(value) is not { } sendable || sendable != value)
            {
                skipped.Add(name);
                continue;
            }

            ran++;
            using var kit = new SessionKit();
            var act = kit.Build();
            kit.Plant(act, attempts: 1, lastAnswer: "503");
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(409, "curia/ingest/already-recorded", "The Forum already holds this act", "post=" + value));

            var run = await CliKit.RunAsync(kit, "resend", act.PrefixedDigest);
            var shown = PublishedRecheckFormWords.Shown(value);
            var first = PublishedRecheckFormWords.ResendFirstLine.Replace("<value>", shown, StringComparison.Ordinal);
            var isId = string.Equals(name, "control", StringComparison.Ordinal);
            var sentence = isId
                ? PublishedRecheckFormWords.ResendSentenceForAnId.Replace("<id>", value, StringComparison.Ordinal)
                : PublishedRecheckFormWords.ResendSentenceNotAnId.Replace("<value>", shown, StringComparison.Ordinal);
            var text = run.Text;
            if (run.Exit != 0) problems.Add($"{name}: exit {run.Exit}");
            if (!text.Contains(Fold(first), StringComparison.Ordinal)) problems.Add($"{name}: the first line is not the published one");
            if (!text.Contains(Fold(sentence), StringComparison.Ordinal)) problems.Add($"{name}: the sentence is not the published one");
            if (!isId)
            {
                var rest = text.Replace(Fold(shown), string.Empty, StringComparison.Ordinal).Replace("`curia recheck <digest>`", string.Empty, StringComparison.Ordinal).Replace("`curia_recheck`", string.Empty, StringComparison.Ordinal).Replace("`curia-mcp`", string.Empty, StringComparison.Ordinal);   // the three constant spans of the published not-an-id sentence
                if (rest.Contains("curia read", StringComparison.Ordinal) || rest.Contains('`', StringComparison.Ordinal)) problems.Add($"{name}: a command or a code span is written outside the literal");
                if (text.Length > 3000) problems.Add($"{name}: {text.Length} characters, not bounded");
            }
        }

        HostileDigestValues.AssertRanAgainstTheList("RS2 (curia resend)", values.Count, ran, skipped, "empty", "unpaired surrogate");
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    private static ProvenancePost Served(string parent) =>
        SpanCheckTests.Post("{}", "{}", MarkingMode.None) with { Kind = "answer", Parent = parent };

    /// <summary>
    /// RS3 (unit). The standing line of an answer's row with the command-line head <c>curia thread</c>: a parent that is a store id prints the published pointer with <c>curia thread '&lt;id&gt;'</c>, any other value the
    /// published not-an-id pointer with the capped literal and no command; with the tool head <c>curia_read</c> (a tool call, not a shell) the pointer is the template with the display literal, unchanged.
    /// </summary>
    [Fact]
    public void R10_125_RS3_TheThreadPointerNamesACommandOnlyForAStoreId()
    {
        var problems = new List<string>();
        foreach (var (name, value) in Values())
        {
            // An empty parent prints no pointer at all (as before: a pointer is for a parent the Forum served).
            if (value.Length == 0) continue;
            var line = MineWording.StandingLine(new MineStanding(2, null, 3), Served(value), "curia thread").Text;
            var shown = PublishedRecheckFormWords.Shown(value);
            var expected = PublishedRecheckFormWords.PointerNotAnId.Replace("<value>", shown, StringComparison.Ordinal);
            if (!line.EndsWith(expected, StringComparison.Ordinal)) problems.Add($"{name}: the pointer is not the published not-an-id one");
            var rest = line.Replace(shown, string.Empty, StringComparison.Ordinal);
            if (rest.Contains("curia thread", StringComparison.Ordinal) || rest.Contains('`', StringComparison.Ordinal)) problems.Add($"{name}: a command is written outside the literal");
            if (line.Length > 2000) problems.Add($"{name}: {line.Length} characters, not bounded");
        }

        var honest = MineWording.StandingLine(new MineStanding(2, null, 3), Served(HostileDigestValues.StoreId), "curia thread").Text;
        if (!honest.EndsWith(PublishedRecheckFormWords.PointerForAnId.Replace("<id>", HostileDigestValues.StoreId, StringComparison.Ordinal), StringComparison.Ordinal)) problems.Add($"control: {Shorten(honest)}");

        // The tool head (a tool call, not a shell command) names the parent only for a post id of the form, and otherwise prints the same sentence as the command line.
        foreach (var (name, value) in Values())
        {
            if (value.Length == 0) continue;
            var tool = MineWording.StandingLine(new MineStanding(2, null, 3), Served(value), "curia_read").Text;
            var shown = PublishedRecheckFormWords.Shown(value);
            if (!tool.EndsWith(PublishedRecheckFormWords.PointerNotAnId.Replace("<value>", shown, StringComparison.Ordinal), StringComparison.Ordinal)) problems.Add($"tool {name}: not the published not-a-form pointer");
            if (tool.Replace(shown, string.Empty, StringComparison.Ordinal).Contains("curia_read", StringComparison.Ordinal)) problems.Add($"tool {name}: a tool call is named outside the literal");
        }

        var toolHonest = MineWording.StandingLine(new MineStanding(2, null, 3), Served(HostileDigestValues.StoreId), "curia_read").Text;
        if (!toolHonest.EndsWith(PublishedRecheckFormWords.ToolPointerForAnId.Replace("<id>", HostileDigestValues.StoreId, StringComparison.Ordinal), StringComparison.Ordinal)) problems.Add($"tool control: {Shorten(toolHonest)}");

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    private static async Task<(int Exit, string Stdout)> MineAsync(string parent)
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var node = JsonNode.Parse(log.PostJson())!.AsObject();
        node["kind"] = "answer";
        node["parent"] = parent;
        var signed = log.SignedAs("answer", parent);
        node["canonical"] = Encoding.UTF8.GetString(signed.Canonical.Span);
        node["rendered"] = Datamarking.Render((string)node["canonical"]!, MarkingMode.None);
        node["signature"] = signed.Signature;
        node["digest"] = signed.PrefixedDigest;
        log.MineJson = "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"standing\":{\"" + StubLog.PostId + "\":{\"replies\":2,\"answers_on_question\":3}}}";
        using var listener = new StubLogListener(log);
        var run = await CliHome.RunInAsync(log.Store.Root, ["mine", "--agent", "alice", "--forum", listener.Address.ToString()]);
        return (run.Exit, run.Stdout);
    }

    /// <summary>RS3 (CLI). <c>curia mine</c> over a stub that serves an answer whose signed parent is the value: the pointer on the printed row is RS3's, for one value of each class and the store id.</summary>
    [Fact]
    public async Task R10_125_RS3_CuriaMineWritesTheSamePointer()
    {
        var problems = new List<string>();
        foreach (var value in new[] { "$(touch pwned)", "a`id`b", HostileDigestValues.StoreId + ";", HostileDigestValues.StoreId })
        {
            var (exit, stdout) = await MineAsync(value);
            var shown = PublishedRecheckFormWords.Shown(value);
            var expected = value == HostileDigestValues.StoreId
                ? PublishedRecheckFormWords.PointerForAnId.Replace("<id>", value, StringComparison.Ordinal)
                : PublishedRecheckFormWords.PointerNotAnId.Replace("<value>", shown, StringComparison.Ordinal);
            if (exit != 0) problems.Add($"{value}: exit {exit}");
            if (!Fold(stdout).Contains(Fold(expected), StringComparison.Ordinal)) problems.Add($"{value}: the printed row lacks the published pointer: {Shorten(Fold(stdout))}");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(4)))}");
    }
}
