#!/usr/bin/env python3
"""The live scene of errata G163: a developer gate that needs a built Forum, `curia`, `curia-operator`, the embedding model and a loopback Postgres with pgvector.

    python3 -I tools/deploy/live_suspension.py --admin-url postgresql://localhost:5432/postgres --model-dir DIR [--out DIR]

Two agents on a real Forum. One is suspended while its access token is still valid: its next write and its inbox are refused, reading still works, the lift lets it write again. Then it is suspended once more after
the last signed head, the log is repaired from that copy into an empty database (so the suspension is lost), the line the report prints is run as printed, and restore-obligations and readiness R18 go from open to done.
Exits 0 only if every step read as expected. Every database it makes is dropped on exit and on a signal.
"""
import argparse
import getpass
import os
import random
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import throwaway  # noqa: E402

ACTS = "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"
LOG = "CURIA_LOG_SIGNING_KEY_PEM"


def main(argv):
    p = argparse.ArgumentParser(description="The live scene of a suspension (errata G163).")
    p.add_argument("--admin-url", required=True)
    p.add_argument("--model-dir", required=True)
    p.add_argument("--port", type=int, default=5393)
    p.add_argument("--out", help="a directory to keep every step's output in")
    args = p.parse_args(argv)
    throwaway.install_signal_cleanup()
    binaries = throwaway.default_binaries()
    workdir = tempfile.mkdtemp(prefix="curia-susp-")
    verdicts = []
    step = 0

    def say(run):
        return f"exit {run.returncode}\n{run.stdout}{run.stderr}"

    def expect(name, run, exit_code, *contains):
        nonlocal step
        step += 1
        ok = run.returncode == exit_code and all(c in run.stdout + run.stderr for c in contains)
        verdicts.append(ok)
        print(f"{step:02d} {name}: {'as expected' if ok else 'NOT AS EXPECTED'} (exit {run.returncode})")
        if not ok:
            print(say(run))
        if args.out:
            os.makedirs(args.out, exist_ok=True)
            with open(os.path.join(args.out, f"{step:02d}-{name}.txt"), "w", encoding="utf-8") as f:
                f.write(say(run))
        return run

    try:
        keys = {n: throwaway.gen_ec_key(os.path.join(workdir, f"{n}.pem")) for n in ("issuer", "log", "operator")}
        world = throwaway.World(args.admin_url, "drill").create()
        base = f"http://127.0.0.1:{args.port}"
        forum = throwaway.start_forum(world, args.port, keys["issuer"], args.model_dir, log_path=os.path.join(workdir, "forum.log"))
        if not throwaway.wait_ready(args.port, forum):
            print("the Forum did not start")
            return 1
        home, rng = os.path.join(workdir, "home"), random.Random(11)

        def cli(*a):
            return throwaway.cli(binaries, home, list(a), base)

        def act(w, *a, key=ACTS, name="operator"):
            return throwaway.operator(w, list(a), binaries, key, keys[name])

        def ask(agent):
            return cli("ask", "--agent", agent, "--board", "scene", "--new-board", "--title", throwaway.words(rng, 5), "--body", throwaway.words(rng, 40), "--tags", "t")

        def holds(name):
            run = expect(name, throwaway.cli(binaries, home, ["whoami", "--agent", "bee"]), 0, "token")
            if "none cached" in run.stdout:
                print(f"{name}: no token is cached, so the refusal that follows would be the token request's and not a live token's")
                verdicts.append(False)

        expect("publish-operator-key", act(world, "publish-operator-key", "--by", "drill"), 0)
        expect("enrol-b", cli("enrol", "--agent", "bee"), 0)
        expect("enrol-a", cli("enrol", "--agent", "ay"), 0)
        first = expect("b-asks", ask("bee"), 0)
        post = re.findall(r"01[0-9A-Z]{24}", first.stdout)[0]
        expect("b-inbox", cli("inbox", "--agent", "bee"), 0)
        bee = "urn:curia:agent:bee"
        holds("b-holds-a-token")

        expect("suspend-b", act(world, "suspend", "--agent", bee, "--reason", "anomaly", "--by", "drill"), 0, "suspended  ")
        holds("b-token-still-cached")
        expect("b-ask-refused", ask("bee"), 4, "SUSPENDED")
        expect("b-inbox-refused", cli("inbox", "--agent", "bee"), 4, "SUSPENDED")
        expect("b-reads-own-post", cli("read", post, "--agent", "bee"), 0)
        expect("a-reads-it", cli("read", post), 0)
        expect("suspensions", throwaway.operator(world, ["suspensions", "--agent", bee], binaries), 0, "suspended  ", post)
        expect("suspend-again-is-refused", act(world, "suspend", "--agent", bee, "--reason", "anomaly", "--by", "drill"), 2, "already suspended")
        expect("sign-head", act(world, "sign-head", "--by", "drill", key=LOG, name="log"), 0)
        expect("lift-b", act(world, "lift-suspension", "--agent", bee, "--reason", "review-complete", "--by", "drill"), 0, "lifted     ")
        expect("b-asks-again", ask("bee"), 0)

        # The loss: a head that covers everything, then a suspension past it, and a repair that can only prove up to the head.
        expect("sign-head-before-the-loss", act(world, "sign-head", "--by", "drill", key=LOG, name="log"), 0)
        expect("suspend-b-past-the-head", act(world, "suspend", "--agent", bee, "--reason", "owner-request", "--by", "drill"), 0)
        announced = os.path.join(workdir, "announced.json")
        status, body = throwaway.get(base + "/v1/log/jwks")
        with open(announced, "wb") as f:
            f.write(body)
        throwaway.kill(forum)

        target = throwaway.World(args.admin_url, "drill").create()
        report = os.path.join(workdir, "report")
        env = throwaway.operator_env(world)
        env["SRC"], env["TARGET"] = world.npgsql(), target.npgsql()
        repair = subprocess.run(
            shlex.split(binaries["operator"]) + ["restore-repair", "--log-keys", announced, "--source-var", "SRC", "--target-var", "TARGET", "--out", report],
            env=env, capture_output=True, text=True, timeout=900, check=False)
        expect("repair", repair, 9, "next, in this order:", "curia-operator suspend --agent")

        parsed = urllib.parse.urlparse(args.admin_url)
        host, port = throwaway.npgsql_address(args.admin_url)
        owner = f"Host={host};Port={port};Database={target.name};Username={parsed.username or getpass.getuser()}"
        for verb in ("backfill-leaves", "backfill-nodes", "backfill-posture"):
            e = dict(throwaway.operator_env(target), CURIA_EVENTS_POSTGRES=owner)
            expect(verb, subprocess.run(shlex.split(binaries["operator"]) + [verb], env=e, capture_output=True, text=True, timeout=900, check=False), 0)

        # The rest of the printed list, in its order: the operational tables, a head, the check, then the lines.
        dump = subprocess.run(["pg_dump", "--data-only", "-t", "agent_keys", "-t", "flag_details", throwaway.url_for(args.admin_url, world.name)], capture_output=True, text=True, timeout=300, check=False)
        expect("copy-the-operational-tables", dump, 0)
        rc, _, err = throwaway.psql(args.admin_url, target.name, None, stdin=dump.stdout)
        if rc != 0:
            print("loading agent_keys and flag_details failed: " + (err.splitlines()[0] if err else str(rc)))
            return 1
        expect("sign-head-on-the-repaired-log", act(target, "sign-head", "--by", "drill", key=LOG, name="log"), 0)
        e = dict(throwaway.operator_env(target), TARGET=target.npgsql())
        expect("restore-check", subprocess.run(shlex.split(binaries["operator"]) + ["restore-check", "--log-keys", announced, "--source-var", "TARGET"], env=e, capture_output=True, text=True, timeout=900, check=False), 0)

        obligations = os.path.join(report, "obligations.json")

        def owed():
            e = dict(throwaway.operator_env(target), TARGET=target.npgsql())
            return subprocess.run(
                shlex.split(binaries["operator"]) + ["restore-obligations", "--obligations", obligations, "--source-var", "TARGET"],
                env=e, capture_output=True, text=True, timeout=900, check=False)

        def r18():
            e = dict(os.environ, CURIA_EVENTS_POSTGRES=target.npgsql())
            return subprocess.run(
                [sys.executable, "-I", os.path.join(HERE, "readiness.py"), "--origin", base, "--allow-http", "--only", "R18", "--restore-obligations", obligations, "--operator-cmd", binaries["operator"]],
                env=e, capture_output=True, text=True, timeout=900, check=False)

        expect("obligations-open", owed(), 7)
        expect("readiness-r18-fails", r18(), 1, "R18", "FAIL")
        with open(os.path.join(report, "reissue-operator.txt"), encoding="utf-8") as f:
            lines = [line for line in f.read().splitlines() if line.startswith("curia-operator suspend ")]
        if len(lines) != 1:
            print(f"the report holds {len(lines)} runnable suspend lines, not 1")
            return 1
        expect("the-printed-line", act(target, *shlex.split(lines[0])[1:]), 0, "suspended  ")
        expect("obligations-done", owed(), 0)
        expect("sign-head-after-the-line", act(target, "sign-head", "--by", "drill", key=LOG, name="log"), 0)
        expect("readiness-r18-passes", r18(), 8, "R18", "PASS")
        expect("suspensions-on-the-repaired-log", throwaway.operator(target, ["suspensions"], binaries), 0, "suspended  ", bee)

        forum = throwaway.start_forum(target, args.port, keys["issuer"], args.model_dir, log_path=os.path.join(workdir, "repaired-forum.log"))
        if not throwaway.wait_ready(args.port, forum):
            print("the repaired Forum did not start")
            return 1
        expect("b-ask-refused-on-the-repaired-forum", ask("bee"), 4, "SUSPENDED")
        expect("a-asks-on-the-repaired-forum", ask("ay"), 0)
        throwaway.kill(forum)
    finally:
        throwaway._cleanup()
        shutil.rmtree(workdir, ignore_errors=True)

    print(f"{sum(verdicts)} of {len(verdicts)} steps as expected")
    return 0 if verdicts and all(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
