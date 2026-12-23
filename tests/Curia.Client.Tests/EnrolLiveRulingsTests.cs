#pragma warning disable CA1416 // the signer stand-ins are POSIX scripts

using Curia.Domain.Primitives.Boundary;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146, the rulings on the live re-run (L6c, L13c, L13d): a refusal of the identifier itself prints no suffixed copy of it (ENP1), and a command is printed only when <c>curia enrol</c> would accept it, by one definition used by the verb and
/// by every page (ENP2, ENP3). Every sentence is read from the errata; the stand-in Forum refuses identifiers by the Forum's own published rules, not by the client's allowlist.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolLiveRulingsTests
{
    private const string A = "https://forum-a.test";
    private const string Id = "urn:curia:agent:s";

    /// <summary>The Forum's published refusals of an identifier (errata R4.51, <c>EnrollmentErrors</c>), written here without reference to the client.</summary>
    private static (int, string)? ForumRule(string id)
    {
        if (id.StartsWith("log:", StringComparison.Ordinal) || id == "urn:curia:agent:lost") return (409, "curia/enroll/identifier-reserved");
        if (id.Length > 1024) return (400, "curia/enroll/identifier-too-long");
        if (id.Any(char.IsControl)) return (400, "curia/enroll/identifier-control-character");
        if (id == "urn:curia:agent:taken") return (409, "curia/enroll/already-enrolled");
        return null;
    }

    private static readonly Regex Command = new("curia enrol(?: --[a-z-]+ '[^']*')+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    private static List<string> Commands(string page) => [.. Command.Matches(page).Select(m => m.Value)];

    private static string[] WordsOf(string command) =>
        [.. Regex.Matches(command, "'([^']*)'|(\\S+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Skip(1)];

    public static TheoryData<string, string> Identifiers() => new()
    {
        { "log:x", "identifier-reserved" },
        { "urn:curia:agent:lost", "identifier-reserved" },
        { "urn:curia:agent:" + new string('a', 1030), "identifier-too-long" },
        { "urn:curia:agent:a" + (char)1 + "b", "identifier-control-character" },
        { "urn:curia:agent:taken", "already-enrolled" },
    };

    [Theory]
    [MemberData(nameof(Identifiers))]
    public async Task ENP1_ARefusedIdentifierIsNeverFollowedByAPrintedCopyThatIsRefusedAgain(string identifier, string kind)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        using var world = new EnrolWorld();
        world.Forum(A).RefuseIdentifier = ForumRule;
        // A profile with an identifier R4.52 refuses is one stored before the rule: `enrol` continues it and the Forum answers.
        if (!AdmissibleAgentId.Parse(identifier).TryGetValue(out _, out _)) world.SeedProfile("s", identifier, A);

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", identifier, "--forum", A);

        Assert.Equal(3, exit);
        var commands = Commands(stderr);
        if (kind == "already-enrolled")
        {
            // The control (L7): a taken identifier, a suffixed copy is a different identifier, and the printed command enrols.
            Assert.NotEmpty(commands);
            world.Seen.Clear();
            var printed = commands.Single(c => c.Contains("--agent 's-", StringComparison.Ordinal));
            var (ran, _, ranError) = await world.RunAsync(null, WordsOf(printed));
            Assert.True(ran == 0, ranError);
            return;
        }

        // An identifier the Forum refused by rule: no command that carries a changed form of it; the template, read from the errata, says to choose one.
        Assert.DoesNotContain(commands, c => c.Contains("--agent-id '", StringComparison.Ordinal) && c.Contains(identifier, StringComparison.Ordinal));
        // LR7: the prefix clause is for identifier-reserved only; the other identifier types print the no-start span.
        Assert.Contains(
            kind == "identifier-reserved"
                ? Fill(PublishedEnrolmentWords.NextCommandIdentifierRefused, ("origin", "'" + A + "'"), ("refused start", Lit(identifier[..(identifier.IndexOf(':', StringComparison.Ordinal) + 1)])))
                : Fill(PublishedEnrolmentWords.NextCommandIdentifierRefusedNoStart, ("origin", "'" + A + "'")),
            stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("without removing anything, run curia enrol", stderr, StringComparison.Ordinal);
        Assert.Contains(" Otherwise remove ", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ENP1b_ATypeTheClientDoesNotKnowPrintsNoCommand()
    {
        using var world = new EnrolWorld();
        world.Forum(A).Refuse(409, "curia/enroll/future");

        var (exit, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        Assert.Equal(3, exit);
        Assert.Empty(Commands(stderr));
        Assert.Contains(PublishedEnrolmentWords.NextCommandNone, stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400, "curia/enroll/invalid")]
    [InlineData(400, "curia/enroll/invalid-key")]
    [InlineData(400, "curia/enroll/unsupported-algorithm")]
    public async Task ENP1c_ARefusalThatIsNotAboutTheIdentifierPrintsNoCommandAtAll(int status, string type)
    {
        using var world = new EnrolWorld();
        world.Forum(A).Refuse(status, type);

        var (_, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        Assert.Empty(Commands(stderr));
        Assert.Contains(PublishedEnrolmentWords.NextCommandNone, stderr, StringComparison.Ordinal);
    }

    /// <summary>The allowlist: a taken kid is not a refusal of the identifier, so the printed command is a new name that keeps it (a new name draws a new kid); the two types that keep a new identity are unchanged.</summary>
    [Theory]
    [InlineData(409, "curia/enroll/kid-already-registered", false)]
    [InlineData(409, "curia/enroll/keys-ambiguous", true)]
    public async Task ENP1d_TheAllowlistKeepsTheCommandsThatWork(int status, string type, bool newIdentity)
    {
        using var world = new EnrolWorld();
        world.Forum(A).Refuse(status, type);

        var (_, _, stderr) = await world.RunAsync(null, "enrol", "--agent", "s", "--agent-id", Id, "--forum", A);

        var hex = Regex.Match(stderr, "--agent 's-([0-9a-f]{8})'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        Assert.Equal(8, hex.Length);
        var expected = newIdentity
            ? Fill(PublishedEnrolmentWords.NextCommandNewIdentity, ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}-{hex}' --forum '{A}'"))
            : Fill(PublishedEnrolmentWords.NextCommandNewName, ("command", $"curia enrol --agent 's-{hex}' --agent-id '{Id}' --forum '{A}'"));
        Assert.Contains(expected, stderr, StringComparison.Ordinal);
    }

    // ---- ENP2: a printed command is one `enrol` accepts -----------------------------------------------------------------------------------------

    public static TheoryData<string> Conditions() => ["recorded-http", "recorded-credential", "legacy-dash", "legacy-plus", "signer", "loopback-http", "https"];

    [Theory]
    [MemberData(nameof(Conditions))]
    public async Task ENP2_EveryCommandAPagePrintsIsRunByEnrolWithoutALocalRefusal(string condition)
    {
        using var world = new EnrolWorld();
        using var signer = TestSigner.Create("enp2-kid");
        var (slug, recorded, signed) = condition switch
        {
            "recorded-http" => ("hnd", "http://forum.invalid", false),
            "recorded-credential" => ("cred", "http://user:s@127.0.0.1:5999/", false),
            "legacy-dash" => ("-x", "http://127.0.0.1:5999", false),
            "legacy-plus" => ("a+b", "http://127.0.0.1:5999", false),
            "signer" => ("sg", "http://127.0.0.1:5999", true),
            "loopback-http" => ("loop", "http://127.0.0.1:5999", false),
            _ => ("tls", A, false),
        };
        var id = "urn:curia:agent:" + (slug.Length > 0 && char.IsAsciiLetter(slug[0]) ? slug : "legacy");
        if (signed)
        {
            Assert.True(ExternalSigner.Describe(signer.Command).TryGetValue(out var described, out var describeError), describeError?.Type);
            Assert.True(world.Store.Create(slug, id, new Uri(recorded), described!).TryGetValue(out var made, out var madeError), madeError?.Type);
            made!.Dispose();
        }
        else
        {
            Assert.True(world.Store.Create(slug, id, slug + "-kid", new Uri(recorded)).TryGetValue(out var made, out var madeError), madeError?.Type);
            made!.Dispose();
        }

        var origin = HeadStore.Origin(new Uri(recorded));
        var forum = world.Forum(origin);
        string[] signerFlags = signed ? ["--signer", signer.Command] : [];
        var pages = new List<(string Label, string Text)>();
        async Task Page(string label, params string[] args)
        {
            var (_, stdout, stderr) = await world.RunAsync(null, args);
            pages.Add((label, stdout + stderr));
        }

        await Page("whoami", "whoami", "--agent", slug);
        forum.RefuseToken = true;
        await Page("footnote", "budget", "--agent", slug);
        forum.RefuseToken = false;
        await Page("different identifier", ["enrol", "--agent", slug, "--agent-id", id + "-other", .. signerFlags]);
        await Page("forum differs", ["enrol", "--agent", slug, "--agent-id", id, "--forum", "https://forum-b.test", .. signerFlags]);
        forum.Closed = true;
        await Page("closed", ["enrol", "--agent", slug, "--agent-id", id, .. signerFlags]);
        forum.Closed = false;
        forum.Unreachable = true;
        await Page("unreached", ["enrol", "--agent", slug, "--agent-id", id, .. signerFlags]);
        forum.Unreachable = false;
        world.Seen.Clear();

        var printed = pages.SelectMany(p => Commands(p.Text)).Distinct().ToList();

        if (condition == "recorded-http")
        {
            Assert.DoesNotContain(printed, c => c.Contains("forum.invalid", StringComparison.Ordinal));
            // LR4: the whoami line and the footnote compose the two pieces of Refused Forum (EnrolRefusedFormsTests holds their exact pages); `Different identifier` and `Forum differs` print `Recorded http` whole.
            var reason = Fill(PublishedEnrolmentWords.RefusedForumReason, ("recorded origin", Lit("http://forum.invalid")));
            Assert.Contains(pages, p => p.Label == "whoami" && p.Text.Contains(Fill(PublishedEnrolmentWords.WhoamiLineNotContinuable, ("reason", reason), ("step", PublishedEnrolmentWords.RefusedForumStep)), StringComparison.Ordinal));
            Assert.Contains(pages, p => p.Label == "footnote" && p.Text.Contains("It " + reason + " " + PublishedEnrolmentWords.RefusedForumStep, StringComparison.Ordinal));
            Assert.Contains(pages, p => p.Label == "different identifier" && p.Text.Contains(Fill(PublishedEnrolmentWords.RecordedHttp, ("recorded origin", Lit("http://forum.invalid"))), StringComparison.Ordinal));
        }

        if (condition == "legacy-plus") Assert.DoesNotContain(printed, c => c.Contains("--agent 'a+b'", StringComparison.Ordinal));
        if (condition is "signer" or "loopback-http" or "https") Assert.True(pages.Count(p => Commands(p.Text).Count > 0) >= 2, "a control page printed no command: " + string.Join(" | ", pages.Select(p => p.Label + ": " + p.Text)));
        if (condition is "loopback-http" or "https") Assert.NotEmpty(Commands(pages.Single(p => p.Label == "whoami").Text));

        foreach (var command in printed)
        {
            var words = WordsOf(command.Replace("'<the command you gave>'", "'" + signer.Command + "'", StringComparison.Ordinal));
            var (exit, stdout, stderr) = await world.RunAsync(null, words);
            var page = stdout + stderr;
            Assert.True(exit != 1, $"{condition}: `{command}` was refused locally (exit 1): {page}");
            Assert.DoesNotContain("by http to another machine, which enrol does not accept", page, StringComparison.Ordinal);
            Assert.DoesNotContain("must be a plain name", page, StringComparison.Ordinal);
            Assert.DoesNotContain("so a different --agent-id, --kid or --signer cannot be applied", page, StringComparison.Ordinal);
        }
    }

    // ---- ENP3: one definition ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ENP3_OnlyTheContinuationAndTheNewNameWriterComposeACommandAndTheVerbAsksTheSameDefinition()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Curia.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var enrolment = File.ReadAllText(Path.Combine(root.FullName, "src", "Curia.Client", "ProfileEnrolment.cs"));
        var program = File.ReadAllText(Path.Combine(root.FullName, "src", "Curia.Client.Cli", "Program.cs"));

        Assert.Equal(3, Regex.Count(enrolment, "CommandText\\(", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))); // the definition, Continuation and NewNameCommand
        Assert.DoesNotContain("PageCommand(", enrolment, StringComparison.Ordinal);
        Assert.Contains("ProfileEnrolment.Continuation(", program, StringComparison.Ordinal);
        Assert.DoesNotContain("StartsWith(\"http://\"", program, StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.EndsWith("ProfileEnrolment.cs", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            Assert.DoesNotContain("CommandText(", File.ReadAllText(file), StringComparison.Ordinal);
    }
}
