#!/usr/bin/env python3
"""Falsifier for tools/deploy/readiness.py and backup-drill.py (errata G83, R11.110): each check is removed or inverted in a
copy of the script and the probe that guards it must go red for its own reason; a check that survives is a missing probe.

    . .superpowers/keep-tools/env.sh   (dotnet 10 on PATH, CURIA_TEST_POSTGRES set)
    python3 tools/deploy/falsify-readiness.py [--rows FRDY1,FRDY5]

For each row: the original is copied aside, a mutated script is written in its place (the replacement must apply exactly
once), the probe runs (`dotnet test tests/Curia.Api.Tests --no-build`, or the Python unit tests for the drill), the
original is restored by a plain copy with a bumped mtime, and the row is KILLED only if the probe failed AND its failure
text names the check (a probe red for another reason does not count). Last, the unpatched probes run once and must pass.
Build the Api tests in Release first. Not a CI step: a `ci.yml` line is the owner's merge (register item 397 (c)).
"""
import argparse
import os
import shutil
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
READINESS = os.path.join(HERE, "readiness.py")
DRILL = os.path.join(HERE, "backup-drill.py")
RUNBOOK = os.path.join(ROOT, "docs", "runbooks", "hosted-instance.md")


def kill(check):
    """Mutation: the check returns PASS whatever it saw (the check deleted); the new definition lands before the script's entry point."""

    def mutate(text):
        text = text.replace(f"def check_{check}(", f"def check_{check}_original(", 1)
        return text.replace('\n\nif __name__ == "__main__":', f"\n\ndef check_{check}(*_args):\n    return PASS, 'mutated'\n\n\nif __name__ == \"__main__\":", 1)

    return (f"def check_{check}(", None, mutate)


