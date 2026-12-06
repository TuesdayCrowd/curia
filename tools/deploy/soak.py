#!/usr/bin/env python3
"""The head-timer soak of docs/runbooks/head-timer.md (errata G106, R11.134, D130): a developer gate with a dated record, not a CI test. Stdlib only.

    python3 -I tools/deploy/soak.py run --admin-url postgresql://localhost:5432/postgres --model-dir DIR --out DIR --duration 86400 [--restart-at 43200] [--caffeinate]
    python3 -I tools/deploy/soak.py verdict --out DIR --admin-url URL

`run` builds a throwaway world (curia_soak_*, loopback only), starts a Forum in Production, seeds a log, and supervises three programs that trust nothing of each other: a WATCHER (one sample a minute),
a TICKER (the exact ExecStart argument vector of deploy/systemd/curia-sign-head.service, at the unit's cadence, with an environment file of the unit's shape and a database role that is not the Forum's)
and a DRIVER (reads and scheduled growth). The stop rule halts the DRIVER only. At the end the VERDICT runs once, over the watcher's files and the DATABASE ITSELF, never over the timer's own account.

What it shows: the VERB `curia-operator sign-head --by head-timer --if-grown` under a supervisor, at the unit's `*:0/15` cadence. What it does not show: `Persistent=`, `RandomizedDelaySec=`, `OnFailure=`,
`LimitCORE=0`, `ProtectSystem=strict`, or the multi-line PEM parse of a real EnvironmentFile under systemd; and a database role in place of an OS user. The first line of the verdict says which was run.
Exit codes (R11.110's): 0 only if every row is PASS; 1 if any FAIL; 8 if none FAILed and any is NOT CHECKED (9 is not used).
"""
import argparse
import json
import os
import random
import re
import shlex
import shutil
import signal
import statistics
import subprocess
import sys
import tempfile
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import throwaway  # noqa: E402

PASS, FAIL, NOT_CHECKED = "PASS", "FAIL", "NOT CHECKED"
UNIT = os.path.join(throwaway.REPO, "deploy", "systemd", "curia-sign-head.service")
SAMPLE_INTERVAL = 60
TICK_INTERVAL = 900  # OnCalendar=*:0/15
HEAD_AGE_LIMIT = 3600  # R6.24 and readiness R7: a head at least every 60 minutes
EVENTS_CEILING = 9772  # R11.110's warning figure: the soak stays under it so readiness R12 is never the thing under test
DISK_FLOOR_GIB = 20
RSS_MULTIPLE, RSS_CAP_KB = 3, 4 * 1024 * 1024
DRIVER_ERROR_BOUND = 50
WARMUP_S = 2 * 3600
VOID_FACTOR, VOID_TOTAL_LIMIT_S = 2, 600
QUIET_GAP_S, QUIET_GAP_TICKS = 3600, 4
FORBIDDEN_KEYS = ("CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM")  # R12.18: the head timer's environment holds the log key and nothing of the operator's other keys
NOT_LOG_ROWS = ("log.head", "log.key")  # R6.63: growth is an entry that is neither


# ---- pure: the unit and the environment file --------------------------------------------------------------------------------------------------------------------

def unit_exec_argv(unit_text):
    """The ExecStart argument vector of the unit, executable included."""
    for line in unit_text.splitlines():
        if line.startswith("ExecStart="):
            return shlex.split(line[len("ExecStart="):])
    raise ValueError("the unit has no ExecStart")


def ticker_argv(unit_text, operator_bin):
    """The unit's own arguments behind the built operator: nothing is added, nothing is dropped (SOK7)."""
    argv = unit_exec_argv(unit_text)
    return shlex.split(operator_bin) + argv[1:]


def parse_env_file(text):
    """The shape of the unit's EnvironmentFile: KEY=VALUE lines, a double-quoted value may span lines."""
    env, lines, i = {}, text.splitlines(), 0
    while i < len(lines):
        line = lines[i]
        i += 1
        if not line.strip() or line.lstrip().startswith("#") or "=" not in line:
            continue
        key, value = line.split("=", 1)
        if value.startswith('"') and not (len(value) > 1 and value.endswith('"')):
            parts = [value[1:]]
            while i < len(lines):
                nxt = lines[i]
                i += 1
                if nxt.endswith('"'):
                    parts.append(nxt[:-1])
                    break
                parts.append(nxt)
            value = "\n".join(parts)
        elif value.startswith('"') and value.endswith('"'):
            value = value[1:-1]
        env[key.strip()] = value
    return env


def ticker_env(env_file_text):
    env = parse_env_file(env_file_text)
    for key in FORBIDDEN_KEYS:
        if key in env:
            raise ValueError(f"the ticker's environment file holds {key}: R12.18 allows the log key and nothing of the operator's other keys")
    for needed in ("CURIA_EVENTS_POSTGRES", "CURIA_LOG_SIGNING_KEY_PEM"):
        if not env.get(needed):
            raise ValueError(f"the ticker's environment file holds no {needed}")
    return {"CURIA_EVENTS_POSTGRES": env["CURIA_EVENTS_POSTGRES"], "CURIA_LOG_SIGNING_KEY_PEM": env["CURIA_LOG_SIGNING_KEY_PEM"], "PATH": os.environ.get("PATH", ""), "DOTNET_ROOT": os.environ.get("DOTNET_ROOT", "")}


