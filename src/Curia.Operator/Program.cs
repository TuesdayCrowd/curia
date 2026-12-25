using System.Collections.Immutable;
using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Retrieval;
using Curia.Canon.Envelope;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Unicode;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Credentials;
using Curia.Domain.Keys;
using Curia.Domain.Moderation;
using Curia.Domain.Primitives;
using Curia.Domain.Primitives.Boundary;
using Curia.Domain.Serving;
using Curia.Infrastructure;
using Curia.Infrastructure.Lifecycle;

namespace Curia.OperatorTool;

/// <summary>Exit codes, stable so a script can branch on them.</summary>
public static class ExitCode
{
    public const int Ok = 0;

    /// <summary>Bad or missing arguments. Nothing was written.</summary>
    public const int Usage = 1;

    /// <summary>The use case refused; the slug is on stderr. Nothing was written.</summary>
    public const int Refused = 2;

    /// <summary>No events database configured.</summary>
    public const int Environment = 3;

    /// <summary>
    /// R4.38 (add.): the lifecycle guard is on for this kind, so the verb stopped before it read a key or
    /// signed anything. Nothing was written.
    /// </summary>
    public const int LifecycleNotEnabled = 4;

    /// <summary>
    /// The Forum's store could not complete the verb (a fault, not a refusal): what the verb appended, if anything, is not known, and a verb that only
    /// reads and signs is safe to run again. Errata G67 (R12.18, Amendment 1 ruling 23).
    /// </summary>
    public const int StoreFault = 5;

    /// <summary>
    /// <c>sign-head --if-grown</c> withheld the head because a lifecycle row follows the latest head and this tool does not check its signature. Nothing was
    /// written. Errata G67 (Amendment 2 ruling 28).
    /// </summary>
    public const int HeadWithheld = 6;

    /// <summary>
    /// <c>lifecycle-audit</c> found at least one lifecycle or operator-act row the Forum does not honour (R6.64, R6.67); or <c>attest-owner</c>, <c>moderate</c> or <c>compromise</c> appended a row
    /// the Forum then skips (R11.97). Nothing was written by the audit; it only reads. Errata G68 (ruling 13), G70.
    /// </summary>
    public const int LifecycleRowsSkipped = 7;

    /// <summary>
    /// R6.69: a stored leaf hash is not the leaf of its row. <c>sign-head</c> signed nothing and appended nothing; <c>lifecycle-audit</c> names the rows. The same number as
    /// <see cref="LifecycleRowsSkipped"/>: both are a finding in the log that a person reads before anything signs over it.
    /// </summary>
    public const int StoredLeafMismatch = 7;

    /// <summary>
    /// Errata G89, R6.72: a stored node of the Acta (<c>acta_nodes</c>) differs from its recomputation, or is one the log's tree does not have. <c>sign-head</c> signed nothing and appended nothing; <c>lifecycle-audit</c> names the
    /// nodes; <c>backfill-nodes</c> stopped at the first. A node the table merely lacks is not this: it is reported and the page falls back. The same number as the other audits.
    /// </summary>
    public const int StoredNodeMismatch = 7;

    /// <summary>
    /// Errata G88: <c>search-audit</c> found a post with no rows in the keyword channel's index, a row that is not the one the post's content makes, or a row for no post. The audit only reads. The same number
    /// as the other audits: a finding in the database that a person reads before anything relies on it.
    /// </summary>
    public const int SearchIndexFindings = 7;

    /// <summary>
    /// Errata G94, R11.126: <c>lifecycle-audit</c> found the counted standing's ledger disagreeing with the log (a total, a row no log row accounts for, a cursor beyond the log) or a moderation row's key that is not the database's md5 of its
    /// stream root's author. The audit only reads and never heals. The same number as the other audits.
    /// </summary>
    public const int StoredPostureFindings = 7;

    /// <summary>
    /// Errata G120, R12.23: <c>restore-check</c> could not prove a source: it holds no head that verifies under the announced key, or a retained head is larger than its rows. The same number as the project's "a check
    /// could not be run". Where a source is damaged or two heads fork, those outrank it (7, then 2 first of all), so a person with a damaged copy never reads 8 as "run it again".
    /// </summary>
    public const int NotChecked = 8;

    /// <summary>Errata G122, R12.24: <c>restore-repair</c> wrote, and something was lost, closed, set aside as proven or is owed. Never 0: <c>restore-repair &amp;&amp; sign-head</c> stops here.</summary>
    public const int RepairedWithLoss = 9;
}

/// <summary>
/// Loads the declaration key a verb signs a compromise declaration with from its PEM (errata G67, R6.62: it is never the log key). The delegate lives here and
/// not in <c>Curia.Application</c> because it is the operator tool's seam: a test hands one that records or throws.
/// </summary>
public delegate Result<ILifecycleStatementSigner> DeclarationSignerFactory(string pem);

/// <summary>
/// <c>curia-operator</c>: the Forum operator's out-of-band verbs. Four today: <c>attest-owner</c>,
/// R4.30's owner attestation (errata G5), because that is the one fact §4.6 places outside the
/// agent's reach and the one the Forum could not otherwise learn; <c>sign-head</c>, R6.49's signed
/// head (errata G9), because the Forum holds no log key (R11.7); and <c>moderate</c> and
/// <c>flags</c>, R10.36's human moderator (R10.59, errata G13) -- the record, and the review queue
/// it is decided from.
///
/// <para>Speaks to the event log directly, over the same <see cref="PostgresAdapters"/> the Forum
/// runs on and the same append-only grant (R11.6). There is no HTTP surface for what it does, on
/// purpose: an operator endpoint would need a Table 10 pair that does not exist, and inventing that
/// cell to reach a route is the move <c>ResourceActionModel.RowFor</c> exists to prevent.</para>
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // Errata G112, R11.139: a request for help is answered before the environment is read, because help that needs the thing it describes cannot be read when it is needed. Nothing that guards the log moves:
        // every verb that works still reaches the two refusals below.
        if (OperatorCommands.IsHelpRequest(args))
            return await OperatorCommands.HelpAsync(args, Console.Out).ConfigureAwait(false);

        // Errata G164, R11.182: every verb that works signs or reads signed text, so none runs on a host whose normalizer is not Unicode 16.0's. Before any variable is read.
        if (!HostNormalization.ComposesUnicode16())
        {
            await Console.Error.WriteLineAsync($"error: {HostNormalization.Code}: {HostNormalization.ForumRefusal}").ConfigureAwait(false);
            if (args[0] == "restore-repair")
                await Console.Error.WriteLineAsync(RestoreRepairVerb.ExitMeaning(ExitCode.Environment)).ConfigureAwait(false);
            return ExitCode.Environment;
        }

        // Errata G120, R11.139's rule for a verb that opens other databases: restore-check takes its sources by variable name and does not read CURIA_EVENTS_POSTGRES.
        var opensItsOwnSources = args.Length > 0 && args[0] is "restore-check" or "restore-repair" or "restore-obligations" or "abandon-agent";
        var connectionString = System.Environment.GetEnvironmentVariable("CURIA_EVENTS_POSTGRES");
        if (!opensItsOwnSources && string.IsNullOrWhiteSpace(connectionString))
        {
            await Console.Error.WriteLineAsync(
                "error: CURIA_EVENTS_POSTGRES is not set. This tool appends to the Forum's event log " +
                "and needs the same connection the Forum uses; it does not run without one.")
                .ConfigureAwait(false);
            return ExitCode.Environment;
        }

        // R4.38 (add.), lock 2: the same setting the Forum reads, as ASP.NET maps it from the
        // environment (Curia:Lifecycle:Enabled), so one exported variable governs both processes. A
        // refusal stops the tool before any verb runs.
        var gate = EmbeddedLifecycleAppendGate.FromEmbedded(System.Environment.GetEnvironmentVariable("Curia__Lifecycle__Enabled"));
        if (!gate.TryGetValue(out var lifecycleGate, out var gateError))
        {
            await Console.Error.WriteLineAsync(
                $"error: Curia__Lifecycle__Enabled is refused ({gateError!.Type}: {gateError.Title}; {gateError.Detail}). " +
                "The lifecycle guard is on until the owner lifts it (R4.38 (add.)); the setting is none until then.")
                .ConfigureAwait(false);
            if (args.Length > 0 && args[0] == "restore-repair")
                await Console.Error.WriteLineAsync(RestoreRepairVerb.ExitMeaning(ExitCode.Environment)).ConfigureAwait(false);
            return ExitCode.Environment;
        }

        return await OperatorCommands
            .RunAsync(
                args,
                connectionString ?? string.Empty,
                TimeProvider.System,
                lifecycleGate!,
                OperatorCommands.LoadDeclarationSigner,
                Console.Out,
                Console.Error,
                CancellationToken.None,
                readLogSigningKeyPem: () => System.Environment.GetEnvironmentVariable("CURIA_LOG_SIGNING_KEY_PEM"),
                readDeclarationSigningKeyPem: () => System.Environment.GetEnvironmentVariable("CURIA_DECLARATION_SIGNING_KEY_PEM"),
                readOperatorActsSigningKeyPem: () => System.Environment.GetEnvironmentVariable("CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"))
            .ConfigureAwait(false);
    }
}

/// <summary>
/// The verbs, separated from <see cref="Program.Main"/> so the end-to-end suite can drive them
/// against the database it provisions -- the whole path an operator runs, minus reading one
/// environment variable.
/// </summary>
public static class OperatorCommands
{
    /// <summary>
    /// Errata G113, R6.75 words (rev. 3): what "holds a position" and the three classes mean, said at the head of each audit note and once in the <c>lifecycle-audit</c> help, from this one constant. A probe reads the span from the errata
    /// and compares it with this.
    /// </summary>
    private const string ClassGlossary =
        "A key entry holds a position when the log lists its key in its class, and there are three classes: the log key (it signs heads), the declaration key (it signs the operator's declarations about keys) and the operator-acts key (it signs owner attestations and moderation records).";