ROWS = [
    # id, check named in the failure, file, (old, new) or a callable on the text, probe filter
    ("FRDY1", "R1", READINESS, ("    if status == 200:\n        return PASS, f\"GET /health answered 200", "    if status != 200:\n        return PASS, f\"GET /health answered 200"), "ReadinessScriptTests.G83_RDY1|ReadinessScriptTests.G83_RDY2"),
    ("FRDY2", "R2", READINESS, kill("r2"), "ReadinessScriptTests.G83_RDY3"),
    ("FRDY3", "R3", READINESS, kill("r3"), "ReadinessScriptTests.G83_RDY4"),
    ("FRDY4", "R4", READINESS, kill("r4"), "ReadinessScriptTests.G83_RDY4"),
    ("FRDY5", "R5", READINESS, kill("r5"), "ReadinessScriptTests.G83_RDY5"),
    ("FRDY6", "R6", READINESS, kill("r6"), "ReadinessScriptTests.G83_RDY6"),
    ("FRDY7", "R7", READINESS, kill("r7"), "ReadinessScriptTests.G83_RDY7"),
    ("FRDY8", "R8", READINESS, kill("r8"), "ReadinessScriptTests.G83_RDY8"),
    ("FRDY8b", "R8", READINESS, ("    if plain != 200:\n        return FAIL, f\"GET /health answered {plain} with no forwarded header", "    if False:\n        return FAIL, f\"GET /health answered {plain} with no forwarded header"), "ReadinessScriptTests.G83_RDY8b"),
    ("FRDY9", "R9", READINESS, kill("r9"), "ReadinessScriptTests.G83_RDY9"),
    ("FRDY10", "R10", READINESS, kill("r10"), "ReadinessScriptTests.G83_RDY10"),
    ("FRDY11", "R11", READINESS, kill("r11"), "ReadinessScriptTests.G83_RDY11"),
    ("FRDY12", "exit should be 8|exit 8", READINESS, ("        if NOT_CHECKED in statuses:\n            return 8", "        if NOT_CHECKED in statuses:\n            return 0"), "ReadinessScriptTests.G83_RDY12|ReadinessScriptTests.G83_RDY1"),
    ("FRDY13", "R9 was", READINESS, ('        return NOT_CHECKED, "--probe-limits was not given', '        return PASS, "--probe-limits was not given'), "ReadinessScriptTests.G83_RDY9"),
    # errata G86: R12 (the log's size) and R13 (the enrolment edge)
    ("FRDY14", "R12", READINESS, ("    if count > args.event_ceiling:\n        return FAIL,", "    if count > args.event_ceiling:\n        return PASS,"), "ReadinessScriptTests.G86_RDY13|ReadinessScriptTests.G86_RDY16"),
    ("FRDY15", "R12", READINESS, kill("r12"), "ReadinessScriptTests.G86_RDY13|ReadinessScriptTests.G86_RDY14|ReadinessScriptTests.G86_RDY16"),
    ("FRDY16", "R12", READINESS, ('return NOT_CHECKED, f"psql could not count the events (exit {run.returncode})"', 'return PASS, f"psql could not count the events (exit {run.returncode})"'), "ReadinessScriptTests.G86_RDY15"),
    ("FRDY17", "R12", READINESS, ("    if certain:\n        return PASS, f\"{WARNING}", "    if True:\n        return PASS, f\"{WARNING}"), "ReadinessScriptTests.G86_RDY16"),
    ("FRDY18", "R12", READINESS, ("    if count <= args.event_warn:", "    if count <= args.event_ceiling:"), "ReadinessScriptTests.G86_RDY14"),
    ("FRDY19", "R13", READINESS, kill("r13"), "ReadinessScriptTests.G86_RDY17|ReadinessScriptTests.G86_RDY18|ReadinessScriptTests.G86_RDY20"),
    ("FRDY20", "R13", READINESS, ('ENROL_SPELLINGS = ("/v1/agents", "/V1/AGENTS")', 'ENROL_SPELLINGS = ("/v1/agents",)'), "ReadinessScriptTests.G86_RDY17"),
    ("FRDY21", "R13", READINESS, ("            if status == 403 and kind == ENROLMENT_CLOSED:\n                continue\n", "            if 400 <= status < 500:\n                continue\n"), "ReadinessScriptTests.G86_RDY17"),
    ("FRDY22", "default", READINESS, ('"--event-ceiling", type=int, default=13029', '"--event-ceiling", type=int, default=5006'), "ReadinessScriptTests.G86_RDY19"),
    ("FRDY23", "default", READINESS, ('"--expect-enrolment", choices=("closed", "open"), default="closed"', '"--expect-enrolment", choices=("closed", "open"), default="open"'), "ReadinessScriptTests.G86_RDY19"),
    ("FRDY24", "R6", READINESS, ("    return p.parse_args(join_kid_values(argv, p))", "    return p.parse_args(argv)"), "ReadinessScriptTests.G86_RDY21"),
    # errata G95: R13 tells the Forum's own gate from the edge's
    ("FRDY40", "R13", READINESS, ("            if status == 403 and kind == FORUM_CLOSED:\n                return FAIL, f\"POST {path} answered 403 {FORUM_CLOSED}: the edge is open", "            if False:\n                return FAIL, f\"POST {path} answered 403 {FORUM_CLOSED}: the edge is open"), "ReadinessScriptTests.G95_ENRR1"),
    ("FRDY41", "R13", READINESS, ("        if status == 403 and kind == FORUM_CLOSED:\n            return FAIL, f\"POST {path} answered 403 {FORUM_CLOSED}: the Forum is closed", "        if False:\n            return FAIL, f\"POST {path} answered 403 {FORUM_CLOSED}: the Forum is closed"), "ReadinessScriptTests.G95_ENRR2"),
    ("FRDY42", "R13", READINESS, ('FORUM_CLOSED = "curia/enrol/closed"', 'FORUM_CLOSED = "curia/enrol/closedx"'), "ReadinessScriptTests.G95_ENRR1|ReadinessScriptTests.G95_ENRR2"),
    # errata G88: R15 (the log's discussion posts against the keyword index's)
    ("FRDY25", "R15", READINESS, ("payload->>'kind' NOT IN ('vote', 'verification')", "payload->>'kind' NOT IN ('verification')"), "ReadinessScriptTests.G88_RDY28"),
    ("FRDY26", "R15", READINESS, kill("r15"), "ReadinessScriptTests.G88_RDY29|ReadinessScriptTests.G88_RDY30"),
    ("FRDY27", "R15", READINESS, ('return NOT_CHECKED, f"psql could not count the discussion posts and the indexed posts (exit {run.returncode})"', 'return PASS, f"psql could not count the discussion posts and the indexed posts (exit {run.returncode})"'), "ReadinessScriptTests.G88_RDY31"),
    # errata G94: R16 (the counted standing is whole)
    ("FRDY28", "R16", READINESS, kill("r16"), "ReadinessScriptTests.G94_RDY"),
    ("FRDY29", "R16", READINESS, ("    if cursor < last:\n        return FAIL,", "    if False:\n        return FAIL,"), "ReadinessScriptTests.G94_RDY2"),
    ("FRDY30", "R16", READINESS, ("    if cursor > last:\n        return FAIL,", "    if False:\n        return FAIL,"), "ReadinessScriptTests.G94_RDY2"),
    ("FRDY31", "R16", READINESS, ("    if unkeyed > 0:\n        return FAIL,", "    if False:\n        return FAIL,"), "ReadinessScriptTests.G94_RDY3"),
    ("FRDY33", "R16", READINESS, ('return NOT_CHECKED, f"the ledger covers the log and {moderation} moderation records are keyed; CURIA_EVENTS_POSTGRES is not set', 'return PASS, f"the ledger covers the log and {moderation} moderation records are keyed; CURIA_EVENTS_POSTGRES is not set'), "ReadinessScriptTests.G94_RDY6"),
    ("FRDY34", "R16", READINESS, ('    if audit.returncode not in (0, 7):\n        return NOT_CHECKED, f"lifecycle-audit exit {audit.returncode}: the ledger was not compared with the log"', '    if False:\n        return NOT_CHECKED, f"lifecycle-audit exit {audit.returncode}: the ledger was not compared with the log"'), "ReadinessScriptTests.G94_RDY6"),
    ("FRDY35", "R16", READINESS, ("            if mismatched or unaccounted or ahead:\n                return FAIL,", "            if False:\n                return FAIL,"), "ReadinessScriptTests.G94_RDY5"),
    ("FRDY36", "R16", READINESS, ("            if mismatched or rootless:\n                return FAIL,", "            if False:\n                return FAIL,"), "ReadinessScriptTests.G94_RDY5"),
    ("FRDY37", "R16", READINESS, ("warning = f\"{WARNING}one agent holds {f.get('max', '?')} moderated posts, above 25; each of its decisions checks one signature per post; \"", "warning = \"\""), "ReadinessScriptTests.G94_RDY7"),
    ("FRDY39", "R16", READINESS, ('"R16", "R17", "R18"]', '"R17", "R18"]'), "ReadinessScriptTests.G94_RDY8"),
    # errata G98: exit 9, the head route's exact count, and rows at seq <= 0
    ("FRDY43", "RDY1b|RDY1c", READINESS, ("        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):\n            return 9\n", ""), "python"),
    ("FRDY44", "RDY1b", READINESS, ("        if NOT_CHECKED in statuses:\n            return 8\n        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):\n            return 9\n", "        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):\n            return 9\n        if NOT_CHECKED in statuses:\n            return 8\n"), "python"),
    ("FRDY45", "RDY1b", READINESS, ("        if FAIL in statuses:\n            return 1\n        if NOT_CHECKED in statuses:\n            return 8\n        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):\n            return 9\n", "        if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows):\n            return 9\n        if FAIL in statuses:\n            return 1\n        if NOT_CHECKED in statuses:\n            return 8\n"), "python"),
    ("FRDY46", "RDY6", READINESS, ("warning = f\"{WARNING}one agent holds", "warning = f\"warning: one agent holds"), "python"),
    ("FRDY47", "G98_RDY4", READINESS, ("    if isinstance(doc, dict) and \"current_tree_size\" in doc:", "    if False:"), "ReadinessScriptTests.G98_RDY4"),
    ("FRDY48", "G98_RDY5|G86_RDY15", READINESS, ("            return NOT_CHECKED, f\"psql could not count the events (exit {run.returncode})\"", "            args.db_admin_url = None\n            return check_r12(t, args)"), "ReadinessScriptTests.G98_RDY5|ReadinessScriptTests.G86_RDY15"),
    ("FRDY49", "G98_RDY7", READINESS, ('COUNT_SQL = "SELECT count(*) FROM events WHERE seq > 0"', 'COUNT_SQL = "SELECT count(*) FROM events"'), "ReadinessScriptTests.G98_RDY7"),
    ("FRDY50", "G98_RDY5", READINESS, ("        if current < size:\n", "        if False:\n"), "ReadinessScriptTests.G98_RDY5"),
    ("FRDY51", "G98_RDY4", READINESS, ('"the Forum\'s own count, from GET /v1/log/head, unsigned", True)', '"the Forum\'s own count, from GET /v1/log/head, unsigned", False)'), "ReadinessScriptTests.G98_RDY4"),
    ("FRDY52", "G98_RDY5", READINESS, ("isinstance(current, bool) or not isinstance(current, int) or current < 0", "not isinstance(current, int) or current < 0"), "ReadinessScriptTests.G98_RDY5"),
    ("FRDY53", "G98_DPK", RUNBOOK, ("9 if none failed", "x if none failed"), "arch:DeploymentDocsTests.G98_DPK"),
    # errata G112: R10 reads the audit's report lines (FOFC5 to FOFC11 and FOFC14 of the stage's record)
    ("FRDY54", "OFC6", READINESS, ('        positionless = sum(1 for line in lines if line.startswith("positionless  "))\n        cross_class = sum(1 for line in lines if line.startswith("cross-class  "))', "        positionless = 0\n        cross_class = 0"), "ReadinessScriptTests.OFC"),
    ("FRDY55", "OFC6", READINESS, ("        if positionless or cross_class:", "        if True:"), "ReadinessScriptTests.OFC"),
    ("FRDY56", "OFC6", READINESS, ("            return PASS, (f\"{WARNING}lifecycle-audit exit 0", "            return FAIL, (f\"{WARNING}lifecycle-audit exit 0"), "ReadinessScriptTests.OFC"),
    ("FRDY57", "OFC7", READINESS, ('line.startswith("positionless  "))', 'line.startswith("positionless"))'), "ReadinessScriptTests.OFC"),
    ("FRDY58", "OFC7", READINESS, ('line.startswith("cross-class  "))', '"cross-class" in line)'), "ReadinessScriptTests.OFC"),
    ("FRDY59", "OFC8", READINESS, ("        if NOT_CHECKED in statuses:\n            return 8", "        if NOT_CHECKED in statuses:\n            return 9 if any(s == PASS and r.startswith(WARNING) for _, s, r in self.rows) else 8"), "ReadinessScriptTests.OFC"),
    ("FRDY60", "OFC9", READINESS, ('"and the entry at each log_index with GET <forum>/v1/log/entries/<index>, and hold key announcements until you have read them")', 'f"and the entry at each log_index with GET <forum>/v1/log/entries/<index>, and hold key announcements until you have read them ({(lines[1:2] or [\'\'])[0]})")'), "ReadinessScriptTests.OFC"),
    ("FRDY61", "OFC11", RUNBOOK, ("or R10's report: a `positionless`", "or R9's report: a `positionless`"), "arch:OperatorFirstContactTests.OFC11"),
    # register item 510: R7 over an old head
    ("FRDY62", "R7", READINESS, ('    if wait is None:\n        return NOT_CHECKED, (f"', '    if wait is None:\n        return PASS, (f"'), "python"),
    ("FRDY63", "R7", READINESS, ('    if wait is None:\n        return NOT_CHECKED, (f"', '    if wait is None:\n        return FAIL, (f"'), "python"),
    ("FRDY64", "R7", READINESS, ('    if wait > MAX_UNCOVERED_WAIT:', '    if False:'), "python"),
    ("FRDY65", "R7", READINESS, ('if kind not in ("log.head", "log.key"):', 'if kind != "log.head":'), "python"),
    ("FRDY66", "R7", READINESS, ('    if unreadable is not None:\n        return FAIL,', '    if unreadable is not None:\n        return NOT_CHECKED,'), "python"),
    ("FRDY67", "R7", READINESS, ('text = t.request("GET", f"/v1/log/entries/{index}", limit=ENTRY_LIMIT)', 'text = t.request("GET", f"/v1/log/entries/{index}")'), "python"),
    ("FRDY68", "R7", READINESS, ('    if current > size + ENTRIES_READ:', '    if False:'), "python"),
    ("FRDY69", "R7", READINESS, ('    if wait < -CLOCK_SKEW:', '    if False:'), "python"),
    ("FRDY70", "R7", READINESS, ('    if age < -CLOCK_SKEW:', '    if False:'), "python"),
    ("FRDY71", "R7", READINESS, ('except (ValueError, RecursionError):', 'except ValueError:'), "python"),
    ("FRDY72", "R7", READINESS, ('    if wait is None:\n        return NOT_CHECKED, (f"', '    if wait is None:\n        return PASS, (f"'), "ReadinessScriptTests.G83_RDY7"),
    ("FRDY73", "R7", READINESS, ('    if wait > MAX_UNCOVERED_WAIT:', '    if False:'), "ReadinessScriptTests.G83_RDY7"),
    ("FBD1", "drill", DRILL, ('        report.add("D1", NOT_CHECKED, f"{\', \'.join(missing)} not found on PATH: the drill did not run")', '        report.add("D1", PASS, f"{\', \'.join(missing)} not found on PATH: the drill did not run")'), "python"),
]


