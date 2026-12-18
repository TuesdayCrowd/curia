using System.Diagnostics.CodeAnalysis;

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
        var command = Command(profile);
        return new FrameBuilder().Append($"enrolled  NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it. Unless the Forum has already answered that this profile cannot be enrolled as it is (then do what that answer said and do not run the command below), run {command} to complete it; the Forum's answer says whether it is registered and, if it refuses, what to do.").ToString();
    }

    /// <summary>The span <c>Agents marker</c>: the line <c>curia agents</c> writes for a never-completed profile.</summary>
    public static string AgentsMarker(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        return new FrameBuilder().Append($"{slug}  ENROLMENT NOT COMPLETED (curia whoami says what to run)").ToString();
    }

    /// <summary>The span <c>Footnote</c> (command-line client) or <c>Footnote, tool</c> (tool host): what a token verb's refusal is followed by, in place of any key page, for a never-completed profile. <paramref name="directory"/> is the profile's directory: required for <see cref="ProfileSurface.Command"/> and ignored for <see cref="ProfileSurface.Tool"/>, whose page names no path (ruling of 2026-12-18).</summary>
    public static string Footnote(ProfileSurface surface, AgentProfile profile, string? directory)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return surface switch
        {
            ProfileSurface.Command => new FrameBuilder().Append(
                $"ENROLMENT NOT COMPLETED: this profile records no completed enrolment, so the Forum may not know it; this is not a lost or ended key. Unless the Forum has already answered that this profile cannot be enrolled as it is, run {Command(profile)} to complete it: the Forum's answer says whether it is registered and, if it refuses, what to do. If it has already answered that, do not run it again: remove {directory ?? throw new ArgumentNullException(nameof(directory), "the command-line footnote names the profile's directory")} as that answer said, then enrol under a different --agent-id or --kid. Otherwise do not remove {directory} until an answer says so.").ToString(),
            ProfileSurface.Tool =>
                "ENROLMENT NOT COMPLETED: this host's profile records no completed enrolment, so the Forum may not know it; this is not a lost or ended key. No tool here enrols: tell whoever runs this agent to complete the enrolment with the command-line client, whose answer says whether it is registered and, if it refuses, what to do. curia_search, curia_read, curia_verify and curia_boards need no token and still work.",
            _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, "no words are written for this surface"),
        };
    }

    /// <summary>The span <c>Different identifier</c>: <c>curia enrol</c>'s refusal of another identifier, kid, signer or Forum for a never-completed profile. Nothing is sent and nothing is changed.</summary>
    public static string DifferentIdentifier(AgentProfile profile, string directory)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(directory);

        return new FrameBuilder().Append(
            $"this profile records no completed enrolment and names agent_id {profile.AgentId}, kid {profile.Kid} and Forum {profile.Forum.ToString()}, so a different --agent-id, --kid, --signer or --forum (including one taken from CURIA_FORUM) cannot be applied to it. Nothing was sent and nothing was changed. Unless the Forum has already answered that this profile cannot be enrolled as it is, run {Command(profile)} to complete it: its answer says whether it is registered and, if it refuses, what to do. To enrol under a different identifier without removing anything, use another --agent name; if the Forum has already answered that this profile cannot be enrolled as it is, you may instead remove {directory} as that answer said and enrol under another --agent-id or --kid; otherwise remove {directory} only once an answer says so.").ToString();
    }

    /// <summary>
    /// <c>curia enrol --agent &lt;slug&gt; --agent-id &lt;agent_id&gt; --forum &lt;forum&gt;</c> (the Forum as the profile records it), followed by <c> --signer &lt;the command you gave&gt;</c> when the profile has a signer (the signer's own text is never printed): each value goes in only as a shell word that does not
    /// begin with a quotation mark (R10.65, R10.66), the pattern of <see cref="SigningKeyStanding.UseKeyCommand"/>; a value that is not one leaves the command unprinted.
    /// </summary>
    private static OwnText Command(AgentProfile profile)
    {
        if (!TryName(profile.Slug, out var agent) || !TryName(profile.AgentId, out var identifier) || !TryName(profile.Forum.ToString(), out var forum))
            return new OwnText(new FrameBuilder().Append($"curia enrol and the agent and identifier this profile names ({new OwnText(PrintedCommand.Withheld)})").ToString());

        var command = new FrameBuilder().Append($"curia enrol --agent {agent} --agent-id {identifier} --forum {forum}").ToString();
        return new OwnText(profile.Signer is { Length: > 0 } ? command + " --signer <the command you gave>" : command);
    }

    private static bool TryName(string value, [NotNullWhen(true)] out ShellWord? word)
    {
        word = null;
        return !value.StartsWith('"') && ShellWord.TryOf(value, out word);
    }
}
