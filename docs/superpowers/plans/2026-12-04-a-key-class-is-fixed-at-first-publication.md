# A key's class is fixed at its first publication: register item 296 (errata G97)

Suggested name: `docs/superpowers/plans/2026-12-04-a-key-class-is-fixed-at-first-publication.md`. I wrote no file and ran no state-changing command. I used only reads (`grep`, `sed`, `git diff --stat`, `ls`, one `python3 -c` print).

## Corrections and findings from reading (these change the item's own closure)
- **The register's closure is not the right one.** Item 296 (`IMPLEMENTATION_PLAN.md:7788`) proposes "R6.62's class fixed at first publication for the declaration key too, which moves vector 29, `LifecycleFold` and the Rust verifier". R6.66 (errata line 13403) already fixes the class at first publication for the operator key: a `log.key` or `log.declaration-key` entry that publishes a key an earlier operator entry lists "holds no position", and "none of the three SHALL be published in a class it was not first published in". The declaration key against a later `log.key` is the one pair that rule leaves out. `PublishedKeys.cs`'s own comment says so: "The relation between a log key and a declaration key is not changed (PR N's vector 29; register item 296)".
- **The fix is one more standing, in the one function every C# path calls.** `PublishedKeys.Decide` (`PublishedKeys.cs:110-143`) is called by `ActaProjector.cs:328` (which feeds `DeclareCompromise`'s `wholeLog.Keys`), `ActaRouteRead.cs:104`, `LifecycleVerifier.cs:77` and `:98`, and the publishers. A `log.key` that repeats an earlier declaration key's `kid` or public key holds no position, so it is not in `keys`. The verb's check (`DeclareCompromise.cs:96-99`) and the fold's check (`LifecycleFold.cs:302`) then see no such log key. Neither needs an edit.
- **There are two Rust re-implementations of that decision, not one.** `rust/curia-testis/src/lifecycle.rs:1098-1122` (`Published::read`) and `operator_acts.rs:452-495` (`OperatorKeys::read`) both read the log's key entries themselves. C# has `Decide` alone. A divergence between them is the thing the differential gate catches.
- **Both folds already read log keys positionally.** `LifecycleFold.cs:302` and `lifecycle.rs:1136-1141` use `LogIndex < index`, so a republication after a declaration already does nothing (vector `declaration-key-is-a-log-key-published-after-it`). The harm is the span between the declaration key's publication and a declaration. In that span the verb refuses, and a hand-signed declaration appended later is skipped `declaration-key-is-log-key`.
- **One existing honoured vector flips by design.** `conformance/honoured/declaration-key-is-also-a-log-key` is the declaration key at 2, a log key at 3 and a declaration at 4, expected `skipped`. Under the fix it is `honoured`. The generator (`tools/GenerateEnvelopeFixtures/LifecycleCases.Honoured.cs:507-515`) is reshaped to log key first, declaration key second. That still skips, which keeps the relation the item leaves alone. The new vectors carry the republication.
- **The stack's files overlap this stage's.** `git diff --stat origin/main..the-words-say-what-happened` shows the stack touching `PublishedKeys.cs`, `Curia.Operator/Program.cs` and `conformance/index.json`. `main` is therefore not safe, and the errata, `CLAUDE.md` and `IMPLEMENTATION_PLAN.md` are edited by every PR in the stack.

---

Written 2026-12-04 by the architect from the working tree. **Base: branch `the-words-say-what-happened` (#212, errata G96), the top of the stack #212 -> #209 -> #203 -> ... -> #189.** New branch `a-key-class-is-fixed`, from #212's tip. Stage directory `.superpowers/sdd/2026-12-04-a-key-class-is-fixed/`. The register patch is `impl-plan-class.md` there, held and never applied by this plan. Alpha, so nothing migrates.

## What this is
One rule. A key's class is fixed at first publication, and a `log.key` entry that republishes a declaration key's public half holds no position (R6.75). It closes the one-`INSERT` lever on `curia-operator compromise`.

| layer | today (file:line read) | after |
|---|---|---|
| `curia-operator compromise` | refuses `curia/keys/declaration-key-is-log-key`, appends nothing, if any log key in the whole log matches the signer by `kid` or bytes (`DeclareCompromise.cs:96-99`) | decided from the listed log keys, which no longer include a republication |
| C# fold | skips a declaration if a log key at an index below its own matches (`LifecycleFold.cs:302`) | unchanged text; the republication is not a log key |
| Rust folds | `lifecycle.rs:1136-1141`; `Published::read` lists every `log.key` that repeats no earlier `log.key` kid (`:1115`) | `Published::read` skips a `log.key` that clashes with an earlier listed declaration key |
| `sign-head` | refuses a log key that is an operator key (`Program.cs:654`) and nothing for a declaration key | refuses a log key already published as a declaration key |

**Not taken:** D127, R7.38, R10.106, R11.130 and EventId 7038 (no Forum route, no client words, no log row). **Take:** `G97`, `R6.75`, `item 420`, trap 324 (candidate). The first-free line after the two held patches is `D127, G97, R7.38, R10.106, R11.130, EventId 7038, item 420, trap 324`. R6.75 is the first free R6 number (errata's highest is R6.74; the register's first-free line, `IMPLEMENTATION_PLAN.md:15`, says R6.75). Task 1 re-greps immediately before writing; if another writer holds one, stop and renumber in place.

## Task 0 (measure before building; `task-0-report.md`; changes no tracked file)
Build the harness in the scratchpad or under `.superpowers/`. Never in the tree.
1. **The harm on the current tree, verb.** Use `DeclareCompromiseTests`'s `ChainAsync` and `DeclareAsync` scaffold (`DeclareCompromiseTests.cs:31`, `:101-115`). Publish a declaration key D, append a `log.key` carrying D's public half under D's `kid` (then a second variant: D's bytes under another `kid`; a third: D's `kid` with other bytes). Call the verb. Record exit, error type, and that the stream is unchanged. Expected: `declaration-key-is-log-key` every time.
2. **Which rule decides, by fold.** Append a declaration by hand after the republication (the honoured generator's `AddHonouredDeclaration`). Run the C# fold (`LifecycleVerifier`), the Rust `honoured` (through a vector export) and `curia-testis` over the same log. Record each verdict and predicate. Also record a declaration appended before the republication (expected honoured, as vector 48 says).
3. **Live, real process.** Run in an export with the guard lifted in the export only, against a throwaway Postgres: `publish-declaration-key`, a direct `INSERT` of the `log.key` row as the credential holder, then `curia-operator compromise`. Record exit 2 and `count(*)` of `events` before and after. Then `GET /v1/log/jwks`: record `keys` listing the republication at its `log_index` and `declaration_keys` listing D.
4. **Who can do it.** Confirm no route appends `log.key` (read `ForumEndpoints.cs`); the lever is the database credential's `INSERT`, which R12.18 already says can append any entry. Record that no signature is needed (item 273: `log.*` rows are unsigned).
5. **The Rust and C# key deciders, before the change.** On one generated log, compare C# `PublishedKeys.Decide` against `Published::read` and `OperatorKeys::read` for a `log.key` that matches an earlier operator key. `Published::read` does not apply operator-class standing at all. Record whether a divergence exists today; if so it is a separate lead (item 420), not this stage's work.
6. **Which tests pin the old relation.** Grep and list: `PublishedKeysTests.cs`, `OperatorKeysProbes.cs`, the honoured corpus readers (`HonouredFamilyTests.cs`, `rust/curia-testis/tests/honoured.rs`), `DeclarationKeyConformanceTests.cs`, the count pins (`conformance/index.json` honoured 66).

**Stop rule.** Stop and report, changing nothing, if:
- (a) step 1 does not refuse in some variant, or step 2 shows a fold honouring a declaration after the republication (the premise is wrong);
- (b) any route appends `log.key` without the database credential (the harm is then larger and the owner is asked);
- (c) a head that verifies today stops verifying under the planned rule on the pinned vectors (the rule would unlist a real log key);
- (d) step 5 shows the two Rust deciders and C# disagree on a case this rule must touch, so the three cannot be brought to agree in this stage;
- (e) another writer holds an identifier above.

## Design (rulings)
1. **One standing, not three edits.** `PublishedKeys.Decide` gains `Standing.DeclarationKeyClass`. A `log.key` entry that reads as a key holds no position when an earlier `log.declaration-key` entry that holds a position has the same `kid` or public key. Checks run in the existing order: repeats a `kid`, then operator class, then declaration class. A positionless entry is not added to the held lists, so it blocks nothing later. The relation the other way is unchanged: a declaration key published after a log key stays listed and fails R6.62's check (vector 29, the publishers' refusal).
2. **The Rust deciders mirror it.** `Published::read` skips such a `log.key`. `OperatorKeys::read` keeps declaration keys in their own list and skips such a `log.key`, so no later operator entry clashes with a key that holds no position.
3. **`sign-head` refuses, like the operator case.** A log key already first published as a declaration key is refused before anything is appended or signed, exit 2, error type `curia/keys/log-key-is-declaration-key`. Without it, publishing such a key would append a `log.key` row that holds no position, and heads under it would verify under no listed key.
4. **Readers of a served key set are not changed.** They read the listing as the Forum serves it. A set that lists the key as a log key at a position below a declaration still fails the declaration, as R6.62 says. This is a non-property (a).
5. **The wire does not change.** No log row, event type, envelope, `db/` or client word changes.
6. **Vectors.** Alpha, so the existing case is regenerated in place, and never from a clean directory (errata G78: a clean run re-signs 24 ES256 cases). The new cases are in the honoured family, because a family is decided from the log's own rows.

**Requirement text (drafted; Task 1 re-reads the errata immediately before writing):**

```
**R6.75** A `log.key` entry that reads as a key SHALL hold no position, and so publish no key, when an earlier `log.declaration-key` entry that holds a position lists a key with the same `kid` or the same public key (R6.62's closed form, compared as R6.66 compares them). A log key and a declaration key are then never the same key by a later entry: the class is the one under which the log first published the key. R6.62's check that a declaration key is not a log key, and the relation of a declaration key published after a log key, are unchanged. The operator's tool SHALL refuse to publish a log key that the log first published as a declaration key, before it appends or signs anything, exit 2, `curia/keys/log-key-is-declaration-key`. The reason: a declaration key is what an owner reaches for in an emergency, and one `INSERT` of its public half must not be able to refuse that declaration; the class is fixed at first publication, as R6.66 already fixes it for the operator key, so that republishing a key in another class cannot retroactively unmake what it signed or prevent what it would sign.
```

`R6.66 (rev.)`: its last sentence "none of the three SHALL be published in a class it was not first published in" is now true for the declaration key against a later log key as it was for the operator key.

## Tasks

**Task 1: the numbers and the errata skeleton.** Re-grep immediately before writing: `G97`, `R6.75`, `item 420` and `trap 324` in the errata, the register, `README.md`, `CLAUDE.md` and both held patches. Write G97's entry (Location, how it surfaced, argument, requirement text, Revisions table, Status placeholder) after `## G96` (errata line 14918). Changes only the errata. `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py` exit 0.

**Task 2: probes red first, on the unchanged tree.** Add to `tests/Curia.Application.Tests/Credentials/`:
- `PublishedKeysTests`: KC1 a log key repeating a declaration key's bytes holds no position; KC2 by `kid`; KC3 a log key with a different `kid` and bytes holds one (a distinct key is not touched); KC4 the reverse order is still listed (a declaration key after a log key, unchanged); KC5 a positionless log key does not block a later operator key with its other bytes.
- `DeclareCompromiseTests`: KC6 the verb signs and appends after a republication, in the three variants of Task 0 step 1; KC7 it still refuses a declaration key that was a log key first.
- `LifecycleVerifier`-level KC8: a hand-signed declaration after the republication is honoured.
- Operator tests: KC9 `sign-head` refuses a log key that is a declaration key, exit 2, nothing appended.
Run on the unchanged tree and record each red for its own reason (KC4 and KC7 green by design). Task 3 turns the rest green.

**Task 3: the implementation.** `PublishedKeys.cs` (the standing and its summary comment, which stops saying the relation is unchanged), `Curia.Operator/Program.cs` near `:654` with `KeyActErrors.LogKeyIsDeclarationKey` in `KeyActs.cs` beside `LogKeyIsOperatorKey`, and its mapping in the operator and `ForumEndpoints.cs:3802` lists if a 5xx/4xx mapping table names the sibling. `dotnet build Curia.sln` warning-free; the Application, Architecture (`WholeLogReadFenceTests.cs:156` keeps `PublishedKeys.Decide(` in the route's source) and Operator tests pass.

**Task 4: vectors, C#, Rust and the differential gate.**
1. `LifecycleCases.Honoured.cs`: reshape `HDeclarationKeyIsAlsoALogKey` (log key at 2, declaration key at 3, declaration at 4, still `skipped declaration-key-is-log-key`). Add, from the construction and never by running a verifier: `log-key-republishing-the-declaration-key-holds-no-position` (declaration key 2, `log.key` same bytes and `kid` at 3, declaration at 4, `honoured`), `log-key-with-the-declaration-keys-kid-holds-no-position` and `log-key-with-the-declaration-keys-bytes-under-another-kid-holds-no-position`. Honoured goes 66 to 69. Regenerate in place; the 139+ existing case directories stay byte-identical except the reshaped one.
2. One `conformance/operator-acts/` case: an operator key whose bytes only a positionless log key listed, which holds a position (the Rust `OperatorKeys::read` mirror, ruling 2). Only if Task 0 step 5 shows the two readers could disagree on it.
3. Move the count pins (`conformance/index.json`, `HonouredFamilyTests.cs`, `rust/curia-testis/tests/honoured.rs`, `ReaderVectorAgreementTests.cs`) and the comments that state a count. Find every site by grepping the old figure and the family's literal, as G80 did.
4. Rust: `lifecycle.rs` `Published::read` and `operator_acts.rs` `OperatorKeys::read`. First `rustup update stable` (CI's clippy is the newest stable). Then in `rust/curia-testis`: `cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings`, `cargo test --locked`. Add the named reader fact in `tests/honoured.rs`, as NKA3 was.
5. Build both differential endpoints (`dotnet build tools/Curia.Differential/Curia.Differential.csproj -c Release`; `cargo build --release --bin curia-differential`), then `node tools/differential-oracle/compare.mjs --fail-on-divergence`. Exit 0. Read the honoured partitions it prints and record the new counts.

**Task 5: falsification (rows FKC1 and on; each has a named killing probe, red for its own reason, restore by plain copy and rebuild `--no-incremental`, then an unpatched run).**
- FKC1 the standing deleted (KC1, KC6, KC8 and the three new vectors red).
- FKC2 the kid arm deleted (KC2 and the kid vector red).
- FKC3 the bytes arm deleted (KC1 and the bytes vector red).
- FKC4 the standing applied to a declaration-key entry after a log key, the wrong direction (KC4, the reshaped vector and vector 29 red).
- FKC5 the standing applied to a log key unconditionally, whatever came before (KC3 red).
- FKC6 a positionless entry still added to the held list (KC5 red).
- FKC7 Rust `Published::read` unchanged (the new honoured vectors and the differential red).
- FKC8 Rust `OperatorKeys::read` unchanged (the Task 4.2 vector, if built, red).
- FKC9 the `sign-head` refusal deleted (KC9 red).
- FKC10 the refusal placed after the append (KC9's row count red).
- FKC11 the new standing placed before the repeat check (a probe that a repeated declaration-key `kid` is not double listed).
- FKC12 R6.62's check in the verb deleted, so `declaration-key-is-log-key` is never refused (KC7 red; this shows KC6 cannot pass vacuously).
Expect an equivalent or survivor to be named, not hidden; close it with a probe or record it as item 420.

**Task 6: the live run (LKC1 and on; export with the guard lifted in the export only, the tree untouched).** Repeat Task 0 step 3 on the built tree: the republication is inserted, `GET /v1/log/jwks` no longer lists it in `keys`, `curia-operator compromise` appends the declaration (exit 0), `curia keys` and `curia verify` of a post by the compromised key exit 9 (disputed), and `curia-testis log author` exits 4 on the same documents. Then `sign-head` with a log key that is the declaration key exits 2 and appends nothing. Record `count(*)` before and after each step. Then drop every `curia_e2e_*` database and role.

**Task 7: no cold read.** No word a reader sees changes: the one new error is an operator refusal and the readers' words are untouched. If Task 3 adds any printed sentence beyond the error's title and detail, run a three-reader cold read on it and amend this plan.

**Task 8: docs and the register patch.** Update `CLAUDE.md` (the status paragraph: one paragraph for G97 in the file's own style, including its non-properties), `README.md`, G97's Status (the four states, falsification, the live run) and `IMPLEMENTATION_PLAN.md`'s "Current work" in the same branch. Write `.superpowers/sdd/2026-12-04-a-key-class-is-fixed/impl-plan-class.md`, a patch to apply after the two held ones: item 296 closed in place, new item 420 (leads), trap 324 candidate, and the first-free line (`D127, G97+1 = G98, R6.76, ...`). Scrub username-bearing scratchpad paths from every doc before committing.

## The four states, claimed before the run
- **R6.75, specified:** yes, once Task 1 writes it. **Implemented:** `PublishedKeys.Decide`, the two Rust deciders and the `sign-head` refusal. **Discharged:** KC1 to KC9 and the honoured vectors read by C#, by Rust and by the differential. The vectors are written from the construction and the readers are two independent implementations. **Falsified:** FKC1 to FKC12.
- **Weakest link.** KC1 to KC8 are Application tests that derive from `PublishedKeys` itself (vacuity question 4). The vectors are the independent check, so the falsification must show the vectors alone go red when the Rust deciders are reverted (FKC7).

## Vacuity check on the plan itself
- **Question 3:** a missing standing must not read as a deliberate "this log key is fine". KC1 and KC6 together fail if the republication is listed.
- **Question 2:** the reshaped vector keeps the "log key first" ordering green, so the relation the item leaves alone cannot pass vacuously because the new rule swallowed it (FKC4).
- A declaration after the republication being honoured is asserted by two readers and the verb.

## Gates (Task 9; in this order)
1. `dotnet build Curia.sln` in Release and in Debug, 0 warnings.
2. `dotnet test tests/Curia.Architecture.Tests --no-build --configuration Release`, then the same with `--configuration Debug` (CS-15 reads Debug output).
3. The touched suites: `Curia.Application.Tests` (credentials, operator acts), `Curia.Operator` tests, `Curia.Canon.Tests` vector tests, `Curia.Client.Tests` conformance readers.
4. `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.
5. The three cargo commands (Task 4.4) and the differential gate (Task 4.5).
6. `python3 tools/ci/api-legs.py check`.
7. An Api run with `CURIA_EMBEDDING_MODEL_DIR` unset, the classes that touch key listing or the operator (jwks, heads, `HeadsSignedUnattendedTests.cs`, the lifecycle routes). CI's Api job has no model directory.
8. `python3 tools/preflight/preflight.py` last, immediately before the push (about 4 minutes).
No `ci.yml` change; if one is needed, stop, it is the owner's.

## Out of scope and non-properties
- **(a)** A reader of a served key set that lists a declaration key's public half as a log key between the two entries reads it as a log key and fails the declaration. Only a Forum that serves such a set does that; the Forum built here does not. Not changed.
- **(b)** **Class squatting is not closed and not made worse by kind.** A holder of the database credential who knows a key's public half before its owner publishes it can publish it first in a class of their choosing. For a log key the new standing is the first lever on the log's own head key: a `log.declaration-key` row carrying the head key's public half, appended before that key's `log.key` row, makes the log key hold no position. R6.62's "first declaration key published is the declarer" (G68 non-property (b)) is the same class. The defence is the owner publishing each key before announcing it, and `sign-head` refusing, not this rule. Record as a lead, not a gate.
- **(c)** The declaration key published after a log key stays a declaration key that fails its check (R6.62, vector 29). It is not made positionless; that would move six lifecycle vectors for no harm the item measured.
- **(d)** The rule is over `kid` and public key as R6.66 compares them; an off-curve key is compared as written.
- **(e)** Item 273 (`log.*` rows are unsigned), item 293 (the planted root), the guard's lift, and items 362 and 364 are not touched.
- **(f)** Whether the Rust `Published::read` lacks the operator class's standing (Task 0 step 5) is a separate finding, filed as item 420's lead if found.

## Controller's gate (2026-12-04)

Accepted, with one correction: Task 8 does **not** edit `IMPLEMENTATION_PLAN.md`. It carries #205's catch-up, which waits on #161, so this stage's register text goes only into the held patch `impl-plan-class.md`, applied after `impl-plan-enr.md` and `impl-plan-words.md`, as the two previous stages did. Non-property (b) is accepted as the architect states it: the new standing opens squatting of the log key only before its own publication, and the owner publishes each key before announcing it.


## Amendment 1 (2026-12-04, from Task 0)

Task 0 returned GO and no stop rule fired. I read `task-0-report.md` and `Program.cs:680-692`. These rulings replace the plan's text where they differ. I edited no file.

**Ruling 1 (Rust `Published::read` divergence): close it in this stage.**
- Task 0 found `lifecycle.rs` `Published::read` applying no operator-class standing, so it diverges from C# `PublishedKeys.Decide` on three operator-class logs. Example: operator key, then a declaration key with the same bytes, then a declaration signed by it. C# skips the declaration and Rust honours it. No vector pins this, so the differential is green.
- The standard here is that C# and `curia-testis` agree, and alpha allows the vectors to move.
- I am already editing that function for R6.75. Leaving it half-mirrored would repeat the defect class this stage closes: a rule written in one decider of three.
- C# is the side R6.66 specifies, so Rust moves to C#, never the reverse.
- **Rust change:** `Published::read` reads `log.operator-key` entries with `OperatorKeys::read_key`, which already exists. A `log.key` or `log.declaration-key` entry that clashes (same `kid` or same public key) with an earlier held operator entry holds no position, per R6.66. The R6.75 standing is applied after it.
- **Vectors:** one honoured vector for each of the three logs in `task-0-report.md` lines 41-45 (`cases/`, `raw/s5-*`). Their expected verdicts are written from R6.66's construction and never by running Rust. The control (declaration key, then operator key, same bytes) stays as a fourth vector and stays honoured.
- Honoured therefore goes 66 to 72. That is three R6.75 vectors, three operator-class vectors, and the reshaped `declaration-key-is-also-a-log-key` unchanged in count.
- **Falsification row FKC13:** revert only the operator-class half of `Published::read`. The three operator-class vectors and the differential go red, and the R6.75 vectors stay green.
- This reverses the plan's non-property (f). I discard "filed as item 420's lead". Item 420 keeps only its other leads.

**Ruling 2 (pin sites and `LRV42_B`).**
- Task 2 adds **KC6b**: `DeclareCompromiseTests.cs:361` (`LRV42_B`) is rewritten. It currently asserts `declaration-key-is-log-key` after a log key under another `kid` is planted after the declaration key.
  - New expectation: the verb signs and appends.
  - A new sibling `LRV42_C` keeps the refusal for the case that is still refused: the log key published before the declaration key.
  - `LRV42_B` is red on the new tree by design. Task 3 does not "fix" it back.
- Task 4.3's pin list gains `HonouredVectorTests.cs:104`, `vectors.rs:786`, `:846` and `:851`, and `conformance/README.md:633`.
- `ReaderVectorAgreementTests` does not pin 66, so it is removed from Task 4.3's list.
- Every site moves to 72. Find them by grepping `66` and the honoured literal, not by this list alone.

**Ruling 3 (`sign-head` order).**
- The refusal `curia/keys/log-key-is-declaration-key` goes before `Program.cs:687-689`, the `if (!acta.Keys.Any(kid))` first-use append. Put it beside the existing operator refusal at `:654`.
- After R6.75, a log key that is a declaration key is never in `acta.Keys`. Without the early refusal every run would append another `log.key` row.
- **KC9 gains a second assertion:** after the refusal the `events` row count is unchanged across **two** consecutive runs. FKC10 (the refusal after the append) is red by KC9's count.

**Ruling 4 (`lifecycle-audit` reports the lever): yes, as a warning that does not move the exit.**
- Task 0 shows the audit exits 0 after the republication, so the owner has no signal that the lever was pulled. R6.75 makes that row inert, but the owner should still learn that an `INSERT` of that kind happened.
- **Change:** `lifecycle-audit` prints one line for each key entry that holds no position and whose standing is a class standing (`OperatorKeyClass`, `FirstPublishedElsewhere` or the new `DeclarationKeyClass`). The line gives log index, entry type and the standing's name. It names no key material beyond `kid`. A `RepeatsAKid` entry also holds no position, but it is out of this line's scope.
- **The exit code is unchanged.** It is not a finding that exits 7, and it does not make `sign-head --if-grown` withhold a head. Otherwise a holder of the credential could stall the unattended signer with the same `INSERT` (item 377's shape). It is a warning that exits 0, as item 401's lead already describes.
- This is C# only and the Rust verifier is unchanged. `Decided` is `internal` to Application. Task 3 exposes one public accessor on `PublishedKeys` for the entries that hold no position, with their standing.
- **Stop:** if the audit change needs more than that accessor and one printed line, drop it and file it as item 420 (g). It is not a gate.
- **Probes:**
  - KA1: the audit prints the line after a republication.
  - KA2: the audit prints nothing on a log with no such row.
  - KA3: the exit stays 0 and `sign-head --if-grown` still signs.
  - **Falsification row FKC14:** delete the line (KA1 red). **Row FKC15:** make it exit 7 (KA3 red).
- **Words:** this is a printed sentence, so the plan's Task 7 applies. Run a three-reader cold read on the line, and read it against the operator's `--help`.

**Ruling 5 (KC8 recipe).** KC8 is built as a verb on a twin: the harness appends a declaration through the real verb on a twin log that omits the republication, then replays that row onto the log that holds it. This is the shape `harness/ScratchT0Tests.cs` already works in. It avoids hand-signing in the test, which would derive the signature from the same generator the fold reads.

**Changed requirement text.**
- R6.75 gains one sentence: "The log's own key entry that holds no position because of this rule SHALL be reported by the operator's audit, and SHALL NOT change its exit code or stop a head."
- The rest of the text stands.
- Add to the errata Revisions table: `R6.66 (rev.)` for the declaration key against a later `log.key`, as the plan says, and `R6.64 (rev.)` for Rust's operator-class standing, which the specification already required of both deciders.

**Changes to the plan's other sections.**
- Non-property (f) is deleted. Non-property (b) stands as written.
- Gates: the Rust three commands now include the new vectors, and the differential's honoured partition is recorded at 72.
- The four-states claim for the operator-class standing is C# implemented and discharged by the three vectors read by both readers. It is falsified by FKC13.
- Files-written inventory adds `src/Curia.Operator/Program.cs` (the audit line) and `src/Curia.Application/Credentials/PublishedKeys.cs`'s accessor.

**Files written by me for this amendment:** none. **Commands I ran that changed state:** none.

The complete plan for register item 296 was delivered in my earlier handback.

**Controller's note on the count.** Ruling 1 states honoured 66 to 72 and also keeps a control as a fourth operator-class vector, which would make 73. The implementer counts from the vectors actually added, moves every pin to that figure, and records the arithmetic in its report. The figure is not typed from this amendment.


## Amendment 2 (2026-12-04, from Task 3)

I read `task-1-4-report.md`, `ActaProjector.cs:327-340` and `ActaRouteRead.cs:104-112`. I edited no file.

**Ruling 1 (the deviation): choose (b), in its smallest form.**
- My premise was wrong. `PublishedKeys.Decide` is the one function that decides which key entries hold a position, but it is not the list the verb and the jwks read. `ActaLog.Keys` (via `ActaProjector.cs:328-337`) and `ActaRouteFacts.Keys` (`ActaRouteRead.cs:104-112`) are built from the Acta's own key reading, then filtered by `Decide`'s standing.
- Option (a) is rejected. Each site spells the operator-class filter inline today, and the implementer added the declaration-class one beside it. Two copies of one filter is the defect class this stage closes, and a probe that holds copies equal is a restatement of the copies (vacuity question 4).
- **The change:** `Decide` already carries the rule. Move the filter beside it, in `PublishedKeys.cs`:
  - `internal static ImmutableArray<T> ListedLogKeys<T>(IEnumerable<T> keys, ImmutableArray<Decided> decided, Func<T, long> index)` drops an entry whose index `Decide` gave `OperatorKeyClass` or `DeclarationKeyClass`.
  - `ListedDeclarationKeys<T>(...)` drops `OperatorKeyClass` only.
- Both sites call these two and name no `Standing` member. The two sets and two predicates in `ActaProjector.cs` and `ActaRouteRead.cs` are deleted. The `ForumEndpoints.cs` 409 mapping line stays; it is a wire mapping and not the rule.
- **Probe KC10 (the rule held by a source the implementation does not write).** An Application test builds the logs of KC1 to KC6, the three operator-class logs of Amendment 1 and the control. For each it asserts that the kids and indexes of `ActaLog.Fold(log).Keys`, of `ActaRouteRead`'s keys and of `PublishedKeys.OfLog(log).LogKeys` are equal, and likewise for declaration keys. All three read `Decide` through a different path, so the equality fails if any one site drops the filter.
- **Fence BKF1.** An Architecture test (source, in the manner of `WholeLogReadFenceTests.cs:156`) asserts that `ActaProjector.cs` and `ActaRouteRead.cs` contain no `Standing.OperatorKeyClass` or `Standing.DeclarationKeyClass`, and do contain `ListedLogKeys(`. Run it in Release and in Debug.
- **Falsification rows:**
  - FKC16: delete the call at `ActaProjector.cs`. KC10, KC6, KC8 and the jwks property go red.
  - FKC17: delete the call at `ActaRouteRead.cs`. The route property and KC10's route leg go red, and KC6 stays green because it reads the projector.
  - FKC18: restore the inline filter in one site. BKF1 goes red.
  - FKC19: have `ListedLogKeys` drop only `OperatorKeyClass`. KC1 and KC6 go red.

**Ruling 2 (confirmations).**
- The refusal sibling is named `LRV42_Cb`, because `LRV42_C` already exists. Amendment 1's `LRV42_C` reads `LRV42_Cb` from here on.
- The audit line's form is `positionless  log_index=<i>  type=<t>  kid=<display literal>  standing=<operator-key-class|first-published-elsewhere|declaration-key-class>`. The `kid` is written as a display literal as every value the tool did not compose is. The line's words still need Task 7's cold read, which was not run.
- Honoured is **73**: 66, plus three for R6.75, plus four for the operator class (three logs and the control). Amendment 1 said 72 and counted three, not four; 73 replaces it at every pin site. Operator-acts is **77** (76 plus the mirror of KC5).
- **Correction to Amendment 1, the gates and the four-states claim.** The differential gate compares canonicalization and admit only. It has no honoured or lifecycle partition. It did not catch the Rust operator-class divergence, which is why the divergence stood.
  - The honoured agreement is carried by `cargo test` over the honoured family (73 cases) and by `LRV3` on the C# side.
  - Falsification rows FKC7 and FKC13 are killed by those, not by the differential.
  - Gate 5 keeps running the differential, but it asserts nothing about this stage. Do not cite it for the new vectors.

**Non-property added (g).** `ListedLogKeys` is generic over the two list types and could be called with a list whose index it does not read the way `Decide` does. KC10 holds the two real call sites equal; a third caller would need its own row in BKF1.

**Files written by me for this amendment:** none. **Commands I ran that changed state:** none.

## Amendment 3 (2026-12-04, from the cold read)

The cold read passed 3 of 3 on "holds no position" and on "exit 0 is no finding", and 0 of 3 on the third clause. The page said what the row is and that it is inert. It did not say who could have written it, and "no finding" read as "nothing to do". The other audit findings carry one explanatory line that tells the reader what to do (`missing  rows with no stored leaf ...; run ...`). This one gets the same. I read `audit-line.txt` and edited no file.

**Ruling 1 (the follow-up line).**
- The audit prints this once, after the last `positionless` line, and never when none was printed. It is not repeated per row.
- The exit stays 0, `sign-head --if-grown` still signs, and nothing is stalled (Amendment 1, ruling 4).
- The exact line:
  `positionless-note  no key was published by these rows: the log lists no key for them and they change no verdict. A key entry the Forum's tools did not publish was written to the log directly, which needs the Forum's database credential: find out who used it, and check that the operator's own keys are the ones the log lists (curia keys, GET /v1/log/jwks)`
- "No key was published" is true of every standing the line covers, including `first-published-elsewhere` and `operator-key-class`.
- It names the cause (a direct write with the database credential) and an action (find who used it, check the listed keys). It does not say the log is compromised, because the row is inert and the owner decides.

**Ruling 2 (the `--help` sentence).**
- Replace "and that is no finding: the exit and the head signer are unchanged." with: "and that changes no verdict, the exit or the head signer, and is still to be looked into: the tools never write such an entry, so it was written to the log directly with the database credential, and a line "positionless-note" after the last one says so."
- The words "is no finding" are removed from the help, because the readers took them to mean no action.
- R6.75's added sentence is amended to match: the report "SHALL NOT change its exit code or stop a head" stays, and it SHALL state that the entry was written outside the operator's tools.

**Ruling 3 (probes).**
- The note line and the help sentence become **errata spans** in G97, read by a probe in the manner of `WRD1` and `WRD1m`. The probe reads the span from the errata, so the words are not typed twice (vacuity question 4).
- **KA4:** the operator's printed line, byte for byte, equals the errata span, and the help's sentence equals its span.
- **KA5:** the note is printed exactly once for one, two and three `positionless` lines, and is absent when there are none (extends KA2).
- **Falsification row FKC20:** edit the note's words in the source without the errata. KA4 goes red. **FKC21:** print it per row. KA5 goes red. **FKC22:** print it when no `positionless` line was printed. KA2 and KA5 go red.

**Ruling 4 (round-2 pass clause).**
- Same page with the new note and help, fresh readers, three of three.
- Each reader must say all three: the row holds no position and is no key; exit 0 and the head signer are unchanged; and a `log.key` row nobody published through the tools means something wrote to the log directly with the database credential, which is worth investigating.
- A reader who writes "informational, no action" fails the third clause. Two rounds at most. If round 2 is below 3 of 3, stop and report; do not iterate the wording a third time without the owner.

**Files written by me for this amendment:** none. **Commands I ran that changed state:** none.

**Controller's note.** The owner has delegated wording decisions to the architect, so a round-2 shortfall goes back to the architect rather than to the owner.


## As run

Built on branch `a-key-class-is-fixed` (stacked on #212), PR #<pr>. Records: `.superpowers/sdd/2026-12-04-a-key-class-is-fixed/`.
- **Task 0** returned GO (the verb refuses in all three variants; live, one `INSERT` made `compromise` exit 2, 4 rows to 4). It found the Rust `Published::read` divergence, which Amendment 1 closed in this stage.
- **Amendment 2 corrected the plan's premise.** `Decide` is not the list the verb and the jwks read (`ActaLog.Keys`, `ActaRouteFacts.Keys` filtered it inline), so `ListedLogKeys` and `ListedDeclarationKeys` now sit beside it; KC10 and BKF1 hold them.
- **Counts as built:** honoured 66 to 73 (Amendment 1's 72 was a miscount), operator-acts 76 to 77, corpus 388 directories and 394 vectors.
- **The differential gate asserts nothing about these vectors**; `cargo test` (73 cases) and `LRV3` carry the agreement.
- **Falsification:** FKC1 to FKC22 all killed; FKC11 survived once and KC11 closed it; FKC10's first form was a patch error.
- **Live:** LKC1 to LKC6 and the control pass; LKC4's `curia keys` exits 6 as in the control (the profile's own key is the compromised one), `curia verify` 9, `curia-testis` 4.
- **Cold read** (Task 7, run after all): round 1 0 of 3 on the third clause, Amendment 3, round 2 3 of 3.
- **Not run:** the whole Api suite, `preflight.py`, the Debug Application run after the vectors, Linux. Task 8 left `IMPLEMENTATION_PLAN.md` alone; its text is `impl-plan-class.md`.
- **Leads (item 420):** class squatting (b), `lifecycle-audit --help` refused, `curia keys` exit 6 over 9, a reader's "is it a legitimate setup row?", and (g).
