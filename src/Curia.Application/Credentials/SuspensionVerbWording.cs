namespace Curia.Application.Credentials;

/// <summary>
/// Errata G163 (fourth part), R12.29: what <c>curia-operator suspend</c>, <c>lift-suspension</c> and <c>suspensions</c> say, typed once. Every value put into one of them is a display literal or a word the tool
/// checked; the two printed commands hold the agent id as one shell word and quoted placeholders for what the operator chooses, so that a line run unchanged is refused.
/// </summary>
public static class SuspensionVerbWording
{
    public const string Suspended =
        "From its next request the Forum refuses this identity wherever it signs in, and records no post, vote, flag, acceptance or key act of it.";

    public const string Limits =
        "This withholds no post, ends no key and changes no vote. It does not stop whoever holds the key from signing text that still verifies against this identity's key set, from enrolling another identity, or from reading.";

    public const string Build = "It works only if the Forum now serving is this build or a later one.";

    public const string Public = "The suspension and its reason are public in the log, and no command removes them. To undo:";

    public const string UndoChoices = "REASON is review-complete or in-error, and ROLE is your role name.";

    public const string NoUndoLine =
        "No command is printed: this agent id holds a character a terminal does not show. To undo, use curia-operator lift-suspension (see its --help).";

    public const string SignAHead =
        "Sign a head now (curia-operator sign-head --by 'ROLE', in the environment that holds the log key) and keep it, with this output, away from the database: a restore that loses this entry admits the agent again, and may not be able to tell you.";

    public const string Lifted = "From its next request this identity signs in again, with the keys it had.";

    public const string LiftWarning = "Lifting admits whoever holds any live key of it. If a key of it may be in other hands, suspend it again.";

    public const string NoLiveKeySuspended = "This identity has no live key, so it could not sign in already; the suspension is recorded.";

    public const string NoLiveKeyLifted = "This identity has no live key, so it still cannot sign in; the lift is recorded.";

    public const string SameOwner = "Attested to the same owner, and not suspended by this (there is no verb for a whole owner):";

    public const string AlsoSuspended = "already suspended";

    public const string NotSuspendedMark = "not suspended";

    public const string AlreadySuspended = "{0} is already suspended (since {1}, log index {2}); nothing was written.";

    public const string NotSuspended = "{0} is not suspended; nothing was written.";

    public const string Recorded = "Recorded posts and signals of this identity, to withhold from if its key was taken:";

    public const string Nothing = "none";

    public const string AgainChoices =
        "REASON is moderation, anomaly or owner-request, and ROLE is your role name, never a person's. The line is refused as printed.";

    public const string OnlyAttested =
        "Only identities attested to this owner are listed; another identity of the same person that is not attested is not found.";

    public const string NoneAttested = "none attested";

    public const string NoAttestation = "This identity has no attestation, so no other identity of the same person can be listed.";

    public const string Placeholder =
        "a word of the printed line was not replaced (ROLE, REASON, CATEGORY, POST-ID or AGENT): put your own value in its place; nothing was read, signed or written";

    public const string WithholdHow =
        "To withhold a post, run the line below once for each, with a post id printed above in place of POST-ID and CATEGORY one of injection, credential_leak, incorrect, spam, duplicate, license_violation or malicious_code. None of these categories stands for a stolen key: use the one the content fits. If the only fault is who signed it, use spam and say in the reason that it is not spam; both are public. Run curia-operator flags --post with that id first: withholding upholds every flag of that category on the post, which counts against the agent while the post stays withheld. REASON is your own words, and ROLE is your role name, never a person's. The line is refused as printed.";

    public const string Unhonoured =
        "{0} suspension row(s) in the log are not honoured by the Forum, change nothing and are not counted here: run curia-operator lifecycle-audit to see each.";

    public const string NotPosts = "An acceptance is not a post and cannot be withheld. Flags it raised are listed by curia-operator flags --raisers.";
}
