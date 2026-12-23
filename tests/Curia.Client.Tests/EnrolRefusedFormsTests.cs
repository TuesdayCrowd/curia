#pragma warning disable CA1416 // the signer stand-ins are POSIX scripts

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.EnrolWords;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G146, rulings LR4 and LR6 of the re-run's second round. LR4: a profile that records a Forum <c>enrol</c> does not accept is told so by each page composing the two pieces <c>Refused Forum, reason</c> and
/// <c>Refused Forum, step</c> read from the errata, once, never spliced into a clause of the page's own sentence (L13c). LR6: the page for a refused identifier names a command that works, and the probe that says so runs
/// that command against a stand-in Forum which refuses by R4.33's prefixes <b>as the errata publishes them</b>, not by the client's allowlist or the Forum's code.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolRefusedFormsTests
{
    private const string A = "https://forum-a.test";
    private const string Directory1 = "/work/agents/hnd";
    private const string HttpOrigin = "http://forum.invalid";
    private const string Id = "urn:curia:agent:hnd";
    private const string Reserved = "curia/enroll/identifier-reserved";
    private static readonly AgentProfile Refused = new("hnd", Id, "hnd-kid", "ES256", new Uri(HttpOrigin));

    private static string Reason(string origin) => Fill(PublishedEnrolmentWords.RefusedForumReason, ("recorded origin", Lit(origin)));

    /// <summary>A not-continuable span with its two pieces filled.</summary>
    private static string Composed(string span, string origin = HttpOrigin) =>
        Fill(span, ("reason", Reason(origin)), ("step", PublishedEnrolmentWords.RefusedForumStep));

    private static string RecordedHttpPage(string origin = HttpOrigin) =>
        "this profile records no completed enrolment and " + Reason(origin) + " Nothing was sent and nothing was changed. " + PublishedEnrolmentWords.RefusedForumStep;

    private static void Once(string page) =>
        Assert.Equal(1, Regex.Count(page, "by http to another machine", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));

    // ---- LR4: composed, not spliced ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void LR4_1_RecordedHttpIsStillTheWordsItWas()
    {
        Assert.Equal(RecordedHttpPage(), Fill(PublishedEnrolmentWords.RecordedHttp, ("recorded origin", Lit(HttpOrigin))));
        Assert.Equal(RecordedHttpPage(), ProfileEnrolment.RecordedHttp(HttpOrigin));
    }

    [Fact]
    public void LR4_2_TheWhoamiLineComposesTheTwoPieces()
    {
        var page = ProfileEnrolment.WhoamiLine(Refused);
        Assert.Equal(Composed(PublishedEnrolmentWords.WhoamiLineNotContinuable), page);
        Once(page);
    }

    [Fact]
    public void LR4_3_TheFootnoteComposesTheTwoPieces()
    {
        var page = ProfileEnrolment.Footnote(ProfileSurface.Command, Refused, Directory1);
        Assert.Equal(Fill(Composed(PublishedEnrolmentWords.FootnoteNotContinuable), ("directory", Lit(Directory1))), page);
        Once(page);
    }

    [Fact]
    public void LR4_4_UnreachedComposesTheTwoPieces()
    {
        var page = ProfileEnrolment.Unreached(Refused);
        Assert.Equal(Composed(PublishedEnrolmentWords.UnreachedNotContinuable), page);
        Once(page);
    }

    [Fact]
    public void LR4_5_DifferentIdentifierAndForumDiffersPrintTheWholeRecordedHttpPage()
    {
        Assert.True(ForumOrigin.TryParse("https://other.test", enrolment: true, out var typed, out _));
        var different = ProfileEnrolment.DifferentIdentifier(Refused, Directory1);
        Assert.Equal(RecordedHttpPage(), different);
        Assert.Equal(RecordedHttpPage(), ProfileEnrolment.ForumDiffers(Refused, typed!));
        Once(different);
    }

    [Fact]
    public void LR4_6_ASlotThatHoldsANextCommandComposesTheTwoPiecesToo()
    {
        // Where NextIdentifierRefused is embedded: the `<next command>` slot of Not continuable (EnrolWording.NextFor), and the slot of every proof page.
        var slot = Composed(PublishedEnrolmentWords.NextCommandNotContinuable);
        Assert.Equal(slot, ProfileEnrolment.NextIdentifierRefused(Refused, Reserved));
        Assert.Equal(slot, ProfileEnrolment.NextClause(Refused, ProfileEnrolment.NextKind.Rerun));
        Assert.Equal(slot, ProfileEnrolment.NextClause(Refused, ProfileEnrolment.NextKind.NewName));
        Once(slot);
    }

    [Fact]
    public async Task LR4_7_TheRunPagesComposeTheTwoPiecesAndSayItOnce()
    {
        using var world = new EnrolWorld();
        Assert.True(world.Store.Create("hnd", Id, "hnd-kid", new Uri(HttpOrigin)).TryGetValue(out var made, out var madeError), madeError?.Type);
        made!.Dispose();
        world.Forum(HttpOrigin).RefuseToken = true;

        var (_, whoamiOut, whoamiErr) = await world.RunAsync(null, "whoami", "--agent", "hnd");
        var (_, budgetOut, budgetErr) = await world.RunAsync(null, "budget", "--agent", "hnd");
        var (differentExit, differentOut, differentErr) = await world.RunAsync(null, "enrol", "--agent", "hnd", "--agent-id", Id + "-other");

        var whoami = whoamiOut + whoamiErr;
        Assert.Contains(Composed(PublishedEnrolmentWords.WhoamiLineNotContinuable), whoami, StringComparison.Ordinal);
        Once(whoami);

        var budget = budgetOut + budgetErr;
        var directory = world.Store.DirectoryFor("hnd");
        Assert.Contains(Fill(Composed(PublishedEnrolmentWords.FootnoteNotContinuable), ("directory", Lit(directory))), budget, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(budget, "by http to another machine", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));

        var different = differentOut + differentErr;
        Assert.Equal(1, differentExit);
        Assert.Contains(RecordedHttpPage(), different, StringComparison.Ordinal);
        Once(different);
    }

    [Fact]
    public void LR4_8_ASlugThatIsNotAPlainNameIsUnchanged()
    {
        const string Hex = "0f1e2d3c";
        var odd = new AgentProfile("a b", "urn:curia:agent:a", "a-kid", "ES256", new Uri("https://forum.test/"));
        var unprinted = PublishedEnrolmentWords.CommandUnprinted;
        string Unprinted(string span) => span.Replace("<command>", unprinted, StringComparison.Ordinal);

        Assert.Equal(Unprinted(PublishedEnrolmentWords.WhoamiLine), ProfileEnrolment.WhoamiLine(odd));
        Assert.Equal(
            Unprinted(PublishedEnrolmentWords.Footnote).Replace("<next command>", Unprinted(PublishedEnrolmentWords.NextCommandNewIdentity), StringComparison.Ordinal).Replace("<directory>", Lit(Directory1), StringComparison.Ordinal),
            ProfileEnrolment.Footnote(ProfileSurface.Command, odd, Directory1, Hex));
        Assert.Equal(
            Unprinted(PublishedEnrolmentWords.DifferentIdentifier)
                .Replace("<next command>", Unprinted(PublishedEnrolmentWords.NextCommandNewName), StringComparison.Ordinal)
                .Replace("<directory>", Lit(Directory1), StringComparison.Ordinal)
                .Replace("<agent_id>", Lit(odd.AgentId), StringComparison.Ordinal)
                .Replace("<kid>", Lit(odd.Kid), StringComparison.Ordinal)
                .Replace("<forum>", Lit("https://forum.test"), StringComparison.Ordinal),
            ProfileEnrolment.DifferentIdentifier(odd, Directory1, Hex));
        Assert.Equal(Unprinted(PublishedEnrolmentWords.Unreached).Replace("<next command>", Unprinted(PublishedEnrolmentWords.NextCommand), StringComparison.Ordinal), ProfileEnrolment.Unreached(odd));
    }

    // ---- LR6: the reserved-identifier page names what works ---------------------------------------------------------------------------------

    /// <summary>The prefixes R4.33 publishes, read from the errata's own sentence (<c>`log:` for the Acta's entries, `flag:` for flags</c>), never from the Forum's code.</summary>
    private static string[] PublishedPrefixes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
        var start = Array.FindIndex(lines, l => l.StartsWith("**R4.33** An enrollment SHALL be refused by name", StringComparison.Ordinal));
        Assert.True(start >= 0, "R4.33 is not in the errata");
        var text = string.Join(' ', lines.Skip(start).TakeWhile(l => l.Length > 0));
        var prefixes = Regex.Matches(text, "`([a-z]+:)` for ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["log:", "flag:"], prefixes);
        return prefixes;
    }

    private static Func<string, (int, string)?> RefuseByPublishedPrefixes() =>
        id => PublishedPrefixes().Any(p => id.StartsWith(p, StringComparison.Ordinal)) ? (409, "curia/enroll/identifier-reserved") : null;

    private static string[] WordsOf(string command) =>
        [.. Regex.Matches(command, "'([^']*)'|(\\S+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Skip(1)];

    [Theory]
    [InlineData("log:x", "log:")]
    [InlineData("flag:x", "flag:")]
    public void LR6_1_TheSpanNamesTheRefusedStartAndNoAgentIdFlag(string identifier, string start)
    {
        var profile = new AgentProfile("hnd", identifier, "hnd-kid", "ES256", new Uri(A));
        var page = ProfileEnrolment.NextIdentifierRefused(profile, Reserved);

        Assert.Equal(Fill(PublishedEnrolmentWords.NextCommandIdentifierRefused, ("origin", "'" + A + "'"), ("refused start", Lit(start))), page);
        Assert.DoesNotContain("--agent-id <another identifier>", page, StringComparison.Ordinal);
    }

    [Fact]
    public void LR6_2_AnIdentifierWithNoColonDropsTheClauseThatNamesItsStart()
    {
        var profile = new AgentProfile("hnd", "plain", "hnd-kid", "ES256", new Uri(A));
        var page = ProfileEnrolment.NextIdentifierRefused(profile, Reserved);

        Assert.Equal(Fill(PublishedEnrolmentWords.NextCommandIdentifierRefusedNoStart, ("origin", "'" + A + "'")), page);
        Assert.DoesNotContain("must not begin", page, StringComparison.Ordinal);
    }

    [Fact]
    public void LR6_3_TheStartIsTheIdentifierUpToAndIncludingItsFirstColon()
    {
        var profile = new AgentProfile("hnd", "urn:curia:agent:lost", "hnd-kid", "ES256", new Uri(A));
        Assert.Equal(Fill(PublishedEnrolmentWords.NextCommandIdentifierRefused, ("origin", "'" + A + "'"), ("refused start", Lit("urn:"))), ProfileEnrolment.NextIdentifierRefused(profile, Reserved));
    }

    /// <summary>The page's template, filled with a new name and without <c>--agent-id</c>, enrols as <c>urn:curia:agent:&lt;name&gt;</c>; the same name with a <c>log:</c> identifier is refused again.</summary>
    [Theory]
    [InlineData("log:x")]
    [InlineData("flag:x")]
    public async Task LR6_4_ThePagesTemplateEnrolsWithTheDefaultIdentifierAndAPrefixedOneIsRefusedAgain(string refused)
    {
        using var world = new EnrolWorld();
        world.Forum(A).RefuseIdentifier = RefuseByPublishedPrefixes();

        world.SeedProfile("gus", refused, A);   // `enrol` creates no profile with such an identifier (R4.52); it continues this one
        var (first, _, firstError) = await world.RunAsync(null, "enrol", "--agent", "gus", "--agent-id", refused, "--forum", A);
        Assert.Equal(3, first);

        var template = Regex.Match(firstError, "curia enrol --agent <new name> --forum '[^']*'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        Assert.True(template.Success, "the page prints no template: " + firstError);
        Assert.DoesNotContain("--agent-id", template.Value, StringComparison.Ordinal);

        var (second, _, secondError) = await world.RunAsync(null, WordsOf(template.Value.Replace("<new name>", "gus2", StringComparison.Ordinal)));
        Assert.True(second == 0, secondError);
        Assert.Equal("urn:curia:agent:gus2", world.Profile("gus2").AgentId);

        world.SeedProfile("gus3", refused + "gus3", A);
        var (third, _, _) = await world.RunAsync(null, "enrol", "--agent", "gus3", "--agent-id", refused + "gus3", "--forum", A);
        Assert.Equal(3, third);
    }

    [Fact]
    public async Task LR6_5_TheStandInRefusesByCaseAsThePrefixesArePublished()
    {
        using var world = new EnrolWorld();
        world.Forum(A).RefuseIdentifier = RefuseByPublishedPrefixes();

        world.SeedProfile("up", "LOG:x", A);
        var (exit, _, error) = await world.RunAsync(null, "enrol", "--agent", "up", "--agent-id", "LOG:x", "--forum", A);

        Assert.True(exit == 0, error);
    }

    /// <summary>LR7 (3): the prefix clause is for <c>identifier-reserved</c> only; the other identifier types print the no-start span, since the Forum named no prefix.</summary>
    [Theory]
    [InlineData("urn:curia:agent:aaaaaaaa", "curia/enroll/identifier-too-long")]
    [InlineData("urn:curia:agent:a", "curia/enroll/identifier-not-nfc")]
    [InlineData("urn:curia:agent:b", "curia/enroll/identifier-control-character")]
    [InlineData("urn:curia:agent:c", "curia/enroll/nul-character")]
    public async Task LR7_3_OnlyAReservedIdentifierNamesAStartItMustNotBegin(string identifier, string type)
    {
        using var world = new EnrolWorld();
        world.Forum(A).RefuseIdentifier = _ => (400, type);

        var (exit, _, error) = await world.RunAsync(null, "enrol", "--agent", "tl", "--agent-id", identifier, "--forum", A);

        Assert.Equal(3, exit);
        Assert.DoesNotContain("must not begin", error, StringComparison.Ordinal);
        Assert.Contains(Fill(PublishedEnrolmentWords.NextCommandIdentifierRefusedNoStart, ("origin", "'" + A + "'")), error, StringComparison.Ordinal);
    }

    /// <summary>LR7 (3): the reserved page for <c>log:x</c>, character for character (the sentence is spelled out here, not read from the errata). It is the page the three cold-read packs hold plus the name rule R4.53 (errata G155) added after its first sentence, so that page is no longer the one those readers saw.</summary>
    [Fact]
    public async Task LR7_3b_TheReservedPageForLogXIsUnchanged()
    {
        using var world = new EnrolWorld();
        world.Forum(A).RefuseIdentifier = RefuseByPublishedPrefixes();

        world.SeedProfile("gus", "log:x", A);
        var (_, _, error) = await world.RunAsync(null, "enrol", "--agent", "gus", "--agent-id", "log:x", "--forum", A);

        Assert.Contains("The Forum refused the identifier this profile names. A new identifier is urn:curia:agent: and then a name of 1 to 64 lowercase letters and digits joined by single hyphens. With its hyphens removed the name must not contain admin, official, curia, system, moderator, root, staff, security or operator. To enrol under another name, run curia enrol --agent <new name> --forum '" + A + "', giving the name; with no --agent-id the identifier is urn:curia:agent: and then that name, which the Forum does not keep for itself. If you give --agent-id yourself, it must not begin \"log:\", as the refused one does; the Forum may refuse an identifier for another reason, and then choose another name; nothing is removed.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void LR7_1_TheNotContinuableSlotNamesItsSubject() =>
        Assert.StartsWith("This profile records the Forum ", Composed(PublishedEnrolmentWords.NextCommandNotContinuable), StringComparison.Ordinal);
}
