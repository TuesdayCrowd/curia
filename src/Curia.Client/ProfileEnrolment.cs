using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Domain.Primitives.Boundary;

namespace Curia.Client;

/// <summary>The surface a page about a never-completed profile is written for (errata G139, R10.132): the command-line client names the command that completes the enrolment; a tool host has no enrol tool and names none.</summary>
public enum ProfileSurface
{
    /// <summary><c>curia</c>.</summary>
    Command,

    /// <summary><c>curia-mcp</c>.</summary>
    Tool,
}

/// <summary>
/// Why a profile has no continuation command (errata G146, R11.167, ruling LR4): a closed reason that a page composes into its own sentence from the two pieces <c>Refused Forum, reason</c> and <c>Refused Forum, step</c>, never a finished sentence
/// a page splices in. The one reason there is: the Forum the profile records is <c>http</c> to another machine, which <c>curia enrol</c> does not accept. <see cref="Origin"/> is the Forum as recorded.
/// </summary>
public sealed record NotContinuable(string Origin);

/// <summary>
/// Errata G139 (R10.132, R11.160, R11.107 (rev.)): the one definition of "this profile never completed its enrolment", and the sentences every page says of it, each a span of the errata's paragraph
/// <c>**R10.132 words.**</c>, which a probe reads from the errata at test time and compares with what is printed here. <c>&lt;command&gt;</c> is written as R10.65 requires (each value a shell word, or the command
/// left unprinted); <c>&lt;directory&gt;</c>, <c>&lt;agent_id&gt;</c>, <c>&lt;kid&gt;</c> and <c>&lt;slug&gt;</c> are display literals, and nothing a Forum served is printed.
/// </summary>
public static class ProfileEnrolment
{
    /// <summary>The span <c>Help</c>: the last sentence of <c>curia enrol --help</c>.</summary>
    public const string Help =
        "A profile whose enrolment was refused for the moment (a clock, a nonce, a fault, a closed edge) is continued by the same command (the same --agent-id and --forum), with its own keys. One the Forum refused for what it names is not: its answer says so, and you remove that profile's directory (its keys were refused and registered nothing) and enrol again under another --agent-id or --kid (R11.107). whoami and agents mark a profile that records no completed enrolment.";

    /// <summary>
    /// Whether the profile records no completed enrolment: <c>enrolled_at</c> absent or empty, and no lifecycle act, retained key or pending act. A profile that holds an act has been accepted by the Forum at least once and is
    /// not this, whatever <c>enrolled_at</c> says. <c>curia enrol</c> continues exactly the profiles this is true of (R11.107).
    /// </summary>
    public static bool NeverCompleted(AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.EnrolledAt is not { Length: > 0 }
            && profile.Acts.IsEmpty
            && profile.Retained.IsEmpty
            && profile.Pending.IsEmpty;
    }

