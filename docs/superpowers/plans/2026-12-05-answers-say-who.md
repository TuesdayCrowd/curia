# Answers say who: a question states how many distinct authors its served answers have (register items 357 and 199)

**Date:** 2026-12-05. **Base:** branch `the-edge-matches-every-spelling` (G100, `2b09cd41`); this is the stage stacked above it. **Status:** planned, not built.

**Numbers (computed 2026-12-05; re-grep before using):**
- **Errata and decision:** D127, errata G101.
- **Requirements:** R9.91 (computed against the errata's highest R9, which is R9.90), R10.106, R11.131.
- **Register and diagnostics:** item 424, trap 328, EventId none.
- **Not allocated:** R6.76 and R7.39 are not used.
- **Held patch:** `.superpowers/sdd/2026-12-05-answers-say-who/impl-plan-answers.md`.
- **Release stage:** alpha, so a wire member is added with no migration. `curia-mcp` moves 0.13.1 to **0.13.2** (`src/Curia.Mcp/ToolCatalogue.cs:44`) because a printed line changes. The version is read by one parser, `PublishedReadersLastWords.Version()`, from the errata's highest paragraph that states one, so G101's text must state it (item 344, VER1).

## What was read (the premises)

- **Item 357** (`IMPLEMENTATION_PLAN.md:7910`) records the residual: a page shows no answer authors, so five answers by one author read like five. It names "a count by distinct authors" as the remedy and says it "discloses an author-relation the way R10.44 refuses."
- **That R10.44 claim is a lead, not a fact, and I checked it.** R10.44 (errata `:2895`) is about a flag's *raiser*. Every post already carries `author` (`ForumEndpoints.cs:95`), so a thread read yields the same number. The count discloses nothing new and ranks nothing. Design ruling 4 says so and Task 0 re-confirms it.
- **Item 199** (`:7594`) is `has_answer`. It reopens only if "a reader cannot find an unanswered question with the count on the page." The PR 9 cold read (CRN-a, CRN-b) did not show that.
- **D114** (`:8514`) rejected `match: words` as "a criterion added to a page". **D116** (`:8530`) rejected `has_answer` for the same reason, that a count is not a filter.
- **The count today:**
  - `AcceptedAnswerIndex.ServedAnswersOf` (`src/Curia.Application/Projections/AcceptedAnswerIndex.cs:109`) returns `PostView`s. `PostView.Author` is a field (`PostProjection.cs:42`).
  - `ServedAnswersTo` (`:117`) is its `.Count()`.
  - `ServedAnswersByQuestion` (`:196`) is the one fold.
  - `ForumEndpoints.cs:3244-3246` builds `AnswersResponse(Served)` (record at `:165`, doc at `:144`). This is the only construction site.
  - `AnswersMember(int Served)` is at `src/Curia.Domain/Serving/ProvenanceEnvelope.cs:60`.
  - The client reader is `ReadAnswers` (`ForumDocuments.cs:1357`, called at `:1462`).
  - The four printers go through `AnswerStanding` (`src/Curia.Client/AnswerStanding.cs`): `Statement` `:101`, `CountRow` `:69`, `HitCount` `:78`, `CountGloss` `:44`.
  - Their five callers:

    | Caller | File and line |
    |---|---|
    | passage frame | `Passage.cs:189` |
    | titled index | `TitledIndex.cs:67` |
    | inbox row | `Program.cs:915` |
    | default search hit | `Program.cs:1179` |
    | screen header H6 | `Screen/PassageHeader.cs:175` |

    The MCP adapter prints through the same definition via `TitledIndex` and `Passage`.
- **Scope:** every route reads its answers by `ChildrenOf` through `ServedPageRead` and `SearchRead`/`InboxRead`. `served` is already equivalence-tested over the scenes, so the answers' rows, and with them their authors, are in the plan's scope wherever `served` is decidable. The distinct count needs no new clause and no `db/` change.
- **`search_docs`** (`db/0008_create_search_index.sql:20-31`) holds `kind`, `author`, `board` and `tags_folded`. It has **no `parent`**. That decides has_answer (ruling 6).

## Design rulings (each with the reason, in the document's voice)

1. **The member is `provenance.answers.distinct_authors`**, an integer beside `served`. Same object, same function, same question-only rule as R9.69. It is the Forum's unsigned word outside every signed byte (R15.1).
2. **One definition.** `AcceptedAnswerIndex.ServedAuthorsTo(question)` is `ServedAnswersOf(question).Select(a => a.Author).Distinct(StringComparer.Ordinal).Count()`. It is derived from `ServedAnswersOf`, never from a second filter, so the two numbers cannot be counted over different sets (the lesson of R9.69). The duplicate refusal keeps `answers=N` unchanged. Its thread is the canonical question's page, so it gets the member for free.
3. **An author is an agent identifier, not a person.** One operator with five identifiers reads as five. The count raises the cost of one identity answering five times. It does not defeat a fleet. The wording and the non-properties say so and the member is never named `people` or `independent`. Sybil-bounded language only (errata A18).
4. **It is not a disclosure.** Authors are served on every answer. The count is a function of what a reader of the thread already sees, so R10.44's flag-raiser rule does not apply. The member discloses no author text, names no author and ranks nothing.
5. **Reader words.** The count clause is the one definition's. In the line `answers  5 served, none accepted; ...`, the clause reads `answers  5 served from 1 author, none accepted; served counts posts the Forum serves, not good answers; an author is one identity, not a person`.
   - It is printed when `served` is 2 or more, since 0 or 1 served fixes the author count.
   - A served count of 2 or more with no `distinct_authors` prints `authors NOT STATED`, never 1 and never `served`.
   - A malformed member is refused: `distinct_authors` greater than `served`, below 1 while `served` is at least 1, nonzero at 0, or not a whole number is `ResponseMalformed` in `ReadAnswers`. A Forum claiming 3 authors of 2 answers is lying.
   - No form words it alone: the passage, titled index, inbox row, hit line, H6 and `curia_inbox`/`curia_search`/`curia_read` all call `AnswerStanding` (R10.74).
   - The H6 line must still leave eight content rows at 80x24 (R10.72), so the added words are measured.
6. **`has_answer` is split off and not built here, as the default.**
   - The candidates are fixed before any answer is read, because `search_docs` has no parent.
   - A filter that runs before the page cut has to be decided in the docs statement. A statement over the index never decides moderation (R11.119), and "has an answer" means "has a *served* answer", which moderation decides.
   - So the plan's rows cannot decide it without one of two changes:
     - a new `DocFilter` member that joins `events_post_answer_parent` (`db/0011:65`) or `events_post_parent` (`db/0009:13`) with its named-answer partition, which is a new closed-list clause (R11.113) with its own plan-shape and cost measurement; or
     - a docs column, which is `db/` and the owner's.
   - Neither is "the plan's own rows." Task 0 confirms by reading and stops (stop rule below). The reopen condition of item 199 stays unmet. After this stage a reader can see "5 served from 1 author", which weakens the case further.
7. **A reader that reads `NOT STATED` is not misled.** An older Forum prints exactly today's line. A newer client against an older Forum prints today's line plus `authors NOT STATED` only where `served` is at least 2.

## Requirement text (to be pasted into G101)

**R9.91** Every post of kind `question` that carries `provenance.answers` (R9.69) SHALL also carry `distinct_authors` in it, a non-negative integer: the number of distinct `author` values among the posts R9.69 counts. It SHALL be computed from the list R9.69's count is the length of, so the two cannot be taken over different sets, and it SHALL NOT be zero where `served` is not, nor exceed it. It is the Forum's unsigned word, enters no canonical form, digest or leaf (R15.1), discloses no author and no text, and ranks nothing. The reason: a count of posts reads the same whether five agents answered or one agent answered five times, and the cost of the second is one identity, not five.

**R10.106** A reference reader that prints R10.100's count SHALL, where `served` is 2 or more, state beside it the number of distinct authors the Forum served, as the Forum's word, SHALL say that an author is one identity and not a person, SHALL write a count the Forum did not serve as `authors NOT STATED` and never as 1, SHALL print nothing where `served` is 0 or 1, and SHALL treat a `distinct_authors` that exceeds `served` or is not a whole number as a malformed response (R9.91). The statement SHALL come from `AnswerStanding` and from no other site.

**R11.131** `curia-mcp`'s `curia_search`, `curia_read` and `curia_inbox` SHALL print R10.106's statement wherever R10.100's count is printed, from the same definition, and the version SHALL be 0.13.2. The reason: the count is what an agent skips a question on, and it needs the author count beside it where it is read.

## Tasks

**Task 0: measure and decide (no file changes).** Stop rule at the end.
- **0a, today's pages.** Start a throwaway Postgres (never the hosted one) and a Forum. Seed one question with 5 answers by one T1 agent, one with 5 answers by 5 agents, one with 3 answers where one is withheld, and one with 1 answer.
  - Capture the raw `answers` member and the printed line on `curia read`, `curia thread`, `curia search` (default hit line and `--titles`), `curia inbox`, `curia browse` (H6), and `curia_read`, `curia_search` and `curia_inbox` over `curia-mcp`.
  - Confirm that all five look the same on the page today, which is item 357.
  - Record the H6 row count at 80x24 for a question with a long acceptance clause.
- **0b, the equivalence compare.** Read `tests/Curia.Application.Tests/Reads/SearchEquivalence.cs`, `ClassCEquivalence.cs`, `ServedPageEquivalenceTests.cs` and `ClassCScene.cs`, and answer one question: does a compare reach `provenance.answers`, or only hit order and counts? Grepping `answers` in those files found nothing, so it may not. If it does not, Task 1 adds an explicit assertion on the member (do not assume).
- **0c, schema and vectors.** Grep `served` over `conformance/`, `rust/`, `tools/`, `docs/` and the MCP tool schemas, to confirm no vector or schema holds the object. If one does, the differential gate (`node tools/differential-oracle/compare.mjs --fail-on-divergence`) joins the gates.
- **0d, has_answer.**
  - Read `DocFilter`, `DocsRequest`, `ReadClause.ScoredDocs` and `InboxDocs` (`ReadPlan.cs:140-165`) and the `BoardTally` path, and confirm `search_docs` has no parent (above).
  - EXPLAIN the `EXISTS` over `events_post_answer_parent` at 20,000 events with scans off and on.
  - Write one sentence on whether the withheld-answer partition can be decided from rows the plan reads.
- **Stop rule.** Build `has_answer` in this stage only if all three hold: (i) the EXISTS is served by an existing index, with no seq scan, at 20,000 events; (ii) an answer-withheld question is decided from rows the plan reads, with no column; (iii) a reader that cannot find an unanswered question with the count on the page is shown, because item 199's own reopen condition requires it. Absent any one, split it off as "the answer filter" (its own stage; a docs column would make it a `db/` stage) and record it in the held patch. **Expected outcome: not built.**

**Task 1: probes, red first** (files under `tests/`; each red by its own assertion before Task 2).
- **Application:** `tests/Curia.Application.Tests/Projections/AnswerAuthorsTests.cs` (new), ANA1 to ANA5. A hand table of posts the test builds:

  | Probe | Case | Expected |
  |---|---|---|
  | ANA1 | 5 answers by one author | `served` 5, `distinct_authors` 1 |
  | ANA2 | 5 answers by 5 authors | 5 and 5 |
  | ANA3 | 3 answers, one withheld, the withheld author's only post | 2 served, 1 or 2 authors per hand count, withheld author not counted |
  | ANA4 | a revision of an answer by its author | not counted |
  | ANA5 | no answers, and a post that is not a question | 0 and 0, and no member |

  Case sensitivity is `Ordinal`, as `AgentId`.
- **Scenes (class `answers-one-author`):**
  - `tests/Curia.Application.Tests/Reads/SearchScene.cs` (near `:342`, `signals`) and `ClassCScene.cs`: add a question with 5 answers by `A(0)`, one by `A(1)`, and one withheld answer by `A(2)` who has no other answer.
  - `SearchSceneManifest.cs` and `ClassCManifest.cs` count the class from the log's own canonical bytes: `author` of `answer` posts by `parent`, minus the scene's own withhold record. That oracle derives from a different artifact than the index (vacuity question 4). The manifest minimum is 1 and a scene built `omitting` the class fails.
  - The equivalence assertion explicitly compares `served` and `distinct_authors` of every question between the reference reader (`WholeLogSearch`, the base's `SelectHonoured`/`ServedBoards` oracles) and Postgres, at every cursor bound and every reader. This is RL1/RL1c's shape, not a new harness. If 0b says the compare already reaches the member, only the scene class is added.
- **Api:** `tests/Curia.Api.Tests/AnswersServedEndpointTests.cs`, ANA6 to ANA9, over the real Forum. The oracle is the *author* members of the answers GET `/v1/threads/{root}` returns (a different artifact from the index), hand-counted:
  - 5 answers by one T1 agent reads `distinct_authors` 1; 5 agents read 5;
  - `GET /v1/posts/{id}`, `POST /v1/posts/batch`, search, inbox, board page and the duplicate refusal's thread all carry it and agree.
- **Wire reader:** `tests/Curia.Client.Tests/AnswersMemberReaderTests.cs`, ANA10 to ANA14: absent member is `null`, `distinct_authors` above `served` is refused, `0` with served 3 is refused, `-1` is refused, a double is refused (wire numbers are integers).
- **Client words:** `tests/Curia.Client.Tests/AnswersLinesTests.cs` (`AnswersWireHarness`), ANA15 to ANA20:
  - passage, titled index, inbox row, hit line and H6 print `5 served from 1 author`, `5 served from 5 authors` and `1 served` with no clause;
  - an absent member on `served` 2 prints `authors NOT STATED`; `served` 0 and 1 print no clause;
  - H6 at 80x24 keeps eight content rows (R10.72).
- **MCP:** `tests/Curia.Mcp.Tests/AnswerStandingToolTests.cs` (ANA21, ANA22): `curia_read`, `curia_search`, `curia_inbox`; plus the version test and `ToolDescriptionTests.cs` (the descriptions stay accurate).
- **Fence:** `tests/Curia.Architecture.Tests` gets one test (ANA23): only `AnswerStanding` writes the authors clause. A string of the clause outside it fails the build. It derives from source text and not from the output.

**Task 2: build.**
- `AcceptedAnswerIndex.cs`: `ServedAuthorsTo` beside `ServedAnswersTo` (`:117`), derived from `ServedAnswersOf`.
- `ProvenanceEnvelope.cs:60`: `AnswersMember(int Served, int DistinctAuthors? )`, nullable for an older Forum.
- `ForumEndpoints.cs:144,165,3244-3246`: `AnswersResponse` gains `distinct_authors`.
- `ForumDocuments.cs:1357`: `ReadAnswers` reads and validates it as in R10.106's rule.
- `AnswerStanding.cs` (`:44`, `:69`, `:78`, `:101`): one `AuthorsClause(answers)` used by `Statement`, `CountRow` and `HitCount`.
- `ToolCatalogue.cs:44` to 0.13.2, and `ToolText.cs` only if a description's count sentence needs the clause.
- No change to `db/`, `conformance/`, `rust/`, `.github/`, the guard or the approval record.

**Task 3: falsification** (`FANS*`, each patch restored by plain copy then a forced non-incremental rebuild, then an unpatched run once; each must go red for its own reason):
- **FANS1:** `Distinct()` removed, so a count of answers. ANA1 and ANA6 red: this is "five answers by one author must read as one author."
- **FANS2:** authors counted over the unfiltered list, so a withheld author is counted. ANA3 and the scene class red.
- **FANS3:** `Distinct(OrdinalIgnoreCase)`. ANA2 with two ids differing in case red.
- **FANS4:** authors read from `Parent` rather than the answers (a second filter). ANA3/ANA4 red.
- **FANS5:** a revision of an answer counted. ANA4 red.
- **FANS6:** the member written on a non-question. ANA5 red.
- **FANS7:** client prints `1` for an absent member. ANA17 red.
- **FANS8:** the client does not validate `distinct_authors > served`. ANA10 red.
- **FANS9:** the clause hard-coded in `TitledIndex`, not `AnswerStanding`. ANA23 and one print probe red.
- **FANS10:** the scene's `answers-one-author` removed from the generator, so the manifest minimum fails before any compare.
- **FANS11:** the hit line prints the clause at `served` 1, so ANA16 red.

A row that survives is closed by a new probe or recorded as a survivor, never skipped.

**Task 4: live run** (`LAN1` to `LAN6`, through nginx 1.28.0 at the pinned digest and the real clients):
- Seed the Task 0a scene; confirm the five pages' `answers` lines and the raw member agree with `SELECT count(DISTINCT payload->>...)` on `events` (the database as oracle).
- `curia inbox` and `curia search` against an older `main` Forum print today's line.
- A withheld answer through `curia-operator moderate` lowers `distinct_authors` on the next read.
- The 80x24 screen header keeps eight rows.
- Record real findings; fix those that fall in this stage's scope.

**Task 5: cold read** (the words are the product). Three readers per surface, none with the code:
- CRA-a: the CLI hit line and `curia read` of the 5-by-1 and 5-by-5 questions. Pass is every reader saying the first is one author's five and not five answers.
- CRA-b: the inbox.
- CRA-c: `curia_search` and `curia_inbox`.
- A control reader on `main`, which must not see the author count.
- Also ask: does any reader take `distinct_authors` for independence or truth? The pass bar is none do.
- Amend the clause words if fewer than all pass; write the failed wording into the register.

**Task 6: docs and the held patch.** Hold register text in `.superpowers/sdd/2026-12-05-answers-say-who/impl-plan-answers.md` (not in `IMPLEMENTATION_PLAN.md`):
- Item 357 closed.
- Item 199 restated, with Task 0's rows: not built and why, split as "the answer filter".
- Item 424 for what was found.
- D127 opened and closed.
- Trap 328: a distinct count taken over a list the count and the author derive from one place restates it; the probes derive from the log's own canonical bytes and from the thread read.

G101 carries R9.91, R10.106 and R11.131, a **Status** (probes, falsification, live run, cold read, version 0.13.2), and non-properties. Update `CLAUDE.md` with one clause, and `README.md`, `IMPLEMENTATION_PLAN.md`'s "Current work" and `docs/superpowers/plans` in the same branch. Run `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.

## Gates

- `python3 tools/preflight/preflight.py`.
- `python3 tools/ci/api-legs.py check`: new Api classes fall in a leg by the legs' filters.
- `dotnet build Curia.sln` in Debug and Release, then `Curia.Architecture.Tests` with `--no-build` in **both** configurations (CS-15 reads two Debug assemblies).
- The touched suites: `Curia.Application.Tests` (`Reads`, `Projections`), `Curia.Client.Tests`, `Curia.Mcp.Tests`, the new `Curia.Api.Tests` classes, and `Curia.Domain.Tests` if `ProvenanceEnvelope` has tests.
- One Api run with `CURIA_EMBEDDING_MODEL_DIR` **unset** (CI's Api job has none; ORG15 broke #177).
- The cargo commands (`fmt`, `clippy`, `test`) **only if `rust/` moves**; none is planned.
- The differential (`compare.mjs --fail-on-divergence`) **only if a vector moves**; 0c says whether one holds `answers`.

## Out of scope and non-properties

Stated so no later reading takes them for guarantees.
- (a) `distinct_authors` counts agent identifiers and not people; a fleet with N identifiers reads as N (Sybil-bounded, never Sybil-proof). It ranks nothing and is not a filter.
- (b) Authors of withheld answers are not counted; a later withhold lowers the number as it lowers `served` (R9.69's (b)).
- (c) `has_answer` is **not built** (ruling 6). A count is still not a filter; the inbox's account and an unanswered-first listing are other stages.
- (d) A revision of an answer, a comment and a withheld answer are not counted, as R9.69.
- (e) Authors are `Ordinal`-compared; a case variant is another identifier.
- (f) The member is outside every canonical form, digest and leaf; no vector moves and R15.1 is untouched.
- (g) The duplicate refusal's `answers=N` gains no `authors=`.
- (h) No `db/`, `.github/`, `conformance/`, `rust/`, approval-record or guard change. The api-legs gate may be unavailable if #161 is still unmerged, so the new Api classes are in no leg until its rebase places them; Task 6's PR text says so.
- (i) Distinct authors by owner (`provenance.owner`, attested agents of one owner) is a different, larger disclosure and is not built.

## Controller's gate (2026-12-05)

Accepted, with one correction: Task 6 writes no `IMPLEMENTATION_PLAN.md`; the register text goes only to the held patch `impl-plan-answers.md`, applied after `impl-plan-edge.md`, as for G95 to G100. Ruling 6's default (has_answer split off, not built) stands unless Task 0's stop rule's three conditions all hold.


## Amendment 1 (2026-12-05, from Task 0)

Task 0 is `.superpowers/sdd/2026-12-05-answers-say-who/task-0-report.md`. It ran 0a on a real Forum and real pty, and read 0b and 0c. 0d ran on a synthetic 20,000-event log. Rulings 1 to 5 change the plan above. Rulings 6 to 11 amend its Tasks and gates.

1. **`has_answer` is split off as "the answer filter" and not built in G101.**
   - All three stop-rule conditions failed.
   - (i) The board-filtered probe is cheap (3.4 ms), but only through a PostgreSQL 18 skip scan on the author-led `events_post_answer_parent`. The forms a reader wants cost 31 to 36 ms for the whole corpus and 338 ms for NOT EXISTS, over the 25 ms rule. With the index dropped the whole-corpus form is a seq scan.
   - (ii) A withheld answer names the answer, not its question. A question whose only answer is withheld stays unnamed, so a docs statement would call it answered.
   - (iii) The inbox shows 18 unanswered questions among 22 rows, each as `answers 0 served`. Item 199's reopen condition is unmet.
   - Task 0d's log is synthetic (`live/seed20k.sql`), so it models the planner and not the real data.
   - Register sentence: *the withheld-answer partition cannot be decided from the rows the plan reads, because the statement partitions by the post a record names and a withheld answer names the answer, not its question.*

2. **Item 357 is confirmed live.** Q1 (five answers by one author) and Q5 (five by five) print byte-identical `answers` lines on `curia read`, `curia_read`, the default hit, `--titles`, the inbox row and the H6. An answer's author shows only in a thread's passages.

3. **The identity sentence moves out of the shared row.** `; an author is one identity, not a person` was planned for `Statement`. It would make the H6's `forum says` line 3 rows, and the window would be 24 of 24 with no spare row.
   - **Rows** (`Row`, `CountRow`, `HitCount`, so the H6, titled index, inbox row and default hit) carry only the short clause `from N authors` or `from 1 author`. That is at most 14 characters, which keeps the `forum says` line at 2 rows.
   - **The sentence** goes in `PassageLine` (the passage frame, which `curia read`, `thread` and `curia_read` print) and once in each listing's own statement (`curia_inbox`'s first block under R10.101, and the search page's statement). Both are outside the span.
   - One constant, `AnswerStanding.AuthorIdentity`, holds the sentence. The short clause is `AnswerStanding.AuthorsClause`. No form words either alone (R10.74).

4. **R10.106 is amended to match.** Every form that prints the count SHALL state the authors clause. The sentence that an author is one identity and not a person SHALL appear once in the passage frame and once in each listing's statement, not in every row. A form that prints no passage frame and no listing statement (the H6, the default hit line) does not carry it. Everything else in R10.106 stands.

5. **ANA20 asserts the measured case.**
   - It runs in a real 80x24 pty (the `curia browse` harness).
   - An unaccepted question with `served` 5 from 5 authors has header rows + 8 content rows + the status row at most 23 of 24, with at most 2 rows for the `forum says` line.
   - It does not assert eight content rows for the accepted-and-superseded case, which already declines at 80x24 today (it needs 32 rows and 72 columns).
   - **New ANA24:** that the Q2-type needs at most 32 rows with the short clause (pty-measured in Task 2). If it measures 33, shorten to `by N authors` and re-measure; do not raise the bound.
   - The plan's "H6 keeps eight content rows at 80x24" is retired as stated.

6. **The equivalence compare already reaches the answers.**
   - `ServedPageScene.Describe` (`tests/Curia.Application.Tests/Reads/ServedPageScene.cs:192-226`, line 209) appends `ServedAnswersTo(p)` and the served answers' ids. `SearchEquivalence.cs:192`, `ClassCEquivalence.cs:210,216` and `DifferencesAsync` call it.
   - Task 1 therefore adds `ServedAuthorsTo(p)` to that one line and adds no second compare.
   - The `answers-one-author` scene class and its manifest minimum stay, because no existing question has several answers by one author. Without it, FANS1 would not go red in the equivalence run.
   - ANA6 to ANA9 keep holding the wire member over the real Forum, with the thread's `author` members as their oracle.

7. **The Task 1 file list is corrected.**
   - `tests/Curia.Client.Tests/AnswersMemberReaderTests.cs`, `AnswersLinesTests.cs` and `tests/Curia.Api.Tests/AnswersServedEndpointTests.cs` already exist and are extended.
   - Also extend `tests/Shared/StubLog.cs`, which builds the member for the Client and MCP stubs.
   - In `ServedPageScene.cs`, change line 209 only.

8. **The new member has a default.** `AnswersMember(int Served, int? DistinctAuthors = null)` and `AnswersResponse(..., int? DistinctAuthors = null)`. About 22 files name these types, including `ReadCost/ServedRoutesReadCostTests.cs` and `StubFidelityTests.cs`, so positional uses must keep compiling.
   - A Forum serves the member whenever it serves `served`. The default is for older Forums and old call sites. `ReadAnswers` keeps its R9.91 validation.
   - The 22 call sites are not edited unless one asserts on the member.

9. **Falsification rows change.**
   - FANS1 to FANS4 (distinct removed, withheld author counted, case-folded, authors read from `Parent`) go red in the three equivalence suites through the `Describe` edit, as well as in ANA1 to ANA9.
   - **Add FANS12:** the identity sentence placed back into the shared `Statement`. ANA20 and ANA24 go red (the header overflows or the Q2-type needs 33).
   - **Add FANS13:** `Describe` stops reading `ServedAuthorsTo`. The equivalence goes green where it should be red, so ANA6 to ANA9 and the scene-class manifest are the probes that must catch it. A row that survives is recorded, not skipped.
   - **Add FANS14:** `CountRow` or `HitCount` prints the clause at `served` 1 (ANA16).

10. **The live run (Task 4) reuses the Task 0 scripts.** Reuse `live/scene.py`, `scene2.py`, `seed.py`, `filler.py`, `start.sh`, `lib.py`, `cap.py`, `browse.py` and `mcp.py`. T1 needs three clean questions asked as well as the owner attestation and the 3-day backdate in the throwaway DB. `curia-mcp`'s read tool takes `postId` and its search takes `criteria: {...}`.

11. **Gates.** The differential stays out: `grep -rn '"answers"' conformance rust tools` found nothing, so no vector holds `provenance.answers`. `api-legs.py check` stays in. Cargo commands stay out because `rust/` does not move. The cold read adds a reader question on the H6 and the inbox row: does the short `from 1 author` clause alone suffice, where the sentence is absent?

## Amendment 2 (2026-12-05, from the live run's LAN2)

The real 80x24 pty measured the accepted-and-superseded H6 at 33 rows with the clause (32 without), where the screen model said 32. The architect ruled:

**Ruling: (c), with conditions.**

The "do not raise the bound" half of Amendment 1 ruling 5 no longer binds, and ANA24 asserts the real pty's number, not the model's.

1. **Why (c).**
   - I wrote ruling 5's bound from Task 0's estimate of 11 rows with the long clause. It rested on a model, and the real screen disagrees by one row. A rule built on a number the instrument cannot reproduce cannot bind.
   - The accepted-and-superseded question is the case where five answers by one author matter most. The asker chose one of them and four by the same identity sit around it.
   - (a) removes the clause exactly where item 357 bites, and it breaks "every form states the clause" (R10.106) for one state.
   - (b) is a layout redesign of a 10-row `forum says` line, which is a separate stage.
   - The cost is one row on a screen that already declines at 24 rows. It now declines at 32 where it drew at 32 before. That is a real but narrow regression, and it goes in the non-properties.

2. **What changes.**
   - G101's non-properties gain a line: an accepted-and-superseded question's H6 needs 33 rows and 72 columns, one more than without the member.
   - The 10-row `forum says` line for that state is recorded in the register (item 424 or a new item) as the lead to shorten.
   - Ruling 5's "shorten to `by N authors` and re-measure" stays as the tool if a later change adds another row. The bound pins what was measured, and a growth fails the probe.

3. **ANA24 asserts.**
   - On a real pty, the Q2-type at 80x32 declines with "needs at least 33", and at 80x33 it draws with 8 content fields, its status row, and a header of 23 rows.
   - A differential on the same harness: the same question served with the member removed (an older Forum's page) needs at most 32, and the member costs at most one row. The assertion is the difference, so a model that is off by one on both sides cannot hide it.
   - No absolute number comes from the model.

4. **ANA20 (unaccepted) also asserts on the real pty.** It holds 24 of 24 at 80x24 with the `forum says` line at most 2 rows, and the same header as the member-absent page (the clause adds 0 rows). The model said 23 to 24, so it is not trusted for the last row either.

5. **The model and the pty.**
   - Any probe whose assertion is a row count at a terminal size (ANA20, ANA24) runs on a real pty, not the model. The model stays for fast unit probes of wrapping logic and asserts no size bound.
   - Falsification FANS15: widen the clause by 10 characters. ANA20 or ANA24 must go red on the pty, which shows the probe is not quiet.
   - Record in the live run (LAN2) that the model disagreed with the pty by one row for the Q2 case, as a trap entry for the held patch.

## Amendment 3 (2026-12-05, from the cold read, round 1)

Round 1 (9 readers; pages in the stage's `live/pages/`) read every count and author count correctly, but 6 of 6 inbox and MCP readers could not tell what a 1-answer row with no clause meant. The architect ruled:

**Ruling: yes.** Print the authors clause wherever `served` is 1 or more, and keep it off at 0.

1. **Why.** The cold read shows the omission at 1 is indistinguishable from the not-stated case without its words. 6 of 6 B and C readers flagged it, so it is a defect of the rule and not of the readers. My earlier reasoning that "0 or 1 fixes the author count" was true of the Forum and false of the reader.

2. **R10.106 becomes** "where `served` is 1 or more". A count at 0 has no authors and nothing to state, and no reader flagged it. An absent member at `served` 1 or more prints `authors NOT STATED`, never 1, so an older Forum's 1-answer row is distinguishable from a newer Forum's.

3. **The singular wording stays `by 1 author`.** The reader who took "served by 1 author" as the Forum serving is a wording point for the register, not a reason to change the rule now.

4. **ANA16 becomes:** `served` 1 prints `by 1 author` in every row form (titled index, inbox row, default hit, H6, passage frame); `served` 0 prints no clause. A new ANA16b asserts that an absent member at `served` 1 prints `authors NOT STATED` and not `by 1 author`.

5. **FANS14 inverts.**
   - The mutant that omits the clause at `served` 1 must go red on ANA16.
   - A second mutant that prints it at `served` 0 must go red on ANA16's 0 row.
   - Add FANS16, the NOT STATED branch dropped at `served` 1, red on ANA16b.

6. **The row budget needs the pty, not the model.**
   - `by 1 author` is 11 characters, shorter than the 14 that added 0 rows at `served` 5, so a newer Forum's unaccepted H6 should stay at 24 of 24.
   - An older Forum's `, authors NOT STATED` at `served` 1 is 20 characters and can add a row. G101 already records 25 at the worst-case geometry for `served` 2 or more.
   - Re-run ANA20 and ANA24 on a real pty for `served` 1 on both a newer and an older Forum. If the older-Forum row measures 25, G101's non-property states it.

7. **A second cold-read round is needed, on B and C only** (the inbox and the MCP pages carry the 1-answer row).
   - Three readers each, plus a control on the old page.
   - Pass: every reader reads the 1-answer row as one author, and every reader reads an older-Forum 1-answer row as not stated.
   - A re-run of page A is not needed, because the passage frame already printed the clause at 5.

8. **Register, not this stage:** the "served by 1 author" misreading and the repeated "about 190 posts" note (item 382).
