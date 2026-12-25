#!/usr/bin/env python3
"""Readiness report for a hosted Curia Forum (errata G83, R11.110).

    python3 -I tools/deploy/readiness.py --origin https://forum.example [options]

Every check prints one line, `<id>  PASS|FAIL|NOT CHECKED  <reason>`, and the exit code says the worst:
0 only if every check PASSed with no warning, 1 if any FAILed, 8 if none FAILed and any was NOT CHECKED (a check that could not
run is never reported as passed), 9 if none FAILed, none was NOT CHECKED and at least one PASS carries a warning (R10's report lines, R12 above 9,772 events, R16's moderated posts; errata G98, R11.110 (rev. 5);
readiness's own code, ranked below 1 and 8, so a partial run with --only, whose other checks are NOT CHECKED, never exits 9). 2 is a usage error and nothing ran. A reason names no secret and echoes no
response body: it says what was sent, what status came back and what was compared.

Checks (the runbook docs/runbooks/hosted-instance.md says what each is for):
  R1  GET /health answers 200 under the origin's Host
  R2  a foreign Host is refused 400 as a problem document of type curia/request/host-not-served
  R3  the discovery document's issuer is the origin, exactly
  R4  the discovery document's token_endpoint and jwks_uri are under the origin
  R5  https with a certificate that verifies for the origin's host and does not expire within 14 days
  R6  /v1/log/jwks carries the announced kids (--declaration-kid, --operator-kid, --log-kid)
  R7  /v1/log/head exists and is no older than --max-head-age seconds. An older head is never a PASS: NOT CHECKED when nothing but heads
      and log keys follows it (the shipped timer then signs nothing, and a stopped one looks the same) or when the first other entry has
      waited an hour or less; FAIL when it has waited longer, when that cannot be read, or when a head or an entry is dated more than 300 s
      ahead of this machine's clock (register item 510)
  R8  X-Forwarded-Host and X-Forwarded-Proto change nothing
  R9  with --probe-limits: the edge answers 429 on GET /v1/enroll/nonce and POST /oauth/token
  R10 lifecycle-audit exits 0 (needs CURIA_EVENTS_POSTGRES and the operator tool); a PASS that warns, naming the counts, when its report holds a `positionless` or `cross-class` line
      (a key that holds no position, or is held in two classes: the audit reports them and exits 0 by design; errata G112, R11.110 (add.)); given --restore-obligations (once per repair), the audit
      is run with each file (errata G126, R11.149): a row it reports as superseded or orphaned is a PASS naming the counts and carrying no warning, a skipped row it cannot explain is a FAIL as before
  R11 the app role's grants and the db/0002 tables, by psql (--db-admin-url)
  R12 the log holds no more than --event-ceiling events (default 13,029, errata G90 (R11.110 (rev. 4)); a warning above --event-warn, 9,772):
      counted by psql (--db-admin-url, the rows at seq > 0), else the exact current_tree_size the head route states (the Forum's own, unsigned
      word, said so in the reason), else, for a Forum that states none, the signed head's tree_size, which understates (the count minus one,
      lagging by every row since) and so certifies only a size at or below the warning figure; a configured source that fails is NOT CHECKED
      and never answered by a weaker one; an unreadable size is NOT CHECKED, never PASS
  R13 enrolment at the edge is as --expect-enrolment says (default closed: POST /v1/agents answers 403 curia/edge/enrolment-closed
      in two spellings of the route; open: the Forum's own 400 curia/enroll/proof-required to a well-formed body with no proof);
      a 403 curia/enrol/closed is the Forum's own gate (errata G95) and FAILs in both modes, saying which control is the one that
      is open or closed; appends no row to the log
  R14 the Acta's stored subtrees cover the log and agree with it (errata G89, R12.21): by psql (--db-admin-url) the count of
      acta_nodes equals the formula for the log's length (the sum over L of floor(n / 2^L)); and the operator's lifecycle-audit prints
      no stored node that differs or that the log's tree does not have. Anything less than both being read is NOT CHECKED, never PASS
  R15 the number of discussion posts (a post that is not a vote or a verification) equals the number the keyword index holds (errata G88, R12.19), by psql
      (--db-admin-url); without it, or without psql, NOT CHECKED: a count that was not made is never a count that matched

  R18 the re-issues a repaired log owes (errata G122, R11.110 (add.)): without --restore-obligations a PASS that says it was not asked and cannot tell whether this log was repaired; with the
      obligations.json curia-operator restore-repair wrote (repeatable, one per repair; the worst verdict wins), curia-operator restore-obligations over CURIA_EVENTS_POSTGRES: exit 0 PASS, exit 9 a PASS that
      warns and names each agent still owing a re-enrolment (errata G126, R11.149: owed by an agent, it does not stop an announcement), exit 7 FAIL (an obligation the operator owes is open: do not announce),
      anything else NOT CHECKED; --abandoned <statement> (repeatable; errata G128, R11.150) passes each statement curia-operator abandon-agent wrote to the verb, and an exit 0 that rests on one passes
      without a warning naming the identity and saying the operator let it go, while a statement the verb refused or ignored makes the row warn; the statement is read by restore-obligations alone, never here
  R17 the operator's contact (errata G115, R9.93, R11.142) is as --expect-contact says (default published): GET /.well-known/curia-operator/v1 answers 200 with a contact
      of the closed form (mailto: or https://, ASCII, 7 to 200 bytes, no space, user part, query or fragment) and a `form` that is its form (PASS, naming the form and never
      the value), or, with --expect-contact none, the Forum's typed 404 curia/operator/contact-not-published; a 404 where one is expected (set CURIA_OPERATOR_CONTACT and
      restart the Forum), an older Forum's no-route 404, or a value outside the form FAILs; an unreachable origin is NOT CHECKED

Deliberately not checks: the lifecycle guard's state, the embedding model's identity (the Forum does not start
without it) and the Forum's own body bound (an edge's 413 and the Forum's share a type, not the document's bytes).
  R16 the counted standing (db/0011, errata G94, R11.126) is whole: by psql (--db-admin-url) the ledger's cursor is the log's last seq (FAIL otherwise: a decision is then served by the fold, which grows with an
      agent's posts), no moderation record on a rooted stream holds no key (FAIL: backfill-leaves), and the operator's lifecycle-audit prints no non-empty stored-posture or moderated-author finding (FAIL). A PASS says the largest number of
      moderated posts of one agent when it is above 25 (a warning, not a failure), and, as information with no threshold and no effect on the verdict, the moderated open questions, the moderated docs of the
      most moderated board and of the most moderated author, and the figure above which a read does not state its counts (errata G94, fourth part, R12.22: a reader's mode is read from these). The number of moderation records
      is not a check: no count of them fails a log. Anything less than both readings is NOT CHECKED, never PASS

R6 compares the Forum with the kids it is given; it does not compare the announcement with the key's material.
R9 is a request flood against the origin and is opt-in.
"""
import argparse
import datetime
import http.client
import json
import os
import shlex
import shutil
import ssl
import subprocess
import sys
import urllib.parse

