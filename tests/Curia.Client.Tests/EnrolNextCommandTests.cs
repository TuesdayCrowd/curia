#pragma warning disable CA1416 // the signer stand-ins are POSIX: the probes set Unix modes, as AgentHost does

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146 (R10.139): every refusal of <c>curia enrol</c> that tells its reader to run it again, <c>Forum differs</c>, <c>Different identifier</c>, <c>Not continuable</c> and the footnote print the command complete, written once, and a
/// probe <b>runs the command the page prints</b> (the stage's stop rule 7: a command printed and not run is a restatement). Every sentence is read from the errata; the one value that is not fixed, the eight hexadecimal
/// digits of a new name, is matched by its pattern and then used.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolNextCommandTests
{
    private const string A = "https://forum-a.test";
    private const string B = "https://forum-b.test";
    private const string Id = "urn:curia:agent:s";

    private static string Recorded(string slug, string id, string origin, bool signer = false) =>
        $"curia enrol --agent '{slug}' --agent-id '{id}' --forum '{origin}'" + (signer ? " --signer '<the command you gave>'" : string.Empty);

    private static string Hex(string page)
    {
        var match = Regex.Match(page, "--agent '[0-9A-Za-z._-]*-([0-9a-f]{8})'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.True(match.Success, "no new-name command with eight hexadecimal digits in: " + page);
        return match.Groups[1].Value;
    }

    /// <summary>The command a sentence prints after <paramref name="marker"/>: up to the closing quote of its last word, which a sentence ends on (<c>.</c>, <c>;</c> or <c>,</c>).</summary>
    private static string Printed(string page, string marker)
    {
        var start = page.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{marker}' is not in: {page}");
        start += marker.Length;
        for (var i = start; i < page.Length; i++)
            if (page[i] == '\'' && (i + 1 == page.Length || page[i + 1] is '.' or ';' or ','))
                return page[start..(i + 1)];

        throw new InvalidOperationException("no command ends the sentence: " + page);
    }

    private static List<string> Words(string command) =>
        [.. Regex.Matches(command, "'([^']*)'|(\\S+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)];

    private static async Task<(int Exit, string Stdout, string Stderr)> RunPrintedAsync(EnrolWorld world, string command, string? ambient)
    {
        var words = Words(command);
        Assert.Equal("curia", words[0]);
        return await world.RunAsync(ambient, [.. words.Skip(1)]);
    }

    private static string NextCommand(string command) => Fill(PublishedEnrolmentWords.NextCommand, ("command", command));

    // ---- NC1: a refusal that says "run it again" prints a command that runs --------------------------------------------------------------------------

    public static TheoryData<string> Reruns() => ["window", "nonce-stale", "edge", "closed", "unreached", "fault"];

    [Theory]
    [MemberData(nameof(Reruns))]
    public async Task NC1_EveryEnrolRefusalThatSaysRunItAgainPrintsACommandThatRuns(string scenario)
    {
        using var world = new EnrolWorld();
        var forum = world.Forum(A);
        switch (scenario)
        {
            case "window": forum.Refuse(400, "curia/enroll/proof-window"); break;
            case "nonce-stale": forum.Refuse(400, "curia/enroll/proof-nonce-stale"); forum.Refuse(400, "curia/enroll/proof-nonce-stale"); break;
            case "edge": forum.Refuse(403, "curia/edge/enrolment-closed"); break;
            case "closed": forum.Closed = true; break;
            case "unreached": forum.Unreachable = true; break;
            default: forum.Refuse(503, "curia/store/unavailable"); break;
        }

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        Assert.NotEqual(0, exit);
        Assert.True(ProfileEnrolment.NeverCompleted(world.Profile("s")));
        var expected = NextCommand(Recorded("s", Id, A));
        Assert.Contains(expected, stderr, StringComparison.Ordinal);
        if (scenario == "unreached") Assert.Contains(Fill(PublishedEnrolmentWords.Unreached, ("next command", expected)), stderr, StringComparison.Ordinal);

        // Run what the page prints, with the variable naming a Forum that is neither: it enrols at the profile's Forum.
        forum.Closed = false;
        forum.Unreachable = false;
        world.Seen.Clear();
        var (ran, stdout, ranError) = await RunPrintedAsync(world, Printed(stderr, "To run it again: "), B);

        Assert.True(ran == 0, $"{scenario}: exit {ran}: {ranError}");
        Assert.Equal(0, world.RequestsAt(B));
        Assert.False(ProfileEnrolment.NeverCompleted(world.Profile("s")));
        Assert.Contains(PublishedEnrolWords.Continuing, stdout, StringComparison.Ordinal);
    }

    // ---- NC2: a names refusal prints a first enrolment under another name and touches nothing -------------------------------------------------------

    public static TheoryData<int, string> Names() => new()
    {
        { 409, "curia/enroll/already-enrolled" },
        { 409, "curia/enroll/identifier-reserved" },
        { 400, "curia/enroll/invalid" },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public async Task NC2_ANamesRefusalPrintsAFirstEnrolmentUnderAnotherNameAndTouchesNothing(int status, string type)
    {
        using var world = new EnrolWorld();
        world.Forum(A).Refuse(status, type);
        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);
        Assert.Equal(3, exit);
        var before = EnrolWorld.Hash(world.Store.DirectoryFor("s"));

        // The rulings on the live re-run: only a type a new identifier answers prints a command; a refused identifier prints the template, and any other type says there is none (ENP1 holds the loops).
        if (type != "curia/enroll/already-enrolled")
        {
            Assert.Contains(type == "curia/enroll/identifier-reserved" ? Fill(PublishedEnrolmentWords.NextCommandIdentifierRefused, ("origin", "'" + A + "'"), ("refused start", Lit("urn:"))) : PublishedEnrolmentWords.NextCommandNone, stderr, StringComparison.Ordinal);
            Assert.Equal(before, EnrolWorld.Hash(world.Store.DirectoryFor("s")));
            return;
        }

        var hex = Hex(stderr);
        var expected = Fill(PublishedEnrolmentWords.NextCommandNewIdentity, ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}-{hex}' --forum '{A}'"));
        Assert.Contains(expected, stderr, StringComparison.Ordinal);
        Assert.Contains(" Otherwise remove ", stderr, StringComparison.Ordinal);

        world.Seen.Clear();
        var (ran, _, ranError) = await RunPrintedAsync(world, Printed(stderr, "without removing anything, run "), null);

        Assert.True(ran == 0, ranError);
        Assert.Equal(before, EnrolWorld.Hash(world.Store.DirectoryFor("s")));
        var created = world.Profile("s-" + hex);
        Assert.Equal(A + "/", created.Forum.ToString());
        Assert.EndsWith("-" + hex, created.AgentId, StringComparison.Ordinal);
    }

    // ---- NC3: a value that is not a shell word leaves the command unprinted -------------------------------------------------------------------------

    [Theory]
    [InlineData("urn:curia:agent:b!k")]
    [InlineData("\"quoted")]
    public async Task NC3_AValueThatIsNotAShellWordLeavesTheCommandUnprintedAndPrintsNoCommand(string identifier)
    {
        using var world = new EnrolWorld();
        world.Forum(A).Closed = true;
        world.SeedProfile("s", identifier, A);   // stored before R4.52 (errata G155): `enrol` creates none with such an identifier, and continues this one

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", identifier, "--forum", A);

        Assert.Equal(4, exit);
        Assert.Contains(NextCommand(PublishedEnrolmentWords.CommandUnprinted), stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("curia enrol --agent", stderr, StringComparison.Ordinal);
    }

    // ---- NC4 and EF4/EF9: Forum differs and Different identifier are the errata's spans, and their commands run ---------------------------------------

    [Fact]
    public async Task NC4_AForumThatDiffersIsRefusedWithTheErratasSpanAndBothCommandsRun()
    {
        using var world = new EnrolWorld();
        world.Forum(A).Closed = true;
        Assert.Equal(4, (await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A)).Exit);
        world.Forum(A).Closed = false;
        world.Seen.Clear();
        var before = EnrolWorld.Hash(world.Store.DirectoryFor("s"));

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", B);

        Assert.Equal(2, exit);
        Assert.Empty(world.Seen);
        Assert.Equal(before, EnrolWorld.Hash(world.Store.DirectoryFor("s")));
        var hex = Hex(stderr);
        var continueCommand = Recorded("s", Id, A);
        var newName = Fill(PublishedEnrolmentWords.ForumDiffersNewName, ("typed origin", Lit(B)), ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}' --forum '{B}'"));
        var expected = "error: " + Fill(PublishedEnrolmentWords.ForumDiffers, ("recorded origin", Lit(A)), ("typed origin", Lit(B)), ("command", continueCommand), ("new name sentence", newName));
        Assert.Equal(expected, stderr.TrimEnd('\n'));
        Assert.DoesNotContain("including one taken from CURIA_FORUM", stderr, StringComparison.Ordinal);

        // EF9: both printed commands are run, with CURIA_FORUM naming a Forum that is neither; each enrols where the command says.
        var (continued, _, continueError) = await RunPrintedAsync(world, continueCommand, "https://forum-c.test");
        Assert.True(continued == 0, continueError);
        Assert.Equal(0, world.RequestsAt("https://forum-c.test"));
        Assert.False(ProfileEnrolment.NeverCompleted(world.Profile("s")));

        var (named, _, nameError) = await RunPrintedAsync(world, Printed(stderr, "run "[..0] + "as a new profile, run "), "https://forum-c.test");
        Assert.True(named == 0, nameError);
        Assert.Equal(B + "/", world.Profile("s-" + hex).Forum.ToString());
        Assert.Equal(Id, world.Profile("s-" + hex).AgentId);
    }

    [Fact]
    public async Task NC4b_ADifferentIdentifierIsRefusedWithTheErratasSpanWithoutTheVariableClauseAndPrintsTheNewNameCommand()
    {
        using var world = new EnrolWorld();
        world.Forum(A).Closed = true;
        Assert.Equal(4, (await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A)).Exit);
        world.Forum(A).Closed = false;
        world.Seen.Clear();
        var profile = world.Profile("s");

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", "urn:curia:agent:other", "--forum", A);

        Assert.Equal(2, exit);
        var hex = Hex(stderr);
        var newName = Fill(PublishedEnrolmentWords.NextCommandNewName, ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}' --forum '{A}'"));
        var expected = "error: " + Fill(PublishedEnrolmentWords.DifferentIdentifier,
            ("agent_id", Lit(Id)), ("kid", Lit(profile.Kid)), ("forum", Lit(A)), ("command", Recorded("s", Id, A)), ("next command", newName),
            ("directory", Lit(world.Store.DirectoryFor("s"))));
        Assert.Equal(expected, stderr.TrimEnd('\n'));
        Assert.DoesNotContain("CURIA_FORUM", stderr, StringComparison.Ordinal);
        Assert.Empty(world.Seen);
    }

    [Fact]
    public async Task NC4c_TheFootnoteOfATokenVerbPrintsTheNewIdentityCommandAndItRuns()
    {
        using var world = new EnrolWorld();
        world.Forum(A).Closed = true;
        Assert.Equal(4, (await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A)).Exit);
        world.Forum(A).Closed = false;
        world.Forum(A).RefuseToken = true;

        var (_, _, stderr) = await world.RunAsync(null, "budget", "--agent", "s");

        var hex = Hex(stderr);
        var newIdentity = Fill(PublishedEnrolmentWords.NextCommandNewIdentity, ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}-{hex}' --forum '{A}'"));
        var expected = Fill(PublishedEnrolmentWords.Footnote, ("command", Recorded("s", Id, A)), ("next command", newIdentity), ("directory", Lit(world.Store.DirectoryFor("s"))));
        Assert.Contains(expected, stderr, StringComparison.Ordinal);
    }

    // ---- NC5, NC6 ----------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NC5_TheEnrolHelpEndsWithTheErratasForumSentence()
    {
        using var world = new EnrolWorld();

        var (exit, stdout, _) = await world.RunAsync(null, "enrol", "--help");

        Assert.Equal(0, exit);
        var flat = Regex.Replace(stdout, @"\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();
        Assert.EndsWith(PublishedEnrolmentWords.HelpForum + " " + PublishedShapeWords.HelpShape, flat, StringComparison.Ordinal);   // R4.53 (errata G155) adds the shape sentence after it
    }

    [Fact]
    public async Task NC6_TheSuffixIsRandomAndIsNeverTheKidsOwn()
    {
        using var world = new EnrolWorld();
        world.Forum(A).Closed = true;
        Assert.Equal(4, (await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A)).Exit);
        world.Forum(A).Closed = false;
        var kidSuffix = world.Profile("s").Kid[^8..];

        var hexes = new List<string>();
        for (var i = 0; i < 3; i++) hexes.Add(Hex((await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", B)).Stderr));

        Assert.Equal(3, hexes.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(kidSuffix, hexes);
    }

    // ---- NC9: a signer profile prints no new-name command -------------------------------------------------------------------------------------------

    [Fact]
    public async Task NC9_ASignerProfilePrintsNoNewNameCommandAndItsTemplateRunsBothWays()
    {
        using var world = new EnrolWorld();
        using var signer = TestSigner.Create("held-kid-g146");
        world.Forum(A).Closed = true;
        var (made, _, madeError) = await world.RunAsync(null, "enrol", "--agent", "g", "--agent-id", "urn:curia:agent:g", "--forum", A, "--signer", signer.Command);
        Assert.Equal(4, made);
        Assert.Contains(Fill(PublishedEnrolmentWords.NextCommandSigner, ("command", Recorded("g", "urn:curia:agent:g", A, signer: true))), madeError, StringComparison.Ordinal);
        world.Forum(A).Closed = false;
        world.Seen.Clear();

        // A typed Forum that differs: the continuation command carries the signer placeholder, and the new-name sentence is New name, signer.
        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "g", "--agent-id", "urn:curia:agent:g", "--forum", B, "--signer", signer.Command);
        Assert.Equal(2, exit);
        Assert.Contains(PublishedEnrolmentWords.NewNameSigner, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--agent 'g-", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedEnrolmentWords.ForumDiffersNewName[..20], stderr, StringComparison.Ordinal);

        // The template run, the stage's one: the placeholder unreplaced is a refusal that sends nothing and leaves the home as it was; replaced by the real signer it enrols.
        var command = Printed(madeError, "To run it again: ");
        var before = EnrolWorld.Hash(world.Home);
        var (unreplaced, _, _) = await RunPrintedAsync(world, command, null);
        Assert.NotEqual(0, unreplaced);
        Assert.Empty(world.Seen);
        Assert.Equal(before, EnrolWorld.Hash(world.Home));

        var words = Words(command);
        words[^1] = signer.Command;
        var (replaced, _, replacedError) = await world.RunAsync(null, [.. words.Skip(1)]);
        Assert.True(replaced == 0, replacedError);
        Assert.False(ProfileEnrolment.NeverCompleted(world.Profile("g")));
    }

    // ---- NC7: the fence ----------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void NC7_TheCommandLineIsWrittenInProfileEnrolmentAndOnlyThere()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Curia.sln"))) root = root.Parent;
        Assert.NotNull(root);

        var allowed = new[] { "ProfileEnrolment.cs", "Help.cs" };
        var offenders = new List<string>();
        foreach (var project in new[] { "src/Curia.Client", "src/Curia.Client.Cli" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, project), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                if (allowed.Contains(Path.GetFileName(file))) continue;
                foreach (var line in File.ReadAllLines(file))
                    if (line.Contains("curia enrol", StringComparison.Ordinal) && !line.TrimStart().StartsWith("///", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                        offenders.Add(Path.GetFileName(file) + ": " + line.Trim());
            }
        }

        Assert.Empty(offenders);
    }
}
