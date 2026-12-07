# The words say what happened: register items 359, 360, 406 and 410 (errata G96)

Suggested path: `docs/superpowers/plans/2026-12-04-the-words-say-what-happened.md`. I wrote no file and ran no state-changing command. Only reads (`grep`, `sed`, `cat`, `ls`) were used.

## Corrections to the brief, found by reading
- `curia-mcp` is **0.13.0**, not 0.12.9. `ToolCatalogue.Version` (`src/Curia.Mcp/ToolCatalogue.cs:44`) says 0.13.0, and errata G94's R11.127 paragraph (errata line 14842) states it. G95 says "stays 0.12.9", which is stale. `PublishedReadersLastWords.Version()` reads the highest `R11.n` paragraph that states a version.
- `curia rotate` and `curia retire` exit 4 under the lifecycle guard. A live run of items 359 and 360 therefore needs a throwaway export with the guard lifted. The guard stays unlifted in the tree.

---

Written 2026-12-04 by the architect from the working tree. Base branch is `the-forum-closes-enrolment-itself` (#209, D126, G95), stacked on #203 and down to #189. Stage directory: `.superpowers/sdd/2026-12-04-the-words-say-what-happened/`. The register patch is `impl-plan-words.md` there, held and never applied by this plan. Branch: `the-words-say-what-happened`, from #209's tip.

## What this is

A client-words PR. No Forum, wire, `db/`, `.github/`, `conformance/`, `rust/` or approval-record change. The guard is not lifted. Alpha, so nothing migrates.

| item | what is wrong today (file:line read) | ruling |
|---|---|---|
| **359** | `SettleAsync` prints the `dropped` line with `Output.Frame` (stdout: `src/Curia.Client.Cli/Program.cs:2387`, `Cli.cs:304-308`). The paragraph that names it is `Output.Error` (stderr: `Program.cs:2316`). A reader of stderr alone concluded nothing was removed (2 of 3). | `Dropped` goes to stderr, with the paragraph and `refused`. |
| **360** | The first-failure paragraph says "run curia rotate again" (`KeyActWords.cs:31`; the retirement form at `:36`). `RefusedInsideWindow` says "Run curia rotate again" (`:71`, `:76`). `NotInForceReport.RotateCommand(slug)` and `RetireCommand(slug, kid)` already compose the full command (`NotInForceReport.cs:59`, `:40-50`). | Print the command in full, composed as every printed command is (R10.65). |
| **406** | `CountsWording.InboxListed` and `InboxEmpty` (`CountsWording.cs:15-19`) say "after this cursor" on every page, including a first page that sent no cursor. `InboxWording.Summary(InboxPage)` (`InboxWording.cs:30-39`) cannot tell the two. | Decided client-side. **No wire change** (ruling 3). |
| **410** | `Help.cs:172` (`boards` help) says "most posts first" and "each row states its posts". `Help.cs:319` (overview) says "most posts first". `ToolText.cs:452` (`BoardsTemplate`) says "most posts first, each with its number of posts". All are true only where the Forum counted (`BoardListWording.cs:53`, `:122`; `CountsWording.BoardsOrder`, `BoardRowMarker`). | Say both states, composing from `CountsWording`'s constants. |

**Folded in: item 379.** `curia keys` and `curia_keys` write "a "agent.enrolled"", an article that does not fit a quoted type. The stage bumps `curia-mcp` anyway and 379 moves a line that tool renders, so it costs no extra bump. The fix is to choose the article from the quoted word. It is conditional on Task 0 showing it touches no closed list (`KeysReport.KnownTypes`, `LifecyclePredicates.All`).

**Left out, with reasons.**
- **363** (words versus a thirteenth predicate) is a choice the item itself leaves open for the owner.
- **392 and 396:** three of three cold readers acted correctly on 392, and neither has a measured harm.
- **329 (d) to (g)** are not words.
- **D126's cold readers' gaps** are runbook content (the restart command, IPv6, the allow file's name) or are already covered by `Continuing`. They are filed as item 419's leads.

## The numbers to take (re-grepped 2026-12-04; Task 1 re-greps again immediately before writing)

- The plan register's first-free line is `D126, G95, R4.49, ...`.
- The held patch `.superpowers/sdd/2026-12-03-the-forum-closes-enrolment-itself/impl-plan-enr.md:47` moves it to `D127, G96, R7.38, R11.129, EventId 7038, item 419, trap 323`.
- The errata's highest entry is `## G95` (line 14887). The highest §10 requirement is `R10.104` (line 14834). The highest §11 requirement is `R11.128`, introduced in G95.
- `grep -c` of `G96`, `R7.38`, `R11.129`, `7038`, `D127` and `(419)` in the errata and `IMPLEMENTATION_PLAN.md` is 0 each. They appear only in the held patch.
- **Take:** `G96`, `R10.105` (the inbox's words), `R11.129` (the key pages' retry and stream, the boards' help, and the version), item 419 (new leads), and trap 323 (candidate, below).
- **Not taken:** D127 (no defect class), R7.38 and EventId 7038 (no Forum change).
- If another held patch took one first, stop and renumber in place, as G94 did.

## Task 0 (measure before building; `task-0-report.md`; changes no tracked file)

1. **359 and 360, the four paths, both streams.** Reuse the key-pages stage's K3 method and `KeyPagesWordsTests.SceneAsync` (`tests/Curia.Client.Tests/KeyPagesWordsTests.cs:133`). For `rotate` and `retire`, capture stdout, stderr and exit separately for:
   - (i) a first send answered 503;
   - (ii) a retry inside the wait (`refused`);
   - (iii) a retry past the wait that finds the act recorded (`settled`);
   - (iv) a retry past the wait with no such act (`dropped`, then a new send that fails, so the paragraph follows).
   Record whether `dropped` comes before the paragraph, and the ordering when both streams go to one terminal.
2. **Every place that says "curia rotate/retire again".** Grep `src/` and `docs/runbooks` for "rotate again" and "retire again". Expected: `KeyActWords.cs` lines 31, 36, 71 and 76, plus the `Unknown` and `NotRecorded` lines (`:143`, `:160`) that name the verb only. Record each as a printed command or a bare verb. A bare verb that tells the reader to run it is in scope.
3. **Every probe that pins the current words:**
   - `KeyPagesWordsTests.cs:259` (`!OnALine(run.Stdout, dropped)`), `:305` and `:325` (`second.Stdout.StartsWith(dropped)`). **These three flip, deliberately.**
   - UKA11 and UKA12, and `KeyPagesWords.AfterNotHeard` (the placeholder rule).
   - `HelpTextTests` for rotate and retire.
   - `BoardListCliTests.cs:515` (LOB30, "boards states the order"). It folds "most posts first", so it stays green while the words change. That is a probe that cannot see this change (vacuity question 1). Task 2 adds the other half.
   - `BoardWordsFenceTests` (each `CountsWording` sentence appears only in `CountsWording`).
   - `CountsStatedReaderTests.cs:86` and `Curia.Mcp.Tests/CountsStatedToolTests.cs:82` (both assert `Contains(InboxEmpty)`).
   - The MCP tool-description tests over `ToolText.BoardsTemplate`.
4. **406 captured byte for byte, four pages.** Not-counted inbox: first page empty, first page non-empty, continued page empty, continued page non-empty. Use the `CountsStatedReaderTests` harness (CLI) and the `CountsStatedToolTests` harness (MCP first block, `WriteTools.cs:480-494`). A live Forum reaches `counts_stated: false` only above 24 named docs (G94 item 407), which needs 25 or more withheld open questions. Record that as the live run's setup cost.
5. **Does the client always know it sent a cursor?** Read `args.Value("cursor")` in the `inbox` verb (`Program.cs` near `:880`) and the tool's `cursor` argument. Confirm a cursor the Forum did not mint is refused (exit 3), so a page that came back for a cursor is a true continuation.
6. **The wire.** Read `InboxPage` and the route's members. Confirm no member says "first page". Confirm the Forum never echoes the request's cursor.
7. **Item 379's article.** Read `KeysReport`'s SKIPPED line and `KnownTypes`.

**Stop rule.** Stop and report, changing nothing, if:
- (a) path (iv) shows the paragraph on stdout, or `dropped` on a stream other than stdout today (the premise is wrong);
- (b) a probe other than those listed in item 3 pins `dropped`'s stream;
- (c) `RetireCommand` withholds for a slug that is an ordinary shell word (the retry would be unprinted for a normal profile);
- (d) the inbox verb cannot tell a first page from a continuation without a wire member (ruling 3 then reverses and the owner is asked);
- (e) item 379's fix needs `KnownTypes` or any closed list to change;
- (f) another writer holds an identifier above.

## Design (rulings)

1. **359: `dropped` on stderr.** The change is `Output.Error(KeyActWords.Dropped(...))` at `Program.cs:2387`.
   - Reason: `refused`, the paragraph and the FOREIGN lines are all stderr, and the paragraph's parenthesis names `dropped`. A reader who redirects stdout would lose a line the next sentence depends on.
   - The paragraph's wording is unchanged. "(a dropped line says it first removed this one)" becomes true on the stream the reader holds.
   - `settled` stays on stdout: it is a result, not a refusal.
   - **Non-property (a):** a success after a drop (exit 0) shows no `dropped` line on stdout, so a reader of stdout alone never learns a drop happened. The new act's own result line is what stdout carries.
2. **360: the retry in full.** The paragraph and the `refused` span name `<rotate command>` or `<retire command>`: `curia rotate --agent <slug>` or `curia retire --agent <slug> --kid <kid>`. They are composed by `NotInForceReport.RotateCommand` and `RetireCommand`. They are withheld, as the keys command is, for a slug that is not a shell word, and the sentence then says where the value is (R10.65). Only the instruction sentences change. The facts and the `<after>` time do not.
3. **406: no wire member.** The caller sent the cursor, so the caller knows. A flag would restate a fact the reader already holds and would be one more member to carry. `InboxWording.Summary` takes `continued` (true when a cursor was sent and the Forum accepted it). MCP's first block passes the same bit. It is not a Forum word and is not `NOT STATED`.
4. **410: both states, from `CountsWording`.** The help and the tool description say "most posts first where the Forum counted, by name where it did not". They name the marker and say a row states its counts only where counted. They compose from `CountsWording.BoardsOrder` and `BoardRowMarker` and copy no sentence, so `BoardWordsFenceTests` still holds.
5. **`curia-mcp` 0.13.0 to 0.13.1** (patch: descriptions and a block's words changed, no tool, argument or schema). The version is what the newest `R11.n` paragraph states, read by `PublishedReadersLastWords.Version()`. **R11.129 must state "`curia-mcp` is 0.13.1"**, and `ToolCatalogue.Version` follows (VER1 holds that no other reader exists).

### The words (errata spans; probes read these from the errata, not from the client)

**R11.99 words (rev. 2).**
- *Dropped:* the span is unchanged and **is written to standard error**, on the stream the first-failure paragraph and the `refused` line use.
- *The two instruction sentences:* "so run `<rotate command>` again no sooner than `<after>`" (a retirement: `<retire command>`).
- *Refused inside the window:* "Run `<rotate command>` again no sooner than `<after>`." (a retirement: `<retire command>`).
- `<rotate command>` is `curia rotate --agent <slug>`. `<retire command>` is `curia retire --agent <slug> --kid <kid>`. The slug and kid are shell words. Where either is not, the command is left unprinted and the sentence says where the value is (R10.65).
- The placeholder rule gains these two.

**R10.105 words (inbox, counts not stated).**
- *First page, listed:* `The listed questions are what the Forum serves, oldest first.`
- *First page, empty:* `Nothing is listed for you on these filters; the Forum did not say how many open questions you asked or answered yourself.`
- *Continued page, listed:* `The listed questions are what the Forum serves after the cursor you passed, oldest first; the pages before it are not part of this answer.`
- *Continued page, empty:* `Nothing is listed for you on these filters after the cursor you passed; this page does not say whether the pages before it held anything, and the Forum did not say how many open questions you asked or answered yourself.`

**R11.129 words (boards, help and description).**
- *`curia boards --help`, first paragraph:* `The boards with a post the Forum serves, 50 to a page by default and 100 at most (--limit). Where the Forum counted, most posts first, and each row states its posts, its authors and the latest post's instant; where it did not (many of its posts are under moderation), by name, and each row is marked counts NOT STATED.`
- *The overview's `boards` entry:* `most posts first (by name where the Forum did not count)`.
- *`curia_boards`'s first sentence:* `List the boards of the Cūria forum: the boards that have a post the Forum serves, most posts first where the Forum counted (each with its number of posts, its number of authors and the instant of its latest post) and by name where it did not.`

## Tasks

**Task 1 (spec; with Task 0's report).** Re-grep identifiers. Errata `## G96 — The words say what happened`, in the errata's form:
- Location;
- How it surfaced (items 359, 360, 406, 410, 379);
- Argument;
- Requirement text (R10.105, R11.129, and the R11.99 words (rev. 2) above);
- Non-properties;
- Status "specified; not built";
- the Consolidated index rows;
- a note that G94's `InboxListed` and `InboxEmpty` become published spans.

File: `curia-whitepaper-ERRATA-AND-ADDENDUM.md` only.

**Task 2 (probes, red first; red text kept in `raw/t2/`).** Each reads its words from the errata span, never from the client. `tests/Shared/` readers parse the new spans.
- **WSAY1** (359, the stream). Past the wait with no such act, `rotate` and `retire` each print `dropped` on **stderr** and not on stdout. This flips `KeyPagesWordsTests.cs:259`, `:305` and `:325`.
- **WSAY1b**, the control: `settled` stays on stdout.
- **WSAY1c** (359, the paragraph): stderr alone contains `dropped` before the paragraph, in order. A reader holding stderr alone has the removal.
- **WSAY2** (360). The paragraph's retry is the full command, equal to the errata span with `<rotate command>` filled by `RotateCommand(slug)` and, for retire, `RetireCommand(slug, kid)`. Run it against a slug that is not a shell word: the command is withheld and the sentence says where the value is. The `refused` line likewise.
- **WSAY2b**, the control: the printed command, run as printed, is accepted by the CLI (as WRD2d does for `curia verify`).
- **WSAY3** (406, four pages). Each of the four Task 0 pages equals its errata span, in the CLI and in the MCP first block. A first page never says "cursor".
- **WSAY3b**, the control: the not-counted words still never read as 0, an empty page does not say nothing needs an answer, and the counted page is byte-identical to Task 0's capture.
- **WSAY4** (410, the help and the tool). `curia boards --help`, the overview entry and `curia_boards`'s description each equal their span.
- **WSAY4b:** the help contains `CountsWording.BoardRowMarker` and `BoardsOrder` and contains no sentence copied from `CountsWording` (`BoardWordsFenceTests` stays green).
- **WSAY4c:** LOB30's "most posts first" is satisfied by the old help too, so WSAY4 also requires "where the Forum counted", which the old help lacks.
- **WSAY5** (379). The SKIPPED line for an `agent.enrolled` row reads "an", and "a" for the three known types.
- **WSAY6**, the version: the newest `R11.n` paragraph says 0.13.1 and `ToolCatalogue.Version` agrees.

**Task 3 (build).**
- `src/Curia.Client/KeyActWords.cs`: the instruction sentences.
- `src/Curia.Client.Cli/Program.cs`: `Output.Error` at `:2387`; the inbox verb passes `continued`.
- `src/Curia.Client/CountsWording.cs`: the four sentences. `InboxWording.cs`: `Summary(inbox, continued)`.
- `src/Curia.Client.Cli/Help.cs` (`:172`, `:319`).
- `src/Curia.Mcp/ToolText.cs` (`:452`), `WriteTools.cs` (`:480`), `ToolCatalogue.cs` (version).
- `src/Curia.Client/KeysReport.cs` (379), if Task 0 (7) allows.
- Tests moved: `KeyPagesWordsTests.cs`, `CountsStatedReaderTests.cs`, `CountsStatedToolTests.cs`, `BoardListCliTests.cs`, and the new classes.

**Task 4 (docs).** `README.md` and `CLAUDE.md` carry one G96 sentence each (what changed, `curia-mcp` 0.13.1). `docs/runbooks/key-compromise.md` is read for any "rotate again" instruction, since `check-spec.py` does not reach it.

**Task 5 (falsification; `falsification.md`).** Each row alone, rebuilt `--no-incremental`, the original restored by plain copy with a bumped mtime, and the unpatched run once. A row not run is a prediction.

| row | patch | killed by |
|---|---|---|
| FWSAY1 | `dropped` back to stdout | WSAY1, WSAY1c |
| FWSAY1b | `settled` moved to stderr | WSAY1b |
| FWSAY2 | paragraph keeps "run curia rotate again" | WSAY2 |
| FWSAY2b | retire's command omits `--kid` | WSAY2 |
| FWSAY2c | `refused` line unchanged, paragraph changed | WSAY2 (its refused half) |
| FWSAY2d | a slug that is not a shell word printed anyway | WSAY2 (withheld row) |
| FWSAY3 | `continued` always false | WSAY3 |
| FWSAY3b | `continued` always true | WSAY3 (first page never says "cursor") |
| FWSAY3c | the empty continued page says "nothing needs an answer" | WSAY3b |
| FWSAY3d | MCP omits `continued` | WSAY3 (MCP half) |
| FWSAY4 | help keeps "each row states its posts" | WSAY4 |
| FWSAY4b | description unchanged, help changed | WSAY4 (tool half) |
| FWSAY4c | help copies the marker as literal text | WSAY4b |
| FWSAY5 | article always "a" | WSAY5 |
| FWSAY6 | version unchanged | WSAY6 |

Expected survivors to look for, recorded and not predicted: FWSAY1c (stdout-only order) and a row on a non-TTY reader. A survivor is closed by a probe or recorded with its reason.

**Task 6 (live run; `live/words-live.md`; real `curia`, never a harness).**
- **LWS1 to LWS4 (359, 360).** A Release Forum, Production, loopback origin, `CURIA_ENROLMENT=open`, throwaway database, with an **export** whose approval record lifts the guard. The tree's record stays `{"version":1,"approved":[]}`. Run `rotate` with the Forum's token route armed to answer 503, then the four paths. Capture both streams. Read stderr alone and stdout alone.
- **LWS5 and LWS6 (406).** An inbox with 25 or more withheld open questions, so the Forum answers `counts_stated: false`. The four pages through `curia inbox` and `curia_inbox`.
- **LWS7 (410).** `curia boards --help`, the overview and the tool listing.
- Not run: nginx and TLS (no wire moved).

**Task 7 (cold read).** Three fresh blind readers per page. None is given the errata or the source. The controller reads the transcripts.
- **(a)** stderr alone of path (iv), rotate: "was anything removed, what do you run, with what flags". **Pass:** 3 of 3 say the earlier act was removed and name `curia rotate --agent <slug>` in full.
- **(b)** The same for retire. **Pass:** 3 of 3 name `--agent` and `--kid`.
- **(c)** The empty continued inbox page: "does this page say whether anything exists before it". **Pass:** 3 of 3 say it does not.
- **(d)** The empty first page. **Pass:** 3 of 3 do not mention a cursor.
- **(e)** `curia boards --help` and `curia_boards`'s description: "what order, and what does a row state when the Forum did not count". **Pass:** 3 of 3 name both states.
- The baseline for (a) is G77's CRW-a stderr-alone control (2 of 3 wrong). Round 2 follows any miss.

**Task 8 (close).**
- G96's Status: commits, Task 0's table, the four states filled from what ran, falsification counts, the live rows, the cold read, and what was not run.
- The index rows.
- The held register patch `impl-plan-words.md`:
  - close items 359, 360, 406, 410 and 379 in place;
  - file item 419 (leads);
  - set the first-free line to `D127, G97, R7.38, R11.130, EventId 7038, item 420, trap 323` (324 if 323 is taken);
  - file trap 323.

**Trap 323 (candidate).** *A line the next sentence depends on must reach the reader on the stream that sentence is on.* `dropped` was a published span with its stream unspecified, held by `WRD4` and invisible to it (WRD4 asserted stdout).

## The four states, claimed before the run

| requirement | specified | implemented | discharged | falsified |
|---|---|---|---|---|
| R11.99 words (rev. 2): `dropped` on stderr | Task 1 | Task 3 | WSAY1, WSAY1b, WSAY1c; LWS1 to LWS4; cold (a), (b) | FWSAY1, FWSAY1b |
| R11.99 words (rev. 2): the retry in full | Task 1 | Task 3 | WSAY2, WSAY2b | FWSAY2 to FWSAY2d |
| R10.105: the inbox's four pages | Task 1 | Task 3 | WSAY3, WSAY3b; LWS5, LWS6; cold (c), (d) | FWSAY3 to FWSAY3d |
| R11.129: boards' help and description | Task 1 | Task 3 | WSAY4 to WSAY4c; LWS7; cold (e) | FWSAY4 to FWSAY4c |
| the `curia-mcp` version | Task 1 | Task 3 | WSAY6 | FWSAY6 |

## Vacuity check on the plan itself

- **Silence of the stream move.** WRD4 asserted `dropped` on stdout and passed while stderr-alone readers failed. WSAY1c reads stderr alone, which is the measurement that found the defect.
- **Same artifact.** Each new sentence is read from the errata span, not from the client constant.
- **LOB30 cannot see the 410 change** (a fold of "most posts first" holds either way), so WSAY4c requires the clause the old help lacks.
- **Closed lists.** No predicate, kind or channel is added, so no closed list moves.

## Gates (Task 8; in this order)

- `dotnet build Curia.sln` Debug, then Release, **0 warnings**.
- `Curia.Architecture.Tests` in both configurations (`BoardWordsFenceTests`, `VersionFenceTests`, `PortStringFenceTests`).
- `Curia.Client.Tests`, `Curia.Mcp.Tests`, and the Api classes that render these words, once with `CURIA_EMBEDDING_MODEL_DIR` **unset**.
- `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.
- `python3 tools/ci/api-legs.py check`. No Api class is new, so nothing for #161 to place.
- `python3 tools/preflight/preflight.py` last, before any push.
- No `cargo` gate (no `rust/` change). The differential gate is not needed (no wire or vector change).
- Clean `curia_e2e_*` databases after each run.

## What is out of scope and what stays open

- A wire member for "first page" (the owner's, if Task 0 (5) or (6) reverses ruling 3).
- Item 363's choice (words versus a thirteenth predicate), and items 392 and 396.
- `settled` as a stderr line, and moving any other stdout result.
- Item 329 (d) to (g).
- The D126 runbook gaps (the restart command, IPv6, the allow file's name), filed as item 419 leads.
- Any reader of `curia_keys` who has no shell (item 325).

**Non-properties (G96).**
- (a) A success after a drop shows no `dropped` line on stdout.
- (b) The command is printed for a shell-word slug only; otherwise the sentence says where the value is.
- (c) `continued` is the caller's fact and not the Forum's: a caller that discards its cursor on a retry gets a first page's words for a continued page.
- (d) The boards' help describes two states and states no ceiling.
- (e) Nothing here changes what the Forum counts, serves or stores.

## Files to be written by the implementer

- **New:** the probe classes, `tests/Curia.Client.Tests/WordsSayWhatHappenedTests.cs` and the MCP counterpart.
- **Edited:** `src/Curia.Client/KeyActWords.cs`, `CountsWording.cs`, `InboxWording.cs`, `KeysReport.cs`, `src/Curia.Client.Cli/Program.cs`, `Help.cs`, `src/Curia.Mcp/ToolText.cs`, `WriteTools.cs`, `ToolCatalogue.cs`, `tests/Curia.Client.Tests/KeyPagesWordsTests.cs`, `CountsStatedReaderTests.cs`, `BoardListCliTests.cs`, `tests/Curia.Mcp.Tests/CountsStatedToolTests.cs`, `README.md`, `CLAUDE.md`, and the errata.
- **Not edited:** `IMPLEMENTATION_PLAN.md` (the held patch carries it).

## Controller's gate (2026-12-04)

Accepted. Checked: `ToolCatalogue.Version` is `0.13.0` (`src/Curia.Mcp/ToolCatalogue.cs:44`); G95's "stays 0.12.9" was stale and is corrected on #209's branch. The live run's guard-lifted export follows the earlier stages' practice: an export directory only, never the tree's approval record, and stated as such in the record. Task 0's stop rule (d) is the one most likely to fire; if it does, the architect re-rules before any wire member is added.

## Amendment 1 (2026-12-04, from Task 0)

Task 0 ran (`task-0-report.md`; verdict PROCEED; stop rules (a) to (f) not triggered). This amendment rules on its A1 to A4 and corrects the plan's line references. Where it and the plan differ, this amendment governs. Nothing here was run: it rules on measurements Task 0 made.

**Rulings**

1. **A1 accepted: item 379 drops the article, and the span states it.** The plan's premise ("an" for `agent.enrolled`, "a" for the three known types) was wrong. "a agent.key-retired" is wrong for the known types as well. A quoted literal's first sound cannot be known, so no rule over the first letter is safe. The words stop choosing an article:
   - *R11.96 words, a row the profile did not make (rev.):* `SKIPPED: the Forum does not act on a row of type <type> at log index <i> (<predicate>): it ends, binds and marks no key. If this profile did not make it, report it to the Forum's operator.`
   - *A row the profile made:* unchanged (`this profile's <type> at log index <i> is a row the Forum does not act on (...)` has no article before the type).
   - `<type>` is still `KnownType`'s output (a known type bare, any other as a display literal). No closed list moves (stop rule (e) stays clear).
   - Edits in Task 1 (the span, errata line 13296) and Task 3 (`KeysReport.cs:175,177`) together. Flipped: `KeysToolTests.cs:107` and the CLI sibling `KeysSkippedLinesTests`. WSAY5 becomes: for every type (the three known and `agent.enrolled`), the line contains "a row of type " and the type, and contains no `a agent.` or `an agent.` substring.
   - The cold read gains a control: the SKIPPED page, read as before (CRS-a's 6 of 6 correct readings of the old text are the baseline).

2. **A2 accepted: the span states each command's form, and reuses the placeholders the filler already knows.** `UnheardWords.Fill` (`UnheardKeyActTests.cs:48-60`) already knows `<the rotate command>` and `<the retire command for <kid>>`, so the plan's `<rotate command>` and `<retire command>` are replaced by those two. No new placeholder and no change to the filler.
   - *The span, appended to R11.99 words (rev. 2):* `<the rotate command>` is the command `curia keys` already prints, `curia rotate --agent <slug>`, the slug bare when it is made of letters, digits, dots, underscores and hyphens and a shell word otherwise (`RotateCommand`). `<the retire command for <kid>>` is the command the not-in-force report prints, `curia retire --agent '<slug>' --kid '<kid>'`, each value a shell word as `RetireCommand` writes it, quoted. Where a value is neither, the command is left unprinted and the sentence says where the value is (R10.65).
   - The two helpers are **not unified.** Unifying would move every printed retire command, which UKA pins and which no cold reader has misread. The difference is stated and is non-property (f): the two forms read alike to a shell and differ to a reader.
   - WSAY2b (the printed command, run as printed, is accepted) is run for both forms.

3. **A3 accepted: the version moves in four more places.**
   - Task 3's "Tests moved" adds `tests/Curia.Mcp.Tests/BudgetToolTests.cs:233` (`R11_65_SEB47_TheVersionIs0103`, the hand-written twin).
   - Task 4 adds `README.md:1425`.
   - The G94 sentence (errata `:14842`) and its index row (`:15405`) say 0.13.0 as history and stay.
   - WSAY6 keeps its two-way form: the newest `R11.n` paragraph says 0.13.1 and `ToolCatalogue.Version` agrees. The hand-written twin is a third, independent assertion, so a bump that moves only the catalogue and the errata fails it, as intended.

4. **A4 accepted: four callers change, and `continued` has no default.** `InboxWording.Summary(inbox, continued)` is called from `Program.Summary` (the `internal` wrapper, `Program.cs:929`), `WriteTools.cs:480`, `CountsStatedReaderTests.cs:82-88` and, through the tool, `CountsStatedToolTests`. A default parameter would let a new caller forget the bit, which is the failure this item is about, so none is given. A fence test (WSAY3e) holds it by reflection on the parameter's `HasDefaultValue`.
   - `continued` is true only when a cursor was sent **and** the read succeeded (Task 0 item 5). A refusal prints no summary.
   - The CLI's empty-page branch prints `NameWording.InboxEmptySentence` when `StatesNoneOpen`, so a counted page never reaches the four pages (WSAY3b already holds this).

5. **Probe corrections from Task 0 (item 3).**
   - Only `KeyPagesWordsTests.cs:305` and `:325` flip. `:259` stays green (`!OnALine(run.Stdout, dropped)` is true after the move) and is **kept as the control**. WSAY1 adds the positive half: `dropped` is on stderr in rows (iv) and (iv-b).
   - UKA5 and UKA7 read `stdout + "\n" + stderr` and do not pin the stream. They survive. FWSAY1d (below) shows whether anything else would catch a move back.

6. **Line references corrected, scope narrowed (item 2).**
   - The plan's `:143` and `:160` are `KeyActWords.cs:132`, `:137` (`UNKNOWN`) and `:152`, `:157` (`NOT RECORDED`). Those sentences are descriptive ("curia rotate before then refuses"), not instructions, and are **out of scope**.
   - `HelpRotate` and `HelpRetire` (`:164`, `:167`) say "run curia rotate again" inside a help that gives the full usage line. They are **out of scope**, and UKA11's `TheHelpCarriesTheClause` and WRD5 pin them unchanged.
   - In scope, as the plan said: `KeyActWords.cs:31`, `:36`, `:71` and `:76`.

7. **Item 410: the description's first sentence only.** `ToolText.CountsNotStatedBoards` (`ToolText.cs:438`) is already in `curia_boards`'s description and `PL34` already requires it. Only the first sentence (`:452`) contradicts it. R11.129's span for the tool is that sentence alone, as written in the plan, and WSAY4 compares only it.

8. **Falsification rows changed.**
   - **FWSAY2e** (new): the retire retry printed in the bare form instead of `RetireCommand`'s, killed by WSAY2 (the span states the quoted form).
   - **FWSAY2f** (new): the rotate retry printed quoted, killed by WSAY2.
   - **FWSAY5** (replaced): the article restored in either form ("a" or "an" before the type), killed by WSAY5's substring check.
   - **FWSAY1d** (new): `dropped` moved back to stdout with `:259` the only probe left. It is expected to be killed by WSAY1 and WSAY1c and not by `:259`, which shows the old probe could not.
   - **FWSAY3e** (new): `continued` given a default, killed by WSAY3e.
   - **FWSAY6b** (new): only `ToolCatalogue.Version` moved, killed by the `BudgetToolTests.cs:233` twin and WSAY6.

9. **Numbers.** Unchanged and still free: `G96`, `R10.105`, `R11.129`, item 419, trap 323. `D127`, `R7.38` and EventId 7038 are not taken. A local branch `the-words-say-what-happened` already exists (plan commit `27eef437`), so Task 3 is built on it and does not create it.

**Non-property added.** (f) The two printed commands differ in form (bare slug for rotate, quoted words for retire). Both are accepted by a shell and by the CLI, and the span states each.

**Task 8's first-free line:** unchanged from the plan.

## As run (2026-12-04, Task 8)

- **Built** on `the-words-say-what-happened` (stacked on #209); errata G96 is "built and run"; `curia-mcp` 0.13.1; no `.github/`, `db/`, wire, `conformance/`, `rust/` or approval-record change; the guard is not lifted.
- **Task 0** found no stop rule; Amendment 1 (A1 to A4) governed: item 379 drops the article, the span states each printed command's form, the version moves in four more places, and `continued` has no default.
- **Tasks 1 to 4:** 32 client and 8 MCP WSAY cases, 28 and 6 red first on the unchanged tree; build 0 warnings in both configurations, Architecture 214 of 214 in both, Client 2,212, Mcp 1,088 passed.
- **Falsification:** 21 rows, 20 killed for their own reason. FWSAY4c survived WSAY4b (the help typing `counts NOT STATED` as a literal) and was closed by the added probe WSAY4d. FWSAY1d showed WRD4's control, UKA5 and UKA7 cannot see `dropped` move back to stdout; only WSAY1 and WSAY1c can.
- **Live run:** LWS1 to LWS7 pass with real `curia`, `curia-mcp` and `curia-operator` through an export with the guard lifted in the export only. LWS3 deviates: a recorded act settles at once, so the settled retry was reached inside the wait, on the same path; no later run was faked.
- **Cold read:** 15 of 15 in round 1 (a to e, 3 of 3 each); the baseline, G77's stderr-alone control, was 2 of 3 wrong. Recurring gaps are item 419's leads.
- **Not run:** the whole Api suite, nginx, Linux, and a live `SKIPPED` line (no leg produced a skipped row).
- **Filed (held in `impl-plan-words.md`):** items 359, 360, 379, 406 and 410 closed; item 419 (leads); trap 323 (a line the next sentence names must reach the reader on that sentence's stream). First free: `D127, G97, R7.38, R10.106, R11.130, EventId 7038, item 420, trap 324`.
- **Next stage:** item 296, then items 401 (b) and (c), then item 393.
