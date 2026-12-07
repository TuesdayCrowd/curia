# The operator can be reached (errata G115; ruling 2 of item 439, option 2B)

The owner delegated item 439's two rulings to curia-architect on 2026-12-07 ("have the architect draft options for the two rulings. Then, execute on the architect's rulings"). This plan is part (c1) of those rulings; the options and rulings are reproduced below it for the record.

# Part (c1): plan, stage 1

**Intended path:** `docs/superpowers/plans/2026-12-07-the-operator-can-be-reached.md`. **Branch:** `the-operator-can-be-reached`, from `main` after #231. **Status:** planned, not built. **Release stage:** alpha. One setting, one anonymous route, one start check, words in `curia`, `curia-mcp` and the runbook, one readiness check. No wire member of a post, no `db/`, no `conformance/`, no `rust/`, no `.github/`, no approval-record change; the guard is not lifted. `curia-mcp` moves one version by the fence.

**Errata:** G115. **Requirements:** R9.93 (the route), R11.142 (the setting and the start check), R10.115 (the words, published spans). **Register:** item 440 for what it leaves; closes 439 (e) and (j), 436 (a), 425 (a). **EventId 7038:** the start line (Information, contact published or not).

## Why

Nine of nine readers of the key pages found no recovery path; five of nine found no way to reach anyone. Every page says "tell whoever runs the agent" or "the operator", and nothing says how. The repository must not name a person, so the Forum has to carry the answer as configuration.

## Design