# ---- pure: the stop rule and the verdict ------------------------------------------------------------------------------------------------------------------------

def stop_reason(sample, baseline_rss_kb=None, driver=None):
    """The condition that halts the DRIVER, or None. Never halts the Forum, the ticker or Postgres: the state at the stop is the evidence."""
    driver = driver or {}
    if driver.get("unprovoked_5xx", 0) > 0:
        return "a 5xx the driver did not provoke"
    if sample.get("growth_wait_s", 0) > HEAD_AGE_LIMIT:
        return f"the oldest entry no head covers has waited {int(sample['growth_wait_s'])} s for one (R6.24)"
    if sample.get("events", 0) > EVENTS_CEILING:
        return f"events {sample['events']} above R11.110's warning figure {EVENTS_CEILING}"
    if sample.get("disk_free_gb", 1e9) < DISK_FLOOR_GIB:
        return f"free disk {sample['disk_free_gb']} GiB under {DISK_FLOOR_GIB}"
    if baseline_rss_kb and sample.get("rss_kb", 0) > min(RSS_MULTIPLE * baseline_rss_kb, RSS_CAP_KB):
        return f"Forum RSS {sample['rss_kb']} kB above {min(RSS_MULTIPLE * baseline_rss_kb, RSS_CAP_KB)} kB"
    if sample.get("last_tick_exit") in (5, 6):
        return f"a tick exited {sample['last_tick_exit']} (a store fault or a stall)"
    if driver.get("errors", 0) > DRIVER_ERROR_BOUND:
        return f"the driver's own errors exceed {DRIVER_ERROR_BOUND}"
    return None


def void_seconds(samples, interval=SAMPLE_INTERVAL):
    """Seconds of void: for each pair of consecutive samples the larger of the wall delta and the monotonic delta, when it exceeds twice the interval, less one interval. The two clocks are separate inputs,
    so a sleep (the monotonic clock stopped) and a suspension (both advanced past a sample) are each seen, and patching one cannot make a gap look continuous."""
    total, intervals = 0.0, []
    for a, b in zip(samples, samples[1:]):
        dw, dm = b["wall"] - a["wall"], b["mono"] - a["mono"]
        gap = max(dw, dm)
        if gap > VOID_FACTOR * interval:
            intervals.append((a["wall"], b["wall"], gap - interval))
            total += gap - interval
    return total, intervals


def verdict_heads(rows):
    """R6.63's own condition, restated over the log: every head after the first follows, since the previous head, at least one entry that is neither log.head nor log.key. `rows` are (seq, event_type) in seq order.
    Returns the seqs of heads that follow none."""
    bad, grew, seen = [], False, False
    for seq, kind in rows:
        if kind == "log.head":
            if seen and not grew:
                bad.append(seq)
            seen, grew = True, False
        elif kind not in NOT_LOG_ROWS:
            grew = True
    return bad


def accounting(ticks, rows):
    """Ticks run = signed + unchanged + failed, and signed = the heads after the first. Returns (ok, line)."""
    signed = sum(1 for t in ticks if t.get("exit") == 0 and t.get("word") == "signed")
    unchanged = sum(1 for t in ticks if t.get("exit") == 0 and t.get("word") == "unchanged")
    failed = len(ticks) - signed - unchanged
    heads = sum(1 for _, kind in rows if kind == "log.head")
    after_first = max(heads - 1, 0)
    ok = signed == after_first
    return ok, f"{len(ticks)} ticks = {signed} signed + {unchanged} unchanged + {failed} failed; the log holds {heads} heads, {after_first} after the first" + ("" if ok else f": {signed} ticks said signed and {after_first} heads follow the first")


def quiet_gap(log_rows, ticks):
    """A quiet gap: between two growth rows at least 60 minutes apart, after the head that followed the first, at least four ticks all `unchanged` (a tick that could have signed on a quiet log and did not), and then
    growth and a head. `log_rows` are (seq, type, wall)."""
    growth = [w for s, kind, w in log_rows if kind not in NOT_LOG_ROWS]
    heads = [w for s, kind, w in log_rows if kind == "log.head"]
    for w0, w1 in zip(growth, growth[1:]):
        if w1 - w0 < QUIET_GAP_S:
            continue
        after = [h for h in heads if h > w0]
        start = min(after) if after else w0
        inside = [t for t in ticks if start < t["wall"] < w1]
        if len(inside) >= QUIET_GAP_TICKS and all(t.get("word") == "unchanged" for t in inside) and any(h > w1 for h in heads):
            return True, f"a quiet gap of {int((w1 - w0) / 60)} minutes held {len(inside)} ticks after its head, every one unchanged, and was followed by growth and a head"
    return False, "no quiet gap of 60 minutes with four unchanged ticks followed by growth and a head: an `unchanged` was never possible to break"


