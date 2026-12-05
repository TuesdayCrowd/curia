# Close the edge-spelling hole: the nonce route's limit matches every spelling the router accepts

Written 2026-12-04 by the architect. **Intended path:** `docs/superpowers/plans/2026-12-04-the-edge-matches-every-spelling.md`. Stage dir `.superpowers/sdd/2026-12-04-the-edge-matches-every-spelling/`. Held patch `impl-plan-edge.md` beside it. Stacks on `a-refused-start-says-so` (G99). This plan is read-only: it edits no tracked file, and everything it quotes was read on 2026-12-04. **Nothing was run, and the predictions below are predictions.**

**Numbers (first free as of the register block at `IMPLEMENTATION_PLAN.md:15`, which the implementer re-greps before use):** G100, R7.38, R11.131, item 423, trap 327. D127, R6.76, R10.106 and EventId 7038 are **not used**, because this stage changes no Forum code, wire member or log row. Register text stays a held patch. The stage closes 418 (c), 419 (f) and 421 (a).

## What the reading found

1. **The nonce route repeats the enrolment route's earlier defect.** `deploy/proxy/curia-locations.conf:51-56` is `location = /v1/enroll/nonce`. G86 measured the same shape on `/v1/agents` as letting through 9 of 17 spellings. The fix there was `~* ^/v1/agents/?$` (`:76`). G95's Task 0 measured **22 accepted spellings** of the nonce route (`GET`, `ACCEPTED` rows in `.superpowers/sdd/2026-12-03-the-forum-closes-enrolment-itself/raw/direct.tsv`). nginx normalises dot segments and percent-escapes before it chooses a location, so `=` already holds the dot and `%` forms. By reading, the leaks are the case variants and the trailing-slash forms. **Predicted: 11 of 22 leak through the edge.** They are:
   - `/V1/enroll/nonce`
   - `/v1/Enroll/Nonce`
   - `/V1/ENROLL/NONCE`
   - `/v1/ENROLL/NONCE`
   - `/v1/enroll/nonce/`
   - `/V1/Enroll/Nonce/`
   - `/v1/%45nroll/nonce`
   - `/v1/enroll/nonce/.`
   - `/v1/enroll/nonce/%2e`
   - `/v1/Enroll/nonce`
   - `/v1/enroll/Nonce`

   Those fall to `location /` (`:86-89`), which has **no `limit_req`**. A client that is rate-limited at the 22nd request on the canonical spelling is unlimited on those 11. The runbook's nonce zone (`curia-http.conf:26`) claims to bound exactly this.
2. **The token route has the same line shape.** `location = /oauth/token` (`:58-63`) holds the `curia_token` zone, and the Forum's router is case-insensitive. This is **not in the ordered scope**. I rule it in, because it is one more line of the same defect and the same differential discharges it. If Task 0 shows the token route leaks nothing, the scope reverts to the nonce route alone.
3. **`/health` stays `=`.** It is unmetered by design (`curia-locations.conf:15`). A spelling that misses it is only proxied, and the Forum answers.
4. **The existing probes cannot see this.** `DeploymentDocsTests.cs:372-373` and `:376-377` find locations by the exact string `"= /v1/enroll/nonce"`. `PublishedEdge.Zones()` (used at `ProxyForwardingTests.cs:237`) drives the canonical path only. A canonical-path flood is green on a leaking recipe (vacuity question 4).
5. **The model of nginx already handles `~*`.** It selects `/v1/agents` and the rotation route (`ProxyForwardingTests.cs:400-405`), so new PXY tests can reuse it. It is **not nginx**, which is why the differential must run through the real one.

## Task 0: measure through real nginx before changing anything

Files: `.superpowers/sdd/2026-12-04-the-edge-matches-every-spelling/raw/` (new, untracked).

- **Podman.** `podman-machine-default` showed `Currently running` at planning time. Start it only if it is stopped, and use `--connection podman-machine-default` as `live/cbe-live.md` did. **Pull nothing.** Run `podman image exists` on the pinned digest `sha256:b869934f513dcd08fc9de959e0bf6175e47ff3553a9c127afce9969722304356`. If it is absent, pull **that digest and no tag**, and stop and report if what arrives does not match. No other image is pulled or run.
- **Set-up.**
  - Run `nginx -t` with the shipped `curia-http.conf`, `curia-locations.conf` and `curia-enrolment-allow.conf` byte for byte. Record sha256 in the container and in the repo.
  - Put it in front of a Release Forum with a throwaway database and the real embedding model dir.
  - Set `CURIA_ENROLMENT=open` so the Forum answers the nonce route.
  - Drop the database and roles afterwards.
