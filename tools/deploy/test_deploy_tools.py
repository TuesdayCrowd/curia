"""Unit tests of tools/deploy/readiness.py and tools/deploy/backup-drill.py (errata G83, R11.110).

Run with: python3 -m unittest discover -s tools/deploy -p "test_*.py"

A stub HTTP server stands in for the Forum, so what these hold is the script's own rules: the exit code, the three
statuses, what a reason may carry. The checks against a real Forum are `ReadinessScriptTests` in Curia.Api.Tests.
"""
import datetime
import http.server
import importlib.util
import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(HERE, "readiness.py")
DRILL = os.path.join(HERE, "backup-drill.py")
SECRET = "SECRET-BODY-TEXT-8f3a"


class Stub(http.server.BaseHTTPRequestHandler):
    healthy = True
    head = None
    entries = {}

    def log_message(self, *args):
        pass

    def reply(self, status, body, content_type="application/json"):
        raw = body.encode()
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self):
        authority = f"127.0.0.1:{self.server.server_address[1]}"
        if self.headers.get("Host") != authority:
            return self.reply(400, json.dumps({"type": "curia/request/host-not-served"}))
        if self.path == "/health":
            return self.reply(200 if Stub.healthy else 500, json.dumps({"status": "ok"}) if Stub.healthy else SECRET)
        if self.path == "/.well-known/oauth-authorization-server":
            origin = f"http://{authority}"
            return self.reply(200, json.dumps({"issuer": origin, "token_endpoint": origin + "/oauth/token", "jwks_uri": origin + "/oauth/jwks"}))
        if self.path == "/v1/log/jwks":
            return self.reply(200, json.dumps({"keys": [{"kid": "log1"}], "declaration_keys": [{"kid": "d1"}], "operator_keys": [{"kid": "o1"}]}))
        if self.path == "/v1/log/head":
            if Stub.head is not None:
                return self.reply(200, json.dumps(Stub.head))
            return self.reply(404, "{}")
        if self.path.startswith("/v1/log/entries/"):
            served = Stub.entries.get(int(self.path.rsplit("/", 1)[1]))
            if served is not None:
                return self.reply(200, served if isinstance(served, str) else json.dumps(served))
        return self.reply(404, "{}")


class ReadinessScript(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stub)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.origin = f"http://127.0.0.1:{cls.server.server_address[1]}"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def setUp(self):
        Stub.healthy = True
        Stub.head = None
        Stub.entries = {}

    def run_script(self, *args):
        env = {k: v for k, v in os.environ.items() if k not in ("CURIA_EVENTS_POSTGRES", "CURIA_READINESS_DB_URL")}
        run = subprocess.run([sys.executable, "-I", SCRIPT, "--origin", self.origin, *args], capture_output=True, text=True, env=env, check=False)
        rows = {}
        for line in run.stdout.splitlines():
            parts = line.split(None, 1)
            if len(parts) == 2 and parts[0].startswith("R") and parts[0][1:].isdigit():
                for status in ("NOT CHECKED", "PASS", "FAIL"):
                    if parts[1].startswith(status):
                        rows[parts[0]] = status
                        break
        return run, rows

    def test_a_check_that_could_not_run_is_not_checked_and_the_exit_is_8(self):
        run, rows = self.run_script("--allow-http", "--only", "R1,R2,R3,R4,R8")
        self.assertEqual({k: rows[k] for k in ("R1", "R2", "R3", "R4", "R8")}, dict.fromkeys(("R1", "R2", "R3", "R4", "R8"), "PASS"), run.stdout)
        self.assertEqual("NOT CHECKED", rows["R5"])
        self.assertEqual(8, run.returncode, run.stdout)

    def test_a_failing_check_makes_the_exit_1_and_names_no_response_body(self):
        Stub.healthy = False
        run, rows = self.run_script("--allow-http", "--only", "R1")
        self.assertEqual("FAIL", rows["R1"], run.stdout)
        self.assertEqual(1, run.returncode)
        self.assertNotIn(SECRET, run.stdout + run.stderr)

    def test_no_kid_given_is_not_checked_never_passed(self):
        run, rows = self.run_script("--only", "R6")
        self.assertEqual("NOT CHECKED", rows["R6"], run.stdout)
        self.assertEqual(8, run.returncode)

    def test_the_announced_kids_pass_and_a_wrong_one_fails(self):
        good, rows = self.run_script("--only", "R6", "--declaration-kid", "d1", "--operator-kid", "o1", "--log-kid", "log1")
        self.assertEqual("PASS", rows["R6"], good.stdout)
        wrong, rows = self.run_script("--only", "R6", "--declaration-kid", "d1", "--operator-kid", "other", "--log-kid", "log1")
        self.assertEqual("FAIL", rows["R6"], wrong.stdout)
        self.assertEqual(1, wrong.returncode)

    def test_a_missing_head_is_a_failure_of_the_timer_check(self):
        run, rows = self.run_script("--only", "R7")
        self.assertEqual("FAIL", rows["R7"], run.stdout)

    # R7 over an old head (register item 510). A quiet log and a stopped timer look the same from outside, so it is never a PASS.
    @staticmethod
    def ago(seconds):
        return (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(seconds=seconds)).strftime("%Y-%m-%dT%H:%M:%S.%fZ")

    def entry(self, event_type, age, **more):
        return {"log_index": 0, "leaf_hash": "x", "entry": {"event_type": event_type, "payload": more, "server_ts": self.ago(age)}}

    def r7(self, rows, current=None, head_age=11000):
        """R7 over a head of 100 rows signed `head_age` seconds ago and the rows after it, as (status, exit, output)."""
        Stub.entries = {100 + i: row for i, row in enumerate(rows)}
        Stub.head = {"head": {"tree_size": 100, "timestamp": self.ago(head_age)}, "current_tree_size": 100 + len(rows) if current is None else current}
        run, statuses = self.run_script("--only", "R7")
        self.assertEqual("", run.stderr, "R7 crashed")
        return statuses.get("R7"), run.returncode, run.stdout

    def expect_r7(self, status, code, phrase, got):
        self.assertEqual((status, code), got[:2], f"R7: {got[2]}")
        self.assertIn(phrase, got[2], "R7's reason")

    def test_r7_an_old_head_over_a_quiet_log_is_not_checked(self):
        self.expect_r7("NOT CHECKED", 8, "a stopped head timer and a working one look the same", self.r7([self.entry("log.head", 11000)]))

    def test_r7_a_log_key_after_the_head_is_not_growth(self):
        self.expect_r7("NOT CHECKED", 8, "look the same", self.r7([self.entry("log.key", 11000), self.entry("log.head", 11000)]))

    def test_r7_an_entry_that_has_not_waited_long_is_not_checked(self):
        self.expect_r7("NOT CHECKED", 8, "the first entry under no head", self.r7([self.entry("log.head", 11000), self.entry("post.accepted", 60)]))

    def test_r7_an_entry_that_has_waited_past_the_bound_fails(self):
        self.expect_r7("FAIL", 1, "the head timer is not signing", self.r7([self.entry("log.head", 11000), self.entry("post.accepted", 5000)]))

    def test_r7_only_heads_and_log_keys_are_skipped(self):
        self.expect_r7("FAIL", 1, "the head timer is not signing", self.r7([self.entry("log.declaration-key", 5000)]))

    def test_r7_reads_an_entry_larger_than_the_other_bodies(self):
        self.expect_r7("FAIL", 1, "the head timer is not signing", self.r7([self.entry("post.accepted", 5000, body="x" * 200000)]))

    def test_r7_an_unreadable_size_fails(self):
        for current in ("101", True, 100, 99, -1, 2 ** 63, 10 ** 400):
            with self.subTest(current=str(current)[:20]):
                self.expect_r7("FAIL", 1, "states no current_tree_size above", self.r7([self.entry("log.head", 11000)], current=current))
        Stub.head = {"head": {"tree_size": 100, "timestamp": self.ago(11000)}}
        run, rows = self.run_script("--only", "R7")
        self.assertEqual("FAIL", rows["R7"], f"R7: {run.stdout}")

    def test_r7_an_unreadable_entry_fails(self):
        dated = {"event_type": "post.accepted"}
        for served in (None, SECRET, {"entry": SECRET}, {"entry": {"event_type": 7, "server_ts": self.ago(60)}}, {"entry": dated},
                       {"entry": {**dated, "server_ts": 5}}, {"entry": {**dated, "server_ts": SECRET}}, {"entry": {**dated, "server_ts": "2026-12-25T01:00:00"}},
                       '{"entry":' + "[" * 1000000):
            with self.subTest(served=str(served)[:60]):
                got = self.r7([served])
                self.expect_r7("FAIL", 1, "with no readable entry", got)
                self.assertNotIn(SECRET, got[2])

    def test_r7_more_heads_than_it_reads_is_not_a_quiet_log(self):
        self.expect_r7("FAIL", 1, "more than four", self.r7([self.entry("log.head", 11000)] * 5))
        self.expect_r7("NOT CHECKED", 8, "look the same", self.r7([self.entry("log.head", 11000)] * 4))

    def test_r7_an_entry_or_a_head_dated_ahead_of_the_clock_fails(self):
        self.expect_r7("FAIL", 1, "ahead of this machine's clock", self.r7([self.entry("post.accepted", -4000)]))
        self.expect_r7("NOT CHECKED", 8, "was written 0 s ago", self.r7([self.entry("post.accepted", -60)]))
        self.expect_r7("FAIL", 1, "ahead of this machine's clock", self.r7([], head_age=-4000))
        self.expect_r7("PASS", 8, "was signed 0 s ago", self.r7([], head_age=-60))

    def test_r7_a_recent_head_passes_whatever_follows_it(self):
        self.expect_r7("PASS", 8, "was signed", self.r7([self.entry("post.accepted", 5000)], head_age=60))

    def test_the_burst_is_opt_in(self):
        run, rows = self.run_script("--only", "R9")
        self.assertEqual("NOT CHECKED", rows["R9"], run.stdout)

    def test_a_bad_origin_is_a_usage_error_and_runs_nothing(self):
        run = subprocess.run([sys.executable, "-I", SCRIPT, "--origin", "forum.example"], capture_output=True, text=True, check=False)
        self.assertEqual(2, run.returncode)
        self.assertNotIn("PASS", run.stdout)


