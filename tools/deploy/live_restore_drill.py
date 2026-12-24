#!/usr/bin/env python3
"""The live legs of the restore drill (errata G106, plan Task 4, LRS1 to LRS4): a developer gate that needs a built Forum, `curia`, `curia-operator`, `curia-testis`, the embedding model and a Postgres with pg_dump.

    python3 -I tools/deploy/live_restore_drill.py --admin-url postgresql://localhost:5432/postgres --model-dir DIR [--identities 6] [--arms lrs1,lrs2,lrs3,lrs4]

It builds a populated throwaway world (curia_drill_*, loopback only), takes an OLDER dump, keeps a head, grows the log and signs a newer head, then runs backup-drill.py over it:
  LRS1  the whole table PASS (every row, with the Forum and the model), exit 0
  LRS2  each migration's objects removed from the source in turn (db/0007, 0009, 0010, 0011) and the Forum's refusal quoted
  LRS3  L1 and L2 with the words the clients print
  LRS5  a kept head whose signature was altered must read F2 FAIL (the row reads the signature, not the file's presence)
  LRS6  P1 to P8 (the repair rows) all PASS with the announced key and the operator-acts key, and all NOT CHECKED, the arm reading NOT AS EXPECTED, with the announced key withheld
  LRS7  P3 with the copy of agent_keys and flag_details withheld (the report's second step): the printed moderate must refuse and the row must read FAIL
  LRS4  the lossless control: the newer dump as the "older" one must read as the control NOT detecting a loss (the negative arm), and an older kept head against the full log is a proof of an extension
Exits 0 only if every arm read as expected. Every database it makes is dropped on exit and on a signal.
"""
import argparse
import importlib.util
import json
import os
import random
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import throwaway  # noqa: E402

DRILL = os.path.join(HERE, "backup-drill.py")
PROWS = ("P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8")


def post_ids(outs):
    """The post ids a client's outputs name, each once, in the order first printed: a receipt prints its post's id more than once, and a repeated target is refused as already flagged."""
    return list(dict.fromkeys(re.findall(r"01[0-9A-Z]{24}", " ".join(outs))))