- **Differential, before the change.**
  - Take the 22 accepted nonce spellings plus the `404` ones as controls.
  - `GET` each with `curl --path-as-is` **directly** to the Forum and **through** the edge.
  - For each, send a **flood of 40 requests in under 1 s** from one address and count the `429`s.
  - A spelling is **held** if the first `429` appears at the table's burst (burst 20, so the 22nd request). It **leaks** if no `429` appears.
  - Wait 12 s between spellings so each starts with a refilled bucket.
  - Repeat for `POST /oauth/token` on its accepted spellings, which are measured directly first as D126 did.
- **Record** the predicted 11 leaking against the measured count, per spelling.
- **Stop rule.** Stop, change nothing and report if any of these holds:
  - (a) the pinned digest cannot be had;
  - (b) the canonical spelling is **not** refused at the 22nd request in the same run, so the harness cannot see a limit and the differential would be vacuous;
  - (c) zero spellings leak, so the hole is not real and the stage reduces to the words;
  - (d) a spelling leaks that the Forum answers `404` or `405` to **directly**, so the harness is wrong;
  - (e) an enrolment is **admitted** in this run (`count(*)` on `events` moves).

  The token route is a scope decision made on Task 0's answer, not a stop.

## Design rulings

- **R1.** The nonce location becomes `location ~* ^/v1/enroll/nonce/?$` at `curia-locations.conf:51`.
  - The `limit_req zone=curia_nonce burst=20 nodelay;`, both `error_page` lines (`:52-54`) and `proxy_pass` (`:55`) are unchanged.
  - All spellings share one zone, because `$binary_remote_addr` is the key. The budget is one budget and not eleven.
  - The anchor `$` and the optional slash keep `/v1/enroll/nonce/x` (the Forum's `404`) out of the pattern.
- **R2.** The token route becomes `~* ^/oauth/token/?$` only if Task 0 shows it leaks. Its two `error_page` targets stay the RFC 6749 objects.
- **R3.** `/health` and `location /` are unchanged.
- **R4.** No new mechanism; the probe is the stage's new content. nginx checks `~*` locations in file order after `=`, so Task 1 states in a comment that the regexes must stay non-overlapping.
- **R5.** `readiness.py` is **not** changed to flood non-canonical spellings. R9 stays opt-in and canonical, because a second pass doubles the allowance it spends. This is a recorded non-property. The differential is a developer gate and the live run's.

**Requirement text (for the errata's G100, unfiled):**

**R7.38** Every location of the shipped edge recipe that applies a rate limit or a closure SHALL match each spelling of its route that the Forum's router accepts, as the Forum answers them directly; a recipe written against one spelling of a path is bypassed by every other. The edge sits in front of a router that matches case-insensitively, so a probe that sends only the canonical path cannot tell a limit from a leak.

**R11.110 (add.)** `readiness.py --help` SHALL list the exit codes 0, 1, 8 and 9 beside the meanings the docstring gives them, and R13's reasons that tell the operator to list or unlist an address SHALL name `curia-enrolment-allow.conf`. A reader who asks the script for its help is the reader who most needs to know that 9 is not 8.

## Tasks

Each probe is shown red on the unchanged tree, then green after the change.

**Task 1. The recipe.** Files: `deploy/proxy/curia-locations.conf:51-56`, and `:58-63` if R2 applies. The header comment at `:17-35` gains one paragraph, written only after Task 4 has run. One commit.

**Task 2. Probes, red first.**
- `tests/Curia.Api.Tests/ProxyForwardingTests.cs`, new `G100_PXY14`:
  - It takes the nonce spellings from a **direct request to the in-process Forum**, using direct.tsv's method, and does not type them from the recipe.
  - For each, it sends the burst through the model and requires the first `429` at the table's number and the Forum asked no more than PXY4's allowance (`:228-245`).
  - A router change that adds a spelling fails the test.
  - **Red twin `PXY14r`:** against the previous `=` recipe, kept as a string in the test, the same list leaks. That makes the count a measurement.
- `tests/Curia.Architecture.Tests/DeploymentDocsTests.cs:372-377` (`DPK4`): the `Answers("= /v1/enroll/nonce", …)` rows become the `~*` spelling. New `G100_DPK4f` asserts **no location carrying a `limit_req` zone is an exact `=` match**. That is a rule on the recipe, not a list of routes, and `/health` is exempt as a reasoned row.
- `tests/Curia.Api.Tests/ReadinessScriptTests.cs`, new `RDY22`:
  - `readiness.py --help` prints each of `0`, `1`, `8` and `9` with its meaning.
  - The meanings are compared with the docstring's sentence (`readiness.py:6-9`) and not typed twice.
  - R13's FAIL and PASS reasons (`:572-585`) contain `curia-enrolment-allow.conf`.
- `DeploymentDocsTests`, new `G100_DPK12`, reads these spans from the runbooks:
  - the restart command with the unit's real name, checked against `deploy/systemd/curia-forum.service`;
  - an IPv6 allow-line example, which Task 4's `nginx -t` accepts;
  - the allow file's name.

**Task 3. Words and `--help`.**
- `tools/deploy/readiness.py`: an `epilog` on the parser at `:608` lists the four exits, with `RawDescriptionHelpFormatter`. R13's three reasons at `:572-585` gain the file's name.
- `docs/runbooks/hosted-instance.md:245-262` ("Invitations"; the window paragraph at `:253`):
  - The restart command is `systemctl restart curia-forum`, with the unit's name taken from `deploy/systemd/curia-forum.service`. It appears beside "opening the Forum's is a restart" and again at the close.
  - IPv6 is written `allow 2001:db8::1;`, and a /64 is `allow 2001:db8:abcd:12::/64;`. A client rotates within its /64 (`docs/runbooks/reverse-proxy.md:27`). Documentation-prefix examples only, no real address.
- `docs/runbooks/reverse-proxy.md:49-71` gains the same three facts in one place, and its status row at `:129` names PXY14.
- `deploy/proxy/curia-enrolment-allow.conf` stays comment-only, because a probe fails the day an address is committed. Its comment may say IPv6 is accepted.

**Task 4. The live run** (`live/edge-live.md`; same podman and digest as Task 0, no pull).
- LEDGE1: Task 0's differential repeated after Task 1. **Every nonce spelling is held, 0 leaks**, with the canonical spelling's first `429` still at the 22nd request. A spelling that still leaks gets one more attempt, then the stage stops (the three-attempt rule).
- LEDGE2: the same for the token route, if R2 applied.
- LEDGE3: G86's enrolment differential (17 spellings, six other methods) re-run. It must be **unchanged**.
- LEDGE4: `nginx -t` accepts the IPv6 allow lines the runbook shows, and a listed documentation-prefix address leaves an unlisted address closed.
- LEDGE5: `readiness.py --help` through the real script, and R13's three reasons against the edge in `--expect-enrolment open` and `closed`.
- **Not run, and G100 says so:** a real client address (the peer is one gateway address), an IPv6 client, a second proxy, another nginx, a Linux host, the TLS terminator.

**Task 5. Falsification rows** (`falsification.md`; kept copies are restored by plain copy so the mtime moves).
- FEDG1: the nonce location back to `=`. PXY14 and DPK4f go red; PXY14r stays red by design.
- FEDG2: the optional slash removed from the pattern. PXY14 goes red on the slash spellings only.
- FEDG3: `~` for `~*`. Red on the case spellings.
- FEDG4: the anchor `$` removed. The `/v1/enroll/nonce/x` control goes red, because the `404` is then limited.
- FEDG5: a second zone name on one spelling. The shared-budget row goes red.
- FEDG6: R2's token revert. DPK4f goes red.
- FEDG7: the epilog deleted. RDY22 goes red.
- FEDG8: one exit meaning altered from the docstring. Red.
- FEDG9: the file's name removed from one of the three reasons. Red.
- FEDG10: `systemctl restart` renamed to another unit. DPK12 goes red.
- A row that survives is reported and not softened. The likeliest is FEDG5: a model that counts per zone may not see per-location zones, and then the live run's flood is its only reader. The plan says so if it happens.

**Task 6. Cold read** (`cold/`). Three fresh readers get `docs/runbooks/hosted-instance.md` "Invitations" and `readiness.py --help` alone. Each is asked:
- the exact command to open a window, restart included;
- what to write for an IPv6 invitee;
- what exit 9 means;
- which file R13 tells them to edit.

Pass is 3 of 3 naming the unit, the IPv6 form, the meaning of 9 and the file. A miss is amended and re-read once.

**Task 7. Docs and the held patch.**
- `impl-plan-edge.md` closes items 418 (c), 419 (f) and 421 (a), and files item 423 (the leads below) and trap 327. Trap 327 reads: an edge limit written against the canonical spelling is not a limit on the router's, and the probe is a differential over the router's own spellings, because a canonical-path flood is green on a leaking recipe.
- `IMPLEMENTATION_PLAN.md` "Current work" and `README.md` are updated in the same branch.
- Errata G100's Status and the R7.38 and R11.110 (add.) text above go in as their own review.
- `CLAUDE.md`'s status paragraph gains one clause.

## Gates

- `dotnet build Curia.sln` with 0 warnings.
- The new and changed classes in Debug and Release.
- `python3 tools/spec-checks/check-spec.py` and `falsify-spec-checks.py`.
- `python3 tools/ci/api-legs.py check`.
- `python3 tools/preflight/preflight.py`.
- `tools/deploy/falsify-readiness.py`.
- The whole Api suite once.
- If #161 is still unmerged, say so again: the api-legs gate was unavailable when G99 ran.
- No `src/`, `db/`, `conformance/`, `rust/`, `.github/` or approval-record change. The guard is not lifted. `curia-mcp` stays 0.13.1.

## Out of scope and non-properties

- **Out of scope:**
  - the Forum's own gate (G95), which already holds every spelling the router accepts (FENR12c);
  - item 371's abuse control;
  - a second zone for the opened route;
  - readiness flooding non-canonical spellings (R5);
  - the other register leads in 418, 419 and 421.
- **(a) A limit is a cost bound, not an abuse control.** The zone key is the connection's address. An IPv6 client rotates within its /64 for nothing, and a fleet behind a NAT shares one key.
- **(b) The model of nginx in the PXY tests is not nginx.** Only LEDGE1 to LEDGE3 discharge "every spelling", and only for the spellings the Forum accepted on this build and this nginx digest.
- **(c) The list of 22 is the router's today.** A new route or router option moves it, which is why PXY14 re-derives it from a direct request each run.
- **(d) A regex location is first-match in file order.** A location added above these can shadow them. Task 1's comment says so, and DPK4f holds only the no-`=`-with-a-limit rule.
- **(e) A spelling nginx rejects before the location** (`400`) never reaches a limit and never reaches the Forum.

## Controller's gate (2026-12-04)

Accepted, with one correction: Task 7 writes no `IMPLEMENTATION_PLAN.md`. As for G95 to G99, the register text goes only to the held patch `impl-plan-edge.md`, applied after `impl-plan-start.md`. R2 (the token route) is accepted as conditional on Task 0's measurement.


## Task 0 result and controller's notes (2026-12-04)

Task 0 ran through nginx 1.28.0 at the pinned digest (already present; nothing pulled), the shipped includes byte for byte. **Nonce route: 11 of 22 accepted spellings leak, exactly the plan's predicted 11. Token route: the Forum accepts 20 spellings directly (400 `invalid_request`); 9 leak. R2 applies:** both locations become `~*` with `/?$`. No stop condition held. Notes for the build, all within the rulings:
- PXY14's token rows send a form body (`grant_type=x`) so a spelling reaches the Forum's 400.
- The probe does not require the `404` controls to be unlimited: six spellings nginx normalises to the canonical path are limited while the Forum answers `404`, which is harmless over-limiting and is stated as a non-property.
- LEDGE1 re-checks `/nonce/.` and `/nonce/%2e` (and the token's `/token/.` and `/token/%2e`) after the change, since nginx normalises them before location selection.

## As run

Built 2026-12-05 on branch `the-edge-matches-every-spelling` (PR #<pr>); records under `.superpowers/sdd/2026-12-04-the-edge-matches-every-spelling/`, register text held in `impl-plan-edge.md`.
- **Task 0** (real nginx 1.28.0, pinned digest): nonce 11 of 22 and token 9 of 20 spellings leaked; R2 applied, so both locations are `~* ^/route/?$`.
- **Built:** the two locations, a header clause on regex order, the allow file's IPv6 comment, `readiness.py --help`'s exit epilog, R13's reasons naming `curia-enrolment-allow.conf`, runbook restart and IPv6 and /64 forms, errata G100 (R7.38, R11.110 (add.)), CLAUDE.md and README.
- **Deviation:** `RecipeForwarder.cs`, not named by the plan, gained one option so the twin can run the old recipe (PXY14r, green on both trees by design).
- **Probes** PXY14, PXY14c, DPK4f, DPK4 rows, RDY22, RDY22b and DPK12 red first. **Falsification** FEDG1 to FEDG10: 10 killed; FEDG5 by PXY14c and DPK4f, not PXY14.
- **Live run** LEDGE1 to LEDGE5: 0 leaks on both routes, G86's tables byte-identical, `nginx -t` accepts the IPv6 forms, readiness `--help` and R13 name the file. **Cold read:** 3 of 3.
- **Not run:** an IPv6 client, a real client address, TLS, another nginx, Linux, `preflight.py`, the whole Api suite; the api-legs gate was unavailable (#161 unmerged).
- No `src/`, `db/`, `.github/`, `conformance/`, `rust/` or approval-record change; `curia-mcp` stays 0.13.1; the guard is not lifted.
