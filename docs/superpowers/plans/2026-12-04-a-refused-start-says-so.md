# A refused start says so: one line, a named exit code, no stack

**Stage:** register item 393 (a refused start is an unhandled exception with a stack trace and exit -6; 134 on macOS).
**Base:** branch `readiness-counts-the-log` (errata G98), the top of the open stack.
**Numbers this plan takes** (computed against the first-free list the held patches leave: `D127, G99, R6.76, R7.38, R10.106, R11.130, EventId 7038, item 422, trap 326`; re-grep every one before writing):
- `G99` (the errata entry)
- `R11.130` (the requirement)
- `item 422` (leads this stage files)
- `trap 326`

It takes no `D127`, `R6.76`, `R7.38`, `R10.106` or `EventId 7038`; they stay free.
**Held patches applied first, in order:** `impl-plan-enr.md`, `impl-plan-words.md`, `impl-plan-class.md`, `impl-plan-size.md`. This stage's own register text is `impl-plan-start.md`, held beside them.
**Owner-only, unchanged:** the guard stays unlifted, `.github/workflows/ci.yml` is not touched, and the owner applies `db/` files. This stage changes no `db/`, wire, `conformance/` or `rust/` file.

## What the code does today (read, not remembered)

- **The throw sites.** There are seven `throw new InvalidOperationException` sites in `src/Curia.Api/Program.cs`. They are the lines that are neither signature nor comment, at 67 (dedupe thresholds), 113 (connection string), 129 (lifecycle opt-in), 243 (retrieval floors), 356 (issuer key), 374 and 377 (origin and hosting guard, enrolment setting) and 384, as they stand on this base.
- **How they surface.** `Main` is `CreateBuilder`, `Build`, `app.Run()` with no try (`Program.cs:70-76`). `Build` forces `PublicOrigin`, `EnrolmentSetting` and `ILifecycleAppendGate` by `GetRequiredService` right after `builder.Build()` (`Program.cs:424-433`). The rest are lazy singletons, so they throw on first resolve, which for the connection string and the issuer key can be inside a hosted service's `StartAsync`, after `Run` has begun.
- **Other start refusals thrown from hosted services.** These are:
  - `EventsSeqWritableCheck.cs:25` (`db/0007`)
  - `ActaNodesStartCheck.cs:42` (`db/0010`)
  - `PostureStartCheck.cs:26` (server encoding) and `:32` (`db/0011`; EventId 7032)
  - `SearchIndexStartCheck.cs:32` (the search index)
  - `ReadIndexStartCheck` (registered at `Program.cs:215`, not yet read)
  - the embedding refusals (model files, session, canaries; R11.91)
- **The refusals are not one family.** Some are the operator's mistake (setting, origin, key, a migration not applied). Others are faults (a dead database, an unreadable model file). Only the first kind is a refusal.
- **The present form.** The runbook says "Measured on macOS the process exits 134 (SIGABRT)" (`docs/runbooks/hosted-instance.md:92-94`). `curia-forum.service` carries `StartLimitBurst=5` over 600 s because an abnormal exit would otherwise restart-loop, and `LimitCORE=0` because an abort can write a core holding `CURIA_ISSUER_SIGNING_KEY_PEM` (`deploy/systemd/curia-forum.service:5-8, 38-39`).
- **Existing start-refusal probes.**
  - `HostingGuardTests.RunForumProcessAsync` (`:294`) returns stdout and stderr together. DEV4b, DEV5 and DEV10 match the guard's words in that text. They never read the exit code, so they move by their own words, not by an exit-code assertion.
  - ENR7 (`EnrolmentGateTests.cs:500`) is the value table. Task 0 reads how it observes the refusal.

## Task 0: measure first, change nothing tracked (stop rule)

Run a real `Curia.Api` process (Release build, as DEV4b does, never `WebApplicationFactory`) for each row. Record the exit code, the stderr and stdout text, the number of stack frames, and whether the row's refusal arrives from `Main`/`Build` or from a hosted service's `StartAsync`.

