#!/usr/bin/env python3
"""The live legs of the restore drill (errata G106, plan Task 4, LRS1 to LRS4): a developer gate that needs a built Forum, `curia`, `curia-operator`, `curia-testis`, the embedding model and a Postgres with pg_dump.

    python3 -I tools/deploy/live_restore_drill.py --admin-url postgresql://localhost:5432/postgres --model-dir DIR [--identities 6] [--arms lrs1,lrs2,lrs3,lrs4]

It builds a populated throwaway world (curia_drill_*, loopback only), takes an OLDER dump, keeps a head, grows the log and signs a newer head, then runs backup-drill.py over it:
  LRS1  the whole table PASS (every row, with the Forum and the model), exit 0
  LRS2  each migration's objects removed from the source in turn (db/0007, 0009, 0010, 0011) and the Forum's refusal quoted
  LRS3  L1 and L2 with the words the clients print
  LRS5  a kept head whose signature was altered must read F2 FAIL (the row reads the signature, not the file's presence)
  LRS4  the lossless control: the newer dump as the "older" one must read as the control NOT detecting a loss (the negative arm), and an older kept head against the full log is a proof of an extension
Exits 0 only if every arm read as expected. Every database it makes is dropped on exit and on a signal.
"""
import argparse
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


def build(admin, model_dir, workdir, identities, binaries, port):
    """A populated world: identities, a flag, one moderation record and signed heads. Returns a dict of what the arms need."""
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
            posts.extend(re.findall(r"01[0-9A-Z]{24}", " ".join(outs)))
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
    # one flag and one moderation record, so flag_details, the moderation key column and the operator-acts key all hold rows
    flagged = throwaway.cli(binaries, home, ["flag", posts[0], "--agent", "c1", "--kind", "spam", "--rationale", "a throwaway flag for the drill"], base)
    op = throwaway.operator(world, ["publish-operator-key", "--by", "drill"], binaries, "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", keys["operator"])
    if op.returncode == 0 and flagged.returncode == 0:
        throwaway.operator(world, ["moderate", "--post", posts[0], "--category", "spam", "--effect", "dismiss", "--reason", "the drill's record", "--by", "drill"], binaries, "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM", keys["operator"])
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
    throwaway.kill(forum)
    return {"world": world, "keys": keys, "older": older, "newer": newer, "kept": kept, "older_size": older_head["head"]["tree_size"], "kept_size": kept_head["head"]["tree_size"]}


def drill(admin, built, binaries, model_dir, source_db=None, extra=()):
    world = built["world"]
    argv = [sys.executable, "-I", DRILL, "--admin-url", admin, "--source-db", source_db or world.name, "--app-role", world.role, "--operator-cmd", binaries["operator"],
            "--npgsql-base", world.npgsql_base(), "--forum-cmd", binaries["forum"], "--testis-bin", binaries["testis"], "--model-dir", model_dir, "--head-file", built["kept"],
            "--older-dump", built["older"], "--cli-cmd", binaries["cli"], "--log-key-file", built["keys"]["log"]] + list(extra)
    run = subprocess.run(argv, capture_output=True, text=True, timeout=3600, check=False)
    rows = {}
    for line in run.stdout.splitlines():
        m = re.match(r"^(D\d+|F\d|L\d)\s+(PASS|FAIL|NOT CHECKED)\s+(.*)$", line)
        if m:
            rows[m.group(1)] = (m.group(2), m.group(3))
    return run.returncode, rows, run.stdout


def main(argv):
    p = argparse.ArgumentParser()
    p.add_argument("--admin-url", required=True)
    p.add_argument("--model-dir", required=True)
    p.add_argument("--identities", type=int, default=6)
    p.add_argument("--arms", default="lrs1,lrs2,lrs3,lrs4,lrs5")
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
            record("LRS1", code == 0 and len(rows) == 18 and not bad, f"exit {code}, {len(rows)} rows, not PASS: {bad}", raw)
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