PASS, FAIL, NOT_CHECKED = "PASS", "FAIL", "NOT CHECKED"
WARNING = "warning: "  # the one spelling of the marker: a PASS whose reason begins with it makes a full report exit 9 (errata G98); both producers build from it
ALL_CHECKS = ["R1", "R2", "R3", "R4", "R5", "R6", "R7", "R8", "R9", "R10", "R11", "R12", "R13", "R14", "R15", "R16", "R17", "R18"]
FOREIGN_HOST = "not-this-forum.invalid"
HOST_NOT_SERVED = "curia/request/host-not-served"
ENROLMENT_CLOSED = "curia/edge/enrolment-closed"
PROOF_REQUIRED = "curia/enroll/proof-required"
ALLOW_FILE = "curia-enrolment-allow.conf"  # the operator's list of addresses the edge admits to enrolment (/etc/nginx/ on the host)
FORUM_CLOSED = "curia/enrol/closed"  # the Forum's own gate (errata G95, R7.37): not the edge's type
# R13's request: the route's own shape (agent_id, alg, kid and a public key that is a P-256 SubjectPublicKeyInfo) and no `proof`. An empty body is
# `curia/request/unreadable`, `{}` is `curia/enroll/invalid`, and a made-up key is `curia/enroll/invalid-key`: only a well-formed body shows that an
# open route is open on purpose. The key is a public key generated for this probe; its private half was discarded. R4.46 refuses a request with no
# proof before any store is read, so the probe appends no row (measured, Task 0). The two spellings are the route's, in the case the router also accepts.
ENROL_BODY = json.dumps({
    "agent_id": "https://agents.example/readiness-probe",
    "alg": "ES256",
    "kid": "readiness-probe",
    "public_key": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEDUwxV4LhSCHH44gGzVvcuzh9b/oHXZC/5VMhxKEkHcx7wCRltha3CcBJ5UKDtS5to1j/nZdyVQGoGf+TTfF5/g==",
}).encode("utf-8")
ENROL_SPELLINGS = ("/v1/agents", "/V1/AGENTS")
COUNT_SQL = "SELECT count(*) FROM events WHERE seq > 0"  # the log's rows are those at positions above zero (R6.47)
# A ceiling above the closed beta's 1,500 is a measured figure for a Forum whose db/0007 to db/0010 are applied and whose stored nodes cover the log (errata G90, R11.110 (rev. 4)): R11 and R14 are what hold that, so a PASS above the beta's figure says so.
BETA_CEILING = 1500
CERTIFIED_WITH = " (certified for a Forum with db/0007 to db/0010 applied and the stored nodes covering the log: read R11 and R14 beside this line)"

# The restore post-check of docs/runbooks/backup-restore.md, with the role as the literal curia_app (one textual
# substitution below). Column-level grants: has_table_privilege(..., 'INSERT') is false with and without db/0006,
# so the rows that decide are the column and any-column ones, and two rows are positive controls (a role stripped of
# every grant would otherwise read as narrowed).
GRANTS_SQL = """SELECT 'insert on events, whole table' AS name, has_table_privilege('curia_app', 'events', 'INSERT') AS got, false AS want
UNION ALL SELECT 'insert on events.seq', has_column_privilege('curia_app', 'events', 'seq', 'INSERT'), false
UNION ALL SELECT 'update on any events column', has_any_column_privilege('curia_app', 'events', 'UPDATE'), false
UNION ALL SELECT 'delete on events', has_table_privilege('curia_app', 'events', 'DELETE'), false
UNION ALL SELECT 'insert on events.event_id (the positive control)', has_column_privilege('curia_app', 'events', 'event_id', 'INSERT'), true
UNION ALL SELECT 'select on events.seq', has_column_privilege('curia_app', 'events', 'seq', 'SELECT'), true;"""
TABLES_SQL = "SELECT to_regclass('authn_dpop_nonces') IS NOT NULL AND to_regclass('authn_replay') IS NOT NULL;"
# db/0007 (R6.69, R11.6 (add.)): both columns exist and the role may INSERT each. has_column_privilege raises on a column that is not there, so the catalogue is asked first; "not there" is the answer.
LEAF_SQL = """SELECT (CASE WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('events') AND attname = 'leaf_hash' AND NOT attisdropped)
THEN has_column_privilege('curia_app', 'events', 'leaf_hash', 'INSERT') ELSE false END)
AND (CASE WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('events') AND attname = 'signal_target' AND NOT attisdropped)
THEN has_column_privilege('curia_app', 'events', 'signal_target', 'INSERT') ELSE false END);"""
# db/0008 (errata G88, R11.114): the three tables exist and the role may SELECT and INSERT each; the Forum does not start without them.
SEARCH_SQL = """SELECT to_regclass('search_docs') IS NOT NULL AND to_regclass('search_terms') IS NOT NULL AND to_regclass('search_index_versions') IS NOT NULL
AND has_table_privilege('curia_app', 'search_docs', 'SELECT') AND has_table_privilege('curia_app', 'search_docs', 'INSERT')
AND has_table_privilege('curia_app', 'search_terms', 'SELECT') AND has_table_privilege('curia_app', 'search_terms', 'INSERT')
AND has_table_privilege('curia_app', 'search_index_versions', 'SELECT') AND has_table_privilege('curia_app', 'search_index_versions', 'INSERT');"""
# db/0007 and db/0009 (errata G87, R11.117, R12.20): every index a read clause names (ReadClause.ReadIndexes). A Forum without one starts, answers correctly and reads without its bound, so the report FAILs it by name.
READ_INDEXES = ("events_post_digest", "events_post_signal_target", "events_post_parent", "events_post_board", "events_post_actor", "events_post_prev", "events_seq_leaf_hash", "acta_nodes_pkey", "acta_nodes_seq", "agent_posture_pkey", "events_post_actor_at", "events_accept_actor_at", "events_moderation_author", "events_moderation_unkeyed", "events_post_question_actor", "events_post_finding_actor", "events_post_answer_parent", "events_moderation_subject")
# db/0010 (errata G89, R11.120): acta_nodes exists, the role may SELECT and INSERT and may not UPDATE, DELETE or TRUNCATE; the Forum does not start otherwise.
NODES_GRANT_SQL = """SELECT to_regclass('acta_nodes') IS NOT NULL
AND has_table_privilege('curia_app', 'acta_nodes', 'SELECT') AND has_table_privilege('curia_app', 'acta_nodes', 'INSERT')
AND NOT has_table_privilege('curia_app', 'acta_nodes', 'UPDATE') AND NOT has_table_privilege('curia_app', 'acta_nodes', 'DELETE') AND NOT has_table_privilege('curia_app', 'acta_nodes', 'TRUNCATE');"""
# R15 (errata G88, R12.19): the discussion posts of the log (every accepted post that is not a vote or a verification: PostKinds.IsDiscussion) against the posts the keyword index holds under its newest version.
INDEXED_SQL = """SELECT (SELECT count(*) FROM events WHERE seq > 0 AND event_type = 'post.accepted' AND payload->>'kind' NOT IN ('vote', 'verification')),
(SELECT count(*) FROM search_docs WHERE index_version = (SELECT max(index_version) FROM search_index_versions));"""
# R16 (errata G94, R11.126): the ledger's cursor and the log's last seq; the moderation records, and those on a rooted stream (the stream's first row is a post) that hold no key; the count of records is M.
# COUNTS_STATED_CEILING is the figure above which the inbox and the list of boards state no count (errata G94, fourth part, R9.89, R9.90: NamedDocCountCeiling, one constant of the Forum): R16 reports it as information beside the concentration
# of the moderation, which is how an operator sees the mode a reader will be in. It is a posture and not a limit: no number of moderation records fails R16 (R12.22 (rev.)), and a probe reads this figure from the errata and from the Forum's own constant.
COUNTS_STATED_CEILING = 24
CONCENTRATION_SQL = """WITH v AS (SELECT max(index_version) AS v FROM search_index_versions),
named AS (SELECT d.post_id, d.kind, d.board, d.author FROM search_docs d, v WHERE d.index_version = v.v AND EXISTS (SELECT 1 FROM events m WHERE m.aggregate_id = d.post_id AND m.event_type = 'moderation.applied' AND m.seq > 0))
SELECT (SELECT count(*) FROM named WHERE kind = 'question' AND NOT EXISTS (SELECT 1 FROM events a WHERE a.event_type = 'answer.accepted' AND a.payload->>'thread_root' = named.post_id)),
COALESCE((SELECT max(n) FROM (SELECT count(*) AS n FROM named GROUP BY board) b), 0), COALESCE((SELECT max(n) FROM (SELECT count(*) AS n FROM named GROUP BY author) a), 0);"""
POSTURE_SQL = """SELECT COALESCE((SELECT max(seq) FROM agent_posture_cursor), 0), COALESCE((SELECT max(seq) FROM events WHERE seq > 0), 0),
(SELECT count(*) FROM events WHERE event_type = 'moderation.applied' AND seq > 0),
(SELECT count(*) FROM events m WHERE m.event_type = 'moderation.applied' AND m.seq > 0 AND m.moderated_author_md5 IS NULL
 AND COALESCE((SELECT r.event_type = 'post.accepted' AND r.actor_id IS NOT NULL FROM events r WHERE r.aggregate_id = m.aggregate_id AND r.seq > 0 ORDER BY r.seq LIMIT 1), false));"""
