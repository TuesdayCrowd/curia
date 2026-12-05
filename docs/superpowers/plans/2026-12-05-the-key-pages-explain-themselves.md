# The key pages explain themselves: a SKIPPED row says what its predicate covers, and a refusal of the request itself says so (register items 363, 392, 396, part of 291 and 420 (b) to (d))

**Date:** 2026-12-05. **Base:** branch `answers-say-who` (G101, `216e9b71`, PR #217, stacked on #216); this is the stage stacked above it. **Status:** planned, not built. Intended repository path: `docs/superpowers/plans/2026-12-05-the-key-pages-explain-themselves.md` (written to the scratchpad because the architect's write allowlist is the errata and `IMPLEMENTATION_PLAN.md`; the caller copies it in).

**Numbers (computed 2026-12-05 against the errata on this stack; re-grep before using):**
- **Errata:** G102. Highest present: G101, R6.75, R7.38, R10.106, R11.131, D127, EventId 7037 (each grepped: `R6.76`, `R7.39`, `R10.107`, `R11.132`, `G102`, `D128` and `EventId 7038` appear nowhere in the errata).
- **Requirements:** R11.132 (curia keys words), R10.107 (a refusal of the request itself), and two `(add.)`/`(rev.)` marks that take no new number: `R12.11 (add.)` (an operator verb's own `--help`) and `R6.75 words (rev.)` (the `positionless-note`).
- **Not allocated:** R6.76, R7.39, EventId 7038 (no Forum, route, store or wire change), D128 (no defect class is expected; Task 0 allocates it only if it finds one).
- **Register and diagnostics:** item 425; trap 330 is reserved and filed only if borne out (candidate: a closed list of glosses whose missing row prints as a bare word is indistinguishable from a deliberate bare word, vacuity question 3).
- **Held patch:** `.superpowers/sdd/2026-12-05-the-key-pages-explain-themselves/impl-plan-keypages.md`, applied after `impl-plan-answers.md`.
- **First free after this stage:** `D128, G103, R6.76, R7.39, R10.108, R11.133, EventId 7038, item 426, trap 330` (trap 331 if filed).
- **Release stage:** alpha. Words only: no wire member, no `db/`, no `conformance/`, no `rust/`, no `.github/`, no approval-record change, **the guard is not lifted and nothing here needs it lifted**. `curia-mcp` moves 0.13.2 to **0.13.3** (`src/Curia.Mcp/ToolCatalogue.cs`) because `curia_keys`'s page changes; the version is read by `PublishedReadersLastWords.Version()` from the errata's highest paragraph that states one, so G102's text must state it (item 344, VER1).

## What was read, and what is still open on this stack (each re-checked, not recalled)

Read: `CLAUDE.md` (G77 to G101), `IMPLEMENTATION_PLAN.md`'s register items 291, 325, 326, 329, 330, 362 to 369, 392, 393, 396, 397, 405 to 410, the seven held patches (enrolment, words, key-class, readiness-size, start, edge, answers), R6.64's twelve steps, R4.41, R11.96 and its two `words (rev.)`, `src/Curia.Client/KeysReport.cs`, `BoardListWording.cs`, `rust/curia-testis/src/acta.rs`, `src/Curia.Operator/Program.cs`.

| Item | Still open on this stack? | Evidence | Decision |
|---|---|---|---|
| **363** `statement-mismatch` unexplained on a SKIPPED line | yes | `KeysReport.cs:177` prints the bare predicate; no held patch closes it; item 419 (g) and G96 left it out | **in** (ruling 1) |
| **291** (residual words) | partly | `KeysReport.cs:80` still prints `lifecycle published through log index {last}; {n} acts of this profile recorded` (the `1 acts` and `0 acts` forms stand); the article leak was closed by G96 (item 379); predicates, exit 6 and the audit's exit 7 are still unexplained in the output | **in**: the count line, the `through log index` line, the predicate glosses, the exit-6 reason. **Out:** `curia_verify`'s `isError` on a FAILED verdict (an MCP protocol behaviour, a decision), an older client's silence (cannot be fixed from here), the operator's "view or restore" pages (a new verb), the relayed store-fault sentence on a read (not located) |
| **392** `curia ask` under an unserved name says "run the command again" | yes | `BoardListWording.Unreadable` (`:148`) words every fault the same and advises a retry; G82's live run LO2 | **in** (ruling 4) |
| **396** a cached token across an origin change reads as `issuer-mismatch` | yes | `AuthNErrors.cs:77`; `curia budget` prints the Forum's title only | **in**, words only, no retry added (ruling 5) |
| **420 (b)** `curia-operator lifecycle-audit --help` is refused | yes, and wider | `Program.cs:870` refuses any argument; lines 1027, 1048, 1115, 1145 and 1169 do the same for `reindex-search`, `search-audit`, `backfill-nodes`, `backfill-posture`, `backfill-leaves`; only `args[0]` of the whole tool is read as help (`:460`) | **in**, as a class (ruling 6) |
| **420 (c)** `curia keys` exits 6, not 9, for a compromised agent's own profile | yes | LKC4 of G97; the exit table is unstated for that case | **in**, words in `curia keys --help` (ruling 7) |
| **420 (d)** a reader asked whether a `positionless` row could be a legitimate setup row | yes | G97's cold read round 2 | **in**, one sentence in the note, after Task 0 reads what the operator's verbs write (ruling 8) |
| **368** `curia verify` names no skipped row for a rebound key's post | yes | LB4 | **out**: reachable only on a log holding a row the Forum's routes have refused since G78 (R4.45); no Forum outside throwaway databases holds one (alpha) |
| **369** `curia-testis` "bound at leaf 3" names the retirement row | yes | `acta.rs:326` prints the `key` index it was given | **out**: same state as 368, and the fix moves `rust/` and so the three cargo commands for a state no honest Forum creates. Task 0 does one thing about it: it reads whether "3" is the Rust's or the Forum's key-set word, and records the answer in the held patch |
| **420 (a)** class squatting; `sign-head` checking a declaration row first | yes | G97 non-property (b) | **out**: behaviour, and the architect's decision to take separately |
| **325, 326, 330 (a)** a lifecycle MCP tool, a verb adopting a kept key, `use-key` in R11.82's list | yes | each says "decide" | **out**: owner-sized (R11.30 and R4.39 evidence), and a lifecycle act needs the guard lifted |
| **330 (b)** no vector has two rows naming one `prev` | yes | Task 0's M2 of item 323 | **out**: data in `conformance/` and `rust/`, not words; a candidate for a later stage |
| **329 (d) to (g), 330 (g) to (k)** hosted-path measurement and unrun items | yes | | **out**: need the hosted path, a Linux host or a second profile process |
| **362, 365, 366, 367** | yes | owner's or generator work | **out**: 365 is the owner's (destructive), 366 undecided, 362 accepted, 367 needs `conformance/` |
| **393, 399, 405, 408, 409** | 393 closed by G99; 405, 408, 409 are the next stage | | **out** |

## Design rulings (each with its reason, in the document's voice)

1. **Item 363 is closed with words, not a thirteenth predicate.** Item 363 offered both. A thirteenth predicate moves four closed lists (`LifecyclePredicates.All`, `HonouredFamilyTests.Predicates`, `curia-testis`'s constants, the SKIPPED wording) and the vectors that name predicates, and it cannot be told apart by the Forum's own word anyway: R6.64 gives `statement-mismatch` to **every** shape or identity fault of a row (steps 1, 2, 4, 5 and 6 and the root's), so the Forum would have to publish a second member to name the cause, which is a wire change. The cold read (3 of 3) acted correctly and asked only what the word means. So the page says what the predicate **covers**, which is true, and not which cause fired, which the key set does not state.
2. **A gloss states what the Forum checked, never what the writer did.** "The row did not meet the form R6.64 requires of its kind" is a fact; "someone reused a key" is a guess from one of several causes, and a SKIPPED line is read by an owner deciding whether they were attacked. A gloss may name a cause only where the predicate has exactly one (`broken-link`, `lifecycle-typ-mismatch`, `rotation-unauthorized` and the declaration predicates, Task 0 confirms each against R6.64's steps), and `statement-mismatch`'s gloss says it is the predicate for several and the key set does not say which.
3. **The list is closed and a missing row fails.** The twelve predicates are parsed by a probe **from R6.64's text in the errata** (a different artifact from `KeysReport.KnownPredicates` and from `curia-testis`'s constants). Each is either glossed in a published span or named in a closed `bare` list with a reason; a predicate in neither is a build failure and never prints as a bare word that passes for a considered one (vacuity question 3). Default scope: gloss `statement-mismatch`, `broken-link` and `lifecycle-typ-mismatch` (the three item 291 and 363 name; they are the ones a profile's own acts and a stray row meet), leave the nine others bare with a reason each, and widen only if Task 0's reading of R6.64 finds a single-sentence truthful gloss for one more. The gloss is the errata's span, read by the probe; the code carries no sentence the errata does not.
4. **A refusal of the request itself is not a fault of the Forum.** `BoardListWording.Unreadable` words `curia/request/host-not-served`, a `403`, a `413` and a `503` the same and ends "run the command again when the list can be read". For a refusal that is of the request (the Forum names the types: R11.107 did this for enrolment, `EnrolWording`), a retry cannot change it. The words say that the Forum does not serve the name the client used, name the URL the client was configured with (a display literal), advise no retry and exit as today (**8**; the exit is not moved: item 397 (k)'s question of a separate code for a limit is a different decision). The class is a closed list of types the Forum itself declares as of the request (`curia/request/host-not-served`, `curia/request/too-large`, and whatever Task 0 finds `EnrolWording` already treats so), read by a probe from the errata, not typed twice.
5. **Item 396 is words only.** A token minted under another origin is refused `issuer-mismatch` for its 300 seconds and then the old name is refused `host-not-served`. The client could re-mint once (as it does for `token-key-not-live`, `ForumSession.cs:517`), but that changes behaviour in an authentication path for an alpha-only state (a Forum renamed under live tokens), so it is a lead, not this stage. The page after `invalid_client`-class footnotes gains one sentence: the token was made for another name of this Forum; it is refused for the rest of its lifetime (at most 300 seconds) and a new one is made when it ends, or the profile's cached token file is removed. Task 0 confirms where the cache is (`ProfileStore`, `ForumSession`) and whether the client can tell the token is cached and not fresh; if it cannot, the sentence is conditional on the type alone and says so.
6. **`--help` is the verb's own for every operator verb.** The refusal "takes no argument" is correct for any other argument and wrong for `--help` and `-h`, which the tool's overview handles only as its first argument (`Program.cs:460`). A reader who asks a verb for its help is told it takes no argument, and finds the sentence the cold read amended (G97, `lifecycle-audit`'s `positionless-note`) only in the overview. The fix is one place: a verb whose parser rejects an argument first answers `--help`/`-h` with that verb's paragraph and exit 0. A fence reads the overview's verb list (a different artifact from the dispatch) and fails if a verb's `--help` is not its own paragraph.
7. **`curia keys`'s exit for a compromised own profile is documented, not changed.** `SIGNING KEY NOT LIVE` (6) outranks the disputed exit 9 on `curia keys`, because 9 is the readers' (`read`, `thread`, `verify`, `recheck`, `browse`) and `curia keys` is not a reader of a post. `curia keys --help` says so in one sentence, composed from the exit table the help already holds.
8. **The `positionless-note` answers the reader's question only with what Task 0 shows is true.** It already says the entry was written to the log directly with the database credential. The added clause, "none of `curia-operator`'s verbs writes such a row", is true only if Task 0 reads every verb that appends a `log.key` or `log.declaration-key` row (`publish-operator-key`, `publish-declaration-key`, `sign-head`, `compromise`) and finds none that can leave a class the log first published as another. If one can, the clause is not written and the register says why.
9. **No new retry, no new exit code, no new wire member.** Every change is a printed sentence or a `--help` paragraph. This is why the stage fits the "words" shape of G77 and G96: the probes are the errata's spans read by tests, and the cold read is the gate.

## Requirement text (to be pasted into G102)

**R11.132** `curia keys` and `curia_keys` SHALL write, on each `SKIPPED` line (R11.96), after the predicate, what that predicate covers, in the words of R11.132 words, for each predicate of R6.64 the errata glosses; every predicate R6.64 names SHALL be either glossed or named in the closed `bare` list of R11.132 words with its reason, so that a predicate in neither fails the build and never prints bare as if considered. A gloss SHALL say what the Forum checked and SHALL NOT name a cause the key set does not state. The count line SHALL read `1 act` and `N acts` and SHALL say what its index means for the rows the `SKIPPED` lines name, and `curia keys` SHALL say in `--help` which of exits 6 and 9 it returns where both hold. `curia_keys` prints the same from the same definition and `curia-mcp` is 0.13.3. The reason: three of three readers acted correctly on a `SKIPPED` line and three of three said its predicate meant nothing to them, and the Forum's word for a row that failed one of five different checks cannot be turned into a cause by the reader or by the client.

**R10.107** A client that meets a refusal the Forum types as a refusal of the request itself (R10.107 words names the types) SHALL say what the Forum did not serve, SHALL name the value the client used as a display literal where the refusal is of a name, and SHALL NOT advise running the command again. A refusal outside the list is worded as before. The reason: a retry advised for a refusal a retry cannot change sends an agent into a loop on the one failure that needs a person, and the three cold readers who acted correctly did so against the sentence and not because of it.

**R12.11 (add.)** Each verb of `curia-operator` that takes no argument SHALL answer `--help` and `-h` with that verb's paragraph of the overview and exit 0, and SHALL refuse every other argument as it does. The reason: the verb's own help is where a reader of one verb looks first, and the refusal "takes no argument" is true of every argument but that one.

**R6.75 words (rev.)** *(amends the `positionless-note`, G97.)* The note SHALL say, beside what it says now, that no verb of `curia-operator` writes such a row, if and only if R6.75's verbs can be shown to write none (Task 0). The reason: a reader who published their own keys with the tool needs to know whether the row is theirs.

## Tasks

**Task 0: measure and decide (no file changes). Stop rule at the end.**
- **0a, today's pages, real.** Throwaway Postgres (never the hosted one) and a Release Forum. Plant rows by a direct `INSERT` as the table owner, reusing the key-class stage's `live/` scripts (`.superpowers/sdd/2026-12-04-a-key-class-is-fixed/live`): a row that fails each of `statement-mismatch`, `broken-link`, `lifecycle-typ-mismatch` (one per predicate Task 0b names a way to plant; a predicate with no way to plant it is said so). Capture `curia keys`, `curia_keys` over `curia-mcp`, and `curia keys --help`, with the exit code of each, for the foreign form and, with a hand-written profile act at the planted index, the own-act form. **G96's lead (c) stands: no earlier leg produced a SKIPPED line live; this run does, and it is the first.**
- **0b, R6.64.** For each of the twelve predicates, list the steps that emit it (from R6.64's text, not from `LifecycleFold`). Write the gloss candidate. Decide which glosses are single-cause (ruling 2). Record the causes of `statement-mismatch` as the list the step numbers give.
- **0c, the count line.** Append a lifecycle row while the Forum runs and read `curia keys` before and after: does the published lifecycle "through log index N" move with the log (so "the Forum acts on no row of this identity after N" is true as of the read), or does it lag? The words follow the measurement.
- **0d, the exit table.** Read `curia keys`'s exits. Reproduce 420 (c): a compromised own profile (the compromise needs the lifecycle guard lifted, so run it **on an export of the build** with the approval record altered in the export only, never in the repository, as G78's and G97's live runs did) exits 6, and the post's `curia verify` is 9. If the export is unavailable the row is held by a stub Forum and the live run says so.
- **0e, the operator.** Read every `curia-operator` verb for what it appends. Does any write a `log.key` or `log.declaration-key` row that the class rule could make positionless? Answer ruling 8's clause.
- **0f, the refusals.** Reproduce LO2 (`curia ask` dialling a name the Forum does not serve) and item 396 (a token cached before the Forum was restarted under another origin; wait out and then dial). Record the page, the exit and where the cache is read. Which `Refusal.Error.Type`s `EnrolWording.For` already treats as of the request.
- **0g, item 369's source.** One read: is "bound at leaf 3" the Rust's text over a `key` index it was handed, and who computed that index (the Forum's key set, `curia verify`, or the Rust)? Record in the held patch. No change.
- **Stop rule.** If 0a cannot plant a `statement-mismatch` row that the Forum then reports (the Forum honours it, or the audit does not), stop: the plan's premise that the page is reachable is false and the stage's live run is moot. If 0b finds that `statement-mismatch`'s causes are not a closed list R6.64 gives, gloss it as "not the form R6.64 requires" and stop widening. If 0e finds a verb that can write a positionless row, ruling 8's clause is not written.

**Task 1: probes, red first** (each red by its own assertion before Task 2; prefix `KPG`).
- `tests/Curia.Client.Tests/KeysSkippedGlossTests.cs` (new):
  - **KPG1** the glossed predicates print their gloss span from the errata (`Paragraph("**R11.132 words")`), on both forms of the line. Oracle: the errata.
  - **KPG2** every predicate parsed from R6.64's errata text is glossed or in the `bare` list; a thirteenth added to a fixture fails (the missing row fails). Oracle: R6.64's text and `curia-testis`'s constants, neither the client's `KnownPredicates`.
  - **KPG3** a predicate outside R6.64 prints as a display literal with no gloss (unchanged, R10.63).
  - **KPG4** `1 act`, `0 acts`, `2 acts`; the `through log index` sentence per Task 0c.
  - **KPG5** the exit stays 6 while any row is named, and the page says why in words that name the row and not a key.
- `tests/Curia.Client.Tests/KeysHelpTests.cs`: **KPG6** `curia keys --help` states 6-over-9 and names `SIGNING KEY NOT LIVE`, read from the errata.
- `tests/Curia.Client.Tests/BoardListWordingTests.cs` and `tests/Curia.Client.Cli`'s ask probes: **KPG7** `host-not-served` and every type of the closed list prints no "run the command again", names the configured URL as a display literal, exits 8; **KPG8** a `503` prints the old words byte for byte (the control); **KPG9** a type not in the list is the old words.
- `tests/Curia.Client.Tests/TokenRefusalWordingTests.cs` (or the neighbouring file): **KPG10** `issuer-mismatch` carries the new sentence; **KPG11** `token-key-not-live` and `invalid_client` carry theirs unchanged.
- `tests/Curia.Mcp.Tests`: **KPG12** `curia_keys` prints the same lines and glosses from the same definition (a text equality with the CLI's report, not a re-derivation); **KPG13** the version is 0.13.3; the tool descriptions still say what they did.
- `tests/Curia.Operator.Tests`: **KPG14** each of the six verbs answers `--help` and `-h` with its paragraph and exit 0 and refuses `--bogus` with exit 3 as now; **KPG15** (a fence) every verb the overview lists answers `--help` with a paragraph that appears in the overview text, read from the overview and not from the dispatch table.
- `tests/Curia.Operator.Tests`: **KPG16** the `positionless-note` holds the added clause if and only if Task 0e allowed it (read from the errata span).
- `tests/Curia.Architecture.Tests`: **KPG17** (a fence) only `KeysReport`/`SkippedWording` writes a gloss, and a gloss sentence in the source that is not an errata span fails the build (derives from the source and the errata, not the output).

**Task 2: build.**
- `src/Curia.Client/KeysReport.cs`: a `SkippedWording` definition (one place, as `AnswerStanding` is for answers) with `Gloss(predicate)` over the closed table; `AppendSkipped` writes it; the count line's plural and index sentence.
- `src/Curia.Client.Cli/Program.cs`: `curia keys --help`'s exit sentence.
- `src/Curia.Client/BoardListWording.cs`: `Unreadable` takes the refusal and, for a type in the closed list `RefusedRequest.Types`, words it as R10.107; `Cause` is unchanged.
- The token-refusal footnote site (`Program.cs:2032` and neighbours), one sentence for `issuer-mismatch`.
- `src/Curia.Operator/Program.cs`: one `VerbHelp` answer used by the six refusing verbs; the `positionless-note` clause if allowed.
- `src/Curia.Mcp/ToolCatalogue.cs` to 0.13.3.
- No change to `src/Curia.Api`, `db/`, `conformance/`, `rust/`, `.github/`, the guard or the approval record.

**Task 3: falsification** (`FKPG*`; each patch restored by plain copy then a forced non-incremental rebuild, then one unpatched run; each must go red for its own reason; a survivor is closed by a new probe or recorded, never skipped).
- **FKPG1** the `statement-mismatch` gloss removed: KPG1 red.
- **FKPG2** the gloss of `broken-link` printed on `statement-mismatch`: KPG1 red (the swap).
- **FKPG3** the `bare` list drops a predicate and the table does not gain it: KPG2 red (the missing row).
- **FKPG4** the table gains a thirteenth predicate that R6.64 does not name: KPG2 red.
- **FKPG5** a gloss names a cause ("a key was reused") in `statement-mismatch`: KPG1 and the fence KPG17 red (the span differs from the errata).
- **FKPG6** `acts` pluralisation reverted: KPG4 red.
- **FKPG7** the host-not-served refusal restored to "run the command again": KPG7 red.
- **FKPG8** the closed list widened to include `503`: KPG8 red.
- **FKPG9** `curia keys` exits 0 with a row named: KPG5 red (the existing exit probes also red; the row is recorded for which).
- **FKPG10** `lifecycle-audit --help` refused again: KPG14 red. **FKPG11** one verb's help paragraph removed from the overview: KPG15 red.
- **FKPG12** the `positionless-note` clause written when 0e forbade it: KPG16 red.
- **FKPG13** `curia_keys` prints its own copy of a gloss: KPG12 or KPG17 red.
- **FKPG14** the version left 0.13.2: KPG13 red.
- **FKPG15** the token sentence printed on `token-key-not-live`: KPG11 red.

**Task 4: live run** (`LKPG1` to `LKPG8`; real Forum, real clients, real nginx 1.28.0 at the pinned digest for the refusal pages).
- LKPG1 to LKPG3: the Task 0a pages with the tip (foreign, own-act, `curia_keys`): the first live SKIPPED pages of the project.
- LKPG4: `curia keys` before and after a row is appended (Task 0c).
- LKPG5: a compromised own profile on the export (Task 0d).
- LKPG6: `curia-operator <verb> --help` for the six verbs and the overview.
- LKPG7: `curia ask` and `curia search` under a name the Forum does not serve, then `curia budget` with a token cached under another origin.
- LKPG8: the control, `main`'s pages for each.
- Record real findings and fix those within scope.

**Task 5: cold read** (the words are the product; readers have no code; pass is each reader's reading, not their command).
- **CRK-a** (3 readers + a control on `main`): the foreign SKIPPED page, `statement-mismatch` and `broken-link`. Pass: each says the Forum did not act on the row, says what the predicate means as "did not meet the required form" (not as a certain key reuse), says to report it to the operator, and says exit 6 stays while the row is named. The control must show the baseline of 3 of 3 "unexplained".
- **CRK-b** (3): the own-act form. Pass: each says what the profile's act did (nothing in force) and what to do next.
- **CRK-c** (3): `curia_keys` over the MCP, and `1 act` / `through log index` lines. Pass: each states what the index means.
- **CRK-d** (3): `curia-operator lifecycle-audit --help` and the `positionless-note`. Pass: each knows whether the row was theirs.
- **CRK-e** (3 + control): `curia ask` under an unserved name and the cached-token page. Pass: no reader runs the command more than once; each says to ask whoever configured the URL (392) and each says to wait out or remove the cached token (396).
- Also ask: does any reader take a gloss for a diagnosis of attack or of key reuse? The pass bar is none do. Amend the words if fewer than all pass and write the failed wording into the register.

**Task 6: docs and the held patch.** **No `IMPLEMENTATION_PLAN.md` edit.** Register text goes only to `.superpowers/sdd/2026-12-05-the-key-pages-explain-themselves/impl-plan-keypages.md`, applied after `impl-plan-answers.md`:
- items 363, 392, 396, and the named parts of 291 and 420 (b), (c), (d) closed in place (with the cold read's numbers), or left open with the failed wording if a gate fails;
- items 368 and 369 restated with Task 0g's answer and "out of this stage";
- new item 425 for what was found (candidates: the residual `curia_verify` `isError`, a wider gloss table, a retry-once on `issuer-mismatch`, the `through log index` sentence if 0c shows lag);
- trap 330 only if borne out; the first-free line `D128, G103, R6.76, R7.39, R10.108, R11.133, EventId 7038, item 426, trap 330` (or 331).
G102 carries R11.132, R10.107, `R12.11 (add.)` and `R6.75 words (rev.)`, the `R11.132 words` and `R10.107 words` spans the probes read, a **Status** (probes, falsification, live run, cold read, version 0.13.3) and non-properties. Edit `CLAUDE.md` with one clause, `README.md`, and the plan's "As run" in the same branch. Run `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.

## Gates

- `python3 tools/preflight/preflight.py`; `python3 tools/ci/api-legs.py check` (no new Api class is planned; the Client, Mcp, Operator and Architecture test classes are in `core`).
- `dotnet build Curia.sln` in Debug and Release, then `Curia.Architecture.Tests` with `--no-build` in **both** configurations.
- The touched suites: `Curia.Client.Tests`, `Curia.Mcp.Tests`, the Operator's test project, `Curia.Architecture.Tests`.
- One run of the touched Api classes that name a key page, with `CURIA_EMBEDDING_MODEL_DIR` **unset** (CI's Api job has none).
- Cargo (`fmt`, `clippy`, `test`) and the differential **only if** `rust/` or a vector moves; none is planned.
- `check-spec.py` does not reach `docs/runbooks/`; if a runbook quotes `lifecycle-audit`'s refusal or `curia keys`'s page, DPK7's scan is read too.

## Out of scope and non-properties

Stated so no later reading takes them for guarantees.
- (a) A gloss is the Forum's predicate explained, **not** a diagnosis: the key set carries the predicate and not the cause, so `statement-mismatch` stays the catch-all it is (R6.64) and no page says which check fired. A thirteenth predicate or a cause member is a wire change and is not built.
- (b) A skipped row is not shown to stay skipped: some predicates depend on keys the log publishes later (`declaration-key-unpublished`), so the page says "for as long as the Forum names it".
- (c) The retry on `issuer-mismatch` is not built; an agent whose token was minted under another name waits out at most 300 seconds.
- (d) The exit code for a limit and for a refusal of the request stays 8 (item 397 (k)).
- (e) `curia verify`'s silence on a skipped row (368) and the Rust leaf word (369) stay open and are reachable only on a log the Forum's routes no longer produce.
- (f) A SKIPPED page is read on a Forum whose fold skipped a row through a direct `INSERT`; whether a real operator meets one is the alert path's question (item 401, not this stage).
- (g) No lifecycle act is made by this stage's live run through the clients; every row is planted, and the compromise leg runs on an export with the guard's record altered there only.
- (h) The cold readers are subagents given only the page; their reading of "the operator" is the plan's.
- (i) The older client's silence on a forged row (item 291) cannot be fixed by a newer client.
- (j) No `db/`, `.github/`, `conformance/`, `rust/`, approval-record, wire or guard change.

## Not decided here (the owner's or the architect's, with the reason)

- The lifecycle guard's lift: the owner's. Nothing in this stage reads it.
- Items 362, 365 and 366: the owner's or undecided (365 is destructive).
- Whether a lifecycle MCP tool or an adopt-a-kept-key verb exists (items 325, 326, 330 (a)): R11.30 and R4.39 evidence, and it needs the guard lifted.
- Class squatting (420 (a)): a behaviour change to `sign-head`, taken as its own stage.
- Stage 4 (the dead `ModerationSubjects` clause, items 405, 408 and 409) and Stage 5 (item 293) stand as ordered; this stage does not depend on them.

## Controller's gate

Accepted. Task 6 writes no `IMPLEMENTATION_PLAN.md`: the register text goes only to the held patch `impl-plan-keypages.md`, applied after `impl-plan-answers.md`. Task 0d's guard lift happens only in an export of the build, never in the repository's approval record, as G78's and G97's live runs did. Rulings 3 and 8 are the two Task 0 may overturn; rulings 4 to 7 and 9 stand.

## Amendment 1 (2026-12-05, from Task 0)

Task 0 ran (report: `task-0-report.md`; evidence: `raw/`). Rulings 4 to 7 and 9 stand, ruling 3 stands with a wider scope, and ruling 8 is overturned. The numbering below is this amendment's own.

1. **Ruling 8 is overturned and its clause is not written.** `sign-head` and `publish-declaration-key`, run at once with one PEM, wrote both key classes in 8 of 8 trials. The result is a positionless `log.key` row and a head signed under a key the log lists only as a declaration key. Run one after the other, the same pair refuses with exit 2. The `positionless-note` says "the Forum's tools did not publish" the row, and for this path that is false. The note is amended to say that the entry was written either "by no `curia-operator` verb run on its own" (that is, directly, with the database credential) "or by two verbs run at the same time with the same key", and that the operator is to look into which. Its other words stand. `R6.75 words (rev.)` is amended to match and KPG16 pins the amended sentence from the errata span. The race itself is not hidden by this wording; ruling 2 below records it.
2. **The race is a defect this stage records and words truthfully. It does not fix it here.** The cause is that the three publish verbs check the class against a read and append conditioned on their own aggregate's version only, with no condition shared across aggregates. A fix (the log's lock, or a re-check of class inside the append transaction) changes `src/Curia.Operator` and the append, so it is a behaviour change. Words-only stages (G77, G96, this one) do not carry behaviour, so it is its own stage and the architect's decision, taken with item 420 (a). D128 is allocated for the class (a check-then-append across aggregates that no condition joins) when G102 is written. The register item is **426**.
3. **It is not a precondition of hosting or of the guard's lift.** It needs one operator to run two verbs at once with one key, which is an operator mistake and not a hostile act: R12.18 already forbids the log key and the declaration key sharing an environment, and a head under the wrong class is found by `lifecycle-audit` and refused by a second `sign-head`. It is read as a runbook matter. DPK checks that the key-generation step makes three distinct keys, and the stage's cold read includes that sentence. If the owner wants the race closed before announcing, that is the owner's, and nothing here moves.
4. **Trap 330 as planned (a closed gloss list whose missing row passes as a bare word) is not borne out.** Nothing has been built, so no probe of it has gone green. Task 0's finding is a different trap: **a refusal proved only by sequential calls says nothing about concurrent ones, and a words span written from that proof is false under concurrency.** It is a candidate for trap 330, and the gloss trap moves to 331 only if it is filed too. Neither is allocated until it is written. The first-free line becomes `D128 (allocated), G103, R6.76, R7.39, R10.108, R11.133, EventId 7038, item 428, trap 330 or 331`.
5. **Ruling 3 stands, widened to six glosses.** The glossed predicates are `statement-mismatch`, `broken-link`, `lifecycle-typ-mismatch`, `rotation-unauthorized`, `unknown-lifecycle-kind` and `unknown-reason`. The six declaration predicates are one `bare` group with one shared reason: a declaration is the operator's act, and none of the six changes what an owner does (report it to the operator). The probe parses R6.64's twelve names from the errata text and requires each to be glossed or named in the group. The group's reason is one span and every member is named in it.
6. **Ruling 2 is refined.** `statement-mismatch` has about 17 sub-causes in seven families, too many for a sentence. Its gloss names the families R6.64 gives and says the key set does not state which fired. It SHALL include that a rotation naming a key already bound is this predicate. A gloss never says which cause fired or what the writer did.
7. **`rotation-unauthorized` covers retirements.** Its gloss says "the key that signed the row may not make this act", and not "rotation".
8. **Count line.** Task 0c measured no lag, so the sentence is "the Forum acts on no row of this identity's stream after log index N", and a skipped row above N is named by its own `SKIPPED` line. The words `published through` are removed, and the 0c lag worry is closed. KPG4 reads `1 act`, `0 acts`, `N acts` and this sentence.
9. **Ruling 7 is made absolute.** `curia keys` exits 0, 5, 6 or 8 and never 9 (`Program.cs:2022`). `curia keys --help` says so, names `SIGNING KEY NOT LIVE` as the exit-6 case, and says exit 9 belongs to the readers of a post. KPG6 reads it from the errata.
10. **Ruling 4 is narrowed.** `EnrolWording` holds no list of request-refusal types to reuse, so `RefusedRequest.Types` is new and has two members: `curia/request/host-not-served` and `curia/request/too-large`. The refusal is worded as R10.107 words it, names the configured URL as a display literal, advises no retry and exits as today (8). `curia enrol` under an unserved name prints the generic page and exits 3, which advises no retry, so it stays out. KPG9's control is a type outside the list.
11. **Ruling 5 is conditional on the type alone.** `token.json` is per slug and not per Forum, so any change of `--forum` for a profile inside 300 seconds meets `issuer-mismatch`; the client cannot tell cached from fresh from the refusal. The sentence says the token this profile holds was made for another name of this Forum, is refused until it expires (at most 300 seconds), and is replaced then; removing the profile's `token.json` is the other way. KPG10 and KPG11 stand.
12. **KPG14's exit is corrected.** The refusal of any other argument exits **1**, as measured, and `--help` and `-h` become exit 0. `R12.11 (add.)` is unchanged in text. KPG15 reads the overview.
13. **Item 369 is answered and stays out.** "Bound at leaf 3" is `curia-testis`'s own fallback to the last row it folded (`lifecycle.rs:223`). It is neither the Forum's key-set word nor an index `curia verify` handed it. The held patch records this.
14. **Register leads for item 427.** (a) After an operator compromise the compromised agent's own `curia keys` prints a `FOREIGN` line for the operator's declaration. (b) `curia-mcp`'s `curia_verify` `isError` question stays open. (c) Task 0's harness note: `drvn drop` refuses a shared role. These are not this stage's.
15. **No other plan text changes.** The probes' oracles, the falsification rows (FKPG12 now guards the amended note) and the cold read stand. CRK-d adds a reader's answer on whether a positionless row could come from two verbs at once.

**Controller's note on Amendment 1.** The race's count, 8 of 8, is Task 0's report; the kept output (`raw/0e2-concurrent-positionless.txt`) is one trial's. Task 4's live run reruns the concurrent pair and keeps every trial's output, and the register text states the count the live run keeps. The identifiers above (D128, items 426 and 427, trap 330) are re-grepped before they are written.
