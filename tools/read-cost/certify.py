#!/usr/bin/env python3
"""Apply R11.110's certification rule to a committed grid (errata G90's Status; the figure is the rule applied to grid.json).

    python3 -I tools/read-cost/certify.py tools/read-cost/grid.json [--shape b] [--json]

grid.json holds, per shape, per route (`METHOD pattern`, as the route table spells it), per request variant, per grid size, the raw readings of a
run of the Release Forum (see the file's own `method`): `b` the p95 of each timed run at that size (median of the repetitions' p95s of one run),
`a` the p95s of the 1,000-event baseline runs taken immediately around them, and `rendered` (a page's item count, the shape).

The rule, fixed before the data:
  added(size) = median(b) - mean(a)                        (a size-1,000 cell is the baseline: added 0)
  a cell is VALID only if the bracket (max(a) - min(a)) is at most `bracket_ms`, and, for a variant that states a pinned `rendered` count,
  its rendered count is within 15 percent of the baseline's (the shape guard: a page that grew is not the same request)
  a variant PASSes at a size iff its cell is valid and added <= `rule_ms`; a missing cell is NOT CERTIFIED, never a pass
  the certified size is the largest grid size such that every certifying variant passes at it AND at every smaller grid size
Nothing between two measured sizes was measured, and no sum of component p95s certifies.

Two rules are kept (`--rule`), and the amended one certifies:
  as-written  the rule above: a cell whose baseline bracket is wider than `bracket_ms` is NOT CERTIFIED (the brief's rule; it gives 5,005 for shape b)
  amended     (the owner's decision of 2026-11-30, errata G90) the same, except that a cell whose bracket stays wider than `bracket_ms` after its
              re-measurements counts as PASSING only if it passes even against the LOWEST baseline of its bracket: median(b) - min(a) <= rule_ms.
              That gives the largest added figure a wide bracket allows, so the rule stays conservative; a wide cell that fails that test is NOT CERTIFIED
              and is never counted. A cell whose bracket is within `bracket_ms` is judged as before. The shape guard applies to a wide cell as to any.
"""
import argparse
import json
import statistics
import sys

REFUSED = "REFUSED"
NOT_CERTIFIED = "NOT CERTIFIED"


AS_WRITTEN = "as-written"
AMENDED = "amended"


def cell_verdict(cell, base_cell, rule_ms, bracket_ms, pinned, rule=AMENDED):
    """(status, added, note) for one cell of a variant against its size-1,000 cell."""
    if cell is None:
        return NOT_CERTIFIED, None, "no row"
    b, a = cell.get("b"), cell.get("a")
    if not b or not a:
        return NOT_CERTIFIED, None, "no readings"
    spread = max(a) - min(a)
    wide = spread > bracket_ms
    if wide and rule == AS_WRITTEN:
        return NOT_CERTIFIED, None, f"bracket {spread:.1f} ms wider than {bracket_ms}"
    if pinned and base_cell is not None:
        base_rendered, rendered = base_cell.get("rendered"), cell.get("rendered")
        if base_rendered is None or rendered is None or abs(rendered - base_rendered) > 0.15 * base_rendered:
            return REFUSED, None, f"rendered {rendered} against the baseline's {base_rendered}: not the same request"
    if wide:
        lowest = statistics.median(b) - min(a)
        if lowest <= rule_ms:
            return "PASS", lowest, f"bracket {spread:.1f} ms wider than {bracket_ms}: passes against its lowest baseline"
        return NOT_CERTIFIED, lowest, f"bracket {spread:.1f} ms wider than {bracket_ms}: fails even against its lowest baseline"
    added = statistics.median(b) - statistics.fmean(a)
    return ("PASS" if added <= rule_ms else "FAIL"), added, ""


def certify_shape(shape, rule_ms, bracket_ms, baseline_size, rule=AMENDED):
    sizes = [s["size"] for s in shape["sizes"]]
    rows = []  # (route, variant, size, status, added, note)
    for route, entry in shape["routes"].items():
        for name, variant in entry["variants"].items():
            if not variant.get("certifies", True):
                continue
            pinned = variant.get("pinned", False)
            base = variant["sizes"].get(str(baseline_size))
            for size in sizes:
                cell = variant["sizes"].get(str(size))
                if size == baseline_size:
                    ok = cell is not None and bool(cell.get("b"))
                    status, added, note = ("PASS", 0.0, "") if ok else (NOT_CERTIFIED, None, "no row")
                else:
                    status, added, note = cell_verdict(cell, base, rule_ms, bracket_ms, pinned, rule)
                rows.append((route, name, size, status, added, note))
    certified = None
    binding = []
    for size in sizes:
        failing = [r for r in rows if r[2] == size and r[3] != "PASS"]
        if failing:
            binding = failing
            break
        certified = size
    return certified, binding, rows



def main(argv):
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("grid")
    p.add_argument("--shape")
    p.add_argument("--json", action="store_true")
    p.add_argument("--rule", choices=[AMENDED, AS_WRITTEN, "both"], default=AMENDED)
    args = p.parse_args(argv)
    with open(args.grid, encoding="utf-8") as handle:
        grid = json.load(handle)
    rule_ms, bracket_ms, baseline = grid.get("rule_ms", 25), grid.get("bracket_ms", 3.0), grid.get("baseline_size", 1000)
    rules = [AMENDED, AS_WRITTEN] if args.rule == "both" else [args.rule]
    out = {}
    for rule in rules:
        result = {}
        for name, shape in grid["shapes"].items():
            if args.shape and name != args.shape:
                continue
            certified, binding, rows = certify_shape(shape, rule_ms, bracket_ms, baseline, rule)
            result[name] = {"certified": certified, "binding": [{"route": r[0], "variant": r[1], "size": r[2], "status": r[3], "added": r[4], "note": r[5]} for r in binding]}
            if not args.json:
                top = f"[{rule}] shape {name}: certified {certified}" if certified is not None else f"[{rule}] shape {name}: certified NOTHING"
                print(top)
                for r in binding:
                    added = "-" if r[4] is None else f"{r[4]:+.1f} ms"
                    print(f"  first failing size {r[2]}: {r[0]} [{r[1]}] {r[3]} {added} {r[5]}".rstrip())
        out[rule] = result
    if args.json:
        print(json.dumps(out[rules[0]] if len(rules) == 1 else out, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