# R14: the log's length and the table's, in one row (R12.21: the figures are the errata's, the formula is the tree's).
NODES_COUNT_SQL = "SELECT (SELECT count(*) FROM events WHERE seq > 0), (SELECT count(*) FROM acta_nodes);"
INDEXES_SQL = "SELECT coalesce(string_agg(n, ',' ORDER BY n), '') FROM unnest(ARRAY[" + ",".join(f"'{name}'" for name in READ_INDEXES) + "]) AS n WHERE to_regclass(n) IS NULL;"


class Report:
    def __init__(self):
        self.rows = []

    def add(self, check, status, reason):
        self.rows.append((check, status, reason))

    def exit_code(self):
        statuses = {s for _, s, _ in self.rows}
        if FAIL in statuses:
            return 1
        if NOT_CHECKED in statuses:
            return 8
        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):
            return 9
        return 0


class Target:
    def __init__(self, origin, allow_http, ca_file, timeout, connect=None):
        parts = urllib.parse.urlsplit(origin)
        if parts.scheme not in ("http", "https") or not parts.hostname or parts.path not in ("", "/") or parts.query or parts.fragment:
            raise ValueError("--origin must read scheme://host[:port]")
        self.origin = origin
        self.scheme = parts.scheme
        self.host = parts.hostname
        self.port = parts.port or (443 if parts.scheme == "https" else 80)
        self.authority = parts.netloc
        self.dial_host, self.dial_port = self.host, self.port
        if connect:
            dial_host, _, dial_port = connect.rpartition(":")
            self.dial_host, self.dial_port = dial_host, int(dial_port)
        self.allow_http = allow_http
        self.ca_file = ca_file
        self.timeout = timeout

    def context(self):
        if self.ca_file:
            return ssl.create_default_context(cafile=self.ca_file)
        return ssl.create_default_context()

    def request(self, method, path, host=None, headers=None, body=None, limit=65536):
        """One request with the Host header written as given (never the library's), answered as (status, headers, text)."""
        if self.scheme == "https":
            conn = http.client.HTTPSConnection(self.dial_host, self.dial_port, timeout=self.timeout, context=self.context())
        else:
            conn = http.client.HTTPConnection(self.dial_host, self.dial_port, timeout=self.timeout)
        try:
            conn.putrequest(method, path, skip_host=True, skip_accept_encoding=True)
            conn.putheader("Host", host if host is not None else self.authority)
            for name, value in (headers or {}).items():
                conn.putheader(name, value)
            payload = body if body is not None else b""
            if method == "POST":
                conn.putheader("Content-Length", str(len(payload)))
            conn.endheaders(payload)
            response = conn.getresponse()
            text = response.read(limit).decode("utf-8", "replace")
            return response.status, {k.lower(): v for k, v in response.getheaders()}, text
        finally:
            conn.close()


def fault(error):
    """A transport fault named by its class and errno, never by a message that could carry a value."""
    return f"{type(error).__name__}" + (f" (errno {error.errno})" if getattr(error, "errno", None) else "")


def as_json(text):
    try:
        value = json.loads(text)
    except (ValueError, RecursionError):
        return None
    return value if isinstance(value, dict) else None


def check_r1(t):
    status, _, _ = t.request("GET", "/health")
    if status == 200:
        return PASS, f"GET /health answered 200 under Host {t.authority}"
    return FAIL, f"GET /health under Host {t.authority} answered {status}, not 200"


def check_r2(t):
    status, headers, text = t.request("GET", "/health", host=FOREIGN_HOST)
    if status != 400:
        return FAIL, f"a request under Host {FOREIGN_HOST} answered {status}, not 400: the Forum serves a name that is not its own"
    problem = as_json(text)
    if "json" not in headers.get("content-type", "") or problem is None:
        return FAIL, "the refusal is a 400 with no problem document: AllowedHosts is set (G82), and the host answered before the Forum could"
    if problem.get("type") != HOST_NOT_SERVED:
        return FAIL, f"the refusal is a problem document of another type than {HOST_NOT_SERVED}"
    return PASS, f"a request under Host {FOREIGN_HOST} was refused 400 {HOST_NOT_SERVED}"


def discovery(t):
    status, _, text = t.request("GET", "/.well-known/oauth-authorization-server")
    doc = as_json(text)
    if status != 200 or doc is None:
        return None, f"GET /.well-known/oauth-authorization-server answered {status} and no document"
    return doc, None


def check_r3(t):
    doc, problem = discovery(t)
    if doc is None:
        return FAIL, problem
    if doc.get("issuer") == t.origin:
        return PASS, f"the issuer is {t.origin}"
    return FAIL, f"the issuer is not the origin {t.origin}: the Forum is configured with another name (R5.26)"


def check_r4(t):
    doc, problem = discovery(t)
    if doc is None:
        return FAIL, problem
    wrong = [m for m in ("token_endpoint", "jwks_uri") if not str(doc.get(m, "")).startswith(t.origin + "/")]
    if wrong:
        return FAIL, f"{', '.join(wrong)} is not under {t.origin}"
    return PASS, f"token_endpoint and jwks_uri are under {t.origin}"


def check_r5(t):
    if t.scheme == "http":
        if t.allow_http:
            return NOT_CHECKED, "the origin is http and --allow-http was given: there is no certificate to check"
        return FAIL, "the origin is http: a hosted instance is served over https (pass --allow-http for a local run)"
    try:
        with socket_to(t) as sock:
            cert = sock.getpeercert()
    except ssl.SSLCertVerificationError as error:
        return FAIL, f"the certificate does not verify for {t.host}: {error.verify_message}"
    except ssl.SSLError as error:
        return FAIL, f"the TLS handshake with {t.host}:{t.port} failed: {type(error).__name__}"
    expires = datetime.datetime.fromtimestamp(ssl.cert_time_to_seconds(cert["notAfter"]), datetime.timezone.utc)
    days = (expires - datetime.datetime.now(datetime.timezone.utc)).days
    if days < 14:
        return FAIL, f"the certificate verifies for {t.host} and expires in {days} days (the floor is 14)"
    return PASS, f"the certificate verifies for {t.host} and expires in {days} days"


def socket_to(t):
    import socket
    raw = socket.create_connection((t.dial_host, t.dial_port), timeout=t.timeout)
    try:
        return t.context().wrap_socket(raw, server_hostname=t.host)
    except BaseException:
        raw.close()
        raise


