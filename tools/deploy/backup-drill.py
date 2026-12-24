#!/usr/bin/env python3
"""The backup-and-restore drill of docs/runbooks/backup-restore.md (errata G83, G106, R11.110, R11.134): a developer gate, not a CI test.

    python3 -I tools/deploy/backup-drill.py --admin-url postgresql://user@host:5432/postgres --source-db curia
        [--app-role curia_app] [--operator-cmd "curia-operator"] [--npgsql-base "Host=...;Username=...;Password=..."]
        [--forum-cmd PATH --testis-bin PATH --model-dir DIR --head-file FILE]      the Forum rows F1 to F3
        [--older-dump FILE --cli-cmd PATH --log-key-file FILE]                      the lossy control L0 to L2
        [--db-dir DIR] [--no-snapshot] [--restored-db NAME] [--list]

It dumps the source database with pg_dump -Fc inside one REPEATABLE READ snapshot (so a source that takes writes is compared exactly), restores it into a
fresh curia_drill_<hex> database with pg_restore --no-owner, and reports, per check, PASS, FAIL or NOT CHECKED (exit 0 only if every check PASSed, 1 if any
FAILed, 8 if none FAILed and any was NOT CHECKED: a drill that could not run is never reported as passed). Every path prints every check, in the order of
CHECKS below (`--list` prints the ids). The restored database is dropped at the end whatever happened. Not an xUnit test, because a test that must pass in CI
cannot depend on a binary CI may not have.

The comparison is enumerated from the database and held against the names db/*.sql create (D8, D9, D10); the SQL of D8, D9 and D12 is the runbook's fenced
blocks, read from docs/runbooks/backup-restore.md by their first-line tag, so the SQL an operator pastes is the SQL this ran. D9 states each table it excludes.
"""
import argparse
import getpass
import importlib.util
import json
import os
import re
import shlex
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.parse
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import throwaway  # noqa: E402  (the fences and the Forum launcher are shared with the soak)

PASS, FAIL, NOT_CHECKED = "PASS", "FAIL", "NOT CHECKED"

# One table, one order, every path (ruling A11). The script's add literals are held against it by a fence (RSD6).
CHECKS = [
    ("D1", "pg_dump, pg_restore and psql are present, and pg_dump is not older than the server"),
    ("D2", "the source dumps (inside its snapshot) and restores into a fresh database"),
    ("D3", "the restored events table equals the source's, row for row"),
    ("D4", "readiness R11 over the restored database: grants, tables, leaf columns, search tables, read indexes, nodes"),
    ("D5", "lifecycle-audit over the restored database"),
    ("D6", "the keyword index tables equal the source's, row for row"),
    ("D7", "search-audit over the restored database"),
    ("D8", "the schema fingerprint (columns, indexes, constraints, the role's ACLs) equals the source's"),
    ("D9", "the content fingerprint of every table equals the source's"),
    ("D10", "the restored database holds every table, column, index and grant db/*.sql create"),
    ("D11", "readiness R14, R15 and R16 over the restored database"),
    ("D12", "the derived tables cover the log"),
    ("F1", "a Forum starts on the restored database and logs no restore defect"),
    ("F2", "a consistency proof from the kept head verifies offline"),
    ("F3", "inclusion proofs of the first and last entries verify offline"),
    ("L0", "the lossy control's precondition: the older dump is strictly shorter than the kept head"),
    ("L1", "a restore shorter than the kept head is detected"),
    ("L2", "a restore forked past the kept head is detected"),
    ("D13", "restore-check over the restored copy with the announced log key: its rows agree with every head it holds (never PASS without the key)"),
    ("K1", "an altered row inside a signed head's range: restore-check exits 7 and a Forum started on the copy refuses (exit 78)"),
    ("K2", "a deleted row inside a signed head's range: restore-check exits 7 and a Forum started on the copy refuses (exit 78)"),
    ("K3", "an extra row inside a signed head's range: restore-check exits 7 and a Forum started on the copy refuses (exit 78)"),
    ("K4", "derived state only (stored leaves and nodes lost): restore-check exits 0 and a Forum starts and logs 7039"),
    ("P1", "a repair from two copies, the latest with an altered row and an older one intact: restore-repair writes the proven prefix without the altered row, exits 9, and restore-check over the target exits 0"),
    ("P2", "a repair of a copy that lost a row whose stored node remains: the gap is closed and named; restore-obligations and readiness R18 agree (7 and FAIL while an obligation is open, 0 and PASS when none is owed)"),
    ("P3", "the re-issues the report printed, run through the real operator tool with the operator-acts key: restore-obligations exits 0 and readiness R18 passes (needs --operator-acts-key-file)"),
    ("P4", "a copy that lost the moderated post's own root: the moderation is named as moot and no command is printed for it; restore-obligations exits 0 and readiness R18 passes (needs --operator-acts-key-file)"),
    ("P5", "a copy that lost the operator key's row: the key publication is owed first, then each act, as printed; restore-obligations exits 7 and R18 FAIL before, 0 and PASS after; a repair that owes nothing while lifecycle-audit skips acts is the failure (needs --operator-acts-key-file)"),
    ("P6", "a copy that lost an agent's enrolment root and, behind it, shifted an operator act: the operator's re-issues run as printed, then restore-obligations exits 9 (only the agent owes), readiness R18 passes with a warning naming the identity and R10 passes clean, the lost agent's key binding named orphaned by the repair's own file (needs --operator-acts-key-file)"),
    ("P7", "a copy that lost the operator key's row, repaired and its re-issues run as printed: lifecycle-audit with the repair's obligations file exits 0 and names every old act, and every suspension or lift row, superseded, readiness R10 passes clean with the file and fails without it (needs --operator-acts-key-file)"),
    ("P8", "the P6 world, its re-issues run as printed: curia-operator abandon-agent over the lost agent writes a signed statement; restore-obligations --abandoned exits 0 and readiness R18 passes with no warning naming the identity; the same without the statement reads exit 9 and a warning; one byte of the statement edited reads exit 9 and R18 warns of a refused statement; the log holds the same number of rows throughout (needs --operator-acts-key-file)"),
]
CHECK_IDS = [c for c, _ in CHECKS]

# Tables the content fingerprint leaves out, each with its reason; a fence (RSD2) requires the runbook's SQL to exclude exactly these.
EXCLUDED = {
    "authn_replay": "operational state the Forum prunes on an idle database",
    "authn_dpop_nonces": "operational state the Forum prunes on an idle database",
}

# EventIds that name a restore defect (read against the Forum's source by a fence). Refused starts exit 78 with one line; starts that log leave the process up.
REFUSED_START_IDS = (7014, 7030, 7032)
STARTS_AND_LOGS_IDS = (7008, 7020, 7031, 7033, 7034, 7035, 7039)
BAD_SIZES = "curia/log/bad-sizes"
ROOT_MISMATCH = "curia/acta/head-root-mismatch"
REFUSED_LINE = "curia-forum: start refused:"


def psql(admin_url, database, sql):
    return throwaway.psql(admin_url, database, sql, fenced=False)  # the drill reads a source that may be a real database; every name it creates is fenced


def url_for(admin_url, database):
    return throwaway.url_for(admin_url, database, fenced=False)


