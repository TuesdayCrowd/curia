# Conformance vectors

Each vector is a directory. `input.json` holds the raw input bytes exactly as a
client would send them. A vector that must canonicalize successfully also has
`expected.canonical` (the exact canonical bytes, no trailing newline) and
`expected.digest` (lowercase hex SHA-256 of those bytes). A vector that must be
rejected instead has `expect-reject` containing the RFC 9457 error slug.
Every vector has `meta.json` with `{"profile": "...", "requirement": "R6.8",
"note": "..."}`. A vector citing no requirement does not belong in the set.

**`expect-reject` is not confined to the `admit` profile.** It originally was, on
the assumption that canonicalization either succeeds or is never reached. That
assumption is false: normalizing two distinct member names can make them equal,
and ADMIT cannot catch it because the input genuinely has no duplicate — so
`CanonicalizeWithNfc` itself has to reject, and a vector has to be able to say
so. A vector under any profile may therefore carry `expect-reject` instead of
`expected.canonical`/`expected.digest`, meaning *the function this profile names
must fail with this slug*. `unicode/duplicate-normalized-key/` is the first such
vector.

## Saying that a document must be admitted

For most of this corpus's life there was no way to write it. The `admit` profile means
*"must be rejected with this slug"*, and the expectation files offered exactly two shapes —
`expected.canonical` + `expected.digest`, or `expect-reject`. So R6.39's second sentence,
*"Published vectors SHALL exercise both sides of each of the four boundaries — the value at
the limit (accepted) and one past it (rejected)"*, was **unsatisfiable from the day it was
written**, and nothing about the corpus said so. Zero of the four boundaries had an
accepting-side vector. See errata G2.

`admit-accept` is that missing half. A vector declaring it carries the same four files an
ordinary canonicalizing vector does, plus one key:

```json
{
  "profile": "admit-accept",
  "requirement": "R6.39",
  "pairs-with": "admit-reject/string-over-cap",
  "note": "..."
}
```

A runner SHALL:

1. feed `input.json` to the ADMIT phase **unmodified**, as for every other profile;
2. fail if ADMIT rejects it, **naming the slug ADMIT produced** — otherwise a cap set one
   byte too tight is indistinguishable in the log from a broken harness;
3. require that the same bytes canonicalize under `CanonicalizeWithNfc` to exactly
   `expected.canonical`, whose SHA-256 is `expected.digest`.

**Step 3 is what stops the profile being vacuous.** Acceptance alone asserts almost nothing:
an ADMIT phase that admits everything passes a bare accept vector, and so does one that
admits the document and then canonicalizes it wrongly. Making the expectation a byte-level
statement costs nothing — both runners already have the comparison — and turns "it was
admitted" into a claim that can fail.

**The profile declares acceptance, never the absence of a file.** A vector whose
`expect-reject` failed to be committed must fail, not silently become an accept vector.
For the same reason a runner encountering a `profile` value it does not recognize SHALL
fail rather than skip, and SHALL route every vector **by its declared profile** rather than
by the directory it occupies.

**`pairs-with` names the rejecting-side twin**, and a runner SHALL fail when the named
vector is absent. An accepting-side vector cannot detect a cap that is too generous and a
rejecting-side vector cannot detect one that is too strict; only the pair locates a
boundary. Without the link, a corpus that shipped only the easy half reports exactly what a
complete one reports.

### How the R6.39 boundary vectors are constructed

Each accepting-side document is built so that **only the cap under test can decide it** —
no other cap is within reach. That is not fastidiousness: `curia-testis`'s own
submission-size fuzz sweep never once straddled 1 MiB, because three of its four cases were
being decided by the 256 KiB string cap instead, and reading the fixture made the arithmetic
look right.

