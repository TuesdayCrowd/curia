using System.Diagnostics.CodeAnalysis;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// NCP1, NCP2 and NCP2b (errata G139, R10.132, R11.160): the one definition of "this profile never completed its enrolment", the words the client prints for it read from the errata's
/// <c>R10.132 words</c> spans (never from the code's constants), and the continuation set <c>curia enrol</c> reads unchanged. The profile files are authored here as JSON text, not built by
/// <see cref="ProfileStore"/>, so a probe does not pass because the store and the definition share a mistake.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ProfileEnrolmentTests : IDisposable
{
    private const string Head = "\"agent_id\":\"urn:curia:agent:x\",\"alg\":\"ES256\",\"forum\":\"https://forum.test/\",\"kid\":\"x-1\"";

    private const string Act = "\"lifecycle_acts\":[{\"kind\":\"rotation\",\"kid\":\"x-2\",\"log_index\":3,\"in_force\":true}]";

    private const string Retained = "\"retained_keys\":[{\"kid\":\"x-0\",\"alg\":\"ES256\",\"signer\":\"/nonexistent/signer\"}]";

    private const string Pending = "\"pending_acts\":[{\"kind\":\"retirement\",\"kid\":\"x-1\",\"sent_at\":\"2026-12-18T00:00:00+00:00\"}]";

    private readonly string _root = Directory.CreateTempSubdirectory("curia-enrolment-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private AgentProfile Read(string slug, string members)
    {
        var directory = Path.Combine(_root, "agents", slug);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "identity.json"), "{" + members + "}");
        Assert.True(new ProfileStore(_root).ReadProfile(slug).TryGetValue(out var profile, out var error), $"the authored profile did not read: {error?.Title}");
        return profile!;
    }

    // ---- NCP1: the truth table -----------------------------------------------------------------

    [Fact]
    public void NCP1_AFreshProfileWithNoEnrolledAtNeverCompleted() =>
        Assert.True(ProfileEnrolment.NeverCompleted(Read("fresh", Head)));

    [Fact]
    public void NCP1_AnEmptyEnrolledAtNeverCompleted() =>
        Assert.True(ProfileEnrolment.NeverCompleted(Read("empty", Head + ",\"enrolled_at\":\"\"")));

    [Fact]
    public void NCP1_ASetEnrolledAtCompleted() =>
        Assert.False(ProfileEnrolment.NeverCompleted(Read("set", Head + ",\"enrolled_at\":\"2026-12-18T00:00:00+00:00\"")));

    [Fact]
    public void NCP1_OneLifecycleActCompletesWhateverEnrolledAtSays() =>
        Assert.False(ProfileEnrolment.NeverCompleted(Read("act", Head + "," + Act)));

    [Fact]
    public void NCP1_OneRetainedKeyCompletesWhateverEnrolledAtSays() =>
        Assert.False(ProfileEnrolment.NeverCompleted(Read("retained", Head + "," + Retained)));

    [Fact]
    public void NCP1_OnePendingActCompletesWhateverEnrolledAtSays() =>
        Assert.False(ProfileEnrolment.NeverCompleted(Read("pending", Head + "," + Pending)));

    // ---- NCP2: the words, from the errata ------------------------------------------------------

    private static readonly AgentProfile Held = new("b", "urn:curia:agent:a", "b-3addbc71", "ES256", new Uri("https://forum.test/"));

    private const string Directory1 = "/work/agents/b";

    private const string Command = "curia enrol --agent 'b' --agent-id 'urn:curia:agent:a' --forum 'https://forum.test'";

    /// <summary>The eight hexadecimal digits of a new name, handed to the page writers so the expected page is exact (a run draws them at random).</summary>
    private const string Hex = "0f1e2d3c";

    private static string Literal(string value) => "\"" + value + "\"";

    /// <summary>The sentence <c>&lt;next command&gt;</c> stands for in <c>Footnote</c> (a new identity) and <c>Different identifier</c> (a new name), or <c>New name, signer</c> for a profile that holds a signer.</summary>
    private static string Next(AgentProfile profile, bool newIdentity, string? unprinted = null)
    {
        if (profile.Signer is { Length: > 0 }) return PublishedEnrolmentWords.NewNameSigner;
        var command = unprinted ?? $"curia enrol --agent '{profile.Slug}-{Hex}' --agent-id '{profile.AgentId}{(newIdentity ? "-" + Hex : string.Empty)}' --forum '{HeadStore.Origin(profile.Forum)}'";
        return (newIdentity ? PublishedEnrolmentWords.NextCommandNewIdentity : PublishedEnrolmentWords.NextCommandNewName).Replace("<command>", command, StringComparison.Ordinal);
    }

    private static string Fill(string span, string command = Command, string directory = Directory1, AgentProfile? profile = null, string? unprinted = null)
    {
        profile ??= Held;
        return span
            .Replace("<next command>", Next(profile, span == PublishedEnrolmentWords.Footnote, unprinted), StringComparison.Ordinal)
            .Replace("<command>", command, StringComparison.Ordinal)
            .Replace("<directory>", Literal(directory), StringComparison.Ordinal)
            .Replace("<agent_id>", Literal(profile.AgentId), StringComparison.Ordinal)
            .Replace("<kid>", Literal(profile.Kid), StringComparison.Ordinal)
            .Replace("<slug>", Literal(profile.Slug), StringComparison.Ordinal)
            .Replace("<forum>", Literal(HeadStore.Origin(profile.Forum)), StringComparison.Ordinal);
    }

    [Fact]
    public void NCP2_TheWhoamiLineIsTheErratasSpan() =>
        Assert.Equal(Fill(PublishedEnrolmentWords.WhoamiLine), ProfileEnrolment.WhoamiLine(Held));

    [Fact]
    public void NCP2_TheAgentsMarkerIsTheErratasSpan() =>
        Assert.Equal(Fill(PublishedEnrolmentWords.AgentsMarker), ProfileEnrolment.AgentsMarker("b"));

    [Fact]
    public void NCP2_TheFootnoteOfEverySurfaceIsTheErratasSpan()
    {
        var surfaces = Enum.GetValues<ProfileSurface>();
        Assert.Equal(2, surfaces.Length);

        foreach (var surface in surfaces)
        {
            var expected = surface switch
            {
                ProfileSurface.Command => Fill(PublishedEnrolmentWords.Footnote),
                ProfileSurface.Tool => PublishedEnrolmentWords.FootnoteTool,
                _ => throw new InvalidOperationException($"no expectation authored for {surface}"),
            };

            Assert.Equal(expected, ProfileEnrolment.Footnote(surface, Held, Directory1, Hex));
        }
    }

    [Fact]
    public void NCP2_TheDifferentIdentifierRefusalIsTheErratasSpan() =>
        Assert.Equal(Fill(PublishedEnrolmentWords.DifferentIdentifier), ProfileEnrolment.DifferentIdentifier(Held, Directory1, Hex));

    [Fact]
    public void NCP2_TheHelpSentenceIsTheErratasSpan() =>
        Assert.Equal(ProfileEnrolment.Help, PublishedEnrolmentWords.Help);

    [Fact]
    public void NCP2_ASlugThatIsNotAShellWordLeavesTheCommandUnprinted()
    {
        var odd = Held with { Slug = "b'x" };
        var unprinted = PublishedEnrolmentWords.CommandUnprinted;

        Assert.Equal(Fill(PublishedEnrolmentWords.WhoamiLine, unprinted, profile: odd, unprinted: unprinted), ProfileEnrolment.WhoamiLine(odd));
        Assert.Equal(Fill(PublishedEnrolmentWords.Footnote, unprinted, profile: odd, unprinted: unprinted), ProfileEnrolment.Footnote(ProfileSurface.Command, odd, Directory1, Hex));
        Assert.Equal(Fill(PublishedEnrolmentWords.DifferentIdentifier, unprinted, profile: odd, unprinted: unprinted), ProfileEnrolment.DifferentIdentifier(odd, Directory1, Hex));
    }

    [Fact]
    public void NCP2_AnAgentIdThatIsNotAShellWordLeavesTheCommandUnprinted()
    {
        var odd = Held with { AgentId = "urn:curia:agent:a\\b" };
        Assert.Equal(Fill(PublishedEnrolmentWords.WhoamiLine, PublishedEnrolmentWords.CommandUnprinted, profile: odd), ProfileEnrolment.WhoamiLine(odd));
    }

    [Fact]
    public void NCP2_AProfileWithASignerNamesTheFlagAndNeverThePrintedCommand()
    {
        const string SignerText = "/opt/vault/secret-signer --token abc123";
        var held = Held with { Signer = SignerText };
        // Errata G146 (gate F5): the placeholder is followed, on every page that prints it bare, by the span Signer placeholder, which says to replace it; a page that pastes it unreplaced is Different identifier again.
        var withSigner = Command + " --signer '<the command you gave>' " + PublishedEnrolmentWords.SignerPlaceholder;
        Assert.True(ForumOrigin.TryParse("https://other.test", enrolment: true, out var typed, out _));

        var pages = new[]
        {
            ProfileEnrolment.WhoamiLine(held),
            ProfileEnrolment.Footnote(ProfileSurface.Command, held, Directory1, Hex),
            ProfileEnrolment.DifferentIdentifier(held, Directory1, Hex),
            ProfileEnrolment.ForumDiffers(held, typed!, Hex),
        };

        Assert.Equal(Fill(PublishedEnrolmentWords.WhoamiLine, withSigner, profile: held), pages[0]);
        Assert.Equal(Fill(PublishedEnrolmentWords.Footnote, withSigner, profile: held), pages[1]);
        Assert.Equal(Fill(PublishedEnrolmentWords.DifferentIdentifier, withSigner, profile: held), pages[2]);
        Assert.Equal(
            PublishedEnrolmentWords.ForumDiffers
                .Replace("<recorded origin>", Literal("https://forum.test"), StringComparison.Ordinal)
                .Replace("<typed origin>", Literal("https://other.test"), StringComparison.Ordinal)
                .Replace("<command>", withSigner, StringComparison.Ordinal)
                .Replace("<new name sentence>", PublishedEnrolmentWords.NewNameSigner, StringComparison.Ordinal),
            pages[3]);
        foreach (var page in pages) Assert.Contains(PublishedEnrolmentWords.SignerPlaceholder, page, StringComparison.Ordinal);
        foreach (var page in pages)
        {
            Assert.DoesNotContain("secret-signer", page, StringComparison.Ordinal);
            Assert.DoesNotContain("abc123", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NCP2_TheSharedClauseIsOneTextInTheErratasSpans()
    {
        // The clause is compared between the errata's own spans: an edit to one of them alone fails here. The tool span names no profile to be enrolled as it is and carries none of it.
        const string Clause = "this profile cannot be enrolled as it is";

        Assert.Contains(Clause, PublishedEnrolWords.NotContinuable, StringComparison.Ordinal);
        Assert.Contains(Clause, PublishedEnrolmentWords.Footnote, StringComparison.Ordinal);
        Assert.Contains(Clause, PublishedEnrolmentWords.DifferentIdentifier, StringComparison.Ordinal);
    }

    /// <summary>Cold-read ruling, probes 2 and 3: the three spans open on the reader's memory of an earlier answer, in the words of R11.107's <c>Not continuable</c>; the conditional carries its action.</summary>
    [Fact]
    public void NCP2_TheThreeSpansCarryTheConditionAndItsRemoveAction()
    {
        const string Answered = "has already answered that this profile cannot be enrolled as it is";
        Assert.Contains("this profile cannot be enrolled as it is", PublishedEnrolWords.NotContinuable, StringComparison.Ordinal);

        foreach (var span in new[] { PublishedEnrolmentWords.WhoamiLine, PublishedEnrolmentWords.Footnote, PublishedEnrolmentWords.DifferentIdentifier })
            Assert.Contains("Unless the Forum " + Answered, span, StringComparison.Ordinal);

        Assert.Contains("remove <directory> as that answer said, then enrol under a different --agent-id or --kid", PublishedEnrolmentWords.Footnote, StringComparison.Ordinal);
        Assert.Contains("you may instead remove <directory> as that answer said and enrol under another --agent-id or --kid", PublishedEnrolmentWords.DifferentIdentifier, StringComparison.Ordinal);
        Assert.DoesNotContain("until that answer says", PublishedEnrolmentWords.Footnote, StringComparison.Ordinal);
    }

    [Fact]
    public void NCP2_NoPrintedCommandLinePageHasTheUnconditionalRunOrTheOldRemoveRule()
    {
        var pages = new[] { ProfileEnrolment.WhoamiLine(Held), ProfileEnrolment.Footnote(ProfileSurface.Command, Held, Directory1, Hex), ProfileEnrolment.DifferentIdentifier(Held, Directory1, Hex) };
        foreach (var page in pages)
        {
            Assert.Contains("Unless the Forum has already answered", page, StringComparison.Ordinal);
            Assert.DoesNotContain("until that answer says", page, StringComparison.Ordinal);
            Assert.DoesNotContain("only once the Forum's answer says", page, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("http://localhost:6141", "http://localhost:6141")]
    [InlineData("https://forum.test:443/", "https://forum.test")]
    public void NCP2_TheCommandOnEveryCommandLinePageCarriesTheProfilesRecordedForum(string recorded, string printed)
    {
        var profile = Held with { Forum = new Uri(recorded) };
        var command = $"curia enrol --agent 'b' --agent-id 'urn:curia:agent:a' --forum '{printed}'";

        Assert.Equal(Fill(PublishedEnrolmentWords.WhoamiLine, command, profile: profile), ProfileEnrolment.WhoamiLine(profile));
        Assert.Equal(Fill(PublishedEnrolmentWords.Footnote, command, profile: profile), ProfileEnrolment.Footnote(ProfileSurface.Command, profile, Directory1, Hex));
        Assert.Equal(Fill(PublishedEnrolmentWords.DifferentIdentifier, command, profile: profile), ProfileEnrolment.DifferentIdentifier(profile, Directory1, Hex));
        Assert.Contains($"--forum '{printed}'", ProfileEnrolment.WhoamiLine(profile), StringComparison.Ordinal);
    }

    [Fact]
    public void NCP2_AForumThatIsMoreThanAnOriginIsPrintedAsItsOriginAndNeverAsItIsWritten()
    {
        // Errata G146 (R11.167), replacing the premise that a Forum with a character a shell acts on (`!` in a path) leaves the command unprinted: only the origin is ever printed, so no path, user-info, query or fragment
        // reaches a page (a profile of an older client can still record one, and is read as its origin).
        var odd = Held with { Forum = new Uri("https://user:secret@forum.test/p!x?q#f") };
        var pages = new[] { ProfileEnrolment.WhoamiLine(odd), ProfileEnrolment.Footnote(ProfileSurface.Command, odd, Directory1, Hex), ProfileEnrolment.DifferentIdentifier(odd, Directory1, Hex) };

        foreach (var page in pages)
        {
            Assert.Contains("--forum 'https://forum.test'", page, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", page, StringComparison.Ordinal);
            Assert.DoesNotContain("p!x", page, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// NCP2, gate F6 (security read 2): a profile an older client made under a name that is not a plain name (<c>a+b</c>, a shell word, which <c>enrol</c> now refuses) is given no new-name command that <c>enrol</c> would refuse: the new-name form is the span
    /// <c>Command unprinted</c>, and (rulings on the live re-run) so is the continuation, since <c>enrol</c> refuses the name before it reads a profile. A name that begins with <c>-</c> (<c>-x</c>) is no shell word either: the control, green on the base.
    /// </summary>
    [Theory]
    [InlineData("a+b", null)]
    [InlineData("-x", null)]
    public void NCP2_ANewNameThatIsNotAPlainNameIsNeverPrintedAsACommand(string slug, string? continuation)
    {
        Assert.True(new ProfileStore(_root).Create(slug, "urn:curia:agent:x", "x-1", new Uri("https://forum.test/")).TryGetValue(out var created, out var createError), createError?.Type);
        created!.Dispose();
        Assert.True(new ProfileStore(_root).ReadProfile(slug).TryGetValue(out var legacy, out var readError), readError?.Title);
        Assert.True(ForumOrigin.TryParse("https://other.test", enrolment: true, out var typed, out _));
        var unprinted = PublishedEnrolmentWords.CommandUnprinted;
        var rerun = continuation ?? unprinted;

        var different = ProfileEnrolment.DifferentIdentifier(legacy!, Directory1, Hex);
        var footnote = ProfileEnrolment.Footnote(ProfileSurface.Command, legacy!, Directory1, Hex);
        var differs = ProfileEnrolment.ForumDiffers(legacy!, typed!, Hex);

        Assert.Equal(Fill(PublishedEnrolmentWords.DifferentIdentifier, rerun, profile: legacy, unprinted: unprinted), different);
        Assert.Equal(Fill(PublishedEnrolmentWords.Footnote, rerun, profile: legacy, unprinted: unprinted), footnote);
        Assert.Contains("To continue it at \"https://forum.test\", run " + rerun + ".", differs, StringComparison.Ordinal);
        Assert.Contains(PublishedEnrolmentWords.ForumDiffersNewName.Replace("<typed origin>", Literal("https://other.test"), StringComparison.Ordinal).Replace("<command>", unprinted, StringComparison.Ordinal), differs, StringComparison.Ordinal);
        Assert.DoesNotContain("-" + Hex + "'", different + footnote + differs, StringComparison.Ordinal);
    }

    [Fact]
    public void NCP2_TheSignerFlagFollowsTheForumFlagAndTheToolPageNamesNeitherForumNorCommand()
    {
        var held = Held with { Signer = "/opt/signer" };
        var line = ProfileEnrolment.WhoamiLine(held);
        Assert.Contains("--forum 'https://forum.test' --signer '<the command you gave>'", line, StringComparison.Ordinal);

        var tool = ProfileEnrolment.Footnote(ProfileSurface.Tool, held, null);
        Assert.DoesNotContain("--forum", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("curia enrol", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void NCP2_TheToolFootnoteHasNoRemovalInstructionAndNoPathWhateverDirectoryIsGiven()
    {
        const string Plant = "/plant/dir/agents/b";
        var tool = PublishedEnrolmentWords.FootnoteTool;
        Assert.DoesNotContain("remove", tool, StringComparison.OrdinalIgnoreCase);

        foreach (var directory in new[] { Plant, null })
        {
            var printed = ProfileEnrolment.Footnote(ProfileSurface.Tool, Held, directory);
            Assert.Equal(tool, printed);
            Assert.DoesNotContain("/plant/", printed, StringComparison.Ordinal);
            Assert.DoesNotContain("remove", printed, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void NCP2_TheCommandLineFootnoteNeedsADirectory() =>
        Assert.Throws<ArgumentNullException>(() => ProfileEnrolment.Footnote(ProfileSurface.Command, Held, null));

    [Fact]
    public void NCP2_NoPrintedPageSaysDoNotEnrolAgainDoNotRetryOrCannotGetAToken()
    {
        var held = Held with { Signer = "/opt/signer" };
        var printed = new List<string>();
        foreach (var profile in new[] { Held, held })
        {
            printed.Add(ProfileEnrolment.WhoamiLine(profile));
            printed.Add(ProfileEnrolment.AgentsMarker(profile.Slug));
            printed.Add(ProfileEnrolment.DifferentIdentifier(profile, Directory1));
            foreach (var surface in Enum.GetValues<ProfileSurface>()) printed.Add(ProfileEnrolment.Footnote(surface, profile, Directory1));
        }

        printed.Add(ProfileEnrolment.Help);

        foreach (var page in printed)
        {
            foreach (var phrase in new[] { "do not enrol again", "do not retry", "cannot get a token" })
                Assert.DoesNotContain(phrase, page, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- NCP2b: the continuation set is what the base answered --------------------------------

    private static readonly Uri ForumUri = new("https://forum.test/");

    /// <summary>The columns: all four request values match; the identifier differs; the Forum differs; the kid differs; the signer differs.</summary>
    private static bool[] Continues(AgentProfile profile, ProfileStore store)
    {
        bool Ask(string agentId, Uri forum, string? kid, string? signer) => Cli.Program.ContinuableProfile(store, profile.Slug, agentId, forum, kid, signer);

        return
        [
            Ask("urn:curia:agent:x", ForumUri, "x-1", null),
            Ask("urn:curia:agent:other", ForumUri, "x-1", null),
            Ask("urn:curia:agent:x", new Uri("http://other.test/"), "x-1", null),
            Ask("urn:curia:agent:x", ForumUri, "x-other", null),
            Ask("urn:curia:agent:x", ForumUri, "x-1", "/opt/signer"),
        ];
    }

    [Fact]
    public void NCP2b_TheContinuationSetOverTheSixShapesIsTheBases()
    {
        var store = new ProfileStore(_root);
        bool[] continuable = [true, false, false, false, false];
        bool[] never = [false, false, false, false, false];

        var table = new (string Shape, AgentProfile Profile, bool[] Expected)[]
        {
            ("fresh", Read("t-fresh", Head), continuable),
            ("empty enrolled_at", Read("t-empty", Head + ",\"enrolled_at\":\"\""), continuable),
            ("enrolled_at set", Read("t-set", Head + ",\"enrolled_at\":\"2026-12-18T00:00:00+00:00\""), never),
            ("one act", Read("t-act", Head + "," + Act), never),
            ("one retained key", Read("t-retained", Head + "," + Retained), never),
            ("one pending act", Read("t-pending", Head + "," + Pending), never),
        };

        foreach (var (shape, profile, expected) in table)
            Assert.True(expected.SequenceEqual(Continues(profile, store)), $"{shape}: expected {string.Join(',', expected)}, got {string.Join(',', Continues(profile, store))}");
    }
}