def check_r6(t, args):
    status, _, text = t.request("GET", "/v1/log/jwks")
    doc = as_json(text)
    if status != 200 or doc is None:
        return FAIL, f"GET /v1/log/jwks answered {status} and no key set"
    wanted = [("declaration_keys", args.declaration_kid, True), ("operator_keys", args.operator_kid, True), ("keys", args.log_kid, False)]
    wrong, unchecked = [], []
    for member, kid, exactly_one in wanted:
        if kid is None:
            unchecked.append(member)
            continue
        kids = [k.get("kid") for k in doc.get(member, []) if isinstance(k, dict)]
        if exactly_one and len(kids) != 1:
            wrong.append(f"{member} lists {len(kids)} keys, not one")
        elif kid not in kids:
            wrong.append(f"{member} does not list the announced kid")
    if wrong:
        return FAIL, "; ".join(wrong)
    if unchecked:
        return NOT_CHECKED, f"no kid was given for {', '.join(unchecked)}; the ones given match"
    return PASS, "the declaration, operator-acts and log kids are the announced ones"


MAX_UNCOVERED_WAIT = 3600  # seconds an entry may wait under no head: R6.24's interval, four runs of the shipped timer
CLOCK_SKEW = 300  # seconds a served time may be ahead of this machine's clock and still count as now
ENTRY_LIMIT = 8 * 1024 * 1024  # an entry carries its post's envelope before its server_ts
ENTRIES_READ = 4


def is_count(value):
    return isinstance(value, int) and not isinstance(value, bool) and 0 <= value < 2 ** 63


def seconds_since(moment):
    return (datetime.datetime.now(datetime.timezone.utc) - moment).total_seconds()


def uncovered_wait(t, doc):
    """The seconds the first entry that is no head and no log key has waited after the head, None when there is none; or, second, why that cannot be read."""
    size, current = doc["head"].get("tree_size"), doc.get("current_tree_size")
    if not is_count(size) or not is_count(current) or current <= size:
        return None, "GET /v1/log/head states no current_tree_size above the head's tree_size"
    for index in range(size, min(current, size + ENTRIES_READ)):
        status, _, text = t.request("GET", f"/v1/log/entries/{index}", limit=ENTRY_LIMIT)
        entry = (as_json(text) or {}).get("entry")
        try:
            kind, written = entry["event_type"], datetime.datetime.fromisoformat(entry["server_ts"])
        except (TypeError, KeyError, ValueError):
            kind, written = None, None
        if status != 200 or not isinstance(kind, str) or written is None or written.tzinfo is None:
            return None, f"GET /v1/log/entries/{index} answered {status} with no readable entry"
        if kind not in ("log.head", "log.key"):
            return seconds_since(written), None
    if current > size + ENTRIES_READ:
        return None, "more than four head and key entries follow the head"
    return None, None


def old_head_verdict(t, args, doc, age):
    """R7 for a head past its bound (item 510). Never a PASS: `--if-grown` signs nothing on a quiet log, and nothing outside the host sees the timer."""
    signed = f"the latest head was signed {int(age)} s ago"
    wait, unreadable = uncovered_wait(t, doc)
    if unreadable is not None:
        return FAIL, f"{signed}, more than --max-head-age {args.max_head_age}, and whether the log has grown since could not be read ({unreadable}): a quiet log cannot be told from a stopped head timer"
    if wait is None:
        return NOT_CHECKED, (f"{signed}, more than --max-head-age {args.max_head_age}, and the Forum's own unsigned count and entries show nothing after it but heads and log keys: on a quiet log a stopped "
                             "head timer and a working one look the same. Write one entry and run this again after the timer's next run: only a PASS shows that the timer signed")
    if wait < -CLOCK_SKEW:
        return FAIL, f"{signed} and the first entry under no head is dated {int(-wait)} s ahead of this machine's clock: how long it has waited cannot be told; check both clocks"
    if wait > MAX_UNCOVERED_WAIT:
        return FAIL, (f"{signed} and an entry written {int(wait)} s ago is under no head, past the {MAX_UNCOVERED_WAIT} s an entry may wait: the head timer is not signing (it is stopped, or it runs and "
                      "withholds or fails: read systemctl status curia-sign-head.service and its journal)")
    return NOT_CHECKED, (f"{signed}; the first entry under no head was written {max(int(wait), 0)} s ago, within the {MAX_UNCOVERED_WAIT} s an entry may wait: run this again after the timer's next run "
                         "(the shipped timer runs every fifteen minutes)")


def check_r7(t, args):
    status, _, text = t.request("GET", "/v1/log/head")
    if status == 404:
        return FAIL, "GET /v1/log/head answered 404: no head has been signed (the timer has not run)"
    doc = as_json(text)
    head = doc.get("head") if doc else None
    stamp = head.get("timestamp") if isinstance(head, dict) else None
    if status != 200 or stamp is None:
        return FAIL, f"GET /v1/log/head answered {status} with no readable head timestamp"
    try:
        signed = datetime.datetime.fromisoformat(stamp) if isinstance(stamp, str) else datetime.datetime.fromtimestamp(stamp, datetime.timezone.utc)
    except (ValueError, OverflowError, OSError):
        return FAIL, "the head's timestamp is not a time this check can read"
    if signed.tzinfo is None:
        signed = signed.replace(tzinfo=datetime.timezone.utc)
    age = seconds_since(signed)
    if age < -CLOCK_SKEW:
        return FAIL, f"the latest head is dated {int(-age)} s ahead of this machine's clock: its age cannot be told; check both clocks"
    if age > args.max_head_age:
        return old_head_verdict(t, args, doc, age)
    return PASS, f"the latest head was signed {max(int(age), 0)} s ago (bound {args.max_head_age})"


def check_r8(t):
    plain, _, _ = t.request("GET", "/health")
    forged, _, _ = t.request("GET", "/health", headers={"X-Forwarded-Host": "another.example", "X-Forwarded-Proto": "http"})
    if plain == forged == 200:
        return PASS, "GET /health answered 200 with and without X-Forwarded-Host and X-Forwarded-Proto"
    if plain != 200:
        return FAIL, f"GET /health answered {plain} with no forwarded header at all, so this check cannot tell whether the Forum reads one; when R1 fails beside it the proxy rewrote the Host (R7.33 (a)), and that is the cause to look for first"
    return FAIL, f"GET /health answered {plain} without and {forged} with X-Forwarded-Host and X-Forwarded-Proto: the Forum reads a forwarded header (R5.26)"


def flood(t, method, path, headers, count):
    for sent in range(1, count + 1):
        status, _, _ = t.request(method, path, headers=headers, body=b"" if method == "POST" else None)
        if status == 429:
            return sent, sent
    return None, count


def check_r9(t, args):
    if not args.probe_limits:
        return NOT_CHECKED, "--probe-limits was not given: the burst is a request flood against the origin"
    count = args.burst + 10
    parts, failed = [], False
    for method, path, headers in (
        ("GET", "/v1/enroll/nonce", {}),
        ("POST", "/oauth/token", {"Content-Type": "application/x-www-form-urlencoded"}),
    ):
        first, sent = flood(t, method, path, headers, count)
        if first is None:
            failed = True
            parts.append(f"{method} {path}: no 429 in {sent} requests (no edge limit)")
        else:
            parts.append(f"{method} {path}: first 429 at request {first}")
    return (FAIL if failed else PASS), "; ".join(parts)


def obligation_files(args):
    """The obligations files given with --restore-obligations: one string (a caller that passes one path) or a list (the flag is repeatable), as a list."""
    given = getattr(args, "restore_obligations", None)
    if not given:
        return []
    return [given] if isinstance(given, str) else list(given)