| Vector | Construction |
|---|---|
| `depth-at-cap` | 32 container openings, one key per level, innermost value `0` — 193 bytes |
| `members-at-cap` | 1,024 members at depth 1, names `"k0000"`–`"k1023"` — fixed width, so lexicographic order is numeric order and the document is already canonically sorted; every name is 5 bytes |
| `size-at-cap` | exactly 1,048,576 bytes over sixteen members of ≈ 65,528 bytes each, so every string sits near a quarter of the string cap |
| `string-at-cap-escaped` | 131,072 `\u00e9` escapes — 262,144 **decoded** bytes, exactly the cap, in 786,440 bytes of source. Its `expected.canonical` carries U+00E9 literally, because RFC 8785 escapes only `"`, `\` and C0, and U+00E9 is already NFC |
| `member-name-at-cap` | an object member name of exactly 262,144 bytes |

**Every accepting-side document except `string-at-cap-escaped` is already in canonical form**,
so its `expected.canonical` is byte-identical to its `input.json`. That is deliberate: it
lets the expectation be checked by construction rather than produced by an implementation,
which is what "authored before any implementation exists, and not derived from one" requires
of this corpus. `string-at-cap-escaped` is the exception on purpose — the difference between
its input and its canonical form *is* the thing that separates a decoded-basis cap from a
source-span one, and its canonical form is likewise constructed rather than derived.

**A generator is not committed.** R6.11 makes the vector's *bytes* the specification, and a
generator run at test time is a second implementation of the vector — the exact substitution
errata E6 found had already hollowed out two published vectors once. The table above is the
construction rule; the bytes on disk are the contract.

## `index.json` — every directory accounted for

`conformance/index.json` names **every** top-level directory, says whether it is a vector
family, and for each family gives the profiles its vectors may declare and its vector count.
Every runner loads it and fails when it disagrees with what is on disk (R6.45).

This exists because both runners hard-code their family lists in source, so a family added
to the corpus is invisible to each implementation until that implementation is separately
edited — and its absence looks, in a passing test-run log, exactly like a family that ran.
That was not hypothetical when the requirement was written: `red-team/` was on disk, absent
from this README's own "Families" list, and loaded by neither runner. It is legitimately not
a vector family, which is the point — **nothing on disk distinguished that case from a lost
one.** It is now listed with `"family": false` and a reason, so the decision is recorded
rather than merely true.

**A vector family a runner does not enumerate contributes no assurance.** Adding a directory
without adding it here fails; adding it here without teaching a runner to load it fails
there. Either way the omission is loud.

**A vector's `input.json` is fed to the function under test verbatim.** A harness
that wraps, unwraps, re-encodes, or otherwise transforms those bytes first is not
running that vector — it is running a different one it invented, and the
published vector then constrains nothing. This was not hypothetical: one
implementation satisfied two `admit-reject/` vectors by wrapping each bare
document in a synthetic `{"envelope": ..., "signature": ...}` shell, and the
divergence that hid went unnoticed until a differential run fed the published
bytes as published. See errata E6. Corollary: a behaviour only reachable by
bypassing an earlier phase is **not expressible as a vector** — the precedence
rule between a raw duplicate member and a normalization-induced one lives behind
ADMIT, so it is pinned by unit tests in both implementations rather than here.

## Which function a vector constrains

**Read this before implementing.** The corpus is partitioned across two
canonicalization functions, and trying to satisfy all of it with one function is
the mistake this section exists to prevent.

| `profile` | Function under test | Behavior |
|---|---|---|
| `rfc8785` | `Canonicalize` | Pure RFC 8785. Performs **no** Unicode normalization. |
| `canonicalize-with-nfc` | `CanonicalizeWithNfc` | NFC every object key and string value, recursively, **then** canonicalize. |
| `admit` | the ADMIT phase | Input must be **rejected** with the slug in `expect-reject`; canonicalization is never reached. |
| `admit-accept` | the ADMIT phase, then `CanonicalizeWithNfc` | Input must be **admitted**, and the same bytes must then canonicalize to `expected.canonical` (digest `expected.digest`). See "Saying that a document must be admitted" above. |
| `envelope` | `CanonicalizeEnvelope` + `Digests.Sha256` + `DetachedJws.Verify` | End-to-end: canonicalize a full Table 9 envelope, digest it, and verify its detached JWS. See "The `envelope/` family" below — its directory shape is different from every other family's. |
| `merkle-tree` | `MerkleTree` (RFC 9162 §2.1) | Hash the given leaves, build the tree, and reproduce every audit path and consistency proof in `expected.json`; then verify each with the RFC's verification procedures. See "The `merkle/` family" below.
| `display-literal` | `DisplayLiteral.Of` (C#), `display::literal` (Rust) | The input is a list of Unicode scalar values; the display literal a reader writes for the string they spell must be exactly `expected.display` (R10.64). See "The `display/` family" below.
| `lifecycle-log` | `LifecycleCheck.Verify` (C#), `lifecycle::verify_lifecycle` (Rust) | A small whole log, a signed head over it and the log's key set: the verdict and predicate a reader that folds the post author's key lifecycle (R6.54 (add.)) must reach, in `expected.json`. See "The `lifecycle/` family" below.
| `honoured-log` | the Forum's lifecycle verifier (errata G68, R6.64) | A small whole log of events: the verdict (`honoured`, or `skipped` and its predicate) of every lifecycle row of the agent under test, the status of every key an honoured row names, and the kids the honoured prefix binds. See "The `honoured/` family". |
| `operator-acts-log` | the Forum's operator-act fold (errata G70, R6.67) | A small whole log of events: the verdict (`honoured`, or `skipped` and its predicate) of every operator-act row of the stream under test, and the state the honoured rows decide (an agent's owner and whether it is verified, or whether a post is served). See "The `operator-acts/` family" below. |
| `enroll-proof` | the Forum's enrollment-proof validator (errata G79, R4.46) | A request to enrol a key (`agent_id`, `alg`, `kid`, `public_key`, `proof`) and the context the Forum decides it in: its clock, the URL it received the request at, the nonces its store reports current and the `jti`s already spent. The verdict R4.46's seven steps must reach, in `expected.json`: `ok`, or the refusal's type and, where the construction fixes it, the member or claim it names. See "The `enroll-proof/` family" below. |
| `acta-leaf` | `Canonicalize` (pure RFC 8785), then `MerkleTree.LeafHash` | The input is a log entry document (R6.46); it must canonicalize to `expected.canonical` (digest `expected.digest`), and `SHA-256(0x00 ‖ canonical)` must equal `expected.leaf`. **Pure** canonicalization, never the NFC profile: hashing is not signing. See "The `acta/` family" below.

The `rfc8785/` family carries the `rfc8785` profile implicitly — it is the RFC
author's own data, vendored unmodified as input/output file pairs rather than as
directories, so it has no `meta.json`.

**Why the partition exists.** RFC 8785 deliberately performs no normalization, and
two of its six official vectors exist to prove it — `unicode.json` preserves an NFD
combining sequence untouched, and `weird.json` uses `U+FB33` as an object key.
`U+FB33` is on Unicode's Composition Exclusion list, so NFC decomposes it and never
recomposes, changing its leading UTF-16 code unit and therefore **where it sorts**.
Cūria requires NFC (R6.9) and RFC 8785 forbids it; the two cannot be one function.
See errata D1 and D2.

**The trap.** Weakening or removing NFC makes strictly more vectors pass. An
implementation that folds the two functions together and then drops normalization to
get the count up will look like it is converging. It is not.

## Families

- `rfc8785/` — the official RFC 8785 test vectors, vendored unmodified from
  the reference implementation. See `rfc8785/ATTRIBUTION.md`.
- `c4/` — Appendix C.4 vectors 1-10, transcribed exactly.
- `ordering/` — key-ordering edge cases (UTF-16 code-unit order vs. UTF-8
  byte order, ASCII case ordering).
- `unicode/` — NFC normalization behaviour.
- `numbers/` — ECMAScript number serialization.
- `admit-reject/` — inputs that must be rejected rather than canonicalized,
  one per admission-rule bullet, plus the rejecting side of each R6.39 boundary.
- `admit-accept/` — inputs that must be **admitted** and then canonicalize to a
  pinned form: the accepting side of each R6.39 boundary. See above.
- `envelope/` — end-to-end signed fixtures: a full Table 9 envelope, its wire
  submission, its verification keys, and its canonical form. See below.
- `merkle/` — the Acta's hash tree (§6.6, R6.23): RFC 9162's Merkle Tree Hash,
  audit paths and consistency proofs over the Certificate Transparency reference
  leaves, one vector per tree size 0–8. See below.
- `acta/` — the Acta's leaf input (R6.46, frozen by R15.1): a log entry document
  in, its canonical form and leaf hash out. The Cūria-specific half of the log;
  `merkle/` is the RFC's half. See below.
- `display/` — the display literal (R10.64, errata G17): the one form in which a
  reader writes a value it did not compose into its own output. A string in, the
  exact bytes a reader prints for it out. See below.
- `lifecycle/` — the post author's key lifecycle (keys that end, R6.54 (add.)): a
  small whole log in, the verdict a reader must reach out. See below.
- `honoured/` — which lifecycle rows the Forum acts on (errata G68, R6.64): a
  small whole log of events in, the verdict of every row of the agent's stream out. See below.
- `enroll-proof/` — the proof of possession of an enrollment request (errata G79, R4.46): a request and its context in, `ok` or the refusal's type out. See below.

`red-team/` is **not** a vector family — it is the detector corpus behind R10.11's
measurement (Appendix L), and `index.json` records that with a reason. Neither is
`retrieval/`: it is the held-out query set behind Phase 3's *dedupe measured on a real query
set* and R10.5's canaries, run by `Curia.Application.Tests` alone because `curia-testis` has
no embedding capability; its README says what each file is and what the numbers mean.

These files are the shared conformance contract between independent
implementations (C#, Rust, ...) of the Cūria canonicalizer. They are
authored before any implementation exists, and are not derived from one.

## The `envelope/` family

Every other family pins one function (canonicalize, or ADMIT accept/reject).
`envelope/` pins the whole signed-content pipeline design spec §7.2 promises:
canonicalize a real Table 9 envelope, digest it, and verify a detached JWS over
it — exactly the surface `curia-testis verify --envelope <file> --jwks <file>`
exists to exercise offline. **Because a verifier cannot sign, these fixtures are
produced by the C# signer** (`tools/GenerateEnvelopeFixtures/`) rather than
hand-authored like the other families, and every one of them is verified by that
same C# implementation before being committed — see "Self-consistency" below.

### Directory shape

Each `envelope/<case>/` holds six files, not the four other families use:

| File | Contents |
|---|---|
| `submission.json` | The full `{"envelope": ..., "signature": ...}` wire object, exactly as a Forum would receive it (§6.2, Appendix C.3). Pretty-printed for readability — it is **not** required to be in canonical form, only `expected.canonical` is. |
| `jwks.json` | A standard JWKS (`{"keys": [...]}`) of **public** keys: everything a verifier needs, and nothing more. |
| `private-keys.json` | The same key(s), in the private JWK form (RFC 8037 §2 / RFC 7518 §6.2.2's `d`). See "Private keys are published on purpose" below. Some entries carry a non-standard `role` string disambiguating which key is which — used only by `wrong-key`, where two keys share one `kid`. |
| `expected.canonical` | The exact canonical bytes (RFC 8785 + NFC, R6.9) of the envelope **as published in `submission.json`** — no trailing newline. For `tampered-body`, this is the canonical form of the *tampered* envelope, not the one that was actually signed: it is what a verifier re-canonicalizing the received bytes actually computes, which is the point of that fixture. |
| `expected.digest` | Lowercase hex SHA-256 of `expected.canonical` — no trailing newline. |
| `meta.json` | `{"profile": "envelope", "requirement": "...", "alg": "EdDSA"\|"ES256", "note": "...", "expect-verify-failure": "..."}`. The last key is present only on the two negative cases (see below) and names the RFC 9457 slug (from `Curia.Canon.Jws.JwsErrors` today; the same vocabulary `curia-testis` is expected to produce) that verification must fail with. |

### JWK shapes (errata D4)

`jwks.json`/`private-keys.json` are a verifier's *only* way to obtain keys, so
getting these shapes right is load-bearing. Errata D4 corrects a gap the
original corpus left open — Ed25519 has no JWK form under RFC 7517/7518 at all;
guessing the `EC` shape (`x`/`y`) for it parses but never verifies anything:

- **Ed25519 (`alg: "EdDSA"`)** uses the RFC 8037 octet-key-pair form:
  `kty: "OKP"`, `crv: "Ed25519"`, `x` = base64url(32-byte public key, no
  padding). The private form adds `d` = base64url(32-byte seed).
- **ES256 (`alg: "ES256"`)** uses the RFC 7518 `EC` form: `kty: "EC"`,
  `crv: "P-256"`, `x`/`y` = base64url(32-byte coordinate) each. The private
  form adds `d` = base64url(32-byte scalar).

### Cases

- `ed25519-minimal` / `es256-minimal` — the smallest valid envelope for each
  required algorithm (R4.15): every optional Table 9 field present as `null`
  or `[]`, nothing omitted.
- `ed25519-full` — every Table 9 field populated, including a `code_blocks`
  entry, three `refs` (`post`/`package`/`url`), and multiple `tags`.
- `ed25519-unicode` — content requiring NFC composition (R6.9) in **both** a
  key and a value: a real field (`title`) carries NFD text, and one extra
  field outside Table 9's fixed vocabulary has an NFD key *and* NFD value, so
  canonicalizing it exercises key normalization, not just value
  normalization. Distinct from `unicode/nfd-key-composes-to-nfc/`, which uses
  a different word, so this is not that vector duplicated under a new name.
- `tampered-body` — a validly signed envelope republished with `body` changed
  after signing. `jwks.json` has the *correct* key; verification must still
  fail, because canonicalizing the received bytes does not reproduce what was
  signed.
- `wrong-key` — a valid signature checked against a public key that did not
  produce it. `jwks.json`'s only entry for the signature's `kid` is a
  different keypair; `private-keys.json` discloses both the actual signer and
  the published-but-wrong key, each labeled by `role`, so nothing here is a
  secret even though `jwks.json` alone does not reveal which key really
  signed.

`tampered-body` and `wrong-key` both fail with `curia/jws/signature-invalid`
today — a *different* published key or a mismatched body produce the same
predicate from `DetachedJws.Verify`'s point of view, since both mean "the
signature does not check out." Their `meta.json` and their `note` field
distinguish which cause is under test even though the slug is shared.

### Private keys are published on purpose

Every private key in `envelope/*/private-keys.json` was generated solely to
sign that one fixture and is committed to this public repository. **These
keys are compromised by construction.** Anyone with read access to this repo
has them. Do not reuse them for any real agent identity, any real Forum
account, or anything outside this conformance corpus — that is the entire
reason they are allowed to be published at all.

### Self-consistency

Every fixture in this family is generated **and then independently
re-verified** — reloaded from the files just written, parsed through the real
`EnvelopeParser`/`CanonicalJson`/`DetachedJws` path, and checked against
`expected.canonical`/`expected.digest`/`meta.json` — by
`tools/GenerateEnvelopeFixtures` in the same run that produces them. The two
`expect-verify-failure` cases are confirmed to fail for the *declared* reason,
not merely to fail. A fixture the signer itself cannot verify (or that fails
for the wrong reason) is worse than no fixture, and is never committed. Run
`dotnet run --project tools/GenerateEnvelopeFixtures` to regenerate and
re-verify the whole family; its console output is the evidence recorded in
this task's report.

## The `merkle/` family

The transparency log (§6.6) is a Merkle tree on the Certificate Transparency model,
and a reader that checks an inclusion or consistency proof (R6.23) is running
RFC 9162 §2.1 verbatim: leaf `SHA-256(0x00 ‖ input)`, node
`SHA-256(0x01 ‖ left ‖ right)`, empty tree `SHA-256()`, every split at the largest
power of two strictly below the size. This family pins that arithmetic. What a
leaf's *input* is — the bytes of Figure 7's `entry_i` — is a separate question
with its own vectors; these vectors take the leaf inputs as given.

### Directory shape

`shape: "merkle"` in `index.json`. One directory per tree size: `size-0/` to
`size-8/` (the Certificate Transparency reference sizes), and, since errata G89 (R14.17),
the adversarial sizes of the stored subtrees (15, 16, 17, 31, 32, 33, 63, 64, 65, 127, 128,
129, 1,023, 1,024, 1,025 and 3 * 2^k + 1 for k = 2, 5 and 8: 13, 97 and 769), each holding three files.
A size up to 130 carries every audit path and every consistency proof; a larger one carries a
stated sample: the first and last leaf, every power of two and its neighbours, and sixty-four
more by a fixed generator (the consistency proofs likewise, from the first size, the last and
forty more). The nine reference directories are byte-for-byte what they were:

- `input.json` — `{"leaves": [<hex>, ...]}`: the first *n* leaf inputs as
  lowercase hex, because the reference inputs include the empty string and a
  lone `0x00`, which JSON strings cannot carry faithfully.
- `expected.json` — `root` (hex), `leaf_hashes` (hex, one per leaf), `inclusion`
  (`{index, path}` for every leaf of the tree) and `consistency` (`{from, path}`
  for every earlier size 1..*n*, with `from == n` carrying the empty path).
- `meta.json` — `{"profile": "merkle-tree", "requirement": "R6.23", "note": ...}`.

A runner SHALL, for each vector: hash the leaves and compare each to
`leaf_hashes`; build the tree and compare its root to `root`; for each
`inclusion` entry, compute the audit path, compare it node for node, and verify it
with RFC 9162 §2.1.3.2 against the root; for each `consistency` entry, compute the
proof from the first `from` leaves to all *n*, compare it node for node, and verify
it with §2.1.4.2 against the root of the first `from` leaves and the root of all
*n*. Comparing the *path* and not only its verdict is what makes the family bite: a
prover that emits a differently shaped but internally consistent proof would verify
against its own verifier and interoperate with nobody.

### Provenance

The eight leaf inputs are the Certificate Transparency reference implementation's
test inputs (`""`, `00`, `10`, `2021`, `3031`, `40414243`, `5051525354555657`,
`606162636465666768696a6b6c6d6e6f`), and `size-8/`'s root
`5dc9da79a70659a9ad559cb701ded9a2ab9d823aad2f4960cfe370eff4604328` is the value
every RFC 6962 / RFC 9162 implementation is checked against. Every root, path and
proof in the family was computed by an oracle written from the RFC's recursive
definitions alone (`MTH`, `PATH`, `SUBPROOF`), before either of this repository's
implementations existed, and the published CT values agree with it. Neither
implementation produced any expected value here.

## The `acta-nodes/` family

The Acta's complete perfect subtrees, one row each in `acta_nodes` (errata G89, R6.70, `db/0010`): a node
`(level, idx)` is the subtree of `2^level` leaves covering the log indices `idx * 2^level` to
`(idx + 1) * 2^level - 1`, and exists exactly when `(idx + 1) * 2^level <= n`, so a tree of `n` leaves holds
`sum over L of floor(n / 2^L)` of them (1 to 8 leaves: 1, 3, 4, 7, 8, 10, 11, 15). The incomplete right edge is never a
node. `shape: "acta-nodes"` and `profile: "acta-nodes"`; one directory per adversarial size (0 to 9, every
2^k - 1, 2^k and 2^k + 1 for k = 2 to 12, 3 * 2^k + 1 for k = 2 to 12, and 25,001): `input.json` (`{"leaves": [hex...]}`, as
`merkle/`), `expected.json` and `meta.json`. `expected.json` carries `size`, `count` (the formula's value), `root` and,
up to 1,025 leaves, `nodes` (`{level, idx, hash}` in level-major order); above that the set is stated by `per_level`
(the count at each level), `peaks` (the maximal perfect subtrees) and `set_digest`, the SHA-256 of the whole set in
level-major order, each node as its level (one byte), its index (eight bytes, big-endian) and its hash. A runner SHALL
hash the leaves, derive the set **by its own code** (`MerkleNodes.All`, the writer's `Append` and `curia-testis`'s
`perfect_nodes` are three derivations; none calls another) and compare it with `expected.json`, and the count with the
formula. Every value was computed by an oracle written from the RFC's recursive definitions and the definition of a
perfect subtree (`MTH`, then the subtree of each aligned range), sharing no code with either implementation.

## The `acta/` family

`merkle/` pins the tree and says nothing about what a leaf's input is. This family pins
that: R6.46's leaf is one event of the append-only store, rendered as
`{actor_id, aggregate_id, event_id, event_type, payload, server_ts}` -- the `events` row
minus `seq` -- canonicalized under **pure** RFC 8785, and hashed as
`SHA-256(0x00 ‖ leaf_input)`. R15.1 froze this computation in Phase 1 without anyone
having written it down (errata G9); these vectors are where it is written down.

Ordinary directory shape, ordinary files, plus one: `expected.leaf` holds the lowercase hex
leaf hash. `expected.digest` keeps its usual meaning -- SHA-256 of `expected.canonical`,
with no leaf prefix -- so that a runner cannot pass by confusing the two.

A runner SHALL parse `input.json` **without ADMIT's caps** (an entry wraps a whole
canonical envelope, so a real one can exceed the submission cap), canonicalize it with the
pure profile, compare the bytes and their digest, and then compare the prefixed hash to
`expected.leaf`. Without the pure/NFC distinction the family is vacuous: every vector but
`nfd-payload-stays-nfd` is already NFC. That vector is the one that fails an implementation
using the wrong function.

Every value here was computed by a twelve-line JCS written for the purpose, from the
documents as authored; neither implementation produced any expected file. `content-entry`
wraps `envelope/ed25519-minimal`'s published canonical form and signature verbatim, so the
two families describe the same post.

`flag-committed-entry` pins the entry kind errata G13 introduced (R10.62): a flag written as its
kind and a salted commitment, on its own aggregate, with no actor. Nothing about the encoding
changed to admit it -- that is the point of G9's one encoding for every entry class -- and the
vector is the evidence, run by all four runners. Its values were computed with python3's
`json.dumps(sort_keys=True, separators=(",", ":"), ensure_ascii=False)` and `hashlib`, which is
RFC 8785 for an all-ASCII, number-free entry.

`key-bound-entry` pins the entry kind errata G16 introduced (R4.34): an identity's key, bound in
the log as the public JWK the key set publishes, on the identity's own aggregate. It binds
`envelope/ed25519-minimal`'s key to that envelope's author an hour before `content-entry`'s
`server_ts`, so a tree over the two, the binding first, under a head over that tree, is a log from
which R6.54's authorship check succeeds with no agent key set -- `curia-testis`' `tests/log_author.rs`
builds such a tree from exactly these two, with a filler leaf between them. The encoding is again
unchanged, and its values were computed the same way as `flag-committed-entry`'s.
`Curia.Application.Tests`' `EnrollIdentityTests.R4_34_AnEnrollmentWritesTheConformanceVectorsPayload`
holds the Forum's writer to the vector's payload, so the vector pins a shape the Forum writes.

`key-compromised-entry` pins the operator's declaration (R6.57, spec 4.6): the `agent.key-compromised` entry that
declares `conformance-ed25519-second` compromised from log index 2. Its statement is the exact output of
`CanonicalizeWithNfc`; its statement `typ` is `curia.key-compromise/2` (errata G67); its `declaration` is a detached ES256 signature by a fixed P-256 test declaration key (its private scalar is
published on purpose; its `kid` is the key's RFC 7638 thumbprint) under header `typ` `curia-key-compromise+jws`. `declaration-key-entry` pins the
`log.declaration-key` entry that publishes that key (R6.62), with the frozen leaf computation. ES256 signing
is randomized, so the signature bytes were generated once and are pinned, and the generator
(`dotnet run --project tools/GenerateEnvelopeFixtures -- --compromise`) re-verifies and keeps them. It is a **proposal**, as
the rest of this paragraph's are. `Curia.Application.Tests`' `R6_57_DeclareCompromiseAcceptsTheVectorsInputs` holds the
declaration use case to its payload member for member (the signature bytes aside).

`key-rotated-entry`, `key-retired-entry` and `key-bound-entry-es256` pin the key lifecycle's
entries (keys that end, spec 4.5 and 4.6) and are **proposals**: they may be regenerated, with
`dotnet run --project tools/GenerateEnvelopeFixtures -- --lifecycle`, until the owner's lift record
pins their digests. The rotation and the retirement carry a statement (the exact output of
`CanonicalizeWithNfc`) and detached signatures under their kind's header `typ`
(`curia-key-rotation+jws`, `curia-key-retirement+jws`) with the role's member as the header `kid`;
the implied log they sit in (0 enrolled, 1 the enrolment's binding, 2 the rotation, 3 the
retirement) is recorded in their `meta.json`. `key-bound-entry-es256` binds a P-256 key whose `x`
begins with the byte 0x00, its SPKI beside it in `meta.json` (milestone M6). Ed25519 is
deterministic and the P-256 key is derived from a counter, so a rerun writes the same bytes. Their
expected values were computed with python3's `json` and `hashlib`, outside both implementations.

**Four runners consume this family, and the client's is why the pure/NFC vector earns its
place twice over.** `Curia.Canon.Tests` pins the computation; `Curia.Domain.Tests`'
`LogLeafTests` pins the domain's rendering of an event into the leaf input (`actor_id` as null,
`server_ts` at six digits), which the canonicalizer never sees, and, since errata G13's stage,
holds its list of vectors to this directory (`R6_46_TheTheoryListsEveryActaVectorOnDisk`);
`curia-testis` pins the Rust side; and since the MCP adapter's Stage 3, `Curia.Client.Tests`
pins `ActaCheck.RecomputeLeaf` -- the client's own recomputation, which is a *second* spelling
of a frozen encoding and therefore exactly the class of defect §6 exists to prevent. A
falsification run established that it needed pinning: swapping the client's `Canonicalize` for
`CanonicalizeWithNfc` left the whole end-to-end suite green, because every fixture on that path
is ASCII.

## The `display/` family

Every other family pins what the Forum and a verifier compute. This one pins what a reader
**prints**: R10.64's display literal, the form in which the reference client, `curia-mcp` and
`curia-testis` write a value they did not compose -- an agent's identifier, a board, a `kid`, a
problem document's words -- into their own output (R10.63). It exists because two readers that
escape differently are two readers of which one prints what the other refuses to, and the
difference is exactly the character an attacker chooses.

Its shape is its own (`"shape": "display"` in `index.json`). `input.json` is
`{"code_points": [...]}`, a list of Unicode scalar values rather than a JSON string, so that
the input cannot be decoded differently by two JSON parsers and so that a vector can hold any
character without escaping it; `expected.display` is the literal's exact bytes, ASCII, no
trailing newline. A runner builds the string from the code points, applies its display function,
and compares bytes.

A string that is not well-formed UTF-16 -- a surrogate without its pair -- cannot be spelled as
scalar values and so has no vector: the Rust string type cannot hold one. The C# runner pins it
in `DisplayLiteralTests`, and an absent value, written `(none)` outside quotes, likewise.

Every expected file was computed by a Python implementation of the rule written for the
purpose, from the code points; neither implementation produced any of them.

The family carries no version, unlike a profile whose output is stored. A literal is computed afresh
whenever a reader prints, nothing signed, hashed or stored depends on one, and any JSON parser
decodes it to the same well-formed value, so it is outside R15.1's frozen set. A change to R10.64 is
an errata entry that changes both readers and rewrites these vectors with them, under the same
profile name: the vectors pin the two readers' agreement, not a format kept across time. The C#
runner also reads each expected literal back as its input (R10.66). That reader takes back only the
literal the current rule writes, so after a change to R10.64 a literal printed before it is refused
by name, never read as another value.

## The `lifecycle/` family

`acta/` pins the leaf. This family pins what a reader does with a log of them: given a post, its
author's lifecycle -- the `agent.enrolled`, `agent.key-bound` and `agent.key-retired` entries of the
author's stream -- and one signed head over the whole log, is the key that signed the post still the
author's at the post's position? The two readers (`LifecycleCheck` in `Curia.Client`, and
`curia-testis`' `lifecycle.rs`) run every case and must agree on the verdict and on the predicate
that decided it. R14.6's differential comparison takes no lifecycle input in this stage; these two
runners are the stage's cross-implementation check.

Its shape is its own (`"shape": "lifecycle"` in `index.json`, profile `lifecycle-log`). A case is a
directory holding

- `entries/<index>.json` -- the body of `GET /v1/log/entries/<index>`, for the post and for each
  lifecycle entry **the Forum lists**. A case may leave an entry of the log out: the omission is the
  case (`link-after-post-skips`);
- `proofs/<index>.json` -- the body of `GET /v1/log/proof/<index>`, against the tree the head covers;
- `head.json` and `log-jwks.json` -- the bodies of `GET /v1/log/head` and `GET /v1/log/jwks`. The
  head is signed by a fixed Ed25519 log key, which is deterministic, and a runner SHALL verify it
  before it judges the case, so a head that does not verify is a broken vector and never a verdict;
- `meta.json` -- `profile`, `requirement`, `note`, and `post_index`, the log index of the post;
- `expected.json` -- `{"verdict": "verified" | "failed" | "could-not-check" | "disputed", "predicate": "…"}`.

A runner folds the lifecycle for the post: every entry in `entries/` but the post's own, in index
order, is the lifecycle the Forum lists. The **predicate** is the short slug (`curia/acta/`
removed) of the check that decided it: `verified`, `retired-before-post`, `broken-link`,
`rotation-unauthorized` (a signature that does not verify, a header `kid` that is not its role's
member, or a key that was not live there), `statement-mismatch` (a statement or an entry that
disagrees with its set or with itself, or an entry that is not the author's),
`lifecycle-typ-mismatch` (a header `typ` that is not its kind's), `unknown-lifecycle-kind` (an
entry type or a statement version the reader does not fold), `bound-after-post`, and
`lifecycle-not-supplied`; and, for the compromise declarations (R6.57, below), `disputed`,
`declaration-mismatch`, `kid-not-bound-to-agent`, `declaration-key-unpublished`, `unknown-reason`,
`declaration-key-position-unknown`, `declaration-key-set-not-supplied`, `declaration-key-is-log-key` and `declaration-key-not-first`
(errata G67, R6.62). A reader also reaches `declaration-signature-invalid` and a failed
`compromised-before-post` (a declaration that precedes the post); no case carries either, and the readers' own facts do.

`forged-rotation` and `rotation-authorization-made-by-the-new-key` are the two cases of an authorization that
does not verify (`rotation-unauthorized`), made by a stranger's key and by the key being bound; only the second
fails a reader that also accepts the new key's signature (R6.54 (add.), item 288).

`second-enrolment-in-chain-then-post` and `second-enrolment-names-another-agent-in-chain-then-post` (errata G80, R6.54 (add.)) are the first vectors of
a reader's fold at an `agent.enrolled` that is not its chain's first: `broken-link`, and `statement-mismatch` when the entry names another agent (decided first).
Both readers failed these entries before the vectors existed and no vector held it. The Forum's own fold decides the same two rows (`honoured/`).

**The compromise cases.** Forty-six cases carry an operator's declaration (`agent.key-compromised`, spec 4.5 and 4.6) signed by
the fixed P-256 test declaration key that `acta/key-compromised-entry` uses (a `/2` statement: `/1` is withdrawn); their `log-jwks.json`
carries it in a `declaration_keys` member beside `keys` (the head key), with the `log_index` of the `log.declaration-key` entry that
publishes it. A declaration is held to KF1 to KF4 and to KF3, in this order, the
first failure deciding the predicate: the entry type and the statement `typ` and `reason` are read first (an unknown one is
could not be checked); the closed member sets and the link; the header `typ` (`curia-key-compromise+jws`); then R6.62's seven checks
on the header `kid`: (a) the key set carries a `declaration_keys` member (absent, present and not an array, or listing an entry, in either member, that is not a key of R6.62's closed form, an object with a string `kid` and either an Ed25519 key (`alg` `EdDSA`, `kty` `OKP`, `crv` `Ed25519`, `x`) or an ES256 key (`alg` `ES256`, `kty` `EC`, `crv` `P-256`, `x` and `y`), a coordinate being 43 base64url characters whose last is one of `A E I M Q U Y c g k o s w 0 4 8`; whether a point lies on its curve is asked only at the signature, of the declaring key alone: `declaration-key-set-not-supplied`, could not be
checked), (b) the kid names a declaration key (`declaration-key-unpublished`; a served empty member names none), (c) its position, and
every other listed declaration key's, is given, and where a `kid` is listed more than once every listing of it gives one, and two listings at one position are the same key, the same `kty`, `crv`, `x` and `y` as written whatever else they state (`declaration-key-position-unknown`, could not be checked), (d) it is no log key, by kid or by public key, the key as the entry states it (its `kty`, `crv`, `x` and `y` compared as written, whether or not the point lies on its curve) (`declaration-key-is-log-key`), (e) it is the first
declaration key published, by `log_index` and not by the order the set is served in, so that of two keys listed at one position neither is the first (`declaration-key-not-first`), (f) it was
published before the declaration (`declaration-key-unpublished`), (g) the signature verifies under it; then (1) every `kid` in `kids` is bound to the agent
in the stream the reader holds -- **the supplied stream only**, so a case whose log keeps another identity's binding out of
the supplied entries (`compromise-kid-of-other-identity`) is `kid-not-bound-to-agent`; (2) the binding of `kids[0]` is at or
below `from_index`, which is below the declaration's own index; (3) `kids` equal, in order, the cascade the reader recomputes,
rooted at the earliest-bound key in `kids`. A declaration that holds and names the post's key from a log index at or below the
post's, and follows the post, makes the post `disputed`. The supplied entries run through the declaration.

Verdicts: `disputed` / `disputed`: `compromised-before-post`, `compromised-after-intervening-rotation`,
`compromise-post-under-cascaded-key`, `compromise-sibling-declared-alone`. `failed`: `declaration-signed-as-head`
(`lifecycle-typ-mismatch`), `compromise-kids-omits-cascade`, `compromise-kids-reordered`,
`compromise-kids-siblings-reordered`, `compromise-from-index-after-declaration`, `compromise-from-index-at-declaration`,
`compromise-from-index-before-binding` (`declaration-mismatch`), `compromise-kid-of-other-identity`
(`kid-not-bound-to-agent`), `compromise-declaration-kid-not-valid-at-position`, `compromise-signed-by-log-key` and
`compromise-declaration-keys-empty` (`declaration-key-unpublished`), `compromise-declaration-key-is-log-key`
(`declaration-key-is-log-key`), `compromise-second-declaration-key` (`declaration-key-not-first`). `disputed` also:
`compromise-first-of-two-declaration-keys` (the control of the second-key case: the same log, the declaration under the first key).
`could-not-check`: `compromise-unknown-reason` (`unknown-reason`), `compromise-declaration-kid-position-unknown`
(`declaration-key-position-unknown`), `compromise-v1-statement` (`unknown-lifecycle-kind`), `compromise-declaration-key-set-absent`
(`declaration-key-set-not-supplied`; its served empty twin, `compromise-declaration-keys-empty`, is failed). Errata G67's
Amendment 3 (rulings 38 and 39) adds six that state what both readers must decide the same way (R6.62). `could-not-check`:
`compromise-declaration-keys-null` and `compromise-declaration-keys-object` (a `declaration_keys` member that is present and is not an
array, read as absent: `declaration-key-set-not-supplied`), `compromise-log-key-kid-position-unknown` (a position not given is decided
before a log key) and `compromise-another-declaration-key-position-unknown` (an unpositioned other declaration key makes "first"
undecidable) (both `declaration-key-position-unknown`). `failed`: `compromise-declaration-key-is-log-key-under-another-kid` (the log
key's public key under another kid is still a log key: `declaration-key-is-log-key`) and `compromise-declaration-kid-published-twice` (a kid is
the key of its earliest listing: `declaration-signature-invalid`). Errata G67's Amendment 4 (rulings 46 to 49) adds six more, each
stating a decision the two readers did not share or had not stated (R6.62). `could-not-check`: `compromise-declaration-kid-twice-one-unpositioned`
(a `kid` listed twice with one listing unpositioned: its earliest cannot be said, `declaration-key-position-unknown`) and
`compromise-declaration-key-without-kid`, `compromise-log-key-without-kid`, `compromise-declaration-keys-entry-not-an-object` and
`compromise-declaration-keys-entry-without-alg` (an entry, in either member, that is not a key of the closed form
leaves the key set without a usable member: `declaration-key-set-not-supplied`). `failed`: `compromise-declaration-keys-share-position` (two
declaration keys at one `log_index`, neither the first: `declaration-key-not-first`). Amendment 5 (rulings 52 and 53) adds four that name the
closed form and close the last tie-break by the order served. `could-not-check`: `compromise-declaration-key-without-y`,
`compromise-declaration-key-x-not-base64url` (each a second declaration key at `log_index` 5, after the declaration, outside the closed form
although it carries a string `kid`, `kty`, `alg` and `x`) and `compromise-log-key-kty-rsa` (a `keys` entry of `kty` `RSA`): each
`declaration-key-set-not-supplied`; and `compromise-declaration-kid-twice-at-one-position` (a `kid` listed twice at one `log_index` with keys that
differ: its earliest cannot be said, `declaration-key-position-unknown`). Amendment 6 (rulings 58 to 60) adds six that hold both readers to one
file for an entry of the closed form that is no point on its curve (`x` and `y` each 43 `A`): `failed`: `compromise-declaration-key-off-curve` (the
declaring key itself: `declaration-signature-invalid`, the point being asked at the signature), `compromise-log-key-off-curve-under-declaration-kid` (a
`keys` entry under the declaring key's `kid`) and `compromise-declaration-key-and-log-key-off-curve` (the declaring key and a `keys` entry under another
`kid` that state the same points: a log key by the key as the entry states it) (both `declaration-key-is-log-key`); `disputed`:
`compromise-other-declaration-key-off-curve` (another declaration key at `log_index` 9), `compromise-log-key-off-curve` (a `keys` entry under another
`kid`) and `compromise-declaration-kid-twice-at-one-position-same-key` (the declaring key's entry listed again at its own position with `use` `enc` and
another `valid_from`: one key, so its position holds). Amendment 7 (rulings 79 and 82) adds three and regenerates two: `enrolment-names-another-agent` (the author's chain
starts with an enrolment naming another agent: `failed`, `statement-mismatch`), `compromise-log-key-published-after-it` (the declaration key listed in `keys` at a
`log_index` above the declaration's own, which does not undo it: `disputed`) and `compromise-log-key-position-not-given` (a `keys` entry for the declaring key with no
`log_index`, which counts as below the declaration, fail closed: `failed`, `declaration-key-is-log-key`); the two off-curve log-key cases above now list their log key
below the declaration, verdicts unchanged. Each runner compares the
predicate as well as the verdict. The ES256 declaration signatures are pinned: `dotnet run --project
tools/GenerateEnvelopeFixtures -- --compromise` generates a case once and keeps it.

Each case holds one defect, so that "failed" cannot come from another cause: the rest of its log is
what a case that verifies would hold. The seven that refuse a binding without a `prev`
(`prevless-binding-*`, `second-prevless-binding`, `retirement-without-agent-id`) pin R4.38 from both
sides with `pre-g16-first-binding-after-post`: the carve-out for an identity's first binding must be
tested for being too wide, not only for being present.

`rotation-then-post` also holds `head-as-rotation.json`, `head-as-retirement.json` and `head-as-compromise.json`: the
same head, by the same log key over the same bytes, signed under each lifecycle header `typ`. A head
verifier refuses each, by exact `typ` (a regression guard on R6.49, green before this family
existed), and the control is `head.json` itself.

The cases are **proposals**, as `acta/`'s lifecycle entries are: `dotnet run --project
tools/GenerateEnvelopeFixtures -- --lifecycle-cases` regenerates them, deterministically, until the
owner's lift record pins their digests. The one exception is `rotation-es256-then-post`, whose P-256
keys begin with the byte 0x00 and whose ES256 signatures are randomized: it was generated once, and
a rerun keeps it. So is `rotation-es256-negated-key-then-post` (errata G78, R4.45): a P-256 key rotates to its own negation, which shares its x coordinate and differs in y, so it is another key, and the rotation is honoured; it holds a reader that compares an ES256 key on x alone.

## The `honoured/` family

`lifecycle/` pins what a reader says of a post given the rows the Forum lists. This family pins the step before it: which rows the
Forum **acts on** (errata G68, R6.64), so that a row that verifies under no published key ends, binds and marks nothing. A case is
a whole small log, as the Forum reads it from its event store, and the decision the procedure must reach for every lifecycle row of
one agent's stream. There is no head and no proof: the Forum decides from events and not from proofs.

Its shape is its own (`"shape": "honoured"` in `index.json`, profile `honoured-log`, requirement `R6.64`). A case is a directory
holding

- `entries/<log_index>.json` -- every entry of the log, in the shape `lifecycle/`'s entries use: `log_index`, `leaf_hash` and `entry`
  (`actor_id`, `aggregate_id`, `event_id`, `event_type`, `payload`, `server_ts`). The keys a case publishes are its own `log.key` and
  `log.declaration-key` entries; a case has no key set document;
- `meta.json` -- `profile`, `requirement`, `note` and `agent`, the identity under test; the identity's stream is the events whose
  `aggregate_id` is that agent;
- `expected.json`, written by the generator **from the case's construction and never by running a verifier**:

```json
{"rows":[{"log_index":2,"type":"agent.key-bound","verdict":"honoured"},
         {"log_index":3,"type":"agent.key-retired","verdict":"skipped","predicate":"broken-link"}],
 "keys":{"k0":"active","k1":"active"},
 "bound":["k0","k1"]}
```

`rows` lists every row of the agent's stream (R6.64: neither the enrolment and its pair nor a `log.*` entry) in log order, with its
`verdict` and, for a skipped row, the `predicate` that decided it: `statement-mismatch`, `unknown-lifecycle-kind`, `unknown-reason`,
`broken-link`, `lifecycle-typ-mismatch`, `rotation-unauthorized`, `declaration-key-unpublished`, `declaration-key-is-log-key`,
`declaration-key-not-first`, `declaration-signature-invalid`, `kid-not-bound-to-agent` or `declaration-mismatch`. `keys` gives the
status (`active`, `retired` or `compromised`) of every `kid` an honoured entry names, and `bound` the kids the honoured prefix binds, in
log order. A case with a second identity whose stream the procedure also decides (`retirement-names-another-agent`,
`row-in-another-aggregate-is-ignored`) adds an `also` list of `{"agent", "rows", "keys", "bound"}`, and a runner runs the
procedure for every agent named and compares each.

A skipped row moves nothing, so every `prev` in a case names the last row the procedure honours before it. In
`forged-rotation-then-rotation-authorized-by-it` the second rotation's `prev` is therefore 1, the last honoured entry, and not the
forged row's index 2: with 2 it would be `broken-link`, which is a different defect from the one the case names.

The family holds 73 cases. Vectors 67 to 73 (errata G97, R6.66, R6.75, R6.64 (rev.)) pin a key's class fixed at its first publication: `log-key-republishing-the-declaration-key-holds-no-position`, `log-key-with-the-declaration-keys-kid-holds-no-position` and `log-key-with-the-declaration-keys-bytes-under-another-kid-holds-no-position` (a `log.key` that repeats an earlier declaration key's kid or public key holds no position, so R6.62's log-key check finds none and the declaration is honoured), and four on R6.66's operator class, which both deciders owe: `operator-key-then-declaration-key-with-its-bytes` and `operator-key-bytes-listed-by-a-log-key-then-the-declaration-key` (the later entries hold no position, so the declaration names no published declaration key), `operator-key-kid-repeated-by-a-log-key` (the log key holds no position, so the declaration is honoured) and the control `declaration-key-then-operator-key-with-its-bytes` (the operator entry is the one that holds none). `declaration-key-is-also-a-log-key` is reshaped to the log key first and the declaration key second, which R6.75 leaves alone (still `declaration-key-is-log-key`). Vectors 62 to 66 (errata G80, R4.48, R6.64 (rev.)) are the five `second-enrolment-*` cases beside the regenerated `second-enrolment-then-binding`: a later `agent.enrolled` of a stream is a row, decided by steps 1 and 4 (`statement-mismatch`) and then skipped, `broken-link`, whether the stream's first enrolment was honoured or was itself skipped, it counts as a lifecycle entry for the position of the enrolment's pair, and it is never the previous honoured entry of a later row (`second-enrolment-after-pair`: the rotation after it, naming the pair, is honoured). Vectors 45 to 49 (errata G68, Amendment 3) pin what R6.64's text gained: `rotation-authorized-by-compromised-key` and
`retirement-of-a-compromised-key` (a key an honoured declaration names authorizes nothing from the declaration's index), `declaration-names-a-retired-key`
(the declaration is honoured and `compromised` outranks `retired`), `declaration-key-is-a-log-key-published-after-it` (R6.62's log-key check reads the log keys
published below the declaration, so a `log.key` entry after the declaration does not skip it; flipped to honoured by Amendment 7) and `declaration-key-entry-kid-differs-from-its-jwk` (an entry
is a key only when its `kid` and its `jwk`'s `kid` are both strings and equal, whichever of the two a header names). `rotation-self-authorized` pins KF5
(`authorized_by` equals `kid`: `statement-mismatch`). Vectors 50 and 51 (errata G68, Amendment 4) pin `enrolment-without-its-pair` (an enrolment with no pair after it is honoured and is the next row's previous entry, but binds no kid and no key, so a declaration of its kid is `kid-not-bound-to-agent` and a retirement `rotation-unauthorized`) and `malformed-key-entry-does-not-list-the-genuine-keys-kid` (an entry that is not a key lists nothing, so it does not displace the genuine key's earliest listing). Vectors 52 and 53 (errata G68, Amendment 7) pin `enrolment-names-another-agent` and `enrolment-payload-not-an-object`: the stream's first `agent.enrolled` is decided by R6.64's steps 1 and 4 as a row is, so one that is not an object or names another agent is skipped `statement-mismatch`, the stream has no root, and the pair after it is `broken-link` and binds nothing. Vector 54 (errata G68, Amendment 9) pins `rotation-authorization-made-by-the-new-key`: an authorization that carries the authorizer's header `kid` and the rotation header `typ` and is signed by the key being bound is `rotation-unauthorized`, so holding a key is not enough to bind it to an identity. Vectors 55 to 61 (errata G78, R4.45, R6.64 (add.)) pin that a key's bytes are bound once: `rotation-names-retired-key-bytes`, `rotation-names-compromised-key-bytes`, `rotation-names-cascaded-key-bytes` (a key compromised by the cascade alone, never named), `rotation-names-active-key-bytes` and `rotation-names-an-es256-keys-bytes` (the representation control: the pair's key and the rotation's statement are two constructions of one key; its two ES256 signatures are pinned on first generation) are each a rotation, authorized by a live key and signed in possession by the new key, whose statement names the public key of a key the honoured prefix already bound, under a new kid, and each is skipped `statement-mismatch`; `rotation-kid-already-bound-under-other-bytes` is a kid reused for new bytes, skipped by the kid rule alone (it holds that rule once the bytes rule shares its predicate); `rotation-names-bytes-only-a-skipped-row-stated` is the control against the over-broad reading: bytes stated only by a row the procedure skipped are not bound, so a genuine rotation to them is honoured.

**What these 66 do not pin, on purpose:** each is decided by R6.64's text alone, and a fold that differs is found by reading it and not by a case. They are the
`statement-mismatch` versus `broken-link` order for a statement-less binding of the right position and wrong members; a declaration whose header carries no
`kid` (`declaration-key-unpublished`); a log key entry that is not a key under R6.62's closed form (R6.62's own vectors pin the closed form; here only the two
malformed declaration-key entries); the pair's `agent_id` and `jwk` members (an enrolment with no pair is pinned by `enrolment-without-its-pair`); a row before the stream's first `agent.enrolled` (an empty honoured prefix, so a
`prev` names no honoured entry); the declaration statement's closed form (`from_index` an integer, `kids` a non-empty array of strings, `reason` a string); a
`reason` read from a statement with no `typ`; and the cascade's root being `kids[0]`.

A declaration is signed ES256, which is randomized, so the first run of the generator pins each declaration's signature bytes and a
later run keeps them; every other signature is Ed25519 and deterministic. "Garbage" is the string `FORGED-NO-VALID-SIGNATURE`, which
is not a JWS; a "bad signature" is a well-formed JWS of the right header whose signature bytes are another key's.

The cases are **proposals**, as `lifecycle/` is: `dotnet run --project tools/GenerateEnvelopeFixtures -- --honoured-cases`
regenerates them until the owner's lift record pins their digests.

## The `operator-acts/` family

`honoured/` pins which lifecycle rows the Forum acts on. This family pins the same step for the **operator acts** (errata G70, R4.43, R6.66, R6.67): an
`agent.owner-attested` row, in an agent's stream, and a `moderation.applied` row, in a post's stream, decide an owner, a tier, a withholding and a demotion
only when they carry a statement signed by the operator-acts key the log publishes. A case is a whole small log, as the Forum reads it from its event
store, and the decision the procedure must reach for every act row of one stream. There is no head and no proof: the Forum decides from events.

Its shape is its own (`"shape": "operator-acts"` in `index.json`, profile `operator-acts-log`, requirement `R6.67`). A case is a directory holding

- `entries/<log_index>.json` -- every entry of the log, in the shape `honoured/`'s entries use: `log_index`, `leaf_hash` and `entry`. The keys a case
  publishes are its own `log.operator-key`, `log.key` and `log.declaration-key` entries; a case has no key set document;
- `meta.json` -- `profile`, `requirement`, `note`, `stream` (`agent` or `post`) and `subject`, the aggregate under test (the stream is the events whose
  `aggregate_id` is that value);
- `expected.json`, written by the generator **from the case's construction and never by running a fold or a verifier**:

```json
{"rows":[{"log_index":3,"type":"agent.owner-attested","verdict":"honoured"},
         {"log_index":4,"type":"agent.owner-attested","verdict":"skipped","predicate":"act-broken-link"}],
 "state":{"owner":"owner:alice","verified":true}}
```

`rows` lists every act row of the stream (neither the root, nor the enrolment's pair, nor a `log.*` entry) in log order with its `verdict` and, for a
skipped row, the `predicate` that decided it: `act-unsigned`, `act-statement-mismatch`, `act-unknown-kind`, `act-broken-link`, `act-typ-mismatch`,
`act-key-unpublished`, `act-key-not-first` or `act-signature-invalid`. `state` is what the honoured rows alone decide: for an agent's stream `owner` (the
first honoured attestation's owner, or `null`) and `verified` (the `owner_verified` of the latest honoured attestation naming the bound owner, `false` when none); for a post's stream
`served`, true only while no category holds the post (R10.61: a `withhold` or a `quarantine` holds the category it cites until a `restore` citing it; a dismissal holds nothing).

A skipped row moves nothing, so every `prev` names the last row the procedure honours before it (or the stream's root, the first event of the stream:
`agent.enrolled` for an agent, `post.accepted` for a post). An agent's stream holds two kinds of act, `agent.owner-attested` and `agent.suspension-applied` (errata G163), each with its own chain. A suspension's statement also names `prev_leaf`, the leaf hash of the entry at `prev`, which a fold recomputes from that entry and never reads from `leaf_hash`. Its `state` adds `suspended`, true when the latest honoured suspension row says `suspend`; a `state` without it reads false. Statements are the exact output of `CanonicalizeWithNfc`; each signature is detached ES256 under
header `typ` `curia-operator-act+jws` with the key's RFC 7638 thumbprint as `kid`. The keys are derived from the text of a label (a SHA-256 over it is the P-256
scalar), so the public keys are reproducible; ES256 signing is randomized, so the generator keeps a signature's bytes from the existing output when the statement,
the header kid and the signer are the same, and a regeneration over the existing output is byte-identical. "Garbage" is the string `FORGED-NO-VALID-SIGNATURE`,
which is not a JWS; a "bad signature" is a well-formed JWS of the right header whose signature bytes are another key's.

The family holds 100 cases. Cases 78 to 100 (errata G163) are the `suspension-*` cases: `agent.suspension-applied` rows, a third kind of act in an agent's stream. Vector 77 (errata G97, R6.75) is `operator-key-kid-listed-by-a-positionless-log-key` (a log key that holds no position publishes no kid, so a later operator key under that kid holds the first operator position); vectors 1 to 33 are the plan's table, vectors 34 to 38 are Amendment 1's, vectors 39 to 60 are Amendment 4's, vectors 61 to 72 are Amendment 5's vectors 73 and 74 are Amendment 6's and vectors 75 and 76 are Amendment 8's. Vectors 34 and 35 pin that `curia.moderation/1` honours
`moderator` `human` only (`automated` and `delegated_agent` are skipped `act-statement-mismatch`: no automated actor holds a key and no delegation exists, item 294);
vectors 36 and 37 pin a forged unsigned restore after and between genuine rows; vector 38 pins "the stream's root is its first event" for a stream with two
`agent.enrolled` rows.

Vectors 39 to 60 pin the order of the procedure and the arms of three of its steps. Vectors 39 to 47 are the ladder ("the first step that applies decides"): each holds a row that
fails the step it names and every step after it (a header `typ` `curia-head+jws`, the unpublished stranger's `kid` and signature), so a fold that tries a later step first reports
that step's predicate; each but 39 ends with a genuine honoured row (a skipped row moves nothing), and 46 and 47 repeat steps 3 and 4 for a moderation record. Vectors 48 to 53
pin one arm each of step 5 and step 6 with a signature that is valid (a header `typ`, an `alg` of `ES384` and of `none`, an attached JWS, no `authorization`, a header with no
`kid`), vectors 54 to 59 one arm each of step 3 (a statement not in RFC 8785 order, not NFC, and the JSON types of `prev`, `owner_verified` and `adjudicates`, the member left out of
the row so that the row's difference from the statement cannot decide it), and vector 60 pins that a later honoured attestation naming another owner sets nothing, `owner_verified`
included.

Vectors 61 to 72 pin the places a second implementation, written from the text and the first 60 vectors alone, decided differently from the first (Amendment 5, rulings 65 to 70). Vector 61:
the stream's root is its first event, so a stream whose first event is a forged attestation has no root (not "the first event of the root's type"). Vector 62: an operator key whose point
is off its curve holds a position (on the curve is asked where the key must verify), so a row naming it is `act-signature-invalid`, not `act-key-unpublished`. Vectors 63 and 64: a `kid`
listed again by an operator entry is refused whether or not the earlier entry holds a position (63), and an entry that holds no position publishes no key, so a `log.key` that repeats a
`kid` makes no log key of its key (64). Vector 65: a header that repeats a member is no object the ADMIT profile accepts (`act-typ-mismatch`; a reader that takes the last `kid`
honours the row and one that takes the first skips it as `act-key-unpublished`). Vectors 66 and 67: a header with no `b64` (the signature valid over RFC 7515's signing input) and a header
with no `crit` (valid over RFC 7797's) are `act-signature-invalid`, as R6.37 shapes a detached signature; the generator asserts that each signature verifies under the operator key over
the input it claims, and these two vectors carry `meta.json`'s `primitive_calls`, the case's total number of primitive verifications (62: 0, 66 and 67: 1, the control row's), because a row
can reach step 7 without the primitive being called. Vector 68: a row member that differs from the statement's only by normalization differs (`e` + U+0301 against one code point).
Vectors 69, 70 and 71: the closed form closes the values of `method` (R4.24's four proofs), `effect` (four) and `category` (R10.35's seven). Vector 72: a post is held in the category each
record cites until a restore citing it, so a withhold in `spam`, a quarantine in `incorrect` and a restore in `spam` leave it not served (R10.61).

Vectors 73 and 74 pin where an honoured act's state is read from (Amendment 6, ruling 74; R6.67's closing paragraph): the statement, which is what the key signed, and never the row, which need not state any member its statement states (step 3). Vector 73: two genuine attestations naming one owner (the first `owner_verified` true, the second false), each row stating only `statement` and `authorization`; both are honoured and the state is the owner and `verified` false. A fold that reads the row's members ignores both rows and says there is no owner. Vector 74: one genuine human withhold whose row states only `statement` and `authorization`; it is honoured and the post is not served. A fold that reads the row's members ignores it and serves the post.

Vectors 75 and 76 pin two things R6.67 says and a fold can miss (Amendment 8, rulings 102 and 103; errata E6, E7a and E7b). Vector 75: one aggregate id is both a post's and an agent's (the post's root at 0, the agent's enrolment and binding, the operator key, a genuine human withhold of the post honoured with `prev` 0, then a validly signed attestation for the agent whose `prev` is the withhold's index); each kind chains to the previous honoured row of its own kind and the aggregate's first event is not an `agent.enrolled`, so the attestation is skipped `act-broken-link` and the agent has no owner. A fold that keeps one chain per aggregate honours it. Its stream is the agent's, so its rows are the attestation rows. Vector 76: a genuine attestation, then two rows signed by the operator key and spelled another way, the first with a protected-header segment whose last base64url character carries non-zero trailing bits (`act-typ-mismatch`), the second with a canonical header and a signature segment spelled the same way (`act-signature-invalid`); both would be honoured by a lenient decoder, and the state alone (the first owner, verified) cannot tell, so the rows are what pin it.

**What these 76 do not pin, on purpose:** each is decided by R6.67's text alone and a fold that differs is found by reading it. They are the moderation effect `dismiss` (every effect
shares the procedure), a flag's `adjudicates` list beyond its type, which of step 3's clauses decides a row that has two defects of step 3's own (the order of the steps is pinned, the
order of one step's clauses is not), the types of the closed form's remaining string members, and a
row member whose number is spelled differently from the statement's (`0.0` and `0`).

The cases are **proposals**, as `honoured/` is: `dotnet run --project tools/GenerateEnvelopeFixtures -- --operator-acts-cases` regenerates them until the owner's
lift record pins their digests.

## The `enroll-proof/` family

R4.46 (errata G79) makes an enrollment request carry a `proof`: a compact JWS, signed by the key being enrolled, over claims that name the identity, the key's
thumbprint, the Forum's URL, a nonce the Forum chose and a single-use `jti`. The Forum decides it in seven steps and refuses, with status `400`, at the first that applies.
This family pins each step, and the order of the steps, with one case that breaks one thing. The Forum's validator reads it (the EPP1 probe), as does any implementation of
the rule; **a runner that has not read it has not checked the rule**.

Its shape is its own (`"shape": "enroll-proof"` in `index.json`, profile `enroll-proof`, requirement `R4.46`). A case is a directory holding

- `input.json`, fed to the validator as written:

```json
{"request": {"agent_id": "...", "alg": "EdDSA", "kid": "...", "public_key": "<base64 of the stored form>", "proof": "<compact JWS>"},
 "context": {"now": 1800000000, "audience": "https://forum.example/v1/agents", "current_nonces": ["..."], "spent_jtis": ["..."]}}
```

  `public_key` is standard base64 of the key's stored form (R4.28): the 32 raw bytes for `EdDSA`, the 91-byte SubjectPublicKeyInfo for `ES256`. `proof` is absent in one case
  (`proof-absent`). `now` is the Forum's clock in whole seconds since the epoch; `audience` is the absolute URL of the enrollment route as the Forum received the request;
  `current_nonces` are the values its nonce store reports current (a nonce is accepted if and only if it is in the list: the family holds the store's answer as data, and
  so cannot say what the store accepts, which an Application probe asserts); `spent_jtis` are the `jti`s the replay cache already holds;
- `meta.json` -- `profile`, `requirement`, `step` (the step of R4.46 the case targets: `1` to `7`, or `all` for an accepted proof) and `note`. The two cases that sign with an
  anchor key from outside this repository also carry `jkt`, `jkt-source` and, for ES256, `jkt-method`;
- `expected.json`, written by the generator **from the case's construction and the step it targets, and never by running a validator**: `{"verdict": "ok"}`, or
  `{"verdict": "refused", "type": "curia/enroll/proof-...", "detail": "claim=aud"}`. `type` is one of the seven slugs of R4.46 and `detail`, where present, names the member
  (`member=jkt`) or the claim (`claim=agent_id`) the refusal names, which the construction fixes; a runner compares it when it is present and never a value.

**R4.46's order.** (1) no proof or an empty one: `proof-required`; (2) a proof over 8,192 characters, not three unpadded base64url segments, whose header is not an object, whose
`typ` is not `curia-enroll-pop+jwt`, whose `alg` is outside the allow-list or which has no `kid`: `proof-malformed`; (3) a header `alg` or `kid` that is not the request's:
`proof-mismatch`; (4) a signature that does not verify under the **request's** key (the verifier chosen by the request's `alg`, never by the proof): `proof-not-possessed`; (5)
the payload: a claim that does not read (`agent_id`, `jkt`, `aud`, `iat`, `jti`) is `proof-malformed`, then `agent_id`, `jkt` and `aud` in that order that are not the request's
are `proof-mismatch`, then an `iat` further than 30 seconds from `now` is `proof-window`; (6) a `nonce` that is absent, not a string or not in `current_nonces`:
`proof-nonce-stale`; (7) a `jti` in `spent_jtis`: `proof-replayed`. The signature is decided before the payload is read. Cases named `*-before-*` pin one pair of adjacent
decisions (the case breaks both, and says which one decides).

**Anchors from outside this repository.** `ed25519-valid` signs with the RFC 8037 Appendix A key and its `jkt` is the thumbprint that RFC prints,
`kPrK_qmxVWaYVA9wwBF6Iuo3vVzz7TxHCTwXBygrS4k`; `es256-valid` signs with the RFC 7515 Appendix A.3 key, whose RFC 7638 thumbprint, `oKIywvGUpTVTyxMQ3bwIIeQUudfr_CkLMjCE19ECD-U`,
was computed independently in Python (the method is in each case's `jkt-method`). Every other Ed25519 key is a fixed seed (`0x41` and `0x42` repeated 32 times; the RFC key's
`d` for the rest), so every Ed25519 byte is reproducible. **ES256 signing is randomized**: the signatures of `es256-valid` and `alg-differs-from-request` were produced once and are
kept, and the generator reuses a signature already on disk when its signing input is the same and it verifies. A regeneration over the existing directory is byte-identical;
one from a clean directory is not, and would replace those two signatures.

The cases are **proposals**, as `honoured/` is: `dotnet run --project tools/GenerateEnvelopeFixtures -- --enroll-proof-cases` regenerates them (the tool references no validator).
**The cases are an artifact both readers derive from**: the independent anchors for the rule are the errata's sentence, the two RFC keys above and a real client and Forum.