def load_readiness():
    spec = importlib.util.spec_from_file_location("readiness_sql", os.path.join(HERE, "readiness.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def major_of(version_text):
    digits = "".join(c if c.isdigit() or c == "." else " " for c in version_text).split()
    return int(digits[0].split(".")[0]) if digits else 0


def first_line(text):
    for line in (text or "").splitlines():
        if line.strip():
            return line.strip()[:240]
    return ""


# ---- what a row needs in the log before it damages anything (errata G161) --------------------------------------------------------------------------------------

SUSPENSION = "agent.suspension-applied"
ACT_TYPES = ("moderation.applied", "agent.owner-attested", SUSPENSION)  # every kind the Forum's operator-act fold decides (a test holds the two together)
ACTS_SQL = ", ".join(f"'{t}'" for t in ACT_TYPES)
# The acts a repair owes again when they are lost. A lift is never owed (errata G163), nor is a suspension that was later lifted: only the suspension in force, which is the agent's last suspension row and says suspend.
OWED_ACT_SQL = (f"(a.event_type IN ({ACTS_SQL}) AND (a.event_type <> '{SUSPENSION}' OR (a.payload->>'effect' = 'suspend' AND NOT EXISTS "
                f"(SELECT 1 FROM events later WHERE later.event_type = '{SUSPENSION}' AND later.aggregate_id = a.aggregate_id AND later.seq > a.seq))))")
SUSPENSION_ROWS_SQL = f"SELECT count(*) FROM events WHERE event_type = '{SUSPENSION}'"
ENROLLED = "SELECT seq, aggregate_id FROM events WHERE event_type = 'agent.enrolled' ORDER BY seq LIMIT 1"
ENROLMENT = ("SELECT EXISTS (SELECT 1 FROM events WHERE event_type = 'agent.enrolled')", "agent.enrolled row")
HEAD_AFTER_ENROLMENT = ("SELECT EXISTS (SELECT 1 FROM events WHERE event_type = 'log.head' AND seq > (SELECT min(seq) FROM events WHERE event_type = 'agent.enrolled'))",
                        "enrolment with a log.head after it")
EARLIER_POST = ("SELECT EXISTS (SELECT 1 FROM (SELECT seq, aggregate_id FROM events WHERE event_type = 'moderation.applied' ORDER BY seq LIMIT 1) m, events p "
                "WHERE p.event_type = 'post.accepted' AND p.aggregate_id <> m.aggregate_id AND p.seq < m.seq)",
                "moderation record with a post other than the moderated one before it")
MODERATION = ("SELECT EXISTS (SELECT 1 FROM events WHERE event_type = 'moderation.applied')", "moderation.applied row")
ACT_UNDER_A_KEY = (f"SELECT EXISTS (SELECT 1 FROM events k, events a WHERE k.event_type = 'log.operator-key' AND {OWED_ACT_SQL} AND a.seq > k.seq)",
                   "moderation record, attestation or suspension in force under a published operator key")
ACT_ON_ANOTHER_SUBJECT = (f"SELECT EXISTS (SELECT 1 FROM ({ENROLLED}) e, events a WHERE {OWED_ACT_SQL} AND a.seq > e.seq AND a.aggregate_id <> e.aggregate_id)",
                          "moderation record, attestation or suspension in force after the first enrolment, on a subject other than that agent")
# K4 is not here: it damages derived state only, which every log has.
NEEDS = {"K1": ENROLMENT, "K2": ENROLMENT, "K3": ENROLMENT, "P1": HEAD_AFTER_ENROLMENT, "P2": ENROLMENT, "P3": EARLIER_POST, "P4": MODERATION,
         "P5": ACT_UNDER_A_KEY, "P6": ACT_ON_ANOTHER_SUBJECT, "P7": ACT_UNDER_A_KEY, "P8": ACT_ON_ANOTHER_SUBJECT}


def unmet(admin_url, database, row):
    """None when the restored copy holds what `row` damages; else the row's NOT CHECKED reason. A row never builds what it lacks: that would take an operator key's signature over a copy of the real log."""
    if row not in NEEDS:
        return None
    sql, thing = NEEDS[row]
    code, out, err = psql(admin_url, database, sql)
    if code != 0:
        return f"the row's precondition could not be read: {first_line(err)}"
    return f"this log holds no {thing}" if out == "f" else None


# ---- the runbook's SQL blocks -------------------------------------------------------------------------------------------------------------------------------

def runbook_blocks(path=None):
    """The runbook's fenced sql blocks that start with a `-- tag` line, by tag."""
    path = path or os.path.join(throwaway.REPO, "docs", "runbooks", "backup-restore.md")
    with open(path, encoding="utf-8") as f:
        text = f.read()
    blocks = {}
    for body in re.findall(r"```sql\n(.*?)\n```", text, re.S):
        head = body.split("\n", 1)[0]
        if head.startswith("-- "):
            blocks[head[3:].strip()] = body
    return blocks


def block(tag, role):
    sql = runbook_blocks().get(tag)
    if sql is None:
        raise RuntimeError(f"docs/runbooks/backup-restore.md holds no fenced sql block tagged '-- {tag}'")
    return sql.replace("curia_app", role)


# ---- pure decisions (unit-tested) ---------------------------------------------------------------------------------------------------------------------------

def decide_source_stable(before, after):
    """RSD3: a source whose fingerprint moved between the two readings is not judged."""
    return before == after and before is not None


def compare_fingerprints(source, restored, label):
    """Two fingerprint texts (one row per line). Returns (equal, the names of the first differing rows)."""
    a, b = set(source.splitlines()), set(restored.splitlines())
    if a == b:
        return True, []
    names = sorted({"|".join(line.split("|")[:3 if label == "schema" else 1]) for line in (a ^ b)})
    return False, names


def parse_content(text):
    rows = {}
    for line in text.splitlines():
        name, count, digest = line.split("|")
        rows[name] = (int(count), digest)
    return rows


def says(names, limit=6):
    shown = ", ".join(names[:limit])
    return shown + (f" and {len(names) - limit} more" if len(names) > limit else "")


def strip_sql_comments(text):
    return re.sub(r"--[^\n]*", "", text)


ALL_PRIVS = {"SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER"}


def expected_catalogue(db_dir=None):
    """What db/*.sql create and grant, read at run time: tables, columns, named indexes, unnamed indexes (table, columns), and the application role's net
    table-level and column-level privileges after replaying every GRANT and REVOKE in file order. The highest migration is found by listing the directory."""
    tables, columns, named, unnamed = set(), set(), set(), []
    table_privs, column_privs = set(), set()
    revoked = set()
    for path in throwaway.migration_files(db_dir):
        with open(path, encoding="utf-8") as f:
            text = strip_sql_comments(f.read())
        for statement in (s.strip() for s in text.split(";")):
            flat = " ".join(statement.split())
            m = re.match(r"CREATE TABLE (?:IF NOT EXISTS )?(\w+)", flat, re.I)
            if m:
                tables.add(m.group(1))
                continue
            m = re.match(r"ALTER TABLE (\w+) ADD COLUMN (?:IF NOT EXISTS )?(\w+)", flat, re.I)
            if m:
                columns.add((m.group(1), m.group(2)))
                continue
            m = re.match(r"CREATE (?:UNIQUE )?INDEX (?:IF NOT EXISTS )?(\w+) ON (\w+)", flat, re.I)
            if m and m.group(1).upper() != "ON":
                named.add(m.group(1))
                continue
            m = re.match(r"CREATE (?:UNIQUE )?INDEX ON (\w+) (?:USING \w+ )?\(([^)]*)\)", flat, re.I)
            if m:
                unnamed.append((m.group(1), m.group(2).strip()))
                continue
            m = re.match(r"(GRANT|REVOKE) (.+?) (?:\(([^)]*)\) )?ON (?:TABLE )?(.+?) (?:TO|FROM) __CURIA_APP_ROLE__$", flat, re.I)
            if m and "SCHEMA" not in flat.upper().split(" ON ")[1][:7]:
                verb, privs_text, cols_text, objs = m.groups()
                # a column form puts the columns after the privilege list: GRANT INSERT (a, b) ON events
                pm = re.match(r"(.+?) \(([^)]*)\)$", privs_text)
                if pm:
                    privs_text, cols_text = pm.group(1), pm.group(2)
                privs = ALL_PRIVS if privs_text.strip().upper().startswith("ALL") else {p.strip().upper() for p in privs_text.split(",")}
                for table in (o.strip() for o in objs.split(",")):
                    if cols_text:
                        for col in (c.strip() for c in cols_text.split(",")):
                            for p in privs:
                                (column_privs.add if verb.upper() == "GRANT" else column_privs.discard)((table, col, p))
                    else:
                        for p in privs:
                            if verb.upper() == "GRANT":
                                table_privs.add((table, p))
                                revoked.discard((table, p))
                            else:
                                table_privs.discard((table, p))
                                revoked.add((table, p))
    return {"tables": tables, "columns": columns, "named": named, "unnamed": unnamed, "table_privs": table_privs, "column_privs": column_privs, "revoked": revoked}


def catalogue_sql(expected, role):
    """One statement of `name|got|want` rows: every expected object and privilege against the catalogue and the role's privileges."""
    parts = []
    for t in sorted(expected["tables"]):
        parts.append(f"SELECT 'table {t}', to_regclass('public.{t}') IS NOT NULL, true")
    for t, c in sorted(expected["columns"]):
        parts.append(f"SELECT 'column {t}.{c}', EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('public.{t}') AND attname = '{c}' AND NOT attisdropped), true")
    for i in sorted(expected["named"]):
        parts.append(f"SELECT 'index {i}', to_regclass('public.{i}') IS NOT NULL, true")
    for t, cols in expected["unnamed"]:
        pattern = "%(" + cols.replace("'", "") + ")%"
        parts.append(f"SELECT 'index on {t} ({cols})', EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = 'public' AND tablename = '{t}' AND indexdef LIKE '{pattern}'), true")
    for t, p in sorted(expected["table_privs"]):
        parts.append(f"SELECT 'grant {p} on {t}', CASE WHEN to_regclass('public.{t}') IS NULL THEN false ELSE has_table_privilege('{role}', 'public.{t}', '{p}') END, true")
    for t, c, p in sorted(expected["column_privs"]):
        parts.append(f"SELECT 'grant {p} on {t}.{c}', CASE WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('public.{t}') AND attname = '{c}' AND NOT attisdropped) "
                     f"THEN has_column_privilege('{role}', 'public.{t}', '{c}', '{p}') ELSE false END, true")
    for t, p in sorted(expected["revoked"] - expected["table_privs"]):
        parts.append(f"SELECT 'no {p} on {t}', CASE WHEN to_regclass('public.{t}') IS NULL THEN true ELSE NOT has_table_privilege('{role}', 'public.{t}', '{p}') END, true")
    return "\nUNION ALL ".join(parts) + ";"


def losses_in(rows):
    """The `name|got|want` rows whose got is not their want."""
    bad = []
    for row in rows.splitlines():
        name, got, want = row.rsplit("|", 2)
        if got != want:
            bad.append(name)
    return bad


# ---- the source's snapshot -------------------------------------------------------------------------------------------------------------------------------------

class SessionError(Exception):
    pass


class SnapshotSession:
    """One held REPEATABLE READ psql session: its exported snapshot goes to pg_dump, and its own queries read the same instant (about fifteen lines, measured exact under a writer)."""

    SENTINEL = "__curia_end__"

    def __init__(self, url):
        self.proc = subprocess.Popen(["psql", url, "-X", "-A", "-t", "-q", "-F", "|", "-v", "ON_ERROR_STOP=1"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)

    def run(self, sql):
        try:
            self.proc.stdin.write(sql.strip().rstrip(";") + ";\n\\echo " + self.SENTINEL + "\n")
            self.proc.stdin.flush()
        except BrokenPipeError:
            raise SessionError(first_line(self.proc.stderr.read()))
        lines = []
        while True:
            line = self.proc.stdout.readline()
            if line == "":
                raise SessionError(first_line(self.proc.stderr.read()) or "the session ended")
            if line.strip() == self.SENTINEL:
                return "\n".join(lines)
            if line.strip():
                lines.append(line.rstrip("\n"))

    def begin(self):
        self.run("BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY")
        return self.run("SELECT pg_export_snapshot()")

    def close(self):
        try:
            self.run("COMMIT")
            self.proc.stdin.write("\\q\n")
            self.proc.stdin.flush()
        except (SessionError, BrokenPipeError, ValueError):
            pass
        try:
            self.proc.wait(timeout=30)
        except subprocess.TimeoutExpired:
            self.proc.kill()


# ---- the report ---------------------------------------------------------------------------------------------------------------------------------------------

class Report:
    def __init__(self):
        self.rows = {}

    def add(self, check, status, reason):
        assert check in CHECK_IDS, check
        self.rows[check] = (status, reason)

    def fill(self, status, reason, only=None):
        for check in only or CHECK_IDS:
            self.rows.setdefault(check, (status, reason))

    def finish(self):
        self.fill(NOT_CHECKED, "the check was not reached")
        for check in CHECK_IDS:
            status, reason = self.rows[check]
            print(f"{check:<3} {status:<12} {reason}")
        statuses = {s for s, _ in self.rows.values()}
        code = 1 if FAIL in statuses else 8 if NOT_CHECKED in statuses else 0
        print(f"result: exit {code}")
        return code


def combine(results):
    """Several (status, reason) readings of one check: any FAIL fails it, else any NOT CHECKED, else PASS."""
    statuses = [s for s, _ in results]
    status = FAIL if FAIL in statuses else NOT_CHECKED if NOT_CHECKED in statuses else PASS
    return status, "; ".join(r for _, r in results)


# ---- the restored-side checks (D4, D5, D7, D10, D11, D12) -------------------------------------------------------------------------------------------------------

class Restored:
    def __init__(self, admin_url, database, app_role, operator_cmd, npgsql_base, db_dir):
        self.admin_url, self.database, self.app_role = admin_url, database, app_role
        self.operator_cmd, self.npgsql_base, self.db_dir = operator_cmd, npgsql_base, db_dir
        self.url = url_for(admin_url, database)

    def psql(self, sql):
        run = subprocess.run(["psql", self.url, "-X", "-A", "-t", "-F", "|", "-v", "ON_ERROR_STOP=1", "-c", sql], capture_output=True, text=True, timeout=600, check=False)
        return run.returncode, run.stdout.strip(), first_line(run.stderr)

    def operator(self, verb, timeout=1800):
        env = dict(os.environ, CURIA_EVENTS_POSTGRES=f"{self.npgsql_base};Database={self.database}")
        for stale in ("CURIA_LOG_SIGNING_KEY_PEM", "CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"):
            env.pop(stale, None)
        return subprocess.run(shlex.split(self.operator_cmd) + [verb], capture_output=True, text=True, env=env, timeout=timeout, check=False)

    def namespace(self):
        class Args:
            pass

        a = Args()
        a.db_admin_url, a.app_role, a.operator_cmd = self.url, self.app_role, self.operator_cmd or "curia-operator"
        return a


def check_d4(r, readiness):
    return readiness.check_r11(r.namespace())


def audit_row(r, verb, label):
    if not (r.operator_cmd and r.npgsql_base):
        return NOT_CHECKED, "--operator-cmd and --npgsql-base were not both given"
    try:
        run = r.operator(verb)
    except FileNotFoundError:
        return NOT_CHECKED, f"the operator tool ({r.operator_cmd}) was not found"
    out_first, err_first = first_line(run.stdout), first_line(run.stderr)
    if run.returncode == 0:
        return PASS, f"{label} exit 0: {out_first}"
    kind = "a store fault" if run.returncode == 5 else "a finding" if run.returncode == 7 else "a failure"
    return FAIL, f"{label} exit {run.returncode} ({kind}): {err_first or out_first}"


def check_d10(r):
    expected = expected_catalogue(r.db_dir)
    code, out, err = r.psql(catalogue_sql(expected, r.app_role))
    if code != 0:
        return NOT_CHECKED, f"psql could not read the catalogue: {err}"
    bad = losses_in(out)
    top = max((int(os.path.basename(p)[:4]) for p in throwaway.migration_files(r.db_dir)), default=0)
    if bad:
        return FAIL, f"db/0001 to db/{top:04d} create or grant what is missing here: {says(bad)}"
    return PASS, f"every table, column, index and grant of db/0001 to db/{top:04d} is there ({len(out.splitlines())} expectations)"


def check_d11(r, readiness):
    saved = os.environ.get("CURIA_EVENTS_POSTGRES")
    if r.npgsql_base:
        os.environ["CURIA_EVENTS_POSTGRES"] = f"{r.npgsql_base};Database={r.database}"
    else:
        os.environ.pop("CURIA_EVENTS_POSTGRES", None)
    try:
        args = r.namespace()
        results = [(f"R{n}", *getattr(readiness, f"check_r{n}")(args)) for n in (14, 15, 16)]
    finally:
        if saved is None:
            os.environ.pop("CURIA_EVENTS_POSTGRES", None)
        else:
            os.environ["CURIA_EVENTS_POSTGRES"] = saved
    status, _ = combine([(s, t) for _, s, t in results])
    return status, "; ".join(f"{n} {s}: {t}" for n, s, t in results)


def check_d12(r):
    try:
        sql = block("derived-state", r.app_role)
    except RuntimeError as error:
        return NOT_CHECKED, str(error)
    code, out, err = r.psql(sql)
    if code != 0:
        return FAIL, f"the derived-state statement could not run: {err}"
    bad = []
    for row in out.splitlines():
        name, count = row.rsplit("|", 1)
        if count != "0":
            bad.append(f"{count} {name}")
    if bad:
        return FAIL, "; ".join(bad) + " (a table the log's rows derive is short of them)"
    return PASS, "every leaf is stored, every enrolled agent has a key row, every committed flag its details, every discussion post an embedding, and the posture ledger covers the questions"


def restored_side(report, r, readiness):
    for check, fn in (("D4", lambda: check_d4(r, readiness)), ("D5", lambda: audit_row(r, "lifecycle-audit", "lifecycle-audit")), ("D7", lambda: audit_row(r, "search-audit", "search-audit")),
                      ("D10", lambda: check_d10(r)), ("D11", lambda: check_d11(r, readiness)), ("D12", lambda: check_d12(r))):
        try:
            report.add(check, *fn())
        except Exception as error:  # a check that could not run says so and never passes
            report.add(check, NOT_CHECKED, f"the check could not run: {type(error).__name__}: {first_line(str(error))}")


# ---- the Forum rows (F1 to F3) and the lossy control (L0 to L2) ---------------------------------------------------------------------------------------------

def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def read_json(url):
    status, body = throwaway.get(url)
    try:
        return status, json.loads(body)
    except ValueError:
        return status, None


def problem_type(doc):
    return doc.get("type") if isinstance(doc, dict) else None


def log_ids(path):
    """(level, id, message line) for every [70xx] line of the Forum's console log."""
    found = []
    if not os.path.exists(path):
        return found
    lines = open(path, encoding="utf-8", errors="replace").read().splitlines()
    for i, line in enumerate(lines):
        m = re.match(r"^(\w+): [\w.]+\[(\d+)\]", line)
        if m:
            found.append((m.group(1), int(m.group(2)), lines[i + 1].strip() if i + 1 < len(lines) else ""))
    return found


def refused_line(path):
    if os.path.exists(path):
        for line in open(path, encoding="utf-8", errors="replace").read().splitlines():
            if line.startswith(REFUSED_LINE):
                return line
    return None


class LiveForum:
    """A throwaway Forum on a restored database; killed by PID on close."""

    def __init__(self, work, name, restored, args, enrolment="closed"):
        self.port, self.log = free_port(), os.path.join(work, f"{name}.log")
        self.key = throwaway.gen_ec_key(os.path.join(work, f"{name}-issuer.pem"))
        self.world = type("W", (), {"npgsql": lambda s, _db=None: f"{args.npgsql_base};Database={restored}"})()
        self.proc = throwaway.start_forum(self.world, self.port, self.key, args.model_dir, forum_cmd=args.forum_cmd, log_path=self.log, enrolment=enrolment)
        self.ready = throwaway.wait_ready(self.port, self.proc)
        self.base = f"http://127.0.0.1:{self.port}"

    def close(self):
        throwaway.kill(self.proc)


def restore_check(args, database):
    """curia-operator restore-check over one database: the announced key from a file, the source named by a variable (errata G120, R12.23). Returns the finished process."""
    env = dict(os.environ)
    for stale in ("CURIA_EVENTS_POSTGRES", "CURIA_LOG_SIGNING_KEY_PEM", "CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"):
        env.pop(stale, None)
    env["CURIA_DRILL_SOURCE"] = f"{args.npgsql_base};Database={database}"
    argv = shlex.split(args.operator_cmd) + ["restore-check", "--log-keys", args.log_keys_file, "--source-var", "CURIA_DRILL_SOURCE"]
    if args.head_file:
        argv += ["--retained-head", args.head_file]
    return subprocess.run(argv, capture_output=True, text=True, env=env, timeout=1800, check=False)


def restore_check_inputs(args):
    return [flag for flag, value in (("--operator-cmd", args.operator_cmd), ("--npgsql-base", args.npgsql_base), ("--log-keys-file", args.log_keys_file)) if not value]


def check_d13(args, restored):
    """Never PASS by default: without the announced key the row is NOT CHECKED. The exit is the verb's: 0 agrees, 7 or 2 FAIL, 8 could not prove."""
    missing = restore_check_inputs(args)
    if missing:
        return NOT_CHECKED, "not given: " + ", ".join(missing)
    try:
        run = restore_check(args, restored)
    except FileNotFoundError:
        return NOT_CHECKED, f"the operator tool ({args.operator_cmd}) was not found"
    verdict = [line for line in run.stdout.splitlines() if line.startswith(("verdict", "proven", "fork"))]
    if run.returncode == 0:
        return PASS, "restore-check exit 0: " + "; ".join(verdict[:2])
    if run.returncode in (2, 7):
        return FAIL, f"restore-check exit {run.returncode}: " + "; ".join(verdict[:3] or [first_line(run.stderr)])
    return NOT_CHECKED, f"restore-check exit {run.returncode}: " + (first_line(run.stderr) or "; ".join(verdict[:2]))


def damage_sql(kind):
    """The owner's damage to a copy, written from the construction: the first enrolment row stands for a row inside every head's range (the log's first rows are keys and enrolments)."""
    row = "(SELECT min(seq) FROM events WHERE event_type = 'agent.enrolled')"
    off, on = "ALTER TABLE events DISABLE TRIGGER USER; ", "; ALTER TABLE events ENABLE TRIGGER USER"
    return off + {
        "K1": f"UPDATE events SET payload = jsonb_set(payload, '{{drill_altered}}', '1') WHERE seq = {row}",
        "K2": f"DELETE FROM events WHERE seq = {row}",
        "K3": (f"ALTER TABLE events ALTER COLUMN seq SET GENERATED BY DEFAULT; UPDATE events SET seq = seq + 1000000 WHERE seq >= {row}; "
               f"INSERT INTO events (seq, event_id, event_type, aggregate_id, actor_id, payload) VALUES ({row.replace('min(seq)', 'min(seq) - 1000000')}, 'drill-planted', 'test.note', 'drill:planted', 'operator:ops', '{{}}')"),
        "K4": "UPDATE events SET leaf_hash = NULL; DELETE FROM acta_nodes",
    }[kind] + on


def damage_rows(report, admin_url, restored, args, work):
    """K1 to K4, each on its own copy of the restored copy (TEMPLATE): a damaged copy must be found by the verb and refused by the Forum; derived damage alone must be said and not refused."""
    missing = restore_check_inputs(args) + forum_inputs(args)
    if missing:
        report.fill(NOT_CHECKED, "not given: " + ", ".join(sorted(set(missing))), ("K1", "K2", "K3", "K4"))
        return
    for kind in ("K1", "K2", "K3", "K4"):
        lacks = unmet(admin_url, restored, kind)
        if lacks:
            report.add(kind, NOT_CHECKED, lacks)
            continue
        copy = "curia_drill_" + uuid.uuid4().hex[:10]
        throwaway.check_name(copy)
        try:
            made = psql(admin_url, "postgres", f'CREATE DATABASE "{copy}" TEMPLATE "{restored}";')
            if made[0] != 0:
                report.add(kind, NOT_CHECKED, f"the copy could not be made: {first_line(made[2])}")
                continue
            hurt = psql(admin_url, copy, damage_sql(kind))
            if hurt[0] != 0:
                report.add(kind, NOT_CHECKED, f"the damage could not be made: {first_line(hurt[2])}")
                continue
            run = restore_check(args, copy)
            live = LiveForum(work, copy, copy, args)
            try:
                refused = refused_line(live.log)
                logged = [i for _, i, _ in log_ids(live.log)]
                if kind == "K4":
                    ok = run.returncode == 0 and live.ready and 7039 in logged
                    report.add(kind, PASS if ok else FAIL, f"restore-check exit {run.returncode}; the Forum {'started' if live.ready else 'did not start'} and {'logged' if 7039 in logged else 'did not log'} 7039")
                else:
                    ok = run.returncode == 7 and not live.ready and live.proc.poll() == 78 and "the log disagrees with its own signed head" in (refused or "")
                    report.add(kind, PASS if ok else FAIL, f"restore-check exit {run.returncode} (expected 7); the Forum {'started' if live.ready else 'exit ' + str(live.proc.poll())} (expected exit 78 and its refusal line)")
            finally:
                live.close()
        finally:
            psql(admin_url, "postgres", f'DROP DATABASE IF EXISTS "{copy}" WITH (FORCE)')


TARGET_EMPTY_SQL = ("TRUNCATE events RESTART IDENTITY CASCADE; TRUNCATE acta_nodes, agent_posture, agent_posture_cursor, search_docs, search_terms, search_index_versions, post_embeddings, agent_keys, flag_details, "
                    "authn_replay, authn_dpop_nonces")


def run_repair(args, copies, target, out):
    """curia-operator restore-repair over named copies into an empty target (errata G122, R12.24): databases are named by variable, the announced key is a file."""
    env = dict(os.environ)
    for stale in ("CURIA_EVENTS_POSTGRES", "CURIA_LOG_SIGNING_KEY_PEM", "CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"):
        env.pop(stale, None)
    argv = shlex.split(args.operator_cmd) + ["restore-repair", "--log-keys", args.log_keys_file]
    for i, name in enumerate(copies, 1):
        env[f"CURIA_DRILL_COPY{i}"] = f"{args.npgsql_base};Database={name}"
        argv += ["--source-var", f"CURIA_DRILL_COPY{i}"]
    env["CURIA_DRILL_TARGET"] = f"{args.npgsql_base};Database={target}"
    argv += ["--target-var", "CURIA_DRILL_TARGET", "--out", out]
    return subprocess.run(argv, capture_output=True, text=True, env=env, timeout=1800, check=False)


def run_obligations(args, target, obligations, abandoned=()):
    env = dict(os.environ)
    env["CURIA_DRILL_TARGET"] = f"{args.npgsql_base};Database={target}"
    argv = shlex.split(args.operator_cmd) + ["restore-obligations", "--obligations", obligations, "--source-var", "CURIA_DRILL_TARGET"] + [a for f in abandoned for a in ("--abandoned", f)]
    return subprocess.run(argv, capture_output=True, text=True, env=env, timeout=600, check=False)


def r18(args, readiness, target, obligations, abandoned=None):
    """Readiness R18 as the script runs it, over the target (errata G122, R11.110 (add.)); `abandoned` is the statements of curia-operator abandon-agent, if any."""
    import types
    os.environ["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
    try:
        return readiness.check_r18(types.SimpleNamespace(restore_obligations=obligations, operator_cmd=args.operator_cmd, abandoned=abandoned))
    finally:
        os.environ.pop("CURIA_EVENTS_POSTGRES", None)


def r10(args, readiness, target, obligations):
    """Readiness R10 as the script runs it, over the target, given the obligations files (errata G126, R11.149)."""
    import types
    os.environ["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
    try:
        return readiness.check_r10(types.SimpleNamespace(restore_obligations=list(obligations), operator_cmd=args.operator_cmd))
    finally:
        os.environ.pop("CURIA_EVENTS_POSTGRES", None)


def make_copy(admin_url, template, sql=None):
    name = "curia_drill_" + uuid.uuid4().hex[:10]
    throwaway.check_name(name)
    made = psql(admin_url, "postgres", f'CREATE DATABASE "{name}" TEMPLATE "{template}";')
    if made[0] != 0:
        return name, f"the copy could not be made: {first_line(made[2])}"
    if sql:
        hurt = psql(admin_url, name, sql)
        if hurt[0] != 0:
            return name, f"the copy could not be changed: {first_line(hurt[2])}"
    return name, None


def owner_connection(admin_url, database):
    """An Npgsql connection string for the database's owner: the admin login that made the target copy owns it (the backfill verbs refuse the Forum's role)."""
    parsed = urllib.parse.urlparse(admin_url)
    query = urllib.parse.parse_qs(parsed.query)
    host, port = throwaway.npgsql_address(admin_url)
    username = urllib.parse.unquote(parsed.username or "") or query.get("user", [""])[0] or os.environ.get("PGUSER") or getpass.getuser()
    parts = [f"Host={host}", f"Port={port}", f"Username={username}"]
    if parsed.password:
        parts.append(f"Password={urllib.parse.unquote(parsed.password)}")
    return ";".join(parts + [f"Database={database}"])


def older_cut_sql(off, on):
    """P1's older copy: it ends at the first head after the first enrolment, so it holds the row K1 damages. A log's first head may be signed before any agent enrols."""
    first_enrolled = "(SELECT min(seq) FROM events WHERE event_type = 'agent.enrolled')"
    return off + f"DELETE FROM events WHERE seq > (SELECT min(seq) FROM events WHERE event_type = 'log.head' AND seq > {first_enrolled})" + on


def p3_loss_sql(off, on):
    """P3's own loss: the root of the earliest post that is not the moderated one (a `post.accepted`). It owes only the operator-acts key's act: the moderation record's `prev` names an entry the numbering moved, and its subject still exists, so the printed `moderate` can run. Not the moderated post's own root (the printed command names a post that is gone and cannot run), not the `moderation.applied` row (a lost row nothing names is untyped and owes nothing) and not P2's `agent.enrolled` (it owes an agent's own act)."""
    moderated = "(SELECT aggregate_id FROM events WHERE event_type = 'moderation.applied' ORDER BY seq LIMIT 1)"
    return off + f"DELETE FROM events WHERE seq = (SELECT min(seq) FROM events WHERE event_type = 'post.accepted' AND aggregate_id <> {moderated})" + on


def p4_loss_sql(off, on):
    """P4's loss: the moderated post's own root (a `post.accepted`), the shape P3 avoids because the printed `moderate` would name a post that is gone. The moderation is moot there: nothing is owed and nothing is printed for it."""
    return off + "DELETE FROM events WHERE event_type = 'post.accepted' AND aggregate_id = (SELECT aggregate_id FROM events WHERE event_type = 'moderation.applied' ORDER BY seq LIMIT 1)" + on


MODERATED_WITHOUT_ROOT_SQL = "SELECT coalesce(string_agg(DISTINCT m.aggregate_id, ','), '') FROM events m WHERE m.event_type = 'moderation.applied' AND NOT EXISTS (SELECT 1 FROM events r WHERE r.event_type = 'post.accepted' AND r.aggregate_id = m.aggregate_id)"


def moot_verdict(doc, printed, lost_subjects):
    """P4's verdict, from what the repair wrote and the log holds. `lost_subjects` are the moderated posts whose own root the copy lost (counted from the log, at least one). Each is named moot and none has a printed `moderate`; every other moderation obligation is owed and has its own printed `moderate`, and no printed `moderate` names anything else. Returns (ok, words)."""
    moderations = [o for o in doc["obligations"] if o["type"] == "moderation.applied"]
    moot = {o["subject"] for o in moderations if o.get("moot")}
    owed = {o["subject"] for o in moderations if not o.get("moot")}
    named = set()
    for line in printed:
        words = shlex.split(line)
        if words[1:2] == ["moderate"] and "--post" in words:
            named.add(words[words.index("--post") + 1])
    ok = bool(lost_subjects) and moot == lost_subjects and named == owed
    return ok, (f"{len(moot)} moderation(s) named moot against {len(lost_subjects)} moderated post(s) whose root the copy lost (counted from the log; expected equal and not 0), "
                f"{len(named & lost_subjects)} printed for a lost subject (expected 0), {len(owed)} other moderation(s) owed and {len(named)} printed (expected equal, each its own)")


def p5_loss_sql(off, on):
    """P5's loss: the operator key's own row (`log.operator-key`). Every operator act after it is skipped by the repaired log's fold, and the repair must owe them behind the key."""
    return off + "DELETE FROM events WHERE event_type = 'log.operator-key'" + on


def p6_loss_sql(off, on):
    """P6's loss: the enrolment root of the first drill agent (P2's loss, run to the end). Its key binding is kept and the Forum skips it for good (the owner must enrol again under a new identifier), and the moderation record of its post, which sits after the root, names an index the closing changed, so the operator owes it again."""
    return off + "DELETE FROM events WHERE event_type = 'agent.enrolled' AND aggregate_id = (SELECT aggregate_id FROM events WHERE event_type = 'agent.enrolled' ORDER BY seq LIMIT 1)" + on


def skipped_acts(audit_text):
    """The number of operator acts `lifecycle-audit` lists as skipped (its `skipped  log_index=..  type=..` lines of an act's type)."""
    return sum(1 for line in audit_text.splitlines() if line.startswith("skipped") and any(f"type={t}" in line for t in ACT_TYPES))


def reissue_lines(text):
    """The commands of reissue-operator.txt that the drill runs, in file order, and how many it printed commented out. A commented line is never run: the repair checks every act against the saved key body, so on a corpus this drill built a commented command means the body holds no operator key, or a row did not verify."""
    lines = text.splitlines()
    return [line for line in lines if line.startswith("curia-operator ")], sum(line.startswith("# curia-operator ") for line in lines)


def reissue_row(report, row, loss_sql, mode, admin_url, restored, args, work, readiness, new, off, on):
    """P3 to P5 on their own copies: the printed re-issues, run as printed with the operator-acts key, discharge every obligation. `mode` is `owed` (P3: an act is owed and runs), `moot` (P4: the act is moot, nothing is printed for it, nothing is owed) or `key` (P5: a lost key row, the key published first and then each act, which the repair checks against the saved key body although the row is gone; the open state is read before the re-issues)."""
    if not args.operator_acts_key_file:
        report.add(row, NOT_CHECKED, "not given: --operator-acts-key-file")
        return
    lacks = unmet(admin_url, restored, row)
    if lacks:
        report.add(row, NOT_CHECKED, lacks)
        if row == "P6":
            report.add("P8", NOT_CHECKED, unmet(admin_url, restored, "P8") or "P6's world, which this row runs on, was not built")
        return
    lost, q1 = new(loss_sql(off, on))
    target, q2 = new(TARGET_EMPTY_SQL)
    if q1 or q2:
        report.add(row, NOT_CHECKED, q1 or q2)
        return
    out = os.path.join(work, row.lower())
    run = run_repair(args, [lost], target, out)
    obligations = os.path.join(out, "obligations.json")
    if run.returncode != 9 or not os.path.exists(obligations):
        report.add(row, FAIL, f"restore-repair exit {run.returncode} (expected 9): {first_line(run.stderr)}")
        return
    owed = len(json.load(open(obligations, encoding="utf-8"))["obligations"])
    if mode in ("key", "superseded"):
        audit_env = dict(os.environ)
        audit_env["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
        audit = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit"], capture_output=True, text=True, env=audit_env, timeout=600, check=False)
        skipped = skipped_acts(audit.stdout)
        if not owed:
            report.add(row, FAIL if skipped else NOT_CHECKED, f"the obligations file owes nothing while lifecycle-audit over the repaired target skips {skipped} operator act(s): a lost key row silently un-honoured them" if skipped else "no obligation was owed and no act is skipped, so there is nothing to re-issue")
            return
    if not owed:
        report.add(row, NOT_CHECKED, "no obligation was owed, so there is nothing to re-issue")
        return
    if mode != "agent" and os.path.getsize(os.path.join(out, "agent-actions.txt")) > 0:
        report.add(row, NOT_CHECKED, "an obligation only an agent's own key can discharge is owed: it cannot be re-issued here")
        return
    # the report's own steps, in its order: the derived columns and tables are backfilled with the target's owner connection, then the operational tables the log does not prove are copied from the best source (here the one source copy, which kept the rows), then the re-issues run
    owner = dict(os.environ)
    owner["CURIA_EVENTS_POSTGRES"] = owner_connection(admin_url, target)
    for verb in ("backfill-leaves", "backfill-nodes", "backfill-posture"):
        done = subprocess.run(shlex.split(args.operator_cmd) + [verb], capture_output=True, text=True, env=owner, timeout=600, check=False)
        if done.returncode != 0:
            report.add(row, FAIL, f"{verb} over the repaired target exit {done.returncode}: {first_line(done.stderr) or first_line(done.stdout)}")
            return
    copied = "operational tables agent_keys and flag_details copied from the one source copy (the best source: it kept the rows)"
    if getattr(args, "p3_no_operational_copy", False):
        copied = "the operational-table copy was withheld (the negative control)"
    else:
        dump = os.path.join(work, row.lower() + "-operational.sql")
        got = subprocess.run(["pg_dump", "--data-only", "--no-owner", "-t", "agent_keys", "-t", "flag_details", "-f", dump, url_for(admin_url, lost)], capture_output=True, text=True, check=False)
        put = subprocess.run(["psql", "-v", "ON_ERROR_STOP=1", "-q", "-f", dump, url_for(admin_url, target)], capture_output=True, text=True, check=False) if got.returncode == 0 else got
        if put.returncode != 0:
            report.add(row, FAIL, "the operational tables could not be copied into the target: " + first_line(put.stderr))
            return
    env = dict(os.environ)
    env["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
    with open(args.operator_acts_key_file, encoding="utf-8") as f:
        env["CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"] = f.read()
    printed, commented = reissue_lines(open(os.path.join(out, "reissue-operator.txt"), encoding="utf-8").read())
    if commented:
        report.add(row, FAIL, f"{commented} command(s) are printed commented out: the file --log-keys-file names holds no operator key (save GET /v1/log/jwks after the key is published), or a row does not verify")
        return
    # Read before the re-issues, one of which may write a suspension: the repaired log publishes no operator key, so it holds every one of these rows and skips it.
    suspension_rows = int(psql(admin_url, target, SUSPENSION_ROWS_SQL)[1]) if mode == "superseded" else 0
    before = run_obligations(args, target, obligations) if mode in ("key", "superseded") else None
    before_row = r18(args, readiness, target, obligations) if mode in ("key", "superseded") else None
    failures, ran = [], 0
    for line in printed:
        words = shlex.split(line)
        done = subprocess.run(shlex.split(args.operator_cmd) + words[1:], capture_output=True, text=True, env=env, timeout=600, check=False)
        ran += 1
        if done.returncode != 0:
            failures.append(f"exit {done.returncode}: {first_line(done.stderr) or first_line(done.stdout)}")
    verb = run_obligations(args, target, obligations)
    r18row = r18(args, readiness, target, obligations)
    ok = ran > 0 and not failures and verb.returncode == 0 and r18row[0] == PASS
    extra = ""
    if mode == "moot":
        # Counted from the log, not assumed: a corpus holds as many moderations as it holds, and each one the copy lost the subject of is moot while every other is owed.
        gone = psql(admin_url, lost, MODERATED_WITHOUT_ROOT_SQL)
        lost_subjects = {s for s in gone[1].split(",") if s} if gone[0] == 0 else set()
        verdict_ok, said = moot_verdict(json.load(open(obligations, encoding="utf-8")), printed, lost_subjects)
        # The repair wrote the act after the lost root and owes nothing for it (errata G161): the audit and R10, given the repair's file, read the log clean.
        audit_env = dict(os.environ)
        audit_env["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
        named = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit", "--obligations", obligations], capture_output=True, text=True, env=audit_env, timeout=600, check=False)
        r10_with = r10(args, readiness, target, [obligations])
        ok = gone[0] == 0 and verdict_ok and not failures and verb.returncode == 0 and r18row[0] == PASS and named.returncode == 0 and r10_with[0] == PASS
        extra = said + f"; lifecycle-audit with the repair's file exit {named.returncode} (expected 0) and R10 {r10_with[0]} (expected PASS); "
    if mode in ("key", "superseded"):
        first_is_key = bool(printed) and shlex.split(printed[0])[1:2] == ["publish-operator-key"]
        ok = ran > 1 and first_is_key and not failures and before.returncode == 7 and before_row[0] == FAIL and verb.returncode == 0 and r18row[0] == PASS
        extra = f"the key is {'first' if first_is_key else 'not first'} of {len(printed)} printed command(s); before the re-issues restore-obligations exit {before.returncode} (expected 7) and R18 {before_row[0]} (expected FAIL); "
    if mode in ("superseded", "agent"):
        # Errata G126: the repair's own file explains the rows its repair left skipped, and readiness reads them clean (R10) and the lost agent as a warning (R18).
        audit_env = dict(os.environ)
        audit_env["CURIA_EVENTS_POSTGRES"] = f"{args.npgsql_base};Database={target}"
        base_audit = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit"], capture_output=True, text=True, env=audit_env, timeout=600, check=False)
        named = subprocess.run(shlex.split(args.operator_cmd) + ["lifecycle-audit", "--obligations", obligations], capture_output=True, text=True, env=audit_env, timeout=600, check=False)
        r10_with = r10(args, readiness, target, [obligations])
        r10_without = r10(args, readiness, target, [])
        if mode == "superseded":
            # An act is superseded by the obligation that owes it again. A suspension or lift row is superseded by the suspension state, one line a row, whether or not anything is owed.
            want = sum(1 for o in json.load(open(obligations, encoding="utf-8"))["obligations"] if o["type"] in ACT_TYPES and o["type"] != SUSPENSION and not o.get("moot"))
            lines = [line for line in named.stdout.splitlines() if line.startswith("superseded  ")]
            by_state = sum(1 for line in lines if line.endswith("  by the suspension state"))
            got = len(lines) - by_state
            ok = ok and base_audit.returncode == 7 and named.returncode == 0 and got == want and by_state == suspension_rows and want + suspension_rows > 0 and r10_with[0] == PASS and not r10_with[1].startswith(readiness.WARNING) and r10_without[0] == FAIL
            extra += (f"lifecycle-audit exit {base_audit.returncode} without the file (expected 7) and {named.returncode} with it (expected 0), {got} of {want} act(s) superseded and {by_state} of {suspension_rows} suspension row(s); R10 {r10_with[0]} with the file and {r10_without[0]} without (expected PASS and FAIL); "
                      + ("" if ok else "the audit with the file began: " + " | ".join(named.stdout.splitlines()[:4])[:300] + "; "))
        else:
            orphaned = sum(1 for line in named.stdout.splitlines() if line.startswith("orphaned  "))
            ok = (ran > 0 and not failures and verb.returncode == 9 and r18row[0] == PASS and r18row[1].startswith(readiness.WARNING) and named.returncode == 0 and orphaned >= 1
                  and r10_with[0] == PASS and not r10_with[1].startswith(readiness.WARNING))
            extra = (f"restore-obligations exit {verb.returncode} (expected 9); R18 {r18row[0]}{' with a warning' if r18row[1].startswith(readiness.WARNING) else ' without a warning'} (expected PASS with one); "
                     f"lifecycle-audit with the file exit {named.returncode} (expected 0), {orphaned} orphaned; R10 {r10_with[0]} (expected PASS, clean); ")
            report.add(row, PASS if ok else FAIL, extra + f"{owed} obligation(s) owed; {ran} printed command(s) ran as printed" + ("; a printed command failed (" + "; ".join(failures[:2]) + ")" if failures else ""))
            abandon_row(report, args, readiness, admin_url, target, obligations, env, work)
            return
    report.add(row, PASS if ok else FAIL, extra + (f"{owed} obligation(s) owed; backfills run, {copied}; {ran} printed command(s) ran as printed; " if not failures else "a printed command failed (" + "; ".join(failures[:2]) + "); ") + f"restore-obligations exit {verb.returncode} (expected 0); readiness R18 {r18row[0]} (expected PASS)")


def abandon_row(report, args, readiness, admin_url, target, obligations, env, work):
    """P8: the P6 world, then the operator lets the lost agent go by a signed statement (errata G128). The statement is a file; the log is not written, and removing or editing the statement brings the warning back."""
    doc = json.load(open(obligations, encoding="utf-8"))
    lost = next((o for o in doc["obligations"] if o["type"] == "agent.enrolled" and not o.get("moot")), None)
    if lost is None:
        report.add("P8", NOT_CHECKED, "the P6 world owes no agent enrolment to let go")
        return
    count = "SELECT count(*) FROM events"
    rows_before = psql(admin_url, target, count)[1]
    statement = os.path.join(work, "p8-statement.json")
    if os.path.exists(statement):
        os.remove(statement)
    signed = subprocess.run(shlex.split(args.operator_cmd) + ["abandon-agent", "--obligations", obligations, "--obligation", str(lost["ordinal"]), "--reason", "the drill's lost agent will not enrol again", "--out", statement, "--source-var", "CURIA_EVENTS_POSTGRES"],
                            capture_output=True, text=True, env=env, timeout=600, check=False)
    if signed.returncode != 0:
        report.add("P8", FAIL, f"abandon-agent exit {signed.returncode} (expected 0): {first_line(signed.stderr) or first_line(signed.stdout)}")
        return
    base = run_obligations(args, target, obligations)
    let_go = run_obligations(args, target, obligations, [statement])
    row_let_go = r18(args, readiness, target, obligations, [statement])
    row_base = r18(args, readiness, target, obligations)
    edited = statement + ".edited"
    text = open(statement, encoding="utf-8").read()
    with open(edited, "w", encoding="utf-8") as f:
        f.write(text.replace("will not enrol", "will now enrol", 1))
    refused = run_obligations(args, target, obligations, [edited])
    row_refused = r18(args, readiness, target, obligations, [edited])
    rows_after = psql(admin_url, target, count)[1]
    named = lost["subject"] in row_let_go[1]
    ok = (base.returncode == 9 and let_go.returncode == 0 and row_let_go[0] == PASS and not row_let_go[1].startswith(readiness.WARNING) and named
          and row_base[1].startswith(readiness.WARNING) and refused.returncode == 9 and "statement refused" in refused.stdout and row_refused[1].startswith(readiness.WARNING)
          and rows_before == rows_after)
    report.add("P8", PASS if ok else FAIL,
               f"without the statement restore-obligations exit {base.returncode} (expected 9) and R18 {'warns' if row_base[1].startswith(readiness.WARNING) else 'does not warn'} (expected warns); with it exit {let_go.returncode} (expected 0) and R18 {row_let_go[0]} "
               f"{'with' if row_let_go[1].startswith(readiness.WARNING) else 'without'} a warning (expected PASS without), the identity {'named' if named else 'not named'}; one byte edited exit {refused.returncode} (expected 9), "
               f"{'a refusal printed' if 'statement refused' in refused.stdout else 'no refusal printed'}, R18 {'warns' if row_refused[1].startswith(readiness.WARNING) else 'does not warn'} (expected warns); the log held {rows_before} then {rows_after} row(s) (expected the same)")


def other_reissue_rows(report, admin_url, restored, args, work, readiness, new, off, on):
    """P3, P4 and P5: the three losses whose printed re-issues are run as printed."""
    for row, loss, mode in (("P3", p3_loss_sql, "owed"), ("P4", p4_loss_sql, "moot"), ("P5", p5_loss_sql, "key"), ("P6", p6_loss_sql, "agent"), ("P7", p5_loss_sql, "superseded")):
        reissue_row(report, row, loss, mode, admin_url, restored, args, work, readiness, new, off, on)


AGENT_TYPES = ("agent.enrolled", "agent.key-bound", "agent.key-retired")


def owed_by(obligations):
    """(how many open obligations the operator owes, how many an agent does) as an obligations file of a fresh repair states them: a moot one is owed by nobody, and an act waiting on an agent's is counted with the agent."""
    live = [o for o in obligations if not o.get("moot")]
    agents = {o.get("ordinal") for o in live if o["type"] in AGENT_TYPES}
    agent = sum(1 for o in live if o["type"] in AGENT_TYPES or o.get("after") in agents)
    return len(live) - agent, agent


def p2_row(report, admin_url, args, work, readiness, new, off, on):
    """P2 on its own copy: a repair of a copy that lost a row whose stored node remains."""
    lost, q1 = new(off + "DELETE FROM events WHERE seq = (SELECT min(seq) FROM events WHERE event_type = 'agent.enrolled')" + on)
    target2, q2 = new(TARGET_EMPTY_SQL)
    if q1 or q2:
        report.add("P2", NOT_CHECKED, q1 or q2)
        return
    out2 = os.path.join(work, "p2")
    run = run_repair(args, [lost], target2, out2)
    obligations = os.path.join(out2, "obligations.json")
    if run.returncode != 9 or not os.path.exists(obligations) or "content lost, position proven" not in run.stdout:
        report.add("P2", FAIL, f"restore-repair exit {run.returncode} (expected 9) and the loss {'is' if 'content lost, position proven' in run.stdout else 'is not'} named: {first_line(run.stderr)}")
        return
    listed = json.load(open(obligations, encoding="utf-8"))["obligations"]
    owed = len(listed)
    verb = run_obligations(args, target2, obligations)
    row = r18(args, readiness, target2, obligations)
    # Who owes decides the reading (errata G126, R12.25): 7 and FAIL while the operator owes, 9 and PASS when only an agent does, 0 and PASS when nothing is owed.
    operator, agent = owed_by(listed)
    expected_exit, expected_row = (7, FAIL) if operator else (9, PASS) if agent else (0, PASS)
    ok = verb.returncode == expected_exit and row[0] == expected_row
    report.add("P2", PASS if ok else FAIL, f"{owed} obligation(s) owed; restore-obligations exit {verb.returncode} (expected {expected_exit}); readiness R18 {row[0]} (expected {expected_row})")


def repair_rows(report, admin_url, restored, args, work, readiness):
    """P1 to P5: a repair over copies of the restored copy, each row on databases it makes and drops (errata G122). Without the operator tool, the connection base or the announced key they are NOT CHECKED."""
    missing = restore_check_inputs(args)
    if missing:
        report.fill(NOT_CHECKED, "not given: " + ", ".join(missing), ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8"))
        return
    made = []
    try:
        def new(sql=None):
            name, problem = make_copy(admin_url, restored, sql)
            made.append(name)
            return name, problem

        off, on = "ALTER TABLE events DISABLE TRIGGER USER; ", "; ALTER TABLE events ENABLE TRIGGER USER"
        lacks = unmet(admin_url, restored, "P1")
        if not lacks:
            latest, p1 = new(damage_sql("K1"))
            older, p2 = new(older_cut_sql(off, on))
            target, p3 = new(TARGET_EMPTY_SQL)
        if lacks:
            report.add("P1", NOT_CHECKED, lacks)
        elif p1 or p2 or p3:
            report.add("P1", NOT_CHECKED, p1 or p2 or p3)
        else:
            out = os.path.join(work, "p1")
            run = run_repair(args, [latest, older], target, out)
            marked = "SELECT count(*) FROM events WHERE payload ? 'drill_altered'"
            planted = psql(admin_url, latest, marked)[1]
            rows = psql(admin_url, target, marked)[1]
            check = restore_check(args, target)
            ok = run.returncode == 9 and planted == "1" and rows == "0" and check.returncode == 0
            report.add("P1", PASS if ok else FAIL, f"restore-repair exit {run.returncode} (expected 9); {planted} altered row(s) planted in the latest copy (expected 1, so a count of 0 below means the repair left it out and not that it never existed); {rows} altered row(s) in the target (expected 0); restore-check over the target exit {check.returncode} (expected 0)" + ("" if ok else ": " + first_line(run.stderr)))
        lacks = unmet(admin_url, restored, "P2")
        if lacks:
            report.add("P2", NOT_CHECKED, lacks)
        else:
            p2_row(report, admin_url, args, work, readiness, new, off, on)
        other_reissue_rows(report, admin_url, restored, args, work, readiness, new, off, on)
    finally:
        for name in made:
            psql(admin_url, "postgres", f'DROP DATABASE IF EXISTS "{name}" WITH (FORCE)')
        for check in ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8"):
            report.rows.setdefault(check, (NOT_CHECKED, "the check was not reached"))


def forum_inputs(args):
    missing = [flag for flag, value in (("--forum-cmd", args.forum_cmd), ("--testis-bin", args.testis_bin), ("--model-dir", args.model_dir), ("--head-file", args.head_file), ("--npgsql-base", args.npgsql_base)) if not value]
    return missing


def check_f1(live):
    refused = refused_line(live.log)
    if not live.ready:
        return FAIL, (refused or f"the Forum did not start (exit {live.proc.poll()})")
    bad = [(lvl, i, msg) for lvl, i, msg in log_ids(live.log) if i in REFUSED_START_IDS + STARTS_AND_LOGS_IDS]
    if bad:
        return FAIL, "the Forum started and logged a restore defect: " + "; ".join(f"[{i}] {lvl}: {first_line(msg)[:120]}" for lvl, i, msg in bad[:3]) + " (a Forum that started is not a restore that passed)"
    status, doc = read_json(live.base + "/v1/search?q=restore")
    pending = doc.get("vector_pending") if isinstance(doc, dict) else None
    if pending != 0:
        return FAIL, f"vector_pending is {pending!r} after the start, not 0"
    return PASS, "the Forum started in Production and logged none of the EventIds " + ", ".join(str(i) for i in sorted(REFUSED_START_IDS + STARTS_AND_LOGS_IDS)) + "; vector_pending 0"


def save(work, name, doc):
    path = os.path.join(work, name)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(doc, f)
    return path


def testis(args, argv):
    run = subprocess.run(shlex.split(args.testis_bin) + argv, capture_output=True, text=True, timeout=120, check=False)
    return run.returncode, first_line(run.stderr) or first_line(run.stdout)


def head_size(doc):
    try:
        return int(doc["head"]["tree_size"])
    except (KeyError, TypeError, ValueError):
        return None


def consistency_from_kept(live, args, work, kept, label):
    """Fetch the served head, the key set and the proof from the kept head's size, and give testis all three. Returns (exit, line, a, b)."""
    s1, served = read_json(live.base + "/v1/log/head")
    s2, jwks = read_json(live.base + "/v1/log/jwks")
    a, b = head_size(kept), head_size(served)
    if a is None or b is None or not isinstance(jwks, dict):
        return None, "the head file or the Forum's head could not be read", a, b
    if b < a:
        return 1, f"the restored log's latest head (tree size {b}) is shorter than the kept head ({a}): a restore that lost rows the head covers", a, b
    s3, proof = read_json(f"{live.base}/v1/log/consistency?from={a}&to={b}")
    if proof is None or s3 != 200:
        return 1, f"{s3} {problem_type(proof) or 'no proof'} for a proof from {a} to {b}", a, b
    code, line = testis(args, ["log", "consistency", "--proof", save(work, label + "-proof.json", proof), "--from-head", save(work, label + "-from.json", kept),
                               "--to-head", save(work, label + "-to.json", served), "--log-jwks", save(work, label + "-jwks.json", jwks)])
    return code, line, a, b


def check_f2(live, args, work, kept):
    code, line, a, b = consistency_from_kept(live, args, work, kept, "f2")
    if code == 0:
        return PASS, (f"curia-testis verified a consistency proof from the kept head ({a}) to the served head ({b}), signed under the log's own key" if b > a
                      else f"the served head equals the kept head (tree size {a}); curia-testis verified it under the log's own key (an equal-head reading: keep a smaller head for a proof of an extension)")
    if code is None:
        return NOT_CHECKED, line
    if code == 1:
        return FAIL, line
    return NOT_CHECKED, f"curia-testis exit {code}: {line}"


def check_f3(live, args, work):
    s, served = read_json(live.base + "/v1/log/head")
    s2, jwks = read_json(live.base + "/v1/log/jwks")
    size = head_size(served)
    if size is None or not isinstance(jwks, dict):
        return NOT_CHECKED, "the Forum's head or key set could not be read"
    notes = []
    for label, index in (("first", 0), ("last", size - 1)):
        _, entry = read_json(f"{live.base}/v1/log/entries/{index}")
        _, proof = read_json(f"{live.base}/v1/log/proof/{index}")
        if entry is None or proof is None:
            return FAIL, f"the {label} entry or its proof could not be read at index {index}"
        code, line = testis(args, ["log", "inclusion", "--entry", save(work, f"f3-{label}-entry.json", entry), "--proof", save(work, f"f3-{label}-proof.json", proof),
                                   "--head", save(work, "f3-head.json", served), "--log-jwks", save(work, "f3-jwks.json", jwks)])
        if code != 0:
            return (FAIL if code == 1 else NOT_CHECKED), f"the {label} entry (index {index}): curia-testis exit {code}: {line}"
        notes.append(f"{label} (index {index})")
    return PASS, "curia-testis verified inclusion of the " + " and ".join(notes) + f" entries under the head of tree size {size}"


def forum_phase(report, admin_url, restored, args, work):
    missing = forum_inputs(args)
    if missing:
        report.fill(NOT_CHECKED, "not given: " + ", ".join(missing), ("F1", "F2", "F3"))
        return
    with open(args.head_file, encoding="utf-8") as f:
        kept = json.load(f)
    live = LiveForum(work, "restored", restored, args)
    try:
        report.add("F1", *check_f1(live))
        if live.ready:
            report.add("F2", *check_f2(live, args, work, kept))
            report.add("F3", *check_f3(live, args, work))
    finally:
        live.close()


def lossy_control(report, admin_url, args, work, kept_head):
    """L0 to L2: restore the older dump, start a Forum on it, and require that the loss is DETECTED."""
    missing = [flag for flag, value in (("--older-dump", args.older_dump), *[(f, v) for f, v in (("--forum-cmd", args.forum_cmd), ("--testis-bin", args.testis_bin), ("--model-dir", args.model_dir),
               ("--head-file", args.head_file), ("--npgsql-base", args.npgsql_base))]) if not value]
    if missing:
        report.fill(NOT_CHECKED, "not given: " + ", ".join(missing), ("L0", "L1", "L2"))
        return
    name = "curia_drill_" + uuid.uuid4().hex[:10]
    throwaway.check_name(name)
    psql(admin_url, "postgres", f'CREATE DATABASE "{name}"')
    live = None
    try:
        restore = subprocess.run(["pg_restore", "--no-owner", "-d", url_for(admin_url, name), args.older_dump], capture_output=True, text=True, timeout=1800, check=False)
        if restore.returncode != 0:
            report.fill(NOT_CHECKED, f"the older dump did not restore (exit {restore.returncode}): {first_line(restore.stderr)}", ("L0", "L1", "L2"))
            return
        live = LiveForum(work, "older", name, args, enrolment="open")
        if not live.ready:
            report.fill(NOT_CHECKED, "no Forum started on the older restore: " + (refused_line(live.log) or "it did not start"), ("L0", "L1", "L2"))
            return
        a = head_size(kept_head)
        _, older = read_json(live.base + "/v1/log/head")
        b = head_size(older)
        if a is None or b is None:
            report.fill(NOT_CHECKED, "the kept head or the older restore's head could not be read", ("L0", "L1", "L2"))
            return
        if b >= a and not args.l0_off:
            report.add("L0", NOT_CHECKED, f"the older dump's latest head (tree size {b}) is not strictly shorter than the kept head ({a}): a restore to a point the head already covers detects nothing")
            report.fill(NOT_CHECKED, "L0's precondition does not hold", ("L1", "L2"))
            return
        report.add("L0", PASS, f"the older dump's latest head (tree size {b}) is strictly shorter than the kept head ({a})" if b < a else f"precondition waived for a negative arm (older {b}, kept {a})")
        # L1: ask for a proof from the kept head's size. The Forum refuses it for a log shorter than that.
        status, doc = read_json(f"{live.base}/v1/log/consistency?from={a}&to={a}")
        if status == 400 and problem_type(doc) == BAD_SIZES:
            report.add("L1", PASS, f"detected: the Forum answered 400 {BAD_SIZES} to a proof from the kept head's size {a} (a client prints COULD NOT BE CHECKED and exits 8)")
        else:
            report.add("L1", FAIL, f"the control did not detect the loss: a consistency proof from the kept head's size {a} answered {status}" + (f" {problem_type(doc)}" if problem_type(doc) else ""))
        # L2: grow the restored older log past the kept head with different posts, sign a head with the same log key, and ask again.
        needed = [("--cli-cmd", args.cli_cmd), ("--operator-cmd", args.operator_cmd), ("--log-key-file", args.log_key_file)]
        absent = [flag for flag, value in needed if not value]
        if absent:
            report.add("L2", NOT_CHECKED, "not given: " + ", ".join(absent))
            return
        report.add("L2", *fork_arm(live, args, work, kept_head, name, a))
    finally:
        if live:
            live.close()
        psql(admin_url, "postgres", f'DROP DATABASE IF EXISTS "{name}" WITH (FORCE)')


def fork_arm(live, args, work, kept, database, a):
    import random

    binaries = {"cli": args.cli_cmd, "operator": args.operator_cmd}
    home, rng = os.path.join(work, "fork-home"), random.Random(a)
    world = type("W", (), {"npgsql": lambda s, _db=None: f"{args.npgsql_base};Database={database}"})()
    size, index = head_size(read_json(live.base + "/v1/log/head")[1]), 0
    while (size or 0) <= a and index < 400:
        throwaway.seed_identity(binaries, home, live.base, 7000 + index, rng, posts=3, prefix="fork")
        index += 1
        signed = throwaway.operator(world, ["sign-head", "--by", "drill"], binaries, "CURIA_LOG_SIGNING_KEY_PEM", args.log_key_file)
        if signed.returncode != 0:
            return NOT_CHECKED, f"sign-head exit {signed.returncode}: {first_line(signed.stderr)}"
        size = head_size(read_json(live.base + "/v1/log/head")[1])
    if (size or 0) <= a:
        return NOT_CHECKED, f"the fork could not be grown past the kept head ({a}); it reached {size}"
    code, line, _, b = consistency_from_kept(live, args, work, kept, "l2")
    if code == 1 and ROOT_MISMATCH in line:
        return PASS, f"detected: curia-testis exit 1 with {ROOT_MISMATCH} for a log forked at the older point and grown to tree size {b} (curia verify exits 6, FAILED, equivocated)"
    if code == 0:
        return FAIL, f"the control did not detect the loss: a proof from the kept head ({a}) to the grown head ({b}) verified"
    return NOT_CHECKED, f"curia-testis exit {code}: {line}"


# ---- the run ---------------------------------------------------------------------------------------------------------------------------------------------------

def run_source_and_restore(report, args, readiness, work):
    admin = args.admin_url
    tools = {name: shutil.which(name) for name in ("pg_dump", "pg_restore", "psql")}
    missing = [n for n, path in tools.items() if path is None]
    if missing:
        report.add("D1", NOT_CHECKED, f"{', '.join(missing)} not found on PATH: the drill did not run")
        return None
    dump_major = major_of(subprocess.run(["pg_dump", "--version"], capture_output=True, text=True, check=False).stdout)
    code, out, err = psql(admin, "postgres", "SHOW server_version;")
    if code != 0:
        report.add("D1", NOT_CHECKED, f"the server could not be read with psql (--admin-url): the drill did not run ({first_line(err)})")
        return None
    server_major = major_of(out)
    if dump_major < server_major:
        report.add("D1", NOT_CHECKED, f"pg_dump {dump_major} is older than the server {server_major}: an older pg_dump refuses a newer server, so the drill did not run")
        return None
    report.add("D1", PASS, f"pg_dump {dump_major} against server {server_major}")
    code, role, _ = psql(admin, "postgres", f"SELECT 1 FROM pg_roles WHERE rolname = '{args.app_role}';")
    if code != 0 or role != "1":
        report.add("D2", NOT_CHECKED, f"the role {args.app_role} does not exist in the cluster: roles are cluster-level, and a restore into a cluster that lacks it fails its grants; create it first, then run the drill again")
        return None

    schema_sql, content_sql = block("schema-fingerprint", args.app_role), block("content-fingerprint", args.app_role)
    dump = os.path.join(work, "events.dump")
    source_url = url_for(admin, args.source_db)
    session, snapshot, source_schema, source_content, moved = None, None, None, None, False
    if not args.no_snapshot:
        try:
            session = SnapshotSession(source_url)
            snapshot = session.begin()
            source_schema, source_content = session.run(schema_sql), session.run(content_sql)
        except SessionError as error:
            if session:
                session.close()
            session, snapshot = None, None
    if snapshot is None:  # a source that cannot give a snapshot is read before and after, and is not judged if it moved (RSD3)
        _, source_schema, _ = psql(admin, args.source_db, schema_sql)
        _, source_content, _ = psql(admin, args.source_db, content_sql)
    argv = ["pg_dump", "-Fc", "-f", dump] + ([f"--snapshot={snapshot}"] if snapshot else []) + [source_url]
    dumped = subprocess.run(argv, capture_output=True, text=True, timeout=1800, check=False)
    if session:
        session.close()
    else:
        _, after_content, _ = psql(admin, args.source_db, content_sql)
        moved = not decide_source_stable(source_content, after_content)
    if dumped.returncode != 0:
        report.add("D2", FAIL, f"pg_dump failed (exit {dumped.returncode}): {first_line(dumped.stderr)}")
        return None
    restored = "curia_drill_" + uuid.uuid4().hex[:10]
    throwaway.check_name(restored)
    created = psql(admin, "postgres", f'CREATE DATABASE "{restored}";')
    restore = subprocess.run(["pg_restore", "--no-owner", "-d", url_for(admin, restored), dump], capture_output=True, text=True, timeout=1800, check=False) if created[0] == 0 else None
    if restore is None or restore.returncode != 0:
        report.add("D2", FAIL, "pg_restore failed" + (f" (exit {restore.returncode}): {first_line(restore.stderr)}" if restore else f": {first_line(created[2])}"))
        return restored
    report.add("D2", PASS, f"{args.source_db} dumped {'inside its snapshot' if snapshot else 'without a snapshot (read before and after)'} and restored into a fresh database")
    if moved:
        for check in ("D3", "D6", "D8", "D9"):
            report.add(check, NOT_CHECKED, "the source moved during the dump and this run took no snapshot of it: nothing was judged (run it again, or on a copy)")
    else:
        _, restored_schema, _ = psql(admin, restored, schema_sql)
        _, restored_content, _ = psql(admin, restored, content_sql)
        src, dst = parse_content(source_content), parse_content(restored_content)

        def table_equal(tables):
            bad = [t for t in tables if src.get(t) != dst.get(t)]
            return bad

        bad = table_equal(["events"])
        report.add("D3", FAIL if bad else PASS, f"events: {src.get('events', ('?',))[0]} rows in the source, {dst.get('events', ('?',))[0]} restored" + ("" if not bad else ", and the rows differ" if src.get("events", (0,))[0] == dst.get("events", (1,))[0] else ""))
        bad = table_equal(["search_docs", "search_terms"])
        report.add("D6", FAIL if bad else PASS, "; ".join(f"{t}: {src.get(t, ('?',))[0]} in the source, {dst.get(t, ('?',))[0]} restored" for t in ("search_docs", "search_terms")))
        equal, names = compare_fingerprints(source_schema, restored_schema, "schema")
        report.add("D8", PASS if equal else FAIL, f"{len(source_schema.splitlines())} schema rows (columns, indexes, constraints, {args.app_role}'s ACLs) equal" if equal else f"the schema differs: {says(names)}")
        names = [t for t in sorted(set(src) | set(dst)) if src.get(t) != dst.get(t)]
        excluded = "; excluded: " + ", ".join(f"{t} ({why})" for t, why in EXCLUDED.items())
        report.add("D9", FAIL if names else PASS, (f"differing tables: {says(names)}" if names else f"{len(src)} tables, every row, equal") + excluded)
    return restored


def main(argv):
    p = argparse.ArgumentParser(prog="backup-drill.py", description="Dump, restore and check a Curia events database.")
    p.add_argument("--admin-url")
    p.add_argument("--source-db")
    p.add_argument("--restored-db", help="check this existing database as the restored copy: no dump, no source comparison")
    p.add_argument("--app-role", default="curia_app")
    p.add_argument("--operator-cmd")
    p.add_argument("--npgsql-base")
    p.add_argument("--db-dir")
    p.add_argument("--no-snapshot", action="store_true", help="read the source before and after the dump instead of inside a snapshot (a source that moved is NOT CHECKED)")
    p.add_argument("--forum-cmd")
    p.add_argument("--testis-bin")
    p.add_argument("--model-dir")
    p.add_argument("--head-file", help="the JSON of GET /v1/log/head, read before the dump")
    p.add_argument("--older-dump", help="a pg_dump -Fc older than the head file's head: the lossy control's restore")
    p.add_argument("--cli-cmd")
    p.add_argument("--log-key-file", help="the log key PEM file, for L2's fork (the older log published the same key)")
    p.add_argument("--log-keys-file", help="the log's public key as announced (the body of GET /v1/log/jwks): restore-check's anchor, for D13 and K1 to K4; never read from the copy")
    p.add_argument("--operator-acts-key-file", help="the operator-acts signing key PEM, for P3: the printed re-issues are run with it against the repaired copy")
    p.add_argument("--p3-no-operational-copy", action="store_true", help="a negative control: P3 withholds the copy of agent_keys and flag_details, so the printed moderate must refuse and the row must read FAIL")
    p.add_argument("--l0-off", action="store_true", help="waive L0's precondition (a negative arm: the control must then say it did not detect the loss)")
    p.add_argument("--list", action="store_true", help="print the check ids and exit")
    args = p.parse_args(argv)
    if args.list:
        for check, title in CHECKS:
            print(f"{check}\t{title}")
        return 0
    if not args.admin_url or not (args.source_db or args.restored_db):
        p.error("--admin-url and one of --source-db and --restored-db are required")
    report = Report()
    readiness = load_readiness()
    work = tempfile.mkdtemp(prefix="curia-drill-")
    restored = None
    try:
        if args.restored_db:
            if shutil.which("psql") is None:
                report.add("D1", NOT_CHECKED, "psql not found on PATH: the drill did not run")
                return report.finish()
            report.add("D1", PASS, "psql is present (a check of an existing database: no dump is taken)")
            report.fill(NOT_CHECKED, "no source was given: nothing to compare with", ("D2", "D3", "D6", "D8", "D9"))
            restored_side(report, Restored(args.admin_url, args.restored_db, args.app_role, args.operator_cmd, args.npgsql_base, args.db_dir), readiness)
            return report.finish()
        restored = run_source_and_restore(report, args, readiness, work)
        if restored and report.rows.get("D2", (None,))[0] == PASS:
            restored_side(report, Restored(args.admin_url, restored, args.app_role, args.operator_cmd, args.npgsql_base, args.db_dir), readiness)
            report.add("D13", *check_d13(args, restored))
            forum_phase(report, args.admin_url, restored, args, work)
            damage_rows(report, args.admin_url, restored, args, work)
            repair_rows(report, args.admin_url, restored, args, work, readiness)
        if args.older_dump and args.head_file:
            with open(args.head_file, encoding="utf-8") as f:
                lossy_control(report, args.admin_url, args, work, json.load(f))
        report.fill(NOT_CHECKED, "the drill did not run to here")
        return report.finish()
    finally:
        if restored:
            psql(args.admin_url, "postgres", f'DROP DATABASE IF EXISTS "{restored}" WITH (FORCE)')
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
