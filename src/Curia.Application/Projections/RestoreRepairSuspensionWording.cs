namespace Curia.Application.Projections;

/// <summary>
/// Errata G163 (third part), R10.122 words: what <c>restore-repair</c>, <c>restore-obligations</c> and <c>lifecycle-audit --obligations</c> say of suspensions, and what a command printed from a row that could not
/// be checked says about itself (defect D168), typed once. A class of its own, as <see cref="RestoreRepairMootWording"/> is, so that R10.122's paragraph and the probe that reads it are not edited.
/// The one command a repair prints for a suspension is <c>suspend</c>, for an owed one; no sentence here prints a lift.
/// </summary>
public static class RestoreRepairSuspensionWording
{
    public const string InForce =
        "Suspended in this repaired log: {0}. A restore can lose a suspension or a lift that no copy holds, and this tool cannot tell. Compare with your own record before you open the Forum.";

    public const string NoOne = "none";

    public const string Unwritten =
        "A {0} for {1} is in {2} and is not in this repaired log. {3} This tool will not run it for you and prints no command. If your own record agrees, type the command yourself.";

    public const string OwedAbove =
        "A {0} for {1} is in {2} and is not in this repaired log. {3} What to run for this agent is under its obligation above.";

    public const string KeptOwedAbove =
        "A {0} for {1} is in the repaired log and the Forum does not honour it, so it changes nothing there. {2} What to run for this agent is under its obligation above.";

    public const string InTail = "a copy's rows no head proves";

    public const string InSetAside = "the set-aside rows";

    public const string NotInserted = "the proven rows this repair did not insert";

    public const string Kept =
        "A {0} for {1} is in the repaired log and the Forum does not honour it, so it changes nothing there. {2} This tool will not run it for you and prints no command. If your own record agrees, type the command yourself.";

    public const string Verifies = "It verifies under {0}.";

    public const string DoesNotVerify = "It does not verify under {0}.";

    public const string CannotCheck = "It cannot be checked: neither the announced file nor the rows this repair proved hold an operator key.";

    public const string CheckDiffers = "It cannot be relied on: the announced file and the proven rows name different first operator keys.";

    public const string KeyOfFile = "the first {0} key of the announced file, kid {1}";

    public const string KeyOfRows = "the first {0} key the proven rows publish, kid {1}";

    public const string CheckedWith = "{0} rows were checked against {1}. Compare that kid with the one you announced before you run a line.";

    public const string NoFileKey = "The announced file holds no {0} key, so only what this repair proved is used. A saved body of GET /v1/log/jwks that has it lets the tool check.";

    public const string NoKeyAnywhere =
        "Neither the announced file nor the proven rows hold a key for {0} rows, so no {0} row was checked. A saved body of GET /v1/log/jwks that has it lets the tool check.";

    public const string Differ = "The first {0} key of the announced file, kid {1}, is not the first one the proven rows publish, kid {2}: no line of that class is printed to be run until you know which is yours.";

    public const string Owed = "a suspension a copy holds and this repaired log does not honour: the agent is not suspended until it is recorded again";

    public const string Unverified =
        "unverified: this row is not signed by {0}, so the command below is printed commented out and is not proof that you did this; compare with your own record before you type it";

    public const string NoKey =
        "unverified: neither the announced file nor the rows this repair proved hold the key that would sign this row, so it cannot be checked; the command below is printed commented out; a saved body of GET /v1/log/jwks that has the key lets the tool check it";

    public const string KeysDiffer =
        "unverified: the announced file and the proven rows name different first keys, so the command below is printed commented out; compare with your own record before you type it";

    public const string NoRole =
        "no act that waits on this key could be checked, so no role is taken from any of them: the line below is commented out; put your own role where it says ROLE";

    public const string NoRoleInRow =
        "the act that waits on this key carries no role: the line below is commented out; put your own role where it says ROLE";

    public const string NeedsKey =
        "the repaired log publishes no operator key, so publish yours first (curia-operator publish-operator-key --by 'ROLE'), then run the line below";

    public const string Incomplete =
        "a value of this row cannot be printed whole, so the command below is printed commented out; read obligations.json and type it yourself";

    public const string SupersededBySuspension =
        "superseded by the suspension state: the Forum skips each row above for good, and who is suspended is decided by the rows it honours";

    public const string AgentSuspendedNow = "the agent is suspended now";

    public const string AgentNotSuspendedNow = "the agent is not suspended now";

    public const string Discharge = "an honoured suspension of this agent beyond those the repair left";
}
