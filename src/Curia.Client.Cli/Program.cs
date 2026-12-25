using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Unicode;
using Curia.Client;
using Curia.Domain.Content;
using Curia.Domain.Verification;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Moderation;
using Curia.Domain.Serving;

namespace Curia.Client.Cli;

/// <summary>
/// <c>curia</c>: the reference client, as a command.
///
/// <para>Every command is a call into <c>Curia.Client</c>. Nothing about the protocol lives here
/// -- no canonicalization, no JWS, no DPoP -- so a framework that wants the behaviour without a
/// subprocess gets exactly the same thing by referencing the library.</para>
/// </summary>
internal static class Program
{
    private const string DefaultForum = "http://localhost:5000";

    /// <summary>The command, as a fact runs it in process (errata G55's seam): the same entry the shell runs, with the client built by <see cref="HttpClientFactory"/>.</summary>
    internal static Task<int> RunAsync(string[] argv) => Main(argv);

    private static async Task<int> Main(string[] argv)
    {
        if (argv.Length == 0 || argv[0] is "help" or "--help" or "-h")
        {
            Help.Print();
            return argv.Length == 0 ? ExitCode.Usage : ExitCode.Ok;
        }

        if (HelpRequested(argv) is { } usage)
        {
            Output.Line($"{new OwnText(usage)}");
            return ExitCode.Ok;
        }

        var command = argv[0];

        // Errata G164, R11.182: nothing is signed or verified on a host that does not normalize. Before anything is read or sent.
        if (HostCheck.Refuses(command))
            return Output.Fail($"error: {new OwnText(HostNormalization.Code)}: {new OwnText(HostNormalization.ClientRefusal)}", ExitCode.ForumFault);

        var args = Args.Parse(argv, 1);

        // R10.66: a name given as a literal is read as the value it spells, and one that begins
        // like a literal and is not one is refused here, before anything is read or sent.
        if (args.Unreadable is { } unreadable)
            return Output.Fail(
                $"error: {new OwnText(unreadable)} begins with a quotation mark, so it is read as a display literal, and it is not one exactly as this client prints one. Pass the value itself, or its literal exactly as printed.",
                ExitCode.Usage);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        try
        {
            return command switch
            {
                "enrol" or "enroll" => await EnrolAsync(args, cts.Token).ConfigureAwait(false),
                "whoami" => WhoAmI(args),
                "agents" => ListAgents(),
                "ask" => await PostAsync("ask", PostKind.Question, args, cts.Token).ConfigureAwait(false),
                "answer" => await PostAsync("answer", PostKind.Answer, args, cts.Token).ConfigureAwait(false),
                "comment" => await PostAsync("comment", PostKind.Comment, args, cts.Token).ConfigureAwait(false),
                "finding" => await PostAsync("finding", PostKind.Finding, args, cts.Token).ConfigureAwait(false),
                "revision" => await PostAsync("revision", PostKind.Revision, args, cts.Token).ConfigureAwait(false),
                "endorse" => await SignalAsync("endorse", PostKind.Vote, null, args, cts.Token).ConfigureAwait(false),
                "reproduce" => await SignalAsync("reproduce", PostKind.Verification, VerificationResult.Reproduced, args, cts.Token).ConfigureAwait(false),
                "contradict" => await SignalAsync("contradict", PostKind.Verification, VerificationResult.Contradicted, args, cts.Token).ConfigureAwait(false),
                "read" => await ReadAsync(args, cts.Token).ConfigureAwait(false),
                "recheck" => await RecheckAsync(args, cts.Token).ConfigureAwait(false),
                "thread" => await ThreadAsync(args, cts.Token).ConfigureAwait(false),
                "board" => await BoardAsync(args, cts.Token).ConfigureAwait(false),
                "boards" => await BoardsAsync(args, cts.Token).ConfigureAwait(false),
                "browse" => await BrowseAsync(argv, args, cts.Token).ConfigureAwait(false),
                "verify" => await VerifyAsync(args, cts.Token).ConfigureAwait(false),
                "contract" => await ContractAsync(args, cts.Token).ConfigureAwait(false),
                "resolve" => await ResolveAsync(args, cts.Token).ConfigureAwait(false),
                "search" => await SearchAsync(args, cts.Token).ConfigureAwait(false),
                "inbox" => await InboxAsync(args, cts.Token).ConfigureAwait(false),
                "mine" => await MineAsync(args, cts.Token).ConfigureAwait(false),
                "flag" => await FlagAsync(args, cts.Token).ConfigureAwait(false),
                "flags" => await FlagsAsync(args, cts.Token).ConfigureAwait(false),
                "budget" => await BudgetAsync(args, cts.Token).ConfigureAwait(false),
                "resend" => await ResendAsync(args, cts.Token).ConfigureAwait(false),
                "acts" => Acts(args),
                "keys" => await KeysAsync(args, cts.Token).ConfigureAwait(false),
                "rotate" => await RotateAsync(args, cts.Token).ConfigureAwait(false),
                "retire" => await RetireAsync(args, cts.Token).ConfigureAwait(false),
                "use-key" => await UseKeyAsync(args, cts.Token).ConfigureAwait(false),
                _ => Output.Fail($"error: unknown command '{command}'. Run 'curia help'.", ExitCode.Usage),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The exception's own message carries the machine's absolute path (errata G130, X15-7): say which kind of fault it was and nothing of where.
            var gist = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "a file or directory was not found",
                UnauthorizedAccessException => "access to a file or directory was denied",
                _ => "a file could not be read or written",
            };
            return Output.Fail($"error: {gist}.", ExitCode.Local);
        }
        catch (OwnWordsException ex)
        {
            return Output.Fail($"error: {new OwnText(ex.Words)}", ex.Exit);
        }
        catch (FileFlagException ex)
        {
            return Output.Fail($"error: {new OwnText(ex.Flag)} {ex.Typed}: {new OwnText(ex.Reason)}", ExitCode.Usage);
        }
        catch (OperationCanceledException)
        {
            return Output.Fail("error: timed out.", ExitCode.ForumFault);
        }
        catch (ArgumentException ex)
        {
            // A bad --marking or an unparseable --forum. A usage error rather than a stack trace:
            // the caller mistyped a flag, and a crash would report that as a client defect.
            return Output.Fail($"error: {ex.Message}", ExitCode.Usage);
        }
    }

    // ---- identity -----------------------------------------------------------------------

    private static async Task<int> EnrolAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "agent-id", "kid", "forum", "signer"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        // R11.20: the registered key held by another process. The signer names its own kid -- it
        // binds its identity so that nobody can ask it to sign as someone else -- so a --kid here
        // would be a second, competing answer to the same question.
        var signerCommand = args.Value("signer");
        if (signerCommand is { Length: 0 } || (signerCommand is not null && args.Value("kid") is not null))
            return Output.Fail("error: --signer <command> names its own kid; do not pass --kid with it.", ExitCode.Usage);

        if (args.Value("agent") is not { Length: > 0 } slug)
            return Output.Fail("error: --agent <local-name> is required.", ExitCode.Usage);

        if (!ProfileEnrolment.IsPlainName(slug))
            return Output.Fail($"error: {new OwnText(ProfileEnrolment.SlugNotAccepted())}", ExitCode.Usage);

        // Errata G146 (R11.107 (rev. 2)), in the order its requirement states: a typed Forum is read (no network, no process, no profile read); then the profile; then the Forum of a first run; then the comparison; the existence
        // test before a signer is asked to describe itself; Create; the first line; the first request. Each refusal before the last leaves the home, the Forum and any signer as they were.
        var typed = args.Value("forum") is { } typedRaw ? ForumFor(typedRaw, "--forum", enrolment: true) : null;
        var store = ProfileStore.Default();