def probe(flt):
    if flt.startswith("arch:"):
        run = subprocess.run(
            ["dotnet", "test", "tests/Curia.Architecture.Tests", "-c", "Release", "--no-build", "--filter", "FullyQualifiedName~" + flt[5:]], capture_output=True, text=True, cwd=ROOT, check=False
        )
    elif flt == "python":
        run = subprocess.run([sys.executable, "-m", "unittest", "discover", "-s", HERE, "-p", "test_*.py"], capture_output=True, text=True, cwd=ROOT, check=False)
    else:
        names = "|".join("FullyQualifiedName~" + f for f in flt.split("|"))
        run = subprocess.run(
            ["dotnet", "test", "tests/Curia.Api.Tests", "-c", "Release", "--no-build", "--filter", names], capture_output=True, text=True, cwd=ROOT, check=False
        )
    return run.returncode, run.stdout + run.stderr


def restore(path, keep):
    shutil.copyfile(keep, path)
    now = time.time()
    os.utime(path, (now, now))


def main(argv):
    p = argparse.ArgumentParser()
    p.add_argument("--rows")
    args = p.parse_args(argv)
    wanted = set(args.rows.split(",")) if args.rows else None
    keep = {path: path + ".falsify-keep" for path in (READINESS, DRILL, RUNBOOK)}
    for path, copy in keep.items():
        shutil.copyfile(path, copy)
    survivors, results = [], []
    try:
        for row_id, check, path, mutation, flt in ROWS:
            if wanted and row_id not in wanted:
                continue
            try:
                if isinstance(mutation, tuple) and len(mutation) == 3:
                    text = open(path, encoding="utf-8").read()
                    if mutation[0] not in text:
                        raise RuntimeError(f"{mutation[0]!r} not found")
                    mutated = mutation[2](text)
                else:
                    text = open(path, encoding="utf-8").read()
                    if text.count(mutation[0]) != 1:
                        raise RuntimeError(f"the replacement text occurs {text.count(mutation[0])} times, not once")
                    mutated = text.replace(mutation[0], mutation[1], 1)
                with open(path, "w", encoding="utf-8") as handle:
                    handle.write(mutated)
                code, output = probe(flt)
            except RuntimeError as error:
                results.append((row_id, "NOT APPLIED", str(error)))
                survivors.append(row_id)
                continue
            finally:
                restore(path, keep[path])
            own = any(c in output for c in check.split("|")) or check == "drill"
            if code != 0 and own:
                results.append((row_id, "KILLED", f"{check}: the probe went red and names it"))
            elif code != 0:
                results.append((row_id, "RED FOR ANOTHER REASON", output[-300:].replace("\n", " ")))
                survivors.append(row_id)
            else:
                results.append((row_id, "SURVIVED", f"{check}: the probe stayed green with the check mutated"))
                survivors.append(row_id)
    finally:
        for path, copy in keep.items():
            restore(path, copy)
            os.remove(copy)
    code, output = probe("ReadinessScriptTests.OFC|ReadinessScriptTests.G83_RDY1|ReadinessScriptTests.G83_RDY2|ReadinessScriptTests.G83_RDY12|ReadinessScriptTests.G86_RDY|ReadinessScriptTests.G98_")
    pcode, _ = probe("python")
    results.append(("UNPATCHED", "GREEN" if code == 0 and pcode == 0 else "RED", "the unpatched probes run once after the last restore"))
    for row_id, status, reason in results:
        print(f"{row_id:<10} {status:<24} {reason}")
    return 0 if not survivors and code == 0 and pcode == 0 else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