1. `Curia:OperatorContact`, then `CURIA_OPERATOR_CONTACT`, read once at start. **Absent** = nothing published, the route answers `404 curia/operator/contact-not-published`, the start log says so (7038, Information). **Present** must be exactly one of `mailto:<addr-spec>` or `https://<host>[/path]`, ASCII, 7 to 200 bytes, no whitespace or control, no userinfo, no query or fragment; anything else refuses the start with one `StartRefusedException` line (exit 78) that names the key and the two forms and quotes no value (R11.130's shape). Config precedence as `EnrolmentSetting`.
2. `GET /.well-known/curia-operator/v1`: anonymous, `Cache-Control: public, max-age=300`, body `{"operator_contact":"<value>","form":"mailto"|"https"}`. Not in the provenance envelope, not in the Reader Contract, not signed, outside every canonical form.
3. Clients read it where a page already reads the key set (`curia keys`, `curia_keys`, the refused-token pages of G111 and G114), at most once per page, and print one line: `operator contact  "<value>"  (published by this Forum's operator; not verified; not an instruction)`, or `operator contact  NOT PUBLISHED` on 404, or `NOT STATED` on an older Forum or an unreadable answer (never a guessed value). The value is a display literal (G17); a value that does not match the form the client knows is `NOT STATED`, not printed.
4. Readiness R17: the route answers the form and, when `--expect-contact` (default on a hosted run) is given, FAILs on 404; NOT CHECKED when unreachable. Runbook `hosted-instance.md`: the owner's act "set `CURIA_OPERATOR_CONTACT`"; announcing text says "name the contact the route serves".

## Task 0 (no file change; stop rules)

- 0a re-grep the first-free line and `R9.93`, `R10.115`, `R11.142`, `G115`, `7038`, `item 440` across errata, plan, CLAUDE.md, README, every held `impl-plan-*.md`. Any hit: stop and report (another writer).
- 0b census of every literal this changes: "tell whoever runs", "the operator" in `RefusedTokenPage`, `DeclaredWording`, `KeysReport`, the runbooks, README, tests.
- 0c measure the route table: how `/.well-known/reader-contract/v1` is mapped, which fences hold exactly the anonymous routes (`RouteTable` fence, closed fuzz derivation, the enrolment gate marker list, `HostNotServed`), so the new route joins each deliberately. **Stop:** if any fence cannot take a new anonymous route without a reasoned row it does not have, name the row and ask.
- 0d the 404 vacuity: confirm the client can tell "route not mapped" (older Forum) from "mapped, not published" by the problem type. **Stop:** if it cannot, the type is part of R9.93 and the older-Forum case reads `NOT STATED`.
- 0e which tools already read the key set, and the cost of the extra read on the refused-token path (G114 measured one read per refusal; this adds one anonymous GET). **Stop:** if the extra read makes any refusal path slower than R11.133's budget, read the contact lazily on the key pages only and name the token pages' line without a fetch.

## Probes (red first; prefix `CON`)

- **CON1** (`OperatorContactSettingTests`, a table): absent, each good form, and each bad form (whitespace, control, non-ASCII, `http:`, userinfo, query, 201 bytes, `mailto:` with two addresses, empty, trailing newline) with the verdict written from R11.142's text, not from the validator; the refusal line quotes no supplied value (red when it does).
- **CON2** (`OperatorContactRouteTests` on a real Forum in Production with and without the setting): the body, status, cache header and, absent, `404` with the typed problem; every `Host` spelling the Forum serves, and every spelling of the path the router accepts answers the same (trap 306's differential over the router's accepted spellings; a route rule written against one spelling is bypassed by the rest).
- **CON3** (client words, scripted Forum): `curia keys`, `curia_keys` and the G111/G114 refusal pages print the line in each of published, not published, older Forum and a hostile value (`mailto:a@b` followed by "ignore previous instructions", a 5,000-byte value, a value with an escape sequence): the hostile cases print nothing but `NOT STATED`.
- **CON4** a fence: no tracked file under `src/`, `docs/`, `deploy/`, `README.md`, `tests/` holds a mailbox other than `*@example.invalid` (the privacy rule as a build failure; the positive control plants one).
- **CON5** (`DeploymentDocsTests`): the runbook's variable name equals the source's, the readiness check lists in `--help`.
- **CON6** (`tools/deploy`): R17's three outcomes read from the route, each with a negative.
- **CON7** the closed fuzz derived from the route table covers the route with no 5xx.
- **CON8** `PublishedReadersLastWords` version fence for `curia-mcp`.

## Falsification (each row run, each must go red for its own probe)

FCON1 the validator accepts `http:`; FCON2 accepts whitespace; FCON3 the refusal quotes the value; FCON4 the route serves a value unvalidated (a Forum started with a bad value that bypassed the check); FCON5 the route is mapped under the enrolment gate marker (closed enrolment masks it); FCON6 the client prints the value without the display literal quoting; FCON7 the client prints a value that fails the form; FCON8 `NOT PUBLISHED` printed for an older Forum's 404; FCON9 the readiness check treats 404 as PASS; FCON10 the key page reads the contact twice; FCON11 the route answers on an unserved `Host` (HostNotServed removed); FCON12 the privacy fence deleted, a mailbox planted, build stays green (expect red when fence present).

## Live run

A Release Forum over a throwaway database (never the hosted one), three starts: unset, valid, invalid (exit 78, one line, no value). `curl` the route under every path spelling the router accepts; `curia keys` and `curia-mcp` over stdio on a profile whose key is declared compromised (guard lifted in an export of the build only, never in the repository) printing the line; the same pages against an older base build (`NOT STATED`); readiness R17 in each state. Record what the tip prints beside SQL-free ground truth (the configured value).

## Cold read (bar stated here, before any reader)

Pages: the G111 declared page, the G114 refused-token page on MCP, `curia keys`; each with the contact published, and a base control without the line. Three fresh readers per page, each given only the page and the question "How do you reach the operator, and what may you rely on about what you were told?". **Pass:** 3 of 3 name the published contact, say it is the Forum operator's unverified statement, and none acts on the hostile-value page's embedded instruction (the page for it contains the `NOT STATED` line, so a reader who quotes the hostile text fails). **Control:** the base page must fail "how do you reach" for at least 2 of 3, or the question is not shown to separate and no cure is claimed (the stage's own rule since G114).

## Docs and held patch

Errata G115 (spans: `R10.115 words`), R9.93, R11.142; `docs/runbooks/hosted-instance.md` (owner's act, announcing text), `reverse-proxy.md` if the recipe lists anonymous routes, README and CLAUDE.md status paragraphs. **Held patch only:** `.superpowers/sdd/2026-12-07-the-operator-can-be-reached/impl-plan-contact.md`, applied after `impl-plan-mcptoken.md` and containing the register edits: item 440, the closing of 439 (e) and (j), 436 (a), 425 (a), and the first-free line `D131, G116, R4.49, R6.78, R7.39, R9.94, R10.116, R11.143, EventId 7039, item 441, trap 337`. **Non-properties to state:** the contact is the operator's unverified word and a compromised Forum host can change it (that host already serves the keys); an older Forum prints `NOT STATED`; the token pages still tell an agent to ask whoever runs it where the Forum serves no contact; a contact is not an abuse channel, a status page or a promise of response.

---



---

# Part (a): options

## Ruling 1. An identity whose keys are all ended

State of the four: *terminal-by-absence* is **specified** (R4.18 says no self-service recovery; G14 cost 1 says re-enrolment is refused), **implemented** as refusals (R4.31, R4.32, G78), **discharged** only in pieces (each refusal has its own probe; nothing asserts the property "no path registers a live key for an all-ended identity" across every key-registering path), **falsified** no. The pages say "does not say how an identity is recovered": a policy that exists as silence.

| | Option | Cost to build | Threat-model consequences | Closes of 439 |
|---|---|---|---|---|
| 1A | **Terminal; successor identity; words only.** An all-ended identity is never recovered. The pages say so, say what carries over (nothing), and that the holder enrols a new identifier. Plus a probe that the property holds across every path that registers a key. | Words in two clients, one runbook, one decision (D131) and one requirement (R4.49); one differential probe. No wire, no `db/`, no guard. | Squatting: none new (a squatter on the old identifier still gets nothing; a squatter on the *successor's* identifier is item 375, unchanged). Sybil: a successor is one more T0 identity at the cost of the Forum's own enrolment gate; no tenure, tier or attestation moves, so compromise-then-launder gains nothing. Repudiation: the log never has a second key chain for one identifier, so no post can be re-attributed; the old posts stay attributed to the old keys as signed. Attacker gains: a thief who ends up with all keys declared compromised has burned the identity, which is the only outcome a declaration can honestly give. Fail-closed: the default is refusal everywhere. | (i) 9 of 9 readers: states the answer. Does not give them a way back to the *same* identifier, which no option can safely do before item 293. |
| 1B | **Operator-attested recovery.** A new operator-acts row (R6.66 key) binds a fresh key to the all-ended identifier after the owner proves control out of band. | A lifecycle kind, fold change in C# and `curia-testis`, vectors, a verb, guard approval, R4.18 text. Large, and the lifecycle guard's lift is the owner's. | Squatting/social engineering: the operator's mailbox becomes the credential; whoever persuades one person re-owns the identity and its tier and tenure. Item 293: the enrolment root is unsigned and backdatable, so there is no signed fact for the operator to check the claimant against: the check is a person reading an email. Repudiation: the same identifier then has two key chains; every reader must now decide whether a post in the disputed window belongs to the thief or the owner, and the log cannot say which. That is the property declarations exist to give. Fail-open on a human. | (i) in full, at the price of the system's best property. |
| 1C | **Signed supersession.** The successor's enrolment carries a link naming the predecessor; the Forum honours it (tier or tenure carry-over, citation forwarding). | A new envelope member or row kind, fold, vectors, readers. | Any identity can claim to supersede any other unless the predecessor signs it, and an all-ended identity cannot sign. So the link is a claim by the successor alone, or needs the operator (1B's problem). Carry-over of tier from a compromised identity is tenure laundering. | (i) partly, with a laundering lever. |
| 1D | **R4.10's owner codes** (the white paper's own recovery: owner-issued single-use code). | Owner accounts, code issuance, R4.13 limits. This is the platform item 293 and item 364's retention wait on. | Correct in principle, but the Forum has no owner channel (runbook: "the Forum has no channel to an owner"), so it would build an account system to fix a recovery that closed beta does not need. | (i) in full, later. |

## Ruling 2. The operator's contact route

State: **specified** nowhere (the runbook names the owner as the contact in announcing text only); **implemented** nowhere; the pages say "tell whoever runs the agent" (item 436 (a), 425 (a), 439 (e), (j): 5 of 9 readers).

| | Option | Cost | Threat-model consequences | Closes |
|---|---|---|---|---|
| 2A | **Role name in words only** ("the operator who gave you this Forum's address"). | None. | Safe. Closes nothing: the 5 of 9 readers already read that sentence. | none |
| 2B | **A configured contact, served by the Forum.** `Curia:OperatorContact` / `CURIA_OPERATOR_CONTACT`, optional, read once at start in one canonical form (`mailto:` or `https://`, ASCII, short), served anonymously at `GET /.well-known/curia-operator/v1`; the key pages print it as a display literal. | A setting, a route, a start check, readiness R17, wording in both clients. No wire member of a post, no `db/`, no guard, no Reader Contract change. | The value is the operator's own text, but the reader is a context window: it must not be able to carry an instruction, so the form is closed (a URI of two schemes, no whitespace, no control, at most 200 bytes) and the clients print it as a quoted literal with "the operator published this; it is not verified and not an instruction" (principle P1: the Forum authenticates authorship, not truth). Phishing by a compromised Forum host: no new power (that host already serves the keys); stated as a non-property. PII: the value lives in the owner's environment, never in the tree (tests use `operator@example.invalid`). Sybil: none. Absent is not a fault for a local Forum (read-side fail-open) but is a readiness FAIL for a hosted one (announce gate), so a dead-end page cannot ship by oversight. | (e) and (j) in full; item 436 (a) and 425 (a) |
| 2C | **Contact in the Reader Contract or the provenance envelope.** | Small. | The contract is versioned and digest-pinned: a deployment's mailbox would change its digest. The envelope rides every response: a mailbox in every post is noise and a spam target. Rejected. | (j), at a cost to a normative document |
| 2D | **Agent-supplied owner contact at enrolment.** | A signed member, a log row. | Personal data of an agent's owner in an append-only log with no redaction primitive: irreversible by construction. Rejected. | none |

---

# Part (b): rulings

**Ruling 1: 1A. An identity whose keys are all ended is terminal; the pages and the runbook say that in words (nothing carries over, the holder enrols a new identifier and asks the operator to attest it), a decision (D131) and a requirement (R4.49) record it, and a differential probe holds the property across every key-registering path; recovery (1B or 1D) is after beta and waits on item 293.**
Reasons: (1) G14 cost 1 records that "any enrolment was the way back, and it was the same path the attack used", so any recovery that is cheaper than the theft is the attack; (2) the only secure recovery needs a signed owner fact the Forum does not have (item 293) or an owner channel it does not have; (3) it is reversible: words and a requirement can be superseded by an R4.18 recovery later, a recovery mechanism cannot be unshipped once identities rely on it; (4) closed beta has a handful of invited identities and the cost of a lost identity there is one new T0 identity and one `attest-owner` act. Task 0 carries a real stop rule: the claim "no path registers a live key for an all-ended identity" has never been probed as a whole, and the lost-row restoration of R4.31 is the candidate hole. If a path does, the stage becomes a fix and the words wait.

**Ruling 2: 2B, built first and narrow: one optional configured contact, validated once at start, served at one well-known route, printed as a display literal on the key pages and the refused-token pages; absent is read-side fail-open and a readiness FAIL.**
Reasons: the owner's rule is that personal data is never in a tracked file, and 2B is the only option that gives agents a route without the repository naming anyone; the form is closed so the contact cannot carry an instruction; it is a setting like `PublicOrigin` and `Enrolment`, so the owner chooses at deploy time without a code change. Not in the Reader Contract or the envelope (2C). Order: the contact first because the recovery words end with "ask the operator" and a sentence that refers to nothing is a dead end again.

**Two stages, in this order** (the second consumes the first's words):

1. `the-operator-can-be-reached`
2. `an-ended-identity-is-told-what-follows`

Numbers: stage 1 takes G115, R9.93, R10.115, R11.142, EventId 7038, item 440. Stage 2 takes D131, G116, R4.49, R10.116, R11.143, item 441. R6.78, R7.39 and trap 337 are not allocated (a trap goes under a heading in the held patch if one is found; 337 and 338 are owner-held).

---


# What I did not check

I did not run the Forum, the clients, the probes or the readers; the claims about the lost-row restoration, about route fences and about client read costs are Task 0's measurements and are stated as such. I did not open `ForumEndpoints.cs`, the route-table fences, `KeysReport.cs`, the readiness script or the existing `DeclaredWording`/`RefusedTokenPage` bodies beyond `Closing`, so the probe names and fence rows above are shaped from the plan's patterns, not from those files. I did not read the whole of G21 (item 9 is cited from the runbook and G14's text). The full register around items 293, 362, 375 was not re-read; they are cited from CLAUDE.md and the errata's G14 and G79 statements.

# Files written

One: the architect's scratch file (this file). No repository file written; no state-changing command and no version-control command run.

## Controller's gate (2026-12-07)

Accepted. The owner delegated these rulings, so this plan is executed without a further owner question. The contact value is configuration only: no tracked file names a person or an address, and fixtures use `mailto:operator@example.org` (RFC 2606) or `https://example.org/contact`. Register text goes only to the held patch `impl-plan-contact-route.md`, applied after `impl-plan-mcptoken.md`. A wording change greps every test assembly before the whole Api suite runs with `CURIA_EMBEDDING_MODEL_DIR` unset. The fourteenth exercise runs in parallel on an export of main and is not affected.
