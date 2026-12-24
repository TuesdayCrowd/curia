namespace Curia.Application.Projections;

/// <summary>
/// Errata G163 (fourth part), R10.122 words (rev. 2): what <c>restore-repair</c> says to do next, what its exit code means, how an obligation says which key a new record needs, and what an owed suspension says of
/// a lift. Typed once. A class of its own, as <see cref="RestoreRepairSuspensionWording"/> is.
/// </summary>
public static class RestoreRepairNextWording
{
    public const string AfterLines = "a line that says \"after\" waits for the obligation it names";

    public const string GapRows =
        "the table's other {0} missing position(s) are rows a source holds that this repair did not insert: the fate lines below say why, and what is owed for them is listed below";

    public const string Inserted =
        "of the {0} rows inserted, {1} are written and not in force (the Forum skips them): that is why fate Inserted says {2}";

    public const string NewRecord = "a new record needs {0}";

    public const string Publisher = "you, by publishing the key";

    public const string NextStop = "next: stop. The announced file and the proven rows disagree about your keys.";

    public const string StopNothing =
        "do not run sign-head, do not start the repaired Forum, publish nothing and run no line of reissue-operator.txt, whatever the lines above say";

    public const string StopAsk =
        "check which saved key file and which key are right, and take it to the owner of the instance; never replace the saved file with one fetched from a restored or damaged Forum";

    public const string StopAgain = "then run restore-repair again, into a new, empty database and a new --out directory";

    public const string HeldByDiffer = "held: the announced file and the proven rows disagree about your keys, so this line is not to be run";

    public const string Next = "next, in this order:";

    public const string StepBackfill =
        "curia-operator backfill-leaves, backfill-nodes and backfill-posture with the target's owner connection (the verb wrote no derived column and no derived table)";

    public const string StepCopy =
        "copy the operational tables the log does not prove: pg_dump --data-only -t agent_keys -t flag_details from the best source into the target (the Forum honours them only as the log binds them)";

    public const string StepSignHead = "curia-operator sign-head (the repaired log is a new tree; nothing here signed it)";

    public const string StepCheck = "curia-operator restore-check over the target";

    public const string StepLines =
        "then the lines of reissue-operator.txt one at a time, in order, run against the repaired database (CURIA_EVENTS_POSTGRES naming the target): they write to the database and need no running Forum; compare each with your own record first, and never remove a # in bulk";

    public const string StepSignAgain =
        "curia-operator sign-head again, in the environment that holds the log key, so that a head covers what you added";

    public const string StepNoLines = "reissue-operator.txt holds no line to run";

    public const string StepObligations =
        "curia-operator restore-obligations --obligations {0} --source-var <the target's variable>";

    public const string StepOpen =
        "Starting the Forum lets agents reach it wherever its edge is open. Close the edge before you start it, and open it only when restore-obligations shows nothing you owe and curia-operator suspensions, run against the repaired database, matches your record; an obligation you cannot close keeps it closed: take it to the owner of the instance";

    public const string StepReadiness = "start the Forum, run readiness with --restore-obligations, and open the edge last";

    public const string LiftAfter =
        "a copy also holds a lift of this agent, signed after this suspension, so the agent was probably lifted later: if your record says so, run the suspend line below and then lift it with curia-operator lift-suspension, giving --agent the id above, --reason review-complete or in-error and --by your role name, which closes this obligation and leaves the agent not suspended";

    public const string LiftBefore = "a copy also holds a lift of this agent, signed before this suspension: it does not undo it";

    public const string LiftUnknown =
        "a copy also holds a lift of this agent, and nothing shows which of the two came later: check your own record; if the agent was lifted, run the suspend line below and then lift it with curia-operator lift-suspension, giving --agent the id above, --reason review-complete or in-error and --by your role name, which closes this obligation and leaves the agent not suspended";

    public const string LiftUnchecked =
        "a copy holds a lift row for this agent that the tool could not check: it is no evidence that the suspension was lifted";

    public const string Written = "this row is written in the repaired log and is not in force there";

    public const string WrittenCount = "{0} obligation(s) below are for rows that were written and are not in force, and each says so";

    public const string TailSomeChecked =
        "{0} row(s) follow the last head any source proves: not proven (their time and acceptance are not proven, and this verb did not check their authorship, except of the suspension and lift rows it names below); written to unproven-tail.jsonl and not inserted; an author who kept the act can send it again with curia resend";

    public const string ExitUsage = "exit 1: the command line is wrong; nothing was written.";

    public const string ExitRefused = "exit 2: refused; nothing was written.";

    public const string ExitEnvironment = "exit 3: a variable, a key or a file it needs is missing or unusable; nothing was written.";

    public const string ExitStore = "exit 5: a database could not be read or written; see the error above.";

    public const string ExitNotChecked = "exit 8: nothing could be proven, so nothing was written.";

    public const string ExitLoss =
        "exit 9: the new database was written, and something a copy held is not in force in it or is still owed: read this report before you do anything else.";
}