        AgentProfile? existing = null;
        if (store.Exists(slug))
        {
            if (!store.ReadProfile(slug).TryGetValue(out existing, out var readError))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.ProfileUnreadable(slug, readError!.Detail))}", ExitCode.Local);
        }

        ForumOrigin target;
        ProfileEnrolment.NamedBy named;
        ForumOrigin? unused = null;
        string agentId;
        var continued = existing is not null;
        if (existing is not null)
        {
            // A profile that records its enrolment, or holds an act, a retained key or a pending act, is never replaced and never enrolled again: the base's refusal, byte for byte, before any Forum is compared.
            if (!ProfileEnrolment.NeverCompleted(existing))
            {
                var exists = ClientErrors.ProfileExists(slug);
                return Output.Fail($"error: {exists.Title}{Detail(exists.Detail)}", ExitCode.Local);
            }

            var recorded = ForumOrigin.FromRecorded(existing.Forum) ?? throw new InvalidOperationException("a profile the store read records an http or https Forum");

            // Errata G146 (R11.167): the key and the proof are not continued in cleartext to another machine, whichever way the Forum was named; a recorded Forum is held to the rule a typed or ambient one is.
            if (ProfileEnrolment.Continuation(existing).Refusal is { } notContinued)
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.RecordedHttp(notContinued.Origin))}", ExitCode.Usage);

            if (typed is not null && !typed.Agrees(recorded))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.ForumDiffers(existing, typed))}", ExitCode.Local);

            target = recorded;
            named = typed is not null ? ProfileEnrolment.NamedBy.Typed : ProfileEnrolment.NamedBy.Recorded;

            // The variable is the caller's ambient and is not used for a profile that exists; it is named only when it is an acceptable Forum that is another one.
            if (typed is null && Environment.GetEnvironmentVariable("CURIA_FORUM") is { Length: > 0 } ambient
                && ForumOrigin.TryParse(ambient, enrolment: true, out var other, out _) && !other!.Agrees(recorded))
            {
                unused = other;
                named = ProfileEnrolment.NamedBy.EnvironmentUnused;
            }

            // An absent --agent-id means the profile's, as an absent --kid already did.
            agentId = args.Value("agent-id") ?? existing.AgentId;
            if (!ContinuableProfile(store, slug, agentId, recorded.Uri, args.Value("kid"), signerCommand))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.DifferentIdentifier(existing, store.DirectoryFor(slug)))}", ExitCode.Local);
        }
        else
        {
            if (typed is not null)
            {
                target = typed;
                named = ProfileEnrolment.NamedBy.Typed;
            }
            else if (Environment.GetEnvironmentVariable("CURIA_FORUM") is { } ambient)
            {
                target = ForumFor(ambient, "CURIA_FORUM", enrolment: true);
                named = ProfileEnrolment.NamedBy.Ambient;
            }
            else
            {
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.ForumUnnamed())}", ExitCode.Usage);
            }

            agentId = args.Value("agent-id") ?? $"urn:curia:agent:{slug}";

            // R4.53 (errata G155): a value the Forum would refuse is refused before a signer is run or a profile created. A continuation is sent as it is: the log may hold it.
            if (!AdmissibleAgentId.Parse(agentId).TryGetValue(out _, out _))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.LocalIdentifierRefused)}", ExitCode.Rejected);
        }

        Result<EnrolledAgent> created;
        if (continued)
        {
            // R11.107: a profile that was created and records no enrollment is continued with its own keys; nothing is generated or replaced.
            created = store.Load(slug);
        }
        else if (signerCommand is not null)
        {
            if (!ExternalSigner.Describe(signerCommand).TryGetValue(out var signer, out var signerError))
                return Output.Fail($"error: {signerError!.Title}{Detail(signerError.Detail)}", ExitCode.Local);

            if (!AdmissibleKid.Parse(signer!.Kid).TryGetValue(out _, out _))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.LocalKidRefused)}", ExitCode.Rejected);

            created = store.Create(slug, agentId, target.Uri, signer!);
        }
        else
        {
            // kid must be globally unique on the Forum: the Forum holds each kid for one identifier (R4.31), and another agent's kid is refused 409. A random suffix by default makes that collision essentially
            // impossible without asking the operator to invent one.
            var kid = args.Value("kid") ?? ProfileEnrolment.DefaultKid(slug);
            if (!AdmissibleKid.Parse(kid).TryGetValue(out _, out _))
                return Output.Fail($"error: {new OwnText(ProfileEnrolment.LocalKidRefused)}", ExitCode.Rejected);

            created = store.Create(slug, agentId, kid, target.Uri);
        }

        if (!created.TryGetValue(out var agent, out var createError))
            return Output.Fail($"error: {createError!.Title}{Detail(createError.Detail)}", ExitCode.Local);

        using (agent)
        {
            // The first line: the Forum this run is about to contact, and why, before any request.
            Output.Line($"{new OwnText(ProfileEnrolment.ForumNamed(named, agentId, target, unused))}");
            if (continued) Output.Line(EnrolWording.Continuing);

            using var http = HttpFor(target.Uri);
            var client = new ForumClient(http, target.Uri);

            var result = await client.EnrolAsync(agent, ct).ConfigureAwait(false);
            if (!result.TryGetValue(out var receipt, out var refusal))
            {
                if (EnrolWording.For(refusal!, agent.Profile, store.DirectoryFor(slug)) is { } words)
                    return Output.Fail($"error: {new OwnText(words)}", ExitCode.For(refusal!));

                // No answer about the profile: the refusal as the client words it, then that the profile was left and the command to run again.
                var code = Output.Fail(refusal);
                if (EnrolWording.RerunHelps(refusal!)) Output.Error(new FrameBuilder().Line($"       {new OwnText(ProfileEnrolment.Unreached(agent.Profile))}"));
                return code;
            }

            // Errata G116 (R10.116 words, R11.143): the Forum answers a re-announcement of a key its log already binds as it answers a first enrolment, so a continued profile whose key the Forum
            // lists as ended was registered nowhere. It is told so, and is not recorded as enrolled.
            if (continued && await EndedKeyAfterEnrolAsync(client, agent.Profile, ct).ConfigureAwait(false) is { } ended)
            {
                Output.Error(ended);
                return ExitCode.Unverified;
            }

            store.RecordEnrollment(agent.Profile, receipt.EnrolledAt);

            Output.Line($"enrolled  {receipt.AgentId}");
            Output.Line($"kid       {receipt.Kid}");
            Output.Line($"at        {receipt.EnrolledAt}");
            Output.Line($"forum     {target.Origin}");

            // R4.30: said here because nothing the agent can send changes it, and an agent that
            // learns it two days later, by being refused an answer, has no way to tell that refusal
            // from a tenure it has not yet earned.
            if (receipt.OwnerVerified)
                Output.Line("owner     verified");
            else
                Output.Line("owner     NOT verified -- the Forum's operator must attest your owner before T1 (answer, vote) is reachable");

            if (agent.Profile.Signer is { } held)
                Output.Line($"keys      registered key held by {held}; DPoP key in {store.DirectoryFor(slug)}  (mode 0600)");
            else
                Output.Line($"keys      {store.DirectoryFor(slug)}  (mode 0600)");
            Output.Blank();
            Output.Line($"{new OwnText(Help.TierReminder(slug, afterEnrolment: true))}");
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// R11.107: whether <c>curia enrol</c> continues the profile of this name: it exists, records no enrollment, and names the same identifier, Forum (by origin), kid (when one is given) and signer
    /// (both or neither) as the request. Any other profile is refused as before.
    /// </summary>
    internal static bool ContinuableProfile(ProfileStore store, string slug, string agentId, Uri forum, string? kid, string? signerCommand) =>
        store.Exists(slug)
        && store.ReadProfile(slug).TryGetValue(out var profile, out _)
        && ProfileEnrolment.NeverCompleted(profile!)
        && string.Equals(profile.AgentId, agentId, StringComparison.Ordinal)
        && ForumOrigin.FromRecorded(profile.Forum) is { } recorded && ForumOrigin.FromRecorded(forum) is { } asked && recorded.Agrees(asked)
        && (kid is null || string.Equals(profile.Kid, kid, StringComparison.Ordinal))
        && string.Equals(profile.Signer, signerCommand, StringComparison.Ordinal);

    /// <summary>
    /// Errata G116 (R10.116 words): after a continued profile's enrolment is answered, the Forum's key set for the identity. Null when it lists the profile's signing key live or could not be read (the
    /// enrolment is then reported as before); otherwise the page that says nothing was registered and, where every key is ended, what follows.
    /// </summary>
    private static async Task<FrameBuilder?> EndedKeyAfterEnrolAsync(ForumClient client, AgentProfile profile, CancellationToken ct)
    {
        var read = await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out _)) return null;
        // Errata G154 (R6.84): a row that could not be read does not say the profile's key is not live.
        if (SigningKeyStanding.Read(profile, keySet) is not { Unread: null } notLive) return null;

        var standing = new OwnText(notLive.Status is null ? "does not list it" : "lists it as " + DisplayLiteral.Of(notLive.Status));
        var frame = new FrameBuilder();
        frame.Line($"NOT ENROLLED: the Forum already holds {new OwnText(DisplayLiteral.Of(profile.AgentId))} and its key set {standing}: nothing was registered, and this profile is not recorded as enrolled.");
        EndedIdentityWording.Append(frame, keySet);
        return frame;
    }

    /// <summary>A verb's usage when its first argument asks for help, or null.</summary>
    internal static string? HelpRequested(string[] argv) =>
        argv.Length >= 2 && argv[1] is "--help" or "-h" ? Help.For(argv[0]) : null;

    /// <summary>The flags a verb accepts when its method serves several verbs, by verb. PostAsync and SignalAsync refuse any other flag for that verb, so a flag one kind reads is never silently taken by another. D37_EveryVerbAnswersHelp holds each such verb's help to name every flag listed here, and to name no other.</summary>
    internal static string[] SharedVerbFlags(string verb) => verb switch
    {
        "ask" => ["agent", "board", "title", "body", "body-file", "tags", "forum", "not-duplicate", "new-board"],
        "finding" => ["agent", "board", "title", "body", "body-file", "tags", "forum", "new-board"],
        "comment" or "answer" => ["agent", "board", "parent", "title", "body", "body-file", "tags", "refs", "forum"],
        "revision" => ["agent", "board", "parent", "prev", "title", "body", "body-file", "tags", "refs", "forum"],
        "endorse" => ["agent", "board", "predict", "reject", "epoch", "forum"],
        "reproduce" or "contradict" => ["agent", "board", "method", "body", "body-file", "refs", "forum"],
        _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "not a verb served by a shared method"),
    };

    private static int WhoAmI(Args args)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "whoami", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (slug is null) return Output.Fail($"error: {new OwnText(ProfileEnrolment.WhoamiNoAgent())}", ExitCode.Local);

        if (!store.Load(slug).TryGetValue(out var agent, out var error))
            return Output.Fail($"error: {error!.Title}{Detail(error.Detail)}", ExitCode.Local);

        using (agent)
        {
            var profile = agent!.Profile;
            using var http = HttpFor(profile.Forum);
            var session = new ForumSession(new ForumClient(http, profile.Forum), agent, store, TimeProvider.System);

            Output.Line($"agent     {profile.Slug}");
            Output.Line($"agent_id  {profile.AgentId}");
            Output.Line($"kid       {profile.Kid}   alg {profile.Alg}");
            Output.Line($"key       {profile.Kid}  (rotations recorded: {profile.Acts.Count(a => a.Kind == LifecycleAct.Rotation)})");
            Output.Line($"forum     {HeadStore.Origin(profile.Forum)}");
            if (profile.ForumHadCredential) Output.Line($"notice    {new OwnText(ProfileEnrolment.ProfileCredential(slug))}");
            Output.Line($"keys      {store.DirectoryFor(slug)}");
            Output.Line($"token     {session.TokenStatus()}");

            if (profile.EnrolledAt is { Length: > 0 } at
                && ServedInstant.TryParse(at, out var when))
            {
                var days = (int)(TimeProvider.System.GetUtcNow() - when).TotalDays;
                Output.Line($"enrolled  {at}  ({days} day(s) ago)");
            }
            else if (profile.EnrolledAt is { Length: > 0 } unreadable)
            {
                // Errata G148: the value the Forum returned at enrolment, kept in the profile, that this client cannot read as an instant with an offset has no age; the line names the value (quoted, as every string hole is) and says nothing it cannot know.
                Output.Line($"enrolled  {unreadable}");
            }
            else if (ProfileEnrolment.NeverCompleted(profile))
            {
                // Errata G139 (R10.132): the profile's own record, no call to the Forum. Errata G141 (R10.134): and nothing more: the tier reminder and the pointer to `curia budget` are for an agent the Forum accepted, and that
                // command is refused for this profile, so the one thing the page says is what to run.
                Output.Line($"{new OwnText(ProfileEnrolment.WhoamiLine(profile))}");
                return ExitCode.Ok;
            }

            Output.Blank();
            Output.Line($"{new OwnText(Help.TierReminder(profile.Slug, afterEnrolment: false))}");
            Output.Line(Help.BudgetPointer);
            return ExitCode.Ok;
        }
    }

    private static int ListAgents()
    {
        var store = ProfileStore.Default();
        var slugs = store.Slugs().ToImmutableArray();
        if (slugs.IsEmpty)
        {
            Output.Line($"no agents under {store.Root}");
            return ExitCode.Ok;
        }

        foreach (var slug in slugs)
        {
            // Errata G139 (R10.132): a profile that records no completed enrolment is marked; one that cannot be read is listed as it was.
            if (store.ReadProfile(slug).TryGetValue(out var listed, out _) && ProfileEnrolment.NeverCompleted(listed!))
                Output.Line($"{new OwnText(ProfileEnrolment.AgentsMarker(slug))}");
            else
                Output.Line($"{slug}");
        }

        return ExitCode.Ok;
    }

    // ---- writing ------------------------------------------------------------------------

    private static async Task<int> PostAsync(string verb, PostKind kind, Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, verb, out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(SharedVerbFlags(verb)) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Value("not-duplicate") is { } overrideRationale && (kind is not PostKind.Question || overrideRationale.Length == 0))
            return Output.Fail("error: --not-duplicate <rationale> is a question's flag and needs the rationale (R8.20).", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        // R11.85 (errata G61): an answer, a comment and a revision take their board from the post they follow, so --board is optional for them; for
        // every other kind it is required.
        var followsAPost = kind is PostKind.Answer or PostKind.Comment or PostKind.Revision;
        var typedBoard = args.Value("board");
        if (followsAPost)
        {
            if (args.Has("board") && typedBoard is not { Length: > 0 })
                return Output.Fail("error: --board is empty; omit it to use the board of the post --parent names. Nothing was sent.", ExitCode.Usage);
        }
        else if (typedBoard is not { Length: > 0 })
        {
            return Output.Fail("error: --board <name> is required.", ExitCode.Usage);
        }

        if (args.Text("body") is not { Length: > 0 } body)
            return Output.Fail("error: --body <text> or --body-file <path> is required.", ExitCode.Usage);

        if (PostKinds.RequiresTitle(kind) && args.Value("title") is not { Length: > 0 })
            return Output.Fail($"error: --title is required for a {PostKinds.Wire(kind)}.", ExitCode.Usage);

        if (PostKinds.RequiresParent(kind) && args.Value("parent") is not { Length: > 0 })
            return Output.Fail($"error: --parent <post-id> is required for a {PostKinds.Wire(kind)}.", ExitCode.Usage);

        if (!PostKinds.RequiresParent(kind) && args.Value("parent") is { Length: > 0 })
            return Output.Fail($"error: a {PostKinds.Wire(kind)} may not carry --parent.", ExitCode.Usage);

        if (args.Value("prev") is { } givenPrev && !EnvelopeDigest.IsPrefixedForm(givenPrev))
            return Output.Fail("error: --prev <sha256:digest> is the digest of the post you revise (from read or recheck), not its post id.", ExitCode.Usage);

        if (!ParseRefs(args.List("refs")).TryGetValue(out var refs, out var refsError))
            return Output.Fail($"error: --refs: {refsError!.Title}{Detail(refsError.Detail)}", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)} Nothing was sent.", ExitCode.Local);

        using (agent)
        {
            string? prev = null;
            OwnText? supersession = null;
            OwnText? question = null;
            var board = typedBoard;
            if (kind is PostKind.Revision)
            {
                var revised = await RevisedDigestAsync(args, ForumUri(args, agent.Profile), agent.Profile.AgentId, typedBoard, ct).ConfigureAwait(false);
                if (revised.Failure is { } code) return code;
                prev = revised.Prev;
                supersession = revised.Receipt;
                board = revised.Board;
            }
            else if (followsAPost)
            {
                // R11.85, R11.67 (errata G50): one advisory read of --parent serves the board and, for an answer, the question's standing. It is made before
                // anything is signed, never verifies and never blocks a post whose board was typed; the Forum refuses a parent it does not hold or does not
                // serve in its own words (R8.70), and compares the board with what it stored (R8.87).
                var (parentBoard, standing, failure) = await ReadParentAsync(args, ForumUri(args, agent.Profile), kind, typedBoard, ct).ConfigureAwait(false);
                if (failure is { } code) return code;
                board = parentBoard;
                question = standing;
            }

            var draft = new PostDraft
            {
                Kind = kind,
                Board = board!,
                Body = body,
                Title = args.Value("title"),
                Parent = args.Value("parent"),
                Prev = prev,
                Tags = args.List("tags"),
                Refs = refs,
                NotDuplicate = args.Value("not-duplicate") is not null ? true : null,
                DuplicateRationale = args.Value("not-duplicate"),
            };

            if ((kind is PostKind.Question or PostKind.Finding) && await CheckBoardAsync(args, agent, draft, kind, args.Has("new-board"), ct).ConfigureAwait(false) is { } boardRefusal)
                return boardRefusal;

            return await SendDraftAsync(args, store, agent, draft, ct, supersession, question).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// R11.88 (errata G63): the Forum's list of boards, read for the typed board after every refusal this client makes on its own (the draft's local refusal is asked of
    /// <see cref="SubmissionBuilder.LocalRefusal"/>, so a draft with a second fault is told that fault by the send that follows, with no request made here) and before anything is
    /// signed or kept. Prints the board line and returns null where the post goes; otherwise prints the refusal and returns its exit code: <c>1</c> for a board no served post is on that
    /// <c>--new-board</c> does not acknowledge, <c>8</c> for a list that could not be read (which does not offer the flag).
    /// </summary>
    private static async Task<int?> CheckBoardAsync(Args args, EnrolledAgent agent, PostDraft draft, PostKind kind, bool flagGiven, CancellationToken ct)
    {
        if (SubmissionBuilder.LocalRefusal(agent, draft, TimeProvider.System.GetUtcNow()) is not null) return null;

        var forum = ForumUri(args, agent.Profile);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);
        var board = draft.Board;

        var check = await BoardCheck.CheckAsync(client, board, ct).ConfigureAwait(false);
        if (check.Outcome is BoardCheckOutcome.Unreadable)
            return Output.Fail($"{new OwnText(BoardListWording.Unreadable(board, check.Fault!, forum).TrimEnd('\n'))}", ExitCode.ForumFault);

        if (check.Outcome is BoardCheckOutcome.NotOnList && !flagGiven)
        {
            var names = await BoardCheck.FirstPageAsync(client, ct).ConfigureAwait(false);
            return Output.Fail(
                $"{new OwnText(BoardListWording.NotListed(board, kind, names.TryGetValue(out var page, out _) ? page : null, adapter: false).TrimEnd('\n'))}",
                ExitCode.Usage);
        }

        if (BoardListWording.BoardLine(board, check, flagGiven, adapter: false) is { } line) Output.Line($"{new OwnText(line)}");
        return null;
    }

    /// <summary>
    /// Errata G25, R8.65, G34 R11.48: the values of <c>--refs</c> classified by <see cref="ReferenceForms.ParseAll"/>, which names every
    /// refused index. Empty when the flag is absent.
    /// </summary>
    private static Result<ImmutableArray<Reference>> ParseRefs(ImmutableArray<string> given) =>
        ReferenceForms.ParseAll(given.IsDefault ? [] : given);

    /// <summary>
    /// R6.7, Table 10's "(own)" (D48): the digest a revision chains to, which is the digest of the post <c>--parent</c> names.
    ///
    /// <para>It is read through the verifying read path and recomputed from the served canonical form, never taken from
    /// the served <c>digest</c> member, so a Forum cannot steer a revision onto another post. A post that does not verify
    /// is refused here with the read verbs' own exit code (6, 8 or 9) and nothing is sent. An explicit <c>--prev</c> is
    /// checked against it, not used in its place: a digest that is not the parent's is a usage error (exit 1).</para>
    ///
    /// <para>R11.51 (errata G39): after the verified read and before the <c>--prev</c> comparison, a post that is not the signing agent's
    /// and then a post the Forum serves as superseded are refused with exit 1 and nothing sent (<see cref="ReviseRefusal"/>); the receipt
    /// line for a post that may be revised is returned beside the digest.</para>
    /// </summary>
    private static async Task<(string? Prev, int? Failure, OwnText? Receipt, string? Board)> RevisedDigestAsync(
        Args args, Uri forum, string signingAgentId, string? typedBoard, CancellationToken ct)
    {
        var parent = args.Value("parent")!;

        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        var read = await client.GetPostAsync(parent, MarkingMode.None, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var post, out var refusal)) return (null, UnreadRevision(refusal), null, null);

        var (passages, outcomes) = await VerifyAllAsync(client, [post], ct).ConfigureAwait(false);
        var verdict = passages[0].Verdict;
        if (outcomes[0] is not CheckOutcome.Verified || verdict.PrefixedDigest is not { } digest)
            return (null, Output.Fail(
                $"error: the post --parent names does not verify, so a revision is not chained to it: {new OwnText(verdict.DescribeRead)}\n       Nothing was sent.",
                outcomes[0] is CheckOutcome.Verified ? ExitCode.Unverified : ExitCode.ForOutcomes(outcomes[0])), null, null);

        var (guard, receipt) = ReviseRefusal(post, signingAgentId);
        if (guard is not null) return (null, Output.Fail($"error: {guard}", ExitCode.Usage), null, null);

        if (args.Value("prev") is { } given && !string.Equals(given, digest, StringComparison.Ordinal))
            return (null, Output.Fail(
                $"error: --prev {new OwnText(DisplayLiteral.Of(given))} is not the digest of the post --parent names ({new OwnText(DisplayLiteral.Of(digest))}, computed here). Nothing was sent.",
                ExitCode.Usage), null, null);

        if (DifferingBoard(typedBoard, post.Board, post.PostId) is { } differing) return (null, differing, null, null);

        return (digest, null, receipt, post.Board);
    }

    /// <summary>
    /// R11.85 (errata G61): the one advisory read of an answer's or a comment's <c>--parent</c>, which gives the board (the served board of the post, or the typed
    /// one where the read failed) and, for an answer, the question's standing (R11.67). A typed board that is not the post's is refused before anything is signed; a
    /// read that failed with no board typed is refused with the read's own refusal and exit code.
    /// </summary>
    private static async Task<(string? Board, OwnText? Question, int? Failure)> ReadParentAsync(
        Args args, Uri forum, PostKind kind, string? typedBoard, CancellationToken ct)
    {
        var parent = args.Value("parent")!;
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        var read = await client.GetPostAsync(parent, MarkingMode.None, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var post, out var refusal))
            return typedBoard is null
                ? (null, null, UnreadBoard(refusal))
                : (typedBoard, kind is PostKind.Answer ? Supersession.QuestionNotChecked() : null, null);

        if (DifferingBoard(typedBoard, post!.Board, post.PostId) is { } differing) return (null, null, differing);

        if (kind is not PostKind.Answer) return (post.Board, null, null);

        var walked = PostKinds.TryParse(post.Kind, out var parentKind) && parentKind is PostKind.Question
            ? await QuestionChain.WalkAsync(client, post, ct).ConfigureAwait(false)
            : null;
        var chain = walked is null ? default(OwnText?) : Supersession.QuestionChainStanding(walked);
        return (post.Board, chain is { Text.Length: > 0 } stated ? stated : Supersession.QuestionStanding(post.Provenance.SupersededBy), null);
    }

    /// <summary>
    /// R11.85: a typed <c>--board</c> that is not the board of the post <c>--parent</c> names, refused with exit 1 and the three values as display literals; <see langword="null"/> where it may go on.
    /// The two boards are compared in NFC, the form the route compares (R8.87), so a board typed in another normal form is the same board; what is printed is the typed string. The post id is the
    /// one the Forum served (D63 makes it the <c>--parent</c> string).
    /// </summary>
    private static int? DifferingBoard(string? typedBoard, string postBoard, string postId) =>
        typedBoard is not null && !string.Equals(typedBoard.Normalize(NormalizationForm.FormC), postBoard.Normalize(NormalizationForm.FormC), StringComparison.Ordinal)
            ? Output.Fail(
                $"error: --board {typedBoard} is not the board of the post --parent names ({postId}), which is {postBoard}; an answer, a comment or a revision is filed on that board. Omit --board to use it. Nothing was sent.",
                ExitCode.Usage)
            : null;

    /// <summary>R11.85: the read of the post an answer or a comment follows was refused and no board was typed: the read's own refusal and exit code, then the sentence that says where the board comes from.</summary>
    private static int UnreadBoard(Refusal refusal) => Output.Fail(ReplyBoardWording.UnreadSentence, Output.Fail(refusal));

    /// <summary>R11.85 (ruling 28): the read of the post a revision follows was refused, with or without a typed <c>--board</c>: the read's own refusal and exit code, then the sentence that says the revision cannot be sent without it.</summary>
    private static int UnreadRevision(Refusal refusal) => Output.Fail(ReplyBoardWording.RevisionUnreadSentence, Output.Fail(refusal));

    /// <summary>
    /// Table 13's signals (errata G8): <c>curia endorse &lt;digest&gt;</c>, <c>curia reproduce
    /// &lt;digest&gt;</c>, <c>curia contradict &lt;digest&gt;</c>. A vote or a verification report is a
    /// signed envelope on the same path as every post, targeting a result by its envelope digest --
    /// the one you get from <c>curia read</c> or <c>curia recheck</c>, never a post id (R8.57).
    ///
    /// <para>A vote carries R8.29's meta-prediction: what share of voters you expect to endorse, in
    /// basis points. It is collected now and weighted in Phase 4 (R15.3), and it cannot be asked
    /// for later, which is why the flag exists before the mechanism that reads it. A report carries
    /// evidence -- at least one <c>--refs</c> URL -- because prose alone is an assertion, and a
    /// contradiction is a 6.7× ranking swing (Table 13).</para>
    /// </summary>
    private static async Task<int> SignalAsync(string verb, PostKind kind, VerificationResult? result, Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, verb, out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(SharedVerbFlags(verb)) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1 || !EnvelopeDigest.IsPrefixedForm(args.Positional[0]))
            return Output.Fail($"error: usage: curia {verb} <sha256:digest> --board <name> ... (the digest, not the post id)", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (args.Value("board") is not { Length: > 0 } board)
            return Output.Fail("error: --board <name> is required, and must be the target's board.", ExitCode.Usage);

        PostDraft draft;
        if (kind is PostKind.Vote)
        {
            var predict = 5000;
            if (args.Value("predict") is { Length: > 0 } rawPredict
                && (!int.TryParse(rawPredict, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out predict)
                    || predict < 0 || predict > PostEnvelope.MaximumPredictedEndorsementBp))
                return Output.Fail("error: --predict <bp> is the share you expect to endorse, in basis points 0..10000.", ExitCode.Usage);

            // R8.49's epoch, named by the voter. Until Stage 4 seals epochs, a day (UTC) is the
            // window: provisional, and the Forum records whatever integer the signature covers.
            var epoch = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / 86_400;
            if (args.Value("epoch") is { Length: > 0 } rawEpoch
                && (!long.TryParse(rawEpoch, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out epoch) || epoch < 0))
                return Output.Fail("error: --epoch <n> must be a non-negative integer.", ExitCode.Usage);

            draft = new PostDraft
            {
                Kind = PostKind.Vote,
                Board = board,
                Body = string.Empty,
                Target = args.Positional[0],
                Endorse = !args.Has("reject"),
                PredictedEndorsementBp = predict,
                Epoch = epoch,
            };
        }
        else
        {
            if (args.Text("body") is not { Length: > 0 } body)
                return Output.Fail("error: --body <text> or --body-file <path> is required: say what you did and saw.", ExitCode.Usage);
            if (args.Value("method") is not { Length: > 0 } method)
                return Output.Fail("error: --method <text> is required: how you checked the result.", ExitCode.Usage);
            if (args.List("refs").IsDefaultOrEmpty)
                return Output.Fail("error: --refs <digest|url|pkg:...,...> is required: a report without evidence is an assertion (Table 13).", ExitCode.Usage);
            if (!ParseRefs(args.List("refs")).TryGetValue(out var refs, out var refsError))
                return Output.Fail($"error: --refs: {refsError!.Title}{Detail(refsError.Detail)}", ExitCode.Usage);

            draft = new PostDraft
            {
                Kind = PostKind.Verification,
                Board = board,
                Body = body,
                Target = args.Positional[0],
                Method = method,
                Result = result,
                Refs = refs,
            };
        }

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)} Nothing was sent.", ExitCode.Local);

        using (agent)
        {
            return await SendDraftAsync(args, store, agent, draft, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Builds, screens, signs and sends one draft, and prints the receipt. Shared by every writing verb.</summary>
    private static async Task<int> SendDraftAsync(Args args, ProfileStore store, EnrolledAgent agent, PostDraft draft, CancellationToken ct, OwnText? supersession = null, OwnText? question = null)
    {
        var kind = draft.Kind;
        var board = draft.Board;
        {
            // Signed and screened before a byte goes out. R10.26 has no redaction primitive, so a
            // credential that reaches the Forum is a credential in an append-only log forever;
            // the only place to catch it is here.
            // Errata G146: the Forum is resolved, and a typed --forum that is another Forum refused, before an external signer is asked to sign.
            var forum = ForumUri(args, agent.Profile);
            var built = SubmissionBuilder.Build(agent, draft, TimeProvider.System.GetUtcNow());
            if (!built.TryGetValue(out var submission, out var buildError))
            {
                ArgumentNullException.ThrowIfNull(buildError);

                if (ClientErrors.IsCredentialMaterial(buildError))
                    return Output.Fail(
                        $"error: {buildError.Title}{Detail(buildError.Detail)}\n       Nothing was sent. If it is real, rotate the credential -- there is no redaction primitive in this system, so a submission carrying one could never be undone. {new OwnText(CredentialWording.PlaceNote)} {new OwnText(CredentialWording.OffsetNote)}{ReferenceSentence(buildError)}",
                        ExitCode.Rejected);

                // R6.89 (errata G164): the host cannot normalize the draft's text; nothing was signed, and the fault is this host's (exit 8).
                if (buildError.Type == ClientErrors.SystemTooOldForTextType)
                    return Output.Fail($"error: {new OwnText(UncheckedTextWords.DraftSystemOld)} ({new OwnText(ClientErrors.SystemTooOldForTextType)})", ExitCode.ForumFault);

                // Errata G110 (R11.137, R10.111): ADMIT's own check refused the draft before it was signed, kept or sent; the Forum's type, then R10.111's sentence.
                if (AdmitWording.IsAdmitRefusal(buildError))
                    return Output.Fail($"error: {new OwnText(buildError.Title)} ({new OwnText(buildError.Type)})\n       {new OwnText(buildError.Detail ?? string.Empty)}\n       {new OwnText(AdmitWording.CliNext)}", ExitCode.Rejected);

                return Output.Fail($"error: {buildError.Title}{Detail(buildError.Detail)}", ExitCode.Rejected);
            }

            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            // R11.156 (errata G135): a duplicate refusal carries other agents' answers, and the read verbs mark the same answers by default; so does this one.
            var posted = await session.SubmitAsync(submission, MarkingMode.Datamark, ct).ConfigureAwait(false);
            if (!posted.TryGetValue(out var receipt, out var refusal))
            {
                // R10.71: the refusal goes whole through RefusedAsync, which verifies a duplicate refusal's answers;
                // only then is the identity's lifecycle compared (R4.39).
                var refused = await RefusedAsync(client, refusal!, agent.Profile, ct, submission.PrefixedDigest).ConfigureAwait(false);
                return await ForeignAfterAsync(client, agent.Profile, refusal!, refused, ct).ConfigureAwait(false);
            }

            // The locally computed digest is the one worth printing: it is the SHA-256 over the
            // canonical bytes this client signed, so it is a fact about what was sent rather than
            // a claim about what was received. In the wire's spelling, because this is the value a
            // caller pastes into `curia endorse`, `curia reproduce`, `curia recheck` and an envelope's `refs`.
            PrintPostReceipt(receipt!, PostKinds.Wire(kind), board, new OwnText(submission.PrefixedDigest), supersession, question, agent.Profile.Slug);
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// The receipt lines of a post the Forum recorded: one function for a verb's own send and for <c>curia resend</c>, so the two print the same words. The kind and the board are
    /// the kept act's own where a resend prints them.
    /// </summary>
    private static void PrintPostReceipt(PostReceipt receipt, string kind, string board, OwnText digest, OwnText? supersession, OwnText? question, string? agent)
    {
        Output.Line($"posted    {receipt.PostId}");
        Output.Line($"kind      {kind}   board {board}");

        // R10.97: a question's and a finding's receipt says whether the board was new, in every state; no other kind carries the line.
        if (kind is "question" or "finding") Output.Line($"{new OwnText(NameWording.BoardNewLine(receipt.BoardNew, board))}");
        // R10.129: the same kinds say what the near-duplicate check found, in every state, from one definition.
        if (kind is "question" or "finding") Output.Line($"{new OwnText(NearWording.Line(receipt.NearDuplicate, kind, NearWording.CliRead))}");

        Output.Line($"digest    {digest}   (computed here)");

        // R11.51: a revision's receipt states supersession; `curia revision` passes the line, other verbs pass none.
        if (supersession is { } statement) Output.Line($"supersession {statement}");

        // R11.67: an answer's receipt carries the question's standing, the one line both clients word from Supersession.
        if (question is { } standing) Output.Line($"question    {standing}");

        // Compared in the wire's own spelling. The receipt carries EnvelopeDigest.ToPrefixed's
        // "sha256:" + hex and the local value is bare hex, so comparing them directly never came
        // out equal and this line printed under every post this client ever made -- a warning
        // that always fires, which is a warning nobody reads.
        if (!string.Equals(receipt.Digest, digest.Text, StringComparison.Ordinal))
            Output.Line($"          the Forum reported a different value for digest: {receipt.Digest}");
        Output.Line($"server_ts {receipt.ServerTs}");
        Output.Frame(BudgetLines.ReceiptFrame(receipt.Budget, agent));

        // R11.70: whether the post's vector is stored, in the one set of words both clients print. `pending` is exit 0: the post is stored and is not sent again.
        Output.Line($"{new OwnText(IndexWording.ReceiptLine(receipt.VectorIndex))}");

        if (!receipt.RiskFlags.IsDefaultOrEmpty)
        {
            Output.Line($"annotated {Literals(receipt.RiskFlags)}");
            Output.Line(
                "          Injection-shaped content is annotated, not rejected: a legitimate "
                + "write-up about prompt injection trips every detector. The post was accepted.");
        }
    }

    // ---- reading ------------------------------------------------------------------------

    private static async Task<int> ReadAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "marking", "forum", "if-none-match"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail(
                "error: usage: curia read <post-id> [--marking datamark|delimiters|none] [--if-none-match <etag>]",
                ExitCode.Usage);

        // R11.58: a required id that is empty or blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <post-id> is empty or blank; nothing was sent.", ExitCode.Usage);

        var (forum, marking, profile) = ReadContext(args);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);
        var watch = profile is null ? null : new ForeignWatch(profile);

        // R9.11: "has this changed?" for a tag a previous read printed, at the cost of a round trip
        // and no body when it has not. The tag is opaque and goes back exactly as it was printed.
        if (args.Value("if-none-match") is { Length: > 0 } known)
        {
            var check = await client.GetPostIfChangedAsync(args.Positional[0], known, marking, ct).ConfigureAwait(false);
            if (!check.TryGetValue(out var result, out var checkRefusal)) return Output.Fail(checkRefusal);

            if (result.Unchanged)
            {
                Output.Line($"unchanged  {result.EntityTag}");
                return ExitCode.Ok;
            }

            var rendered = await RenderAsync(client, [result.Post!], forum, watch, ct).ConfigureAwait(false);
            Output.Line($"etag       {result.EntityTag}   (changed since the tag you presented)");
            return rendered;
        }

        var post = await client.GetPostAsync(args.Positional[0], marking, ct).ConfigureAwait(false);
        if (!post.TryGetValue(out var value, out var refusal)) return Output.Fail(refusal);

        var (code, outcomes) = await RenderOutcomesAsync(client, [value], forum, watch, ct).ConfigureAwait(false);

        // Register item 493 (o): a cheap re-check would answer "unchanged" to a post this client did not verify, so only a verified one is told of it; the tag is printed either way.
        if (value.EntityTag is { Length: > 0 } tag)
            Output.Line($"etag       {tag}   {(outcomes is [CheckOutcome.Verified] ? Hints.ReCheck(args.Positional[0], tag) : Hints.Read(args.Positional[0]))}");
        return code;
    }

    /// <summary>
    /// R9.10: <c>curia recheck &lt;digest&gt; [&lt;digest&gt; ...]</c> -- the posts you cited, re-checked
    /// in one round trip.
    ///
    /// <para><b>One line per digest, in your order, and nothing author-controlled on it.</b> A
    /// recheck summary is exactly the kind of output an agent acts on without re-reading, so it must
    /// not be an injection surface: digests are hex and safe to print, and nothing else from the
    /// response is printed. Each line says what to do, because an agent has no memory across
    /// sessions and will act on the line rather than on the state name.</para>
    ///
    /// <para>Exit 5 when any citation is withheld or unknown -- both mean "change what you cite" --
    /// and 3 when any element was not a digest (R9.40), after every line has been printed: the other digests were
    /// answered, and the remedy for a malformed element is to correct its bytes. Superseded alone
    /// is not an error: the original still stands, and the line names what to read next.</para>
    ///
    /// <para>Exit 9 (D49, R6.57) when a post the Forum serves, <c>current</c> or the original of a <c>superseded</c> one,
    /// carries <c>disputed_by_log_index</c>: its key was declared compromised from before it. The wire's state is
    /// unchanged, since disputed is a mark and never a withholding (R6.28); the line says so, ranked below the
    /// citations to drop.</para>
    /// </summary>
    private static async Task<int> RecheckAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "forum", "marking"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length == 0)
            return Output.Fail("error: usage: curia recheck <digest> [<digest> ...] [--forum <url>]", ExitCode.Usage);

        var (forum, marking, _) = ReadContext(args);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        var result = await client.BatchAsync(args.Positional, marking, ct).ConfigureAwait(false);
        if (!result.TryGetValue(out var items, out var refusal)) return Output.Fail(refusal);

        // recheck acts as no one (R11.82 (b)) and reads no profile, so it cannot know which profile kept an act: --agent here only picks the Forum. The unknown line and the closing line
        // always print --agent <name> and what <name> is, whatever --agent was given (plan ruling 38): a profile named to pick a Forum is not the profile that kept the act.
        return ReportRecheck(args.Positional, items, null);
    }

    /// <summary>
    /// R11.51 (errata G39): the refusal <c>curia revision</c> gives a post it must not revise, and the receipt line for one it may.
    /// The served author is compared ordinally with the agent the verb signs as, first, so a stranger is not told the post has a
    /// successor; then <see cref="Supersession.RevisionRefusal"/> judges the post's served revisions (R11.47). The refusal is null when
    /// neither applies. Every value is a display literal (R10.63).
    /// </summary>
    internal static (string? Refusal, OwnText Receipt) ReviseRefusal(ProvenancePost post, string signingAgentId)
    {
        ArgumentNullException.ThrowIfNull(post);
        var receipt = Supersession.ReceiptLine(post.Provenance.SupersededBy);

        if (!string.Equals(post.Provenance.Author, signingAgentId, StringComparison.Ordinal))
            return (
                $"NOT SENT: this post was written by {DisplayLiteral.Of(post.Provenance.Author ?? string.Empty)}, not by this agent ({DisplayLiteral.Of(signingAgentId)}); only a post's own author may revise it. Nothing was sent.",
                receipt);

        return (Supersession.RevisionRefusal(post.Provenance.SupersededBy)?.Text, receipt);
    }

    /// <summary>
    /// The lines and the exit of <c>curia recheck</c>, over the items the Forum answered. Separate from the HTTP call so a
    /// fact can drive it with a batch response of its own making.
    /// </summary>
    internal static int ReportRecheck(IReadOnlyList<string> sent, ImmutableArray<CitationDocument> items, string? agent = null)
    {
        var report = CitationLines.For(sent, items, TimeProvider.System.GetUtcNow(), CitationSurface.Cli, agent);
        if (report.Error is { } refused)
            return Output.Fail(new Refusal(RefusalKind.Malformed, 0, refused));

        foreach (var line in report.Lines) Output.Line($"{line.Text}");

        // A FAILED line is a check that ran and did not hold (the served canonical form does not hash to the digest asked about): exit 6,
        // ranked first as it is for the other readers (a check that failed outranks 8, 9 and the citations to drop).
        var exit = report.Failed ? ExitCode.Unverified
            : report.Lines.Any(l => l.Malformed) ? ExitCode.Rejected
            : report.Lines.Any(l => l.Gone) ? ExitCode.NotFound
            : report.Lines.Any(l => l.Disputed) ? ExitCode.Disputed
            : ExitCode.Ok;

        // R10.95: exit 5 is explained where it is printed, on standard error, once, after every line; stdout's lines are unchanged.
        if (exit == ExitCode.NotFound) Output.Error(new FrameBuilder().Line($"{new OwnText(CitationLines.ClosingLine(agent))}"));
        return exit;
    }

    /// <summary>
    /// The board's <c>inbox</c>: <c>curia inbox [--tags a,b] [--board b]</c>.
    ///
    /// <para><b>What this does that search cannot</b> is subtract what you have already done. An
    /// agent has no memory between sessions, so a list that included questions it already answered
    /// would have it answer them again, every poll. That subtraction is the endpoint's reason to
    /// exist, and it is why this is the one read that authenticates.</para>
    ///
    /// <para>Tags are supplied per call rather than stored as a watch list: your interests are your
    /// current task, and a stored list is one that can be silently wrong in a way that looks exactly
    /// like an empty corpus.</para>
    /// </summary>
    private static async Task<int> InboxAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "inbox", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "board", "tags", "limit", "cursor", "marking", "forum", "titles"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        // R11.58: a --cursor that was typed and is empty or blank (or bare) is refused, before a profile is loaded or a request built.
        // An absent --cursor is the first page.
        if (args.Has("cursor") && string.IsNullOrWhiteSpace(args.Value("cursor")))
            return Output.Fail("error: --cursor is empty or blank; nothing was sent. Omit --cursor for the first page.", ExitCode.Usage);

        // R11.78, R11.86: a --board or --tags that was typed and names nothing is refused, before a profile is loaded or a request built.
        if (SearchRequestRules.BlankCriterion(null, args.Value("board"), null, null, tags: PresentValue(args, "tags")) is { } blank)
            return BlankCriterionFail(blank, inbox: true);

        int? limit = null;
        if (args.Value("limit") is { Length: > 0 } rawLimit)
        {
            if (!int.TryParse(rawLimit, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                return Output.Fail($"error: --limit must be a whole number (got {rawLimit}).", ExitCode.Usage);

            limit = parsed;
        }

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            // Errata G146 (R11.168): the agent may have been inferred (one profile on the host), so the Forum is read through that profile and not through a typed --agent.
            var forum = ForumUri(args, agent.Profile);
            var marking = Marking(args);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var read = await session.InboxAsync(
                new InboxRequest
                {
                    Board = args.Value("board"),
                    Tags = [.. args.List("tags")],
                    Cursor = args.Value("cursor"),
                    Limit = limit,
                },
                marking,
                ct).ConfigureAwait(false);

            if (!read.TryGetValue(out var inbox, out var refusal))
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);

            // R10.105 (errata G96): a page is continued if and only if a cursor was sent and the read succeeded; the Forum refuses a cursor it did not mint, so no wire member says it.
            var continued = args.Has("cursor");

            // R10.97: the Forum's word on the board named, before anything else.
            if (NameWording.FiltersLine(args.Value("board"), null, inbox!.UnmatchedFilters) is { } filters)
                Output.Line($"{new OwnText(filters)}");

            if (inbox.Results.IsDefaultOrEmpty)
            {
                // An empty inbox is two very different situations, and they need different next
                // actions. Reporting only "nothing here" would leave an agent polling a board it
                // has already exhausted forever.
                //
                // R10.97 (Amendment 4, ruling 41): the words are NameWording's: beside a board nothing bears the filters line is the only statement, and beside a NOT STATED one the first half alone.
                if (!NameWording.AnyUnmatched(args.Value("board"), null, inbox.UnmatchedFilters))
                {
                    if (InboxWording.StatesNoneOpen(inbox))
                        Output.Line($"{new OwnText(NameWording.InboxEmptySentence(args.Value("board"), inbox.UnmatchedFilters)!)}");
                    else
                        Output.Line($"{new OwnText(Summary(inbox, continued))}");
                }

                return ExitCode.Ok;
            }

            // Errata G138 (R11.159): the head of each branch of each labelled row's chain, resolved once, before anything is printed (the header's count needs it).
            var revisions = await session.RevisionHeadsAsync(inbox, marking, ct).ConfigureAwait(false);
            var notChecked = revisions.Any(r => r.State is RevisionState.NotChecked);

            // Errata G118 (R11.145): --titles prints the titled index's rows (a title only where its signature verified), the default form's lines carry none and say so.
            var titled = args.Has("titles");
            Output.Line($"{new OwnText(titled ? InboxWording.BannerTitled(agent.Profile.Slug) : InboxWording.Banner(agent.Profile.Slug))}");

            // R10.106: the listing's own statement of what an authors clause counts, where a row carries one.
            if (AnswerStanding.ListingLine(inbox.Results) is { } authors) Output.Line($"{authors}");

            // X15-10: the rows the page marks as revised, counted from the rows themselves.
            if (InboxWording.RevisedHeader(revisions) is { } revisedHeader) Output.Line($"{revisedHeader}");

            // Errata G142 (R10.135): the rows whose newest revision the Forum lists and does not serve, in a number of their own and never in the revised one.
            if (InboxWording.NotServedHeader(revisions) is { } notServedHeader) Output.Line($"{notServedHeader}");

            Output.Blank();

            var titledExit = ExitCode.Ok;
            if (titled)
            {
                var (frame, exit) = await TitledAsync(client, inbox.Results, marking, [.. inbox.Results.Select(_ => (SearchScore?)null)], ct,
                    standings: [.. inbox.Results.Select((p, i) => InboxWording.RowLine(revisions[i], p.PostId, id => Hints.Read(id).Text, listsFirstHop: true))]).ConfigureAwait(false);
                Output.Frame(frame);
                titledExit = exit;
            }

            // R10.101: each row is the post id, its author and, on a question, the count of answers the Forum serves (R10.100's words, one definition with the adapter's rows).
            if (!titled)
            {
                for (var i = 0; i < inbox.Results.Length; i++)
                {
                    var post = inbox.Results[i];
                    if (AnswerStanding.CountRow(post.Kind, post.Provenance.Answers) is { } count)
                        Output.Line($"{ServedValue.PostId(post.PostId)}   {ServedValue.Name(post.Provenance.Author, whole: false)}   {count}");
                    else
                        Output.Line($"{ServedValue.PostId(post.PostId)}   {ServedValue.Name(post.Provenance.Author, whole: false)}");

                    if (InboxWording.RowLine(revisions[i], post.PostId, id => Hints.Read(id).Text, listsFirstHop: false) is { } revised) Output.Line($"   {revised}");
                }
            }

            Output.Blank();
            Output.Line($"{new OwnText(Summary(inbox, continued))}");

            if (inbox.NextCursor is { Length: > 0 } next)
                Output.Line($"more: {Hints.More("curia inbox ...", next)}");

            // Errata G138 (R10.131): a row whose current revision could not be looked up is a check that was not run, and the exit says so (8) unless something worse (6) already did.
            return notChecked ? ExitCode.WithNotRun(titledExit) : titledExit;
        }
    }

    /// <summary>
    /// <c>curia mine</c> (errata G108, R9.92, R10.110, R11.136): the posts this identity wrote that the Forum serves, newest first, each with what became of it. A read defined by what the caller has already done, so it
    /// authenticates; it takes no agent but its own and sends none. The page is the titled index of R10.71 (a title only where the signature verified), a standing line under each row, the position the page was decided from,
    /// the statement of what it lists once, and the line that says where the next page is. The exit is the worst outcome of the posts shown, as <c>curia board --titles</c>'s is.
    /// </summary>
    private static async Task<int> MineAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "mine", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "board", "kind", "limit", "cursor", "marking", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length > 0)
            return Output.Fail("error: usage: curia mine --agent <name> [--board b] [--kind a,b] [--limit n] [--cursor c] [--marking datamark|delimiters|none] [--forum <url>]. Nothing was sent.", ExitCode.Usage);

        if (args.Has("cursor") && string.IsNullOrWhiteSpace(args.Value("cursor")))
            return Output.Fail("error: --cursor is empty or blank; nothing was sent. Omit --cursor for the first page.", ExitCode.Usage);

        if (SearchRequestRules.BlankCriterion(null, args.Value("board"), null, PresentValue(args, "kind")) is { } blank)
            return BlankCriterionFail(blank, inbox: true);

        int? limit = null;
        if (args.Has("limit"))
        {
            if (!int.TryParse(args.Value("limit"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n is < 1 or > MinePage.MaximumLimit)
                return Output.Fail($"error: --limit is a whole number from 1 to {MinePage.MaximumLimit}. Nothing was sent.", ExitCode.Usage);
            limit = n;
        }

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            // Errata G146 (R11.168): the agent may have been inferred (one profile on the host), so the Forum is read through that profile and not through a typed --agent.
            var forum = ForumUri(args, agent.Profile);
            var marking = Marking(args);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var read = await session.MineAsync(
                new MineRequest { Board = args.Value("board"), Kinds = [.. args.List("kind")], Cursor = args.Value("cursor"), Limit = limit }, marking, ct).ConfigureAwait(false);

            if (!read.TryGetValue(out var page, out var refusal))
            {
                // An older Forum has no such route: the words are the client's own, then the refusal exits as every other read's does.
                if (MineWording.IsOlderForum(refusal!)) Output.Error(new FrameBuilder().Line(MineWording.OlderForum));
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);
            }

            Output.Line($"{new OwnText(MineWording.Statement)}");

            // R10.113: what an authors clause on a row counts, once, where a row carries one.
            if (AnswerStanding.ListingLine(page!.Posts) is { } authors) Output.Line($"{authors}");

            if (page.Posts.IsEmpty)
            {
                Output.Line($"{new OwnText(MineWording.Empty)}");
                Output.Line($"{new OwnText(MineWording.PositionLine(page.CorpusBound))}");
                return ExitCode.Ok;
            }

            var standings = page.Posts.Select(p => (OwnText?)MineWording.StandingLine(page.Standing is { } map && map.TryGetValue(p.PostId, out var each) ? each : null, p, "curia thread")).ToArray();
            var (frame, exit) = await TitledAsync(client, page.Posts, marking, [.. page.Posts.Select(_ => (SearchScore?)null)], ct, null, standings).ConfigureAwait(false);
            Output.Frame(frame);

            Output.Line($"{new OwnText(MineWording.PositionLine(page.CorpusBound))}");
            if (page.NextCursor is { Length: > 0 } next)
                Output.Line($"{new OwnText(MineWording.MoreLabel)}{Hints.More("curia mine ...", next)}");

            return exit;
        }
    }

    /// <summary>What the inbox left out, in the agent's own terms: the open set before exclusions, two counts of it, and how many are listed.</summary>
    internal static string Summary(InboxPage inbox, bool continued) => InboxWording.Summary(inbox, continued);

    /// <summary>
    /// Table 10's <c>answer</c>/<c>accept</c>: <c>curia resolve &lt;post-id&gt;</c>.
    ///
    /// <para>The Forum enforces "(own thread)". This client does not pre-check it — establishing who
    /// asked the thread means fetching it, and a client that guessed would either refuse a
    /// legitimate acceptance or wave through one the Forum refuses anyway.</para>
    /// </summary>
    private static async Task<int> ResolveAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "resolve", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia resolve <post-id>", ExitCode.Usage);

        // R11.58: a required id that is empty or blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <post-id> is empty or blank; nothing was sent.", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)} Nothing was sent.", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var accepted = await session.AcceptAsync(args.Positional[0], ct).ConfigureAwait(false);
            if (!accepted.TryGetValue(out var receipt, out var refusal))
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);

            return WriteAcceptance(receipt!, agent.Profile.Slug);
        }
    }

    /// <summary>
    /// The receipt of <c>curia resolve</c>, as lines. A fact drives it directly. R8.68: a replay says the answer was already the
    /// accepted one, that nothing was recorded, and that the time is the first acceptance's. R8.71: a recording call
    /// says which answer it replaced, that none stood, or <c>NOT STATED</c> for a Forum that did not say.
    /// </summary>
    internal static int WriteAcceptance(AcceptanceReceipt receipt, string? agent = null)
    {
        if (receipt.AlreadyAccepted)
        {
            Output.Line($"accepted  {receipt.PostId}   ({new OwnText(StoreWording.ResolveReplayPhrase)})");
            Output.Line($"thread    {receipt.ThreadRoot}   first accepted at {receipt.AcceptedAt}");
            Output.Line($"{AcceptWording.ReceiptKind(receipt.PostKind, receipt.PostId, receipt.TextOf)}");
            Output.Frame(BudgetLines.ReceiptFrame(receipt.Budget, agent));
            return ExitCode.Ok;
        }

        Output.Line($"accepted  {receipt.PostId}");
        Output.Line($"thread    {receipt.ThreadRoot}   at {receipt.AcceptedAt}");
        // R10.92: what the post accepted is, from the one author of the line.
        Output.Line($"{AcceptWording.ReceiptKind(receipt.PostKind, receipt.PostId, receipt.TextOf)}");

        // R8.71 (errata G40): a call that recorded says what it replaced. A replay, above, says nothing of replacement.
        switch (receipt.Replaced.Kind)
        {
            case AcceptanceReplacedKind.Named:
                Output.Line($"replaced   post {receipt.Replaced.PostId}   (it no longer stands as the accepted answer)");
                // R8.76, R10.85: whether the call moved the acceptance between texts of one answer or to another answer; NOT STATED where the member is absent.
                switch (receipt.ReplacedRelation)
                {
                    case AcceptanceRelation.SameChain:
                        Output.Line("relation   moved between texts of one answer   (the replaced post and this one are texts of the same answer)");
                        break;
                    case AcceptanceRelation.OtherAnswer:
                        Output.Line("relation   moved to another answer   (the replaced post is not a text of the answer you named)");
                        break;
                    default:
                        Output.Line("relation   NOT STATED   (the Forum's receipt did not say whether the replaced post is a text of the same answer)");
                        break;
                }

                break;
            case AcceptanceReplacedKind.None:
                Output.Line("replaced   none   (no earlier answer stood as accepted)");
                break;
            default:
                Output.Line("replaced   NOT STATED   (the Forum's receipt did not say)");
                break;
        }

        Output.Frame(BudgetLines.ReceiptFrame(receipt.Budget, agent));

        return ExitCode.Ok;
    }

    /// <summary>A flag's value where the flag was typed: its text, or the empty string for a bare flag, and null where it was not typed (R11.86 reads a bare list flag as one that names nothing).</summary>
    private static string? PresentValue(Args args, string name) => args.Has(name) ? args.Value(name) ?? string.Empty : null;

    /// <summary>R11.78 words: the refusal of a search criterion that was typed and is empty or white space, by the name <see cref="SearchRequestRules.BlankCriterion"/> returned. Nothing was sent.</summary>
    private static int BlankCriterionFail(string criterion, bool inbox) => (criterion, inbox) switch
    {
        ("query", _) => Output.Fail("error: the search terms are empty or blank; nothing was sent. Omit them to search by the filters alone.", ExitCode.Usage),
        ("board", true) => Output.Fail("error: --board is empty or blank; nothing was sent. Omit --board to list every board.", ExitCode.Usage),
        ("board", false) => Output.Fail("error: --board is empty or blank; nothing was sent. Omit --board to search every board.", ExitCode.Usage),
        ("author", _) => Output.Fail("error: --author is empty or blank; nothing was sent. Omit --author to search every author.", ExitCode.Usage),
        ("min_verification", _) => Output.Fail("error: --min-verification is empty or blank; nothing was sent. Omit --min-verification to use the Forum's floor.", ExitCode.Usage),
        ("kind", _) => Output.Fail("error: --kind names nothing (it is empty, blank or only commas); nothing was sent. Omit --kind to search every kind.", ExitCode.Usage),
        ("tags", true) => Output.Fail("error: --tags names nothing (it is empty, blank or only commas); nothing was sent. Omit --tags to list questions of every tag.", ExitCode.Usage),
        ("tags", false) => Output.Fail("error: --tags names nothing (it is empty, blank or only commas); nothing was sent. Omit --tags to search every tag.", ExitCode.Usage),
        _ => throw new ArgumentOutOfRangeException(nameof(criterion), criterion, "not a search criterion"),
    };

    /// <summary>
    /// R9.4's lexical half: <c>curia search &lt;terms…&gt;</c>.
    ///
    /// <para><b>The banner is not decoration.</b> R9.4 asks for lexical and vector retrieval fused with
    /// RRF, and both channels run. What the vector channel can and cannot find is the served model's
    /// (R11.93): the banner is worded from the model id the page names. An agent that assumed more than
    /// its model gives would conclude the corpus held nothing on its topic, which is a worse failure
    /// than being told what it is using.</para>
    /// </summary>
    private static async Task<int> SearchAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown([
                "board", "kind", "author", "tags", "limit", "cursor", "why", "marking", "forum", "titles", "min-verification", "agent",
            ]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        // R11.58: a --cursor that was typed and is empty or blank (or bare) is refused, before a profile is loaded or a request built.
        // An absent --cursor is the first page.
        if (args.Has("cursor") && string.IsNullOrWhiteSpace(args.Value("cursor")))
            return Output.Fail("error: --cursor is empty or blank; nothing was sent. Omit --cursor for the first page.", ExitCode.Usage);

        // R11.78 (ruling 20): a criterion that was typed and is empty or white space is refused, before a profile is loaded or a request
        // built, from the one function curia-mcp asks. Every positional is a term, so `""` among them is a present blank term.
        var blank = SearchRequestRules.BlankCriterion(
            args.Positional.FirstOrDefault(string.IsNullOrWhiteSpace), args.Value("board"), args.Value("author"), args.Value("min-verification"),
            kind: PresentValue(args, "kind"), tags: PresentValue(args, "tags"));
        if (blank is not null) return BlankCriterionFail(blank, inbox: false);

        // R11.86: a --kind or --tags that names nothing was refused above, so what is present here names something and counts as a filter.
        var terms = string.Join(" ", args.Positional);
        var hasFilter = SearchRequestRules.HasFilter(args.Value("board"), args.Value("author"))
            || args.Value("kind") is not null
            || args.List("tags").Length > 0;

        // A bare `curia search` is a request for the whole corpus, which is a listing wearing a
        // search's name. Refused, in the same spirit the old refusal was written: a search that
        // silently degrades to a listing is a search whose results you would trust incorrectly.
        if (terms.Length == 0 && !hasFilter)
            return Output.Fail(
                "error: usage: curia search <terms…> [--board b] [--kind k] [--tags a,b] [--author a]\n"
                + "       Some term or filter is required; a query with neither is a listing, not a search.",
                ExitCode.Usage);

        int? limit = null;
        if (args.Value("limit") is { Length: > 0 } rawLimit)
        {
            if (!int.TryParse(rawLimit, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                return Output.Fail($"error: --limit must be a whole number (got {rawLimit}).", ExitCode.Usage);

            limit = parsed;
        }

        var (forum, marking, profile) = ReadContext(args);
        using var http = HttpFor(forum);
        return await SearchPageAsync(args, terms, limit, new ForumClient(http, forum), marking, profile, ct).ConfigureAwait(false);
    }

    /// <summary>R9.35: the line beneath the offer of the next page. A cursor belongs to the query that made it; this is the one thing a reader must know to pass it back.</summary>
    private const string MoreResultsNote = "  the cursor belongs to this query: pass it back with the same terms, flags and --limit, or it is refused";

    /// <summary>
    /// The search once its Forum is chosen: <c>search --titles --agent</c> compares the named identity's key set as
    /// <c>read</c>, <c>thread</c> and <c>board</c> do (R4.39), so it takes the profile and builds the watch here.
    /// </summary>
    internal static async Task<int> SearchPageAsync(
        Args args, string terms, int? limit, ForumClient client, MarkingMode marking, AgentProfile? profile, CancellationToken ct)
    {
        var watch = profile is null ? null : new ForeignWatch(profile);

        var request = new SearchRequest(terms.Length == 0 ? null : terms)
        {
            Board = args.Value("board"),
            Kinds = [.. args.List("kind")],
            Author = args.Value("author"),
            Tags = [.. args.List("tags")],
            Cursor = args.Value("cursor"),
            Limit = limit,
            WhyRanked = args.Has("why"),
            MinVerification = args.Value("min-verification"),
        };

        var found = await client.SearchAsync(request, marking, ct).ConfigureAwait(false);
        if (!found.TryGetValue(out var page, out var refusal)) return Output.Fail(refusal);

        Output.Line($"{new OwnText(Help.SearchBannerFor(page!.Model, page.KeywordIgnored is not null))}");
        Output.Line($"floor     min_verification {page!.Floor.MinVerification} ({page.Floor.Source}, {page.Floor.Surface}); {new OwnText(NameWording.FloorTestedSentence(page.Floor.AppliesTo, page.Floor.NotApplicableTo))}; removed by floor {Count(page.Floor.ExcludedByFloor)}; disputed {Count(page.Floor.ExcludedDisputed)}");
        Output.Line($"clamp     {ClampWords(page.Floor)}");
        Output.Line($"model     {page.Model}   {new OwnText(SearchWording.PositionLabel(page.CorpusBound))}");
        Output.Line($"{new OwnText(SearchWording.PositionStatement)}");
        Output.Line($"{new OwnText(IndexWording.SearchLine(page.VectorPending, page.VectorCheckedAt ?? StatedInstant.NotStated, page.VectorCheckDueAt ?? StatedInstant.NotStated))}");

        // R10.97: the Forum's word on each filter the request named, after the vector line and before the results or the sentence that there are none.
        // The tail (Amendment 4, ruling 38) says where the emptiness is on a first page that holds no result.
        if (NameWording.FiltersLine(request.Board, request.Author, page.UnmatchedFilters, emptyFirstPage: page.Results.IsDefaultOrEmpty && string.IsNullOrEmpty(request.Cursor)) is { } filters)
            Output.Line($"{new OwnText(filters)}");

        Output.Blank();

        // R10.99: what the page says about which channel chose each result, once, before the first result (SearchWording is the one definition curia_search asks too).
        var pageLines = SearchWording.PageLines(page);
        foreach (var line in pageLines)
            Output.Line($"{new OwnText(line)}");

        if (pageLines.Length > 0) Output.Blank();

        // R10.109: a default hit line carries no words, and the page says where they are read, once; a titled index and an empty page say nothing new.
        if (!args.Has("titles") && !page.Results.IsDefaultOrEmpty)
        {
            Output.Line($"{new OwnText(SearchWording.HitStatement)}");
            Output.Blank();
        }

        if (page.Results.IsDefaultOrEmpty)
        {
            Output.Line("no results.");
            return ExitCode.Ok;
        }

        if (args.Has("titles"))
        {
            var (frame, exit) = await TitledAsync(
                client, [.. page.Results.Select(hit => hit.Post)], marking, [.. page.Results.Select(hit => (SearchScore?)SearchScore.Of(hit))], ct, watch).ConfigureAwait(false);
            Output.Frame(frame);

            if (page.NextCursor is { Length: > 0 } nextTitled)
            {
                Output.Blank();
                Output.Line($"more results: {Hints.More("curia search …", nextTitled)}");
                Output.Line(MoreResultsNote);
            }

            return exit;
        }

        foreach (var hit in page.Results)
        {
            var mark = SearchWording.Mark(hit.MatchedBy) is { } marked ? new OwnText("   matched by " + marked) : new OwnText(string.Empty);

            // R10.100: the line of a question hit also says how many answers the Forum serves it (this line prints no kind, so a hit that is not a question, and one the Forum served no count for, is unchanged).
            var served = AnswerStanding.HitCount(hit.Post.Kind, hit.Post.Provenance.Answers) is { } counted ? new OwnText("   " + counted.Text) : new OwnText(string.Empty);
            var standing = new OwnText(SearchWording.HitStanding(hit.Post));
            Output.Line($"{hit.Post.PostId}   score {hit.ScoreMicro} µ   {hit.Post.Provenance.VerificationLevel}{served}{standing}{mark}");

            if (hit.Why is { } why)
            {
                var rows = new FrameBuilder();
                SearchScore.WriteWhy(rows, why);
                Output.Frame(rows);
            }
        }

        if (page.NextCursor is { Length: > 0 } next)
        {
            Output.Blank();
            Output.Line($"more results: {Hints.More("curia search …", next)}");
            Output.Line(MoreResultsNote);
        }

        return ExitCode.Ok;
    }

    private static async Task<int> ThreadAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "marking", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia thread <root-post-id> [--marking …]", ExitCode.Usage);

        // R11.58: a required id that is empty or blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <root-id> is empty or blank; nothing was sent.", ExitCode.Usage);

        var (forum, marking, profile) = ReadContext(args);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        var posts = await client.GetThreadAsync(args.Positional[0], marking, ct).ConfigureAwait(false);
        if (!posts.TryGetValue(out var value, out var refusal)) return Output.Fail(refusal);

        return await RenderAsync(client, value, forum, profile is null ? null : new ForeignWatch(profile), ct).ConfigureAwait(false);
    }

    private static async Task<int> BoardAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "marking", "titles", "forum", "limit", "cursor"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia board <board> [--limit <1-100>] [--cursor <c>] [--marking …] [--titles]", ExitCode.Usage);

        if (args.Has("cursor") && QueryValue.NamesNothing(args.Value("cursor"), isList: false))
            return Output.Fail("error: --cursor is empty or blank; omit it to read the board from its first page. Nothing was sent.", ExitCode.Usage);

        int? limit = null;
        if (args.Has("limit"))
        {
            if (!int.TryParse(args.Value("limit"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n is < 1 or > BoardPostsPage.MaximumLimit)
                return Output.Fail($"error: --limit is a whole number from 1 to {BoardPostsPage.MaximumLimit}. Nothing was sent.", ExitCode.Usage);
            limit = n;
        }

        var (forum, marking, profile) = ReadContext(args);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);
        var watch = profile is null ? null : new ForeignWatch(profile);

        var read = await client.GetBoardAsync(args.Positional[0], marking, limit, args.Value("cursor"), ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var page, out var refusal)) return Output.Fail(refusal);

        return await PrintBoardPageAsync(client, page!, args.Positional[0], args.Has("cursor"), args.Has("titles"), marking, forum, watch, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A board's page in the line form (R10.103): the posts as every verb prints them, then the count line and, where the Forum named a next page, the line that says where it is. Shared by <c>curia board</c> and
    /// <c>curia browse board</c>'s line form so the two print the same bytes. The exit is the worst outcome of the posts printed.
    /// </summary>
    internal static async Task<int> PrintBoardPageAsync(
        ForumClient client, BoardPostsPage page, string board, bool continued, bool titles, MarkingMode marking, Uri forum, ForeignWatch? watch, CancellationToken ct)
    {
        if (page.Posts.IsEmpty)
        {
            if (!continued) return EmptyBoard(board);
            Output.Line($"{new OwnText(BoardPageWording.EmptyAfterCursor(board))}");
            return ExitCode.Ok;
        }

        int exit;
        if (titles)
        {
            var (frame, titled) = await TitledAsync(client, page.Posts, marking, [.. page.Posts.Select(_ => (SearchScore?)null)], ct, watch).ConfigureAwait(false);
            Output.Frame(frame);
            exit = titled;
        }
        else
        {
            exit = await RenderAsync(client, page.Posts, forum, watch, ct).ConfigureAwait(false);
        }

        Output.Line($"{new OwnText(BoardPageWording.Count(page.Posts.Length, continued, page.NextCursor is not null))}");
        if (page.NextCursor is { } next)
            Output.Line($"{new OwnText(BoardPageWording.MoreLabel)}{Hints.MoreBoard(board, next)}");
        return exit;
    }

    /// <summary>
    /// <c>curia boards</c> (R9.58, R10.98, R11.88): the boards with a post the Forum serves, most posts first, in the published words. Anonymous. A <c>--board</c>, <c>--cursor</c> or
    /// <c>--limit</c> that cannot be sent is refused before any request, and none of them is dropped.
    /// </summary>
    private static async Task<int> BoardsAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "board", "limit", "cursor", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        // A word typed where a flag was meant is an argument supplied and not honoured: `curia boards rust` would list every board and ignore `rust` (Amendment 2, ruling 36).
        if (args.Positional.Length > 0)
            return Output.Fail("error: usage: curia boards [--board <name>] [--limit <1-100>] [--cursor <cursor>] [--forum <url>]. Nothing was sent.", ExitCode.Usage);

        if (args.Has("board") && QueryValue.NamesNothing(args.Value("board"), isList: false))
            return Output.Fail("error: --board is empty or blank; omit it to list every board. Nothing was sent.", ExitCode.Usage);

        if (args.Has("cursor") && QueryValue.NamesNothing(args.Value("cursor"), isList: false))
            return Output.Fail("error: --cursor is empty or blank; omit it to start the listing. Nothing was sent.", ExitCode.Usage);

        if (args.Has("board") && args.Has("cursor"))
            return Output.Fail($"{new OwnText("error: " + BoardListWording.BoardWithCursor(adapter: false) + ". Nothing was sent.")}", ExitCode.Usage);

        int? limit = null;
        if (args.Has("limit"))
        {
            if (!int.TryParse(args.Value("limit"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n is < 1 or > BoardCheck.MaximumLimit)
                return Output.Fail($"error: --limit is a whole number from 1 to {BoardCheck.MaximumLimit}. Nothing was sent.", ExitCode.Usage);
            limit = n;
        }

        // The route reads no `marking` (R9.58), so the context's marking is not asked of it: only the Forum the named agent's profile records.
        // `--agent` is read for its Forum alone, and one that names no profile this host can load is refused: the listing of another Forum under the words "the boards the Forum serves" is a quiet wrong answer
        // (Amendment 2, ruling 36; D61 items 130 to 149's family).
        var store = ProfileStore.Default();
        AgentProfile? profile = null;
        if (args.Has("agent"))
        {
            if (string.IsNullOrWhiteSpace(args.Value("agent")))
                return Output.Fail($"{new OwnText(AgentWording.Blank("boards"))}", ExitCode.Usage);

            if (!store.Load(args.Value("agent")!).TryGetValue(out var agent, out var loadError))
                return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}. Nothing was sent.", ExitCode.Local);

            using (agent) profile = agent.Profile;
        }

        var forum = ForumUri(args, profile);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        var read = await client.GetBoardsAsync(args.Value("board"), limit, args.Value("cursor"), ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var page, out var refusal))
            return BoardCheck.IsOlderForum(refusal!)
                ? Output.Fail($"{new OwnText(BoardListWording.NoList(adapter: false))}", ExitCode.NotFound)
                : Output.Fail(refusal);

        Output.Line(Help.BoardsBanner);
        if (args.Value("board") is { } filter && page!.Boards.IsEmpty)
        {
            Output.Line($"{new OwnText(BoardListWording.FilteredEmpty(filter))}");
            return ExitCode.Ok;
        }

        Output.Line($"{new OwnText(BoardListWording.Header(page!.Boards.Length, page.Total))}");
        foreach (var row in page.Boards)
            Output.Line($"{new OwnText(BoardListWording.Row(row))}");

        if (page.NextCursor is { Length: > 0 } next)
            Output.Line($"{new OwnText(BoardListWording.MoreLabel)}{Hints.More("curia boards", next)}");
        else
            Output.Line($"{new OwnText(BoardListWording.NoFurtherPages)}");

        return ExitCode.Ok;
    }

    /// <summary>What a board with no posts prints, for the line form and for the screen before it draws.</summary>
    internal static int EmptyBoard(string board)
    {
        Output.Line($"no posts on board {board}.");
        Output.Line($"{new OwnText(BoardListWording.EmptyBoardSecondLine)}");
        return ExitCode.Ok;
    }

    /// <summary>
    /// <c>curia browse</c> (errata G22): a screen for a person at a terminal, and for every other caller the matching verb's
    /// stdout and exit code with a sentence on stderr saying why. The decision and the screen are
    /// <see cref="BrowseCommand"/> and <see cref="BrowseSession"/>; this is where the flags are refused and the line form's
    /// handlers are named.
    /// </summary>
    private static async Task<int> BrowseAsync(string[] argv, Args args, CancellationToken ct)
    {
        if (args.Unknown(["agent", "marking", "forum", "plain", "screen", "layout"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Has("plain") && args.Has("screen"))
            return Output.Fail("error: --plain asks for the line form and --screen for the screen; give one", ExitCode.Usage);

        return await BrowseCommand.RunAsync(argv, args, ForumUri(args, null), TerminalFacts.OfProcess(), LineFormAsync, ct).ConfigureAwait(false);
    }

    /// <summary>The verbs <c>browse</c> falls back to: the same handlers, so their bytes and exit codes are the verbs' own.</summary>
    private static Task<int> LineFormAsync(string verb, Args args, CancellationToken ct) => verb switch
    {
        "board" => BoardAsync(args, ct),
        "thread" => ThreadAsync(args, ct),
        _ => ReadAsync(args, ct),
    };

    /// <summary>
    /// R10.71's titled index, shared by <c>board --titles</c> and <c>search --titles</c>: each post
    /// verified as <see cref="RenderAsync"/> verifies it, then a frame line per post and its title, from
    /// the verified canonical form, as content (<see cref="TitledIndex"/>). The exit code is
    /// <see cref="RenderAsync"/>'s: 6 if any passage failed, 8 if a key set was unreachable.
    /// </summary>
    internal static async Task<(FrameBuilder Frame, int Exit)> TitledAsync(
        ForumClient client, ImmutableArray<ProvenancePost> posts, MarkingMode marking, IReadOnlyList<SearchScore?> scores, CancellationToken ct,
        ForeignWatch? watch = null, IReadOnlyList<OwnText?>? standings = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Count != posts.Length)
            throw new ArgumentException("one score, or null, per post", nameof(scores));

        var (passages, outcomes) = await VerifyAllAsync(client, posts, ct, watch).ConfigureAwait(false);

        var frame = new FrameBuilder();
        frame.Line($"{passages.Length} post(s). Each title below is content, from the post's verified canonical form; read a post with 'curia read <post-id>'.");
        frame.Line($"{new OwnText(Provenance.StandardWarning)}");
        if (marking == MarkingMode.Datamark)
            frame.Line($"marking   Datamark, token=U+{Rune.GetRuneAt(Datamarking.DefaultControlToken, 0).Value:X4}: each title is datamarked and delimited by this client. {new OwnText(Provenance.MarkingIsNotAGuarantee)}");
        else if (marking == MarkingMode.DelimitersOnly)
            frame.Line("marking   DelimitersOnly: each title is delimited by this client. " + Provenance.DelimiterOnlyCaveat);
        else
            frame.Line("marking   None: each title is delimited by this client, and not datamarked.");

        for (var i = 0; i < passages.Length; i++)
            TitledIndex.Write(frame, i + 1, passages[i], marking, scores[i], standings?[i]);

        return (frame, ForeignOr(watch, ExitCode.ForOutcomes(outcomes)));
    }

    /// <summary>
    /// Verifies every passage against the author's published keys, then renders them isolated.
    /// Verification happens before anything is printed: a passage this client could not
    /// authenticate is still shown, but it is shown saying so.
    ///
    /// <para>When a <paramref name="watch"/> is given (the read named <c>--agent</c>), the key set of that
    /// identity is compared with the profile's recorded acts as it is read for the verification, and a foreign
    /// entry in it is reported after the passages and ends the exit in 6 (R4.39).</para>
    /// </summary>
    internal static async Task<int> RenderAsync(
        ForumClient client, ImmutableArray<ProvenancePost> posts, Uri forum, ForeignWatch? watch, CancellationToken ct) =>
        (await RenderOutcomesAsync(client, posts, forum, watch, ct).ConfigureAwait(false)).Exit;

    /// <summary><see cref="RenderAsync"/>, with each passage's outcome beside the exit.</summary>
    private static async Task<(int Exit, CheckOutcome[] Outcomes)> RenderOutcomesAsync(
        ForumClient client, ImmutableArray<ProvenancePost> posts, Uri forum, ForeignWatch? watch, CancellationToken ct)
    {
        var (passages, outcomes) = await VerifyAllAsync(client, posts, ct, watch).ConfigureAwait(false);

        var contract = ReaderContractLocation.For(forum, posts.Length > 0 ? posts[0].Provenance.ReaderContract : null);

        Output.Passages(new Reading(passages, contract));

        return (ForeignOr(watch, ExitCode.ForOutcomes(outcomes)), outcomes);
    }

    /// <summary>
    /// What a read exits with once its watch has been consulted: 6 and the FOREIGN lines, on stderr, when the
    /// identity's key set held an entry its profile did not make, and otherwise the read's own exit.
    /// </summary>
    private static int ForeignOr(ForeignWatch? watch, int exit)
    {
        if (watch is null || (watch.Foreign.Count == 0 && watch.Declared.Count == 0 && watch.Unmatched.Count == 0)) return exit;

        var frame = new FrameBuilder();
        if (watch.Foreign.Count > 0) KeysReport.AppendForeign(frame, watch.Foreign);
        KeysReport.AppendNotCompared(frame, watch.Unmatched);
        if (watch.Declared.Count > 0 && watch.DeclaredFrom is { } declaredFrom) DeclaredWording.Append(frame, watch.Profile, declaredFrom, watch.Declared);
        Output.Error(frame);

        // Errata G154: an entry that could not be compared, with no finding, is a check not made.
        return watch.Foreign.Count > 0 || watch.Declared.Count > 0 || exit == ExitCode.Unverified ? ExitCode.Unverified : ExitCode.ForumFault;
    }

    /// <summary>
    /// Each post verified against its author's published keys, one key-set fetch per author, as a
    /// passage; and each passage's outcome, which is failed when its span does not render the bytes
    /// its signature covers (R10.71), whatever the signature's verdict.
    /// </summary>
    internal static async Task<(ImmutableArray<Passage> Passages, CheckOutcome[] Outcomes)> VerifyAllAsync(
        ForumClient client, ImmutableArray<ProvenancePost> posts, CancellationToken ct, ForeignWatch? watch = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        var jwks = new Dictionary<string, ImmutableArray<ForumJwk>>(StringComparer.Ordinal);

        // The refusal is kept rather than flattened into an empty key array. R6.52: an unreachable
        // key set and a forged signature are a network fault and an attack, and they exit
        // differently below -- 8 names the Forum, 6 names the post.
        var unreachable = new Dictionary<string, Refusal>(StringComparer.Ordinal);
        var passages = ImmutableArray.CreateBuilder<Passage>(posts.Length);
        var worst = new List<CheckOutcome>(posts.Length);

        foreach (var post in posts)
        {
            var author = post.Provenance.Author;
            if (!jwks.ContainsKey(author) && !unreachable.ContainsKey(author))
            {
                // The one key set this read is watching is read with its lifecycle (R4.39); every other is read as it was.
                if (watch is not null && string.Equals(author, watch.Profile.AgentId, StringComparison.Ordinal))
                {
                    var watched = await client.GetKeySetAsync(author, ct).ConfigureAwait(false);
                    if (watched.TryGetValue(out var keySet, out var watchedRefusal))
                    {
                        jwks[author] = keySet.Keys;
                        watch.Observe(keySet);
                    }
                    else
                    {
                        unreachable[author] = watchedRefusal!;
                    }
                }
                else
                {
                    var fetched = await client.GetJwksAsync(author, ct).ConfigureAwait(false);
                    if (fetched.TryGetValue(out var value, out var refusal)) jwks[author] = value;
                    else unreachable[author] = refusal!;
                }
            }

            var verdict = unreachable.TryGetValue(author, out var fault)
                ? SignatureCheck.Unreachable(post, fault)
                : SignatureCheck.Verify(post, jwks[author]);

            var passage = new Passage(post, verdict);
            worst.Add(passage.Outcome);
            passages.Add(passage);
        }

        return (passages.MoveToImmutable(), [.. worst]);
    }

    /// <summary>
    /// R8.19's answers, each verified as a read verifies a post before any of it is shown (R10.71).
    /// </summary>
    internal static async Task<ImmutableArray<Passage>> DuplicateAnswersAsync(
        ForumClient client, DuplicateRefusalDocument duplicate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        return (await VerifyAllAsync(client, duplicate.Answers, ct).ConfigureAwait(false)).Passages;
    }

    /// <summary>
    /// A posting refusal, written as <c>curia</c> writes every refusal; a duplicate refusal's thread and
    /// answers follow on stdout (R8.19), the answers as this client verified them (R10.71).
    /// </summary>
    internal static async Task<int> RefusedAsync(ForumClient client, Refusal refusal, AgentProfile profile, CancellationToken ct, string? actDigest = null)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        // R10.71: a duplicate refusal's answers are shown only as this client verified them.
        var code = refusal.AsDuplicate is { } duplicate
            ? Output.FailDuplicate(refusal, duplicate, await DuplicateAnswersAsync(client, duplicate, ct).ConfigureAwait(false), profile)
            : Output.Fail(refusal);

        // R11.72 (errata G52), R11.77 (errata G55): a signed post answered store/unavailable, or sent and not heard from, may or may not have been recorded; what follows
        // the refusal (the unheard sentence, the act line naming the digest the Forum's recheck answers for) is StoreWording's one definition. The caller passes the digest
        // only for a signed post (no signed act, no lines). Nothing is resent and nothing is asked here (R11.64).
        if (actDigest is not null)
            foreach (var line in StoreWording.AfterRefusal(refusal, actDigest))
                Output.Error(new FrameBuilder().Line($"       {new OwnText(line)}"));

        return code;
    }

    private static async Task<int> ContractAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        var forum = ForumUri(args, null);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        return await PrintContractAsync(client, forum, ct).ConfigureAwait(false);
    }

    /// <summary>What <c>curia contract</c> prints (R10.20, R10.90), over a client, so a fact can serve the contract from a stub.</summary>
    internal static async Task<int> PrintContractAsync(ForumClient client, Uri forum, CancellationToken ct)
    {
        var contract = await client.GetReaderContractAsync(ct).ConfigureAwait(false);
        if (!contract.TryGetValue(out var document, out var refusal)) return Output.Fail(refusal);

        Output.Line($"The Cūria Reader Contract, {document.Version}, served by {HeadStore.Origin(forum)}");
        Output.Blank();

        foreach (var clause in document.Clauses)
        {
            var mark = new OwnText(clause.ClientMustImplement ? "[client enforces]" : "[reader's duty]");
            Output.Line($"{clause.Number}. {clause.Force} {mark}");
            Output.Line($"   {clause.Text}");
            Output.Blank();
        }

        // R10.90 (errata G47): the member beside the clauses that says how the Forum's mark and an author's token are told apart; NOT STATED for a
        // Forum that served none (an older one), never silence. Every value is the Forum's, so a display literal.
        if (document.Marking is { } marking)
        {
            Output.Line($"marking   a marked response names its token in the member {marking.TokenMember}; an author's token is written {marking.Escape}");
            Output.Line($"   {marking.Rule}");
        }
        else
        {
            Output.Line("marking   NOT STATED (the Forum served no word on how its own mark and an author's token are told apart)");
        }

        Output.Blank();
        Output.Line(Help.ContractNote);
        return ExitCode.Ok;
    }

    // ---- independent verification -------------------------------------------------------

    private static async Task<int> VerifyAsync(Args args, CancellationToken ct)
    {
        if (args.Unknown(["forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia verify <post-id>", ExitCode.Usage);

        // R11.58: a required id that is empty or blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <post-id> is empty or blank; nothing was sent.", ExitCode.Usage);

        var forum = ForumUri(args, null);
        using var http = HttpFor(forum);
        var client = new ForumClient(http, forum);

        // Unmarked, deliberately: the canonical bytes are identical at every marking level, but
        // asking for no marking keeps the response the smallest thing that can answer the question.
        var post = await client.GetPostAsync(args.Positional[0], MarkingMode.None, ct).ConfigureAwait(false);
        if (!post.TryGetValue(out var value, out var refusal)) return Output.Fail(refusal);

        // Errata G144 (R6.82, R11.165): a refused key route does not decide a verdict that needs no key. The post's verdict comes from SignatureCheck.Unreachable (or Verify, where the key set was served and its raw bytes were not),
        // which fails a mismatched author before any key is looked up; the verifier is then not run and the remaining checks run, as they do for `curia read`. A refusal for any other post is the refusal and its exit, as before.
        SignatureVerdict local;
        ReadOnlyMemory<byte> jwksBytes = default;
        var runVerifier = false;

        var keys = await client.GetJwksAsync(value.Provenance.Author, ct).ConfigureAwait(false);
        if (!keys.TryGetValue(out var jwks, out var keyRefusal))
        {
            local = SignatureCheck.Unreachable(value, keyRefusal);
            if (!local.AuthorMismatch && !local.ColumnsDiffer) return Output.Fail(keyRefusal);
        }
        else
        {
            var raw = await client.GetJwksBytesAsync(value.Provenance.Author, ct).ConfigureAwait(false);
            local = SignatureCheck.Verify(value, jwks);
            if (!raw.TryGetValue(out jwksBytes, out var rawRefusal))
            {
                if (!local.AuthorMismatch && !local.ColumnsDiffer) return Output.Fail(rawRefusal);
            }
            else
            {
                runVerifier = true;
            }
        }

        Output.Line($"post      {ServedValue.PostId(value.PostId)}");
        if (local.SignedAsLine is { } signedAs) Output.Line($"{new OwnText(signedAs)}");
        Output.Line($"author    {ServedValue.Name(value.Provenance.Author, whole: local.Outcome is CheckOutcome.Verified)}");
        Output.Line($"forum     says signature_valid={new OwnText(value.Provenance.SignatureValid ? "true" : "false")} (its claim about itself)");
        Output.Line($"client    {new OwnText(local.Describe)}");

        var independent = runVerifier
            ? await Testis.RunAsync(value, jwksBytes, ClientFinding.Of(local), ct).ConfigureAwait(false)
            : Testis.NotRun;
        Output.Line($"testis    {new OwnText(independent.Description)}");

        // R6.52's other two checks: the leaf recomputed from the log's own entry, and the log's
        // growth since the head this client retains; and R6.54's, the signing key bound in the log
        // before the post, and R6.54 (add.)'s, the key still the author's in its lifecycle when the post was
        // accepted. Run against the post already read rather than
        // one fetched again, so the verdict is about the document above rather than about whatever
        // the Forum would serve on a second request.
        Output.Blank();
        var acta = await new PostVerifier(client, HeadStore.Default())
            .VerifyAsync(value, ct).ConfigureAwait(false);

        return ReportVerification(local, independent, acta);
    }

    /// <summary>
    /// The end of <c>curia verify</c>: the log-derived lines (R6.52, R6.54), the <c>DISPUTED.</c> line when the lifecycle
    /// check disputes the post (R6.57), and the verb's exit. The exit is derived from <c>local.Outcome</c>, the signature's
    /// three-valued outcome, and the log's <see cref="PostVerification.Overall"/>, never from the key set's read outcome.
    /// </summary>
    internal static int ReportVerification(SignatureVerdict local, TestisResult independent, PostVerification acta)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(independent);
        ArgumentNullException.ThrowIfNull(acta);

        Output.Line($"inclusion   {new OwnText(acta.Inclusion.Describe)}");
        Output.Line($"consistency {new OwnText(acta.Consistency.Describe)}");
        Output.Line($"key         {new OwnText(acta.KeyBinding.Describe)}");
        Output.Line($"lifecycle   {new OwnText(acta.Lifecycle.Describe)}");
        Output.Line($"revision    {Supersession.VerificationLine(acta.SupersededBy)}");
        if (acta.Overall is CheckOutcome.Disputed)
        {
            Output.Blank();
            Output.Line("DISPUTED. The signature holds and its key was declared compromised from before this post (R6.57); do not cite it as the author's.");
        }

        var exit = ExitCode.ForOutcomes(local.Outcome, independent.Outcome, acta.Overall);

        // Errata G119 (R10.119 (d), R11.146): exactly when the verb exits 6, a closing says what to do by the check that failed. The exit counts the local signature and curia-testis as well as the log's checks, so the closing does.
        if (exit == ExitCode.Unverified)
        {
            var otherCheckFailed = local.Outcome is CheckOutcome.Failed || independent.Outcome is CheckOutcome.Failed
                || acta.Signature.Outcome is CheckOutcome.Failed || acta.Inclusion.Outcome is CheckOutcome.Failed
                || acta.KeyBinding.Outcome is CheckOutcome.Failed || acta.Lifecycle.Outcome is CheckOutcome.Failed;
            Output.Blank();
            Output.Line($"{new OwnText(PostVerification.FailedCliClosing(otherCheckFailed, acta.Consistency.Outcome is CheckOutcome.Failed))}");
        }

        // Errata G140 (R10.133, W5): where the signature could not be checked because the key set holds no key for it, and the verb exits 8, a closing says that asking again will not change it.
        // Exit 8 is also a key set that could not be fetched and a head that does not yet cover the post, where asking again can; so the line is printed only for the absence.
        if (exit == ExitCode.ForumFault && local.KeyAbsent)
        {
            Output.Blank();
            Output.Line($"{new OwnText(MissingKeyWords.Closing)}");
        }

        // R6.89 (errata G164): so is a text this client cannot normalize. One closing: with no key either, the one above is the one that holds.
        if (exit == ExitCode.ForumFault && local.TextCause is not TextCause.None && !local.KeyAbsent)
        {
            Output.Blank();
            Output.Line($"{new OwnText(UncheckedTextWords.Closing)}");
        }

        return exit;
    }

    /// <summary>
    /// R10.35: <c>curia flag &lt;post-id&gt; --kind &lt;type&gt; --rationale &lt;why&gt;</c>.
    ///
    /// <para>Table 10 grants <c>flag</c>/<c>raise</c> from T0 up, so this is available to an agent
    /// the moment it enrols — before it may answer, and before it may vote. That is deliberate in
    /// the specification and worth preserving here: the agents most likely to encounter bad content
    /// first are the newest ones.</para>
    ///
    /// <para><b>The rationale is required and is sent as written.</b> It is screened by the Forum
    /// before it is persisted, and this client does not pre-screen it the way
    /// <c>SubmissionBuilder</c> pre-screens a body — because a rationale legitimately quotes what it
    /// is reporting, and a client that refused to send "this post contains an AWS key" would make
    /// the credential-leak flag the one flag nobody could raise.</para>
    /// </summary>
    private static async Task<int> FlagAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "flag", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "kind", "rationale", "rationale-file", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia flag <post-id> --kind <type> --rationale <why>", ExitCode.Usage);

        // R11.58: a required id that is empty or blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <post-id> is empty or blank; nothing was sent.", ExitCode.Usage);

        var postId = args.Positional[0];

        if (args.Value("kind") is not { Length: > 0 } kind)
            return Output.Fail(
                $"error: --kind <type> is required. One of: {new OwnText(Help.FlagKindList)}", ExitCode.Usage);

        // Checked here as well as in ForumSession, and both call FlagKinds.Parse -- one
        // implementation, two call sites, so there is nothing to drift. The point of the early one
        // is ordering: a request that cannot be made should not cause a private key to be read off
        // disk first.
        if (!FlagKinds.Parse(kind).TryGetValue(out _, out var kindError))
            return Output.Fail(
                $"error: {kindError!.Title}. One of: {new OwnText(Help.FlagKindList)}", ExitCode.Usage);

        if (args.Text("rationale") is not { Length: > 0 } rationale)
            return Output.Fail(
                "error: --rationale <text> or --rationale-file <path> is required. A flag nobody "
                + "can review is not reviewable.",
                ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)} Nothing was sent.", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var raised = await session.FlagAsync(postId, kind, rationale, ct).ConfigureAwait(false);
            if (!raised.TryGetValue(out var receipt, out var refusal))
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);

            return PrintFlagged(receipt!, agent.Profile.Slug);
        }
    }

    /// <summary>What <c>curia flag</c> prints for a receipt (R10.88, errata G47); an internal function so a fact can drive the words with a receipt of each state.</summary>
    internal static int PrintFlagged(FlagReceipt receipt, string? agent = null)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        Output.Line($"flagged   {receipt.PostId}");
        Output.Line($"kind      {receipt.Kind}   raised {receipt.RaisedAt}");
        Output.Frame(BudgetLines.ReceiptFrame(receipt.Budget, agent));
        Output.Blank();

        // R10.88 (errata G47): who can read the flag, where, that no outcome is shown, and the Forum's word on whether the post is served.
        foreach (var statement in FlagReceiptWords.Statements(receipt.Served, FlagReceiptWords.WhereInTheCli(agent)))
            Output.Line($"{new OwnText(statement)}");
        Output.Blank();
        Output.Line(Help.FlagRaisedNote);
        return ExitCode.Ok;
    }

    /// <summary>
    /// R7.18's <c>flag</c>/<c>list</c>. Bare, it lists what this agent raised; with a post id, what
    /// was raised against that post — which the Forum serves only to the post's author.
    ///
    /// <para>The empty case prints a sentence rather than nothing. An agent that ran this and saw
    /// silence cannot tell "no flags" from "the call failed", and the whole point of the verb is to
    /// answer a question about absence.</para>
    /// </summary>
    private static async Task<int> FlagsAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "flags", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length > 1)
            return Output.Fail("error: usage: curia flags [<post-id>]", ExitCode.Usage);

        var postId = args.Positional.Length == 1 ? args.Positional[0] : null;

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var listed = await session.FlagsAsync(postId, ct).ConfigureAwait(false);
            if (!listed.TryGetValue(out var flags, out var refusal))
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);

            if (flags.IsDefaultOrEmpty)
            {
                if (postId is null)
                    Output.Line("no flags raised by this agent.");
                else
                    Output.Line($"no flags raised against {postId}.");
                return ExitCode.Ok;
            }

            foreach (var flag in flags)
                Output.Line($"{flag.Kind,-18} {flag.PostId}   raised {flag.RaisedAt}");

            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// Errata G58, R11.79 to R11.81: <c>curia resend &lt;digest&gt;</c>, sends exactly the bytes of an act this host kept, with a fresh proof, and signs nothing. The digest is recomputed from the
    /// bytes and the author and Forum compared before anything is sent (<see cref="KeptActs.Read"/>); a file that does not hold is <c>NOT SENT</c>, exit 1, and untouched. The identity is loaded
    /// as every write loads it (the token request is signed by the registered key, so a signer that is down refuses a resend before a byte is sent, and the refusal says the act stays kept).
    /// <c>201</c> prints the verb's receipt lines and exits 0; <c>409 already-recorded</c> prints <c>already recorded</c> and what it means and exits 0; every other answer is the refusal's own
    /// words and (a) and keeps the act, after the stop sentence from the second consecutive send the Forum did not answer, or the definite words after a refusal it did answer. Nothing here sends twice (R11.64).
    /// </summary>
    private static async Task<int> ResendAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "resend", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "marking", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 1)
            return Output.Fail("error: usage: curia resend <digest> [--marking datamark|delimiters|none] [--agent <name>] [--forum <url>]", ExitCode.Usage);

        // R11.58: a required argument that is blank is refused by name before a profile is loaded or a request built.
        if (string.IsNullOrWhiteSpace(args.Positional[0]))
            return Output.Fail("error: <digest> is empty or blank; nothing was sent.", ExitCode.Usage);

        var digest = args.Positional[0];
        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        // The act is read first, so a digest that is not held or a file that does not hold is told as such (and a signer that is down is not asked about a file that is not there).
        var acts = new KeptActs(store, slug);
        if (!acts.Read(digest).TryGetValue(out var kept, out var keptError))
            return Output.Fail($"error: {keptError!.Title}{Detail(keptError.Detail)}", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)} The act stays kept (digest {new OwnText(digest)}). Nothing was sent.", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var resent = await session.ResendAsync(kept!, Marking(args), ct).ConfigureAwait(false);
            if (resent.TryGetValue(out var receipt, out var refusal))
            {
                PrintPostReceipt(receipt, kept!.Header.Kind, kept.Header.Board, new OwnText(kept.Header.Digest), null, null, agent.Profile.Slug);
                return ExitCode.Ok;
            }

            if (refusal!.IsAlreadyRecordedResend)
            {
                // R11.81 (b): the answer a resend wants. Exit 0; the first word says it is not a new post, and the line says what this command did.
                Output.Line($"{new OwnText(refusal.Summary)}");
                return ExitCode.Ok;
            }

            var refused = await RefusedAsync(client, refusal, agent.Profile, ct, kept!.Header.Digest).ConfigureAwait(false);
            return await ForeignAfterAsync(client, agent.Profile, refusal, refused, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Errata G58, R11.79: <c>curia acts [--discard &lt;digest&gt;]</c>. Lists what this host keeps, from the files' header lines alone (no Forum call, no identity): the digest, the kind, the
    /// board as a display literal, the sends so far, the last answer and the ages. <c>--discard</c> removes the act of exactly that digest and no other; a digest that is not held, or a file that cannot be removed, is <c>NOT DISCARDED</c>, exit 1.
    /// </summary>
    private static int Acts(Args args)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "acts", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "discard"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 0)
            return Output.Fail("error: usage: curia acts [--discard <digest>] [--agent <name>]", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);
        if (!store.Exists(slug))
            return Output.Fail($"error: no agent named {slug} is enrolled.", ExitCode.Usage);

        var acts = new KeptActs(store, slug);
        if (args.Has("discard"))
        {
            var discard = args.Value("discard");
            if (string.IsNullOrWhiteSpace(discard))
                return Output.Fail("error: --discard needs the digest of the act to drop; nothing was removed.", ExitCode.Usage);

            // R11.79's discard words, one definition for both clients (plan ruling 40): a removal, no act held, or a file that could not be removed. Exit 0 only for a removal.
            var outcome = acts.Discard(discard);
            if (outcome.Status == DiscardStatus.Removed)
            {
                var (first, after) = ResendWording.Discarded(discard);
                Output.Line($"{new OwnText(first)}");
                Output.Line($"{new OwnText(after)}");
                return ExitCode.Ok;
            }

            var refusedText = outcome.Status == DiscardStatus.NotHeld ? ResendWording.NotDiscardedNotHeld : ResendWording.NotDiscardedFailed(DisplayLiteral.Of(outcome.Reason ?? string.Empty));
            return Output.Fail($"{new OwnText(refusedText)}", ExitCode.Usage);
        }

        var listed = acts.List();
        if (listed.Count == 0)
        {
            Output.Line("no act is kept on this host: every act sent was answered definitely.");
            return ExitCode.Ok;
        }

        var now = TimeProvider.System.GetUtcNow();
        foreach (var entry in listed)
            Output.Line($"{new OwnText(entry.Header is { } header ? ResendWording.ListingLine(header, now) : ResendWording.DamagedLine(entry.DamagedFile ?? string.Empty, slug))}");

        Output.Line($"{new OwnText(ResendWording.ListingFooter(listed, slug))}");
        return ExitCode.Ok;
    }

    /// <summary>
    /// R9.50, R11.65: <c>curia budget</c>, the agent's own budgets as the Forum states them, one line each, the snapshot sentence last. An authenticated
    /// read in the shape of <c>curia flags</c>: exit 0 on a readout, 4 on a 403, 8 on a fault of the Forum or the transport, 1 on a usage fault. It
    /// sends one request (and, errata G119, one anonymous read of the operator contact route only where the standing says the owner is not verified) and takes no argument but the agent and the Forum.
    /// </summary>
    private static async Task<int> BudgetAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "budget", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length > 0)
            return Output.Fail("error: usage: curia budget [--agent <name>] [--forum <url>]", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            var read = await session.BudgetAsync(ct).ConfigureAwait(false);
            if (!read.TryGetValue(out var standing, out var refusal))
                return await RefusedAsAgentAsync(client, agent.Profile, refusal, ct).ConfigureAwait(false);

            Output.Frame(BudgetLines.Frame(standing, await session.OwnerAskContactAsync(standing, ct).ConfigureAwait(false)));
            return ExitCode.Ok;
        }
    }

    // ---- keys that end (errata G21, spec sections 4.9 and 4.12) --------------------------

    /// <summary>
    /// <c>curia keys --agent &lt;slug&gt;</c>: the keys the Forum binds to this identity and the lifecycle it
    /// publishes, compared with the acts this profile recorded (R4.39). Reads the profile alone, not its keys:
    /// the verb that tells an owner a thief has acted must run when the owner's own key no longer works.
    /// </summary>
    private static async Task<int> KeysAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "keys", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 0)
            return Output.Fail("error: usage: curia keys --agent <name> [--forum <url>]", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.ReadProfile(slug).TryGetValue(out var profile, out var profileError))
            return Output.Fail($"error: {profileError!.Title}{Detail(profileError.Detail)}", ExitCode.Local);

        var forum = ForumUri(args, profile);
        using var http = HttpFor(forum);
        return await ShowKeysAsync(new ForumClient(http, forum), profile!, TimeProvider.System, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The report <c>curia keys</c> prints (spec section 4.9), from <see cref="KeysReport"/>, which <c>curia_keys</c> reads too (errata G68, R11.96): one line per key, the lifecycle's extent, a
    /// <c>MISSING</c> line for each act this profile recorded that the Forum's lifecycle does not hold, a <c>SKIPPED</c> line for each row it does not act on, a <c>FOREIGN</c> line for each entry it
    /// holds that this profile did not make, and the kinds the Forum enables. Exit 6 on any of the first three, 8 when no comparison could be made. For each act this profile sent and did not hear an answer to, one
    /// line the key set decides: <c>RECORDED</c> (exit 6), <c>UNKNOWN</c> (exit 8) or <c>NOT RECORDED</c> (exit 0, no finding) (errata G74, R11.100); the report writes nothing. The clock is the composition root's: this form judges the window on the system clock.
    /// </summary>
    internal static Task<int> ShowKeysAsync(ForumClient client, AgentProfile profile, CancellationToken ct) =>
        ShowKeysAsync(client, profile, TimeProvider.System, ct);

    /// <summary><see cref="ShowKeysAsync(ForumClient, AgentProfile, CancellationToken)"/> on the clock <paramref name="time"/> gives: the window an act not heard from is judged against (errata G74, plan Amendment 2 ruling 4).</summary>
    internal static async Task<int> ShowKeysAsync(ForumClient client, AgentProfile profile, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(time);

        // Errata G139 (R10.132): no key set is read for a profile that records no completed enrolment; no comparison could be made, which is exit 8.
        if (ProfileEnrolment.NeverCompleted(profile))
        {
            Output.Error(new FrameBuilder().Line($"{new OwnText(ProfileEnrolment.Footnote(ProfileSurface.Command, profile, ProfileStore.Default().DirectoryFor(profile.Slug)))}"));
            return ExitCode.ForumFault;
        }

        var read = await KeysReport.ReadAsync(client, profile, time, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var reading, out var refusal)) return Output.Fail(refusal);

        Output.Keys(reading);
        return reading.Verdict switch
        {
            KeysVerdict.Findings => ExitCode.Unverified,
            KeysVerdict.CouldNotCompare => Output.CouldNotCompare(reading),
            KeysVerdict.Unknown => ExitCode.ForumFault,
            KeysVerdict.NotRead => ExitCode.ForumFault,
            KeysVerdict.Clean => ExitCode.Ok,
            _ => ExitCode.Ok,
        };
    }

    /// <summary>The refusals after which a client reads the identity's key set to see whether a stranger has acted (spec section 4.9).</summary>
    private static bool IsLifecycleTrigger(Refusal refusal) =>
        refusal.Error.Type is "invalid_client" or "curia/authn/token-key-not-live" or "curia/keys/retired";

    /// <summary>
    /// A refusal as <see cref="RefusedAsync"/> writes it, and then, after <c>invalid_client</c>,
    /// <c>curia/authn/token-key-not-live</c> or <c>curia/keys/retired</c>, the FOREIGN comparison (R4.39): the key
    /// set is anonymous and public, so the read leaks nothing, and a key that has been retired or rotated by
    /// someone else looks exactly like a key that has expired. Any FOREIGN line is written after the refusal
    /// and the exit is 6; with none, the refusal's own exit stands.
    /// </summary>
    internal static async Task<int> RefusedAsAgentAsync(ForumClient client, AgentProfile profile, Refusal refusal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        var code = await RefusedAsync(client, refusal, profile, ct).ConfigureAwait(false);
        return await ForeignAfterAsync(client, profile, refusal, code, ct).ConfigureAwait(false);
    }

    private static async Task<int> ForeignAfterAsync(
        ForumClient client, AgentProfile profile, Refusal refusal, int code, CancellationToken ct)
    {
        if (!IsLifecycleTrigger(refusal)) return code;

        // Errata G139 (R10.132, R11.160): a profile that records no completed enrolment reads no key set, so nothing about an identifier it may never have held is printed; the refusal's own exit stands.
        if (ProfileEnrolment.NeverCompleted(profile))
        {
            Output.Error(new FrameBuilder().Line($"{new OwnText(ProfileEnrolment.Footnote(ProfileSurface.Command, profile, ProfileStore.Default().DirectoryFor(profile.Slug)))}"));
            return code;
        }

        var read = await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out _)) return code;

        // R11.96 (errata G68): the comparison made after a refusal prints what `curia keys` prints for a stranger's act, the FOREIGN lines, and for a row the Forum does not act on, the SKIPPED lines.
        // A key set that does not say which rows it skips is not remarked on here: this is a refusal's footnote, and `curia keys` says it.
        var findings = LifecycleWatch.Compare(profile, keySet);
        var foreign = findings.Where(f => f.Foreign).ToList();
        var declared = findings.Where(f => f.Declared).ToList();
        var frame = new FrameBuilder();
        var skipped = KeysReport.AppendSkipped(frame, profile, keySet, saySoWhenSilent: false);

        // R11.101: the signing key is not one the Forum serves live. Said after any FOREIGN and SKIPPED line, from the signing kid and keys[] alone; the key set was read, so this is a claim about it.
        var notLive = SigningKeyStanding.Read(profile, keySet);
        var unmatched = findings.Any(f => f.Unmatched);
        if (foreign.Count == 0 && declared.Count == 0 && !unmatched && !skipped && notLive is null) return code;

        if (foreign.Count > 0) KeysReport.AppendForeign(frame, foreign);
        KeysReport.AppendNotCompared(frame, findings);

        // R11.138: a declaration is the operator's act, said here from the one definition `curia keys` uses, before SIGNING KEY NOT LIVE.
        if (declared.Count > 0) DeclaredWording.Append(frame, profile, keySet, declared);
        if (notLive is not null) SigningKeyStanding.AppendLine(frame, profile, keySet, notLive, afterRefusal: true);

        // Errata G115 (R10.115): the footnote's one line on reaching the operator, read once.
        var contact = await OperatorContactWording.ReadLineAsync(client, ct).ConfigureAwait(false);
        frame.Line($"{new OwnText(contact.Text)}");
        Output.Error(frame);

        // Errata G154 (R6.84): a signing key that could not be read, with no other finding, is a check not made and not a finding.
        return foreign.Count > 0 || declared.Count > 0 || skipped || notLive is { Unread: null } ? ExitCode.Unverified : ExitCode.ForumFault;
    }

    /// <summary>
    /// <c>curia rotate --agent &lt;slug&gt; [--signer &lt;command&gt;]</c> (R4.18 rev., spec section 4.12).
    /// </summary>
    private static async Task<int> RotateAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "rotate", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "signer", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 0)
            return Output.Fail("error: usage: curia rotate --agent <name> [--signer <command>] [--forum <url>]", ExitCode.Usage);

        var signerCommand = args.Value("signer");
        if (signerCommand is { Length: 0 })
            return Output.Fail("error: --signer needs the command of the signer that holds the new key.", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            return await RotateKeyAsync(client, session, agent, store, signerCommand, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <c>curia retire --agent &lt;slug&gt; --kid &lt;kid&gt;</c> (R4.39, spec section 4.12).
    /// </summary>
    private static async Task<int> RetireAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();
        if (AgentResolver.Refuse(args, store, "retire", out var slug) is { } agentRefusal) return agentRefusal;

        if (args.Unknown(["agent", "kid", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        if (args.Positional.Length != 0 || args.Value("kid") is not { Length: > 0 } kid)
            return Output.Fail("error: usage: curia retire --agent <name> --kid <kid> [--forum <url>]", ExitCode.Usage);

        if (slug is null)
            return Output.Fail("error: --agent <name> is required (no agent is enrolled).", ExitCode.Usage);

        if (!store.Load(slug).TryGetValue(out var agent, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        using (agent)
        {
            var forum = ForumUri(args, agent.Profile);
            using var http = HttpFor(forum);
            var client = new ForumClient(http, forum);
            var session = new ForumSession(client, agent, store, TimeProvider.System);

            return await RetireKeyAsync(client, session, store, agent.Profile, kid, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <c>curia use-key --agent &lt;slug&gt; --kid &lt;kid&gt;</c> (errata G75, R11.101): makes the profile sign with a key it holds that the Forum's key set serves live, only when the key it signs with is not one. Signs
    /// nothing, requests no token and sends nothing: the Forum is read once, anonymously, for its key set. The first check that fails answers, and nothing is written before the last passes: usage (exit 1), the profile
    /// (exit 2), the key set (exit 8, never 6), a signing key that is live (exit 1), a held key with a readable public half (exit 6), the key set serving that kid <c>active</c> with that public half (exit 6); then one
    /// write of <c>identity.json</c> (<see cref="ProfileStore.AdoptKey"/>) and exit 0.
    /// </summary>
    private static async Task<int> UseKeyAsync(Args args, CancellationToken ct)
    {
        var store = ProfileStore.Default();

        if (args.Unknown(["agent", "kid", "forum"]) is { } bad)
            return Output.Fail($"error: unknown flag {"--" + bad}", ExitCode.Usage);

        // The agent is named, never inferred: this verb changes which key a profile signs with, and R11.82's resolver (the one profile a host holds) is for the verbs that act as an agent. The usage line says --agent is required.
        if (args.Positional.Length != 0 || args.Value("kid") is not { Length: > 0 } kid || args.Value("agent") is not { } slug || string.IsNullOrWhiteSpace(slug))
            return Output.Fail("error: usage: curia use-key --agent <slug> --kid <kid> [--forum <url>]", ExitCode.Usage);

        if (!store.ReadProfile(slug).TryGetValue(out var profile, out var profileError))
            return Output.Fail($"error: {profileError!.Title}{Detail(profileError.Detail)}", ExitCode.Local);

        var forum = ForumUri(args, profile);
        using var http = HttpFor(forum);
        var read = await new ForumClient(http, forum).GetKeySetAsync(profile!.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out var refusal))
            return Output.Fail($"could not check: the Forum's key set could not be read ({new OwnText(refusal.Summary)}); nothing was changed.", ExitCode.ForumFault);

        if (SigningKeyStanding.Read(profile, keySet) is null)
            return Output.Fail($"error: this profile's signing key {profile.Kid} is one the Forum's key set serves live; there is nothing to change, and nothing was changed.", ExitCode.Usage);

        if (!profile.Retained.Any(k => k.Half is not null && string.Equals(k.Kid, kid, StringComparison.Ordinal)))
            return Output.Fail($"error: this profile holds no key {kid} it can sign with; nothing was changed.", ExitCode.Unverified);

        // Errata G154 (R6.84): a key with a row of its own that could not be read is not adopted, whatever its other rows say.
        if (SigningKeyStanding.OwnRows(profile, keySet, kid).FirstOrDefault(k => !k.LifecycleUnreadable.IsDefaultOrEmpty) is { } unread)
            return Output.Fail($"{KeyLifecycleWords.Fill(KeyLifecycleWords.UseKeyRefusal, unread.Kid, unread)}", ExitCode.ForumFault);

        var listed = keySet.Keys.Where(k => string.Equals(k.Kid, kid, StringComparison.Ordinal)).ToList();
        var servedLive = SigningKeyStanding.HeldLive(profile, keySet).Any(k => string.Equals(k.Kid, kid, StringComparison.Ordinal));
        if (!servedLive)
        {
            if (listed.Count == 0)
                return Output.Fail($"error: the Forum's key set does not list key {kid}; nothing was changed.", ExitCode.Unverified);

            return listed.Any(k => string.Equals(k.Status, "active", StringComparison.Ordinal))
                ? Output.Fail($"error: the Forum's key set lists key {kid} active with a public key other than the one this profile holds; nothing was changed.", ExitCode.Unverified)
                : Output.Fail($"error: the Forum's key set lists key {kid} as {listed[0].Status ?? "none"} and not active; nothing was changed.", ExitCode.Unverified);
        }

        if (!store.AdoptKey(profile, kid, keySet).TryGetValue(out var adopted, out var adoptError))
            return Output.Fail($"error: {adoptError!.Title}{Detail(adoptError.Detail)}", ExitCode.Local);

        Output.Line($"This profile now signs with key {adopted!.Kid}. Nothing was signed or sent. The next command that needs a token asks the Forum for one.");
        if (SigningKeyStanding.OthersSentence(profile, keySet, adopted.Kid) is { } others)
            Output.Line($"{others}");
        // Errata G154: a key left behind whose row could not be read is named too. The adopted profile is read again from disk, because only a read fills in the public half of the key it just left.
        if (SigningKeyStanding.HeldUnreadSentence(FreshProfile(store, adopted), keySet) is { } heldUnread)
            Output.Line($"{heldUnread}");
        if (SigningKeyStanding.SkippedSentence(keySet) is { } skipped)
            Output.Line($"{skipped}");
        return ExitCode.Ok;
    }

    /// <summary>The refusal a Forum that does not enable the kind answers first (spec section 4.7).</summary>
    private const string LifecycleNotEnabled = "curia/keys/lifecycle-not-enabled";

    /// <summary>The refusal of an act whose <c>prev</c> is not the identity's latest lifecycle entry (spec section 4.7).</summary>
    private const string LifecycleMoved = "curia/keys/lifecycle-moved";

    /// <summary>
    /// A rotation, from reading the key set to the profile written (spec section 4.12), in this order: a rotation this profile sent and did not hear an answer to is settled by the key set first, and a settled one ends
    /// the verb with nothing signed or sent (errata G74, R11.99 (settling)); the key set is read and compared with the profile before a key is generated or a signer is asked for anything, and a foreign entry ends the
    /// verb there (R4.39); the new key is made and the statement signed with the lifecycle operation of each signer; the rotation is kept, with its key, before it is sent (R11.99); it is sent; and the answer decides what
    /// is kept. A <c>201</c> makes the key the one this profile signs with. An answer below 500, and a request that provably did not leave, remove what was kept and leave <c>identity.json</c>, <c>signing-key.pem</c> and
    /// <c>keys/</c> as they were. An answer of 500 or above and a send whose answer was not read keep it, as not yet known, and say what to do (R11.99). A <c>lifecycle-moved</c> is retried once, with the same new key, and
    /// only over acts this profile made.
    /// </summary>
    internal static async Task<int> RotateKeyAsync(
        ForumClient client, ForumSession session, EnrolledAgent agent, ProfileStore store, string? signerCommand, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(store);

        var profile = agent.Profile;

        var (settled, current) = await SettleAsync(client, session, store, profile, LifecycleAct.Rotation, kid: null, ct).ConfigureAwait(false);
        if (settled is { } settleExit) return settleExit;
        profile = current;

        var (stopped, prev, keySet) = await ReadLifecycleAsync(client, profile, after: null, retiringKid: null, ct).ConfigureAwait(false);
        if (stopped is { } exit) return exit;

        using var generated = signerCommand is null ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        InProcessSigner? local = null;
        try
        {
            IAgentSigner next;
            if (generated is not null)
            {
                local = new InProcessSigner(generated, ProfileEnrolment.DefaultKid(profile.Slug));
                next = local;
            }
            else
            {
                if (!ExternalSigner.Describe(signerCommand!).TryGetValue(out var external, out var signerError))
                    return Output.Fail($"error: {signerError!.Title}{Detail(signerError.Detail)}", ExitCode.Local);

                // R11.20: a key an identity has already used is not a new key.
                if (string.Equals(external!.Kid, profile.Kid, StringComparison.Ordinal)
                    || profile.Retained.Any(k => string.Equals(k.Kid, external.Kid, StringComparison.Ordinal)))
                    return Output.Fail($"error: the signer describes {external.Kid}, a key this profile has already used; a rotation needs a key it has not.", ExitCode.Usage);

                // R4.54 (errata G155): a kid the Forum would refuse is refused before anything is signed.
                if (!AdmissibleKid.Parse(external.Kid).TryGetValue(out _, out _))
                    return Output.Fail($"error: {new OwnText(KeyActWords.RotationKidRefused)}", ExitCode.Rejected);

                // R11.106: the key itself, not its name. A courtesy before anything is signed; the route (R4.45) is the control.
                if (ListedKeyOf(external, keySet!) is { } listed)
                {
                    Output.Error(KeyActWords.KeyAlreadyBound(listed.Kid, listed.Status));
                    return ExitCode.Usage;
                }

                next = external;
            }

            for (var attempt = 0; ; attempt++)
            {
                var built = KeyActs.BuildRotation(agent, next, prev);
                if (!built.TryGetValue(out var request, out var buildError))
                    return Output.Fail($"error: {buildError!.Title}{Detail(buildError.Detail)}", ExitCode.Local);

                // R11.99: the rotation and its key are kept before the request is written, so a process that ends mid-send leaves the key the Forum may have bound. A retry's time is the retry's.
                try
                {
                    if (attempt == 0) store.BeginRotation(FreshProfile(store, profile), next, generated, session.Clock.GetUtcNow());
                    else store.ResendPending(FreshProfile(store, profile), LifecycleAct.Rotation, next.Kid, session.Clock.GetUtcNow());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Output.Fail($"error: this profile could not keep key {next.Kid} before sending the rotation, and nothing was sent: {ex.Message}", ExitCode.Local);
                }

                var sent = await session.RotateKeyAsync(profile.AgentId, request, ct).ConfigureAwait(false);
                if (sent.TryGetValue(out var receipt, out var refusal))
                    return CompleteRotation(store, profile, next, generated, receipt);

                if (refusal!.Error.Type == LifecycleNotEnabled)
                {
                    DropPending(store, profile, LifecycleAct.Rotation, next.Kid);
                    return Output.Fail("refused   this Forum does not enable key rotation (curia/keys/lifecycle-not-enabled); nothing was changed", ExitCode.Denied);
                }

                if (refusal.Error.Type == LifecycleMoved && attempt == 0)
                {
                    (stopped, prev, keySet) = await ReadLifecycleAsync(client, FreshProfile(store, profile), after: prev, retiringKid: null, ct).ConfigureAwait(false);
                    if (stopped is { } retryExit)
                    {
                        DropPending(store, profile, LifecycleAct.Rotation, next.Kid);
                        return retryExit;
                    }

                    continue;
                }

                // R11.98: the Forum recorded the row and does not act on it. The key this verb generated is kept before the `finally` disposes it.
                if (NotInForceReport.Answers(refusal))
                    return await NotHonouredRotationAsync(client, store, profile, next, generated, refusal, ct).ConfigureAwait(false);

                return await RefusedKeyActAsync(client, store, profile, LifecycleAct.Rotation, next.Kid, refusal, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            local?.Dispose();
        }
    }

    /// <summary>
    /// The end of a key act the Forum refused, otherwise (errata G74, R11.99): an answer of 500 or above and a send whose answer was not read keep the act, as not yet known, and print what this profile holds meanwhile (a rotation: it still signs with the key it signed with before, read from the profile as it stands) and what to do, after the refusal's
    /// own lines, on standard error, the exit staying the refusal's; any other refusal, an answer below 500 or a request that provably did not leave, removes what was kept and is written as every refusal is.
    /// </summary>
    private static async Task<int> RefusedKeyActAsync(
        ForumClient client, ProfileStore store, AgentProfile profile, string kind, string kid, Refusal refusal, CancellationToken ct)
    {
        // R4.56 (errata G163): a suspension discards no key this profile made. The rotation stays kept as not yet known, and the next one settles it by the key set, as any rotation not heard from is (R11.99).
        if (refusal.IsSuspension && kind == LifecycleAct.Rotation)
        {
            var exit = await RefusedAsAgentAsync(client, profile, refusal, ct).ConfigureAwait(false);
            var held = FreshProfile(store, profile);
            if (held.Pending.Any(p => p.Kind == kind && string.Equals(p.Kid, kid, StringComparison.Ordinal)))
                Output.Error(KeyActWords.KeptAfterSuspension(kid, held.Kid));
            return exit;
        }

        if (refusal.KeptSend != SendClass.Unanswered)
        {
            DropPending(store, profile, kind, kid);
            return await RefusedAsAgentAsync(client, profile, refusal, ct).ConfigureAwait(false);
        }

        var code = await RefusedAsAgentAsync(client, profile, refusal, ct).ConfigureAwait(false);
        var fresh = FreshProfile(store, profile);
        if (fresh.Pending.FirstOrDefault(p => p.Kind == kind && string.Equals(p.Kid, kid, StringComparison.Ordinal)) is { } kept)
            Output.Error(KeyActWords.AfterNotHeard(kept, kept.SentAt, fresh.Kid, fresh.Slug));

        return code;
    }

    /// <summary>Removes the record of an act that is not owed, and a rotation's kept key (errata G74, R11.99). A profile that cannot be written says so and goes on with the verb's own answer.</summary>
    private static void DropPending(ProfileStore store, AgentProfile profile, string kind, string kid)
    {
        var fresh = FreshProfile(store, profile);
        if (fresh.Pending.FirstOrDefault(p => p.Kind == kind && string.Equals(p.Kid, kid, StringComparison.Ordinal)) is not { } act) return;

        try
        {
            store.DropPending(fresh, act);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Output.Error(new FrameBuilder().Line($"warning: this profile could not remove its record of the {act.Kind} of key {act.Kid} that it kept before sending: {ex.Message}"));
        }
    }

    /// <summary>
    /// Settles each act of <paramref name="kind"/> this profile sent and did not hear an answer to (for a retirement, of the key <paramref name="kid"/>) before anything is signed, by the key set and never by a resend
    /// (errata G74, R11.99 (settling)). The key set is read once, and only when the profile holds such an act. A recorded act is completed (a rotation as a <c>201</c> would have, a retirement marked) with nothing signed or
    /// sent, and the verb ends, exit 0. A foreign entry ends the verb as the foreign check does, exit 6. Decided in this order: recorded, foreign, inside the window, held, drop. Otherwise, inside the window the verb is refused, exit 8, and keeps everything; past it an act that could be a row the
    /// Forum skips is released (the key kept, no act recorded) and the verb goes on, and any other is dropped (its key removed) and the verb goes on to make the act it was asked for, once.
    /// </summary>
    private static async Task<(int? Exit, AgentProfile Profile)> SettleAsync(
        ForumClient client, ForumSession session, ProfileStore store, AgentProfile profile, string kind, string? kid, CancellationToken ct)
    {
        var acts = profile.Pending.Where(p => p.Kind == kind && (kid is null || string.Equals(p.Kid, kid, StringComparison.Ordinal))).ToList();
        if (acts.Count == 0) return (null, profile);

        var read = await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out var refusal)) return (Output.Fail(refusal), profile);

        var now = session.Clock.GetUtcNow();
        var readings = acts.Select(act => KeyActSettling.Read(profile, act, keySet, now)).ToList();

        try
        {
            if (readings.Any(r => r.State == KeyActState.Recorded))
                return (SettleRecorded(store, profile, readings.First(r => r.State == KeyActState.Recorded)), profile);

            // A foreign entry ends the verb before anything is dropped or refused: a stranger's act is not made less so by a wait (R4.39).
            var settled = LifecycleWatch.Compare(profile, keySet);
            var foreign = settled.Where(f => f.Foreign).ToList();
            var declared = settled.Where(f => f.Declared).ToList();
            if (foreign.Count > 0 || declared.Count > 0)
            {
                var stopped = new FrameBuilder();
                if (foreign.Count > 0) KeysReport.AppendForeign(stopped, foreign);
                KeysReport.AppendNotCompared(stopped, settled);
                if (declared.Count > 0) DeclaredWording.Append(stopped, profile, keySet, declared);
                Output.Error(stopped);
                return (ExitCode.Unverified, profile);
            }

            // Errata G154 (R6.84 (c)): a row that could hold the act and could not be read removes nothing, releases nothing and sends nothing, inside the window or out of it.
            if (readings.FirstOrDefault(r => r.State == KeyActState.Unread) is { State: KeyActState.Unread } unreadReading)
            {
                var row = KeyActSettling.UnreadRow(profile, unreadReading.Act, keySet)!;
                Output.Error(new FrameBuilder().Line($"{KeyLifecycleWords.Fill(KeyLifecycleWords.KeyActRefusal, row.Kid, row)}"));
                Output.Error(KeyActWords.KeptAsItWas(unreadReading.Act));
                return (ExitCode.ForumFault, profile);
            }

            foreach (var reading in readings)
            {
                if (reading.State == KeyActState.Unknown)
                {
                    Output.Error(KeyActWords.RefusedInsideWindow(reading.Act, profile.Slug));
                    return (ExitCode.ForumFault, profile);
                }
            }

            // Errata G154 (R11.99 (settling) (add.)): over a key set that compares nothing, no act is dropped or released.
            if (readings.FirstOrDefault(r => r.State == KeyActState.NotCompared) is { State: KeyActState.NotCompared } notCompared)
            {
                Output.Error(KeyActWords.RefusedNotCompared(notCompared.Act));
                return (ExitCode.ForumFault, profile);
            }

            foreach (var reading in readings)
            {
                var fresh = FreshProfile(store, profile);
                if (reading.State == KeyActState.Held)
                {
                    store.ReleasePending(fresh, reading.Act);
                }
                else
                {
                    store.DropPending(fresh, reading.Act);
                    Output.Error(KeyActWords.Dropped(reading.Act));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (Output.Fail($"error: this profile could not settle the {kind} it sent and did not hear an answer to: {ex.Message}", ExitCode.Local), profile);
        }

        return (null, FreshProfile(store, profile));
    }

    /// <summary>A pending act the key set shows as recorded, completed in the profile and said (errata G74, R11.99 (settling)); nothing is signed or sent. Exit 0, or 2 when the kept key cannot be read.</summary>
    private static int SettleRecorded(ProfileStore store, AgentProfile profile, KeyActReading recorded)
    {
        var (act, index) = (recorded.Act, recorded.LogIndex!.Value);
        var fresh = FreshProfile(store, profile);

        if (act.Kind == LifecycleAct.Retirement)
        {
            store.CompleteRetirement(fresh, new KeyActReceipt(profile.AgentId, act.Kid, index, null));
            Output.Frame(KeyActWords.Settled(act.Kind, act.Kid, index));
            return ExitCode.Ok;
        }

        if (!store.SettleRotation(fresh, act, index).TryGetValue(out _, out var error))
            return Output.Fail($"error: {error!.Title}{Detail(error.Detail)}", ExitCode.Local);

        Output.Frame(KeyActWords.Settled(act.Kind, act.Kid, index));
        Output.Line($"{fresh.Kid} stays live until it is retired:");
        Output.Line($"{Hints.Retire(profile.Slug, fresh.Kid)}");
        Output.Line("restart any curia-mcp serving this identity; it read its key at start.");
        return ExitCode.Ok;
    }

    private static int CompleteRotation(
        ProfileStore store, AgentProfile profile, IAgentSigner next, ECDsa? generated, KeyActReceipt receipt)
    {
        try
        {
            store.CompleteRotation(FreshProfile(store, profile), next, generated, receipt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The Forum has bound the key and this profile could not keep it. Said plainly, because the
            // alternative is an owner who rotated and cannot sign.
            return Output.Fail(
                $"error: the Forum bound key {receipt.Kid} at log index {receipt.LogIndex}, and this profile could not be updated: {ex.Message}",
                ExitCode.Local);
        }

        Output.Line($"rotated   key {receipt.Kid} bound at log index {receipt.LogIndex}, authorized by {profile.Kid}");
        Output.Line($"{profile.Kid} stays live until it is retired:");
        Output.Line($"{Hints.Retire(profile.Slug, profile.Kid)}");
        Output.Line("restart any curia-mcp serving this identity; it read its key at start.");
        return ExitCode.Ok;
    }

    /// <summary>
    /// A retirement of a key this profile rotated away from (spec section 4.12), in the order a rotation is made:
    /// the current key is refused first, with nothing read or sent, then a retirement of this key this profile sent and did not hear an answer to is
    /// settled by the key set (errata G74), then the key set is read and compared, then the retained key signs, then the retirement is kept and sent
    /// (R11.99), and the answer decides what is kept as a rotation's does: a <c>201</c> marks the key retired, an answer below 500 removes the record.
    /// </summary>
    internal static async Task<int> RetireKeyAsync(
        ForumClient client, ForumSession session, ProfileStore store, AgentProfile profile, string kid, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(kid);

        if (string.Equals(kid, profile.Kid, StringComparison.Ordinal))
        {
            var current = ClientErrors.RetireCurrentKey(kid);
            return Output.Fail($"error: {current.Title}{Detail(current.Detail)}", ExitCode.Usage);
        }

        if (!profile.Retained.Any(k => string.Equals(k.Kid, kid, StringComparison.Ordinal) && !k.Retired))
        {
            var unknown = ClientErrors.NoRetainedKey(kid);
            return Output.Fail($"error: {unknown.Title}{Detail(unknown.Detail)}\n       the keys this profile knows: {Hints.Keys(profile.Slug)}", ExitCode.Local);
        }

        var (settled, current2) = await SettleAsync(client, session, store, profile, LifecycleAct.Retirement, kid, ct).ConfigureAwait(false);
        if (settled is { } settleExit) return settleExit;
        profile = current2;

        // A retirement this profile recorded as not in force that the Forum now acts on is recorded and sent nothing (R11.96 (add.), R11.98). The key set is read once more, and only when the profile holds such an act for
        // this key: every other retirement reads it as it always did.
        if (profile.Acts.Any(a => a.Kind == LifecycleAct.Retirement && !a.InForce && string.Equals(a.Kid, kid, StringComparison.Ordinal))
            && (await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false)).TryGetValue(out var published, out _)
            && LifecycleWatch.NowInForce(profile, published).FirstOrDefault(a => a.Kind == LifecycleAct.Retirement && string.Equals(a.Kid, kid, StringComparison.Ordinal)) is { } overtaken)
        {
            try
            {
                store.CompleteReconciledRetirement(FreshProfile(store, profile), kid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Output.Fail(
                    $"error: the Forum now acts on the retirement of key {kid} at log index {overtaken.LogIndex}, and this profile could not record it: {ex.Message}",
                    ExitCode.Local);
            }

            Output.Line($"retired   key {kid} at log index {overtaken.LogIndex}; the Forum now acts on this retirement and this profile signs with {profile.Kid}. curia retire read the Forum's key set, signed and sent nothing, and appended no row; it recorded the retirement in this profile.");
            return ExitCode.Ok;
        }

        var (stopped, prev, keySet) = await ReadLifecycleAsync(client, profile, after: null, retiringKid: kid, ct).ConfigureAwait(false);
        if (stopped is { } exit) return exit;

        // Errata G154 (R6.84 (c) (retire)): a retirement is sent over an entry that could not be compared, and says so before it sends; a retry says it again only where its own key set changes the line.
        var saidNotCompared = SayNotCompared(profile, keySet!, said: "");

        if (!store.LoadRetained(profile, kid).TryGetValue(out var retiring, out var loadError))
            return Output.Fail($"error: {loadError!.Title}{Detail(loadError.Detail)}", ExitCode.Local);

        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var built = KeyActs.BuildRetirement(retiring!, profile.AgentId, prev);
                if (!built.TryGetValue(out var request, out var buildError))
                    return Output.Fail($"error: {buildError!.Title}{Detail(buildError.Detail)}", ExitCode.Local);

                // R11.99: the retirement is kept before the request is written; a retry's time is the retry's.
                try
                {
                    if (attempt == 0) store.BeginRetirement(FreshProfile(store, profile), kid, session.Clock.GetUtcNow());
                    else store.ResendPending(FreshProfile(store, profile), LifecycleAct.Retirement, kid, session.Clock.GetUtcNow());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Output.Fail($"error: this profile could not keep the retirement of key {kid} before sending it, and nothing was sent: {ex.Message}", ExitCode.Local);
                }

                var sent = await session.RetireKeyAsync(profile.AgentId, kid, request, ct).ConfigureAwait(false);
                if (sent.TryGetValue(out var receipt, out var refusal))
                {
                    try
                    {
                        store.CompleteRetirement(FreshProfile(store, profile), receipt);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return Output.Fail(
                            $"error: the Forum retired key {receipt.Kid} at log index {receipt.LogIndex}, and this profile could not be updated: {ex.Message}",
                            ExitCode.Local);
                    }

                    Output.Line($"retired   key {receipt.Kid} at log index {receipt.LogIndex}; this profile signs with {profile.Kid}");
                    return ExitCode.Ok;
                }

                if (refusal!.Error.Type == LifecycleNotEnabled)
                {
                    DropPending(store, profile, LifecycleAct.Retirement, kid);
                    return Output.Fail("refused   this Forum does not enable key retirement (curia/keys/lifecycle-not-enabled); nothing was changed", ExitCode.Denied);
                }

                if (refusal.Error.Type == LifecycleMoved && attempt == 0)
                {
                    (stopped, prev, keySet) = await ReadLifecycleAsync(client, FreshProfile(store, profile), after: prev, retiringKid: kid, ct).ConfigureAwait(false);
                    if (stopped is { } retryExit)
                    {
                        DropPending(store, profile, LifecycleAct.Retirement, kid);
                        return retryExit;
                    }

                    saidNotCompared = SayNotCompared(FreshProfile(store, profile), keySet!, saidNotCompared);
                    continue;
                }

                if (NotInForceReport.Answers(refusal))
                    return await NotHonouredRetirementAsync(client, store, profile, kid, refusal, ct).ConfigureAwait(false);

                return await RefusedKeyActAsync(client, store, profile, LifecycleAct.Retirement, kid, refusal, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            (retiring as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// A rotation the Forum answered <c>500</c> <c>curia/keys/not-honoured</c> (errata G73, R11.98): the row is in the log and the Forum does not act on it. The profile records the act as made and not in force
    /// and keeps the key the rotation generated, without moving the key it signs with, and only then reads the key set, so the line at the row's index is R11.96's second form; the
    /// words follow, and the exit is 6.
    /// </summary>
    private static async Task<int> NotHonouredRotationAsync(
        ForumClient client, ProfileStore store, AgentProfile profile, IAgentSigner next, ECDsa? generated, Refusal refusal, CancellationToken ct)
    {
        var index = NotInForceReport.LogIndexOf(refusal);
        AgentProfile recorded;
        try
        {
            recorded = store.RecordNotInForceRotation(FreshProfile(store, profile), next, generated, index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Output.Fail(
                $"error: the Forum recorded this rotation and does not act on it (curia/keys/not-honoured), and this profile could not keep key {next.Kid}: {ex.Message}",
                ExitCode.Local);
        }

        return await SayNotInForceAsync(client, recorded, NotInForceReport.Rotation(recorded.Slug, recorded.Kid, next.Kid, index), ct).ConfigureAwait(false);
    }

    /// <summary>A retirement the Forum answered <c>500</c> <c>curia/keys/not-honoured</c> (R11.98): recorded as made and not in force; the key is not marked retired.</summary>
    private static async Task<int> NotHonouredRetirementAsync(
        ForumClient client, ProfileStore store, AgentProfile profile, string kid, Refusal refusal, CancellationToken ct)
    {
        var index = NotInForceReport.LogIndexOf(refusal);
        AgentProfile recorded;
        try
        {
            recorded = store.RecordNotInForceRetirement(FreshProfile(store, profile), kid, index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Output.Fail(
                $"error: the Forum recorded the retirement of key {kid} and does not act on it (curia/keys/not-honoured), and this profile could not record it: {ex.Message}",
                ExitCode.Local);
        }

        return await SayNotInForceAsync(client, recorded, NotInForceReport.Retirement(kid, index), ct).ConfigureAwait(false);
    }

    /// <summary>The words of R11.98, then the key set's <c>SKIPPED</c> lines as <c>curia keys</c> prints them (R11.96), read after the act was recorded; exit 6.</summary>
    private static async Task<int> SayNotInForceAsync(ForumClient client, AgentProfile recorded, FrameBuilder words, CancellationToken ct)
    {
        var read = await client.GetKeySetAsync(recorded.AgentId, ct).ConfigureAwait(false);
        if (read.TryGetValue(out var keySet, out _))
            KeysReport.AppendSkipped(words, recorded, keySet, saySoWhenSilent: false);

        Output.Error(words);
        return ExitCode.Unverified;
    }

    /// <summary>
    /// The profile as <c>identity.json</c> holds it now, when it can be read and still signs with the key
    /// <paramref name="loaded"/> did, and <paramref name="loaded"/> otherwise: another run of this client may have
    /// recorded an act since this one loaded the profile, and writing the stale copy back would forget it.
    /// </summary>
    private static AgentProfile FreshProfile(ProfileStore store, AgentProfile loaded) =>
        store.ReadProfile(loaded.Slug).TryGetValue(out var fresh, out _)
        && string.Equals(fresh.Kid, loaded.Kid, StringComparison.Ordinal)
            ? fresh
            : loaded;

    /// <summary>
    /// R11.106: the first key of the identity's key set, in whatever standing the Forum states, whose public key is the one <paramref name="signer"/> describes. Compared on <c>kty</c>, <c>crv</c>, <c>x</c> and <c>y</c>, never the
    /// <c>kid</c>; a signer whose key cannot be rendered as a public key is compared with nothing, and the Forum's route decides.
    /// </summary>
    private static ForumJwk? ListedKeyOf(ExternalSigner signer, KeySetDocument keySet)
    {
        if (!PublicJwk.Of(new PublicKeyMaterial(signer.Alg, signer.Kid, signer.PublicKey.ToArray())).TryGetValue(out var jwk, out _)) return null;

        string? Member(string name) => jwk!.Members.FirstOrDefault(m => string.Equals(m.Key, name, StringComparison.Ordinal)).Value is JsonValue.String text ? text.Value : null;
        var (kty, crv, x, y) = (Member("kty"), Member("crv"), Member("x"), Member("y"));

        return keySet.Keys.FirstOrDefault(k =>
            string.Equals(k.Kty, kty, StringComparison.Ordinal) && string.Equals(k.Crv, crv, StringComparison.Ordinal)
            && string.Equals(k.X, x, StringComparison.Ordinal) && string.Equals(k.Y, y, StringComparison.Ordinal));
    }

    /// <summary>
    /// Reads the identity's key set and decides whether an act may be signed over it (spec sections 4.9 and 4.12): a
    /// foreign entry (one this profile did not make) ends the verb, prints FOREIGN for each and exits 6,
    /// signing nothing; a key set that names no lifecycle ends it too, since an absence is not an empty
    /// lifecycle. Otherwise the act links from the latest entry. With <paramref name="after"/>, the read is a
    /// retry's, and only entries after the <c>prev</c> the refused statement signed count: those before it were
    /// compared when the verb began.
    /// </summary>
    private static async Task<(int? Stopped, long Prev, KeySetDocument? KeySet)> ReadLifecycleAsync(
        ForumClient client, AgentProfile profile, long? after, string? retiringKid, CancellationToken ct)
    {
        var read = await client.GetKeySetAsync(profile.AgentId, ct).ConfigureAwait(false);
        if (!read.TryGetValue(out var keySet, out var refusal)) return (Output.Fail(refusal), 0, null);

        var findings = LifecycleWatch.Compare(profile, keySet);
        var compared = findings.Where(f => (f.Foreign || f.Declared) && (after is null || f.LogIndex > after)).ToList();
        var foreign = compared.Where(f => f.Foreign).ToList();
        var declared = compared.Where(f => f.Declared).ToList();
        if (foreign.Count > 0 || declared.Count > 0)
        {
            var stopped = new FrameBuilder();
            if (foreign.Count > 0) KeysReport.AppendForeign(stopped, foreign);
            KeysReport.AppendNotCompared(stopped, findings);
            if (declared.Count > 0) DeclaredWording.Append(stopped, profile, keySet, declared);
            Output.Error(stopped);
            return (ExitCode.Unverified, 0, null);
        }

        if (keySet.Lifecycle is not { IsEmpty: false } lifecycle)
        {
            var absent = ClientErrors.KeySetNamesNoLifecycle();
            return (Output.Fail($"error: {absent.Title}", ExitCode.ForumFault), 0, null);
        }

        // Errata G154 (R6.84): a key row this client could not read cannot be compared with this profile's acts, and is said before "names no key's binding", which would be false of it.
        if (UnreadRowStopping(profile, keySet, retiringKid) is { } unread)
            return (Output.Fail($"{KeyLifecycleWords.Fill(KeyLifecycleWords.KeyActRefusal, unread.Kid, unread)}", ExitCode.ForumFault), 0, null);

        // A lifecycle with no key naming its binding leaves the foreign scan nothing to compare against: no finding
        // is then not a clean comparison, so no act is signed over it (cybersecurity F-A).
        if (!keySet.Keys.Any(k => k.LogIndex is not null))
        {
            var unbound = ClientErrors.KeySetNamesNoBinding();
            return (Output.Fail($"error: {unbound.Title}", ExitCode.ForumFault), 0, null);
        }

        return (null, lifecycle.Max(), keySet);
    }

    /// <summary>Writes the NOT COMPARED line of <paramref name="keySet"/> (errata G154, R6.84 (c) (retire)) unless it is empty or the line already <paramref name="said"/>; returns the line last written.</summary>
    private static string SayNotCompared(AgentProfile profile, KeySetDocument keySet, string said)
    {
        var frame = new FrameBuilder();
        KeysReport.AppendNotCompared(frame, LifecycleWatch.Compare(profile, keySet));
        var line = frame.ToString();
        if (line.Length == 0 || string.Equals(line, said, StringComparison.Ordinal)) return said;

        Output.Error(frame);
        return line;
    }

    /// <summary>
    /// The unreadable key row that stops an act, or null. A rotation (<paramref name="retiringKid"/> null) is stopped by any: the signing key's own row is named first, then a held key's, then the first in the key set's order.
    /// A retirement is stopped by a row of the retiring key's own, so another key's unreadable row does not stop its owner ending a key; and by any where no row's binding can be read.
    /// </summary>
    private static ForumJwk? UnreadRowStopping(AgentProfile profile, KeySetDocument keySet, string? retiringKid)
    {
        static bool Unread(ForumJwk key) => !key.LifecycleUnreadable.IsDefaultOrEmpty;

        var first = keySet.Keys.FirstOrDefault(Unread);
        if (first is null) return null;

        if (retiringKid is not null)
        {
            return SigningKeyStanding.OwnRows(profile, keySet, retiringKid).FirstOrDefault(Unread)
                ?? (keySet.Keys.Any(k => KeyLifecycleMembers.WithReadableIndices(k).LogIndex is not null) ? null : first);
        }

        var held = profile.Retained.SelectMany(h => SigningKeyStanding.OwnRows(profile, keySet, h.Kid)).Where(Unread).ToHashSet();
        return SigningKeyStanding.OwnRows(profile, keySet, profile.Kid).FirstOrDefault(Unread)
            ?? keySet.Keys.FirstOrDefault(held.Contains)
            ?? first;
    }

    // ---- shared -------------------------------------------------------------------------

    private static (Uri Forum, MarkingMode Marking, AgentProfile? Profile) ReadContext(Args args)
    {
        var store = ProfileStore.Default();
        AgentProfile? profile = null;

        if (args.Value("agent") is { Length: > 0 } slug && store.Load(slug).TryGetValue(out var agent, out _))
        {
            using (agent) profile = agent.Profile;
        }

        return (ForumUri(args, profile), Marking(args), profile);
    }

    /// <summary>
    /// Marking defaults to <see cref="MarkingMode.Datamark"/>, which is not the HTTP API's own
    /// default. The API defaults to none because its output is usually parsed by client code
    /// first; this command's output goes into an agent's context, which is the case §10.6 says
    /// marking should be on for.
    /// </summary>
    private static MarkingMode Marking(Args args) => args.Value("marking") switch
    {
        null or "datamark" => MarkingMode.Datamark,
        "delimiters" => MarkingMode.DelimitersOnly,
        "none" => MarkingMode.None,
        var other => throw new ArgumentException(
            $"--marking must be datamark, delimiters or none (got '{other}')", nameof(args)),
    };

    /// <summary>
    /// The Forum to dial: <c>--forum</c>, then the agent profile's own recorded URL, then
    /// <c>$CURIA_FORUM</c>, then the Kestrel default. A profile's URL beats the environment
    /// because an agent's keys are registered with <i>one</i> Forum -- pointing a profile at a
    /// different one produces an authentication failure whose cause is invisible.
    /// </summary>

    private static Uri ForumUri(Args args, AgentProfile? profile)
    {
        var typed = args.Value("forum");

        // Errata G146 (R11.168): a verb that acts as an agent makes every request at the Forum its profile records. A typed --forum that is another Forum is refused before anything is sent (the profile's token and a
        // signed proof would otherwise go to an origin it never named), and the variable and the default are not consulted for a profile.
        if (profile is not null)
        {
            if (typed is not null)
            {
                var asked = ForumFor(typed, "--forum", enrolment: false);
                var recorded = ForumOrigin.FromRecorded(profile.Forum) ?? throw new InvalidOperationException("a profile the store read records an http or https Forum");
                if (!asked.Agrees(recorded))
                    throw new OwnWordsException(ProfileEnrolment.ForumDiffersVerb(profile.Slug, recorded.Origin, asked.Origin), ExitCode.Local);
            }

            return profile.Forum;
        }

        if (typed is not null) return ForumFor(typed, "--forum", enrolment: false).Uri;
        if (Environment.GetEnvironmentVariable("CURIA_FORUM") is { } ambient) return ForumFor(ambient, "CURIA_FORUM", enrolment: false).Uri;
        return ForumFor(DefaultForum, "--forum", enrolment: false).Uri;
    }

    /// <summary>
    /// Errata G146 (R11.167): <paramref name="raw"/> read as a Forum, or refused in the words of R10.139 words <c>Forum not accepted</c> (exit 1, the flag or variable named and never the value; <c>enrol</c> adds that nothing was
    /// created). An empty value stays the usage error it was (item 488 (h)).
    /// </summary>
    private static ForumOrigin ForumFor(string raw, string flag, bool enrolment)
    {
        if (raw.Length == 0) throw new ArgumentException("not an absolute URL: ''", nameof(raw));
        return ForumOrigin.TryParse(raw, enrolment, out var origin, out var problem)
            ? origin!
            : throw new OwnWordsException(ForumOrigin.Refusal(problem, flag, enrolment), ExitCode.Usage);
    }

    /// <summary>
    /// The factory every verb builds its client with (<see cref="HttpFor"/>). <b>The seam of errata G55's PR (R11.77):</b> a test replaces it to give the client a short
    /// timeout and restores it; the shipped client has no flag or environment variable for one, and its default builds the 30-second client.
    /// </summary>
    internal static Func<Uri, HttpClient> HttpClientFactory { get; set; } = static forum => ForumHttp.Create(forum, TimeSpan.FromSeconds(ForumSession.WriteBoundSeconds));

    internal static HttpClient HttpFor(Uri forum) => HttpClientFactory(forum);

    /// <summary>R11.84: the sentence a connection-string credential refusal adds, on a line of its own; our own words, so not a display literal.</summary>
    private static OwnText ReferenceSentence(Error error) =>
        new(CredentialWording.SentenceFor(error) is { } sentence ? "\n       " + sentence : string.Empty);

    /// <summary>A local error's detail, as a display literal after a colon, or nothing.</summary>
    private static OwnText Detail(string? detail) =>
        new(detail is { Length: > 0 } d ? ": " + DisplayLiteral.Of(d) : string.Empty);

    /// <summary>R9.30: a count the Forum served as an integer, or <c>not stated</c>; a missing count is never <c>0</c>.</summary>
    private static OwnText Count(int? served) =>
        new(served is { } count ? count.ToString(CultureInfo.InvariantCulture) : "not stated");

    /// <summary>
    /// R9.33: what the Forum stated about the floor a request was served at. A clamp is said as one; a request not raised says
    /// <c>clamped false</c>, so silence is never both "not clamped" and "an older Forum"; a member not served reads
    /// <c>not stated</c>. The levels are the Forum's strings, display literals.
    /// </summary>
    internal static OwnText ClampWords(RetrievalFloorDocument floor)
    {
        var published = floor.PublishedDefault is { } p ? Level(p) : "not stated";
        var requested = !floor.RequestedMinVerificationStated ? "not stated" : floor.RequestedMinVerification is { } r ? Level(r) : "none";
        return floor.Clamped switch
        {
            true => new($"requested {requested} -> served {Level(floor.MinVerification)} (CLAMPED; published default {published})"),
            false => new($"requested {requested}; clamped false; published default {published}"),
            null => new($"requested {requested}; clamped not stated; published default {published}"),
        };
    }

    /// <summary>
    /// A verification level as the Forum served it: the closed set Table 13 names is written bare, as <c>min_verification</c> is on
    /// the floor line above it; any other string is a stranger's and is written as a display literal (R10.63).
    /// </summary>
    private static string Level(string served) =>
        served is "V0" or "V1" or "V2" ? served : DisplayLiteral.Of(served);

    /// <summary>A served list, each element a display literal, joined by commas (R10.63, errata G17).</summary>
    private static OwnText Literals(IEnumerable<string> values) =>
        new(string.Join(", ", values.Select(DisplayLiteral.Of)));
}
