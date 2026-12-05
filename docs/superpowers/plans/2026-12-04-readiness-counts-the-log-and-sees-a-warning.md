# Readiness counts the log and a warning has an exit: register item 401 (b) and (c) (errata G98)

Written 2026-12-04 by the architect from the working tree. **Base: branch `a-key-class-is-fixed` (item 296, errata G97), the top of the stack #212 -> #209 -> ... -> #189.** New branch `readiness-counts-the-log`, from that tip (verify `git log -1` first; if the tip moved, rebase the plan's file:lines, not its design). Stage directory `.superpowers/sdd/2026-12-04-readiness-counts-the-log/`; the register patch is `impl-plan-rdy.md` there, held and never applied by this plan. Alpha: nothing migrates. Owner-only acts (guard lift, `ci.yml`, privacy, destructive acts) are untouched.

## Numbers
Re-grepped 2026-12-04 against the errata, `IMPLEMENTATION_PLAN.md` and the three held patches. The register's first-free line (patched by `impl-plan-class.md:33`) reads `D127, G98, R6.76, R7.38, R10.106, R11.130, EventId 7038, item 421, trap 325`.
- **Take:** `G98`, `R12.23` (the errata's highest R12 is R12.22, G94; `R12.23` appears only in no file I read), `R11.110 (rev. 5)` (a revision, so no new R11 number), `item 421`, trap 325 (candidate: Task 0 decides).
- **Do not take:** D127, R6.76, R7.38, R10.106, R11.130, EventId 7038. This stage has no Forum route, no log row, no wire member and no Forum event. The first-free line after it is `D127, G99, R6.76, R7.38, R10.106, R11.130, EventId 7038, item 422, trap 325 or 326`.
- Task 1 re-reads the errata and the register **immediately before** writing and stops if another writer holds `G98` or `R12.23`.

## What this is
Two defects of one check, readiness R12 (`tools/deploy/readiness.py:408-438`), named in G86's "What is open" (errata line 14093) as register item 401 (b) and (c).

| | today (file:line read) | after |
|---|---|---|
| (b) the count | R12 counts by `psql` only with `--db-admin-url` (`:420-431`), an admin credential an operator may not hold; otherwise it reads the head's `tree_size` (`:432-438`), which understates and so certifies only at or below 9,772. `COUNT_SQL` is `SELECT count(*) FROM events` (`:77`), which counts rows at `seq <= 0` that the log does not (`PostgresEventStore.cs:45`, `InTheLog`) | a read-only `curia-operator log-size` verb counts the log's rows over the Forum's own connection (`CURIA_EVENTS_POSTGRES`, SELECT only); R12 uses it when no `--db-admin-url` is given; `COUNT_SQL` counts `seq > 0` |
| (c) the warning | a PASS whose reason begins `warning:` (`:416`; also R16's `:539`) exits 0 (`Report.exit_code`, `:136-142`), so no unit, timer or shell `&&` sees it; the runbook says so itself (`hosted-instance.md:234-235`) | exit **9** when nothing failed, nothing was NOT CHECKED, and at least one PASS carries `warning:` |

## Ruling on R11.110's three exit codes (the owner delegated it; argued here)
R11.110 (errata line 13866) says exit 0 *only if* every check PASSed, 1 if any FAILed, 8 if none FAILed and any NOT CHECKED. Adding 9 **narrows** 0 and leaves the 1 and 8 clauses verbatim, so no published code changes meaning. The three alternatives, rejected:
1. **Leave the warning a PASS at exit 0** (today). R12's warning means "stop inviting" (`hosted-instance.md:257`). A control whose only signal is a line a timer cannot read is the vacuity this project names (question 1: silence and the broken state look the same).
2. **Make the warning a FAIL or an 8.** A log at 9,800 events is inside the ceiling the owner certified (13,029): FAIL says it is not, and 8 says a check did not run. Both are false statements; the first teaches operators to raise `--event-ceiling`.
3. **An opt-in `--warn-exit` flag, default off.** The default is what every runbook line and unit runs; a signal nobody turns on is again silence.

**Ruled: exit 9**, ranked below 1 and 8 (a failure or an unrun check outranks a warning, as the client ranks 6, 8, 9), applied to **every** PASS whose reason carries the warning marker (R12 and R16's), because two mechanisms would be two places to forget. 9 is readiness-local; the client's 9 (disputed) and the operator's 7 (a finding) are other tools' codes and the help says so. 2 stays a usage error (`readiness.py:621-628`). The runbook's "run readiness until every check passes, then announce" (`hosted-instance.md:266`) is unchanged in force: 9 is "stop inviting", not "do not run".

## Task 0 (measure first; `task-0-report.md`; changes no tracked file)
Harness in the scratchpad or `.superpowers/`, never in the tree. A throwaway Postgres (`CURIA_TEST_POSTGRES`, `db/0001` to `db/0011` through the production renderer), a real Forum process in Production with `CURIA_PUBLIC_ORIGIN`, enrolment open, a real `sign-head`.
1. **The understatement, measured.** Append n posts (n = 20, 200), sign a head, record `count(*)`, `count(*) WHERE seq > 0`, `max(seq)` and `GET /v1/log/head`'s `tree_size`. Expect `tree_size = count - 1`: `ActaProjector.cs:13` says a head covers the leaves before its own. Then append k more without a head and record the lag. Then sign two heads and record that the second covers the first. Writes the table the runbook's "count minus one on a quiet log" (`hosted-instance.md:233`) is checked against.
2. **Does the log's count differ from `count(*) FROM events`.** The identity starts at 1 and the app role cannot name `seq` (`db/0006:21`), so expect equal. As the database owner insert one row `OVERRIDING SYSTEM VALUE` at `seq = 0` and record `COUNT_SQL` against `seq > 0` and against `GET /v1/log/head`: the tail of the `InTheLog` comment (`PostgresEventStore.cs:37-45`, G69 non-property (b)) says such a row is inert. Decides whether the `COUNT_SQL` change is a correction or a no-op.
3. **The warning's behaviour, not its text.** Run `readiness.py --only R12 --event-warn 5 --event-ceiling 30 --db-admin-url ...` at 10 events; record the line, the `result:` line and `$?` (expect 0). Then wrap it as `systemd` would (`ExecStart` in a transient unit with `systemd-run` if available, else `sh -c 'readiness ... && echo ok'`) and record that "ok" prints: the harm item 401 (c) states, shown not asserted.
4. **Every consumer of readiness's exit code.** Grep `docs/runbooks/`, `deploy/systemd/`, `tools/`, `tests/` for `readiness.py` and for `exit` beside it; list each with what it does on 0, 1, 8 and (new) 9. Include `tools/deploy/test_deploy_tools.py`, `ReadinessScriptTests` and `LCBE7`'s record.
5. **Cost and permission of a count.** `SELECT count(*) FROM events WHERE seq > 0` as the Forum's role at 1,000 and 13,029 rows (ms, three runs; 13,029 rows by owner `generate_series` into a throwaway database with `--only R12` and no Forum read of them). Confirm the role holds table-level SELECT (`db/0006:16`) and that `PostgresActaNodeStore.cs:147` already runs this statement.
6. **Where exit 9 is free.** `grep -n "return [0-9]\|sys.exit" tools/deploy/readiness.py` (expect 0, 1, 2, 8 only), and the operator's `ExitCode` (`Program.cs:22-90`: 0 to 7).

**Stop rule.** Stop and report, changing nothing, if: (a) step 1 shows `tree_size` is not `count - 1` on a quiet log (the premise of "understates by one" is wrong; the figure the errata and the runbook state is then corrected first, in G98's Status); (b) step 3 shows a unit or `&&` already sees a nonzero exit for a warning (the premise is wrong); (c) step 4 finds a consumer that treats any nonzero exit as "a check failed" in a way 9 would turn into a false stop (a probe or a unit): then the consumer is listed in G98 and the owner is asked before 9 ships; (d) step 5 shows the Forum's role cannot count (the verb would need the owner's credential and is not the cleaner source); (e) step 6 finds 9 in use; (f) another writer holds an identifier above.

## Design (rulings)
1. **A verb, not a route.** `curia-operator log-size` reads and prints `events <n>  last_seq <m>`, exit 0; no argument (a stray one is exit 1, as `search-audit` does, `Program.cs:1047-1048`); a store fault is exit 5 (`ExitCode.StoreFault`, `:49`); it writes nothing and takes no key. Not an HTTP route: a route answering "how big is the log" is an anonymous probe of the beta's ceiling and needs a Table 10 row. The head already publishes a lower bound; the verb is the exact figure and is the operator's.
2. **One count, in Infrastructure.** `PostgresLogSize.ForConnection(connectionString)` (beside `PostgresPostureBackfill.cs:44`'s pattern) runs one statement over `PostgresEventStore.InTheLog`: `SELECT count(*), COALESCE(max(seq), 0) FROM events WHERE seq > 0`. No port, no application type: the domain has no use for it, and a port with a `string` would need a reasoned row in `PortStringFenceTests`.
3. **`COUNT_SQL` counts `seq > 0`** (`readiness.py:77`), so the psql and the verb readings are one figure; `last_seq` beside `events` shows a gap (an identity value spent by a rolled-back append), which is not a finding.
4. **R12's source order, ruled:** `--db-admin-url` (psql) first; else `CURIA_EVENTS_POSTGRES` set: the verb through `--operator-cmd` (as R10 runs it, `:358-370`); else the head. **A configured source that fails is NOT CHECKED and never falls through to a weaker one** (the rule `G86_RDY15` already holds for psql): a verb that is absent or exits nonzero is NOT CHECKED, naming the exit and no connection string. Either exact source certifies the whole band (`certain` true, `:408-417`).
5. **The warning marker is one constant.** `WARNING = "warning: "` in `readiness.py`; both producers (`:416`, `:539`) build their reason from it and `Report.exit_code` reads it: `FAIL` then `NOT_CHECKED` then a PASS row whose reason starts with it, then 0. A fence probe (see Task 3) fails if the literal `warning:` is spelled anywhere but the constant, so a third warning cannot be written that exits 0.
6. **Words.** R12's warning reason keeps its text and gains no number of its own; the `result:` line says `exit 9` and the report prints, once, after the rows and only when 9 is the code, `warning: stop inviting; nothing failed and every check ran` (Task 6's cold read decides the wording). The runbook paragraph at `hosted-instance.md:232-235` is rewritten: the verb, the new order, 9, and the corrected statement of the head's reading (as Task 0 step 1 measured it).
7. **No change to the figures.** 13,029 and 9,772 (R11.110 (rev. 4)) stand; `--event-ceiling` and `--event-warn` stay (`:607-608`).

**Requirement text (drafted; Task 1 re-reads the errata immediately before writing):**
```
**R12.23** The operator tool SHALL offer a read-only verb that states how many rows the log holds, counting the rows at positions above zero (R6.47) over the connection the Forum itself uses, and SHALL write nothing and read no key. The reason: the log's size is the one figure the beta's ceiling is stated in, and a check that can read it only through a database owner's credential, or only from the head that understates it, is a check the operator will run less often than the ceiling needs.
**R11.110 (rev. 5)** A readiness report SHALL exit 9 when no check FAILed, no check was NOT CHECKED and at least one PASS carries a warning, and SHALL rank it below 1 and 8; R11.110's other clauses stand. R12's count SHALL be read, when no database owner's connection is given, from the operator tool's verb of R12.23 when the Forum's own connection is configured, and a configured source that cannot be read SHALL be NOT CHECKED, never a fall back to a weaker one. The reason: a warning that exits 0 is read by no automation, and the first time it mattered it would have looked, in a log, exactly like a pass.
```

## Tasks (branch `readiness-counts-the-log`; each ends green and committed through the `gitbutler` skill; no `git commit`)

**Task 1: errata G98 and probes, red first.** Draft G98 (location, how it surfaced, argument, text, non-properties) after Task 0; write the probes before any code and show each red on the unmodified tree for its own reason (a missing verb, exit 0). Probes derive from the errata, not from the script: the exit codes and the verb's output form are read from G98's spans, as `PublishedEdge.EventBand()` reads the figures (`ReadinessEdgeTests.cs:158`).
- `G98_RDY1` (`ReadinessEdgeTests`): at the errata's `warn + 1` events, counted by psql, R12 PASSes with `warning:` **and exit is 9**; at `warn` exit is 0 (the control; extends `G86_RDY14`, `:167`).
- `G98_RDY2`: a FAIL beside a warning exits 1; a NOT CHECKED beside a warning exits 8 (the rank).
- `G98_RDY3`: R16's warning (the existing G94 scene that makes it) exits 9 under `--only R16`.
- `G98_RDY4` (the verb as source): with `CURIA_EVENTS_POSTGRES` set to a real database of n events and no `--db-admin-url`, R12 reads n exactly and PASSes at the errata's `warn` and FAILs above `ceiling`; at `(warn + ceiling) / 2` it is a PASS with `warning:` (the head path was NOT CHECKED there, `G86_RDY16`). The test's own SQL count is the oracle.
- `G98_RDY5`: the verb absent, or exiting nonzero, is NOT CHECKED (exit 8), and a head that would have certified is **not** consulted (a fake head upstream answers 100 and the report must not say PASS).
- `G98_RDY6` (the fence): `readiness.py` contains the literal `warning:` only in the constant's definition.
- `G98_LS1` (`OperatorLogSizeTests`, in-process against a `ForumFixture`, as `PostureAuditOperatorTests.cs:15-40`): the verb prints `events <n>  last_seq <m>` for a store of known size, exit 0, **no row is appended** (count before and after), an extra argument is exit 1, an unreadable store is exit 5 with no connection string in stderr, and a row planted at `seq = 0` by the owner is not counted.
- `G98_DPK` (`DeploymentDocsTests`): the verb is in the operator's `--help`, and every operator verb the runbooks name is one the help names (`G83_DPK1`, `:102`); R12's runbook paragraph names exit 9 and the verb, read from G98's spans.

**Task 2: the verb.** `PostgresLogSize` in `src/Curia.Infrastructure/`, the verb in `src/Curia.Operator/Program.cs` (dispatch beside `:498`, a `LogSizeAsync` after `SearchAuditAsync`, the help text in `Usage` with its exit codes) and its `ExitCode` entry only if one is new (none is: 0, 1, 3, 5). `--help` is quoted in G98 and the runbook, never retyped (DPK1).

**Task 3: readiness.** `COUNT_SQL`; the source order in `check_r12`; `WARNING`; `Report.exit_code`; the `result:` line and the one trailing sentence; the module docstring (`:5-8`, `:23-25`) and the `--help` for `--event-warn`. Keep `size_verdict` returning `(status, reason)`; do not add a fourth status (R11.110 names three and probes read them).

**Task 4: falsification (`tools/deploy/falsify-readiness.py`, rows FRDY43 onward; each patches one line, runs the named probes, and must go red for its own reason).**

| row | patch | killed by |
|---|---|---|
| FRDY43 | `exit_code` returns 0 for a warning (delete the 9 branch) | `G98_RDY1` |
| FRDY44 | a warning outranks NOT CHECKED (9 before 8) | `G98_RDY2` |
| FRDY45 | a warning outranks FAIL | `G98_RDY2` |
| FRDY46 | R16's producer spells `warning:` by hand | `G98_RDY6`, then `G98_RDY3` for the exit |
| FRDY47 | the verb source is skipped (order: head before verb) | `G98_RDY4` |
| FRDY48 | a failed verb falls through to the head | `G98_RDY5` |
| FRDY49 | `COUNT_SQL` without `seq > 0` | `G98_LS1`'s planted row via the psql twin, or a psql probe if the verb's alone does not read it |
| FRDY50 | the verb's statement without `seq > 0` | `G98_LS1` |
| FRDY51 | the verb appends a row (any write) | `G98_LS1` |
| FRDY52 | `size_verdict` reads a verb count as `certain = False` | `G98_RDY4` |
| FRDY53 | the runbook's paragraph drops 9 | `G98_DPK` |
Expect two kinds of survivor and say which: a row the figures' probes already held (FRDY49 may survive if the planted row is only visible to the verb: then it is `G98_RDY4`'s own oracle row or an added psql probe, recorded) and a mutation that no probe can distinguish (an equivalent). Close each survivor with a probe or record it as a register lead; never delete a row. **Restore every patch by plain copy** (a restore that keeps the old mtime leaves the patched build); run the unpatched suite once after the last row. Restore from a kept copy, never `git checkout --`.

**Task 5: live run (`LRC1` to `LRC7`; `live-run.md`).** A throwaway Postgres, a real Forum process (Production, public origin set, no edge), real `curia-operator` and real `readiness.py`.
- LRC1 the verb on an empty then a populated log, as the Forum's role and as the owner; the count against `psql`.
- LRC2 **the real defaults**: bring the log to 9,772, 9,773 and 13,030 events (after the Forum started, by owner `generate_series` inserts; `--only R12` reads nothing but the count) and run `readiness.py --only R12` with no flags: expect PASS exit 0, PASS with `warning:` exit 9, FAIL exit 1; with `--db-admin-url`, with `CURIA_EVENTS_POSTGRES` alone and with neither (the head: a PASS or NOT CHECKED by Task 0's table).
- LRC3 a `systemd-run` (or `sh -c '... && echo ok'`) wrapper at the warning count: "ok" must **not** print; the control from Task 0 step 3.
- LRC4 the whole report with every check (`--probe-limits` off, enrolment closed) at a warning count: which checks fail on a bare Forum is recorded, not fixed here.
- LRC5 the verb absent (`--operator-cmd /nonexistent`) with `CURIA_EVENTS_POSTGRES` set: NOT CHECKED, exit 8, and no connection string in the line.
- LRC6 a Forum behind the shipped nginx recipe is **not** run (nothing here moves the edge); say so.
- LRC7 `curia-operator log-size` with `CURIA_EVENTS_POSTGRES` unset: the existing environment refusal (exit 3), unchanged.
A finding is fixed with a probe red first or recorded as a lead, never both skipped.

**Task 6: docs and a cold read.** `docs/runbooks/hosted-instance.md:232-235` and `:257` (the verb, the order, exit 9 meaning "stop inviting", the corrected head description), `tools/deploy/readiness.py` docstring, the operator's `--help`, `CLAUDE.md` (one sentence, in the style of its G9x paragraphs, naming no username path), `README.md`'s readiness line if it names the exit codes (grep first). The new reader-facing words are errata G98 spans so a probe reads them. **Cold read (three readers, none shown this plan, each given only the runbook, `readiness.py --help` and `curia-operator --help` and a captured readiness output):** (A) "R12 prints `warning:` and the report ends `exit 9`. Is the Forum broken? What do you do?" (B) "You hold the Forum's database role and no admin credential. Which command tells you the log's exact size?" (C) "A timer runs `readiness.py && echo ready`. What does it print at 9,800 events and why?" Pass is 3 of 3 on each; a reader who treats 9 as a failure or reads the head as exact amends the words once (an Amendment, as G95 and G96 did) and re-reads on a fresh round; cite the result, including a first round that failed.

**Task 7: gates, register patch, PR.** The stage is not done until each passes, run in this order, and each output read in full (never `head`):
1. `python3 tools/deploy/falsify-readiness.py` (every row red for its own reason) and the touched Python tests (`python3 -I -m unittest tools/deploy/test_deploy_tools.py` or the project's runner; it names which).
2. `dotnet build Curia.sln` in Debug, then `dotnet test tests/Curia.Architecture.Tests --no-build --configuration Debug`; then Release build and the same project in Release (CS-7 reads IL that differs by configuration).
3. The touched suites: `Curia.Infrastructure.Tests` (if the count has a store test), `Curia.Api.Tests --filter "FullyQualifiedName~ReadinessEdgeTests|FullyQualifiedName~ReadinessScriptTests|FullyQualifiedName~OperatorLogSizeTests|FullyQualifiedName~DeploymentDocsTests"` (`DeploymentDocsTests` lives in `Curia.Architecture.Tests`: run it there).
4. **The Api probes once with `CURIA_EMBEDDING_MODEL_DIR` unset** (CI's Api job has none; ORG15 broke #177's CI).
5. `python3 tools/ci/api-legs.py check` (the new Api classes fall in a leg by the legs' filters; if one lands in none, add it to the leg that should hold it and say which).
6. `python3 tools/spec-checks/check-spec.py` and `python3 tools/spec-checks/falsify-spec-checks.py`.
7. `python3 tools/preflight/preflight.py` (about 4 minutes). Drop leftover `curia_e2e_*` databases and roles afterwards, never mid-run.
The register patch `impl-plan-rdy.md`: item 401 (b) and (c) closed, (a), (d) to (g) restated as open; the new first-free line; trap 325 only if Task 0 or 5 earned one; its edits are anchored to the three held patches' own text. Docs current before the PR: `IMPLEMENTATION_PLAN.md`'s "Current work" and `README.md` in the branch (the memory rule), the register patch itself held. Open the PR with `gh` or `but pr new`; never `but land`; merge only the bottom of a stack through its async endpoint.

## Out of scope
- Item 401 (a) (the Forum closes enrolment: closed by G95), (d) the allow-list's staleness, (e) to (g) the live run's unmeasured list and the closed location's wider spellings.
- Raising or lowering 13,029 or 9,772 (the owner's figure; R11.110 (rev. 4) stands). Items 278 and 314.
- A Forum-side or HTTP count, a metric, or an alerting unit (the alert stub alerts no one, `deploy/systemd/`; the owner supplies it).
- Item 397 (g): the operator's `--help` still needing `CURIA_EVENTS_POSTGRES` (DPK1b holds it, `DeploymentDocsTests.cs:147`).
- A warning in the Forum's own start log (EventId 7038 is not taken).

## Non-properties (state these in G98)
(a) Exit 9 is readiness's; another script that runs `readiness.py` and branches on "nonzero" now stops at a warning (the intent), and a script that branches on exactly 0 or 1 or 8 and treats anything else as an error is told by Task 0 step 4 if it exists. (b) A warning is a threshold read once; a log that crosses 9,772 between two runs is seen at the next run, not at the crossing. (c) The verb's count is the log's rows at one instant, and `last_seq` is not the count (gaps are normal). (d) The head's `tree_size` is still read when nothing better is configured, and still certifies only at or below the warning figure. (e) The marker is a string convention held by a fence on the literal, not a type: a producer that builds a warning another way is not seen by exit 9 (FRDY46 shows the fence reds for the literal spelled by hand, not for a reason written without it). (f) A closed edge still masks the Forum's gate from R13, unchanged (G95). (g) `readiness.py` reads `CURIA_EVENTS_POSTGRES` from its own environment and runs the verb as the operator's tool would: it does not check that the connection is the Forum's role and not the owner's, so a verb run with an owner credential also works (the count is read-only either way).

## Amendment practice
Task 0 may change a ruling: write an **Amendment** at the end of this file (what was measured, which ruling it changes, the new text), do not edit the ruling in place, and tell the controller in the report. The stage's As-run section at the end records what each task found, which falsification rows survived and why, and the cold read's rounds.
```

---

**Decisions I made for you**
- **Exit code:** 9, ranked below 1 and 8, applied to every PASS that carries `warning:` (R12's and R16's). It narrows exit 0 and leaves R11.110's 1 and 8 clauses unchanged. The plan argues it against three alternatives.
- **The verb:** `curia-operator log-size`. It is read-only, uses the Forum's own role, and is not an HTTP route.
- **Source rule:** a configured source that fails is NOT CHECKED and never falls back to the head.
- **Marker:** one constant for the warning text, held by a fence on the literal.

**One thing I did not verify and the plan treats as a measurement.** I read `ActaProjector.cs:13` as meaning a head covers the leaves before itself, so `tree_size` is the count minus one on a quiet log. I did not run it. Task 0 step 1 measures it, and stop rule (a) corrects the errata and runbook first if I'm wrong.

**Reading found a small second defect.** `COUNT_SQL` (`readiness.py:77`) counts rows the log does not (`seq <= 0`, per `PostgresEventStore.cs:45`). Task 0 step 2 measures whether this is a real correction or a no-op.

**What I did not check**
- I did not open the full `ReadinessScriptTests`, `OperatorActs` or `DeploymentDocsTests` bodies. The `G94_RDY7` and RDY numbering in the plan is from grep only.
- I did not check `README.md` or `deploy/systemd/` for exit-code consumers. Task 0 step 4 does.
- I did not run anything: no suite, no `check-spec`, no `readiness`.
- The plan is about 150 lines of dense text, so it is under the ~220 limit.
- I cited `ReadinessEdgeTests` lines only where I read them (`:156`, `:158`, `:167`). RDY15 and RDY16 are cited by name.

**Files written:** none.
**State-changing commands run:** none. I used only read commands (`ls`, `grep`, `sed`, `cut`, `wc`, `git log`, `git branch --show-current`).

## Controller's gate (2026-12-04)

Accepted. As in the last three stages, Task 8 writes no `IMPLEMENTATION_PLAN.md`: the register text goes into the held patch `impl-plan-size.md`, applied after `impl-plan-class.md`. Exit 9 for a warning is the architect's ruling under the owner's delegation; any consumer of readiness's exit code found in `deploy/`, the runbooks or `README.md` moves in the same stage, and Task 0 lists them.


## Amendment 1 (2026-12-04, from Task 0)

Task 0 ran with no stop rule firing (report: `.superpowers/sdd/2026-12-04-readiness-counts-the-log/task-0-report.md`). It confirmed `tree_size = count - 1` on a quiet log, lagging by every row since the head, and it refuted two premises of the plan. This amendment supersedes Design rulings 1, 2 and 4, Task 2, and the probes, rows and live cases named below. It changes nothing else.

**A1. The rank stands, and exit 9 is probed on a full report, not under `--only`.**
- Task 0 step 3 measured `--only R12` at a warning count: R12 PASS with `warning:`, `exit 8`. Every unselected check is NOT CHECKED, and R11.110 ranks 8 above 9 (`readiness.py:136-142`).
- So no `--only` run can exit 9. G98_RDY1, G98_RDY3 and LRC2 as written could not pass.
- **Ruled:** 8 keeps outranking 9, and `--only` semantics do not change. Option (ii) would rewrite R11.110's 8 clause and the existing 8-asserting tests (`ReadinessScriptTests.cs:153`, `test_deploy_tools.py:83`) to make one probe easier.
- The `--only` help and the runbook say that a partial run never exits 9, because 8 outranks it.
- Probes, replacing the plan's:
  - **G98_RDY1:** under `--only R12` at the errata's `warn + 1`, R12 PASSes with `warning:` and the exit is 8. At `warn`, R12 PASSes without it, and the exit is also 8. This pins that a warning neither lowers nor raises a partial run's code.
  - **G98_RDY1b (the rank):** a Python unit on `Report.exit_code` with rows built by hand covers four cases. Warning only gives 9. Warning plus NOT CHECKED gives 8. Warning plus FAIL gives 1. No warning gives 0.
  - **G98_RDY1c (end to end):** an in-process `main([...])` with `check_r1` to `check_r16` except R12 patched to PASS. The runner table calls them through module globals, so patching works. R12 runs real against a real database at `warn + 1`. Expect `result: 16 PASS ... exit 9`, a process-visible 9, and `0` at `warn`.
  - **G98_RDY3:** the same patched shape for R16's warning.
- **LRC2** drops its "exit 9" claim at real defaults. It records R12's status and `warning:` under `--only` (exit 8), and records 9 only from the patched full run. A real full green run needs a provisioned instance, which the owner does, so it is said as not run.
- **LRC3** (the `sh -c '... && echo ok'` wrapper) runs the patched full report, not `--only`. Task 0 step 3 shows "ok" printing at exit 0 today.
- **Trap 325 is earned:** a `--only` run exits 8 whatever it checks, so an exit rule ranked below 8 cannot be probed through `--only`.

**A2. The verb is dropped, and R12 reads the exact count the Forum already serves.**
- Task 0 steps 1 and 2 show `GET /v1/log/head` serves `current_tree_size` anonymously and unsigned (`ActaEndpoints.cs:56`). It equalled `count(*) WHERE seq > 0` in every measured state, including 20 rows past the last head and a planted `seq = 0` row. `check_r12` never read it (`readiness.py:432-438`).
- Step 5 shows the Forum's role counts 13,029 rows in about 2 ms, and `readiness.py --db-admin-url <app-role URL>` already works under that SELECT-only role. So the plan's rationale for the verb, "an admin credential an operator may not hold", is false.
- Ruling 1's "a route is an anonymous probe" was already true of the head route.
- **Ruled: `curia-operator log-size` is not built, and R12.23 is not taken.**
  - It would add a verb, an Infrastructure class, help text, five probes and six rows to read a figure the Forum already serves.
  - A verb's one real advantage is an independent source. `--db-admin-url` already is one, and the new reason line names which source was read.
  - The verb stays a register lead under item 421.
- **Ruling 4, source order, replaced:**
  1. `--db-admin-url` (psql, independent of the Forum), counting `seq > 0` as before. Task 0 step 2 proved the `COUNT_SQL` fix a real correction, though only the database owner can plant such a row. A configured source that fails is NOT CHECKED and never falls through, as `G86_RDY15` holds.
  2. Else the head's `current_tree_size`. It must be an integer, not a bool, and at least 0, and it must be at least the head's own `tree_size`; otherwise NOT CHECKED, naming the inconsistency. It is exact, so `certain` is true. The reason reads `(the Forum's own count, from GET /v1/log/head, unsigned)`.
  3. Else the head's `tree_size`, which understates and certifies only at or below the warning figure. This is today's code and `G86_RDY16`, unchanged. It is reached only by a Forum that does not state `current_tree_size`, since the fake `HeadOf` there omits it. Alpha: no migration.
  4. A head route that answers no head (a fresh Forum, a problem document) is NOT CHECKED, as today.
- **R11.110 (rev. 5)'s second sentence is replaced by:** "R12's count SHALL be read from a source that states the size exactly, the database by the operator's connection when one is given and otherwise the size the Forum's head route states, naming which; a configured source that cannot be read SHALL be NOT CHECKED, never a fall back to a weaker one; only when neither exact source is available MAY the signed head's `tree_size` be read, and it certifies only at or below the warning figure. The reason: the signed head's `tree_size` is the log's count minus one and lags by every row since, and certifying a size from it alone would let a log past the warning read as inside it." R12.23 and its text are removed from G98.
- **Non-property added:** the Forum's `current_tree_size` is the Forum's own word, not a signed one. It is the same system whose cost the ceiling bounds, so only `--db-admin-url` is independent of it. The report says which it read.
- **Runbook paragraph (`hosted-instance.md:232-235`):** rewrite to give the three sources in order, say the signed head understates (count minus one, lagging) and `current_tree_size` does not, say a partial run never exits 9, and state exit 9. The line "there is no operator verb that counts events" stays true and is kept as stated. `:224`'s "0 only if every check passed" is reworded to the four codes, and `DeploymentDocsTests`' anchors (`## Readiness`, `## Start order`) are kept.

**A3. Small items.** Tighten `ReadinessPostureTests.cs:99` to `Exit == 2`, since a 9 satisfies its first disjunct.

**What the amendment changes elsewhere in the plan**
- **Task 2 is deleted.** Nothing under `src/` changes, so Infrastructure, `Curia.Operator` and the operator's help are untouched.
- **Task 1:** G98_LS1 is removed. G98_RDY4 and RDY5 become the head-source probes. RDY4 covers an exact `current_tree_size` at `warn`, `(warn + ceiling) / 2` and above `ceiling`. RDY5 covers `current_tree_size` below `tree_size`, a non-integer, a bool, and a missing member falling to the old band. G98_DPK drops the verb check.
- **Task 4 rows:**
  - Rows FRDY47 to FRDY52 are rewritten. FRDY47: the head's `current_tree_size` is ignored. FRDY48: a failed psql falls through to the head. FRDY49: `COUNT_SQL` without `seq > 0`, killed by a psql probe over a planted `seq = 0` row. FRDY50: the consistency check is deleted. FRDY51: `current_tree_size` is read as `certain = False`. FRDY52: a bool is accepted.
  - FRDY43 to FRDY46 and FRDY53 are unchanged, except that FRDY43 to FRDY45 are killed by G98_RDY1b and G98_RDY1c.
- **Task 5:** LRC1, LRC5 and LRC7 (the verb) are replaced by the head-source cases. They cover an exact `current_tree_size` against `psql` after appends past the last head, after a planted `seq = 0` row, and on a fresh Forum with no head.
- **Task 6 cold read:** reader B becomes "You hold no database credential. Where does R12 read the size from, and is it exact?" Reader C is unchanged.
- **Task 7 gate 3:** the Infrastructure and operator suites drop out.
- **Numbers:** G98, R11.110 (rev. 5), item 421 and trap 325. R12.23 is not taken.

**Not rechecked by this amendment:** I did not run anything. I read the Task 0 report and `ActaEndpoints.cs:56` only, and did not trace where `current_tree_size` is computed. Task 1 reads it before relying on "exact" and states it in G98.

Files written: none. State-changing commands run: none (reads only).

## As run

Built 2026-12-04 on branch `readiness-counts-the-log` (PR #<pr>), Amendment 1 governing; records under `.superpowers/sdd/2026-12-04-readiness-counts-the-log/`, register text held in `impl-plan-size.md`.
- **Task 0** ran on a real Forum, Postgres 18 and `sign-head`; no stop rule fired. It found that `--only` always exits 8 (trap 325) and that the head route already serves the exact `current_tree_size`.
- **Amendment 1:** no `log-size` verb and no R12.23 (a register lead, item 421); R12 reads `psql` over `seq > 0`, else `current_tree_size`, else the signed `tree_size`; exit 9 is probed on a full report, never under `--only`. Task 2 was deleted.
- **Built:** `readiness.py` (the one `WARNING` constant, `Report.exit_code`, `COUNT_SQL` over `seq > 0`, the source order, the `--only` help), the runbook's Readiness section, README, CLAUDE.md, errata G98. Nothing under `src/`, `db/`, `.github/`, `conformance/` or `rust/`; `curia-mcp` stays 0.13.1; the guard is not lifted.
- **Probes** G98_RDY1 to RDY7 and G98_DPK were red first, each for its own reason; `G94_RDY4` tightened to exit 2. Falsification: 53 of 53 killed (FRDY43 to FRDY53 new).
- **Live run** (`live/size-live.md`): LRC-A to LRC-G pass. Not run live: source 3, LRC4 and LRC6. Finding: `readiness.py --help` lists no exit codes (item 421 (a)).
- **Cold read:** 6 of 6; gaps (the page's test figures, what follows a warning) are item 421 (e).
- **Gates:** build 0 warnings in both configurations; Architecture 216 of 216 in both; the Readiness, ProxyForwarding and ReadCostGrid Api classes 76 of 76; `tools/deploy` unittest 12 of 12; `api-legs.py check`, `check-spec.py` and `falsify-spec-checks.py` clean.
- **Not run:** `preflight.py`, the whole Api suite, a full green report on a provisioned instance.