def build(admin, model_dir, workdir, identities, binaries, port):
    """A populated world: identities, flags, three moderation records, an owner attestation, two suspensions (one lifted) and signed heads. Returns a dict of what the arms need."""
    world = throwaway.World(admin, "drill").create()
    keys = {n: throwaway.gen_ec_key(os.path.join(workdir, f"{n}.pem")) for n in ("issuer", "log", "operator")}
    forum = throwaway.start_forum(world, port, keys["issuer"], model_dir, log_path=os.path.join(workdir, "build-forum.log"))
    base = f"http://127.0.0.1:{port}"
    if not throwaway.wait_ready(port, forum):
        raise RuntimeError("the build Forum did not start: see build-forum.log")
    rng, home = random.Random(7), os.path.join(workdir, "home")

    def grow(first, count):
        posts = []
        for i in range(first, first + count):
            agent, outs, err = throwaway.seed_identity(binaries, home, base, i, rng)
            if err:
                raise RuntimeError(f"seeding {agent}: {err}")
            posts.extend(post_ids(outs))
        return posts

    def sign():
        run = throwaway.operator(world, ["sign-head", "--by", "drill"], binaries, "CURIA_LOG_SIGNING_KEY_PEM", keys["log"])
        if run.returncode != 0:
            raise RuntimeError("sign-head: " + (run.stderr or run.stdout)[:200])

    def head_json(path):
        status, body = throwaway.get(base + "/v1/log/head")
        with open(path, "wb") as f:
            f.write(body)
        return json.loads(body)

    half = max(identities // 2, 2)
    posts = grow(0, half)
    # three flags and moderation records, as a real corpus holds them (F-B3: P4 assumed one): the first is the one P4 loses the post of, the others are owed; the earliest post stays unflagged, for P3 to lose
    targets = posts[1:4]
    flagged = [throwaway.cli(binaries, home, ["flag", post, "--agent", f"c{half - 1}", "--kind", "spam", "--rationale", "a throwaway flag for the drill"], base) for post in targets]

    def act(args):
        run = throwaway.operator(world, args, binaries, "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", keys["operator"])
        if run.returncode != 0:
            raise RuntimeError(f"{args[0]}: " + (run.stderr or run.stdout)[:200])

    # A world that lacks an act is not this world: the repair rows would read NOT CHECKED, so a refused step stops the build and is said.
    refused = [f.stderr.strip()[:200] for f in flagged if f.returncode != 0]
    if refused:
        raise RuntimeError("flag: " + refused[0])
    act(["publish-operator-key", "--by", "drill"])
    for post in targets:
        act(["moderate", "--post", post, "--category", "spam", "--effect", "dismiss", "--reason", "the drill's record", "--by", "drill"])
    act(["attest-owner", "--agent", "urn:curia:agent:c1", "--owner", "drill.example", "--by", "drill", "--reason", "the drill's attestation"])
    # a suspension that was lifted, which no repair owes, and one left in force, which it does
    act(["suspend", "--agent", "urn:curia:agent:c1", "--reason", "anomaly", "--by", "drill"])
    act(["lift-suspension", "--agent", "urn:curia:agent:c1", "--reason", "review-complete", "--by", "drill"])
    act(["suspend", "--agent", "urn:curia:agent:c2", "--reason", "anomaly", "--by", "drill"])
    sign()
    older = os.path.join(workdir, "older.dump")
    subprocess.run(["pg_dump", "-Fc", "--no-owner", "-f", older, throwaway.url_for(admin, world.name)], check=True)
    older_head = head_json(os.path.join(workdir, "older-head.json"))
    grow(half, identities - half)
    sign()
    kept = os.path.join(workdir, "kept-head.json")
    kept_head = head_json(kept)
    grow(identities, 2)
    sign()
    newer = os.path.join(workdir, "newer.dump")
    subprocess.run(["pg_dump", "-Fc", "--no-owner", "-f", newer, throwaway.url_for(admin, world.name)], check=True)
    status, jwks = throwaway.get(base + "/v1/log/jwks")
    if status != 200:
        raise RuntimeError(f"GET /v1/log/jwks answered {status}")
    announced = os.path.join(workdir, "announced-log-keys.json")
    with open(announced, "wb") as f:
        f.write(jwks)
    throwaway.kill(forum)
    return {"announced": announced, "world": world, "keys": keys, "older": older, "newer": newer, "kept": kept, "older_size": older_head["head"]["tree_size"], "kept_size": kept_head["head"]["tree_size"]}


ROW_RE = re.compile(r"^([DFLKP]\d+)\s+(PASS|FAIL|NOT CHECKED)\s+(.*)$")


def drill_argv(admin, built, binaries, model_dir, source_db=None, extra=()):
    world = built["world"]
    argv = [sys.executable, "-I", DRILL, "--admin-url", admin, "--source-db", source_db or world.name, "--app-role", world.role, "--operator-cmd", binaries["operator"],
            "--npgsql-base", world.npgsql_base(), "--forum-cmd", binaries["forum"], "--testis-bin", binaries["testis"], "--model-dir", model_dir, "--head-file", built["kept"],
            "--older-dump", built["older"], "--cli-cmd", binaries["cli"], "--log-key-file", built["keys"]["log"], "--operator-acts-key-file", built["keys"]["operator"]]
    if built.get("announced"):
        argv += ["--log-keys-file", built["announced"]]
    return argv + list(extra)


def lrs6_verdict(rows):
    """LRS6 is as expected only when P1 to P8 are all PASS: a NOT CHECKED or a missing row is not a pass."""
    return all(rows.get(k, ("", ""))[0] == "PASS" for k in PROWS)


def check_ids():
    """The drill's own table of check ids (backup-drill.py's CHECKS), so a row added there is expected here."""
    spec = importlib.util.spec_from_file_location("backup_drill_ids", DRILL)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return list(module.CHECK_IDS)


def drill(admin, built, binaries, model_dir, source_db=None, extra=()):
    argv = drill_argv(admin, built, binaries, model_dir, source_db, extra)
    run = subprocess.run(argv, capture_output=True, text=True, timeout=3600, check=False)
    rows = {}
    for line in run.stdout.splitlines():
        m = ROW_RE.match(line)
        if m:
            rows[m.group(1)] = (m.group(2), m.group(3))
    return run.returncode, rows, run.stdout


def main(argv):
    p = argparse.ArgumentParser()
    p.add_argument("--admin-url", required=True)
    p.add_argument("--model-dir", required=True)
    p.add_argument("--identities", type=int, default=6)
    p.add_argument("--arms", default="lrs1,lrs2,lrs3,lrs4,lrs5,lrs6,lrs7")
    p.add_argument("--port", type=int, default=5391)
    p.add_argument("--out", help="a directory to keep each arm's raw output in")
    args = p.parse_args(argv)
    throwaway.install_signal_cleanup()
    binaries = throwaway.default_binaries()
    workdir = tempfile.mkdtemp(prefix="curia-lrs-")
    arms = set(args.arms.split(","))
    verdicts = []

    def record(name, ok, detail, raw):
        verdicts.append((name, ok))
        print(f"{name} {'as expected' if ok else 'NOT AS EXPECTED'}: {detail}")
        if args.out:
            os.makedirs(args.out, exist_ok=True)
            with open(os.path.join(args.out, name + ".txt"), "w", encoding="utf-8") as f:
                f.write(raw)

    try:
        built = build(args.admin_url, args.model_dir, workdir, args.identities, binaries, args.port)
        print(f"world {built['world'].name}: older dump at head {built['older_size']}, kept head {built['kept_size']}")
        world = built["world"]
        if "lrs1" in arms:
            code, rows, raw = drill(args.admin_url, built, binaries, args.model_dir)
            bad = {k: v for k, v in rows.items() if v[0] != "PASS"}
            record("LRS1", code == 0 and sorted(rows) == sorted(check_ids()) and not bad, f"exit {code}, {len(rows)} of {len(check_ids())} rows, not PASS: {bad}", raw)
        if "lrs6" in arms:
            code, rows, raw = drill(args.admin_url, built, binaries, args.model_dir)
            record("LRS6", code == 0 and lrs6_verdict(rows), f"exit {code}; " + "; ".join(f"{k} {rows.get(k, ('MISSING', ''))[0]}: {rows.get(k, ('', ''))[1][:140]}" for k in PROWS), raw)
            code, rows, raw = drill(args.admin_url, dict(built, announced=None), binaries, args.model_dir)
            record("LRS6-withheld", not lrs6_verdict(rows) and all(rows.get(k, ("", ""))[0] == "NOT CHECKED" for k in PROWS), f"announced key withheld: P rows {[rows.get(k, ('MISSING',))[0] for k in PROWS]} exit {code}", raw)
        if "lrs7" in arms:
            code, rows, raw = drill(args.admin_url, built, binaries, args.model_dir, extra=["--p3-no-operational-copy"])
            word = rows.get("P3", ("", ""))
            record("LRS7-p3-without-the-copy", word[0] == "FAIL" and "printed command failed" in word[1] and rows.get("P1", ("", ""))[0] == "PASS" and rows.get("P2", ("", ""))[0] == "PASS", f"the operational-table copy withheld: P3 {word[0]}: {word[1][:200]}", raw)
        if "lrs2" in arms:
            for n, sql in ((7, "ALTER TABLE events DROP COLUMN leaf_hash CASCADE"), (9, "DROP INDEX events_post_parent"), (10, "DROP TABLE acta_nodes"), (11, "DROP TABLE agent_posture")):
                copy = f"{world.name}_m{n}"
                throwaway.clone(args.admin_url, world.name, copy)
                try:
                    throwaway.psql(args.admin_url, copy, sql)
                    code, rows, raw = drill(args.admin_url, built, binaries, args.model_dir, source_db=copy, extra=["--no-snapshot"])
                    red = sorted(k for k, v in rows.items() if v[0] == "FAIL")
                    record(f"LRS2-db{n:04d}", code == 1 and bool(red), f"exit {code}, FAIL rows {red}; F1: {rows.get('F1', ('', ''))[1][:160]}", raw)
                finally:
                    throwaway.drop_database(args.admin_url, copy)
        if "lrs3" in arms:
            code, rows, raw = drill(args.admin_url, built, binaries, args.model_dir)
            l = {k: rows.get(k, ("?", ""))[0] for k in ("L0", "L1", "L2")}
            record("LRS3", all(v == "PASS" for v in l.values()), f"L rows {l}: L1 {rows.get('L1', ('', ''))[1][:120]} | L2 {rows.get('L2', ('', ''))[1][:160]}", raw)
        if "lrs4" in arms:
            negative = dict(built, older=built["newer"])
            code, rows, raw = drill(args.admin_url, negative, binaries, args.model_dir, extra=["--l0-off"])
            record("LRS4-negative", rows.get("L1", ("", ""))[0] == "FAIL" and rows.get("L2", ("", ""))[0] == "FAIL", f"L1 {rows.get('L1')} L2 {rows.get('L2')}", raw)
            code, rows, raw = drill(args.admin_url, negative, binaries, args.model_dir)
            record("LRS4-vacuous", rows.get("L0", ("", ""))[0] == "NOT CHECKED" and code == 8, f"L0 {rows.get('L0')} exit {code}", raw)
        if "lrs5" in arms:
            doc = json.load(open(built["kept"]))
            sig = doc["signature"]
            mid = len(sig) - 12  # a character in the middle: still base64url, so the signature parses and only a verification can refuse it
            doc["signature"] = sig[:mid] + ("A" if sig[mid] != "A" else "B") + sig[mid + 1:]
            forged = os.path.join(workdir, "kept-head-forged.json")
            json.dump(doc, open(forged, "w"))
            code, rows, raw = drill(args.admin_url, dict(built, kept=forged), binaries, args.model_dir)
            record("LRS5", rows.get("F2", ("", ""))[0] == "FAIL" and rows.get("F1", ("", ""))[0] == "PASS", f"F2 {rows.get('F2')}", raw)
    finally:
        throwaway._cleanup()
        shutil.rmtree(workdir, ignore_errors=True)
    return 0 if verdicts and all(ok for _, ok in verdicts) else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