def load_readiness():
    spec = importlib.util.spec_from_file_location("readiness", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# Runs the real script with every check but R12 replaced by a PASS, so that the process's exit is the script's own on a full report
# (a --only run cannot show exit 9: every unselected check is NOT CHECKED and 8 outranks 9; trap 325).
FULL_DRIVER = (
    "import importlib.util, sys\n"
    "s = importlib.util.spec_from_file_location('readiness', sys.argv[1])\n"
    "m = importlib.util.module_from_spec(s)\n"
    "s.loader.exec_module(m)\n"
    "for n in range(1, 19):\n"
    "    if n != 12:\n"
    "        setattr(m, 'check_r%d' % n, lambda *a, **k: (m.PASS, 'replaced by the probe'))\n"
    "sys.exit(m.main(sys.argv[2:]))\n"
)


class ExitRank(unittest.TestCase):
    """errata G98, R11.110 (rev. 5): 9 for a warning on a full report, ranked below 1 and 8."""

    def exit_of(self, *rows):
        module = load_readiness()
        report = module.Report()
        for row in rows:
            report.add(*row)
        return report.exit_code(), module

    def test_RDY1b_a_warning_alone_is_9_a_warning_beside_not_checked_is_8_beside_a_fail_1_and_none_0(self):
        module = load_readiness()
        warn = (module.PASS, module.WARNING + "10 events")
        plain = (module.PASS, "10 events")
        cases = {
            "warning only": ([("R12",) + warn, ("R1",) + plain], 9),
            "warning and not checked": ([("R12",) + warn, ("R5", module.NOT_CHECKED, "x")], 8),
            "warning and fail": ([("R12",) + warn, ("R1", module.FAIL, "x")], 1),
            "no warning": ([("R12",) + plain, ("R1",) + plain], 0),
            "a fail and a not checked and a warning": ([("R12",) + warn, ("R1", module.FAIL, "x"), ("R5", module.NOT_CHECKED, "x")], 1),
        }
        got = {name: self.exit_of(*rows)[0] for name, (rows, _) in cases.items()}
        self.assertEqual({name: want for name, (_, want) in cases.items()}, got)

    def test_RDY6_the_warning_marker_is_spelled_once(self):
        with open(SCRIPT, encoding="utf-8") as handle:
            text = handle.read()
        self.assertEqual(1, text.count("warning:"), "the literal marker is spelled anywhere but the constant: a third producer would exit 0")
        module = load_readiness()
        self.assertTrue(module.WARNING.startswith("warning:"))


class ReadinessFullReport(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stub)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.origin = f"http://127.0.0.1:{cls.server.server_address[1]}"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def tearDown(self):
        Stub.head = None

    def full_run(self, current):
        Stub.head = {"head": {"tree_size": 100, "timestamp": "2026-01-01T00:00:00+00:00"}, "current_tree_size": current}
        env = {k: v for k, v in os.environ.items() if k not in ("CURIA_EVENTS_POSTGRES", "CURIA_READINESS_DB_URL")}
        return subprocess.run([sys.executable, "-I", "-c", FULL_DRIVER, SCRIPT, "--origin", self.origin], capture_output=True, text=True, env=env, check=False)

    def test_RDY1c_a_full_report_exits_9_above_the_warning_figure_and_0_at_it(self):
        above = self.full_run(9773)
        at = self.full_run(9772)
        self.assertEqual(9, above.returncode, above.stdout)
        self.assertIn("18 PASS, 0 FAIL, 0 NOT CHECKED; exit 9", above.stdout)
        self.assertTrue(above.stdout.rstrip().endswith("stop inviting; nothing failed and every check ran"), above.stdout)
        self.assertEqual(0, at.returncode, at.stdout)
        self.assertNotIn("stop inviting", at.stdout)

    def test_RDY4_the_head_routes_current_size_is_read_and_a_head_without_it_falls_to_the_signed_band(self):
        run = self.full_run(9773)
        self.assertIn("the Forum's own count, from GET /v1/log/head, unsigned", run.stdout)
        Stub.head = {"head": {"tree_size": 9773, "timestamp": "2026-01-01T00:00:00+00:00"}}
        env = {k: v for k, v in os.environ.items() if k not in ("CURIA_EVENTS_POSTGRES", "CURIA_READINESS_DB_URL")}
        old = subprocess.run([sys.executable, "-I", SCRIPT, "--origin", self.origin, "--only", "R12"], capture_output=True, text=True, env=env, check=False)
        self.assertIn("NOT CHECKED", old.stdout.split("R13")[0].split("R12")[1])


REPO = os.path.dirname(os.path.dirname(HERE))
THROWAWAY = os.path.join(HERE, "throwaway.py")


def load_module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.path.insert(0, HERE)
    spec.loader.exec_module(module)
    return module


def admin_url_from_env():
    """CURIA_TEST_POSTGRES is an Npgsql connection string; the drill's psql wants a URL. Fails, never skips, when it is not set."""
    raw = os.environ.get("CURIA_TEST_POSTGRES")
    if not raw:
        raise AssertionError("CURIA_TEST_POSTGRES is not set: the drill's database probes need an admin-capable Postgres (they fail, never skip)")
    parts = dict(item.split("=", 1) for item in raw.split(";") if "=" in item)
    auth = parts.get("Username", "")
    if parts.get("Password"):
        auth += ":" + parts["Password"]
    return f"postgresql://{auth + '@' if auth else ''}{parts.get('Host', 'localhost')}:{parts.get('Port', '5432')}/postgres"


class BackupDrill(unittest.TestCase):
    def test_with_no_pg_dump_on_the_path_the_drill_is_not_checked_and_never_passes(self):
        env = {"PATH": "/nonexistent"}
        run = subprocess.run(
            [sys.executable, "-I", DRILL, "--admin-url", "postgresql://u@localhost/postgres", "--source-db", "x"], capture_output=True, text=True, env=env, check=False
        )
        self.assertEqual(8, run.returncode, run.stdout + run.stderr)
        self.assertIn("NOT CHECKED", run.stdout)
        self.assertNotIn("PASS", run.stdout)

    def test_RSD6_every_early_exit_prints_every_check_in_the_tables_order(self):
        drill = load_module("drill_rsd6", DRILL)
        ids = [c for c, _ in drill.CHECKS]
        listed = subprocess.run([sys.executable, "-I", DRILL, "--list"], capture_output=True, text=True, check=False).stdout
        self.assertEqual(ids, [line.split("\t")[0] for line in listed.splitlines()])
        # the paths that return before a restore: no tools, an unreadable server
        stubs = tempfile.mkdtemp()
        try:
            for tool, body in (("pg_dump", "echo 'pg_dump (PostgreSQL) 1.0'"), ("pg_restore", "true"), ("psql", "exit 2")):
                path = os.path.join(stubs, tool)
                with open(path, "w") as f:
                    f.write("#!/bin/sh\n" + body + "\n")
                os.chmod(path, 0o755)
            for path_env, label in (("/nonexistent", "no tools"), (stubs, "an unreadable server")):
                run = subprocess.run([sys.executable, "-I", DRILL, "--admin-url", "postgresql://u@localhost/postgres", "--source-db", "x"], capture_output=True, text=True, env={"PATH": path_env}, check=False)
                printed = [line.split()[0] for line in run.stdout.splitlines() if re.match(r"^(D|F|L|K|P)\d+ ", line)]
                self.assertEqual(ids, printed, f"{label}: {run.stdout}")
                self.assertEqual(8, run.returncode, label)
        finally:
            shutil.rmtree(stubs, ignore_errors=True)

    def test_RSD6_the_scripts_add_literals_are_all_in_the_table(self):
        with open(DRILL, encoding="utf-8") as f:
            text = f.read()
        ids = {c for c, _ in load_module("drill_rsd6b", DRILL).CHECKS}
        used = set(re.findall(r'report\.add\("([DFLKP]\d+)"', text)) | set(re.findall(r'\("([DFLKP]\d+)", lambda', text)) | set(re.findall(r'\("((?:D|F|L|K|P)\d+)", "', text))
        self.assertTrue(used <= ids, f"checks used by the script and absent from CHECKS: {used - ids}")
        self.assertTrue(ids <= used | set(re.findall(r'"([DFLKP]\d+)"', text)), "a check in the table that the script never reports")

    def test_RSD8_the_repair_rows_without_their_inputs_are_not_checked_never_pass(self):
        drill = load_module("drill_rsd8", DRILL)

        class Args:
            operator_cmd = npgsql_base = log_keys_file = operator_acts_key_file = None

        report = drill.Report()
        drill.repair_rows(report, "postgresql://localhost/postgres", "x", Args(), tempfile.gettempdir(), None)
        for check in ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8"):
            self.assertEqual("NOT CHECKED", report.rows[check][0], check)
            self.assertIn("--log-keys-file", report.rows[check][1])

    def test_RSD7_the_forum_and_lossy_rows_without_their_inputs_are_not_checked_never_pass(self):
        drill = load_module("drill_rsd7", DRILL)

        class Args:
            forum_cmd = testis_bin = model_dir = head_file = npgsql_base = older_dump = cli_cmd = log_key_file = operator_cmd = None
            l0_off = False

        report = drill.Report()
        drill.forum_phase(report, "postgresql://localhost/postgres", "x", Args(), tempfile.gettempdir())
        drill.lossy_control(report, "postgresql://localhost/postgres", Args(), tempfile.gettempdir(), {})
        for check in ("F1", "F2", "F3", "L0", "L1", "L2"):
            self.assertEqual(drill.NOT_CHECKED, report.rows[check][0], check)
            self.assertIn("not given", report.rows[check][1])

    def test_RSD7_a_refused_start_and_a_start_that_logs_are_told_apart_by_the_log(self):
        drill = load_module("drill_rsd7b", DRILL)
        log = tempfile.mktemp()
        with open(log, "w") as f:
            f.write("fail: Curia.Api.Adapters.EventsSeqWritableCheck[7008]\n      the seq grant\ninfo: Microsoft.Hosting.Lifetime[14]\n      Now listening\n")
        found = drill.log_ids(log)
        self.assertEqual([("fail", 7008, "the seq grant"), ("info", 14, "Now listening")], found)
        self.assertIn(7008, drill.STARTS_AND_LOGS_IDS)
        self.assertIn(7030, drill.REFUSED_START_IDS)
        self.assertIsNone(drill.refused_line(log))
        with open(log, "w") as f:
            f.write("curia-forum: start refused: db/0010 is not applied\n")
        self.assertTrue(drill.refused_line(log).startswith("curia-forum: start refused:"))
        os.remove(log)

    def test_RSD3_a_source_that_moved_is_not_judged(self):
        drill = load_module("drill_rsd3", DRILL)
        self.assertTrue(drill.decide_source_stable("events|5|abc", "events|5|abc"))
        self.assertFalse(drill.decide_source_stable("events|5|abc", "events|6|def"))
        self.assertFalse(drill.decide_source_stable(None, None), "a reading that was not made is never stable")

    def test_RSD2_the_content_fingerprint_excludes_exactly_the_reasoned_tables(self):
        drill = load_module("drill_rsd2", DRILL)
        sql = drill.runbook_blocks()["content-fingerprint"]
        excluded = set(re.findall(r"NOT IN \(([^)]*)\)", sql)[0].replace("'", "").replace(" ", "").split(","))
        self.assertEqual(set(drill.EXCLUDED), excluded, "every table the runbook's SQL leaves out needs a reasoned row in EXCLUDED, and every row a table")
        self.assertTrue(all(len(reason) > 20 for reason in drill.EXCLUDED.values()))

    def test_RSD4_the_expectation_is_read_from_db_and_moves_with_a_new_migration(self):
        drill = load_module("drill_rsd4", DRILL)
        throwaway = load_module("throwaway_rsd4", THROWAWAY)
        base = drill.expected_catalogue()
        for name in ("acta_nodes", "agent_posture", "agent_posture_cursor"):
            self.assertIn(name, base["tables"])
        self.assertIn(("events", "moderated_author_md5"), base["columns"])
        self.assertIn("events_post_parent", base["named"])
        self.assertIn(("events", "moderated_author_md5", "INSERT"), base["column_privs"])
        self.assertIn(("acta_nodes", "INSERT"), base["table_privs"])
        self.assertNotIn(("events", "INSERT"), base["table_privs"], "db/0006 revokes the table-level insert")
        copy = tempfile.mkdtemp()
        try:
            for path in throwaway.migration_files():
                shutil.copy(path, copy)
            with open(os.path.join(copy, "0099_x.sql"), "w") as f:
                f.write("CREATE TABLE only_in_db_0099 (a int);\nALTER TABLE events ADD COLUMN IF NOT EXISTS only_in_0099 int;\n")
            moved = drill.expected_catalogue(copy)
            self.assertEqual(99, throwaway.highest_migration(copy))
            self.assertIn("only_in_db_0099", moved["tables"])
            self.assertIn(("events", "only_in_0099"), moved["columns"])
            self.assertNotIn("only_in_db_0099", base["tables"])
        finally:
            shutil.rmtree(copy, ignore_errors=True)

    def test_F1_the_event_ids_that_name_a_restore_defect_are_in_the_forums_source(self):
        drill = load_module("drill_f1", DRILL)
        text = ""
        for root, _, files in os.walk(os.path.join(REPO, "src", "Curia.Api")):
            if os.sep + "obj" in root or os.sep + "bin" in root:
                continue
            for name in files:
                if name.endswith(".cs"):
                    with open(os.path.join(root, name), encoding="utf-8") as f:
                        text += f.read()
        for event_id in drill.REFUSED_START_IDS + drill.STARTS_AND_LOGS_IDS:
            self.assertRegex(text, rf"\b{event_id}\b", f"EventId {event_id} is named by the drill and absent from Curia.Api")

    def test_compare_fingerprints_names_what_differs(self):
        drill = load_module("drill_cmp", DRILL)
        self.assertEqual((True, []), drill.compare_fingerprints("a|1|x\nb|2|y", "b|2|y\na|1|x", "content"))
        equal, names = drill.compare_fingerprints("a|1|x\nb|2|y", "a|1|x\nb|2|z", "content")
        self.assertFalse(equal)
        self.assertEqual(["b"], names)


LIVE = os.path.join(HERE, "live_restore_drill.py")


class RepairDrillDriver(unittest.TestCase):
    """RDL1 to RDL6 (errata G122's drill rows P1 to P3 run live): what the live driver sends to backup-drill.py and how it reads what comes back."""

    def built(self, announced=True):
        import types
        d = tempfile.mkdtemp()
        files = {}
        for n in ("announced", "operator", "log", "kept", "older"):
            files[n] = os.path.join(d, n)
            open(files[n], "w").write("x")
        world = types.SimpleNamespace(name="curia_drill_x", role="curia_drill_x_r", npgsql_base=lambda: "Host=127.0.0.1")
        return {"world": world, "keys": {"log": files["log"], "operator": files["operator"]}, "kept": files["kept"], "older": files["older"], "announced": files["announced"] if announced else None}

    def argv(self, announced=True):
        live = load_module("live_rdl", LIVE)
        bins = {"operator": "op", "forum": "f", "testis": "t", "cli": "c"}
        return live.drill_argv("postgresql://127.0.0.1/postgres", self.built(announced), bins, "/m")

    def test_RDL1_the_driver_sends_the_announced_key_and_the_operator_acts_key_as_existing_files(self):
        argv = self.argv()
        for flag in ("--log-keys-file", "--operator-acts-key-file"):
            self.assertIn(flag, argv)
            self.assertTrue(os.path.isfile(argv[argv.index(flag) + 1]), flag)
        flags = set(re.findall(r'add_argument\("(--[a-z-]+)"', open(DRILL, encoding="utf-8").read()))
        self.assertTrue({a for a in argv if a.startswith("--")} <= flags, "a flag the driver sends and backup-drill.py does not define")

    def test_RDL2_the_row_parser_reads_every_kind_of_row_including_not_checked_p_and_k_rows(self):
        live = load_module("live_rdl2", LIVE)
        for line, key in (("P1  NOT CHECKED  not given: --log-keys-file", "P1"), ("K4  PASS  ok", "K4"), ("D13 FAIL x", "D13"), ("L2 PASS y", "L2"), ("F3 PASS z", "F3")):
            m = live.ROW_RE.match(line)
            self.assertIsNotNone(m, line)
            self.assertEqual(key, m.group(1))

    def test_RDL3_lrs6_is_as_expected_only_when_p1_to_p5_all_pass(self):
        live = load_module("live_rdl3", LIVE)
        ok = {k: ("PASS", "") for k in ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8")}
        self.assertTrue(live.lrs6_verdict(ok))
        for bad in ("NOT CHECKED", "FAIL"):
            for which in ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8"):
                self.assertFalse(live.lrs6_verdict(dict(ok, **{which: (bad, "")})), (which, bad))
        self.assertFalse(live.lrs6_verdict({"P1": ("PASS", ""), "P2": ("PASS", "")}), "a missing row is not a pass")

    def test_RDL4_with_the_announced_key_withheld_the_driver_still_builds_and_lrs6_cannot_be_green(self):
        live = load_module("live_rdl4", LIVE)
        argv = self.argv(announced=False)
        self.assertNotIn("--log-keys-file", argv)
        self.assertIn("--operator-acts-key-file", argv)
        withheld = {k: ("NOT CHECKED", "not given: --log-keys-file") for k in ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8")}
        self.assertFalse(live.lrs6_verdict(withheld))

    def test_RDL5_p3_loses_an_earlier_posts_root_by_sql_a_function_builds(self):
        drill = load_module("drill_rdl5", DRILL)
        sql = drill.p3_loss_sql("A; ", "; B")
        self.assertIn("event_type = 'post.accepted'", sql)
        self.assertIn("event_type = 'moderation.applied'", sql)
        self.assertNotIn("agent.enrolled", sql)
        self.assertIn("aggregate_id <>", sql, "the loss must not be the moderated post itself: its re-issue names a post that is gone")
        self.assertTrue(sql.startswith("A; ") and sql.endswith("; B"))
        self.assertIn("p3_loss_sql", inspect_source(drill.other_reissue_rows))

    def p1_with(self, planted, target_rows, check_exit=0):
        import types
        drill = load_module("drill_rdl7_%s_%s" % (planted, target_rows), DRILL)
        seen = []

        class Stop(Exception):
            pass

        def psql(admin, db, sql):
            return (0, planted if db == "latest" else target_rows, "")

        def run_repair(args, copies, target, out):
            if seen:
                raise Stop()
            seen.append(1)
            return types.SimpleNamespace(returncode=9, stdout="", stderr="")

        names = iter(["latest", "older", "target", "lost", "target2"])
        drill.make_copy = lambda admin, template, sql=None: (next(names), None)
        drill.psql = psql
        drill.run_repair = run_repair
        drill.restore_check = lambda args, db: types.SimpleNamespace(returncode=check_exit, stdout="", stderr="")
        report = drill.Report()
        args = types.SimpleNamespace(operator_cmd="op", npgsql_base="Host=x", log_keys_file="k", operator_acts_key_file=None)
        try:
            drill.repair_rows(report, "postgresql://127.0.0.1/postgres", "restored", args, tempfile.gettempdir(), None)
        except Stop:
            pass
        return report.rows["P1"]

    def test_RDL7_p1_fails_on_the_marker_count_alone_and_when_the_marker_was_never_planted(self):
        self.assertEqual("PASS", self.p1_with("1", "0")[0])
        self.assertEqual("FAIL", self.p1_with("1", "1")[0], "an altered row in the target, every other clause green")
        self.assertEqual("FAIL", self.p1_with("0", "0")[0], "a count of 0 proves nothing when the marker was never planted")

    def test_RDL7b_p3_withholds_the_operational_copy_only_under_its_negative_control_flag(self):
        src = open(DRILL, encoding="utf-8").read()
        self.assertIn('"--p3-no-operational-copy"', src)
        body = inspect_source(load_module("drill_rdl7b", DRILL).reissue_row)
        self.assertLess(body.index("backfill-leaves"), body.index("pg_dump"), "the backfills run before the operational tables are copied")
        self.assertLess(body.index("pg_dump"), body.index("reissue-operator.txt"), "the copy runs before the re-issues")
        self.assertIn("p3_no_operational_copy", body)
        live = open(LIVE, encoding="utf-8").read()
        self.assertIn("--p3-no-operational-copy", live)

    def test_RDL8_p4_loses_the_moderated_posts_own_root_and_p5_the_operator_key_row(self):
        drill = load_module("drill_rdl8", DRILL)
        p4 = drill.p4_loss_sql("A; ", "; B")
        self.assertIn("event_type = 'post.accepted'", p4)
        self.assertIn("aggregate_id = (SELECT aggregate_id FROM events WHERE event_type = 'moderation.applied'", p4)
        self.assertNotIn("<>", p4, "P4 loses the moderated post itself, where P3 avoids it")
        p5 = drill.p5_loss_sql("A; ", "; B")
        self.assertIn("event_type = 'log.operator-key'", p5)
        for sql in (p4, p5):
            self.assertTrue(sql.startswith("A; ") and sql.endswith("; B"))

    def test_RDL9_the_audit_parser_counts_only_skipped_operator_acts(self):
        drill = load_module("drill_rdl9", DRILL)
        text = "honoured 10  skipped 4\nskipped  log_index=12  type=moderation.applied  aggregate=\"x\"  predicate=act-broken-link\nskipped  log_index=13  type=agent.owner-attested  aggregate=\"y\"  predicate=act-broken-link\nskipped  log_index=20  type=agent.key-bound  aggregate=\"z\"  predicate=broken-link\nmoderated-posts  max 1"
        self.assertEqual(2, drill.skipped_acts(text))
        self.assertEqual(0, drill.skipped_acts("honoured 14  skipped 0"))

    def test_RDL6_the_clean_arm_expects_every_row_of_the_drills_own_table(self):
        live = load_module("live_rdl6", LIVE)
        drill = load_module("drill_rdl6", DRILL)
        self.assertEqual(drill.CHECK_IDS, live.check_ids())
        self.assertEqual(31, len(live.check_ids()))


def inspect_source(fn):
    import inspect
    return inspect.getsource(fn)


class ThrowawayFence(unittest.TestCase):
    """RSD12: the world builder refuses, before any psql or pg_dump runs, a host that is not loopback or a socket and a name without the prefix."""

    def stubbed(self, argv):
        stubs, record = tempfile.mkdtemp(), None
        record = os.path.join(stubs, "calls")
        for tool in ("psql", "pg_dump", "pg_restore", "createdb", "dropdb"):
            path = os.path.join(stubs, tool)
            with open(path, "w") as f:
                f.write(f"#!/bin/sh\necho {tool} >> '{record}'\n")
            os.chmod(path, 0o755)
        try:
            run = subprocess.run([sys.executable, "-I", THROWAWAY] + argv, capture_output=True, text=True, env={"PATH": stubs}, check=False)
            calls = open(record).read() if os.path.exists(record) else ""
            return run, calls
        finally:
            shutil.rmtree(stubs, ignore_errors=True)

    def test_RSD12_a_remote_host_is_refused_before_anything_runs(self):
        for url in ("postgresql:///postgres?host=db.example.com", "postgresql:///postgres?host=/var/run/postgresql,db.example.com", "postgresql://u@db.example.com:5432/postgres", "postgresql://u@203.0.113.7/postgres", "postgresql://u@10.1.2.3/postgres", "postgresql://u@localhost/postgres?host=db.example.com"):
            run, calls = self.stubbed(["create", "--admin-url", url])
            self.assertEqual(2, run.returncode, url + run.stderr)
            self.assertEqual("", calls, f"{url}: a tool was run: {calls}")
            self.assertIn("refused", run.stderr)

    def test_RSD12_a_name_without_the_prefix_is_refused_before_anything_runs(self):
        for name in ("curia", "production", "curia_e2e_abc", "curia_drill_x; DROP DATABASE y", "CURIA_DRILL_X"):
            run, calls = self.stubbed(["drop", "--admin-url", "postgresql://localhost/postgres", "--name", name])
            self.assertEqual(2, run.returncode, name + run.stderr)
            self.assertEqual("", calls, f"{name}: a tool was run: {calls}")

    def test_RSD12_loopback_and_sockets_are_admitted_by_the_fence_itself(self):
        throwaway = load_module("throwaway_fence", THROWAWAY)
        for url in ("postgresql://localhost:5432/postgres", "postgresql://u@127.0.0.1/postgres", "postgresql://u@[::1]/postgres", "postgresql:///postgres", "postgresql:///postgres?host=/var/run/postgresql"):
            throwaway.check_admin_url(url)
        with self.assertRaises(throwaway.Refused):
            throwaway.check_admin_url("postgresql://u@localhost,db.example.com/postgres")

    def test_RSD12_a_host_libpq_would_take_from_the_environment_is_held_to_the_fence(self):
        """libpq fills in what the URL leaves out: PGHOST for a missing host, PGHOSTADDR even beside one, and a service file for either."""
        throwaway = load_module("throwaway_fence_env", THROWAWAY)
        clean = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
        for url, env, refused in (
                ("postgresql:///postgres", {"PGHOST": "db.example.com"}, True),
                ("postgresql:///postgres", {"PGHOSTADDR": "203.0.113.7"}, True),
                ("postgresql://localhost/postgres", {"PGHOSTADDR": "203.0.113.7"}, True),
                ("postgresql:///postgres", {"PGSERVICE": "hosted"}, True),
                ("postgresql:///postgres?service=hosted", {}, True),
                ("postgresql:///postgres", {"PGHOST": "/var/run/postgresql"}, False),
                ("postgresql://localhost/postgres", {"PGHOST": "db.example.com"}, False)):
            with self.subTest(url=url, env=env), mock.patch.dict(os.environ, {**clean, **env}, clear=True):
                if refused:
                    with self.assertRaises(throwaway.Refused):
                        throwaway.check_admin_url(url)
                else:
                    throwaway.check_admin_url(url)


# The single-object losses of Task 0 (plan Amendment 1, A5): 13 read PASS on the base drill, and 5 failed only by accident (an unnamed exit 5). Each row names the check that must go red for its own cause.
LOSSES = [
    # the thirteen that were a green drill
    ("revoke-moderated-md5-insert", "REVOKE INSERT (moderated_author_md5) ON events FROM {R}", ("D10",), False),
    ("truncate-acta_nodes", "TRUNCATE acta_nodes", ("D11",), False),
    ("drop-events_post_parent", "DROP INDEX events_post_parent", ("D4", "D10"), False),
    ("drop-events_post_actor", "DROP INDEX events_post_actor", ("D4", "D10"), False),
    ("drop-events_moderation_subject", "DROP INDEX events_moderation_subject", ("D10",), False),
    ("null-leaf_hash", "UPDATE events SET leaf_hash = NULL", ("D12",), False),
    ("truncate-post_embeddings", "TRUNCATE post_embeddings", ("D12",), False),
    ("truncate-flag_details", "TRUNCATE flag_details", ("D12",), False),
    ("truncate-agent_keys", "TRUNCATE agent_keys", ("D12",), False),
    ("revoke-leaf-hash-insert", "REVOKE INSERT (leaf_hash, signal_target) ON events FROM {R}", ("D4", "D10"), False),
    ("revoke-posture-insert", "REVOKE INSERT ON agent_posture FROM {R}", ("D10",), False),
    ("grant-update-acta_nodes", "GRANT UPDATE ON acta_nodes TO {R}", ("D4",), False),
    ("drop-search_index_versions", "DROP TABLE search_index_versions", ("D4", "D10"), False),
    # the five the base drill failed only by accident, each with its own named cause
    ("drop-acta_nodes", "DROP TABLE acta_nodes", ("D4", "D10"), True),
    ("drop-agent_posture", "DROP TABLE agent_posture", ("D10",), True),
    ("drop-agent_posture_cursor", "DROP TABLE agent_posture_cursor", ("D10",), True),
    ("truncate-agent_posture", "TRUNCATE agent_posture", ("D12",), True),
    ("drop-leaf_hash-column", "ALTER TABLE events DROP COLUMN leaf_hash CASCADE", ("D4", "D10"), True),
]
EVENTS_SEEDED = 8

SEED_SQL = """
INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, leaf_hash)
SELECT 'e' || n, CASE WHEN n <= 2 THEN 'agent.enrolled' WHEN n = 3 THEN 'flag.committed' ELSE 'post.accepted' END,
       CASE WHEN n <= 2 THEN 'urn:curia:agent:a' || n WHEN n = 3 THEN 'f1' ELSE 'post' || n END,
       'urn:curia:agent:a1', CASE WHEN n >= 4 THEN '{"kind":"question","digest":"d"}'::jsonb ELSE '{}'::jsonb END, decode(md5('leaf' || n) || md5('x' || n), 'hex')
FROM generate_series(1, 8) AS n;
INSERT INTO agent_keys (kid, agent_id, alg, public_key, valid_from) SELECT 'k' || n, 'urn:curia:agent:a' || n, 'ES256', decode('00', 'hex'), now() FROM generate_series(1, 2) n;
INSERT INTO flag_details (event_id, post_id, raised_by, rationale, salt) VALUES ('e3', 'post4', 'urn:curia:agent:a2', 'r', 's');
INSERT INTO post_embeddings (digest, model, post_id, seq, embedding, indexed_at)
SELECT 'd' || seq, 'm', aggregate_id, seq, '[1,0,0]'::vector, now() FROM events WHERE event_type = 'post.accepted';
INSERT INTO agent_posture (agent_id, seq, cause, questions_asked, accepted_answers) SELECT 'urn:curia:agent:a1', seq, 1, row_number() OVER (ORDER BY seq), 0 FROM events WHERE event_type = 'post.accepted';
INSERT INTO agent_posture_cursor (seq) SELECT max(seq) FROM events;
INSERT INTO acta_nodes (level, idx, hash, seq)
SELECT 0, row_number() OVER (ORDER BY seq) - 1, leaf_hash, seq FROM events WHERE seq > 0;
INSERT INTO acta_nodes (level, idx, hash) SELECT l, i, decode(md5(l || ':' || i) || md5(i || ':' || l), 'hex') FROM generate_series(1, 3) l, LATERAL generate_series(0, (8 >> l) - 1) i;
INSERT INTO search_index_versions (index_version, tokenizer_digest, fold_digest) VALUES (1, decode(md5('t') || md5('u'), 'hex'), decode(md5('f') || md5('g'), 'hex'));
INSERT INTO search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated)
SELECT seq, 1, aggregate_id, 'd' || seq, 'b', 'question', 'a', ARRAY[]::text[], false FROM events WHERE event_type = 'post.accepted';
"""


class RestoredSideMatrix(unittest.TestCase):
    """RSD1, RSD4 and RSD5: each single-object loss, applied to a seeded database built from db/*.sql, is a named red row of the restored-side checks, and the pristine database is not. The restored-side
    checks run over an existing database (--restored-db), so no pg_dump is needed. Every database made here carries the prefix and is dropped."""

    @classmethod
    def setUpClass(cls):
        cls.throwaway = load_module("throwaway_matrix", THROWAWAY)
        cls.admin = admin_url_from_env()
        if shutil.which("psql") is None:
            raise AssertionError("psql was not found on PATH: the drill's database probes need it (they fail, never skip)")
        cls.pristine = cls.seeded()

    @classmethod
    def seeded(cls, skip=()):
        """A database built from db/*.sql and seeded by SQL alone (no pg_dump: a CI runner's may be older than the server, and an older pg_dump refuses a newer server)."""
        world = cls.throwaway.World(cls.admin, "drill", skip=skip).create()
        rc, _, err = cls.throwaway.psql(cls.admin, world.name, None, stdin=SEED_SQL)
        if rc != 0:
            world.close()
            raise AssertionError("seeding failed: " + err)
        return world

    @classmethod
    def tearDownClass(cls):
        cls.pristine.close()

    def rows_over(self, world):
        run = subprocess.run([sys.executable, "-I", DRILL, "--admin-url", self.admin, "--restored-db", world.name, "--app-role", world.role], capture_output=True, text=True, timeout=300, check=False)
        rows = {}
        for line in run.stdout.splitlines():
            m = re.match(r"^((?:D|F|L)\d+)\s+(PASS|FAIL|NOT CHECKED)\s+(.*)$", line)
            if m:
                rows[m.group(1)] = (m.group(2), m.group(3))
        return rows

    def test_RSD5_the_pristine_database_is_red_on_no_restored_side_check(self):
        rows = self.rows_over(self.pristine)
        red = {k: v for k, v in rows.items() if v[0] == "FAIL"}
        self.assertEqual({}, red, "the seeded, unbroken database should read red nowhere: " + str(red))
        for check in ("D4", "D10", "D12"):
            self.assertEqual("PASS", rows[check][0], rows[check])

    def test_RSD5_the_losses_are_the_eighteen_of_task_0_and_a_fourteenth_must_be_a_row(self):
        names = [n for n, _, _, _ in LOSSES]
        self.assertEqual(18, len(names))
        self.assertEqual(18, len(set(names)))
        self.assertEqual(13, sum(1 for _, _, _, accident in LOSSES if not accident), "Task 0 found 13 single-object losses that read PASS on the base")
        self.assertEqual(5, sum(1 for _, _, _, accident in LOSSES if accident), "and 5 that failed only by accident")

    def test_RSD5_each_loss_is_a_named_red_row(self):
        failures = []
        for name, sql, checks, _ in LOSSES:
            world = self.seeded()
            try:
                rc, _, err = self.throwaway.psql(self.admin, world.name, sql.replace("{R}", world.role))
                if rc != 0:
                    failures.append(f"{name}: the loss could not be applied: {err}")
                    continue
                rows = self.rows_over(world)
                for check in checks:
                    if rows.get(check, ("?",))[0] != "FAIL":
                        failures.append(f"{name}: {check} read {rows.get(check)}")
            finally:
                world.close()
        self.assertEqual([], failures)

    def test_RSD4_a_restore_without_db_0011_is_red_naming_its_objects(self):
        world = self.throwaway.World(self.admin, "drill", skip=(11,)).create()  # SEED_SQL needs db/0011's tables, so this one is unseeded: the catalogue is what D10 reads
        try:
            rows = self.rows_over(world)
            self.assertEqual("FAIL", rows["D10"][0], rows)
            for name in ("agent_posture", "agent_posture_cursor", "moderated_author_md5", "events_moderation_subject"):
                self.assertIn(name, rows["D10"][1], rows["D10"][1] + f" (naming {name})")
        finally:
            world.close()



class ReissueLines(unittest.TestCase):
    """Defect D168: the drill runs what reissue-operator.txt prints to be run and nothing else, and counts the commands printed commented out."""

    FILE = "\n".join([
        "# obligation 1: log.operator-key",
        "curia-operator publish-operator-key --by drill",
        "# obligation 2: moderation.applied",
        "# unverified: this row is not signed by the first operator key of the announced file",
        "# curia-operator moderate --post p --category spam --effect dismiss --reason r --by drill",
    ]) + "\n"

    def test_D168a_a_commented_line_is_not_run_and_is_counted(self):
        self.assertEqual((["curia-operator publish-operator-key --by drill"], 1), load_module("drill_d168", DRILL).reissue_lines(self.FILE))


class MootVerdict(unittest.TestCase):
    """RDL10 (F-B3): P4 counts moderations from the log. The corpus the drill ran on held three; the row assumed one and failed on the two others' printed `moderate`."""

    @staticmethod
    def doc(moot, owed):
        return {"obligations": [{"type": "moderation.applied", "subject": s, "moot": True} for s in moot] + [{"type": "moderation.applied", "subject": s, "moot": False} for s in owed] + [{"type": "agent.enrolled", "subject": "urn:a", "moot": False}]}

    @staticmethod
    def printed(*subjects):
        return [f"curia-operator moderate --post {s} --category spam --effect dismiss --reason 'r' --by drill" for s in subjects] + ["curia-operator publish-operator-key --by drill"]

    def verdict(self, moot, owed, printed, lost):
        return load_module("drill_rdl10", DRILL).moot_verdict(self.doc(moot, owed), printed, set(lost))

    def test_RDL10a_three_moderations_one_lost_is_right_when_the_two_others_are_owed_and_printed(self):
        self.assertTrue(self.verdict(["A"], ["B", "C"], self.printed("B", "C"), ["A"])[0])

    def test_RDL10b_one_moderation_one_lost_is_still_right(self):
        self.assertTrue(self.verdict(["A"], [], self.printed(), ["A"])[0])

    def test_RDL10c_a_command_printed_for_the_lost_subject_is_wrong(self):
        self.assertFalse(self.verdict(["A"], ["B"], self.printed("A", "B"), ["A"])[0])

    def test_RDL10d_a_lost_subject_not_named_moot_is_wrong(self):
        self.assertFalse(self.verdict([], ["A", "B"], self.printed("A", "B"), ["A"])[0], "owed and printed, so only the log says it is moot")

    def test_RDL10e_an_owed_moderation_with_no_printed_command_is_wrong(self):
        self.assertFalse(self.verdict(["A"], ["B", "C"], self.printed("B"), ["A"])[0])

    def test_RDL10f_a_loss_that_removed_no_moderated_root_proves_nothing(self):
        self.assertFalse(self.verdict([], ["B"], self.printed("B"), [])[0])

    def test_RDL10g_the_log_query_names_exactly_the_moderated_posts_whose_root_is_gone(self):
        drill = load_module("drill_rdl10g", DRILL)
        throwaway = load_module("throwaway_rdl10g", THROWAWAY)
        admin = admin_url_from_env()
        world = throwaway.World(admin, "drill").create()
        try:
            rows = [("post.accepted", "P1"), ("post.accepted", "P3"), ("moderation.applied", "P1"), ("moderation.applied", "P2"), ("moderation.applied", "P2"), ("moderation.applied", "P3")]
            values = ", ".join(f"('e{i}', '{t}', '{a}', '{json.dumps({'effect': e[0]} if e else {})}'::jsonb, now())" for i, (t, a, *e) in enumerate(rows))
            rc, _, err = throwaway.psql(admin, world.name, f"ALTER TABLE events DISABLE TRIGGER USER; INSERT INTO events (event_id, event_type, aggregate_id, payload, server_ts) VALUES {values}")
            self.assertEqual(0, rc, err)
            self.assertEqual("P2", throwaway.psql(admin, world.name, drill.MODERATED_WITHOUT_ROOT_SQL)[1])
        finally:
            world.close()


class DrillPreconditions(unittest.TestCase):
    """RDL11 to RDL14 (errata G161): where P1 cuts its older copy, what each repair and damage row needs before it damages anything, and the two new assertions of P4 and P7."""

    E, H, M, A, K, P = "agent.enrolled", "log.head", "moderation.applied", "agent.owner-attested", "log.operator-key", "post.accepted"

    # the SPEC's table, one case that lacks what the row needs (and only that) and one that holds it: (type, aggregate) in log order
    CASES = {
        "K1": ([(H, "l")], [(E, "a")]),
        "K2": ([(H, "l")], [(E, "a")]),
        "K3": ([(H, "l")], [(E, "a")]),
        "P2": ([(H, "l")], [(E, "a")]),
        "P1": ([(H, "l"), (E, "a")], [(E, "a"), (H, "l")]),
        "P3": ([(P, "p1"), (M, "p1"), (P, "p2")], [(P, "p2"), (P, "p1"), (M, "p1")]),
        "P4": ([(P, "p1")], [(M, "p1")]),
        "P5": ([(M, "p1"), (K, "k")], [(K, "k"), (M, "p1")]),
        "P6": ([(E, "a"), (K, "k"), (A, "a")], [(E, "a"), (K, "k"), (M, "p1")]),
        "P7": ([(M, "p1"), (K, "k")], [(K, "k"), (A, "a")]),
        "P8": ([(M, "p1"), (E, "a")], [(E, "a"), (A, "b")]),
    }

    def setUp(self):
        self.drill = load_module("drill_rdl11", DRILL)
        self.throwaway = load_module("throwaway_rdl11", THROWAWAY)
        self.admin = admin_url_from_env()
        self.world = self.throwaway.World(self.admin, "drill").create()
        self.addCleanup(self.world.close)

    def fill(self, rows):
        sql = "ALTER TABLE events DISABLE TRIGGER USER; TRUNCATE events RESTART IDENTITY CASCADE"
        if rows:
            values = ", ".join(f"('e{i}', '{t}', '{a}', '{json.dumps({'effect': e[0]} if e else {})}'::jsonb, now())" for i, (t, a, *e) in enumerate(rows))
            sql += f"; INSERT INTO events (event_id, event_type, aggregate_id, payload, server_ts) VALUES {values}"
        rc, _, err = self.throwaway.psql(self.admin, self.world.name, sql)
        self.assertEqual(0, rc, err)

    def test_RDL11_p1s_older_copy_ends_at_the_first_head_after_the_first_enrolment(self):
        # seq 1 is the head the runbook signs before any agent enrols; 2 the enrolment; 3 the first head over it; 4 and 5 later rows.
        self.fill([(self.H, "l"), (self.E, "a"), (self.H, "l"), (self.P, "p"), (self.H, "l")])
        rc, _, err = self.throwaway.psql(self.admin, self.world.name, self.drill.older_cut_sql("", ""))
        self.assertEqual(0, rc, err)
        self.assertEqual("1,2,3", self.throwaway.psql(self.admin, self.world.name, "SELECT string_agg(seq::text, ',' ORDER BY seq) FROM events")[1])
        self.assertIn("older_cut_sql", inspect_source(self.drill.repair_rows))

    def rows_over(self, rows):
        """damage_rows and repair_rows over a log of `rows`, with every copy refused: a row whose precondition holds gets as far as asking for its copy, and no row can PASS."""
        import types
        self.fill(rows)
        real = self.drill.psql
        self.drill.psql = lambda admin, db, sql: real(admin, db, sql) if db == self.world.name else (1, "", "stubbed: no copy")
        self.drill.make_copy = lambda admin, template, sql=None: ("curia_drill_stub", "stubbed: no copy")
        report = self.drill.Report()
        args = types.SimpleNamespace(operator_cmd="op", npgsql_base="Host=x", log_keys_file="k", operator_acts_key_file="k", forum_cmd="f", testis_bin="t", model_dir="m", head_file="h")
        try:
            self.drill.damage_rows(report, self.admin, self.world.name, args, tempfile.gettempdir())
            self.drill.repair_rows(report, self.admin, self.world.name, args, tempfile.gettempdir(), None)
        finally:
            self.drill.psql = real
        return report.rows

    def test_RDL12_a_row_whose_precondition_fails_is_not_checked_says_what_the_log_lacks_and_a_row_that_has_it_runs(self):
        for row, (missing, present) in sorted(self.CASES.items()):
            with self.subTest(row=row, arm="missing"):
                status, reason = self.rows_over(missing)[row]
                self.assertEqual(self.drill.NOT_CHECKED, status, reason)
                self.assertTrue(reason.startswith("this log holds no "), reason)
            with self.subTest(row=row, arm="present"):
                status, reason = self.rows_over(present)[row]
                self.assertNotEqual(self.drill.PASS, status, reason)
                self.assertFalse(reason.startswith("this log holds no "), reason)

    def test_RDL12c_a_suspension_leaves_an_obligation_only_while_it_is_in_force(self):
        s = "agent.suspension-applied"
        held, lifted = (s, "b", "suspend"), [(s, "b", "suspend"), (s, "b", "lift")]
        for row in ("P5", "P6", "P7", "P8"):
            first = [(self.E, "a"), (self.K, "k")]
            with self.subTest(row=row, arm="in force"):
                self.assertFalse(self.rows_over(first + [held])[row][1].startswith("this log holds no "))
            with self.subTest(row=row, arm="lifted"):
                self.assertTrue(self.rows_over(first + lifted)[row][1].startswith("this log holds no "))
            with self.subTest(row=row, arm="suspended again"):
                self.assertFalse(self.rows_over(first + lifted + [held])[row][1].startswith("this log holds no "))

    def test_RDL12b_k4_damages_derived_state_only_and_runs_on_a_log_with_no_enrolment(self):
        status, reason = self.rows_over([(self.H, "l")])["K4"]
        self.assertFalse(reason.startswith("this log holds no "), reason)
        self.assertNotEqual(self.drill.PASS, status)


class ASocketAdminUrl(unittest.TestCase):
    """RDL17 (the VM rehearsal of 2026-12-24): an admin URL with no host, the only kind the stock Debian postgres account can use."""

    def setUp(self):
        self.drill = load_module("drill_rdl17", DRILL)
        self.throwaway = self.drill.throwaway

    def test_RDL17a_url_for_keeps_the_empty_host(self):
        for admin, want in (("postgresql:///postgres", "postgresql:///db"),
                            ("postgresql:///postgres?host=/var/run/postgresql", "postgresql:///db?host=/var/run/postgresql"),
                            ("postgresql://postgres@/postgres", "postgresql://postgres@/db"),
                            ("postgresql://u@localhost:5433/postgres?sslmode=disable", "postgresql://u@localhost:5433/db?sslmode=disable")):
            self.assertEqual(want, self.throwaway.url_for(admin, "db"), admin)

    def connections(self, admin, shown=(0, "/run/pg, /tmp", "")):
        """(the owner connection, the throwaway role's base) for an admin URL, with psql answering `shown` to SHOW unix_socket_directories."""
        asked = []

        def psql(url, database, sql, **_):
            asked.append(sql)
            return shown

        with mock.patch.object(self.throwaway, "psql", psql):
            world = self.throwaway.World(admin, "drill", name="curia_drill_x")
            return self.drill.owner_connection(admin, "curia_drill_x"), world.npgsql_base(), asked

    def test_RDL17b_with_no_host_the_servers_own_socket_directory_is_used(self):
        owner, base, asked = self.connections("postgresql://postgres@/postgres")
        self.assertEqual("Host=/run/pg;Port=5432;Username=postgres;Database=curia_drill_x", owner)
        self.assertTrue(base.startswith("Host=/run/pg;Port=5432;Username=curia_drill_x_r;"), base)
        self.assertEqual({"SHOW unix_socket_directories"}, set(asked))

    def test_RDL17c_with_no_host_the_urls_host_parameter_is_used_and_nothing_is_asked(self):
        owner, base, asked = self.connections("postgresql:///postgres?host=/var/run/postgresql&port=5433&user=postgres")
        self.assertEqual("Host=/var/run/postgresql;Port=5433;Username=postgres;Database=curia_drill_x", owner)
        self.assertTrue(base.startswith("Host=/var/run/postgresql;Port=5433;"), base)
        self.assertEqual([], asked)

    def test_RDL17d_a_named_host_is_unchanged_and_an_unreadable_socket_setting_leaves_localhost(self):
        owner, _, asked = self.connections("postgresql://u:p%40@127.0.0.1:5433/postgres")
        self.assertEqual("Host=127.0.0.1;Port=5433;Username=u;Password=p@;Database=curia_drill_x", owner)
        self.assertEqual([], asked)
        owner, _, _ = self.connections("postgresql://u@/postgres", shown=(1, "", "permission denied"))
        self.assertTrue(owner.startswith("Host=localhost;"), owner)


class TheDrillKnowsEveryActType(unittest.TestCase):
    """RDL18: the act types the drill counts are the ones the Forum's fold decides, so a new kind turns this red."""

    def test_RDL18_act_types_are_the_folds_kinds(self):
        def source(*parts):
            with open(os.path.join(REPO, "src", "Curia.Application", *parts), encoding="utf-8") as f:
                return f.read()

        fold = source("Credentials", "OperatorActFold.cs")
        kinds = [k.strip() for k in re.search(r"Kind\[\] Kinds = \[([^\]]+)\];", fold).group(1).split(",")]
        projections = os.path.join(REPO, "src", "Curia.Application", "Projections")
        constants = {}
        for name in os.listdir(projections):
            if name.endswith(".cs"):
                for const, value in re.findall(r'const string (\w+Type) = "([^"]+)"', source("Projections", name)):
                    constants[const] = value
        decided = {constants[re.search(rf"Kind {k} = new\(\s*\w+\.(\w+Type),", fold).group(1)] for k in kinds}
        self.assertEqual(decided, set(load_module("drill_rdl18", DRILL).ACT_TYPES))


class DrillReissueAssertions(unittest.TestCase):
    """RDL13 and RDL14: P4 reads the audit with the repair's file, and P7 does not expect a moot obligation to be superseded."""

    def run_row(self, row, mode, obligations, printed, audit_with_file=0, superseded_lines=0, r10_with="PASS", suspension_rows=0, suspension_lines=0):
        import types
        drill = load_module("drill_rdl13_%s_%s_%s_%s" % (row, audit_with_file, superseded_lines, r10_with), DRILL)
        d = tempfile.mkdtemp()
        key = os.path.join(d, "key.pem")
        open(key, "w").write("x")

        def run_repair(args, copies, target, out):
            os.makedirs(out, exist_ok=True)
            json.dump({"obligations": obligations}, open(os.path.join(out, "obligations.json"), "w"))
            open(os.path.join(out, "reissue-operator.txt"), "w").write("\n".join(printed) + "\n")
            open(os.path.join(out, "agent-actions.txt"), "w").close()
            return types.SimpleNamespace(returncode=9, stdout="", stderr="")

        def run(argv, **_):
            if "--obligations" in argv:
                text = "superseded  log_index=1\n" * superseded_lines + "superseded  log_index=2  type=agent.suspension-applied  aggregate=a  by the suspension state\n" * suspension_lines
                return types.SimpleNamespace(returncode=audit_with_file, stdout=text, stderr="")
            if argv[-1] == "lifecycle-audit":
                return types.SimpleNamespace(returncode=7, stdout="skipped  log_index=1  type=moderation.applied  aggregate=x\n", stderr="")
            return types.SimpleNamespace(returncode=0, stdout="", stderr="")

        verbs, rows18 = [], []

        def run_obligations(args, target, path, abandoned=()):
            verbs.append(1)
            return types.SimpleNamespace(returncode=7 if mode != "moot" and len(verbs) == 1 else 0, stdout="", stderr="")

        def r18(*_):
            rows18.append(1)
            return ("FAIL" if mode != "moot" and len(rows18) == 1 else "PASS"), "x"

        drill.subprocess = types.SimpleNamespace(run=run)
        drill.run_repair, drill.run_obligations, drill.r18 = run_repair, run_obligations, r18
        drill.r10 = lambda args, readiness, target, files: ((r10_with if files else "FAIL"), "x")
        answers = {drill.MODERATED_WITHOUT_ROOT_SQL: "P1", drill.SUSPENSION_ROWS_SQL: str(suspension_rows)}
        drill.psql = lambda admin, db, sql: (0, answers.get(sql, "t"), "")
        report = drill.Report()
        args = types.SimpleNamespace(operator_cmd="op", npgsql_base="Host=x", log_keys_file="k", operator_acts_key_file=key)
        drill.reissue_row(report, row, lambda off, on: "x", mode, "postgresql://127.0.0.1/postgres", "restored", args, d, types.SimpleNamespace(WARNING="warning: "), lambda sql=None: ("curia_drill_stub", None), "", "")
        return report.rows[row]

    MOOT = [{"type": "moderation.applied", "subject": "P1", "moot": True}]

    def test_RDL13_p4_fails_when_the_audit_with_the_repairs_file_exits_7_or_r10_does_not_pass(self):
        self.assertEqual("PASS", self.run_row("P4", "moot", self.MOOT, [])[0], self.run_row("P4", "moot", self.MOOT, [])[1])
        self.assertEqual("FAIL", self.run_row("P4", "moot", self.MOOT, [], audit_with_file=7)[0])
        self.assertEqual("FAIL", self.run_row("P4", "moot", self.MOOT, [], r10_with="FAIL")[0])

    def test_RDL14_p7_expects_one_superseded_line_per_act_that_is_not_moot(self):
        obligations = [{"type": "moderation.applied", "subject": "P1", "moot": True}, {"type": "moderation.applied", "subject": "P2", "moot": False}]
        printed = ["curia-operator publish-operator-key --by drill", "curia-operator moderate --post P2 --by drill"]
        status, reason = self.run_row("P7", "superseded", obligations, printed, superseded_lines=1)
        self.assertEqual("PASS", status, reason)
        self.assertEqual("FAIL", self.run_row("P7", "superseded", obligations, printed, superseded_lines=2)[0])

    def test_RDL14b_p7_counts_the_suspension_rows_of_the_log_apart_from_the_acts(self):
        obligations = [{"type": "moderation.applied", "subject": "P2", "moot": False}, {"type": "agent.suspension-applied", "subject": "a", "moot": False}]
        printed = ["curia-operator publish-operator-key --by drill", "curia-operator moderate --post P2 --by drill"]

        def p7(acts, lines, rows=2):
            return self.run_row("P7", "superseded", obligations, printed, superseded_lines=acts, suspension_lines=lines, suspension_rows=rows)

        status, reason = p7(1, 2)
        self.assertEqual("PASS", status, reason)
        self.assertEqual("FAIL", p7(1, 1)[0], "a suspension or lift row the audit does not explain")
        self.assertEqual("FAIL", p7(0, 3)[0], "a suspension line does not stand in for an act")
        self.assertEqual("FAIL", p7(2, 2)[0])


class DrillOnASmallLog(unittest.TestCase):
    """RDL15 and RDL16 (errata G161): P2 on a log that holds an enrolment and no act, and the live world's post ids."""

    def p2(self, obligations, verb_exit, r18_status):
        import types
        drill = load_module("drill_rdl15_%s_%s" % (verb_exit, len(obligations)), DRILL)

        def run_repair(args, copies, target, out):
            os.makedirs(out, exist_ok=True)
            json.dump({"obligations": obligations}, open(os.path.join(out, "obligations.json"), "w"))
            return types.SimpleNamespace(returncode=9, stdout="content lost, position proven", stderr="")

        drill.run_repair = run_repair
        drill.run_obligations = lambda *_: types.SimpleNamespace(returncode=verb_exit)
        drill.r18 = lambda *_: (r18_status, "x")
        report = drill.Report()
        drill.p2_row(report, "postgresql://127.0.0.1/postgres", types.SimpleNamespace(), tempfile.mkdtemp(), None, lambda sql=None: ("curia_drill_stub", None), "", "")
        return report.rows["P2"]

    AGENT = [{"ordinal": 1, "type": "agent.enrolled", "subject": "urn:a"}]

    def test_RDL15_p2_expects_exit_9_and_a_passing_r18_where_only_an_agent_owes(self):
        status, reason = self.p2(self.AGENT, 9, "PASS")
        self.assertEqual("PASS", status, reason)
        self.assertEqual("FAIL", self.p2(self.AGENT, 7, "FAIL")[0])
        act = self.AGENT + [{"ordinal": 2, "type": "moderation.applied", "subject": "p"}]
        self.assertEqual("PASS", self.p2(act, 7, "FAIL")[0])
        self.assertEqual("FAIL", self.p2(act, 9, "PASS")[0])
        waiting = self.AGENT + [{"ordinal": 2, "type": "agent.owner-attested", "subject": "urn:a", "after": 1}]
        self.assertEqual("PASS", self.p2(waiting, 9, "PASS")[0], "an act waiting on the agent is the agent's to unblock")
        self.assertEqual("PASS", self.p2([{"ordinal": 1, "type": "moderation.applied", "subject": "p", "moot": True}], 0, "PASS")[0])

    def test_RDL16_the_live_world_reads_each_post_id_once_however_often_a_receipt_prints_it(self):
        live = load_module("live_rdl16", LIVE)
        a, b = "01" + "A" * 24, "01" + "B" * 24
        self.assertEqual([a, b], live.post_ids([f"posted {a}\nread: curia read '{a}'", f"posted {b} {b}"]))


FAULT = os.path.join(os.path.dirname(HERE), "fault-harness", "fault.sh")


class FaultHarnessHonesty(unittest.TestCase):
    """FH1 to FH3 (F-B1): `fault.sh status` says "original" only when the role's writes succeed, and `insert-off` heals into the columns the schema has. Each runs on a database with every db/*.sql applied."""

    @classmethod
    def setUpClass(cls):
        import urllib.parse
        cls.throwaway = load_module("throwaway_fh", THROWAWAY)
        cls.admin = admin_url_from_env()
        if shutil.which("psql") is None:
            raise AssertionError("psql was not found on PATH: the harness probes need it (they fail, never skip)")
        cls.world = cls.throwaway.World(cls.admin, "drill").create()
        cls.state = tempfile.mkdtemp()
        u = urllib.parse.urlparse(cls.admin)
        cls.env = dict(os.environ, FH_DB=cls.world.name, FH_ROLE=cls.world.role, FH_DIR=os.path.join(cls.state, "fh"), PGHOST=u.hostname or "localhost", PGPORT=str(u.port or 5432), PGDATABASE="postgres")
        if u.username:
            cls.env["PGUSER"] = u.username
        if u.password:
            cls.env["PGPASSWORD"] = u.password

    @classmethod
    def tearDownClass(cls):
        cls.world.close()
        shutil.rmtree(cls.state, ignore_errors=True)

    def fault(self, *args):
        run = subprocess.run(["bash", FAULT, *args], capture_output=True, text=True, env=self.env, timeout=120, check=False)
        return run.returncode, run.stdout + run.stderr

    def sql(self, text):
        rc, out, err = self.throwaway.psql(self.admin, self.world.name, text)
        self.assertEqual(0, rc, err)
        return out

    def heal(self):
        self.assertEqual(0, self.fault("all-off")[0])

    def role_appends(self):
        """The role's own append of a full row (every column but seq), rolled back; the answer is whether the database allowed it."""
        cols = self.sql("select column_name from information_schema.columns where table_name = 'events' and column_name <> 'seq' order by ordinal_position").split("\n")
        value = {"payload": "'{}'::jsonb", "server_ts": "now()", "event_id": "'x'", "event_type": "'x'", "aggregate_id": "'x'"}
        rc, _, err = self.throwaway.psql(self.admin, self.world.name, f'begin; set local role "{self.world.role}"; insert into events ({", ".join(cols)}) values ({", ".join(value.get(c, "null") for c in cols)}); rollback')
        return rc == 0, err

    def test_FH1_after_insert_on_and_insert_off_status_is_original_and_the_role_really_appends(self):
        self.heal()
        self.assertEqual(0, self.fault("insert-on")[0])
        self.assertFalse(self.role_appends()[0], "insert-on must stop the role's writes")
        self.assertEqual(0, self.fault("insert-off")[0])
        rc, said = self.fault("status")
        self.assertEqual(0, rc, said)
        appended, err = self.role_appends()
        self.assertTrue(appended, "status says original: every write must work. " + err)

    def test_FH2_a_database_whose_writes_fail_is_never_called_original(self):
        """The F-B1 state: INSERT held on every column but one of the schema's (what a grant list from before db/0011 leaves)."""
        self.heal()
        self.sql("revoke insert on events from " + self.world.role + "; grant insert (event_id, event_type, aggregate_id, actor_id, payload, server_ts, leaf_hash, signal_target) on events to " + self.world.role)
        self.assertFalse(self.role_appends()[0], "the fixture: a write by the role fails")
        rc, said = self.fault("status")
        self.assertNotEqual(0, rc, said)
        self.assertIn("FAULT OPEN", said)
        self.assertNotIn("original:", said)
        self.heal()
        self.assertEqual(0, self.fault("status")[0])

    def test_FH3_a_role_holding_every_column_grant_that_cannot_write_reads_open_by_the_probe_alone(self):
        """The probe is the proof, not the grant reads: a role denied USAGE on the schema holds every column privilege and cannot write."""
        self.heal()
        self.sql("revoke usage on schema public from public, " + self.world.role)
        try:
            rc, said = self.fault("status")
            self.assertNotEqual(0, rc, said)
            self.assertIn("write-probe", said)
        finally:
            self.sql("grant usage on schema public to public, " + self.world.role)
        self.assertEqual(0, self.fault("status")[0])



if __name__ == "__main__":
    unittest.main()