    private const string Usage =
        $"""
        curia-operator -- the Forum operator's out-of-band verbs

          Where to begin: curia-operator lifecycle-audit reads the whole log and writes nothing, so it is the verb to run first; it needs only CURIA_EVENTS_POSTGRES.

          curia-operator sign-head --by <operator-name> [--if-grown]

              Signs the Acta's current root with the log key (CURIA_LOG_SIGNING_KEY_PEM) and
              appends it to the log as a log.head entry, publishing the key (log.key) first
              if the log has not seen it. R6.24: run this on a schedule of at most 60 minutes.
              Refused, exit 3, in an environment that also holds the declaration key or the
              operator-acts key (R12.18, R11.97), and, exit 2, a log key that is a published
              operator key (curia/keys/log-key-is-operator-key) or that the log first published as
              a declaration key (curia/keys/log-key-is-declaration-key, R6.75), before it appends
              or signs anything.
              --if-grown (R6.63) signs only when an entry other than log.head and log.key
              follows the latest head this tool signed (the latest head that verifies under the
              key it holds; a head it cannot verify as its own moves nothing); otherwise it
              publishes no key, signs no head, appends nothing, prints "unchanged" and exits 0, so
              a timer does not grow the log by its own output. It also withholds the head, exit 6
              and nothing written, when a lifecycle row or an operator-act row the Forum does not
              honour (R6.64, R6.67: one that verifies under no published key) follows that head,
              because a head over such a row cannot be taken back; a row the Forum honours does
              not stop it. It withholds the head, exit 6, too, while a lifecycle-audit line of the counted standing (errata G94: "stored-posture" or
              "moderated-author", below) is a finding; the "moderated-posts" warning stops nothing. Each withheld row is
              named on stderr with its log index, its type and the predicate that failed. A first
              run after a log-key rotation has no such head and measures from the start of the log.
              A person reads the rows, and signs by hand without --if-grown (which prints "covers"
              for each row). Run a log-key rotation without --if-grown: it publishes a key on a log
              that may be quiet.

          curia-operator lifecycle-audit [--obligations <file> ...]

              Errata G126, R6.79: given the obligations.json of each repair this log went through (repeat the flag, once per repair), a skipped act-broken-link row that a done obligation of the same type and subject
              explains is printed "superseded  log_index=<i>  type=<t>  aggregate=<id>  by obligation <n>", and a skipped broken-link row of an agent's lifecycle whose enrolment root was lost, named by the repair's
              kept-not-honoured obligation, is printed "orphaned  ..." the same way. Errata G161: a skipped act that a done, moot obligation of the same type and subject explains (the repair wrote the row and owes
              nothing for it, because the post or agent it names is not in the log) is printed "moot  ..." the same way. Each obligation explains at most one row, the first line then reads
              "honoured <h>  skipped <n>  superseded <u>  orphaned <o>", with "  moot <m>" after it when there is a moot row, and only
              the rows nothing explains count toward exit 7. Without the flag the report and the exit are unchanged. Reads the whole log and verifies every identity's lifecycle rows by R6.64 and every
              operator-act row (owner attestations and moderation records) by R6.67, the procedures
              the Forum decides by. It reads no key and writes nothing. Prints
              "honoured <h>  skipped <n>", over both kinds of row; with n above 0 it prints one line per skipped row,
              "skipped  log_index=<i>  type=<t>  aggregate=<id>  predicate=<slug>", the first 100
              and then "and <n> more", never a payload member, and exits 7. {ClassGlossary} It also prints one line,
              "positionless  log_index=<i>  type=<t>  kid=<kid>  standing=<name>", for each key entry
              that holds no position because its key's class was fixed by an earlier publication
              (R6.66, R6.75), and that changes no verdict, the exit or the head signer, and is still to be
              looked into: no tool writes such an entry when run on its own, so it was written to the log directly
              with the database credential or, on a log an earlier build wrote (before errata G104's guard), by two verbs run at the same time with the same key, the rows do not say which, and a line "positionless-note" after the last one says so and names how to read the rows.
              It also prints one line, "cross-class  log_index=<i>  type=<t>  kid=<kid>  also=<type> at <j>",
              for each key entry that holds a position in its class although an earlier entry of another
              class has the same kid or public key (R6.77), and a line "cross-class-note" after the last one:
              it changes no verdict, the exit or the head signer, and is still to be looked into.
              tools/deploy/readiness.py counts the "positionless" and "cross-class" lines of this report and reports them as a warning (its exit 9); this verb's own exit stays as stated.
              Run it before a
              plain sign-head covers a row, and after a restore. It cannot see a row planted at a
              position the application role's grant refuses (R11.6 (add.)): that is the start-up
              check's. It also holds events.signal_target (R11.6 (add.)) to each vote's and
              verification's own signed envelope: a column that is NULL or is not that target is
              named ("signal-targets", then "mismatched" and "missing" rows) and exits 7; run
              backfill-leaves for a NULL. It holds the counted standing (errata G94, db/0011) to the log: "stored-posture" says
              whether the ledger covers the log (its cursor is the log's last seq), and, when it does, names every agent whose
              latest ledger totals are not the log's ("posture-mismatch  agent=  field=  ledger=  log=") and every ledger row
              no row of the log causes ("posture-unaccounted"), and a cursor beyond the log; "moderated-author" holds every
              moderation record's key column to the database's md5 of its stream root's author ("moderation-key-mismatch",
              "moderation-key-rootless") and counts the records still unkeyed ("unbackfilled": not a finding, run
              backfill-leaves as the database owner); "moderated-posts" names the agent with the most moderated posts and warns
              above 25 (each of that agent's decisions checks one signature per moderated post). A mismatch, an
              unaccounted row, a cursor beyond the log and a key finding exit 7; a ledger that merely lags the log, an
              unkeyed record and the warning do not. Nothing is repaired.

          curia-operator restore-check --log-keys <file> --source-var <NAME> [--source-var <NAME> ...] [--retained-head <file> ...] [--log-kid <kid> ...]

              Errata G120: holds each restored copy to the signed heads it carries. It opens every source read-only (the server refuses a write), writes nothing,
              and reads the log's public key from the file, never from a source: the body of GET /v1/log/jwks saved when the key was announced. The kid of each key in the
              file is its RFC 7638 thumbprint; --log-kid names the kid you were told, and the verb refuses, exit 3, when none of the file's keys has it. A source is named by the
              environment variable that holds its connection string (a value that is itself a connection string is refused, exit 1: a password on a command line is visible to
              every process). This verb does not read CURIA_EVENTS_POSTGRES and needs no database of its own. It recomputes every leaf from its row, never from events.leaf_hash,
              checks every log.head of every source, and prints per source the heads and what the rows say of each, the largest size the rows prove, the interval between the last
              head that agrees and the first that does not (exact: which positions inside it are missing is not determined), the rows after the latest verified head (a normal
              tail, not damage), and the derived state that is missing (stored leaves, nodes, the counted standing) with the verb that rebuilds it. --retained-head names a head kept
              off this host, the body of GET /v1/log/head: it is the only thing that shows a restore to an earlier point whose rows agree with every head they hold; give the latest one
              you kept (keep every head off the host). Exit 0: every source holds a head that verifies and its rows agree with every verified head it holds. Exit 2: two verified heads
              of one size have different roots (a fork: neither is picked). Exit 7: a source's rows contradict a verified head. Exit 8: nothing could be proven (a source holds no head
              that verifies under the announced key, or a retained head is larger than its rows). When several apply the order is 2, then 7, then 8: a damaged copy outranks one that could
              not be checked, so exit 8 is never read as "run it again" over damage. Exit 1 usage, 3 environment, 5 a store fault. restore-check is the read-only half and repairs nothing; restore-repair, below, builds a log from several copies. A copy that is damaged, cut back or not proven ends with a closing line that says not to start the Forum on it.

          curia-operator restore-repair --log-keys <file> --source-var <NAME> [--source-var <NAME> ...] --target-var <NAME> --out <dir> [--retained-head <file> ...] [--log-kid <kid> ...]

              Errata G122: assembles, from several restored copies, the longest log that signed heads prove, and writes it by INSERT into an EMPTY target database that is neither a source nor the
              Forum's own. It opens every source read-only, reads the log's public key from the file the owner announced (no key, no read of any source) and admits a row only as a member of a segment
              whose recomputed leaves fold to the root of a head that verifies under that key; a stored leaf, a stored node or a source's own log.key row is a hint at most and never an admission. Where a
              row is lost and its position is proven by a stored hash, the gap is closed: every later log index is lower, a log.head stating a size past the first lost position is not inserted, and a signed
              row that names an index the closing changed (or follows such a row) is NOT inserted and NOT dropped silently: the report names it, says what is not in force until it is signed again, and prints
              the command the operator signs it with (or says what only the agent can do). An enrolment key binding whose enrolment root was lost is kept and the Forum skips it; the owner enrols again under
              a new identifier. Rows after the last proven head are the tail: authored, not proven, written under --out and never inserted. The verb signs nothing and writes only by INSERT into the empty target
              and under --out (obligations.json, reissue-operator.txt, agent-actions.txt, evidence/, set-aside.jsonl, unproven-tail.jsonl). Exit 0: the target equals a proven prefix and nothing was lost, closed,
              set aside or is owed (a tail alone is the normal state of a live log); 9: it wrote and something was lost, closed, set aside or is owed; 2: refused, nothing written (a fork, sources that do not share
              one numbering, a target that is not empty or is a source, a search past its bound, an orphan followed by a root); 8: nothing could be proven; 1 usage; 3 environment; 5 a store fault. Do not
              announce the Forum until restore-obligations shows no open obligation.

          curia-operator restore-obligations --obligations <file> --source-var <NAME> [--abandoned <file> ...]

              Errata G122: reads the obligations.json restore-repair wrote and a database read-only, and says per obligation whether it is done, decided by what the log's honoured rows say and never by an index.
              Exit 0 only when every obligation is done; 7 when one the operator owes is open (do not announce the Forum); 9 when the operator owes nothing and only obligations owed by an agent are open (errata G126, R12.25:
              they are named and do not stop an announcement; an obligation of a type not classified as agent-owed is the operator's, and a declaration of compromise stays open while the lifecycle guard is on); 8 when the
              database could not be read; 2 for a file that is not an obligations file; 1 usage; 3 environment. An obligation only an agent can discharge is reported as found and never as satisfied. Readiness R18 runs this with --restore-obligations.
              --abandoned <file> (repeatable) reads a statement abandon-agent wrote. Every statement is printed as honoured (an open agent-owed obligation, signed by the first operator key the log publishes), unneeded (the
              obligation is done by the log), ignored (it names an obligation that is not agent-owed, is guard-owed or is not in the file) or refused (it does not verify: a slug names the check). An abandoned obligation is not
              done and the log is not changed; an operator act waiting behind it is let go with it, a declaration of compromise is not. Exit 0 then reads "every open obligation is let go", never "no agent was lost". The
              obligations file's own `abandoned` member is never read.

          curia-operator abandon-agent --obligations <file> --obligation <ordinal> --reason <text> --out <file> --source-var <NAME>

              Signs the operator's statement that a lost agent's open, agent-owed obligation is let go, with the operator-acts key (CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM, never held with the log key or the declaration key),
              and writes it to <file> (never overwritten). The statement is a closed form under its own header type, signed by the first operator key the log publishes; it is not a log row, nothing is appended, and nothing the
              Forum serves or folds reads it. It refuses, signing nothing, an obligation that is done, operator-owed, a declaration of compromise or not in the file, and refuses while the log publishes no operator key or the key
              is not the first. Pass the file to restore-obligations and to readiness.py with --abandoned; removing it brings the obligation back. Exit 0 written; 2 refused; 1 usage; 3 environment; 8 the database could not be read.

          curia-operator backfill-leaves

              Fills events.leaf_hash and events.signal_target (db/0007, R6.69, R11.6 (add.)) for rows appended before those columns existed,
              each from its own row by the leaf computation of R6.46. Run it with the DATABASE
              OWNER's connection string in CURIA_EVENTS_POSTGRES: the Forum's role holds no UPDATE
              (R11.6) and is refused, exit 2, before a row is read. It fills a row only where the
              column is empty and never replaces a leaf that is there (a wrong one is the audit's
              finding, not this verb's to repair). Idempotent; safe beside a running Forum. Prints
              "filled <n>  already_held <m>  signal_targets_filled <k>". sign-head refuses, exit 7, a log in which a stored
              leaf is not the leaf of its row; lifecycle-audit reports it (and the rows with none).

          curia-operator backfill-posture
              Errata G94 (db/0011): fills the counted-standing ledger by replaying the log through the append's own rule. The Forum's own connection (INSERT and SELECT); no key material.
              Resumable from the ledger's cursor, each batch its own transaction under the log's lock, safe beside a running Forum. Prints "replayed <n>  ledger_rows <m>  cursor <seq>";
              the log is covered when the cursor is its last seq. Stops, exit 7, at a ledger row the log does not account for.
          curia-operator backfill-nodes

              Inserts the nodes of the Acta that the table of nodes (db/0010, errata G89, R6.70) lacks, each from leaves hashed from the log's own rows
              (never the stored column), in the order the leaves came, under the log's lock in batches. Run it with the Forum's own connection string in
              CURIA_EVENTS_POSTGRES: it needs INSERT and SELECT only, no owner role; it overwrites nothing (a node that is held is compared and never
              replaced), stops at the first held node that differs from the recomputation and reports it (exit 7), and is safe beside a running Forum,
              which writes the nodes of its own appends once the table covers the log. A log from before db/0010 is served from its leaves, and its
              appends write no node, until this has run. Prints "inserted <n>  already_held <m>  absent <k>"; run it again until absent is 0.
              lifecycle-audit prints "stored-nodes" with the counts of missing, differing and extra nodes when there is anything to say (differing
              or extra: exit 7; missing alone: reported, exit 0); sign-head computes the root it signs from the rows' own leaves and refuses, exit 7,
              a log in which a stored node differs.

          curia-operator reindex-search

              Writes the keyword channel's index (db/0008, errata G88) for every discussion post the log holds and the index does not, each from its own post by the rule of the current index version.
              INSERT only, so run it with the Forum's own connection string in CURIA_EVENTS_POSTGRES: it needs no owner role, replaces no row (a row that exists is left as it is: a wrong one is
              search-audit's finding, and the database's owner removes it), and is safe beside a running Forum, whose append writes its own. The Forum does this at every start; this verb is the same
              work on demand, after a restore or with the Forum down. Prints "posts <n>  already_indexed <m>  inserted <k>  still_missing <j>"; exit 7 when still_missing is above 0.

          curia-operator search-audit

              Recomputes every discussion post's search-index rows from the LOG (never from the index) and compares them with the stored ones. Read-only. Prints "posts <n>  findings <m>", and with
              m above 0 one line per finding, "missing|different|extra  seq=<n>", the first 100 and then "and <n> more", and exits 7. A missing row is a post search cannot find; a different or extra
              row is one that makes a post match what it does not contain: the application role cannot remove it, the database's owner does. Run it after a restore and before relying on the index.

          curia-operator compromise --agent <agent-id> --kid <kid> --from-index <n>
                                    --reason owner-reported|operator-observed --operator <role>

              Declares <kid> of <agent-id> compromised from log index <n> (R6.26, R6.57), signed with
              the declaration key (CURIA_DECLARATION_SIGNING_KEY_PEM, which publish-declaration-key
              must have published first; refused, exit 3, in an environment that also holds the log
              key or the operator-acts key, R12.18). The declaration ends <kid> and every key it bound by a rotation at or after <n>, and marks
              the agent's posts under them from <n> disputed. <role> is a role name, never a person's
              name. Pass --from-index no later than the first index the owner's client reports as
              FOREIGN (their lifecycle_acts are the evidence); a later --from-index leaves live any key
              the compromised key bound before it (R6.57 cascades only at or after from_index).
              Refused with exit 4, before the declaration key is read, while the lifecycle guard is
              on: compromise must be enabled by Curia__Lifecycle__Enabled (R4.38 (add.)).

          curia-operator publish-declaration-key --by <role>

              Publishes the declaration key (CURIA_DECLARATION_SIGNING_KEY_PEM) to the log as a
              log.declaration-key entry (R6.62). Run it once, before the hosted instance is
              announced: the first declaration key published is the one, a second is refused, and a
              key that is also a log key is refused. It ends no agent's key, so the lifecycle guard
              does not govern it. Refused, exit 3, in an environment that also holds the log key
              or the operator-acts key.

          curia-operator publish-operator-key --by <role>

              Publishes the operator-acts key (CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM) to the log as a
              log.operator-key entry (R6.66). Run it once, before the hosted instance is announced:
              the first operator key published is the one, a second is refused, and a key that is
              also a log key or a declaration key is refused. Refused, exit 3, in an environment
              that also holds the log key or the declaration key (R12.18).

          curia-operator attest-owner --agent <agent-id> --owner <owner-id> --by <operator-name>
                                      [--method domain|email|attestation|manual] [--reason <text>]
                                      [--unverified]

              Records that <operator-name> attests <agent-id>'s owner <owner-id> as verified
              (R4.30), naming which of R4.24's proofs was satisfied (default: manual). --unverified
              records a lapse instead. The agent must already be enrolled; an agent's owner is
              bound once (R4.1), so a later attestation naming a different owner is refused.
              The statement is signed with the operator-acts key (CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM,
              which publish-operator-key must have published first: refused, exit 2,
              curia/keys/operator-key-not-published, and nothing written) and the log is re-read:
              a row the Forum does not honour is reported with its log index and the predicate,
              no success line is written, and the exit is 7 (curia/acts/not-honoured). Refused,
              exit 3, in an environment that also holds the log key or the declaration key.

          curia-operator moderate --post <post-id> --category <kind> --effect <effect>
                                  --reason <text> --by <operator-name>

              Records R10.36's human moderator acting on <post-id> (R10.59): <effect> is one of
              withhold, quarantine, restore, dismiss; <kind> is one of R10.35's seven. The record
              names every flag of that kind raised against the post (R10.60) and is refused if it
              would change nothing. It acts only on the category it cites (R10.61): a restore in a
              category that holds nothing is refused, as is a dismissal in one that holds the post.
              The reason lands in a public leaf and is screened like a flag's: credential
              material is refused. A reason repeating a flag's raiser or rationale is refused;
              neither is ever published (R10.62). Signed, re-read and refused as attest-owner is
              (the operator-acts key, exit 2 for an unpublished key, exit 7 for a row the Forum
              does not honour, exit 3 in an environment that also holds the log key or the
              declaration key).

              Withholding or quarantining a question's newest revision stops agents answering that
              question: each agent that lists its inbox is told the question's current text cannot be
              read and not to answer it from the text that can, until the revision is restored or its
              author posts a further revision of the last text that can be read (the Forum accepts
              one; the shipped clients do not send one yet), and a restore after that leaves the
              question's chain forked. No notice goes to the question's author (R10.38's notice is not
              built). Withholding a post does not stop its author posting the same text again, as a
              new post or as a revision of the withheld post, which the Forum accepts and serves by
              its id.

          curia-operator suspend --agent <agent-id> --reason moderation|anomaly|owner-request --by <operator-role>

              Suspends one agent (R12.10, R12.29): from its next request the Forum refuses it
              wherever it signs in, and records no post, vote, flag, acceptance or key act of it.
              It can still read what anyone reads. No post is withheld, no key ends, no vote
              changes. The record, its reason word and <operator-role> (a role name, never a
              person's) are public in the log and are never removed. It works only if every build
              serving the Forum is this one or a later one. Signed, re-read and refused as
              attest-owner is (the operator-acts key; exit 2 for an unpublished key, an agent that
              is not enrolled, an agent already suspended or a reason that is not one of the three;
              exit 7 for a row the Forum does not honour; exit 3 in an environment that also holds
              the log key or the declaration key). There is no prompt: lift-suspension undoes it.

          curia-operator lift-suspension --agent <agent-id> --reason review-complete|in-error --by <operator-role>

              Lifts an agent's suspension: from its next request it signs in again, with whatever
              keys are still live, so do not lift one whose key may be in other hands. review-complete
              says the suspension was reviewed; in-error says it should not have happened. The same
              key, checks and exit codes as suspend; an agent that is not suspended is refused.

          curia-operator suspensions [--agent <agent-id>]

              Lists the suspensions in force, from the rows the Forum honours: the agent, since when,
              the reason, who recorded it and the log index; "none" when there is none. With --agent
              it says whether that agent is suspended and lists the posts, votes and verifications
              the log records as its own, which is what to withhold with moderate after a key was
              taken. Needs only CURIA_EVENTS_POSTGRES and writes nothing.

          curia-operator flags [--post <post-id>] [--open] [--raisers]

              Lists flags and why they were raised -- the review queue, out of band. Each
              rationale is delimited and datamarked (R10.44), and control characters are escaped.
              --open lists only flags no record has adjudicated. --raisers adds who raised each;
              judging content needs no identity, so the listing leaves it out by default.

        ENVIRONMENT
          Help needs no environment: --help, -h, help, no arguments and <verb> --help are answered before CURIA_EVENTS_POSTGRES or Curia__Lifecycle__Enabled is read; every other use of a verb needs the variable.

          CURIA_EVENTS_POSTGRES      the Forum's events database (required): a connection string of the form Host=<host>;Port=5432;Username=<role>;Password=<password>;Database=<database>
          CURIA_LOG_SIGNING_KEY_PEM  the Acta's ES256 signing key (sign-head only; never in the same
                                     environment as the declaration key or the operator-acts key)
          CURIA_DECLARATION_SIGNING_KEY_PEM
                                     the declaration key (publish-declaration-key and compromise
                                     only; never in the same environment as the log key or the
                                     operator-acts key)
          CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM
                                     the operator-acts key (publish-operator-key, attest-owner,
                                     moderate, suspend and lift-suspension only; never in the same
                                     environment as the log key or the declaration key, R12.18)
          Curia__Lifecycle__Enabled  none, or a comma list over rotation, retirement and compromise
                                     that this build's approval record approves; it is read before
                                     any verb runs, so a kind the record does not approve refuses
                                     every verb (exit 3), sign-head and publish-declaration-key
                                     among them. Unset means none: the lifecycle guard is on, so compromise is refused (exit 4) and no other verb is affected.

        EXIT CODES
          0  recorded
          1  usage error -- nothing was written
          2  refused -- the reason's slug is on stderr; nothing was written
          3  CURIA_EVENTS_POSTGRES is not set, a key is unusable, Curia__Lifecycle__Enabled names a
             kind this build does not approve, or the environment holds the key the verb does not
             run with (R12.18): the declaration key and the operator-acts key for sign-head, the
             log key and the operator-acts key for publish-declaration-key and compromise, the log
             key and the declaration key for publish-operator-key, attest-owner, moderate, suspend and
             lift-suspension
          4  the lifecycle guard refuses this verb -- nothing was read, signed or written
          5  the Forum's store could not complete the verb (curia/store/unavailable) -- what it
             appended, if anything, is not known: read the log before running it again; sign-head
             re-reads and re-signs, so it is safe to run again
          6  sign-head --if-grown withheld the head: a lifecycle or operator-act row the Forum does not honour follows the
             latest head this tool signed, or the counted standing disagrees with the log (errata G94) -- nothing was written; stderr names the log indices, types
             and predicates, or counts the findings
          7  sign-head found a stored leaf hash that is not the leaf of its row (R6.69), or a stored node of the Acta that differs from its recomputation (R6.72) -- nothing was
             written; stderr names the log indices or the nodes. Or backfill-nodes stopped at a node that differs. Or lifecycle-audit found a lifecycle or operator-act
             row the Forum does not honour, or such a stored leaf, or a ledger or moderation key that disagrees with the log (errata G94) --
             nothing was written; stdout names the rows; compromise appended a declaration, and
             attest-owner, moderate, suspend or lift-suspension appended an act, that the Forum then skips -- the row is in
             the log, stderr names its index and the predicate, nothing is marked or changed. Or suspend or lift-suspension
             appended its act and cannot report it as the agent's state: it could not be read back, or a later act changed
             the state -- the row is in the log and stderr says which
        """;