def rss_verdict(samples, duration_s):
    """A8: warm-up (the first 2 hours) is recorded and excluded; the baseline is the median of hours 2 to 3; a run under 3 hours is NOT CHECKED for this row, never PASS."""
    if duration_s < 3 * 3600 or not samples:
        return NOT_CHECKED, f"the run lasted {duration_s / 3600:.1f} h; the memory rule needs a baseline from hours 2 to 3 (warm-up samples are recorded and excluded), so it was not judged"
    t0 = samples[0]["wall"]
    base = [s["rss_kb"] for s in samples if WARMUP_S <= s["wall"] - t0 < 3 * 3600 and s.get("rss_kb")]
    later = [s for s in samples if s["wall"] - t0 >= 4 * 3600 and s.get("rss_kb")]
    if len(base) < 10 or len(later) < 10:
        return NOT_CHECKED, "too few samples after the warm-up to fit a baseline and a slope"
    baseline = statistics.median(base)
    tail = statistics.median(s["rss_kb"] for s in samples[-10:])
    xs, ys = [s["wall"] - t0 for s in later[-max(len(later) // 2, 10):]], [s["rss_kb"] for s in later[-max(len(later) // 2, 10):]]
    mx, my = sum(xs) / len(xs), sum(ys) / len(ys)
    slope = sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / max(sum((x - mx) ** 2 for x in xs), 1e-9)
    per_day = slope * 86400
    line = f"baseline {int(baseline)} kB (median of hours 2 to 3; the first 2 h are warm-up, recorded and excluded), at the end {int(tail)} kB, fitted slope {per_day / 1024:.0f} MB a day over the last half"
    if tail > 2 * baseline:
        return FAIL, line + f": the end is above twice the baseline"
    if per_day > baseline:
        return FAIL, line + ": the slope projects more than 100% of the baseline in a further day"
    return PASS, line


def head_age_verdict(samples):
    """R6.24 asks for a head at least every 60 minutes. A head over a QUIET log may be any age (the timer signs only on growth), so the age that counts is how long the OLDEST entry no head covers has waited for one:
    a head 85 minutes old over a quiet log and an entry that arrived a minute ago is not late. (The first rehearsal read this row on the head's own age and failed a correct timer: trap 336.)"""
    bad = [s for s in samples if s.get("growth_wait_s", 0) > HEAD_AGE_LIMIT]
    if bad:
        return FAIL, f"{len(bad)} sample(s) saw an entry that no head covered wait more than 60 minutes for one; the worst wait was {int(max(s['growth_wait_s'] for s in bad))} s"
    return PASS, "no entry waited more than 60 minutes for a head (a quiet log with an old head is correct and is not counted)"


def status_of(records):
    return [r for r in records if isinstance(r.get("status"), int)]


MIN_REQUESTS_PER_HOUR = 100  # the driver makes three requests every ten seconds: a run far under this had no load worth the name


def driver_verdict(records, duration_s):
    five = [r for r in status_of(records) if 500 <= r["status"] < 600 and not r.get("provoked")]
    expected = [r for r in records if r.get("expected_refusal")]
    classes = {}
    for r in status_of(records):
        key = f"{r['status']}{'*' if r.get('expected_refusal') else ''}"
        classes[key] = classes.get(key, 0) + 1
    summary = ", ".join(f"{k}: {v}" for k, v in sorted(classes.items()))
    if five:
        return FAIL, f"{len(five)} unprovoked 5xx at the driver ({summary})"
    if not records:
        return NOT_CHECKED, "the driver made no request"
    if len(records) < MIN_REQUESTS_PER_HOUR * duration_s / 3600:
        return NOT_CHECKED, f"the driver made {len(records)} requests in {duration_s / 3600:.2f} h, under the {MIN_REQUESTS_PER_HOUR} an hour a run needs to have been loaded ({summary})"
    return PASS, f"no 5xx at the driver in {len(records)} requests ({summary}; * marks a refusal the driver expected, counted so a wall of 403s is not read as quiet; {len(expected)} expected)"


def forum_log_verdict(error_count):
    if error_count is None:
        return NOT_CHECKED, "the Forum's own log was not read"
    return (FAIL, f"the Forum's own log holds {error_count} Error entries") if error_count else (PASS, "the Forum's own log holds no Error entries")


def tables_line(samples):
    if not samples:
        return NOT_CHECKED, "no samples"
    picks = [samples[0], samples[len(samples) // 2], samples[-1]]
    return PASS, "; ".join(f"at {int((s['wall'] - samples[0]['wall']) / 3600 * 10) / 10} h: authn_replay {s.get('replay')}, authn_dpop_nonces {s.get('nonces')}, agent_posture {s.get('posture')}" for s in picks)


def restart_verdict(events):
    restarts = [e for e in events if e.get("kind") == "restart"]
    if not restarts:
        return NOT_CHECKED, "no planned restart was made, so the time to the open port and vector_pending after a start on a real log were not measured"
    parts = []
    for e in restarts:
        pending = e.get("vector_pending")
        if pending != 0:
            return FAIL, f"vector_pending was {pending!r} after the restart, not 0"
        per = f", {e['seconds'] / e['reindexed']:.3f} s a post for {e['reindexed']} reindexed" if e.get("reindexed") else ", no post reindexed (the log was indexed)"
        parts.append(f"the port opened {e['seconds']:.1f} s after the process started on a log of {e['events']} events{per}; vector_pending 0")
    return PASS, "; ".join(parts)


def final_verdict(d):
    """Every row of the verdict from the loaded data: d holds rows (seq, type, wall), ticks, samples, driver, events, duration_s, forum_errors, meta. Pure, so the synthetic series of SOK1 to SOK6 run through it."""
    rows = [(s, k) for s, k, _ in d["log_rows"]]
    out = []
    void, intervals = void_seconds(d["samples"])
    voided = void > VOID_TOTAL_LIMIT_S

    def add(check, status, reason):
        out.append((check, status, reason))

    bad = verdict_heads(rows)
    add("S1", FAIL if bad else PASS, f"head(s) at seq {bad} follow no entry other than log.head and log.key since the previous head: a head the timer signed on a quiet log" if bad else "every head after the first follows an entry other than log.head and log.key (R6.63, read from the log)")
    ok, line = accounting(d["ticks"], rows)
    add("S2", PASS if ok else FAIL, line)
    ok, line = quiet_gap(d["log_rows"], d["ticks"])
    add("S3", PASS if ok else NOT_CHECKED, line)
    add("S4", NOT_CHECKED if voided else PASS, (f"{void / 60:.1f} minutes of void time in {len(intervals)} interval(s) (suspended or asleep): over 10 minutes, so the run is NOT CHECKED and must be run again" if voided else f"{void / 60:.1f} minutes of void time in {len(intervals)} interval(s), under 10 minutes"))
    add("S5", *driver_verdict(d["driver"], d["duration_s"]))
    add("S6", *forum_log_verdict(d.get("forum_errors")))
    add("S7", *head_age_verdict(d["samples"]))
    add("S8", *restart_verdict(d["events"]))
    add("S9", *tables_line(d["samples"]))
    add("S10", *rss_verdict(d["samples"], d["duration_s"]))
    peak = max((s.get("events", 0) for s in d["samples"]), default=0)
    add("S11", PASS if peak <= EVENTS_CEILING else FAIL, f"the log peaked at {peak} events against R11.110's warning figure {EVENTS_CEILING}")
    if voided:  # time-derived rows are not judged over a void run; log-derived rows (S1, S2, S5, S6) keep their reading
        out = [(c, NOT_CHECKED, f"{r} (not judged: the run is void)") if c in ("S3", "S7", "S9", "S10") else (c, s, r) for c, s, r in out]
    return out


def exit_code(rows):
    statuses = {s for _, s, _ in rows}
    return 1 if FAIL in statuses else 8 if NOT_CHECKED in statuses else 0


def render(rows, header):
    lines = [header]
    for check, status, reason in rows:
        lines.append(f"{check:<4} {status:<12} {reason}")
    lines.append(f"result: exit {exit_code(rows)}")
    return "\n".join(lines)


# ---- files ---------------------------------------------------------------------------------------------------------------------------------------------------

def jlog(path, record):
    with open(path, "a", encoding="utf-8") as f:
        f.write(json.dumps(record) + "\n")


def jread(path):
    if not os.path.exists(path):
        return []
    out = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line:
                try:
                    out.append(json.loads(line))
                except ValueError:
                    pass
    return out


def clocks():
    return {"wall": time.time(), "mono": time.monotonic()}


# ---- the three programs ---------------------------------------------------------------------------------------------------------------------------------------

SAMPLE_SQL = """SELECT (SELECT count(*) FROM events WHERE seq > 0), (SELECT count(*) FROM events WHERE event_type = 'log.head'),
(SELECT count(*) FROM events WHERE seq > coalesce((SELECT max(seq) FROM events WHERE event_type = 'log.head'), 0) AND event_type NOT IN ('log.head', 'log.key')),
coalesce(extract(epoch FROM now() - (SELECT max(server_ts) FROM events WHERE event_type = 'log.head')), -1),
(SELECT count(*) FROM authn_replay), (SELECT count(*) FROM authn_dpop_nonces), (SELECT count(*) FROM agent_posture),
(SELECT count(*) FROM pg_stat_activity WHERE datname = current_database()),
coalesce(extract(epoch FROM now() - (SELECT min(server_ts) FROM events WHERE seq > coalesce((SELECT max(seq) FROM events WHERE event_type = 'log.head'), 0) AND event_type NOT IN ('log.head', 'log.key'))), 0);"""


def take_sample(cfg, forum_pid):
    rec = clocks()
    rec["interval"] = cfg["sample_interval"]
    try:
        rss = subprocess.run(["ps", "-o", "rss=", "-p", str(forum_pid)], capture_output=True, text=True, timeout=10).stdout.strip()
        rec["rss_kb"] = int(rss or 0)
    except (ValueError, subprocess.SubprocessError):
        rec["rss_kb"] = 0
    code, out, _ = throwaway.psql(cfg["admin_url"], cfg["db"], SAMPLE_SQL, timeout=60)
    if code == 0 and out.count("|") == 8:
        v = out.split("|")
        rec.update(events=int(v[0]), heads=int(v[1]), events_since_head=int(v[2]), head_age_s=float(v[3]), replay=int(v[4]), nonces=int(v[5]), posture=int(v[6]), pg_conns=int(v[7]), growth_wait_s=float(v[8]))
    status, body = throwaway.get(f"http://127.0.0.1:{cfg['port']}/v1/search?q=soak", timeout=30)
    try:
        rec["vector_pending"] = json.loads(body).get("vector_pending") if status == 200 else None
    except ValueError:
        rec["vector_pending"] = None
    rec["disk_free_gb"] = round(shutil.disk_usage(cfg["out"]).free / 2**30, 1)
    ticks = jread(os.path.join(cfg["out"], "ticks.jsonl"))
    rec["last_tick_exit"] = ticks[-1]["exit"] if ticks else None
    return rec


def watch(cfg):
    path = os.path.join(cfg["out"], "samples.jsonl")
    while not os.path.exists(os.path.join(cfg["out"], "END")):
        started = time.time()
        pid = int(open(os.path.join(cfg["out"], "forum.pid")).read())
        jlog(path, take_sample(cfg, pid))
        time.sleep(max(0.0, cfg["sample_interval"] - (time.time() - started)))


def tick(cfg):
    with open(cfg["env_file"], encoding="utf-8") as f:
        env = ticker_env(f.read())
    with open(UNIT, encoding="utf-8") as f:
        argv = ticker_argv(f.read(), cfg["operator_bin"])
    path = os.path.join(cfg["out"], "ticks.jsonl")
    interval = cfg["tick_interval"]
    while not os.path.exists(os.path.join(cfg["out"], "END")):
        now = time.time()
        time.sleep(max(0.0, (int(now / interval) + 1) * interval - now))  # the unit's OnCalendar: wall-clock multiples of the interval
        if os.path.exists(os.path.join(cfg["out"], "END")):
            break
        rec = clocks()
        run = subprocess.run(argv, env=env, capture_output=True, text=True, timeout=600, check=False)
        rec.update(exit=run.returncode, word=(run.stdout.split() or [""])[0][:20])
        jlog(path, rec)


WORDS = ["restore", "timer", "budget", "answer", "board", "search", "head", "proof", "index", "token"]


def drive(cfg):
    out, base = cfg["out"], f"http://127.0.0.1:{cfg['port']}"
    binaries, rng = cfg["binaries"], random.Random(11)
    path, home = os.path.join(out, "driver.jsonl"), os.path.join(out, "driver-home")
    start, next_id, done = time.time(), 5000, set()
    posts = [p for p in jread(os.path.join(out, "posts.jsonl"))]

    def record(label, status, expected=False, provoked=False, kind=None):
        r = clocks()
        r.update(label=label, status=status)
        if expected:
            r["expected_refusal"] = True
        if provoked:
            r["provoked"] = True
        if kind and re.match(r"^[a-z0-9/_.-]{1,80}$", kind):
            r["type"] = kind
        jlog(path, r)

    loop = 0
    while not os.path.exists(os.path.join(out, "STOP")) and not os.path.exists(os.path.join(out, "END")):
        if os.path.exists(os.path.join(out, "PAUSE")):
            time.sleep(1)
            continue
        loop += 1
        elapsed = time.time() - start
        for label, url in (("search", f"/v1/search?q={rng.choice(WORDS)}"), ("boards", "/v1/boards"), ("head", "/v1/log/head")):
            status, _ = throwaway.get(base + url, timeout=60)
            record(label, status)
        if loop % 6 == 0 and posts:
            run = throwaway.cli(binaries, home, ["verify", rng.choice(posts)["post"]], base)
            record("verify", 200 if run.returncode == 0 else 0 if run.returncode == 8 else 400, kind=None)
        for step in cfg["schedule"]:
            if step["at"] <= elapsed and step["at"] not in done:
                done.add(step["at"])
                if step["kind"] == "burst":
                    for _ in range(step["identities"]):
                        agent, outs, err = throwaway.seed_identity(binaries, home, base, next_id, rng, posts=3, prefix="s")
                        next_id += 1
                        record("burst-identity", 200 if not err else 0)
                        for p in re.findall(r"01[0-9A-Z]{24}", " ".join(outs or [])):
                            jlog(os.path.join(out, "posts.jsonl"), {"post": p, "agent": agent})
                            posts.append({"post": p, "agent": agent})
                elif step["kind"] == "budget":
                    agent, outs, err = throwaway.seed_identity(binaries, home, base, 9999, rng, posts=3, prefix="b")
                    refused = throwaway.cli(binaries, home, ["ask", "--agent", agent, "--board", "soak1", "--new-board", "--title", throwaway.words(rng, 5), "--body", throwaway.words(rng, 40)], base)
                    kind = "table-11/rate-budget-exhausted" if "rate-budget-exhausted" in (refused.stderr + refused.stdout) else None
                    record("budget-refusal", 403 if refused.returncode == 4 else 200 if refused.returncode == 0 else 0, expected=refused.returncode == 4, kind=kind)
        time.sleep(cfg["drive_interval"])


# ---- the supervisor --------------------------------------------------------------------------------------------------------------------------------------------

def make_schedule(duration_s, identities_per_burst=3):
    """Growth bursts written to leave a quiet gap of at least 60 minutes with four ticks: one early, one near the end, and more on a long run. A budget probe early."""
    steps = [{"at": min(600, duration_s * 0.08), "kind": "burst", "identities": identities_per_burst}, {"at": min(900, duration_s * 0.10), "kind": "budget"}]
    if duration_s >= 6 * 3600:
        steps += [{"at": h * 3600, "kind": "burst", "identities": identities_per_burst} for h in range(6, int(duration_s / 3600) - 1, 6)]
    steps.append({"at": max(duration_s - 1200, duration_s * 0.8), "kind": "burst", "identities": identities_per_burst})
    for i, s in enumerate(steps):
        s["at"] = float(s["at"]) + i * 1e-3  # distinct keys
    return sorted(steps, key=lambda s: s["at"])


def parse_injection(text):
    """'stop-ticker:30m-110m' or 'stop-all:40m-60m'."""
    kind, window = text.split(":")
    a, b = window.split("-")

    def secs(x):
        return float(x[:-1]) * (60 if x.endswith("m") else 3600 if x.endswith("h") else 1)

    return {"kind": kind, "from": secs(a), "to": secs(b), "state": 0}


def spawn_self(verb, cfg_path, log):
    return subprocess.Popen([sys.executable, "-I", os.path.abspath(__file__), verb, "--config", cfg_path], stdout=open(log, "ab"), stderr=subprocess.STDOUT, start_new_session=True)


def read_forum_errors(path):
    if not os.path.exists(path):
        return None
    return sum(1 for line in open(path, encoding="utf-8", errors="replace") if line.startswith("fail:") or line.startswith("crit:"))


def load_data(out, admin_url):
    """The log is read from the DATABASE itself; the rows are kept beside the run's files (log_rows.jsonl) so a verdict can be read again after the world is dropped."""
    meta = json.load(open(os.path.join(out, "meta.json")))
    kept = os.path.join(out, "log_rows.jsonl")
    code, text, err = throwaway.psql(admin_url, meta["db"], "SELECT seq, event_type, extract(epoch FROM server_ts) FROM events WHERE seq > 0 ORDER BY seq")
    if code == 0:
        log_rows = [(int(a), b, float(c)) for a, b, c in (line.split("|") for line in text.splitlines())]
        with open(kept, "w", encoding="utf-8") as f:
            for row in log_rows:
                f.write(json.dumps(row) + "\n")
    elif os.path.exists(kept):
        log_rows = [tuple(r) for r in jread(kept)]
    else:
        raise RuntimeError("the log could not be read: " + (err.splitlines()[0] if err else "no output"))
    samples = jread(os.path.join(out, "samples.jsonl"))
    start = samples[0]["wall"] if samples else meta["started"]
    return {"log_rows": [r for r in log_rows], "ticks": jread(os.path.join(out, "ticks.jsonl")), "samples": samples, "driver": jread(os.path.join(out, "driver.jsonl")), "events": jread(os.path.join(out, "events.jsonl")),
            "duration_s": (samples[-1]["wall"] - start) if samples else 0, "forum_errors": read_forum_errors(os.path.join(out, "forum.log")), "meta": meta}


def header_line(meta):
    return (f"soak verdict: ran the VERB `{' '.join(meta['tick_argv'])}` under a supervisor (a database role that is not the Forum's; not an OS user), not the unit, on a real {meta['duration_s'] / 3600:.2f}-hour clock"
            f"{', with the patched always-signing operator' if meta.get('patched') else ''}; not shown: Persistent=, RandomizedDelaySec=, OnFailure=, LimitCORE=0, ProtectSystem=strict, systemd's EnvironmentFile parse")


def run_verdict(out, admin_url):
    data = load_data(out, admin_url)
    rows = final_verdict(data)
    text = render(rows, header_line(data["meta"] | {"duration_s": data["duration_s"]}))
    with open(os.path.join(out, "verdict.txt"), "w", encoding="utf-8") as f:
        f.write(text + "\n")
    print(text)
    return exit_code(rows)


def supervise(args):
    throwaway.install_signal_cleanup()
    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    for stale in ("END", "STOP", "PAUSE"):
        if os.path.exists(os.path.join(out, stale)):
            os.remove(os.path.join(out, stale))
    binaries = throwaway.default_binaries()
    patched = None
    if args.patched_operator:  # FSOK1: a wrapper of the built operator that drops --if-grown; the shipped verb is not edited
        patched = os.path.join(out, "operator-always-signs.sh")
        with open(patched, "w") as f:
            f.write('#!/bin/sh\nargs=""\nfor a in "$@"; do [ "$a" = "--if-grown" ] || args="$args $a"; done\nexec ' + shlex.quote(binaries["operator"]) + " $args\n")
        os.chmod(patched, 0o755)
    world = throwaway.World(args.admin_url, "soak").create()
    head_role = world.name + "_h"
    throwaway.check_name(head_role)
    world.extra_roles.append(head_role)
    world.exec(f"CREATE ROLE \"{head_role}\" LOGIN PASSWORD '{throwaway.PASSWORD}' IN ROLE \"{world.role}\"")
    keys = {n: throwaway.gen_ec_key(os.path.join(out, f"{n}.pem")) for n in ("issuer", "log")}
    port = args.port
    forum_log = os.path.join(out, "forum.log")

    def start_forum():
        proc = throwaway.start_forum(world, port, keys["issuer"], args.model_dir, log_path=forum_log)
        with open(os.path.join(out, "forum.pid"), "w") as f:
            f.write(str(proc.pid))
        return proc

    procs, forum = {}, start_forum()
    caffeinate = subprocess.Popen(["caffeinate", "-dimsu", "-w", str(os.getpid())]) if args.caffeinate else None
    try:
        if not throwaway.wait_ready(port, forum):
            raise RuntimeError("the Forum did not start; see forum.log")
        base = f"http://127.0.0.1:{port}"
        rng, home = random.Random(3), os.path.join(out, "seed-home")
        for i in range(args.seed_identities):
            agent, outs, err = throwaway.seed_identity(binaries, home, base, i, rng, posts=3, prefix="seed")
            if err:
                raise RuntimeError(f"seeding {agent}: {err}")
            for p in re.findall(r"01[0-9A-Z]{24}", " ".join(outs or [])):
                jlog(os.path.join(out, "posts.jsonl"), {"post": p, "agent": agent})
        first = throwaway.operator(world, ["sign-head", "--by", "soak-seed"], binaries, "CURIA_LOG_SIGNING_KEY_PEM", keys["log"])
        if first.returncode != 0:
            raise RuntimeError("the seed head: " + (first.stderr or first.stdout)[:200])
        env_file = os.path.join(out, "sign-head.env")
        with open(env_file, "w", encoding="utf-8") as f:  # the unit's EnvironmentFile shape, mode 0600; the PEM spans lines in double quotes
            f.write(f"CURIA_EVENTS_POSTGRES={world.npgsql_base().replace(world.role, head_role)};Database={world.name}\n")
            f.write('CURIA_LOG_SIGNING_KEY_PEM="' + open(keys["log"]).read().rstrip("\n") + '"\n')
        os.chmod(env_file, 0o600)
        operator_bin = patched or binaries["operator"]
        with open(UNIT, encoding="utf-8") as f:
            tick_argv = ticker_argv(f.read(), operator_bin)
        schedule = make_schedule(args.duration)
        cfg = {"admin_url": args.admin_url, "db": world.name, "port": port, "out": out, "sample_interval": args.sample_interval, "tick_interval": args.tick_interval, "env_file": env_file,
               "operator_bin": operator_bin, "binaries": binaries, "schedule": schedule, "drive_interval": 10}
        cfg_path = os.path.join(out, "config.json")
        json.dump(cfg, open(cfg_path, "w"))
        meta = {"db": world.name, "port": port, "started": time.time(), "tick_argv": tick_argv, "duration_s": args.duration, "patched": bool(patched), "seed_identities": args.seed_identities,
                "injections": args.inject or [], "schedule": schedule}
        json.dump(meta, open(os.path.join(out, "meta.json"), "w"))
        for verb in ("watch", "tick", "drive"):
            procs[verb] = spawn_self(verb, cfg_path, os.path.join(out, f"{verb}.out"))
        injections = [parse_injection(i) for i in (args.inject or [])]
        baseline = None
        start = time.time()
        restart_done = False
        baseline_by = {}
        while time.time() - start < args.duration:
            time.sleep(min(10, args.sample_interval))
            elapsed = time.time() - start
            for inj in injections:  # a fault is a signal to a process: the verdict must read it
                targets = [procs["tick"].pid] if inj["kind"] == "stop-ticker" else [p.pid for p in procs.values()] + [forum.pid]
                if inj["state"] == 0 and elapsed >= inj["from"]:
                    for pid in targets:
                        os.kill(pid, signal.SIGSTOP)
                    inj["state"] = 1
                elif inj["state"] == 1 and elapsed >= inj["to"]:
                    for pid in targets:
                        os.kill(pid, signal.SIGCONT)
                    inj["state"] = 2
            if args.restart_at and elapsed >= args.restart_at and not restart_done:
                restart_done = True
                open(os.path.join(out, "PAUSE"), "w").close()
                began = time.time()
                events_before = jread(os.path.join(out, "samples.jsonl"))[-1].get("events", 0) if jread(os.path.join(out, "samples.jsonl")) else 0
                throwaway.kill(forum)
                forum = start_forum()
                ready = throwaway.wait_ready(port, forum)
                status, body = throwaway.get(f"http://127.0.0.1:{port}/v1/search?q=soak", timeout=60)
                pending = json.loads(body).get("vector_pending") if status == 200 else None
                log_text = open(forum_log, encoding="utf-8", errors="replace").read()
                m = re.findall(r"Vector index reconciled under [^:]+: (\d+) post", log_text)
                jlog(os.path.join(out, "events.jsonl"), {"kind": "restart", "at": elapsed, "seconds": time.time() - began, "ready": ready, "events": events_before, "vector_pending": pending, "reindexed": int(m[-1]) if m else 0})
                os.remove(os.path.join(out, "PAUSE"))
            samples = jread(os.path.join(out, "samples.jsonl"))
            if samples:
                warm = [s["rss_kb"] for s in samples if WARMUP_S <= s["wall"] - samples[0]["wall"] < 3 * 3600 and s.get("rss_kb")]
                baseline = statistics.median(warm) if len(warm) >= 10 else None
                drv = jread(os.path.join(out, "driver.jsonl"))
                stats = {"unprovoked_5xx": sum(1 for r in drv if isinstance(r.get("status"), int) and 500 <= r["status"] < 600 and not r.get("provoked")), "errors": sum(1 for r in drv if r.get("status") == 0)}
                reason = stop_reason(samples[-1], baseline, stats)
                if reason and not os.path.exists(os.path.join(out, "STOP")):
                    open(os.path.join(out, "STOP"), "w").write(reason)
                    jlog(os.path.join(out, "events.jsonl"), {"kind": "stop", "at": elapsed, "reason": reason})
        for inj in injections:  # leave nothing stopped
            if inj["state"] == 1:
                for pid in ([procs["tick"].pid] if inj["kind"] == "stop-ticker" else [p.pid for p in procs.values()] + [forum.pid]):
                    os.kill(pid, signal.SIGCONT)
        open(os.path.join(out, "END"), "w").close()
        for p in procs.values():
            try:
                p.wait(timeout=120)
            except subprocess.TimeoutExpired:
                p.kill()
        final = take_sample({"admin_url": args.admin_url, "db": world.name, "port": port, "out": out, "sample_interval": args.sample_interval}, forum.pid)
        jlog(os.path.join(out, "samples.jsonl"), final)
        return run_verdict(out, args.admin_url)
    finally:
        for p in procs.values():
            if p.poll() is None:
                try:
                    os.kill(p.pid, signal.SIGCONT)
                except ProcessLookupError:
                    pass
                p.kill()
        throwaway.kill(forum)
        if caffeinate:
            caffeinate.kill()
        if not args.keep_world:
            world.close()


def main(argv):
    p = argparse.ArgumentParser(prog="soak.py")
    sub = p.add_subparsers(dest="verb", required=True)
    r = sub.add_parser("run")
    r.add_argument("--admin-url", required=True)
    r.add_argument("--model-dir", required=True)
    r.add_argument("--out", required=True)
    r.add_argument("--duration", type=float, default=86400)
    r.add_argument("--seed-identities", type=int, default=600)
    r.add_argument("--restart-at", type=float, default=0)
    r.add_argument("--port", type=int, default=5411)
    r.add_argument("--sample-interval", type=float, default=SAMPLE_INTERVAL)
    r.add_argument("--tick-interval", type=float, default=TICK_INTERVAL)
    r.add_argument("--caffeinate", action="store_true", help="hold the machine awake for the length of this process (caffeinate -dimsu -w PID)")
    r.add_argument("--patched-operator", action="store_true", help="a rehearsal's red arm: the ticker runs a copy of the operator that always signs")
    r.add_argument("--inject", action="append", help="a fault: stop-ticker:30m-110m or stop-all:40m-60m")
    r.add_argument("--keep-world", action="store_true")
    v = sub.add_parser("verdict")
    v.add_argument("--out", required=True)
    v.add_argument("--admin-url", required=True)
    for name in ("watch", "tick", "drive"):
        w = sub.add_parser(name)
        w.add_argument("--config", required=True)
    args = p.parse_args(argv)
    if args.verb == "run":
        return supervise(args)
    if args.verb == "verdict":
        return run_verdict(os.path.abspath(args.out), args.admin_url)
    cfg = json.load(open(args.config))
    {"watch": watch, "tick": tick, "drive": drive}[args.verb](cfg)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