1. **Enumerate the sites.** Run `git grep -n "throw new" -- src/Curia.Api src/Curia.Infrastructure src/Curia.Application | grep -i start` and read every hit that executes during start. Add the ones the lists above miss to the table. Do not trust this plan's list.
2. **The rows.** Each row sets one thing wrong and everything else right:
   - origin absent, origin non-canonical, origin carrying userinfo
   - Development with a public origin
   - an enrolment setting of `Open`
   - the connection string absent, and unreachable (fault)
   - the issuer key absent, and `this is not a PEM`
   - `Curia:Issuer` set (R11.109's refusal)
   - the lifecycle opt-in set
   - bad floors, bad dedupe thresholds
   - the embedding directory absent, and a file altered
   - `db/0007`, `db/0010` and `db/0011` each not applied (a throwaway database with the migration omitted)
   - the search index unusable
3. **Per row, answer five questions:**
   - Is it a refusal (operator's mistake, fixed by a setting) or a fault?
   - Does the message quote anything supplied? The key row is the one to read: does `IssuerSigningKey.FromPem` put key bytes or a parse error with bytes in its exception?
   - Does a hosted-service throw reach `Main` as the original type, or wrapped in `AggregateException` or `OptionsValidationException`?
   - Does a hosted service that has already begun listening leave a listener or an event row behind? DEV G85's live run found none for the guard; re-measure for the migration checks.
   - What does the .NET generic host do with an exception from `StartAsync`: does it log it at Critical through the logger first? That would put the stack in the log twice.
4. **Platform.** Measure the exit code on this macOS. Linux is not measurable here; say so rather than infer it.
5. **Stop rule.** If the key row's exception carries any key byte, or a message anywhere quotes a connection string's password, stop and report: a refusal's one line must be composed by the site, never taken from `e.Message` of a library exception. If a row that is a fault today is only distinguishable from a refusal by parsing its message, stop and ask rather than guess the classification.

Task 0 amendment practice: record the table in the plan's "Amended" section before any red probe is written.

## Design rulings

**Ruling 1: a refusal is a type.** Add `StartRefusedException` (sealed, in `Curia.Api`, derived from `InvalidOperationException` so nothing that catches the old type changes). Its message is the site's own composed words and nothing else. It carries no inner exception, so nothing library-composed rides along. Every start refusal in the enumeration throws it. Faults (a database that cannot be reached, a file that cannot be read) are not refusals and stay as they are, unhandled, with their stack. A fault's message may quote a host or a path, and a clean one-line form for it would invite a reader to treat "could not reach the database" as the operator's mistake.

**Ruling 2: one handler, in `Main`, for that type only.** `Main` wraps `Build` and `Run` in one `try` and catches `StartRefusedException`. It writes exactly one line to standard error, `curia-forum: start refused: <words>`, and returns exit code **78**. 78 is `EX_CONFIG`, the sysexits code for "configuration error"; it is a single byte so it survives on every platform and is not shared with a signal (134 is SIGABRT, -6 is the same abort). The line quotes nothing supplied: the sites already quote only a key name, a canonical form or an allowed set (R11.109, R11.128), and Task 0 holds this for every site.

**Ruling 3: the stack trace does not go to a log.** A refusal's cause is the words; the frames of a refusal point at the throw site and add the build machine's absolute paths (item 400 (b)). A fault's stack still goes wherever the host sends it. The refusal is not logged through `ILogger` at all: the logger may not be built when the refusal is thrown from `Build`, and a second copy in the journal adds nothing. Task 0 question 3 decides whether the host logs it at Critical before it reaches `Main`; if it does, the plan suppresses that copy (a test names how) and does not add a second.

**Ruling 4: systemd.** Add `RestartPreventExitStatus=78` to `curia-forum.service` so a refusal is not restarted, and rewrite the unit's comment (lines 5-6): a refusal now stops after one try and a fault is still bounded by `StartLimitBurst`. Keep `LimitCORE=0` and its comment: a fault can still abort. `systemd-analyze verify` must still exit 0. The owner applies unit changes to a host; this stage only edits the file.

**Ruling 5: the runbook** (`docs/runbooks/hosted-instance.md:92-94`) replaces "does not print a tidy error and stop ... 134" with: a refused start prints one line beginning `curia-forum: start refused:` and exits 78; a start that fails with a stack trace is a fault (the database, a file) and is not this. The runbook's quoted phrases remain read by DPK9 against the source.

**Ruling 6: a fence against a new bare throw.** An IL or source fence (the shape of `HostingGuardFenceTests`) fails the build when a start site throws any type other than `StartRefusedException`. Every exception is a reasoned row. This is the part that cannot rot: item 393's own text says "the same shape is every other start refusal", and a new start check will copy the nearest one.

**Requirement text** (proposed, errata G99, `R11.130`, continuing R11 after R11.129):

> **R11.130** A start the Forum refuses for the operator's configuration, its origin, its hosting environment, its enrolment setting, a key, a connection string or a migration not applied, SHALL end the process with one line on standard error, beginning `curia-forum: start refused:`, composed by the refusing site from words that quote nothing the operator supplied, and the exit code 78, and SHALL print no stack trace. A start that fails for any other cause is a fault, SHALL NOT be worded as a refusal, and keeps its exception. The line is the site's own words and never a library exception's message, because a library composes its message from what it was given.

The wire, the log and every served byte are unchanged.

## Tasks

Each is red first. Start refusals need a real process (DEV4b's reason: `WebApplicationFactory` builds every host in Development and in-process).

1. **Plan: Task 0.** Run the table above and record it. No tracked change; stop rule applies.
2. **Probes first, red on the base** (new `StartRefusalTests`, Api, one real process each, Release):
   - SR1: every enumerated refusal row exits 78 with exactly one stderr line beginning the published prefix and no `   at ` frame.
   - SR2: every fault row (dead database, a model file altered) exits with something other than 78 and still carries its exception, so a fault is never worded as a refusal.
   - SR3: the one line of every refusal row quotes nothing supplied (a secret-shaped value in the origin userinfo, the enrolment value, the key text, and a connection string with a distinct password sentinel; the sentinel appears in no output).
   - SR4: a refusal thrown from a hosted service's `StartAsync` (a `db/0011`-less database) is the same line and code as one thrown by `Build`. Task 0 question 3 decides whether this needs an unwrapping step; the probe is the proof.
   - SR5: no refusal leaves a listener (a TCP connect to the configured loopback port fails) or an event row.
   - SR6: the fence of Ruling 6, both directions: a bare `InvalidOperationException` in a start site goes red; a reasoned exception row does not.
   - SR7 (`DeploymentDocsTests`): the unit holds `RestartPreventExitStatus=78` and the runbook states the prefix and the code, read against the source's constant.
3. **Implement.** `StartRefusedException` and its single catch in `Main`. Convert each enumerated site to throw it. Edit the unit and the runbook. Nothing else changes.
4. **Move the existing probes, each by its own reason.**
   - DEV4b, DEV5 and DEV10 read the guard's words in combined output. They still hold, and now should also assert exit 78 and no frame, which makes them stronger. DEV10's claim, "the guard's failure and R11.109's are the same exception type thrown by one factory", is rewritten to say both are `StartRefusedException`; item 393's own text points at DEV10 as the probe that holds "one site" and expects it to move.
   - ENR7: Task 0 says how it observes. If it reads exception text from a process, it gains the exit code; if it uses `Build` in-process, it asserts the exception type.
   - A probe that fails for a reason other than its own is not edited to pass; stop and report it.
5. **Falsification rows** (`FSR1...`, each patch made from a kept copy and restored by plain copy so the mtime moves; never `git checkout`):
   - FSR1: delete `Main`'s catch. SR1 must go red.
   - FSR2: catch `InvalidOperationException` and not the typed one. SR2 must go red (a fault worded as a refusal).
   - FSR3: have the origin site rethrow with `e.Message` of a library exception. SR3 must go red.
   - FSR4: restore a bare throw in one start check. SR6 must go red.
   - FSR5: return exit 1 instead of 78. SR1 and SR7 must go red.
   - FSR6: delete `RestartPreventExitStatus`. SR7 must go red.
   - FSR7: print the stack beside the line. SR1 must go red.
   Any row that survives is recorded, and a probe that would have caught it is added or the survivor is explained.
6. **Live run** (LSR1 to LSR8). It is a real Forum under the published unit shape on this machine, not systemd, which is not here:
   - a clean start still starts and serves `/health`
   - each class of refusal prints its line and exits 78
   - a fault exits non-zero with its stack
   - the nginx recipe is untouched and not re-run
   - run `curia-forum` under `systemd-analyze verify` only. Say plainly that no unit was started and that Linux's exit code is read from the `sysexits` convention and not measured.
7. **Cold read** of the new words with three fresh readers (Sonnet, as the memory rule says), given only the one stderr line and the runbook page, asked: what is wrong, what do you change, is the Forum restarting by itself? Pass is 3 of 3 on all three questions. A miss amends the words and re-runs, as G83 did (round 1 was 0 of 3, round 2 was 3 of 3).
8. **Docs.** The G99 errata entry (location, how it surfaced, argument, `R11.130`, Status with the falsification, live and cold-read results and what was not run); `README.md` and `CLAUDE.md` current for the PR; the register patch (below); `IMPLEMENTATION_PLAN.md` "Current work" for the next stage.

## Register patch (held as `impl-plan-start.md`)

- **Item 393:** closed in place for the refusal class, naming G99; keep its history, add the Task 0 table, say a fault is not a refusal and stays a stack.
- **Items 399 (c) and 400 (b):** gain a cross-reference. Item 400 (b), the PDB paths in a stack, no longer matters for a refusal and still matters for a fault.
- **Item 422** (leads): a core of a faulting process still holds the environment, which is why `LimitCORE=0` stays; the fault class has no clean form and is a deliberate non-decision; a refusal quoted into a CI log by `systemctl status`; the `ReadIndexStartCheck`, embedding and any site Task 0 added.
- **Trap 326:** "a refusal reads as a fault, and a fault as a refusal, because both reach the operator as the same exception type": the probes are SR1 and SR2 together, and neither alone carries the information.
- **First free after:** `D127, G100, R6.76, R7.38, R10.106, R11.131, EventId 7038, item 423, trap 327`. Re-grep first.

## Gates

- `python3 tools/preflight/preflight.py`
- `python3 tools/ci/api-legs.py check`. The api-legs gate was unavailable before (#161 unmerged); if it still is, say so, and name `StartRefusalTests` as placed in no leg.
- `dotnet build Curia.sln` in Debug, then `dotnet test tests/Curia.Architecture.Tests --no-build --configuration Debug`, then the same in Release (CS-7 is configuration-dependent).
- `StartRefusalTests`, `HostingGuardTests`, `EnrolmentGateTests`, `DeploymentDocsTests` and the touched fence tests.
- The Api suite run once with `CURIA_EMBEDDING_MODEL_DIR` unset: a refusal for a missing model directory is now a refusal, and the CI Api job has no directory.
- `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.
- Clean up leftover `curia_e2e_*` databases after the run.

## Out of scope

- A clean form for faults.
- Retention of refusals in a log, and any alert unit (the owner supplies it).
- Linux's exit-code measurement.
- The `Host` and `AllowedHosts` refusals, which are request-time and not start-time.
- Item 400 (b)'s PDB paths for faults.
- Any `db/`, `.github/`, wire, `conformance/` or `rust/` change.

## Non-properties (to state in G99)

(a) 78 is a convention and nothing enforces it, so a wrapper script can still collapse it. (b) A refusal that is raised before `Main` runs, such as a missing runtime or a bad `DOTNET_` variable, is the host's and prints the host's words. (c) The line is only as clean as the site's words: the fence holds the type, and SR3 holds the sentinels it tests, not every value an operator could supply. (d) A fault that looks like a refusal to an operator, such as a wrong password reaching a dead database, stays a stack, which is the cost of Ruling 1. (e) The unit change holds only on a host the owner applies it to.

## Controller's gate (2026-12-04)

Accepted. Task 8 writes no `IMPLEMENTATION_PLAN.md`; the register text goes to the held patch `impl-plan-start.md`, applied after `impl-plan-size.md`. The architect's unchecked list (the embedding and read-index start refusals, `IssuerSigningKey.FromPem`'s text, whether the host wraps a hosted service's `StartAsync` exception, ENR7's observation, `DeploymentDocsTests`) is Task 0's to measure before any design ruling is built on it.


## Amendment 1 (2026-12-04, from Task 0)

Task 0 ran 38 rows on macOS with a Release process. No stop rule fired. Six premises of the plan were wrong, and the rulings below replace them. Rulings 1 to 6 replace plan Rulings 1, 2, 3 and 6 where they differ. Where this amendment is silent, the plan stands.

**Corrections to the plan's text**
- `DeploymentDocsTests` is in `tests/Curia.Architecture.Tests`, not the Api project. SR7 goes there, beside DPK9 and DPK10, which read the runbook and the unit and start nothing.
- Of the seven `Program.cs` throws, only the following are start sites: the origin, the guard, the enrolment setting, the lifecycle gate and the embedding directory at `Build`, and the connection string, which fires in a hosted service's `StartAsync`.
- Lines 67 (dedupe), 243 (floors) and 356 (issuer key) are lazy singletons and request-time faults today. The Forum starts and `/health` is 200.
- A missing `db/0009` starts and logs EventId 7020 at Error.
- Every refusal and every fault exits -6 (SIGABRT, 134 in a shell). The exit code separates nothing today, and no probe asserts it.

**Rulings**

1. **Resolve the issuer key, the floors and the dedupe thresholds eagerly, so a bad one refuses the start.** This decides finding 1 for "resolve", not for "drop `a key` from R11.130".
   - *Why:* a hosted Forum with no usable key is a Forum that answers 500 at the first token request. Failing the start is what the key's own comment at `Program.cs:350` already argues ("an intermittent outage waiting for its first restart").
   - *Where:* `Build` resolves all three after the embedding check at `Program.cs:437`, because the dedupe row is keyed by the served model id.
   - *Key wording:* `IssuerSigningKey.FromPem` is wrapped. The site catches the library exception and throws `StartRefusedException` with its own words (the key setting's name, "is not a PEM-encoded ECDSA P-256 private key"). It has no inner exception and no library text, although Task 0 found no key byte in any of four variants. Never take `e.Message`.
   - *Floors wording:* the floors site composes its words from the closed set of surfaces (`rest-search`, `mcp-search`) and floors (`V0` to `V2`). It does not echo a configured surface name, which `error.Detail` carries (`surface=nonsense`).
   - *Cost:* a fixture that never configured a key or a valid threshold now fails to start. Task 3 runs the whole Api suite once to find them, as G85 found six fixtures by one whole run and not by grep.
2. **A refusal is `StartRefusedException`; a fault is not.**
   - Every start site that is a refusal throws it.
   - `SearchIndexStartCheck` branches on `error.Type` and nothing else. `curia/search-index/not-applied` is a refusal. `curia/store/unavailable` is a fault and stays a bare exception with its stack.
   - `EmbeddingReconcileService:61` has the same shape and gets the same branch (not run in Task 0; it needs an indexed log and a store fault after the checks, so SR9 builds one).
   - The embedded-resource throws in `EmbeddingManifest` are build defects, not operator mistakes, and stay faults.
3. **The double print is removed at its source.** The host logs a hosted-service refusal at Critical on stdout ("Hosting failed to start", with the full stack) before it reaches `Main`. `Main`'s catch alone cannot remove that copy.
   - `Build` filters the one log category `Microsoft.Extensions.Hosting.Internal.Host` to `LogLevel.None`.
   - A fault's stack is not lost. It still prints through the unhandled exception on stderr. The Critical log was only a duplicate.
   - The refusal's own words reach the operator on stderr, and a check's own Error line (7014, 7018, 7026 and so on) stays: it holds words and no frames.
   - Hosted services start in sequence and abort on the first failure, so one refusal is reported at a time. State that in G99. Do not promise a list.
4. **A missing `db/0011` is worded as `db/0011`.** `EventsSeqWritableCheck`'s column test includes `moderated_author_md5`, a `db/0011` column. Move that column's test to `PostureStartCheck` (where it belongs and where the `db/0011` words already are). `EventsSeqWritableCheck` tests only the `db/0007` columns. SR8 renders three databases, each omitting one of `db/0007`, `db/0010` and `db/0011` (as `render/` already does), and each must name its own migration and no other.
5. **A missing `db/0009` stays a start.** It logs 7020 at Error and fails readiness R11 (R11.117, R12.20). That is a designed degradation and R11.130 does not reach it. Say so in G99's non-properties, so a reader does not find the one start that is not refused and call it a gap.
6. **The line quotes no secret, and no longer promises it quotes nothing supplied.** Task 0 shows the origin refusals echo the supplied origin (`The value was "HTTP://127.0.0.1:p/"`) and the Development refusal quotes it.
   - The grammar guarantees no user part only after a successful parse. R11.109's non-canonical branch quotes a value that did not parse.
   - That branch quotes the value only when it contains none of `@`, `?` and `#`. Otherwise it omits the value and names the form. DEV4b's `FilledOrMissing` reads the quoted guard origin, which is unchanged, because the guard runs after a successful parse.
   - SR3 holds the sentinel rows (userinfo, a query, a fragment, a path).
   - If the Development refusal ever quotes a value that did not parse, the same omission applies. Task 0 says it does not today.
7. **Exit codes.** A refusal exits 78. A fault keeps the unhandled-exception exit (-6, 134 in a shell), and G99 says plainly that a fault is the abort it was. The unit sets `RestartPreventExitStatus=78` and keeps `StartLimitBurst` and `LimitCORE=0`, because a fault still aborts and a core still holds the environment. The runbook states both exits.

**Revised R11.130** (replaces the plan's text; still continues R11 after R11.129):

> **R11.130** A start the Forum refuses for the operator's configuration, its origin, its hosting environment, its enrolment setting, the issuer key, the retrieval floors or dedupe thresholds, a connection string or a migration not applied, SHALL end the process with one line on standard error, beginning `curia-forum: start refused:`, and the exit code 78, and SHALL print no stack trace on either standard stream. The line is composed by the refusing site and SHALL NOT carry a key, a connection string, a variable's value or any text of a library exception. A value the operator supplied appears in it only where the grammar already refuses it any user part, query or fragment, and never otherwise. A start that fails for any other cause is a fault, SHALL NOT be worded as a refusal, and keeps its exception. A migration not applied is named by its own number and no other. The Forum that is missing `db/0009` starts and says so (R11.117). The issuer key, the floors and the dedupe thresholds are resolved at start, so a Forum that cannot sign a token or serve a search does not start.

**Probe and falsification changes**
- **SR1:** the enumerated refusals now include the issuer key (absent, not a PEM, truncated, valid armour with garbage body), bad floors and bad dedupe thresholds. Each exits 78, with one stderr line, no `   at ` frame in either stream, and the Critical `Hosting failed to start` absent from stdout.
- **SR2:** the fault rows are the unreachable database (`curia/store/unavailable`), one of the checks' faults and, if reachable, a model file that cannot be read. Each exits -6 and keeps its stack.
- **SR3:** the sentinel rows are a password in a connection string, a key body line, userinfo, and a query, fragment and path on the origin. None appears in any output, and the origin refusal omits the value for a query or fragment row.
- **SR4:** a refusal thrown from `StartAsync` (a missing `db/0010`, then the missing connection string) matches a `Build`-time one in line, exit and absence of frames. This is where Ruling 3 is held.
- **SR8** (new): the three omitted-migration databases each name their own migration. **SR9** (new): the `EmbeddingReconcileService` branch, refusal against fault by type.
- **SR10** (new): a missing `db/0009` starts, `/health` is 200, EventId 7020 is logged, and R11.130 is not claimed. This holds the non-refusal as designed.
- **SR7** is moved to `Curia.Architecture.Tests` and also reads the runbook's two exits against the source's constants.
- **DEV4b** keeps its rows and now asserts the exit code (78 for the refused rows, and not 78 for the rows that fail later for their own reasons). **DEV5, DEV10 and ENR7** are in-process and unchanged except that DEV10 and ENR7 may see the new type name in `Chain`; they stay green or are moved by that reason alone, as Task 0 found.
- **FSR8** (new): remove the key's eager resolve. SR1's key rows must go red (the Forum starts).
- **FSR9:** remove the log filter. SR1 and SR4 must go red (the stdout stack returns).
- **FSR10:** put the `db/0011` column test back in `EventsSeqWritableCheck`. SR8 must go red.
- **FSR11:** let the origin refusal quote a query-bearing value. SR3 must go red.
- **FSR12:** `SearchIndexStartCheck` branches by message text instead of `error.Type`. SR2 and SR9 must go red.
- FSR1 to FSR7 stand, and FSR3's patch is now the key site's `e.Message`.
- Any row that survives is recorded with its reason, and a probe is added if one would have caught it.

**Not decided here, and not settled by reading:** whether the eager dedupe resolve changes which fixtures start. Task 3's whole Api run answers that, and a fixture it breaks is moved for its own reason, not edited to pass.

## Amendment 2 (2026-12-04, from the live run)

The live run found an origin refused for carrying a path quoted whole (`.../PATHSECRET`), as Amendment 1's Ruling 6 allowed. Ruled by the architect: a path carries a secret as readily as a query does, so omit it too.
- Ruling 6 now reads: that branch quotes the value only when, after the scheme's `://`, it contains none of `@`, `?`, `#` and `/`; otherwise it omits the value and names the form. A single trailing `/` is covered too.
- R11.130: "...any user part, query or fragment, and never otherwise" becomes "...any user part, path, query or fragment, and never otherwise".
- SR3 adds `https://forum.example/PATHSECRET`, `https://forum.example/a/PATHSECRET` and `https://forum.example/` (the sentinel in neither stream, the form named, exit 78), plus one accepting-side row with a clean origin, so the omission cannot pass by omitting everything.
- FSR11b restores the quote for a path-bearing value: SR3's path rows go red, the clean row stays green. The Development guard quotes only a parsed origin and is unmoved.

## As run

Built 2026-12-04 on branch `a-refused-start-says-so` (PR #<pr>), Amendments 1 and 2 governing; records under `.superpowers/sdd/2026-12-04-a-refused-start-says-so/`, register text held in `impl-plan-start.md`.
- **Task 0** (38 rows, real Release process, macOS) found three wrong premises: the issuer key, floors and dedupe thresholds were not start refusals; the host logged a hosted service's refusal twice; `db/0011` was worded as `db/0007`.
- **Amendments:** 1 resolved those three at start, told refusal from fault by type, filtered the host's duplicate and chose exit 78; 2 omits a path-bearing origin from the refusal (the live run's finding).
- **Deviation:** an `AppDomain.UnhandledException` handler, not a catch in `Main`, because a catch made `WebApplicationFactory` swallow refusals.
- **Built:** `StartRefusedException`, `Program.cs`, the start checks, the unit's `RestartPreventExitStatus=78`, the runbook, errata G99 (R11.130), CLAUDE.md and README. `curia-mcp` stays 0.13.1.
- **Probes** SR1 to SR10 red first; without the model directory (CI) rows past the embedder assert the shape only and SR8 and SR10 return early. Falsification FSR1 to FSR12 and FSR11b: 13 of 13 killed.
- **Whole Api run:** 2,229 of 2,231 (ORG2 moved and fixed; a pty flake that passes alone).
- **Live run:** 45 PASS; not run: `systemd-analyze`, the wrong-password fault, nginx, Linux. **Cold read:** 3 of 3.
- **Not run:** `preflight.py`, the Debug Api suite. No `.github/`, `db/`, wire or approval-record change; the guard is not lifted.