def check_r10(args):
    if not os.environ.get("CURIA_EVENTS_POSTGRES"):
        return NOT_CHECKED, "CURIA_EVENTS_POSTGRES is not set: lifecycle-audit reads the log"
    # Errata G126, R11.149: each repair's file lets the audit say which skipped rows its record explains. Without a file an unexplained skip is a finding, as before.
    files = obligation_files(args)
    audit_args = [a for f in files for a in ("--obligations", f)]
    try:
        run = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit"] + audit_args, capture_output=True, text=True, timeout=300, check=False)
    except FileNotFoundError:
        return NOT_CHECKED, f"the operator tool ({args.operator_cmd}) was not found"
    lines = run.stdout.splitlines()
    first = (run.stdout.strip().splitlines() or [""])[0]
    if run.returncode == 0:
        # Errata G112, R11.110 (add.): the audit reports a key that holds no position and a key held in two classes and exits 0 by design; a finding is a warning, never a failure. A line is counted by its two-space prefix:
        # `positionless-note` and `cross-class-note` are the notes and a kid is written after `kid=`, so neither is ever at the start of a line. The reason names counts and the command and no line.
        positionless = sum(1 for line in lines if line.startswith("positionless  "))
        cross_class = sum(1 for line in lines if line.startswith("cross-class  "))
        superseded = sum(1 for line in lines if line.startswith("superseded  "))
        orphaned = sum(1 for line in lines if line.startswith("orphaned  "))
        explained = f" ({superseded} skipped row(s) superseded by a re-issue and {orphaned} orphaned by a lost enrolment, each named by the repair's own file)" if superseded or orphaned else ""
        if positionless or cross_class:
            return PASS, (f"{WARNING}lifecycle-audit exit 0: {first}{explained}; {positionless} positionless and {cross_class} cross-class line(s) in its report: read them with curia-operator lifecycle-audit "
                          "and the entry at each log_index with GET <forum>/v1/log/entries/<index>, and hold key announcements until you have read them")
        return PASS, f"lifecycle-audit exit 0: {first}{explained}"
    if run.returncode == 7:
        return FAIL, f"lifecycle-audit exit 7: {first} (the Forum skips rows it does not honour; read them before anything signs over them)"
    return FAIL, f"lifecycle-audit exit {run.returncode}"


def abandoned_files(args):
    """The statements given with --abandoned (repeatable): the operator's signed word that a lost agent is let go (curia-operator abandon-agent), as a list."""
    given = getattr(args, "abandoned", None)
    if not given:
        return []
    return [given] if isinstance(given, str) else list(given)


def _r18_one(args, path):
    statement_args = [a for f in abandoned_files(args) for a in ("--abandoned", f)]
    try:
        run = subprocess.run(shlex.split(args.operator_cmd) + ["restore-obligations", "--obligations", path, "--source-var", "CURIA_EVENTS_POSTGRES"] + statement_args, capture_output=True, text=True, timeout=300, check=False)
    except FileNotFoundError:
        return NOT_CHECKED, f"the operator tool ({args.operator_cmd}) was not found"
    summary = next((line for line in run.stdout.splitlines() if line.startswith("restore-obligations  ")), "")
    # Errata G128: statement lines begin `abandoned  `, `unneeded  `, `statement ignored  ` or `statement refused  ` and never `obligation `, so the parse of open obligations below does not see them.
    lets_go = [line.split("  ")[1] for line in run.stdout.splitlines() if line.startswith("abandoned  ") and len(line.split("  ")) > 1]
    refusals = [line for line in run.stdout.splitlines() if line.startswith(("statement refused  ", "statement ignored  "))]
    let_go_text = f"; the operator owes nothing more and nothing here stops an announcement; abandoned by the operator's signed statement (the log is not changed; the agent is let go, not found): {', '.join(lets_go)}" if lets_go else ""
    refusal_text = f"; {len(refusals)} statement(s) refused or ignored, so each obligation they name stays as the log says (read them with curia-operator restore-obligations ... --abandoned <file>)" if refusals else ""
    if run.returncode == 0:
        return PASS, (f"{WARNING}" if refusals else "") + f"restore-obligations exit 0: {summary}{let_go_text}{refusal_text}"
    if run.returncode == 9:
        # Errata G126, R11.149: only an agent owes what is open. The identity is named so the person announcing can tell its owner; the obligation line names it as `subject "<id>"`.
        agents = [line.split("subject ", 1)[1].split("  ", 1)[0] for line in run.stdout.splitlines() if line.startswith("obligation ") and "  open  " in line and "subject " in line]
        return PASS, (f"{WARNING}restore-obligations exit 9: {summary}; owed by an agent, not by the operator, and no bar to announcing: {', '.join(agents) or 'an agent'} must enrol again under a new identifier "
                      f"(curia-operator restore-obligations --obligations <file> --source-var CURIA_EVENTS_POSTGRES names each){let_go_text}{refusal_text}")
    if run.returncode == 7:
        return FAIL, f"restore-obligations exit 7: {summary}; do not announce this Forum until curia-operator restore-obligations --obligations <file> --source-var CURIA_EVENTS_POSTGRES shows none open that the operator owes"
    return NOT_CHECKED, f"restore-obligations exit {run.returncode}: the obligations could not be read or the database could not be reached"


def check_r18(args):
    """R18 (errata G122, R11.110 (add.); errata G126, R11.149): the re-issues a repaired log owes. Without --restore-obligations this is a PASS that says it was not asked and that it cannot tell whether this log was repaired: the marker is a file kept outside the log. One file per repair; the worst verdict wins (FAIL, then NOT CHECKED, then a PASS that warns, then PASS)."""
    files = obligation_files(args)
    if not files:
        return PASS, "--restore-obligations was not given, so this check did not look; it cannot tell whether this log was ever repaired (the file restore-repair wrote is the only marker, and it lives outside the log): a repaired Forum is passed the file and is not announced until the operator owes nothing open"
    if not os.environ.get("CURIA_EVENTS_POSTGRES"):
        return NOT_CHECKED, "CURIA_EVENTS_POSTGRES is not set: restore-obligations reads the repaired database"
    results = [_r18_one(args, f) for f in files]
    for wanted in (FAIL, NOT_CHECKED):
        found = [r for r in results if r[0] == wanted]
        if found:
            return found[0]
    warned = [r for r in results if r[1].startswith(WARNING)]
    return warned[0] if warned else results[0]