    /// <summary>The span <c>Whoami line</c>: the <c>enrolled</c> line of <c>curia whoami</c> for a never-completed profile.</summary>
    public static string WhoamiLine(AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Continuation(profile).Refusal is { } refused) return Compose(WhoamiLineNotContinuableSpan, refused);
        var clause = Clause(profile);
        return new FrameBuilder().Append($"enrolled  NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it. Unless the Forum has already answered that this profile cannot be enrolled as it is (then do what that answer said and do not run the command below), {clause}; the Forum's answer says whether it is registered and, if it refuses, what to do.").ToString();
    }

    /// <summary>The span <c>Agents marker</c>: the line <c>curia agents</c> writes for a never-completed profile.</summary>
    public static string AgentsMarker(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        return new FrameBuilder().Append($"{slug}  ENROLMENT NOT COMPLETED (curia whoami says what to run)").ToString();
    }

    /// <summary>The span <c>Footnote</c> (command-line client) or <c>Footnote, tool</c> (tool host): what a token verb's refusal is followed by, in place of any key page, for a never-completed profile. <paramref name="directory"/> is the profile's directory: required for <see cref="ProfileSurface.Command"/> and ignored for <see cref="ProfileSurface.Tool"/>, whose page names no path (ruling of 2026-12-18). <paramref name="suffix"/> is the eight hexadecimal digits of the new name the footnote prints (a fresh one when null).</summary>
    public static string Footnote(ProfileSurface surface, AgentProfile profile, string? directory, string? suffix = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (surface == ProfileSurface.Command && Continuation(profile).Refusal is { } refused)
            return Compose(FootnoteNotContinuableSpan, refused, ("directory", DisplayLiteral.Of(directory ?? throw new ArgumentNullException(nameof(directory), "the command-line footnote names the profile's directory"))));

        return surface switch
        {
            ProfileSurface.Command => new FrameBuilder().Append(
                $"ENROLMENT NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it; this is not a lost or ended key. Unless the Forum has already answered that this profile cannot be enrolled as it is, {Clause(profile)}: the Forum's answer says whether it is registered and, if it refuses, what to do. If it has already answered that, do not run it again. {new OwnText(NextClause(profile, NextKind.NewIdentity, suffix))} You may instead remove {directory ?? throw new ArgumentNullException(nameof(directory), "the command-line footnote names the profile's directory")} as that answer said, then enrol under a different --agent-id or --kid. Otherwise do not remove {directory} until an answer says so.").ToString(),
            ProfileSurface.Tool =>
                "ENROLMENT NOT COMPLETED: this host's profile records no completed enrolment, so the Forum may not know it; this is not a lost or ended key. No tool here enrols: tell whoever runs this agent to complete the enrolment with the command-line client, whose answer says whether it is registered and, if it refuses, what to do. curia_search, curia_read, curia_verify and curia_boards need no token and still work.",
            _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, "no words are written for this surface"),
        };
    }

    /// <summary>The span <c>Different identifier</c>: <c>curia enrol</c>'s refusal of another identifier, kid or signer for a never-completed profile (a typed Forum that differs is <see cref="ForumDiffers"/>). Nothing is sent and nothing is changed.</summary>
    public static string DifferentIdentifier(AgentProfile profile, string directory, string? suffix = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(directory);

        if (Continuation(profile).Refusal is { } refused) return RecordedHttp(refused.Origin);

        return new FrameBuilder().Append(
            $"this profile records no completed enrolment and names agent_id {profile.AgentId}, kid {profile.Kid} and Forum {HeadStore.Origin(profile.Forum)}, so a different --agent-id, --kid or --signer cannot be applied to it. Nothing was sent and nothing was changed. Unless the Forum has already answered that this profile cannot be enrolled as it is, {Clause(profile)}: its answer says whether it is registered and, if it refuses, what to do. {new OwnText(NextClause(profile, NextKind.NewName, suffix))} If the Forum has already answered that this profile cannot be enrolled as it is, you may instead remove {directory} as that answer said and enrol under another --agent-id or --kid; otherwise remove {directory} only once an answer says so.").ToString();
    }

    // ---- errata G146 (R10.139 words): the Forum an enrolment contacts, what is refused, and the next command ----------------------------------------------------

    /// <summary>The template of a first enrolment, with a placeholder for what only the caller knows: the one place the command's shape is written for a page that has no profile yet.</summary>
    public const string UsageTemplate = "curia enrol --agent <name> --forum <origin>";

    // ---- errata G155 (R4.52 words): the shape of a new identifier and kid ----------------------------------------------------------------------------------

    /// <summary>The span <c>Name rule</c>.</summary>
    internal const string NameRuleSpan = "A new identifier is urn:curia:agent: and then a name of 1 to 64 lowercase letters and digits joined by single hyphens. With its hyphens removed the name must not contain admin, official, curia, system, moderator, root, staff, security or operator.";

    /// <summary>The span <c>Kid rule</c>.</summary>
    internal const string KidRuleSpan = "A new kid is 1 to 80 of A-Z a-z 0-9 . _ - and begins with a letter or digit. With . _ - removed, in any case, it must not contain admin, official, curia, system, moderator, root, staff, security or operator.";

    /// <summary>The span <c>Help shape</c>: what <c>curia enrol --help</c> says of the two forms.</summary>
    public const string HelpShape = NameRuleSpan + " " + KidRuleSpan;

    /// <summary>The span <c>Local identifier refused</c>: <c>curia enrol</c> refuses before it creates a profile.</summary>
    public const string LocalIdentifierRefused = "The agent identifier is not one a Forum admits. " + NameRuleSpan + " With no --agent-id the identifier is urn:curia:agent: and then the --agent name, so give an --agent name of that form, or give --agent-id. Nothing was created and nothing was sent.";

    /// <summary>The span <c>Local kid refused</c>.</summary>
    public const string LocalKidRefused = "The kid, from --kid or from your signer, is not one a Forum admits. " + KidRuleSpan + " Nothing was created and nothing was sent.";

    private const string ShapeRefusedSpan = NameRuleSpan + " " + KidRuleSpan + " To enrol under another name, run curia enrol --agent <new name> --forum <origin>, giving a name of that form, with no --agent-id and no --kid; nothing is removed.";

    private const string ShapeRefusedSignerSpan = NameRuleSpan + " " + KidRuleSpan + " Your signer names the kid: make it describe one of that form, then enrol under a new name; nothing is removed.";

    /// <summary>
    /// The default <c>kid</c> of an enrolment or a rotation: the profile's name and eight random hexadecimal digits, or <c>key-</c> and the digits where the Forum would refuse that (R4.54: a name holding a reserved word, an older
    /// name with a space or too long). A <c>--kid</c> and a signer's <c>kid</c> are never replaced.
    /// </summary>
    public static string DefaultKid(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        var hex = NewSuffix();
        var named = slug + "-" + hex;
        return AdmissibleKid.Parse(named).TryGetValue(out _, out _) ? named : "key-" + hex;
    }

    /// <summary>The span <c>Help, Forum</c>: the sentence <c>curia enrol --help</c> ends with.</summary>
    public const string HelpForum =
        "A profile that records no completed enrolment is continued at the Forum it records: --forum is needed only to name a different one, which is refused, and CURIA_FORUM is not used for a profile that exists. A first enrolment names its Forum with --forum or CURIA_FORUM and assumes none; for a Forum run on this machine started with its defaults, give --forum http://localhost:5000.";

    private const string ForumNamedRecorded = "enrolling <agent_id> at <origin>, the Forum this profile records.";
    private const string ForumNamedTyped = "enrolling <agent_id> at <origin>, the Forum --forum names.";
    private const string ForumNamedAmbient = "enrolling <agent_id> at <origin>, taken from CURIA_FORUM, because nothing else names a Forum.";
    private const string ForumNamedEnvironmentUnused = "enrolling <agent_id> at <origin>, the Forum this profile records. CURIA_FORUM names <other origin>, which this command does not use for this profile.";
    private const string ForumUnnamedSpan = "no Forum is named: curia enrol creates a profile and sends this agent's key to a Forum, and assumes none. Give the Forum's origin after --forum: <usage template>; curia enrol --help says what to give for a Forum run on this machine. Nothing was created and nothing was sent.";
    private const string WhoamiNoAgentSpan = "no agent enrolled. Enrol with <usage template>, giving a name and the Forum's origin.";
    private const string SlugNotAcceptedSpan = "--agent names a local profile and must be a plain name: 1 to 64 letters, digits, hyphens, underscores or dots, beginning with a letter or digit. Nothing was created and nothing was sent.";
    private const string ProfileUnreadableSpan = "<slug>'s profile cannot be read: <parser type>, in <profile file> under the client home; nothing was changed and its keys are not replaced.";
    private const string ProfileCredentialSpan = "this profile's file records a user name or password in its Forum address, which this client never sends and no longer prints; to remove it, edit the forum member of <profile file> under the client home to the origin alone.";
    private const string ForumDiffersSpan = "this profile records no completed enrolment and records the Forum <recorded origin>, and --forum names <typed origin>, so it cannot be enrolled at <typed origin> as it is. This profile does not record whether its key was sent to <recorded origin>; this command sent nothing and changed nothing. To continue it at <recorded origin>, run <command>. <new name sentence>";
    private const string ForumDiffersNewNameSpan = "To enrol at the origin you typed, <typed origin>, as a new profile, run <command>; nothing is removed.";
    private const string RecordedHttpOpeningSpan = "this profile records no completed enrolment and <reason> Nothing was sent and nothing was changed. <step>";
    private const string RefusedForumReasonSpan = "records the Forum <recorded origin>, by http to another machine, which enrol does not accept: the key and the proof would cross the network unprotected.";
    private const string RefusedForumStepSpan = "To enrol under another name at an https origin, run curia enrol --agent <new name> --agent-id <agent_id> --forum <https origin>, giving the Forum's https origin; nothing is removed.";
    private const string WhoamiLineNotContinuableSpan = "enrolled  NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it, and <reason> <step>";
    private const string FootnoteNotContinuableSpan = "ENROLMENT NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it; this is not a lost or ended key. It <reason> <step> If the Forum has already answered that this profile cannot be enrolled as it is, you may instead remove <directory> as that answer said and enrol under another --agent-id or --kid; otherwise remove <directory> only once an answer says so.";
    private const string UnreachedNotContinuableSpan = "This profile was left, with its keys, and records no completed enrolment. It <reason> <step>";
    private const string NextCommandNotContinuableSpan = "This profile <reason> <step>";
    private const string ForumDiffersVerbSpan = "--forum names <typed origin>, and the profile <slug> records the Forum <recorded origin>; this client sends an agent's token and signed requests only to the Forum its profile records, so nothing was sent. Run the same command without --forum, or with --forum <recorded origin>.";
    private const string NewNameSignerSpan = "A new name would present the same key from your signer, which names its own kid; the Forum may refuse it as held by another identifier. For a new key, use another signer.";
    private const string NextCommandSpan = "To run it again: <command>.";
    private const string NextCommandSignerSpan = "To run it again: <command>, replacing <the command you gave> (the quoted words) with the command you gave --signer the first time; this client does not keep it.";
    private const string NextCommandNewNameSpan = "To enrol under another name without removing anything, run <command>.";
    private const string NextCommandNewIdentitySpan = "To enrol under another name and another identifier without removing anything, run <command>; the Forum refused the identifier this profile names, so the agent's identifier changes.";
    private const string NextCommandIdentifierRefusedSpan = "The Forum refused the identifier this profile names. " + NameRuleSpan + " To enrol under another name, run curia enrol --agent <new name> --forum <origin>, giving the name; with no --agent-id the identifier is urn:curia:agent: and then that name, which the Forum does not keep for itself. If you give --agent-id yourself, it must not begin <refused start>, as the refused one does; the Forum may refuse an identifier for another reason, and then choose another name; nothing is removed.";
    private const string NextCommandIdentifierRefusedNoStartSpan = "The Forum refused the identifier this profile names. " + NameRuleSpan + " To enrol under another name, run curia enrol --agent <new name> --forum <origin>, giving the name; with no --agent-id the identifier is urn:curia:agent: and then that name, which the Forum does not keep for itself. The Forum may still refuse an identifier, and then choose another name; nothing is removed.";
    private const string NextCommandNoneSpan = "This client prints no command here: the same command, or one under another name, would be refused for the same reason.";
    private const string UnreachedSpan = "This profile was left, with its keys, and records no completed enrolment. <next command>";
    private const string SignerPlaceholderSpan = "(replace the quoted <the command you gave> with the command you gave --signer the first time; this client does not keep it)";
    private const string CommandUnprintedSpan = "curia enrol and the agent and identifier this profile names (" + PrintedCommand.Withheld + ")";

    /// <summary>Why the Forum a first line names is that Forum.</summary>
    public enum NamedBy
    {
        /// <summary>The profile records it (<c>Forum named, recorded</c>).</summary>
        Recorded,

        /// <summary>The caller typed it (<c>Forum named, typed</c>).</summary>
        Typed,

        /// <summary>Nothing else names one, and <c>CURIA_FORUM</c> does (<c>Forum named, ambient</c>).</summary>
        Ambient,

        /// <summary>The profile records it and <c>CURIA_FORUM</c> names another, which is not used (<c>Forum named, environment unused</c>).</summary>
        EnvironmentUnused,
    }

    /// <summary>Which sentence about a command a page prints (R10.139 words, <c>Next command</c> and its three siblings).</summary>
    internal enum NextKind
    {
        /// <summary>Run the profile's own command again (<c>Next command</c>, or <c>Next command, signer</c> for a profile that holds a signer).</summary>
        Rerun,

        /// <summary>Enrol under another name, keeping the identifier (<c>Next command, new name</c>).</summary>
        NewName,

        /// <summary>Enrol under another name and another identifier, because the Forum refused the identifier (<c>Next command, new identity</c>).</summary>
        NewIdentity,
    }

    /// <summary>R11.169's shape rule for <c>curia enrol</c>: 1 to 64 ASCII letters, digits, hyphens, underscores or dots, the first a letter or digit. Written by character, never by pattern.</summary>
    public static bool IsPlainName(string? slug)
    {
        if (slug is null || slug.Length is < 1 or > 64) return false;
        if (!char.IsAsciiLetterOrDigit(slug[0])) return false;
        foreach (var c in slug)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) return false;
        return true;
    }

    /// <summary>The first line of an enrolment: the Forum it is about to contact, and why, written before any request.</summary>
    public static string ForumNamed(NamedBy by, string agentId, ForumOrigin origin, ForumOrigin? other = null)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(origin);
        var span = by switch
        {
            NamedBy.Recorded => ForumNamedRecorded,
            NamedBy.Typed => ForumNamedTyped,
            NamedBy.Ambient => ForumNamedAmbient,
            NamedBy.EnvironmentUnused => ForumNamedEnvironmentUnused,
            _ => throw new ArgumentOutOfRangeException(nameof(by), by, "no words are written for this reason"),
        };
        return WordFill.Fill(span, ("agent_id", DisplayLiteral.Of(agentId)), ("origin", DisplayLiteral.Of(origin.Origin)), ("other origin", DisplayLiteral.Of(other?.Origin ?? string.Empty)));
    }

    /// <summary>The span <c>Forum unnamed</c>.</summary>
    public static string ForumUnnamed() => WordFill.Fill(ForumUnnamedSpan, ("usage template", UsageTemplate));

    /// <summary>The span <c>Whoami, no agent</c>.</summary>
    public static string WhoamiNoAgent() => WordFill.Fill(WhoamiNoAgentSpan, ("usage template", UsageTemplate));

    /// <summary>The span <c>Slug not accepted</c>.</summary>
    public static string SlugNotAccepted() => SlugNotAcceptedSpan;

    /// <summary>The span <c>Profile unreadable</c>: <paramref name="parserType"/> is the parser's own type name; the file is named relative to the client home.</summary>
    public static string ProfileUnreadable(string slug, string? parserType)
    {
        ArgumentNullException.ThrowIfNull(slug);
        return WordFill.Fill(ProfileUnreadableSpan, ("slug", DisplayLiteral.Of(slug)), ("parser type", DisplayLiteral.Of(parserType ?? string.Empty)), ("profile file", ProfileFile(slug)));
    }

    /// <summary>The span <c>Profile credential</c>: a line of <c>whoami</c> for a profile whose file records user-info in its Forum.</summary>
    public static string ProfileCredential(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        return WordFill.Fill(ProfileCredentialSpan, ("profile file", ProfileFile(slug)));
    }

    private static string ProfileFile(string slug) => DisplayLiteral.Of("agents/" + slug + "/identity.json");

    /// <summary>The span <c>Forum differs</c>: a typed Forum whose origin differs from the one a never-completed profile records. Two commands, or one and <c>New name, signer</c> for a profile that holds a signer.</summary>
    public static string ForumDiffers(AgentProfile profile, ForumOrigin typed, string? suffix = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(typed);
        var recorded = HeadStore.Origin(profile.Forum);
        var signer = profile.Signer is { Length: > 0 };
        var (continuation, refusal) = Continuation(profile);
        if (refusal is not null) return RecordedHttp(refusal.Origin);
        // R4.53 (errata G155): no command that would create a profile with an identifier the Forum refuses; the form is said instead, for the typed origin.
        var newName = signer
            ? NewNameSignerSpan
            : !Admitted(profile.AgentId)
                ? ShapeSentence(typed.Origin)
                : WordFill.Fill(ForumDiffersNewNameSpan, ("typed origin", DisplayLiteral.Of(typed.Origin)), ("command", NewNameCommand(profile.Slug, suffix ??= NewSuffix(), profile.AgentId, typed.Origin)));
        return WordFill.Fill(
            ForumDiffersSpan,
            ("recorded origin", DisplayLiteral.Of(recorded)),
            ("typed origin", DisplayLiteral.Of(typed.Origin)),
            ("command", Annotate(continuation!, signer)),
            ("new name sentence", newName));
    }

    /// <summary>The span <c>Recorded http</c>: <c>curia enrol</c>'s refusal of a profile that records a non-loopback <c>http</c> Forum. The command is a template (placeholders, not a line to paste), so it says <i>giving</i>; nothing is sent or changed.</summary>
    public static string RecordedHttp(string recordedOrigin)
    {
        ArgumentNullException.ThrowIfNull(recordedOrigin);
        return Compose(RecordedHttpOpeningSpan, new NotContinuable(recordedOrigin));
    }

    /// <summary>The span <c>Forum differs, verb</c>: a verb that acts as an agent refused a typed Forum other than its profile's. It offers no command and no step toward the typed origin.</summary>
    public static string ForumDiffersVerb(string slug, string recordedOrigin, string typedOrigin)
    {
        ArgumentNullException.ThrowIfNull(slug);
        return WordFill.Fill(ForumDiffersVerbSpan, ("typed origin", DisplayLiteral.Of(typedOrigin)), ("slug", DisplayLiteral.Of(slug)), ("recorded origin", DisplayLiteral.Of(recordedOrigin)));
    }

    /// <summary>The span <c>Unreached</c>: appended to a refusal that is no answer about the profile (a transport failure, a fault, a limit), after which the profile is left.</summary>
    public static string Unreached(AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Continuation(profile).Refusal is { } refused) return Compose(UnreachedNotContinuableSpan, refused);
        return WordFill.Fill(UnreachedSpan, ("next command", NextClause(profile, NextKind.Rerun)));
    }

    /// <summary>The sentence a page that tells its reader to act prints about the command: the span of <paramref name="kind"/> (or <c>New name, signer</c> for a new name of a profile that holds a signer), filled.</summary>
    internal static string NextClause(AgentProfile profile, NextKind kind, string? suffix = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var origin = HeadStore.Origin(profile.Forum);
        var signer = profile.Signer is { Length: > 0 };
        var (continuation, refusal) = Continuation(profile);
        if (refusal is not null) return Compose(NextCommandNotContinuableSpan, refusal);

        if (kind == NextKind.Rerun)
            return WordFill.Fill(signer ? NextCommandSignerSpan : NextCommandSpan, ("command", continuation!));

        if (signer) return NewNameSignerSpan;

        // R4.53 (errata G155): a command that would create a profile with a refused identifier is never printed; nor is a changed copy of one.
        if (!Admitted(profile.AgentId)) return ShapeSentence(origin);

        var hex = suffix ?? NewSuffix();
        var identifier = profile.AgentId;
        while (kind == NextKind.NewIdentity)
        {
            identifier = AdmissibleAgentId.Prefix + NameWithSuffix(profile.AgentId[AdmissibleAgentId.Prefix.Length..], hex);
            if (Admitted(identifier)) break;

            // The suffix completed a reserved word (a name ending "sta" and digits beginning "ff"): another is drawn.
            hex = NewSuffix();
        }

        return WordFill.Fill(kind == NextKind.NewName ? NextCommandNewNameSpan : NextCommandNewIdentitySpan, ("command", NewNameCommand(profile.Slug, hex, identifier, origin)));
    }

    /// <summary>Eight random lowercase hexadecimal digits: the suffix of a new name.</summary>
    private static string NewSuffix() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>The command that enrols under a new name, or the span <c>Command unprinted</c> when the new name is not a plain name <c>enrol</c> accepts (a profile an older client made under another kind of name): a command that would be refused is never printed.</summary>
    private static string NewNameCommand(string slug, string suffix, string agentId, string origin)
    {
        var name = NameWithSuffix(slug, suffix);
        return IsPlainName(name) ? CommandText(name, agentId, origin, signer: false) : CommandUnprintedSpan;
    }

    /// <summary>The name and a hyphen and the suffix, the name cut so the whole stays at most 64 characters, and a hyphen the cut left at its end removed.</summary>
    private static string NameWithSuffix(string name, string suffix) => (name.Length > 55 ? name[..55] : name).TrimEnd('-') + "-" + suffix;

    private static bool Admitted(string agentId) => AdmissibleAgentId.Parse(agentId).TryGetValue(out _, out _);

    /// <summary>The span <c>Next command, shape refused</c> for <paramref name="origin"/> (a template, so it says <i>giving</i>).</summary>
    private static string ShapeSentence(string origin) => TryName(origin, out var forum) ? WordFill.Fill(ShapeRefusedSpan, ("origin", $"{forum}")) : CommandUnprintedSpan;

    /// <summary>
    /// What follows the Forum's refusal of the shape (R4.52, R4.54): the two forms and, for a profile with no signer, the template to enrol under another name; for one with a signer, that the signer names the kid. A
    /// profile with no continuation gets <c>Next command, not continuable</c>.
    /// </summary>
    internal static string NextShapeRefused(AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var (_, refusal) = Continuation(profile);
        if (refusal is not null) return Compose(NextCommandNotContinuableSpan, refusal);
        return profile.Signer is { Length: > 0 } ? ShapeRefusedSignerSpan : ShapeSentence(HeadStore.Origin(profile.Forum));
    }

    /// <summary>
    /// The one definition of the command that continues a profile (errata G146, R10.139, R11.167): the command <c>curia enrol</c> would accept as typed, or, where it would refuse the Forum the profile records (<c>http</c> to another machine, or any
    /// origin it would not accept typed), the refusal it would give (<c>Recorded http</c>) and no command. <c>curia enrol</c> asks this before it sends anything, and every page that prints a continuation command takes it from here, so a page and the verb cannot
    /// disagree. A name that is not a plain name is no command (<c>Command unprinted</c>): <c>enrol</c> refuses it before it reads a profile.
    /// </summary>
    public static (string? Command, NotContinuable? Refusal) Continuation(AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var origin = HeadStore.Origin(profile.Forum);
        if (!ForumOrigin.TryParse(origin, enrolment: true, out _, out _)) return (null, new NotContinuable(origin));
        if (!IsPlainName(profile.Slug)) return (CommandUnprintedSpan, null);
        return (CommandText(profile.Slug, profile.AgentId, origin, profile.Signer is { Length: > 0 }), null);
    }

    /// <summary>The continuation clause of <c>Whoami line</c>, <c>Footnote</c> and <c>Different identifier</c>: <c>run &lt;command&gt; to complete it</c>. A profile with no continuation never reaches it: each page composes its own words for that case (<see cref="Compose"/>).</summary>
    private static OwnText Clause(AgentProfile profile)
    {
        var (command, _) = Continuation(profile);
        return new("run " + Annotate(command!, profile.Signer is { Length: > 0 }) + " to complete it");
    }

    /// <summary>A span of the not-continuable pages, filled: <c>&lt;reason&gt;</c> is <c>Refused Forum, reason</c> for the recorded origin and <c>&lt;step&gt;</c> is <c>Refused Forum, step</c>, each written once.</summary>
    private static string Compose(string span, NotContinuable refused, params (string Name, string Value)[] more)
    {
        var reason = WordFill.Fill(RefusedForumReasonSpan, ("recorded origin", DisplayLiteral.Of(refused.Origin)));
        return WordFill.Fill(span, [("reason", reason), ("step", RefusedForumStepSpan), .. more]);
    }

    /// <summary>
    /// The command a page prints bare: for a profile that holds a signer it is followed by one space and the span <c>Signer placeholder</c>, so a reader who pastes it does not run the placeholder. <c>Next command, signer</c> says the same in its own
    /// words and uses the command alone.
    /// </summary>
    private static string Annotate(string command, bool signer) =>
        signer && !string.Equals(command, CommandUnprintedSpan, StringComparison.Ordinal) ? command + " " + SignerPlaceholderSpan : command;

    /// <summary>
    /// The span <c>Next command, identifier refused</c> (a template, so it says <i>giving</i>) for a refusal of the identifier itself, with <c>&lt;refused start&gt;</c> the identifier up to and including its first <c>:</c> as a display literal; for an
    /// identifier with no <c>:</c> the span <c>Next command, identifier refused, no start</c>, which has no clause for it. A profile with no continuation gets <c>Next command, not continuable</c>, composed.
    /// </summary>
    internal static string NextIdentifierRefused(AgentProfile profile, string type)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(type);
        var (_, refusal) = Continuation(profile);
        if (refusal is not null) return Compose(NextCommandNotContinuableSpan, refusal);
        var origin = HeadStore.Origin(profile.Forum);
        if (!TryName(origin, out var forum)) return CommandUnprintedSpan;

        // The prefix clause names a cause the Forum gave: only identifier-reserved is a refusal by prefix; the other types name no start.
        var colon = string.Equals(type, "curia/enroll/identifier-reserved", StringComparison.Ordinal) ? profile.AgentId.IndexOf(':', StringComparison.Ordinal) : -1;
        return colon < 0
            ? WordFill.Fill(NextCommandIdentifierRefusedNoStartSpan, ("origin", $"{forum}"))
            : WordFill.Fill(NextCommandIdentifierRefusedSpan, ("origin", $"{forum}"), ("refused start", DisplayLiteral.Of(profile.AgentId[..(colon + 1)])));
    }

    /// <summary>The span <c>Next command, none</c>.</summary>
    internal static string NextNone() => NextCommandNoneSpan;

    /// <summary>
    /// <c>curia enrol --agent &lt;slug&gt; --agent-id &lt;agent_id&gt; --forum &lt;origin&gt;</c>, followed by <c> --signer '&lt;the command you gave&gt;'</c> when the profile has a signer (the signer's own text is never printed): each value goes in
    /// only as a shell word that does not begin with a quotation mark (R10.65, R10.66), the pattern of <see cref="SigningKeyStanding.UseKeyCommand"/>; a value that is not one leaves the command unprinted (the span <c>Command unprinted</c>).
    /// </summary>
    private static string CommandText(string slug, string agentId, string origin, bool signer)
    {
        if (!TryName(slug, out var agent) || !TryName(agentId, out var identifier) || !TryName(origin, out var forum)) return CommandUnprintedSpan;

        var command = $"curia enrol --agent {agent} --agent-id {identifier} --forum {forum}";
        return signer ? command + " --signer '<the command you gave>'" : command;
    }

    private static bool TryName(string value, [NotNullWhen(true)] out ShellWord? word)
    {
        word = null;
        return !value.StartsWith('"') && ShellWord.TryOf(value, out word);
    }
}