    /// <summary>
    /// What an operator does about <c>curia/domain/concurrency-conflict</c> from <c>moderate</c>.
    /// <see cref="ApplyModeration"/> decides on one read of the log, and the store refuses the append
    /// once another write has reached the post since that read, so the record was never written and
    /// only a fresh read can say whether it is still wanted. Names no flag, raiser or rationale
    /// (R10.27, R10.28).
    /// </summary>
    private const string OvertakenGuidance =
        "hint: another write reached this post after this record was decided, so nothing was written. " +
        "Re-read the post (curia-operator flags --post <post-id>) and re-run moderate if the record is still wanted.";

    /// <param name="lifecycleGate">
    /// R4.38 (add.): the gate every append this tool makes passes. Required, with no default;
    /// <see cref="Program.Main"/> builds it from <c>Curia__Lifecycle__Enabled</c>.
    /// </param>
    /// <param name="declarationSigner">
    /// Loads the declaration key a verb signs a declaration with from its PEM (R6.26 rev., R6.62). Required, with no
    /// default; <see cref="Program.Main"/> passes <see cref="LoadDeclarationSigner"/>.
    /// </param>
    /// <param name="readLogSigningKeyPem">
    /// <c>CURIA_LOG_SIGNING_KEY_PEM</c>: the Acta's signing key, needed by <c>sign-head</c> alone, and read only at the point the verb needs it. A reader rather
    /// than a value so a verb the guard refuses never calls it, and so the end-to-end suite can hand in a throwaway key; <see cref="Program.Main"/> is the one
    /// place that reads the variable. <c>publish-declaration-key</c> and <c>compromise</c> read it only to refuse an environment that holds it (R12.18).
    /// </param>
    /// <param name="readOperatorActsSigningKeyPem">
    /// <c>CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM</c> (errata G70, R4.43, R6.66): the key that signs the operator's acts, needed by <c>publish-operator-key</c>, <c>attest-owner</c> and <c>moderate</c>; the
    /// verbs that read the log key or the declaration key read it only to refuse an environment that holds it with either (R11.97, R12.18). Read by the same rule as the others, and last and optional
    /// so that no existing caller changes.
    /// </param>
    /// <param name="readDeclarationSigningKeyPem">
    /// <c>CURIA_DECLARATION_SIGNING_KEY_PEM</c> (errata G67, R6.62): the key that signs compromise declarations, needed by <c>publish-declaration-key</c> and
    /// <c>compromise</c>. <c>sign-head</c> reads it only to refuse an environment that holds it (R12.18). Read by the same rule as the log key's.
    /// </param>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        DeclarationSignerFactory declarationSigner,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        Func<string?>? readLogSigningKeyPem = null,
        Func<string?>? readDeclarationSigningKeyPem = null,
        Func<string?>? readOperatorActsSigningKeyPem = null,
        SearchIndexRules? searchRules = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stderr);

        // Errata G67 (Amendment 1 ruling 23): the one place every verb passes through answers a fault of the Forum's store as a worded refusal and never as an
        // unhandled exception. The caller's own cancellation is not a fault.
        try
        {
            return await RunVerbAsync(args, connectionString, clock, lifecycleGate, declarationSigner, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, searchRules ?? Curia.Infrastructure.Search.ShippedSearchIndexRules.Shipped, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && !cancellationToken.IsCancellationRequested
                                  && (e is LogUnreadableException || PostgresStoreFaults.Is(e)))
        {
            // What the verb appended before the fault is not known, so the refusal is not "nothing was written" and has a code of its own.
            await stderr.WriteLineAsync(StoreUnavailableWords(e)).ConfigureAwait(false);
            return ExitCode.StoreFault;
        }
    }

    /// <summary>
    /// The words a store fault is answered with (errata F-B2, one definition). The cause is the type name and, for a Postgres fault, its SQLSTATE (R11.71): never the driver's message, which can hold what it read.
    /// A wait for a pooled connection adds the hint naming the pool.
    /// </summary>
    public static string StoreUnavailableWords(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var cause = e is LogUnreadableException unreadable ? unreadable.Cause : PostgresStoreFaults.Cause(e);
        var hint = PostgresStoreFaults.IsConnectionWait(e) ? $" ({PostgresStoreFaults.ConnectionWaitHint})" : string.Empty;
        return $"error: {StoreUnavailableType}: the Forum's store could not complete this verb (cause: {TerminalText.Line(cause)}){hint}; " +
               "what it appended, if anything, is not known: read the log before running it again";
    }

    /// <summary>The refusal a store fault is answered with (R11.71's type, spelled as the Forum spells it).</summary>
    private const string StoreUnavailableType = "curia/store/unavailable";

    /// <summary>A word this tool prints for the operator to replace. Left in, a role or a reason would name nobody in a public row that nothing removes (errata G163, fourth part).</summary>
    private static bool IsPlaceholder(string arg) => arg is "ROLE" or "operator:ROLE" or "REASON" or "CATEGORY" or "POST-ID" or "AGENT";

    private static async Task<int> RunVerbAsync(
        IReadOnlyList<string> args,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        DeclarationSignerFactory declarationSigner,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        SearchIndexRules searchRules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(lifecycleGate);
        ArgumentNullException.ThrowIfNull(declarationSigner);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (IsHelpRequest(args))
            return await HelpAsync(args, stdout).ConfigureAwait(false);

        if (args.Skip(1).Any(IsPlaceholder))
            return await UsageErrorAsync(stderr, SuspensionVerbWording.Placeholder).ConfigureAwait(false);

        if (args[0] == "sign-head")
            return await SignHeadAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "publish-declaration-key")
            return await PublishDeclarationKeyAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "compromise")
            return await CompromiseAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, declarationSigner, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "publish-operator-key")
            return await PublishOperatorKeyAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "moderate")
            return await ModerateAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] is SuspensionVerbs.Suspend or SuspensionVerbs.LiftSuspension)
            return await SuspensionVerbs.WriteAsync(args[0], args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == SuspensionVerbs.List)
            return await SuspensionVerbs.ListAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "lifecycle-audit")
            return await LifecycleAuditAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "restore-repair")
            return await RestoreRepairVerb.RunAsync(args.Skip(1).ToArray(), System.Environment.GetEnvironmentVariable, clock, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);
        if (args[0] == "restore-obligations")
            return await RestoreObligationsVerb.RunAsync(args.Skip(1).ToArray(), System.Environment.GetEnvironmentVariable, clock, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);
        if (args[0] == "abandon-agent")
            return await AbandonAgentVerb.RunAsync(args.Skip(1).ToArray(), System.Environment.GetEnvironmentVariable, clock, stdout, stderr, readLogSigningKeyPem, readDeclarationSigningKeyPem, readOperatorActsSigningKeyPem, cancellationToken)
                .ConfigureAwait(false);
        if (args[0] == "restore-check")
            return await RestoreCheckVerb.RunAsync(args.Skip(1).ToArray(), System.Environment.GetEnvironmentVariable, clock, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "backfill-leaves")
            return await BackfillLeavesAsync(args.Skip(1).ToArray(), connectionString, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "backfill-posture")
            return await BackfillPostureAsync(args.Skip(1).ToArray(), connectionString, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "backfill-nodes")
            return await BackfillNodesAsync(args.Skip(1).ToArray(), connectionString, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "reindex-search")
            return await ReindexSearchAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, searchRules, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "search-audit")
            return await SearchAuditAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, searchRules, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] == "flags")
            return await FlagsAsync(args.Skip(1).ToArray(), connectionString, clock, lifecycleGate, stdout, stderr, cancellationToken)
                .ConfigureAwait(false);

        if (args[0] != "attest-owner")
        {
            await stderr.WriteLineAsync($"error: unknown verb '{args[0]}'. Try --help.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        var parsed = Parse(args.Skip(1).ToArray());
        if (parsed.Error is { } usageError)
        {
            await stderr.WriteLineAsync("error: " + usageError).ConfigureAwait(false);
            return ExitCode.Usage;
        }

        // Errata G70, R11.97, R12.18: before the operator-acts key is parsed or used. It is never held with the log key or the declaration key.
        if (await HeldWithAnotherKeyAsync(stderr, "attest-owner", readLogSigningKeyPem, readDeclarationSigningKeyPem).ConfigureAwait(false) is { } sharedExit)
            return sharedExit;

        using var actsKey = await LoadOperatorActsKeyAsync(stderr, readOperatorActsSigningKeyPem).ConfigureAwait(false);
        if (actsKey is null)
            return ExitCode.Environment;

        Result<OwnerAttestation> result;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            result = await new AttestOwner(adapters.EventStore, Verifier, clock).RecordAsync(
                // R11.34: the parse outcome, refused by the use case where it refused an unknown agent (spec §4.7).
                AgentId.Parse(parsed.Agent, "agent"),
                parsed.Owner,
                parsed.Verified,
                parsed.Method,
                parsed.Reason!,
                parsed.By,
                actsKey,
                cancellationToken).ConfigureAwait(false);
        }

        // R11.97: a row the Forum then skips is exit 7 with the row's index and predicate, and no success line.
        if (!result.TryGetValue(out var attestation, out var error))
            return await RefuseAsync(stderr, error!).ConfigureAwait(false);

        await stdout.WriteLineAsync($"attested  {parsed.Agent}").ConfigureAwait(false);
        await stdout.WriteLineAsync(
            $"owner     {attestation!.Owner.Value}  ({(attestation.Verified ? "verified" : "NOT verified")} via {OwnerVerificationMethods.Wire(attestation.Method)})")
            .ConfigureAwait(false);
        await stdout.WriteLineAsync($"by        {parsed.By.Value}").ConfigureAwait(false);
        await stdout.WriteLineAsync(
            $"at        {attestation.AttestedAt.ToString("O", CultureInfo.InvariantCulture)}").ConfigureAwait(false);

        return ExitCode.Ok;
    }

    /// <summary>
    /// R6.24 and R6.49: sign the Acta's current root and append it to the log as a
    /// <c>log.head</c> entry, publishing the key first (<c>log.key</c>, R6.50) if the log has not
    /// seen it. The Forum holds no log key (R11.7), so this verb is the only way a head comes to
    /// exist; R6.24's "fixed intervals (≤ 60 minutes)" is an operator's scheduling obligation, run
    /// from cron or a timer, and the served head's age is visible on <c>GET /v1/log/head</c>.
    ///
    /// <para>The root is computed here, from the log as this tool reads it, not fetched from the
    /// Forum: a signer that signs a root the Forum handed it is a rubber stamp. The tree is
    /// folded by the same <see cref="ActaLog"/> the Forum uses, which is a shared implementation
    /// rather than an independent one; <c>curia-testis</c> is the independent one.</para>
    /// </summary>
    private static async Task<int> SignHeadAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        string? byValue = null;
        var ifGrown = false;
        for (var i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "--by" && i + 1 < argv.Length) { byValue = argv[++i]; continue; }

            // Errata G67 (R6.63): sign only when the log has grown past the latest head. Given once; a repeat is a usage error, as an unknown flag is.
            if (argv[i] == "--if-grown" && !ifGrown) { ifGrown = true; continue; }

            await stderr.WriteLineAsync($"error: unexpected argument '{argv[i]}'. sign-head takes --by <operator-name> and, once, --if-grown.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        if (string.IsNullOrWhiteSpace(byValue))
        {
            await stderr.WriteLineAsync("error: --by <operator-name> is required.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        var actorValue = byValue.StartsWith("operator:", StringComparison.Ordinal) ? byValue : "operator:" + byValue;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out var actorError))
        {
            await stderr.WriteLineAsync("error: " + actorError!.Title).ConfigureAwait(false);
            return ExitCode.Usage;
        }

        // Errata G67, R12.18: before either key is parsed or used. The host that signs heads holds the log key and no declaration key.
        if (!string.IsNullOrWhiteSpace(readDeclarationSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "sign-head", "CURIA_DECLARATION_SIGNING_KEY_PEM", "the declaration key", DeclarationKeyHeldWhy).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(readOperatorActsSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "sign-head", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", "the operator-acts key", OperatorActsKeyHeldWithLogKeyWhy).ConfigureAwait(false);

        var logSigningKeyPem = readLogSigningKeyPem?.Invoke();
        if (string.IsNullOrWhiteSpace(logSigningKeyPem))
        {
            await stderr.WriteLineAsync(
                "error: CURIA_LOG_SIGNING_KEY_PEM is not set. Heads are signed with the log key, which the " +
                "Forum does not hold (R11.7); this tool needs it and does not sign without it.")
                .ConfigureAwait(false);
            return ExitCode.Environment;
        }

        using var key = LoadKey(logSigningKeyPem, out var keyProblem);
        if (key is null)
        {
            await stderr.WriteLineAsync("error: CURIA_LOG_SIGNING_KEY_PEM is not a usable P-256 key: " + keyProblem).ConfigureAwait(false);
            return ExitCode.Environment;
        }

        {
            var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
            await using (adapters.ConfigureAwait(false))
            {
                var store = adapters.EventStore;
                var ids = new UlidGenerator(clock);

                var folded = await FoldAsync(store, cancellationToken).ConfigureAwait(false);
                if (!folded.TryGetValue(out var acta, out var foldError))
                    return await RefuseAsync(stderr, foldError!).ConfigureAwait(false);

                // R6.69: before anything is published or signed. A stored leaf that is not its row's means the Forum is serving proofs a client cannot verify; a head signed now would be over the
                // rows' own leaves and would be right, and that is the reason to stop and read, not to sign past it.
                if (await StoredLeavesMismatchAsync(acta!, stderr).ConfigureAwait(false))
                    return ExitCode.StoredLeafMismatch;

                // Errata G89, R6.72: the root signed below is built from the rows' own leaves (the fold above recomputes every one) and from nothing stored; a stored node that differs is the same finding as a stored
                // leaf that does, and a head is not signed past it. A node the table merely lacks is reported by lifecycle-audit and does not stop a head.
                if (await StoredNodesMismatchAsync(acta!, adapters.ActaNodeStore, stderr, cancellationToken).ConfigureAwait(false) is { } nodeExit)
                    return nodeExit;

                // The class rule is one function (KeyClassRule, R6.76); the first-use append below judges it again against whatever was appended since this fold.
                var firstPublishedAs = PublishedKeys.OfLog(acta!.Events).FirstPublishedClass(key.Kid, key.PublicJwk());

                // R11.97: a log key is never an operator key, by kid or by public key. Before the log.key append and the head: a key that signs heads and acts is one key to whatever holds it.
                // R6.75 (errata G97): nor a declaration key. A log key the log first published as a declaration key holds no position, so it is never in acta.Keys and the first-use append below would add another
                // log.key row on every run; refuse before it, with nothing appended or signed.
                if (KeyClassRule.Refusal(LogEntries.KeyType, firstPublishedAs) is { } classRefusal)
                    return await RefuseAsync(stderr, classRefusal).ConfigureAwait(false);

                // The anchor is the latest head this tool can verify as its own, under the key it holds and no key the log lists; the growth test, the stop and the covers lines read it and
                // nothing else (Amendment 3 ruling 34). `log.key` is unsigned, so a head by shape is not one.
                var signer = SignerOf(key);
                var measured = Measure(acta!, Verifier, signer);

                if (ifGrown)
                {
                    // R6.63: the growth test runs before the key is published, so that a first run on a quiet log publishes no key it never uses.
                    if (!measured.Grown)
                    {
                        var latest = measured.Anchor is { } head0 ? $"latest_head_log_index={head0.LogIndex.ToString(CultureInfo.InvariantCulture)}" : "latest_head none";
                        await stdout.WriteLineAsync($"unchanged  tree_size={acta!.TreeSize.ToString(CultureInfo.InvariantCulture)}  {latest}").ConfigureAwait(false);
                        return ExitCode.Ok;
                    }

                    // The stop: this tool does not check a lifecycle row's signature, and a head signed over a forged row cannot be taken back. Nothing is written.
                    if (!measured.Tail.IsEmpty)
                        return await WithheldAsync(stderr, measured.Tail).ConfigureAwait(false);

                    // Errata G94, R11.126: the counted standing's ledger or a moderation row's key disagrees with the log. A forged ledger row is in no leaf and no proof, so the unattended signer stops and the owner hears, as for a forged row.
                    var counted = await PostureAuditAsync(adapters, cancellationToken).ConfigureAwait(false);
                    if (!counted.TryGetValue(out var countedFindings, out var countedError))
                        return await RefuseAsync(stderr, countedError!).ConfigureAwait(false);
                    if (countedFindings!.WithholdsAHead)
                        return await PostureWithheldAsync(stderr, countedFindings).ConfigureAwait(false);
                }

                // First use of this key: publish it before anything is signed with it, so the key
                // history (R12.16) precedes every head it explains.
                if (!acta!.Keys.Any(k => string.Equals(k.Kid, key.Kid, StringComparison.Ordinal)))
                {
                    var published = await AppendAsync(
                        store, ids, LogEntries.KeysAggregate, acta.Events.Count(e => string.Equals(e.AggregateId.Value, LogEntries.KeysAggregate, StringComparison.Ordinal)), LogEntries.KeyType, actor,
                        new JsonValue.Object(
                        [
                            new(LogEntries.KidMember, new JsonValue.String(key.Kid)),
                            new(LogEntries.JwkMember, key.PublicJwk()),
                            new(LogEntries.ValidFromMember, new JsonValue.String(LogLeaf.RenderServerTimestamp(ServerTimestamp.At(clock.GetUtcNow())))),
                        ]),
                        cancellationToken,
                        KeyClassGuard.For(acta.Events, key.Kid, key.PublicJwk(), LogEntries.KeyType)).ConfigureAwait(false);
                    if (!published.TryGetValue(out _, out var publishError))
                        return await RefuseAsync(stderr, publishError!).ConfigureAwait(false);

                    await stdout.WriteLineAsync($"published key  {key.Kid}").ConfigureAwait(false);

                    folded = await FoldAsync(store, cancellationToken).ConfigureAwait(false);
                    if (!folded.TryGetValue(out acta, out foldError))
                        return await RefuseAsync(stderr, foldError!).ConfigureAwait(false);
                    if (await StoredLeavesMismatchAsync(acta!, stderr).ConfigureAwait(false))
                        return ExitCode.StoredLeafMismatch;
                    if (await StoredNodesMismatchAsync(acta!, adapters.ActaNodeStore, stderr, cancellationToken).ConfigureAwait(false) is { } nodeExitAgain)
                        return nodeExitAgain;

                    // The race (Amendment 3 ruling 40): a row may have been appended between the two folds, and the head is built from this one, so the stop is applied to what this one
                    // holds. No head was signed; the one log.key just published stays (it is not a head and not growth, and the next run finds it published).
                    measured = Measure(acta!, Verifier, signer);
                    if (ifGrown && !measured.Tail.IsEmpty)
                        return await WithheldAsync(stderr, measured.Tail).ConfigureAwait(false);
                }

                var timestamp = LogLeaf.RenderServerTimestamp(ServerTimestamp.At(clock.GetUtcNow()));
                var head = LogEntries.HeadDocument(acta!.Root, timestamp, acta.TreeSize);
                if (!LogEntries.HeadCanonical(head).TryGetValue(out var canonical, out var canonicalError))
                    return await RefuseAsync(stderr, canonicalError!).ConfigureAwait(false);

                var es256 = new Es256Adapter();
                var jws = new DetachedJws(
                    new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = es256 },
                    new Dictionary<string, IContentVerifier>(StringComparer.Ordinal) { ["ES256"] = es256 },
                    DetachedJws.HeadTyp);
                if (!jws.Sign(canonical, key.AsSigningKey()).TryGetValue(out var signature, out var signError))
                    return await RefuseAsync(stderr, signError!).ConfigureAwait(false);

                var appended = await AppendAsync(
                    store, ids, LogEntries.HeadsAggregate, acta.Events.Count(e => string.Equals(e.AggregateId.Value, LogEntries.HeadsAggregate, StringComparison.Ordinal)), LogEntries.HeadType, actor,
                    new JsonValue.Object(
                    [
                        new(LogEntries.HeadMember, head),
                        new(LogEntries.KidMember, new JsonValue.String(key.Kid)),
                        new(LogEntries.SignatureMember, new JsonValue.String(signature!.Compact)),
                    ]),
                    cancellationToken).ConfigureAwait(false);
                if (!appended.TryGetValue(out _, out var appendError))
                    return await RefuseAsync(stderr, appendError!).ConfigureAwait(false);

                await stdout.WriteLineAsync($"signed head    tree_size={acta.TreeSize.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                await stdout.WriteLineAsync($"root           {LogEntries.Prefixed(acta.Root)}").ConfigureAwait(false);
                await stdout.WriteLineAsync($"kid            {key.Kid}").ConfigureAwait(false);
                await stdout.WriteLineAsync($"log_index      {acta.TreeSize.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                await stdout.WriteLineAsync($"by             {actor.Value}").ConfigureAwait(false);
                await stdout.WriteLineAsync($"at             {timestamp}").ConfigureAwait(false);

                // The resume path (Amendment 2 ruling 28 (c)): a head signed by hand over lifecycle rows says which, so that the run leaves a record.
                foreach (var covered in measured.Tail)
                    await stdout.WriteLineAsync($"covers  log_index={covered.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(covered.Type)}").ConfigureAwait(false);

                return ExitCode.Ok;
            }
        }
    }

    /// <summary>The verifier every lifecycle decision of this tool goes through (errata G68): the same two algorithms the Forum accepts.</summary>
    internal static readonly LifecycleVerifier Verifier = new(new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
    {
        ["EdDSA"] = new Ed25519Adapter(),
        ["ES256"] = new Es256Adapter(),
    });

    /// <summary>What one fold says about where the signer stands: the anchor, whether the log grew past it, and the lifecycle rows it does not cover (Amendment 3 ruling 40).</summary>
    private readonly record struct HeadMeasure(SignedHead? Anchor, bool Grown, ImmutableArray<SkippedRow> Tail);

    /// <summary>The three answers from one fold, so that the stop and the head built from that fold cannot disagree about which rows the head covers.</summary>
    private static HeadMeasure Measure(ActaLog acta, LifecycleVerifier verifier, Func<SignedHead, bool> signedByTheSigner)
    {
        var anchor = acta.LatestHeadWhere(signedByTheSigner);
        return new HeadMeasure(anchor, acta.GrownPast(anchor), verifier.OfLog(acta.Events).AllSkippedPast(anchor?.TreeSize ?? 0));
    }

    /// <summary>
    /// Whether a head is this tool's own: it names the <c>kid</c> of the key the tool holds and verifies, over its signed document's canonical form and under a head's header
    /// <c>typ</c>, under that key's public half derived from the PEM the tool loaded (Amendment 3 ruling 34: no key the log lists is asked).
    /// </summary>
    private static Func<SignedHead, bool> SignerOf(LogSigningKey key)
    {
        if (!key.PublicMaterial().TryGetValue(out var material, out _))
            return _ => false;

        var es256 = new Es256Adapter();
        var jws = new DetachedJws(
            new Dictionary<string, IContentSigner>(StringComparer.Ordinal),
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal) { ["ES256"] = es256 },
            DetachedJws.HeadTyp);
        return head => string.Equals(head.Kid, key.Kid, StringComparison.Ordinal)
            && LogEntries.HeadCanonical(head.Document).TryGetValue(out var canonical, out _)
            && jws.Verify(canonical, new JwsSignature(head.Signature), material!).Match(_ => true, _ => false);
    }

    /// <summary>How many withheld rows the refusal lists before it says how many more there are.</summary>
    private const int WithheldListed = 20;

    /// <summary>
    /// Errata G67, Amendment 2 ruling 28: <c>sign-head --if-grown</c> found a lifecycle row the latest head does not cover and signed nothing. Stdout is empty;
    /// stderr says why and lists the log indices and types (never a payload member), up to <see cref="WithheldListed"/>, then how many more. Exit 6.
    /// </summary>
    private static async Task<int> WithheldAsync(TextWriter stderr, ImmutableArray<SkippedRow> rows)
    {
        await stderr.WriteLineAsync(
            $"error: curia/head/withheld: {rows.Length.ToString(CultureInfo.InvariantCulture)} lifecycle or operator-act row(s) the Forum does not honour (R6.64, R6.67) follow the latest head, so no head was signed. " +
            "A head over a row that verifies under no published key cannot be taken back: the log is append-only and clients retain the heads they have seen, so a restore to before the row forks the log for any client that retained a later head. " +
            "Read the rows (lifecycle-audit lists every one), and restore to before them if they are not to stay in the log. " +
            "The Forum acts on none of them; if they may stay, sign by hand with 'sign-head --by <name>' (without --if-grown), and that head covers them.")
            .ConfigureAwait(false);
        foreach (var row in rows.Take(WithheldListed))
            await stderr.WriteLineAsync($"withheld  log_index={row.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(row.Type)}  predicate={TerminalText.Line(row.Predicate)}").ConfigureAwait(false);

        if (rows.Length > WithheldListed)
            await stderr.WriteLineAsync($"and {(rows.Length - WithheldListed).ToString(CultureInfo.InvariantCulture)} more").ConfigureAwait(false);

        return ExitCode.HeadWithheld;
    }

    /// <summary>
    /// Errata G94, R11.126: <c>sign-head --if-grown</c> found the counted standing's ledger or a moderation row's key disagreeing with the log and signed nothing. Stdout is empty; stderr says why and counts what disagrees (never a
    /// payload member). Exit 6.
    /// </summary>
    private static async Task<int> PostureWithheldAsync(TextWriter stderr, PostureAuditFindings found)
    {
        var n = CultureInfo.InvariantCulture;
        await stderr.WriteLineAsync(
            $"error: curia/head/withheld: the counted standing disagrees with the log (stored-posture: {(found.Mismatched.Count + found.Unaccounted.Count + (found.CursorAhead ? 1 : 0)).ToString(n)} finding(s); moderated-author: {(found.Moderation.Mismatched.Count + found.Moderation.KeyedRootless.Count).ToString(n)} finding(s)), so no head was signed. " +
            "The ledger and the moderation key are in no leaf and no proof, so a forged row is visible only to this audit. Read them (lifecycle-audit lists them); the Forum never repairs them. " +
            "If they are known and may stay, sign by hand with 'sign-head --by <name>' (without --if-grown).").ConfigureAwait(false);
        return ExitCode.HeadWithheld;
    }

    /// <summary>Errata G97, R6.75 words, as errata G102's R6.75 words (rev.), errata G112's R6.75 words (rev. 2) and errata G113's R6.75 words (rev. 3) amend it: the one line after the last <c>positionless</c> line, which says the entry was written outside the tools. A probe reads the span from the errata and compares it with this.</summary>
    private const string PositionlessNote =
        "positionless-note  " + ClassGlossary + " These rows hold none, because the log first published their key in another class: no key was published by them and they change no verdict. " +
        "A key entry that no curia-operator verb run on its own publishes was written to the log directly, which needs the Forum's database credential, or, on a log an earlier build wrote (before errata G104's guard), by two verbs run at the same time with the same key. " +
        "The rows carry the same fields either way, so the log does not say which (a row written with a bare INSERT has no stored leaf until backfill-leaves is run, which the stored-leaves line above counts as missing, but a writer who computes the leaf leaves nothing to tell it by): ask who holds the database credential and read the database's own connection log. " +
        "Read the row at each log_index above with GET <forum>/v1/log/entries/<index> (a public read that needs no credential; it serves the entry's kid and public key), check that the operator's own keys are the ones the log lists (curia keys, GET /v1/log/jwks), and do not publish or announce another key until you know who wrote these rows";

    /// <summary>Errata G109, R6.77 words, as errata G112's R6.77 words (rev.) amends it: the one line after the last <c>cross-class</c> line. A probe reads the span from the errata and compares it with this.</summary>
    private const string CrossClassNote =
        "cross-class-note  " + ClassGlossary + " Here the log lists one key in two classes: a later entry holds a position in its class although an earlier entry of another class has the same kid or public key, so the Forum lists the key in both. A declaration signed with that key is refused by a reader and skipped by the Forum. Nothing was changed, and the exit and the head signer are unchanged. No curia-operator verb run on its own writes such a pair, so the rows were written to the log directly with the database credential or by an earlier build. " +
        "The rows carry the same fields either way, so the log does not say which (a row written with a bare INSERT has no stored leaf until backfill-leaves is run, which the stored-leaves line above counts as missing, but a writer who computes the leaf leaves nothing to tell it by): ask who holds the database credential and read the database's own connection log. " +
        "Read the rows at the two indices with GET <forum>/v1/log/entries/<index> (a public read that needs no credential; it serves each entry's kid and public key), and do not publish or announce another key until you know who wrote these rows";

    /// <summary>How many skipped rows <c>lifecycle-audit</c> lists before it says how many more there are.</summary>
    private const int AuditListed = 100;

    /// <summary>
    /// Errata G68, ruling 13: <c>lifecycle-audit</c>. Reads the whole log once, verifies it by R6.64 and reports how many lifecycle rows the Forum honours and which it does not. Read-only, and
    /// reads no key: the verifier holds the public algorithms only. Each skipped row is its log index, its type, its aggregate as a display literal (an identifier is a caller's string) and the
    /// predicate that failed, never a payload member. Exit 7 when any row is skipped, 5 (through <see cref="RunAsync"/>) when the log cannot be read.
    /// </summary>
    private static async Task<int> LifecycleAuditAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // Errata G126, R6.79: --obligations <file> (repeatable, one per repair) names the repairs this log went through; without it the report is as it always was.
        var obligationFiles = new List<ObligationsFile>();
        for (var i = 0; i < argv.Length; i++)
        {
            if (argv[i] != "--obligations" || i + 1 >= argv.Length)
            {
                await stderr.WriteLineAsync($"error: unexpected argument '{argv[i]}'. lifecycle-audit takes --obligations <file> (repeatable) and nothing else.").ConfigureAwait(false);
                return ExitCode.Usage;
            }

            if (!ObligationsFileReader.TryRead(argv[++i], out var parsedFile))
            {
                await stderr.WriteLineAsync("error: curia/restore/not-an-obligations-file: the file is not the obligations file restore-repair writes.").ConfigureAwait(false);
                return ExitCode.Refused;
            }

            obligationFiles.Add(parsedFile);
        }

        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            var read = await adapters.EventStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!read.TryGetValue(out var log, out var readError))
                return await RefuseAsync(stderr, readError!).ConfigureAwait(false);

            var verified = Verifier.OfLog(log!);
            var skipped = verified.AllSkipped();
            Reconciled? reconciled = null;
            if (obligationFiles.Count > 0)
            {
                var honouredRows = verified.HonouredEvents.Events.ToList();
                var known = new List<ReconcilableObligation>();
                var publishedKeys = PublishedKeys.OfLog(log!);
                var crossClassKids = PublishedKeys.HeldInTwoClasses(log!).Select(c => c.Kid).ToHashSet(StringComparer.Ordinal);
                for (var f = 0; f < obligationFiles.Count; f++)
                    foreach (var item in obligationFiles[f].Items)
                    {
                        var (done, _) = ObligationsFileReader.Decide(item, honouredRows, obligationFiles[f].RootsAtRepair, log!);
                        var label = obligationFiles.Count == 1 ? item.Ordinal.ToString(CultureInfo.InvariantCulture) : $"{item.Ordinal.ToString(CultureInfo.InvariantCulture)} of file {(f + 1).ToString(CultureInfo.InvariantCulture)}";
                        var keyKid = KeyWaitedOn(item, obligationFiles[f], publishedKeys, crossClassKids);
                        known.Add(new ReconcilableObligation(label, item.Type, item.Subject, item.Why, item.Moot, done, keyKid));
                    }

                var listedLeaves = obligationFiles.SelectMany(f => f.SuspensionLeaves).ToHashSet(StringComparer.Ordinal);
                reconciled = AuditReconciliation.Reconcile(skipped, known, row => SigningKidOf(log!, row), row => ListedSuspension(log!, row, listedLeaves, publishedKeys));
                skipped = reconciled.Remaining;
            }

            var firstLine = $"honoured {verified.AllHonouredCount().ToString(CultureInfo.InvariantCulture)}  skipped {skipped.Length.ToString(CultureInfo.InvariantCulture)}";
            if (reconciled is not null)
                firstLine += $"  superseded {(reconciled.Superseded.Length + reconciled.Suspensions.Length).ToString(CultureInfo.InvariantCulture)}  orphaned {reconciled.Orphaned.Length.ToString(CultureInfo.InvariantCulture)}";
            // Errata G161: the third word is said only when there is a moot row, so a report without one reads as it did (R6.79).
            if (reconciled is { Moot.IsEmpty: false })
                firstLine += $"  moot {reconciled.Moot.Length.ToString(CultureInfo.InvariantCulture)}";
            await stdout.WriteLineAsync(firstLine).ConfigureAwait(false);

            foreach (var row in skipped.Take(AuditListed))
            {
                await stdout.WriteLineAsync(
                    $"skipped  log_index={row.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(row.Type)}  aggregate={DisplayLiteral.Of(row.Aggregate)}  predicate={TerminalText.Line(row.Predicate)}")
                    .ConfigureAwait(false);
            }

            if (skipped.Length > AuditListed)
                await stdout.WriteLineAsync($"and {(skipped.Length - AuditListed).ToString(CultureInfo.InvariantCulture)} more").ConfigureAwait(false);

            if (reconciled is { Suspensions.IsEmpty: false })
            {
                foreach (var row in reconciled.Suspensions.Take(AuditListed))
                    await stdout.WriteLineAsync(
                        $"superseded  log_index={row.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(row.Type)}  aggregate={DisplayLiteral.Of(row.Aggregate)}  by the suspension state")
                        .ConfigureAwait(false);
                if (reconciled.Suspensions.Length > AuditListed)
                    await stdout.WriteLineAsync($"and {(reconciled.Suspensions.Length - AuditListed).ToString(CultureInfo.InvariantCulture)} more superseded").ConfigureAwait(false);
                await stdout.WriteLineAsync(RestoreRepairSuspensionWording.SupersededBySuspension).ConfigureAwait(false);
            }

            if (reconciled is not null)
            {
                foreach (var (kind, rows, note) in new[] { ("superseded", reconciled.Superseded, RestoreRepairReadsCleanWording.Superseded), ("orphaned", reconciled.Orphaned, RestoreRepairReadsCleanWording.Orphaned), ("moot", reconciled.Moot, RestoreRepairMootAuditWording.MootRow) })
                {
                    foreach (var explained in rows.Take(AuditListed))
                        await stdout.WriteLineAsync(
                            $"{kind}  log_index={explained.Row.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(explained.Row.Type)}  aggregate={DisplayLiteral.Of(explained.Row.Aggregate)}  by obligation {explained.By}")
                            .ConfigureAwait(false);
                    if (rows.Length > AuditListed)
                        await stdout.WriteLineAsync($"and {(rows.Length - AuditListed).ToString(CultureInfo.InvariantCulture)} more {kind}").ConfigureAwait(false);
                    if (!rows.IsEmpty)
                        await stdout.WriteLineAsync(note).ConfigureAwait(false);
                }
            }

            // R6.69: the stored leaves, held to the rows. Said only when there is something to say, so a log that has them all and right reads as it always did.
            if (!StoredLeafAudit.Check(log!).TryGetValue(out var leaves, out var leafError))
                return await RefuseAsync(stderr, leafError!).ConfigureAwait(false);

            if (leaves!.Mismatched.Count > 0 || leaves.Missing.Count > 0)
            {
                await stdout.WriteLineAsync(
                    $"stored-leaves  mismatched {leaves.Mismatched.Count.ToString(CultureInfo.InvariantCulture)}  missing {leaves.Missing.Count.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                foreach (var index in leaves.Mismatched.Take(AuditListed))
                    await stdout.WriteLineAsync($"mismatched  log_index={index.ToString(CultureInfo.InvariantCulture)}  stored leaf is not the leaf of its row").ConfigureAwait(false);
                if (leaves.Mismatched.Count > AuditListed)
                    await stdout.WriteLineAsync($"and {(leaves.Mismatched.Count - AuditListed).ToString(CultureInfo.InvariantCulture)} more mismatched").ConfigureAwait(false);
                if (leaves.Missing.Count > 0)
                    await stdout.WriteLineAsync("missing  rows with no stored leaf are served by recomputation; run curia-operator backfill-leaves with the database owner's connection").ConfigureAwait(false);
            }

            // R11.6 (add.): the signal target column, held to each vote's and verification's own canonical. A NULL is a vote the indexed read does not find, so it is a finding.
            var targets = SignalTargetAudit.Check(log!);
            if (targets.Mismatched.Count > 0 || targets.Missing.Count > 0)
            {
                await stdout.WriteLineAsync(
                    $"signal-targets  mismatched {targets.Mismatched.Count.ToString(CultureInfo.InvariantCulture)}  missing {targets.Missing.Count.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                foreach (var index in targets.Mismatched.Take(AuditListed))
                    await stdout.WriteLineAsync($"mismatched  log_index={index.ToString(CultureInfo.InvariantCulture)}  signal_target is not the target of its row's envelope").ConfigureAwait(false);
                if (targets.Mismatched.Count > AuditListed)
                    await stdout.WriteLineAsync($"and {(targets.Mismatched.Count - AuditListed).ToString(CultureInfo.InvariantCulture)} more mismatched").ConfigureAwait(false);
                foreach (var index in targets.Missing.Take(AuditListed))
                    await stdout.WriteLineAsync($"missing  log_index={index.ToString(CultureInfo.InvariantCulture)}  a vote or verification with no signal_target does not count toward a finding; run curia-operator backfill-leaves with the database owner's connection").ConfigureAwait(false);
                if (targets.Missing.Count > AuditListed)
                    await stdout.WriteLineAsync($"and {(targets.Missing.Count - AuditListed).ToString(CultureInfo.InvariantCulture)} more missing").ConfigureAwait(false);
            }

            // Errata G89, R6.72: the stored nodes, held to the recomputation of the whole tree from the rows. A node the table lacks is said and is no finding; one that differs, or that the tree does not have, is.
            var nodeRead = await adapters.ActaNodeStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!nodeRead.TryGetValue(out var storedNodes, out var nodeReadError))
                return await RefuseAsync(stderr, nodeReadError!).ConfigureAwait(false);
            if (!StoredNodeAudit.Check(log!, storedNodes!).TryGetValue(out var nodes, out var nodeError))
                return await RefuseAsync(stderr, nodeError!).ConfigureAwait(false);

            if (nodes!.MissingCount > 0 || nodes.HasFindings)
            {
                await stdout.WriteLineAsync(
                    $"stored-nodes  expected {nodes.Expected.ToString(CultureInfo.InvariantCulture)}  held {nodes.Stored.ToString(CultureInfo.InvariantCulture)}  missing {nodes.MissingCount.ToString(CultureInfo.InvariantCulture)}  differing {nodes.DifferingCount.ToString(CultureInfo.InvariantCulture)}  extra {nodes.ExtraCount.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                foreach (var (level, index) in nodes.Differing.Take(AuditListed))
                    await stdout.WriteLineAsync($"differing  level={level.ToString(CultureInfo.InvariantCulture)}  index={index.ToString(CultureInfo.InvariantCulture)}  stored node is not the recomputed node").ConfigureAwait(false);
                foreach (var (level, index) in nodes.Extra.Take(AuditListed))
                    await stdout.WriteLineAsync($"extra  level={level.ToString(CultureInfo.InvariantCulture)}  index={index.ToString(CultureInfo.InvariantCulture)}  the log's tree has no such node").ConfigureAwait(false);
                if (nodes.MissingCount > 0)
                    await stdout.WriteLineAsync("missing  pages are served from the leaves for what the table lacks; run curia-operator backfill-nodes with the Forum's connection").ConfigureAwait(false);
            }

            // Errata G97, R6.75, Amendment 1 ruling 4: a key entry that holds no position because its key's class was fixed by an earlier publication is said, and is no finding: it changes neither the exit nor
            // whether a head is signed (a finding would let the one INSERT that made the row stop the unattended signer).
            foreach (var entry in PublishedKeys.PositionlessByClass(log!).Take(AuditListed))
                await stdout.WriteLineAsync(
                    $"positionless  log_index={entry.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(entry.Type)}  kid={DisplayLiteral.Of(entry.Kid)}  standing={entry.Standing}").ConfigureAwait(false);

            if (!PublishedKeys.PositionlessByClass(log!).IsEmpty)
                await stdout.WriteLineAsync(PositionlessNote).ConfigureAwait(false);

            // Errata G109, R6.77: a key entry that holds a position in its class although an earlier entry of another class names the same key. Said, and no finding, for the reason the positionless line is not one.
            var crossClass = PublishedKeys.HeldInTwoClasses(log!);
            foreach (var entry in crossClass.Take(AuditListed))
                await stdout.WriteLineAsync(
                    $"cross-class  log_index={entry.LogIndex.ToString(CultureInfo.InvariantCulture)}  type={TerminalText.Line(entry.Type)}  kid={DisplayLiteral.Of(entry.Kid)}  also={TerminalText.Line(entry.AlsoType)} at {entry.AlsoIndex.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            if (crossClass.Length > AuditListed)
                await stdout.WriteLineAsync($"and {(crossClass.Length - AuditListed).ToString(CultureInfo.InvariantCulture)} more cross-class").ConfigureAwait(false);

            if (!crossClass.IsEmpty)
                await stdout.WriteLineAsync(CrossClassNote).ConfigureAwait(false);

            // Errata G94, R11.126: the counted standing's ledger held to the log, and the moderation rows' key held to its recomputation. Said when there is something to say; never healed.
            var posture = await PostureAuditAsync(adapters, cancellationToken).ConfigureAwait(false);
            if (!posture.TryGetValue(out var counted, out var postureError))
                return await RefuseAsync(stderr, postureError!).ConfigureAwait(false);
            await WritePostureAuditAsync(stdout, counted!).ConfigureAwait(false);

            return skipped.IsEmpty && leaves.Mismatched.Count == 0 && targets.Mismatched.Count == 0 && targets.Missing.Count == 0 && !nodes.HasFindings && !counted!.WithholdsAHead ? ExitCode.Ok : ExitCode.LifecycleRowsSkipped;
        }
    }

    /// <summary>
    /// Errata G126, R6.79 (amendment 3): the kid of the lost operator key whose re-publication <paramref name="item"/> waits on, or null. It is that of the key-publication obligation its <c>after</c> names only when that
    /// obligation was produced by the repair's own fate for an act (<c>ActNotInForce</c>), and the published operator-key row holds a position in
    /// its class and is not held in two classes (which implies the content test: a listed kid is a row of the key type with that kid). A kid the log never honours excuses nothing.
    /// </summary>
    private static string? KeyWaitedOn(ObligationItem item, ObligationsFile file, PublishedKeys published, HashSet<string> crossClass)
    {
        if (item.After is not { } after) return null;
        var key = file.Items.FirstOrDefault(x => x.Ordinal == after && x.Type == LogEntries.OperatorKeyType && x.Why == nameof(RowFateKind.ActNotInForce));
        if (key is null) return null;

        // "Done by content" is implied by the position test below: the content test asks for a row of the key type with this kid, and a kid that is listed in the operator class is one such row.
        var kid = key.Decision.GetValueOrDefault("kid", key.Subject);
        return published.OperatorKeys.Any(k => string.Equals(k.Kid, kid, StringComparison.Ordinal)) && !crossClass.Contains(kid) ? kid : null;
    }

    /// <summary>The kid in the protected header of a skipped act row's own authorization (unauthenticated: the row is inert and only the audit's excuse rests on it), or null when it cannot be read.</summary>
    /// <summary>Errata G163 (third part): the repair's list holds this row's leaf hash and its signature verifies under an operator key the log now publishes.</summary>
    private static bool ListedSuspension(IReadOnlyList<AppendedEvent> log, SkippedRow row, HashSet<string> leaves, PublishedKeys keys) =>
        row.LogIndex >= 0 && row.LogIndex < log.Count
        && LogLeaf.Hash(log[(int)row.LogIndex]).TryGetValue(out var leaf, out _)
        && leaves.Contains(LogEntries.Prefixed(leaf))
        && Verifier.SignatureHolds(log[(int)row.LogIndex], keys);

    private static string? SigningKidOf(IReadOnlyList<AppendedEvent> log, SkippedRow row)
    {
        if (row.LogIndex < 0 || row.LogIndex >= log.Count || log[(int)row.LogIndex].Event.Payload is not JsonValue.Object payload) return null;
        if (payload.Members.FirstOrDefault(m => m.Key == "authorization").Value is not JsonValue.String authorization) return null;
        return DetachedJws.ReadProtectedHeader(new JwsSignature(authorization.Value)).TryGetValue(out var header, out _) ? header!.Kid : null;
    }

    /// <summary>
    /// Errata G94, R11.126: the counted standing's audit, over what the database holds (read first, in one snapshot) and the log (read after it, so an append between the two reads makes the ledger lag the log and never run ahead of it).
    /// </summary>
    private static async Task<Result<PostureAuditFindings>> PostureAuditAsync(PostgresAdapters adapters, CancellationToken cancellationToken)
    {
        var stored = await adapters.PostureAuditStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!stored.TryGetValue(out var held, out var storedError))
            return Result<PostureAuditFindings>.Fail(storedError!);

        var read = await adapters.EventStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var log, out var readError))
            return Result<PostureAuditFindings>.Fail(readError!);

        return Result<PostureAuditFindings>.Ok(PostureAudit.Check(log!, held!));
    }

    private static async Task WritePostureAuditAsync(TextWriter stdout, PostureAuditFindings found)
    {
        var n = CultureInfo.InvariantCulture;
        if (found.StoredPostureHasFindings || !found.Covered)
        {
            await stdout.WriteLineAsync(
                $"stored-posture  covered {(found.Covered ? "yes" : "no")}  cursor {found.CursorMax.ToString(n)}  log_max {found.LogMax.ToString(n)}  mismatched {found.Mismatched.Count.ToString(n)}  unaccounted {found.Unaccounted.Count.ToString(n)}  cursor_ahead {(found.CursorAhead ? "yes" : "no")}").ConfigureAwait(false);
            foreach (var m in found.Mismatched.Take(AuditListed))
                await stdout.WriteLineAsync($"posture-mismatch  agent={DisplayLiteral.Of(m.AgentId)}  field={m.Field}  ledger={m.Ledger.ToString(n)}  log={m.Log.ToString(n)}").ConfigureAwait(false);
            if (found.Mismatched.Count > AuditListed)
                await stdout.WriteLineAsync($"and {(found.Mismatched.Count - AuditListed).ToString(n)} more mismatched").ConfigureAwait(false);
            foreach (var seq in found.Unaccounted.Take(AuditListed))
                await stdout.WriteLineAsync($"posture-unaccounted  seq={seq.ToString(n)}  no row of the log is the cause this ledger row names").ConfigureAwait(false);
            if (found.Unaccounted.Count > AuditListed)
                await stdout.WriteLineAsync($"and {(found.Unaccounted.Count - AuditListed).ToString(n)} more unaccounted").ConfigureAwait(false);
            if (!found.Covered && !found.CursorAhead)
                await stdout.WriteLineAsync("uncovered  the ledger's cursor is behind the log: the Forum serves a decision by the fold meanwhile; run curia-operator backfill-posture").ConfigureAwait(false);
        }

        var moderation = found.Moderation;
        if (found.ModeratedAuthorHasFindings || moderation.Unbackfilled > 0)
        {
            await stdout.WriteLineAsync(
                $"moderated-author  mismatched {moderation.Mismatched.Count.ToString(n)}  keyed_rootless {moderation.KeyedRootless.Count.ToString(n)}  unbackfilled {moderation.Unbackfilled.ToString(n)}").ConfigureAwait(false);
            foreach (var seq in moderation.Mismatched.Take(AuditListed))
                await stdout.WriteLineAsync($"moderation-key-mismatch  seq={seq.ToString(n)}  the key is not the md5 of the author of the post's own stream root").ConfigureAwait(false);
            foreach (var seq in moderation.KeyedRootless.Take(AuditListed))
                await stdout.WriteLineAsync($"moderation-key-rootless  seq={seq.ToString(n)}  a key on a record whose stream has no root post").ConfigureAwait(false);
            if (moderation.Mismatched.Count + moderation.KeyedRootless.Count > 2 * AuditListed)
                await stdout.WriteLineAsync("and more rows than are listed").ConfigureAwait(false);
            if (moderation.Unbackfilled > 0)
                await stdout.WriteLineAsync("unbackfilled  records written before db/0011 have no key; they are decided by their streams until curia-operator backfill-leaves is run with the database owner's connection").ConfigureAwait(false);
        }

        if (moderation.MaxModeratedPosts > 0)
        {
            var warn = found.ModeratedPostsAboveWarning ? $"  WARNING above {PostureAuditFindings.ModeratedPostsWarning.ToString(n)}: each decision for this agent checks one signature per moderated post" : string.Empty;
            await stdout.WriteLineAsync($"moderated-posts  max {moderation.MaxModeratedPosts.ToString(n)}  agent={DisplayLiteral.Of(moderation.MaxModeratedAgent!)}{warn}").ConfigureAwait(false);
        }
    }

    /// <summary>R11.116 (rev.): neither search verb reads or writes a row on a host whose casing of letters is not the build's. A refusal of the host, so exit 3 as the Unicode refusal is (R11.182).</summary>
    private static async Task<int?> RefusedTokenizerAsync(SearchIndexRules rules, TextWriter stderr)
    {
        if (SearchIndexStartCheck.CheckTokenizer(rules) is not { } changed) return null;
        await RefuseAsync(stderr, changed).ConfigureAwait(false);
        return ExitCode.Environment;
    }

    /// <summary>Errata G88: <c>reindex-search</c>. The reconcile the Forum runs at start, on demand: insert-only, with the Forum's own role.</summary>
    private static async Task<int> ReindexSearchAsync(
        string[] argv, string connectionString, TimeProvider clock, ILifecycleAppendGate lifecycleGate, SearchIndexRules searchRules, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (argv.Length != 0)
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[0]}'. reindex-search takes no argument.").ConfigureAwait(false);

        if (await RefusedTokenizerAsync(searchRules, stderr).ConfigureAwait(false) is { } refused)
            return refused;

        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            var reconciled = await SearchIndexReconcile.RunAsync(adapters.EventStore, adapters.SearchIndex, searchRules, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!reconciled.TryGetValue(out var report, out var error))
                return await RefuseAsync(stderr, error!).ConfigureAwait(false);

            await stdout.WriteLineAsync(
                $"posts {report!.Posts.ToString(CultureInfo.InvariantCulture)}  already_indexed {report.AlreadyIndexed.ToString(CultureInfo.InvariantCulture)}  " +
                $"inserted {report.Inserted.ToString(CultureInfo.InvariantCulture)}  still_missing {report.StillMissing.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            return report.StillMissing == 0 ? ExitCode.Ok : ExitCode.SearchIndexFindings;
        }
    }

    /// <summary>Errata G88: <c>search-audit</c>. Reads the log and the index and says where they differ. Writes nothing.</summary>
    private static async Task<int> SearchAuditAsync(
        string[] argv, string connectionString, TimeProvider clock, ILifecycleAppendGate lifecycleGate, SearchIndexRules searchRules, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (argv.Length != 0)
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[0]}'. search-audit takes no argument.").ConfigureAwait(false);

        if (await RefusedTokenizerAsync(searchRules, stderr).ConfigureAwait(false) is { } refused)
            return refused;

        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            var audited = await SearchIndexAudit.RunAsync(adapters.EventStore, adapters.SearchIndex, searchRules, cancellationToken).ConfigureAwait(false);
            if (!audited.TryGetValue(out var report, out var error))
                return await RefuseAsync(stderr, error!).ConfigureAwait(false);

            await stdout.WriteLineAsync(
                $"posts {report!.Posts.ToString(CultureInfo.InvariantCulture)}  findings {report.FindingCount.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            foreach (var finding in report.Findings)
                await stdout.WriteLineAsync($"{finding.Kind}  seq={finding.Seq.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            if (report.FindingCount > report.Findings.Length)
                await stdout.WriteLineAsync($"and {(report.FindingCount - report.Findings.Length).ToString(CultureInfo.InvariantCulture)} more").ConfigureAwait(false);

            return report.FindingCount == 0 ? ExitCode.Ok : ExitCode.SearchIndexFindings;
        }
    }

    /// <summary>
    /// R6.69: whether any row's stored leaf is not its row's leaf. Says so on stderr (the first <see cref="AuditListed"/> indices, never a payload member) and writes nothing. A row with no
    /// stored leaf is not a mismatch: the fold hashed it, so the root is right.
    /// </summary>
    private static async Task<bool> StoredLeavesMismatchAsync(ActaLog acta, TextWriter stderr)
    {
        if (!StoredLeafAudit.Check(acta.Events).TryGetValue(out var findings, out _) || findings!.Mismatched.Count == 0)
            return false;

        await stderr.WriteLineAsync(
            $"error: {findings.Mismatched.Count.ToString(CultureInfo.InvariantCulture)} stored leaf hash(es) are not the leaf of their row (R6.69); nothing was signed or written. " +
            "The Forum serves proofs from the stored leaves, so a client cannot verify them. Read the rows (lifecycle-audit lists them); the stored leaf is never repaired by this tool.")
            .ConfigureAwait(false);
        foreach (var index in findings.Mismatched.Take(AuditListed))
            await stderr.WriteLineAsync($"mismatched  log_index={index.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Errata G89, R6.72: whether a stored node of the Acta differs from its recomputation from the rows (or is one the tree does not have). Says so on stderr (the first <see cref="AuditListed"/> keys, never a hash) and writes
    /// nothing. A node the table lacks is no finding here.
    /// </summary>
    private static async Task<int?> StoredNodesMismatchAsync(ActaLog acta, IActaNodeStore nodes, TextWriter stderr, CancellationToken cancellationToken)
    {
        var stored = await nodes.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        if (!stored.TryGetValue(out var rows, out var readError))
            return await RefuseAsync(stderr, readError!).ConfigureAwait(false);

        if (!StoredNodeAudit.Check(acta.Events, rows!).TryGetValue(out var findings, out _) || !findings!.HasFindings)
            return null;

        await stderr.WriteLineAsync(
            $"error: {(findings.DifferingCount + findings.ExtraCount).ToString(CultureInfo.InvariantCulture)} stored node(s) of the Acta differ from their recomputation or are no node of the log's tree (R6.72); nothing was signed or written. " +
            "The Forum may serve proofs from them; read the table (lifecycle-audit lists them); a stored node is never repaired by this tool.")
            .ConfigureAwait(false);
        foreach (var (level, index) in findings.Differing.Concat(findings.Extra).Take(AuditListed))
            await stderr.WriteLineAsync($"differing  level={level.ToString(CultureInfo.InvariantCulture)}  index={index.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        return ExitCode.StoredNodeMismatch;
    }

    /// <summary>
    /// Errata G89, R11.121: <c>backfill-nodes</c> inserts the nodes <c>acta_nodes</c> lacks, from leaves hashed from the rows, with the Forum's own role (INSERT and SELECT). It overwrites nothing and stops at the first
    /// stored node that differs, exit 7.
    /// </summary>
    private static async Task<int> BackfillNodesAsync(string[] argv, string connectionString, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (argv.Length != 0)
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[0]}'. backfill-nodes takes no argument.").ConfigureAwait(false);

        var backfill = PostgresActaNodeBackfill.ForConnection(connectionString);
        await using (backfill.ConfigureAwait(false))
        {
            var report = await backfill.RunAsync(cancellationToken).ConfigureAwait(false);
            if (!report.TryGetValue(out var done, out var error))
                return await RefuseAsync(stderr, error!).ConfigureAwait(false);

            if (done!.FirstDiffering is { } differing)
            {
                await stderr.WriteLineAsync(
                    $"error: the stored node at level {differing.Level.ToString(CultureInfo.InvariantCulture)}, index {differing.Index.ToString(CultureInfo.InvariantCulture)} differs from its recomputation; nothing was inserted and nothing was replaced. " +
                    "Read the table (lifecycle-audit lists the nodes); a stored node is never repaired by this tool.").ConfigureAwait(false);
                return ExitCode.StoredNodeMismatch;
            }

            await stdout.WriteLineAsync(
                $"inserted {done.Inserted.ToString(CultureInfo.InvariantCulture)}  already_held {done.AlreadyHeld.ToString(CultureInfo.InvariantCulture)}  absent {done.Absent.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// Errata G94, R11.125: <c>backfill-posture</c> fills the counted-standing ledger (db/0011) by replaying the log through the append's own rule, with the Forum's own role (INSERT and SELECT) and no key material. Resumable from the
    /// ledger's cursor; each batch is its own transaction under the log's lock. It stops at a stored row the log does not account for, exit 7.
    /// </summary>
    private static async Task<int> BackfillPostureAsync(string[] argv, string connectionString, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (argv.Length != 0)
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[0]}'. backfill-posture takes no argument.").ConfigureAwait(false);

        var backfill = PostgresPostureBackfill.ForConnection(connectionString);
        await using (backfill.ConfigureAwait(false))
        {
            var report = await backfill.RunAsync(cancellationToken).ConfigureAwait(false);
            if (!report.TryGetValue(out var done, out var error))
            {
                await stderr.WriteLineAsync($"error: {error!.Detail}").ConfigureAwait(false);
                return ExitCode.StoredNodeMismatch;
            }

            await stdout.WriteLineAsync($"replayed {done!.Events.ToString(CultureInfo.InvariantCulture)}  ledger_rows {done.Rows.ToString(CultureInfo.InvariantCulture)}  cursor {done.Cursor.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// R6.69, db/0007: <c>backfill-leaves</c> fills <c>events.leaf_hash</c> for rows appended before the column. It must be run with the database owner's connection string in
    /// <c>CURIA_EVENTS_POSTGRES</c>, because the application role holds no <c>UPDATE</c> (R11.6); as that role it is refused, exit 2, before a row is read.
    /// </summary>
    private static async Task<int> BackfillLeavesAsync(string[] argv, string connectionString, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (argv.Length != 0)
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[0]}'. backfill-leaves takes no argument.").ConfigureAwait(false);

        var backfill = PostgresLeafBackfill.ForConnection(connectionString);
        await using (backfill.ConfigureAwait(false))
        {
            var report = await backfill.RunAsync(cancellationToken).ConfigureAwait(false);
            if (!report.TryGetValue(out var done, out var error))
                return await RefuseAsync(stderr, error!).ConfigureAwait(false);

            await stdout.WriteLineAsync($"filled {done!.Filled.ToString(CultureInfo.InvariantCulture)}  already_held {done.AlreadyHeld.ToString(CultureInfo.InvariantCulture)}  signal_targets_filled {done.SignalTargetsFilled.ToString(CultureInfo.InvariantCulture)}  moderation_keys_filled {done.ModerationKeysFilled.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// Errata G67, R6.62: the operator publishes the declaration key (<c>log.declaration-key</c>), out of band. Not a lifecycle act, so the verb does not ask
    /// the gate (Amendment 2 ruling 29); it refuses a key that is a log key and a second key (the first published wins), and an environment that holds the
    /// log key (R12.18).
    /// </summary>
    private static async Task<int> PublishDeclarationKeyAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        string? byValue = null;
        for (var i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "--by" && i + 1 < argv.Length) { byValue = argv[++i]; continue; }
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[i]}'. publish-declaration-key takes --by <role>.").ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(byValue))
            return await UsageErrorAsync(stderr, "--by <role> is required.").ConfigureAwait(false);

        var actorValue = byValue.StartsWith(ApplyModeration.OperatorPrefix, StringComparison.Ordinal) ? byValue : ApplyModeration.OperatorPrefix + byValue;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out _))
            return await UsageErrorAsync(stderr, "--by <role> is required.").ConfigureAwait(false);

        // Errata G67, R12.18: before either key is parsed or used. A declaration key is never published or used in an environment that holds the log key.
        if (!string.IsNullOrWhiteSpace(readLogSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "publish-declaration-key", "CURIA_LOG_SIGNING_KEY_PEM", "the log key", LogKeyHeldWhy).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(readOperatorActsSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "publish-declaration-key", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", "the operator-acts key", OperatorActsKeyHeldWithDeclarationKeyWhy).ConfigureAwait(false);

        var pem = readDeclarationSigningKeyPem?.Invoke();
        if (string.IsNullOrWhiteSpace(pem))
        {
            await stderr.WriteLineAsync("error: CURIA_DECLARATION_SIGNING_KEY_PEM is not set.").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        using var key = LoadDeclarationKey(pem, out var keyProblem);
        if (key is null)
        {
            await stderr.WriteLineAsync("error: CURIA_DECLARATION_SIGNING_KEY_PEM is not a usable P-256 key: " + keyProblem).ConfigureAwait(false);
            return ExitCode.Environment;
        }

        {
            Result<long> result;
            var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
            await using (adapters.ConfigureAwait(false))
            {
                result = await new PublishDeclarationKey(adapters.EventStore, clock).PublishAsync(key, actor!, cancellationToken).ConfigureAwait(false);
            }

            if (!result.TryGetValue(out var logIndex, out var error))
                return await RefuseAsync(stderr, error!).ConfigureAwait(false);

            await stdout.WriteLineAsync($"published declaration key  {key.Kid}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"log_index                  {logIndex.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            return ExitCode.Ok;
        }
    }

    /// <summary>
    /// Errata G70, R6.66, R11.97: the operator publishes the key that signs its acts (<c>log.operator-key</c>), out of band, once. Not a lifecycle act, so the verb does not ask the gate. It refuses a key
    /// that is a log key or a declaration key and a second key (the first published wins), and an environment that also holds the log key or the declaration key (R12.18).
    /// </summary>
    private static async Task<int> PublishOperatorKeyAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        string? byValue = null;
        for (var i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "--by" && i + 1 < argv.Length) { byValue = argv[++i]; continue; }
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[i]}'. publish-operator-key takes --by <role>.").ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(byValue))
            return await UsageErrorAsync(stderr, "--by <role> is required.").ConfigureAwait(false);

        var actorValue = byValue.StartsWith(ApplyModeration.OperatorPrefix, StringComparison.Ordinal) ? byValue : ApplyModeration.OperatorPrefix + byValue;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out _))
            return await UsageErrorAsync(stderr, "--by <role> is required.").ConfigureAwait(false);

        if (await HeldWithAnotherKeyAsync(stderr, "publish-operator-key", readLogSigningKeyPem, readDeclarationSigningKeyPem).ConfigureAwait(false) is { } sharedExit)
            return sharedExit;

        using var key = await LoadOperatorActsKeyAsync(stderr, readOperatorActsSigningKeyPem).ConfigureAwait(false);
        if (key is null)
            return ExitCode.Environment;

        Result<long> result;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            result = await new PublishOperatorKey(adapters.EventStore, clock).PublishAsync(key, actor!, cancellationToken).ConfigureAwait(false);
        }

        if (!result.TryGetValue(out var logIndex, out var error))
            return await RefuseAsync(stderr, error!).ConfigureAwait(false);

        await stdout.WriteLineAsync($"published operator key  {key.Kid}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"log_index               {logIndex.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        return ExitCode.Ok;
    }

    /// <summary>
    /// Errata G70, R11.97, R12.18: the refusal of an environment that holds the operator-acts key's neighbours. Run before the operator-acts key is parsed or used by every verb that signs or publishes
    /// with it: it holds neither the log key nor the declaration key. Null when it holds neither.
    /// </summary>
    internal static async Task<int?> HeldWithAnotherKeyAsync(
        TextWriter stderr, string verb, Func<string?>? readLogSigningKeyPem, Func<string?>? readDeclarationSigningKeyPem)
    {
        if (!string.IsNullOrWhiteSpace(readLogSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, verb, "CURIA_LOG_SIGNING_KEY_PEM", "the log key", LogKeyHeldWithOperatorActsKeyWhy).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(readDeclarationSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, verb, "CURIA_DECLARATION_SIGNING_KEY_PEM", "the declaration key", DeclarationKeyHeldWithOperatorActsKeyWhy).ConfigureAwait(false);

        return null;
    }

    /// <summary>The operator-acts key from <c>CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM</c>, or null after saying (exit 3's reason) that it is not set or not usable. Names the variable, never key material.</summary>
    internal static async Task<OperatorActsSigningKey?> LoadOperatorActsKeyAsync(TextWriter stderr, Func<string?>? readOperatorActsSigningKeyPem)
    {
        var pem = readOperatorActsSigningKeyPem?.Invoke();
        if (string.IsNullOrWhiteSpace(pem))
        {
            await stderr.WriteLineAsync(
                "error: CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM is not set. The operator's acts are signed with the operator-acts key, which the Forum does not hold (R4.43); this tool needs it and does not sign without it.")
                .ConfigureAwait(false);
            return null;
        }

        try
        {
            return OperatorActsSigningKey.FromPem(pem);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException)
        {
            await stderr.WriteLineAsync("error: CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM is not a usable P-256 key: " + TerminalText.Line(e.Message)).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>The production <see cref="DeclarationSignerFactory"/>: the PEM loaded as <see cref="DeclarationSigningKey"/>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The key is handed to the caller, which disposes it (CompromiseAsync's using).")]
    public static Result<ILifecycleStatementSigner> LoadDeclarationSigner(string pem)
    {
        var key = LoadDeclarationKey(pem, out var problem);
        return key is null
            ? Result<ILifecycleStatementSigner>.Fail(new Error("curia/keys/declaration-key-unusable", "The declaration signing key is not a usable P-256 key", problem))
            : Result<ILifecycleStatementSigner>.Ok(key);
    }

    /// <summary>
    /// R6.26 (rev.), R6.57: the operator's compromise declaration. <b>The gate is the first act after the
    /// arguments parse</b> (R4.38 add., GF2): a guarded build exits <see cref="ExitCode.LifecycleNotEnabled"/>
    /// before the declaration key is read, the signer is built, or anything is signed or appended. The declaration is signed by the declaration key
    /// (errata G67, R6.62), in an environment that holds no log key (R12.18).
    /// </summary>
    private static async Task<int> CompromiseAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        DeclarationSignerFactory declarationSigner,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        if (argv.Any(a => a is "--help" or "-h"))
        {
            await stdout.WriteLineAsync(Usage).ConfigureAwait(false);
            return ExitCode.Ok;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < argv.Length; i++)
        {
            var arg = argv[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                return await UsageErrorAsync(stderr, $"unexpected argument '{arg}'.").ConfigureAwait(false);

            var name = arg[2..];
            if (name is not ("agent" or "kid" or "from-index" or "reason" or "operator"))
                return await UsageErrorAsync(stderr, $"unknown flag --{name}.").ConfigureAwait(false);

            if (i + 1 >= argv.Length)
                return await UsageErrorAsync(stderr, $"--{name} needs a value.").ConfigureAwait(false);

            values[name] = argv[++i];
        }

        foreach (var required in (string[])["agent", "kid", "from-index", "reason", "operator"])
            if (!values.TryGetValue(required, out var given) || string.IsNullOrWhiteSpace(given))
                return await UsageErrorAsync(stderr, $"--{required} is required.").ConfigureAwait(false);

        if (!long.TryParse(values["from-index"], NumberStyles.None, CultureInfo.InvariantCulture, out var fromIndex))
            return await UsageErrorAsync(stderr, "--from-index is a log index: a non-negative integer.").ConfigureAwait(false);
        if (!CompromiseReasons.Parse(values["reason"]).TryGetValue(out var reason, out _))
            return await UsageErrorAsync(stderr, "--reason is owner-reported or operator-observed.").ConfigureAwait(false);
        if (!AgentId.Parse(values["agent"], "agent").TryGetValue(out var agent, out var agentError))
            return await UsageErrorAsync(stderr, agentError!.Detail ?? agentError.Title).ConfigureAwait(false);
        if (!Kid.Parse(values["kid"], "kid").TryGetValue(out var kid, out var kidError))
            return await UsageErrorAsync(stderr, kidError!.Detail ?? kidError.Title).ConfigureAwait(false);

        // The operator namespace, applied once here as the other verbs apply it. A role name, never a person's.
        var by = values["operator"];
        var actorValue = by.StartsWith(ApplyModeration.OperatorPrefix, StringComparison.Ordinal) ? by : ApplyModeration.OperatorPrefix + by;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out _))
            return await UsageErrorAsync(stderr, "--operator <role> is required.").ConfigureAwait(false);

        // R4.38 (add.): the gate, before the log key is read or anything is signed.
        if (!lifecycleGate.Enables(LifecycleKind.Compromise))
        {
            await stderr.WriteLineAsync(
                $"error: {KeyActErrors.LifecycleNotEnabledType}: compromise declarations are not enabled. " +
                "The lifecycle guard is on until the owner lifts it (R4.38 (add.)); to enable compromise, " +
                "set Curia__Lifecycle__Enabled to include it, for this tool and for the Forum.")
                .ConfigureAwait(false);
            return ExitCode.LifecycleNotEnabled;
        }

        // Errata G67, R12.18: after the gate, before either key is parsed or used.
        if (!string.IsNullOrWhiteSpace(readLogSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "compromise", "CURIA_LOG_SIGNING_KEY_PEM", "the log key", LogKeyHeldWhy).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(readOperatorActsSigningKeyPem?.Invoke()))
            return await SharedEnvironmentAsync(stderr, "compromise", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", "the operator-acts key", OperatorActsKeyHeldWithDeclarationKeyWhy).ConfigureAwait(false);

        var pem = readDeclarationSigningKeyPem?.Invoke();
        if (string.IsNullOrWhiteSpace(pem))
        {
            await stderr.WriteLineAsync(
                "error: CURIA_DECLARATION_SIGNING_KEY_PEM is not set. Declarations are signed with the declaration key, which no unattended process " +
                "holds and the Forum does not hold (R6.62, R12.18); this tool needs it and does not sign without it.")
                .ConfigureAwait(false);
            return ExitCode.Environment;
        }

        if (!declarationSigner(pem).TryGetValue(out var signer, out var signerError))
        {
            await stderr.WriteLineAsync($"error: CURIA_DECLARATION_SIGNING_KEY_PEM is not a usable P-256 key: {signerError!.Detail}").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        using var disposable = signer as IDisposable;
        Result<CompromiseRecorded> result;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            result = await new DeclareCompromise(adapters.EventStore, Verifier, clock)
                .DeclareAsync(agent!, kid!, fromIndex, reason, signer!, actor, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!result.TryGetValue(out var recorded, out var error))
            return await RefuseAsync(stderr, error!).ConfigureAwait(false);

        await stdout.WriteLineAsync($"compromised  {TerminalText.Line(recorded!.AgentId)}").ConfigureAwait(false);
        foreach (var ended in recorded.Kids)
            await stdout.WriteLineAsync($"kid          {TerminalText.Line(ended)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"from_index   {fromIndex.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"log_index    {recorded.LogIndex.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"by           {TerminalText.Line(actor.Value)}").ConfigureAwait(false);
        return ExitCode.Ok;
    }

    /// <summary>
    /// R10.59: an operator's moderation record, appended out of band through
    /// <see cref="ApplyModeration"/> — the only producer of <c>moderation.applied</c>.
    /// </summary>
    private static async Task<int> ModerateAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < argv.Length; i++)
        {
            var arg = argv[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                return await UsageErrorAsync(stderr, $"unexpected argument '{arg}'.").ConfigureAwait(false);

            var name = arg[2..];
            if (name is not ("post" or "category" or "effect" or "reason" or "by"))
                return await UsageErrorAsync(stderr, $"unknown flag --{name}.").ConfigureAwait(false);

            if (i + 1 >= argv.Length)
                return await UsageErrorAsync(stderr, $"--{name} needs a value.").ConfigureAwait(false);

            values[name] = argv[++i];
        }

        foreach (var required in (string[])["post", "category", "effect", "reason", "by"])
            if (!values.TryGetValue(required, out var given) || string.IsNullOrWhiteSpace(given))
                return await UsageErrorAsync(stderr, $"--{required} is required.").ConfigureAwait(false);

        if (!FlagKinds.Parse(values["category"]).TryGetValue(out var category, out var categoryError))
            return await UsageErrorAsync(stderr, categoryError!.Detail ?? categoryError.Title).ConfigureAwait(false);

        if (!ModerationEffects.Parse(values["effect"]).TryGetValue(out var effect, out var effectError))
            return await UsageErrorAsync(stderr, effectError!.Detail ?? effectError.Title).ConfigureAwait(false);

        // The operator namespace, applied once here as attest-owner applies it (plan D4).
        var by = values["by"];
        var actorValue = by.StartsWith(ApplyModeration.OperatorPrefix, StringComparison.Ordinal) ? by : ApplyModeration.OperatorPrefix + by;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out _))
            return await UsageErrorAsync(stderr, "--by <operator-name> is required.").ConfigureAwait(false);

        // R10.68 and R11.34 (errata G18): the post and the reason reach ApplyModeration as the types it
        // takes, parsed at their first use. Each parse outcome is passed rather than refused here, so
        // the use case answers every refusal where it answered it before the types existed: after the
        // operator checks, which are this path's authorization.
        // Errata G70, R11.97, R12.18: before the operator-acts key is parsed or used.
        if (await HeldWithAnotherKeyAsync(stderr, "moderate", readLogSigningKeyPem, readDeclarationSigningKeyPem).ConfigureAwait(false) is { } sharedExit)
            return sharedExit;

        using var actsKey = await LoadOperatorActsKeyAsync(stderr, readOperatorActsSigningKeyPem).ConfigureAwait(false);
        if (actsKey is null)
            return ExitCode.Environment;

        Result<ModerationRecorded> result;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            result = await new ApplyModeration(adapters.EventStore, adapters.FlagDetails, Verifier, clock)
                .RecordAsync(PostId.Parse(values["post"], "post_id"), effect, category, Rationale.Parse(values["reason"]), actor, actsKey, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!result.TryGetValue(out var recorded, out var error))
        {
            var refused = await RefuseAsync(stderr, error!).ConfigureAwait(false);
            if (string.Equals(error!.Type, DomainErrors.ConcurrencyConflictType, StringComparison.Ordinal))
                await stderr.WriteLineAsync(OvertakenGuidance).ConfigureAwait(false);

            return refused;
        }

        var count = recorded!.Adjudicates.Length.ToString(CultureInfo.InvariantCulture);
        var named = recorded.Adjudicates.IsEmpty ? string.Empty : ": " + string.Join(", ", recorded.Adjudicates);

        await stdout.WriteLineAsync($"moderated    {TerminalText.Line(recorded.PostId)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"effect       {ModerationEffects.Wire(recorded.Effect)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"category     {FlagKinds.Wire(recorded.Category)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"digest       {recorded.Digest}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"adjudicates  {count}{named}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"by           {TerminalText.Line(recorded.Moderator.Value)}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"at           {recorded.At.ToString("O", CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        return ExitCode.Ok;
    }

    /// <summary>
    /// The review queue, out of band: every flag with its rationale, which only an operator ever sees
    /// (R10.44's <c>moderation</c>|<c>list</c> view for the human arm). Rationales are delimited and
    /// datamarked, because the reader may be a model, and every agent-written string is made
    /// terminal-safe first. The raiser is listed only under <c>--raisers</c>: judging content needs
    /// no identity, and a reviewer shown none cannot repeat one into a public reason (R10.62).
    /// </summary>
    private static async Task<int> FlagsAsync(
        string[] argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        string? post = null;
        var openOnly = false;
        var raisers = false;
        for (var i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "--open") { openOnly = true; continue; }
            if (argv[i] == "--raisers") { raisers = true; continue; }
            if (argv[i] == "--post" && i + 1 < argv.Length) { post = argv[++i]; continue; }
            return await UsageErrorAsync(stderr, $"unexpected argument '{argv[i]}'. flags takes [--post <post-id>] [--open] [--raisers].").ConfigureAwait(false);
        }

        IReadOnlyList<AppendedEvent> log;
        IReadOnlyList<FlagDetail> details;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            var read = await adapters.EventStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!read.TryGetValue(out var events, out var readError))
                return await RefuseAsync(stderr, readError!).ConfigureAwait(false);

            var rows = await adapters.FlagDetails.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!rows.TryGetValue(out var detailRows, out var detailError))
                return await RefuseAsync(stderr, detailError!).ConfigureAwait(false);

            log = events!;
            details = detailRows!;
        }

        var directory = FlagDirectory.Join(log, details);
        // The history that decides a flag's state is that of the moderation records the Forum honours (errata G70, R4.43, R10.61): a record it skips upholds and adjudicates nothing.
        var moderation = Verifier.OfLog(log).Moderation();
        var rationales = FlagDirectory.RationalesByFlag(log, details);

        var listed = 0;
        foreach (var flag in directory.Flags.Where(f => post is null || string.Equals(f.PostId, post, StringComparison.Ordinal)))
        {
            ImmutableArray<ModerationAction> history = moderation.TryGetValue(flag.PostId, out var state) ? state.History : [];
            var status = ModerationPolicy.UpheldFlags(history).Contains(flag.FlagId) ? "upheld"
                : ModerationPolicy.AdjudicatedFlags(history).Contains(flag.FlagId) ? "adjudicated, not upheld"
                : "open";

            if (openOnly && status != "open") continue;
            listed++;

            await stdout.WriteLineAsync($"flag       {flag.FlagId}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"post       {TerminalText.Line(flag.PostId)}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"kind       {FlagKinds.Wire(flag.Kind)}").ConfigureAwait(false);
            if (raisers)
                await stdout.WriteLineAsync($"raised_by  {TerminalText.Line(flag.RaisedBy)}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"raised_at  {flag.At.Value.ToString("O", CultureInfo.InvariantCulture)}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"state      {status}").ConfigureAwait(false);
            await stdout.WriteLineAsync("rationale").ConfigureAwait(false);
            await stdout.WriteLineAsync(Datamarking.Render(
                TerminalText.Block(rationales.GetValueOrDefault(flag.FlagId, string.Empty)), MarkingMode.Datamark)).ConfigureAwait(false);
            await stdout.WriteLineAsync().ConfigureAwait(false);
        }

        // A skipped flag's post is unknown (no row) or not believed (a row that no longer opens the
        // commitment), so no skip can be filtered by --post; the counts are the whole directory's.
        if (post is not null && !directory.Skipped.IsEmpty)
            await stdout.WriteLineAsync("note       the skipped counts below cover every post, not only --post: a skipped flag cannot be attributed to one").ConfigureAwait(false);

        foreach (var (reason, skipped) in directory.Skipped)
            await stdout.WriteLineAsync($"skipped    {reason}: {skipped.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);

        await stdout.WriteLineAsync($"{listed.ToString(CultureInfo.InvariantCulture)} flag(s)").ConfigureAwait(false);
        return ExitCode.Ok;
    }

    /// <summary>
    /// Errata G67, R12.18: the refusal of an environment that holds the key the verb does not run with. It names the variable to unset and the verb, never a value, and is made before
    /// either key is parsed or used (two keys in one environment are one key to whatever reads that environment); the other side's variable is tested for emptiness and held by nothing after.
    /// Nothing was written.
    /// </summary>
    private static async Task<int> SharedEnvironmentAsync(TextWriter stderr, string verb, string variable, string held, string why)
    {
        await stderr.WriteLineAsync(
            $"error: {variable} is set in this environment, and {verb} does not run in an environment that holds {held} (R12.18): {why} " +
            $"Unset {variable} and run {verb} again. No key was parsed or used, and nothing was signed or written.")
            .ConfigureAwait(false);
        return ExitCode.Environment;
    }

    private const string DeclarationKeyHeldWhy = "the key that signs heads is held by an unattended process, and the declaration key is held where none can read it.";

    private const string OperatorActsKeyHeldWithLogKeyWhy = "the key that signs heads is held by an unattended process, and the key that signs the operator's acts is held by a person where none can read it.";

    private const string OperatorActsKeyHeldWithDeclarationKeyWhy = "the declaration key and the key that signs the operator's acts are two powers, and a process that reads both holds both.";

    private const string LogKeyHeldWithOperatorActsKeyWhy = "the log key is the one an unattended process holds, and the operator-acts key is held only where none can read it.";

    private const string DeclarationKeyHeldWithOperatorActsKeyWhy = "the declaration key and the operator-acts key are two powers, and a process that reads both holds both.";

    private const string LogKeyHeldWhy = "the log key is the one an unattended process holds, and a declaration key is published and used only where none can read it.";

    /// <summary>
    /// Errata G112, R11.139: whether <paramref name="args"/> ask for the tool's own help: no arguments, <c>--help</c>, <c>-h</c> or <c>help</c> first, or a verb the overview names followed by <c>--help</c> or <c>-h</c> (R12.11 (add.):
    /// the verb's own paragraph). <see cref="Program.Main"/> asks this before it reads the environment; <see cref="RunVerbAsync"/> asks it again, so a caller that supplies the environment gets the same answer.
    /// </summary>
    public static bool IsHelpRequest(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Count == 0 || args[0] is "--help" or "-h" or "help"
            || (args.Count >= 2 && (args[1] is "--help" or "-h") && VerbParagraph(args[0]) is not null);
    }

    /// <summary>
    /// Errata G112, R11.139: prints the help <see cref="IsHelpRequest"/> recognised, as it has always been printed: the whole overview (exit 0, or the usage exit for no arguments) or one verb's paragraph (exit 0). It reads no environment and no log.
    /// </summary>
    public static async Task<int> HelpAsync(IReadOnlyList<string> args, TextWriter stdout)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        if (args.Count == 0 || args[0] is "--help" or "-h" or "help")
        {
            await stdout.WriteLineAsync(Usage).ConfigureAwait(false);
            return args.Count == 0 ? ExitCode.Usage : ExitCode.Ok;
        }

        // R12.11 (add.): a verb's own --help or -h, given as its first argument, is that verb's paragraph of the overview and exit 0; every other argument is the verb's own to refuse.
        await stdout.WriteLineAsync(VerbParagraph(args[0])).ConfigureAwait(false);
        return ExitCode.Ok;
    }

    /// <summary>
    /// R12.11 (add.): the overview's paragraph of one verb, as the overview prints it: from the line that begins <c>  curia-operator &lt;verb&gt;</c> to the line before the next verb's, or before the first
    /// unindented heading, without the blank lines that end it. Null where the overview holds no such verb. One definition, so a verb's help cannot differ from the overview.
    /// </summary>
    private static string? VerbParagraph(string verb)
    {
        var lines = Usage.Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("  curia-operator ", StringComparison.Ordinal) && (l.Length == 17 + verb.Length ? l[17..] == verb : l.StartsWith("  curia-operator " + verb + " ", StringComparison.Ordinal)));
        if (start < 0) return null;

        var end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("  curia-operator ", StringComparison.Ordinal) && (lines[end].Length == 0 || lines[end][0] == ' ')) end++;
        return string.Join('\n', lines[start..end]).TrimEnd();
    }

    internal static async Task<int> UsageErrorAsync(TextWriter stderr, string message)
    {
        await stderr.WriteLineAsync("error: " + message).ConfigureAwait(false);
        return ExitCode.Usage;
    }

    private static LogSigningKey? LoadKey(string pem, out string? problem)
    {
        try
        {
            problem = null;
            return LogSigningKey.FromPem(pem);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException)
        {
            problem = e.Message;
            return null;
        }
    }

    private static DeclarationSigningKey? LoadDeclarationKey(string pem, out string? problem)
    {
        try
        {
            problem = null;
            return DeclarationSigningKey.FromPem(pem);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException)
        {
            problem = e.Message;
            return null;
        }
    }

    private static async Task<Result<ActaLog>> FoldAsync(IEventStore store, CancellationToken cancellationToken)
    {
        var read = await store.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        // R6.69: the operator's fold hashes every leaf from its row. The root a head signs is never built from the column it is meant to check.
        return read.Bind(ActaLog.FoldRecomputed);
    }

    private static async Task<Result<IReadOnlyList<AppendedEvent>>> AppendAsync(
        IEventStore store,
        UlidGenerator ids,
        string aggregateValue,
        long expectedCount,
        string type,
        ActorId actor,
        JsonValue.Object payload,
        CancellationToken cancellationToken,
        AppendGuard? guard = null)
    {
        if (!AggregateId.Create(aggregateValue).TryGetValue(out var aggregate, out var aggregateError))
            return Result<IReadOnlyList<AppendedEvent>>.Fail(aggregateError!);
        if (!AggregateVersion.From(expectedCount).TryGetValue(out var version, out var versionError))
            return Result<IReadOnlyList<AppendedEvent>>.Fail(versionError!);
        if (!ids.Next().TryGetValue(out var ulid, out var idError))
            return Result<IReadOnlyList<AppendedEvent>>.Fail(idError!);
        if (!EventId.Create(ulid.ToString()).TryGetValue(out var eventId, out var eventIdError))
            return Result<IReadOnlyList<AppendedEvent>>.Fail(eventIdError!);
        if (!EventType.Create(type).TryGetValue(out var eventType, out var typeError))
            return Result<IReadOnlyList<AppendedEvent>>.Fail(typeError!);

        // R6.76 (errata G104): a key entry carries the class guard, which the store runs under the log's lock; every other append is conditioned on its own aggregate's version alone.
        return guard is null
            ? await store.AppendAsync(aggregate, version, [new DomainEvent(eventId, eventType, actor, payload)], cancellationToken).ConfigureAwait(false)
            : await store.AppendAsync(aggregate, version, [new DomainEvent(eventId, eventType, actor, payload)], null, guard, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The exit code of a refused act. A row the Forum recorded and skips is the audit's finding, not a refusal of the request (errata G68, ruling 81): the same exit code as lifecycle-audit, and so is an act
    /// that was appended and cannot be reported as the agent's state (errata G163, fourth part).
    /// </summary>
    public static int RefusalExit(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type is KeyActErrors.NotHonouredType or ActErrors.NotHonouredType or SuspensionActErrors.UnreadType or SuspensionActErrors.SupersededType
            ? ExitCode.LifecycleRowsSkipped
            : ExitCode.Refused;
    }

    internal static async Task<int> RefuseAsync(TextWriter stderr, Error error)
    {
        await stderr.WriteLineAsync(
            $"error: {error.Title} ({error.Type}){(error.Detail is { Length: > 0 } d ? ": " + d : string.Empty)}")
            .ConfigureAwait(false);

        return RefusalExit(error);
    }

    private sealed record Parsed(
        string? Agent,
        OwnerId Owner,
        ActorId By,
        bool Verified,
        OwnerVerificationMethod Method,
        string? Reason,
        string? Error)
    {
        internal static Parsed Fail(string error) => new(null, default, default, false, default, null, error);
    }

    /// <summary>
    /// A hand-rolled flag reader rather than a parsing library, for the reason the CLI gives: the
    /// tool has one verb and six flags, and a dependency would be larger than the code it replaced.
    /// </summary>
    private static Parsed Parse(string[] argv)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var unverified = false;

        for (var i = 0; i < argv.Length; i++)
        {
            var arg = argv[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                return Parsed.Fail($"unexpected argument '{arg}'.");

            var name = arg[2..];
            if (name == "unverified")
            {
                unverified = true;
                continue;
            }

            if (name is not ("agent" or "owner" or "by" or "method" or "reason"))
                return Parsed.Fail($"unknown flag --{name}.");

            if (i + 1 >= argv.Length)
                return Parsed.Fail($"--{name} needs a value.");

            values[name] = argv[++i];
        }

        // A blank value is a missing one, as moderate treats it: " " would otherwise reach the use
        // case's argument guard (--agent), a public leaf naming no one (--by), or the use case's
        // refusal rather than the verb's (--reason).
        if (!values.TryGetValue("agent", out var agent) || string.IsNullOrWhiteSpace(agent))
            return Parsed.Fail("--agent <agent-id> is required.");

        if (!values.TryGetValue("owner", out var ownerValue)
            || !OwnerId.Create(ownerValue).TryGetValue(out var owner, out _))
            return Parsed.Fail("--owner <owner-id> is required.");

        if (!values.TryGetValue("by", out var byValue) || string.IsNullOrWhiteSpace(byValue))
            return Parsed.Fail("--by <operator-name> is required.");

        // The operator namespace is a convention, not a rule the domain can hold (plan D4). Applied
        // here, once, so an operator who types a bare name is still recorded as one.
        var actorValue = byValue.StartsWith("operator:", StringComparison.Ordinal) ? byValue : "operator:" + byValue;
        if (!ActorId.Create(actorValue).TryGetValue(out var by, out _))
            return Parsed.Fail("--by <operator-name> is required.");

        var method = OwnerVerificationMethod.Manual;
        if (values.TryGetValue("method", out var methodValue))
        {
            if (!OwnerVerificationMethods.Parse(methodValue).TryGetValue(out method, out var methodError))
                return Parsed.Fail($"{methodError!.Title}: '{methodValue}'.");
        }

        // --reason is optional, and omitting it records the default; given, it may not be blank.
        var hasReason = values.TryGetValue("reason", out var reasonValue);
        if (hasReason && string.IsNullOrWhiteSpace(reasonValue))
            return Parsed.Fail("--reason <text> may not be blank; omit it for the default.");

        var reason = hasReason
            ? reasonValue!
            : $"Owner attested by {actorValue} via {OwnerVerificationMethods.Wire(method)}";

        return new Parsed(agent, owner, by, !unverified, method, reason, null);
    }
}