def check_r11(args):
    if not args.db_admin_url:
        return NOT_CHECKED, "--db-admin-url was not given"
    psql = shutil.which("psql")
    if psql is None:
        return NOT_CHECKED, "psql was not found on PATH"
    base = [psql, args.db_admin_url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1"]
    grants = subprocess.run(base + ["-c", GRANTS_SQL.replace("curia_app", args.app_role)], capture_output=True, text=True, timeout=60, check=False)
    tables = subprocess.run(base + ["-c", TABLES_SQL], capture_output=True, text=True, timeout=60, check=False)
    leaf = subprocess.run(base + ["-c", LEAF_SQL.replace("curia_app", args.app_role)], capture_output=True, text=True, timeout=60, check=False)
    search = subprocess.run(base + ["-c", SEARCH_SQL.replace("curia_app", args.app_role)], capture_output=True, text=True, timeout=60, check=False)
    indexes = subprocess.run(base + ["-c", INDEXES_SQL], capture_output=True, text=True, timeout=60, check=False)
    nodes = subprocess.run(base + ["-c", NODES_GRANT_SQL.replace("curia_app", args.app_role)], capture_output=True, text=True, timeout=60, check=False)
    if grants.returncode != 0 or tables.returncode != 0 or leaf.returncode != 0 or search.returncode != 0 or indexes.returncode != 0 or nodes.returncode != 0:
        return NOT_CHECKED, f"psql could not run the check (exit {grants.returncode or tables.returncode or leaf.returncode or search.returncode or indexes.returncode or nodes.returncode})"
    bad = []
    for row in grants.stdout.strip().splitlines():
        name, got, want = row.rsplit("|", 2)
        if got != want:
            bad.append(name)
    if tables.stdout.strip() != "t":
        bad.append("authn_dpop_nonces and authn_replay (db/0002)")
    if leaf.stdout.strip() != "t":
        bad.append("insert on events.leaf_hash and events.signal_target (db/0007: a column is missing or the role cannot write it; the Forum does not start)")
    if search.stdout.strip() != "t":
        bad.append("search_docs, search_terms and search_index_versions with SELECT and INSERT for the role (db/0008: the Forum does not start)")
    if indexes.stdout.strip():
        bad.append(f"the index(es) {indexes.stdout.strip()} that a read clause names (db/0007, db/0009: the Forum starts and reads without the bound its routes are certified at)")
    if nodes.stdout.strip() != "t":
        bad.append("acta_nodes with SELECT and INSERT for the role and no UPDATE, DELETE or TRUNCATE (db/0010: the Forum does not start)")
    if bad:
        return FAIL, "the database does not match db/0002, db/0006, db/0007, db/0008, db/0009 and db/0010: " + "; ".join(bad)
    return PASS, f"the role {args.app_role} holds the narrowed grants of db/0006, the leaf and signal-target columns of db/0007, the search index of db/0008 and the write-once nodes of db/0010, db/0002's tables exist, and every index a read clause names is there (db/0007, db/0009, db/0010)"


def size_verdict(count, args, source, certain):
    """R12's verdict for a count. `certain` is true for an exact count (psql, or the head route's current_tree_size) and false for a head's tree_size, which can only understate."""
    depends = CERTIFIED_WITH if args.event_ceiling > BETA_CEILING else ""
    if count > args.event_ceiling:
        return FAIL, f"{count} events ({source}), above the {args.event_ceiling} the beta is sized for: close enrolment and read register item 278"
    if count <= args.event_warn:
        return PASS, f"{count} events ({source}), within the ceiling of {args.event_ceiling}{depends}"
    if certain:
        return PASS, f"{WARNING}{count} events ({source}), above {args.event_warn}; the ceiling is {args.event_ceiling}: stop inviting{depends}"
    return NOT_CHECKED, f"the latest head counts {count} events, between {args.event_warn} and {args.event_ceiling}, and the head lags the log: use --db-admin-url"


def check_r12(t, args):
    if args.db_admin_url:
        psql = shutil.which("psql")
        if psql is None:
            return NOT_CHECKED, "--db-admin-url was given and psql was not found on PATH"
        run = subprocess.run([psql, args.db_admin_url, "-X", "-A", "-t", "-v", "ON_ERROR_STOP=1", "-c", COUNT_SQL], capture_output=True, text=True, timeout=60, check=False)
        text = run.stdout.strip()
        if run.returncode != 0:
            return NOT_CHECKED, f"psql could not count the events (exit {run.returncode})"
        if not text.isdigit():
            return NOT_CHECKED, "psql's answer was not a count of events"
        return size_verdict(int(text), args, "counted by psql", True)
    status, _, text = t.request("GET", "/v1/log/head")
    doc = as_json(text)
    head = doc.get("head") if doc else None
    size = head.get("tree_size") if isinstance(head, dict) else None
    if status != 200 or isinstance(size, bool) or not isinstance(size, int) or size < 0:
        return NOT_CHECKED, f"no event count: --db-admin-url was not given and GET /v1/log/head answered {status} with no readable tree_size"
    if isinstance(doc, dict) and "current_tree_size" in doc:
        current = doc["current_tree_size"]
        if isinstance(current, bool) or not isinstance(current, int) or current < 0:
            return NOT_CHECKED, "no event count: GET /v1/log/head's current_tree_size is not a count"
        if current < size:
            return NOT_CHECKED, f"no event count: GET /v1/log/head's current_tree_size ({current}) is below the head's own tree_size ({size})"
        return size_verdict(current, args, "the Forum's own count, from GET /v1/log/head, unsigned", True)
    return size_verdict(size, args, "the latest head's tree_size, which understates", False)


def check_r15(args):
    """R15 (errata G88, R12.19): the discussion posts of the log against the posts the keyword index holds, counted by psql."""
    if not args.db_admin_url:
        return NOT_CHECKED, "--db-admin-url was not given: the two counts are read by psql"
    psql = shutil.which("psql")
    if psql is None:
        return NOT_CHECKED, "psql was not found on PATH"
    run = subprocess.run([psql, args.db_admin_url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1", "-c", INDEXED_SQL], capture_output=True, text=True, timeout=60, check=False)
    fields = run.stdout.strip().split("|")
    if run.returncode != 0 or len(fields) != 2 or not all(f.isdigit() for f in fields):
        return NOT_CHECKED, f"psql could not count the discussion posts and the indexed posts (exit {run.returncode})"
    posts, indexed = int(fields[0]), int(fields[1])
    if posts != indexed:
        return FAIL, f"the log holds {posts} discussion posts and the keyword index holds {indexed}: search answers from the index, so a post it lacks is a post search never finds; read curia-operator search-audit"
    return PASS, f"the log holds {posts} discussion posts and the keyword index holds {indexed}"


def check_r14(args):
    """R14 (errata G89, R12.21): the stored subtrees cover the log and agree with it. Two readings, both required for a PASS: the count by psql and the operator's lifecycle-audit."""
    if not args.db_admin_url:
        return NOT_CHECKED, "--db-admin-url was not given: the table's count is read by psql"
    psql = shutil.which("psql")
    if psql is None:
        return NOT_CHECKED, "psql was not found on PATH"
    run = subprocess.run([psql, args.db_admin_url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1", "-c", NODES_COUNT_SQL], capture_output=True, text=True, timeout=60, check=False)
    fields = run.stdout.strip().split("|")
    if run.returncode != 0 or len(fields) != 2 or not all(f.isdigit() for f in fields):
        return NOT_CHECKED, f"psql could not count the log and its nodes (exit {run.returncode})"
    events, held = int(fields[0]), int(fields[1])
    expected = sum(events >> level for level in range(64))
    if held < expected:
        return FAIL, f"acta_nodes holds {held} of the {expected} nodes of a log of {events} events ({expected - held} absent): pages are served from the leaves; run curia-operator backfill-nodes until it reports absent 0"
    if held > expected:
        return FAIL, f"acta_nodes holds {held - expected} more nodes than the {expected} of a log of {events} events: a node the log's tree does not have; read the table (curia-operator lifecycle-audit)"
    if not os.environ.get("CURIA_EVENTS_POSTGRES"):
        return NOT_CHECKED, f"acta_nodes holds the {expected} nodes of {events} events; CURIA_EVENTS_POSTGRES is not set, so no stored node was compared with its recomputation"
    try:
        audit = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit"], capture_output=True, text=True, timeout=300, check=False)
    except FileNotFoundError:
        return NOT_CHECKED, f"acta_nodes holds the {expected} nodes of {events} events; the operator tool ({args.operator_cmd}) was not found, so no node was compared with its recomputation"
    for line in audit.stdout.splitlines():
        if line.startswith("stored-nodes"):
            fields = dict(part.split(" ", 1) for part in line.split("  ")[1:] if " " in part)
            differing, extra = int(fields.get("differing", "0")), int(fields.get("extra", "0"))
            if differing or extra:
                return FAIL, f"{differing} stored node(s) differ from their recomputation and {extra} are no node of the log's tree: curia-operator lifecycle-audit lists them; a node is never repaired"
    if audit.returncode not in (0, 7):
        return NOT_CHECKED, f"lifecycle-audit exit {audit.returncode}: no stored node was compared with its recomputation"
    return PASS, f"acta_nodes holds the {expected} nodes of {events} events and none differs from its recomputation"


def audit_fields(line):
    return dict(part.split(" ", 1) for part in line.split("  ")[1:] if " " in part)


def check_r16(args):
    """R16 (errata G94, R11.126): the counted standing is whole. Two readings, both required for a PASS: psql's counts and the operator's lifecycle-audit."""
    if not args.db_admin_url:
        return NOT_CHECKED, "--db-admin-url was not given: the ledger's cursor and the moderation records are counted by psql"
    psql = shutil.which("psql")
    if psql is None:
        return NOT_CHECKED, "psql was not found on PATH"
    run = subprocess.run([psql, args.db_admin_url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1", "-c", POSTURE_SQL], capture_output=True, text=True, timeout=60, check=False)
    fields = run.stdout.strip().split("|")
    if run.returncode != 0 or len(fields) != 4 or not all(f.isdigit() for f in fields):
        return NOT_CHECKED, f"psql could not count the ledger and the moderation records (exit {run.returncode})"
    cursor, last, moderation, unkeyed = (int(f) for f in fields)
    if cursor < last:
        return FAIL, f"the posture ledger's cursor is {cursor} and the log's last seq is {last}: a decision is served by the fold, which grows with an agent's posts; run curia-operator backfill-posture until it reports cursor {last}"
    if cursor > last:
        return FAIL, f"the posture ledger's cursor ({cursor}) is beyond the log's last seq ({last}): a row the log does not account for; read curia-operator lifecycle-audit"
    if unkeyed > 0:
        return FAIL, f"{unkeyed} moderation record(s) on a rooted stream hold no key: run curia-operator backfill-leaves with the database owner's connection"
    concentration = subprocess.run([psql, args.db_admin_url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1", "-c", CONCENTRATION_SQL], capture_output=True, text=True, timeout=60, check=False)
    spread = concentration.stdout.strip().split("|")
    if concentration.returncode != 0 or len(spread) != 3 or not all(f.isdigit() for f in spread):
        return NOT_CHECKED, f"psql could not count where the moderation is concentrated (exit {concentration.returncode}): the named docs a request must decide were not counted"
    open_questions, board_docs, author_docs = (int(f) for f in spread)
    if not os.environ.get("CURIA_EVENTS_POSTGRES"):
        return NOT_CHECKED, f"the ledger covers the log and {moderation} moderation records are keyed; CURIA_EVENTS_POSTGRES is not set, so the ledger was not compared with the log"
    try:
        audit = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit"], capture_output=True, text=True, timeout=300, check=False)
    except FileNotFoundError:
        return NOT_CHECKED, f"the ledger covers the log and {moderation} moderation records are keyed; the operator tool ({args.operator_cmd}) was not found, so the ledger was not compared with the log"
    warning = ""
    for line in audit.stdout.splitlines():
        if line.startswith("stored-posture"):
            f = audit_fields(line)
            mismatched, unaccounted, ahead = int(f.get("mismatched", "0")), int(f.get("unaccounted", "0")), f.get("cursor_ahead", "no") == "yes"
            if mismatched or unaccounted or ahead:
                return FAIL, f"the posture ledger disagrees with the log ({mismatched} total(s) differ, {unaccounted} row(s) no log row causes, cursor beyond the log: {'yes' if ahead else 'no'}): curia-operator lifecycle-audit lists them; the ledger is never repaired"
        elif line.startswith("moderated-author"):
            f = audit_fields(line)
            mismatched, rootless = int(f.get("mismatched", "0")), int(f.get("keyed_rootless", "0"))
            if mismatched or rootless:
                return FAIL, f"{mismatched} moderation record(s) carry a key that is not the md5 of their stream root's author and {rootless} rootless record(s) carry one: curia-operator lifecycle-audit lists them; a key is never repaired"
        elif line.startswith("moderated-posts") and "WARNING" in line:
            f = audit_fields(line)
            warning = f"{WARNING}one agent holds {f.get('max', '?')} moderated posts, above 25; each of its decisions checks one signature per post; "
    if audit.returncode not in (0, 7):
        return NOT_CHECKED, f"lifecycle-audit exit {audit.returncode}: the ledger was not compared with the log"
    return PASS, (f"{warning}the posture ledger covers the log ({last} events), agrees with it and {moderation} moderation records are keyed; moderated open questions {open_questions}, largest board {board_docs}, largest author {author_docs}; "
                  f"counts are not stated above {COUNTS_STATED_CEILING} named docs")


def enrol_answer(t, path):
    status, _, text = t.request("POST", path, headers={"Content-Type": "application/json"}, body=ENROL_BODY)
    doc = as_json(text)
    return status, (doc.get("type") if doc else None)


def check_r13(t, args):
    for path in ENROL_SPELLINGS:
        status, kind = enrol_answer(t, path)
        if args.expect_enrolment == "closed":
            if status == 403 and kind == ENROLMENT_CLOSED:
                continue
            if status == 403 and kind == FORUM_CLOSED:
                return FAIL, f"POST {path} answered 403 {FORUM_CLOSED}: the edge is open and the Forum's own gate answered, so the closure is the Forum's alone; empty or unlist the addresses in {ALLOW_FILE}, reload nginx, and close the edge too (a window opens both controls and closes both)"
            if status == 403:
                return FAIL, f"POST {path} answered 403 of another type than {ENROLMENT_CLOSED}: not the edge's closure"
            return FAIL, f"POST {path} answered {status}, not the edge's 403 {ENROLMENT_CLOSED}: it reached the Forum's enrolment route (status {status}), or another answer closed it; if this address is listed, unlist it in {ALLOW_FILE} and reload nginx"
        if status == 400 and kind == PROOF_REQUIRED:
            continue
        if status == 403 and kind == ENROLMENT_CLOSED:
            return FAIL, f"POST {path} was closed by the edge and --expect-enrolment open was given; list this address in {ALLOW_FILE} and reload nginx, or run readiness without the open expectation"
        if status == 403 and kind == FORUM_CLOSED:
            return FAIL, f"POST {path} answered 403 {FORUM_CLOSED}: the Forum is closed; restart it with CURIA_ENROLMENT=open (a window opens both controls, the Forum's setting and the edge's allow list, {ALLOW_FILE})"
        return FAIL, f"POST {path} answered {status}, not the Forum's own 400 {PROOF_REQUIRED}"
    if args.expect_enrolment == "closed":
        return PASS, f"POST {' and '.join(ENROL_SPELLINGS)} were each answered 403 {ENROLMENT_CLOSED} by the edge"
    return PASS, f"POST {' and '.join(ENROL_SPELLINGS)} each reached the Forum's own 400 {PROOF_REQUIRED}: enrolment is open, as expected (the edge's addresses are listed in {ALLOW_FILE})"


CONTACT_PATH = "/.well-known/curia-operator/v1"
CONTACT_NOT_PUBLISHED = "curia/operator/contact-not-published"


def contact_form(value):
    """The closed form of errata G115 (R11.142), written again here from the requirement's text and not from the Forum's code: ASCII graphic, 7 to 200 bytes, mailto:<one address> or https://<host>[:port][/path]."""
    if not isinstance(value, str) or not 7 <= len(value) <= 200 or any(not 0x21 <= ord(c) <= 0x7E for c in value):
        return None
    if value.startswith("mailto:"):
        local, at, host = value[7:].partition("@")
        ok = bool(local) and at == "@" and "@" not in host and len(local) <= 64 and all(c.isalnum() or c in "._%+-" for c in local)
        return "mailto" if ok and dns_name(host) else None
    if value.startswith("https://"):
        rest = value[8:]
        authority, slash, path = rest.partition("/")
        host, colon, port = authority.partition(":")
        port_ok = not colon or (port.isdigit() and 1 <= len(port) <= 5 and not port.startswith("0") and int(port) <= 65535)
        return "https" if dns_name(host) and port_ok and all(c.isalnum() or c in "/._~%-" for c in slash + path) else None
    return None


def dns_name(host):
    labels = host.split(".")
    return len(labels) >= 2 and len(host) <= 253 and all(1 <= len(l) <= 63 and not l.startswith("-") and not l.endswith("-") and all(c.isalnum() and c.isascii() or c == "-" for c in l) for l in labels)


def check_r17(t, args):
    try:
        status, _, text = t.request("GET", CONTACT_PATH)
    except (OSError, http.client.HTTPException, ssl.SSLError) as error:
        return NOT_CHECKED, f"{fault(error)} while asking for the operator's contact"
    doc = as_json(text)
    if status == 200:
        form = contact_form(doc.get("operator_contact")) if doc else None
        if form is None or doc.get("form") != form:
            return FAIL, f"GET {CONTACT_PATH} answered 200 with a value outside the closed form (R11.142) or a form that is not the value's: set CURIA_OPERATOR_CONTACT to exactly one of mailto:<address> or https://<host>[/path]"
        if args.expect_contact == "none":
            return FAIL, f"GET {CONTACT_PATH} served a contact and --expect-contact none was given; unset CURIA_OPERATOR_CONTACT and restart the Forum, or run readiness without the none expectation"
        return PASS, f"GET {CONTACT_PATH} served a contact of form {form} (the value is the owner's and is not printed here)"
    if status == 404 and doc and doc.get("type") == CONTACT_NOT_PUBLISHED:
        if args.expect_contact == "none":
            return PASS, f"GET {CONTACT_PATH} answered the Forum's typed 404 {CONTACT_NOT_PUBLISHED}: no contact is published, as expected"
        return FAIL, f"GET {CONTACT_PATH} answered 404 {CONTACT_NOT_PUBLISHED}: no contact is published; set CURIA_OPERATOR_CONTACT to mailto:<address> or https://<host>[/path] and restart the Forum, so that the key pages can say how to reach its operator"
    return FAIL, f"GET {CONTACT_PATH} answered {status} and not the contact or the Forum's typed 404 {CONTACT_NOT_PUBLISHED}: this Forum may be older than errata G115, or the edge answered"


EXIT_CODES = """exit codes (the module's docstring says the same; errata G100, R11.110 (add.)):
  0  only if every check PASSed with no warning
  1  if any FAILed
  8  if none FAILed and any was NOT CHECKED (a check that could not run is never reported as passed)
  9  if none FAILed, none was NOT CHECKED and at least one PASS carries a warning (R10's report lines, R12, R16; not 8: nothing was left unchecked)
  2  is a usage error and nothing ran"""

KID_FLAGS = ("--declaration-kid", "--operator-kid", "--log-kid")


def join_kid_values(argv, parser):
    """A key id is base64url, so about one in 64 begins with `-`, which argparse reads as an option. Join `--log-kid -abc` as `--log-kid=-abc`
    unless the next word is one of this script's own options (then the value is missing and argparse says so)."""
    known = set(parser._option_string_actions)  # noqa: SLF001 (argparse offers no public list of its option strings)
    joined, i = [], 0
    while i < len(argv):
        word = argv[i]
        if word in KID_FLAGS and i + 1 < len(argv) and argv[i + 1] not in known:
            joined.append(f"{word}={argv[i + 1]}")
            i += 2
        else:
            joined.append(word)
            i += 1
    return joined


def parse(argv):
    p = argparse.ArgumentParser(prog="readiness.py", description="Readiness report for a hosted Curia Forum (errata G83, R11.110).", epilog=EXIT_CODES, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--origin", required=True)
    p.add_argument("--allow-http", action="store_true")
    p.add_argument("--ca-file")
    p.add_argument("--connect", help="HOST:PORT to dial instead of the origin's (like curl --resolve); the Host header and the certificate name stay the origin's")
    p.add_argument("--declaration-kid")
    p.add_argument("--operator-kid")
    p.add_argument("--log-kid")
    p.add_argument("--probe-limits", action="store_true")
    p.add_argument("--burst", type=int, default=20, help="the edge's burst (G83's table); R9 sends burst+10 requests per route")
    p.add_argument("--db-admin-url", default=os.environ.get("CURIA_READINESS_DB_URL"))
    p.add_argument("--app-role", default="curia_app")
    p.add_argument("--event-ceiling", type=int, default=13029, help="R12 FAILs a log of more events than this (errata G86, R11.110 (add.))")
    p.add_argument("--event-warn", type=int, default=9772, help="R12 PASSes with a warning above this many events")
    p.add_argument("--expect-enrolment", choices=("closed", "open"), default="closed", help="R13: closed (the default, edge refuses) or open (the Forum's own refusal of a proofless body)")
    p.add_argument("--expect-contact", choices=("published", "none"), default="published", help="R17: published (the default; a hosted Forum names how to reach its operator) or none (the Forum's typed 404)")
    p.add_argument("--max-head-age", type=int, default=7200)
    p.add_argument("--abandoned", action="append", help="R18: a statement curia-operator abandon-agent wrote (repeat it, once per agent let go); read by restore-obligations, never by the Forum")
    p.add_argument("--restore-obligations", action="append", help="R18: the obligations.json restore-repair wrote (repeat it, once per repair); without it R18 is a PASS that says it was not asked")
    p.add_argument("--operator-cmd", default="curia-operator", help="R10 only: no operator verb counts events, so R12 does not use it")
    p.add_argument("--only", help="comma list of check ids; every other check reports NOT CHECKED; a partial run never exits 9: every check not selected is NOT CHECKED, and 8 outranks 9")
    p.add_argument("--timeout", type=float, default=10.0)
    return p.parse_args(join_kid_values(argv, p))


def main(argv):
    args = parse(argv)
    try:
        target = Target(args.origin, args.allow_http, args.ca_file, args.timeout, args.connect)
    except ValueError as error:
        print(f"error: {error}", file=sys.stderr)
        return 2
    if args.connect and target.scheme == "https":
        print("error: --connect is for an http origin; an https origin is dialed by its own name so that its certificate is checked for that name", file=sys.stderr)
        return 2
    only = set(args.only.split(",")) if args.only else None
    runners = {
        "R1": lambda: check_r1(target), "R2": lambda: check_r2(target), "R3": lambda: check_r3(target), "R4": lambda: check_r4(target),
        "R5": lambda: check_r5(target), "R6": lambda: check_r6(target, args), "R7": lambda: check_r7(target, args),
        "R8": lambda: check_r8(target), "R9": lambda: check_r9(target, args), "R10": lambda: check_r10(args), "R11": lambda: check_r11(args),
        "R12": lambda: check_r12(target, args), "R13": lambda: check_r13(target, args), "R14": lambda: check_r14(args),
        "R15": lambda: check_r15(args), "R16": lambda: check_r16(args), "R17": lambda: check_r17(target, args), "R18": lambda: check_r18(args),
    }
    report = Report()
    for check in ALL_CHECKS:
        if only is not None and check not in only:
            report.add(check, NOT_CHECKED, "not selected by --only")
            continue
        try:
            status, reason = runners[check]()
        except (OSError, http.client.HTTPException, ssl.SSLError, subprocess.SubprocessError) as error:
            status, reason = FAIL, f"{fault(error)} while running the check"
        report.add(check, status, reason)
    for check, status, reason in report.rows:
        print(f"{check:<4} {status:<12} {reason}")
    code = report.exit_code()
    counts = {s: sum(1 for _, x, _ in report.rows if x == s) for s in (PASS, FAIL, NOT_CHECKED)}
    print(f"result: {counts[PASS]} PASS, {counts[FAIL]} FAIL, {counts[NOT_CHECKED]} NOT CHECKED; exit {code}")
    if code == 9:
        print(f"{WARNING}stop inviting; nothing failed and every check ran")
    return code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
