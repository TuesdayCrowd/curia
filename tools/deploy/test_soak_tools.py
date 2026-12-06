"""Unit tests of tools/deploy/soak.py (errata G106, R11.134): SOK1 to SOK7. Pure: synthetic logs, series and files, no Forum and no database.

Run with: python3 -I tools/deploy/test_soak_tools.py   (the C# wrapper DeployToolsPythonTests runs it, and fails on a non-zero exit or on fewer tests than this file defines)
"""
import importlib.util
import os
import re
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, HERE)
spec = importlib.util.spec_from_file_location("soak", os.path.join(HERE, "soak.py"))
soak = importlib.util.module_from_spec(spec)
spec.loader.exec_module(soak)

T0 = 1_800_000_000.0


def rows(*kinds):
    """(seq, type) rows from a compact spec: H head, K log.key, P post, E enrolment."""
    names = {"H": "log.head", "K": "log.key", "P": "post.accepted", "E": "agent.enrolled"}
    return [(i + 1, names[k]) for i, k in enumerate(kinds)]


def timed(spec_list):
    """(seq, type, wall) with minutes: [('P', 0), ('H', 1), ...]."""
    names = {"H": "log.head", "K": "log.key", "P": "post.accepted", "E": "agent.enrolled"}
    return [(i + 1, names[k], T0 + minutes * 60) for i, (k, minutes) in enumerate(spec_list)]


def ticks(spec_list):
    return [{"wall": T0 + m * 60, "mono": m * 60, "exit": 0, "word": w} for m, w in spec_list]


def samples(n, interval=60, rss=500_000, **extra):
    return [dict({"wall": T0 + i * interval, "mono": 1000 + i * interval, "rss_kb": rss, "events": 100, "head_age_s": 10, "events_since_head": 0}, **extra) for i in range(n)]


class Sok1GrowthOnlyHeads(unittest.TestCase):
    def test_heads_only_after_growth_are_green(self):
        self.assertEqual([], soak.verdict_heads(rows("K", "H", "P", "H", "E", "P", "H")))

    def test_a_head_with_no_growth_since_the_previous_one_is_red_and_names_its_seq(self):
        self.assertEqual([3, 4], soak.verdict_heads(rows("P", "H", "H", "H")))
        self.assertEqual([3], soak.verdict_heads(rows("K", "H", "H")))

    def test_a_log_key_row_between_two_heads_is_not_growth(self):
        self.assertEqual([4], soak.verdict_heads(rows("P", "H", "K", "H")))

    def test_the_first_head_is_exempt(self):
        self.assertEqual([], soak.verdict_heads(rows("H")))
        self.assertEqual([], soak.verdict_heads(rows("K", "H")))

    def test_the_verdict_reads_a_head_signed_on_a_quiet_log_as_red(self):
        data = self.data(timed([("P", 0), ("H", 1), ("H", 20)]), ticks([(15, "signed")]))
        by = {c: s for c, s, _ in soak.final_verdict(data)}
        self.assertEqual("FAIL", by["S1"])

    @staticmethod
    def data(log_rows, tick_rows, sample_rows=None, driver=None, events=None):
        return {"log_rows": log_rows, "ticks": tick_rows, "samples": sample_rows or samples(30), "driver": driver or [{"status": 200, "label": "search"}], "events": events or [], "duration_s": 1800, "forum_errors": 0, "meta": {}}


class Sok2Accounting(unittest.TestCase):
    def test_ticks_equal_signed_unchanged_and_failed_and_signed_equals_the_heads_after_the_first(self):
        ok, line = soak.accounting(ticks([(15, "unchanged"), (30, "signed"), (45, "unchanged")]), rows("K", "H", "P", "H"))
        self.assertTrue(ok, line)
        self.assertIn("3 ticks = 1 signed + 2 unchanged + 0 failed", line)

    def test_a_tick_that_said_signed_and_wrote_no_row_is_red(self):
        ok, _ = soak.accounting(ticks([(15, "signed"), (30, "signed")]), rows("K", "H", "P", "H"))
        self.assertFalse(ok)

    def test_a_head_no_tick_signed_is_red(self):
        ok, _ = soak.accounting(ticks([(15, "unchanged")]), rows("K", "H", "P", "H"))
        self.assertFalse(ok)

    def test_a_failed_tick_is_counted_as_failed(self):
        t = ticks([(15, "unchanged")]) + [{"wall": T0, "mono": 0, "exit": 6, "word": ""}]
        ok, line = soak.accounting(t, rows("K", "H"))
        self.assertTrue(ok)
        self.assertIn("1 failed", line)


class Sok3NonVacuity(unittest.TestCase):
    def test_a_quiet_gap_with_four_unchanged_ticks_then_growth_and_a_head_passes(self):
        log = timed([("P", 0), ("H", 1), ("P", 80), ("H", 90)])
        ok, line = soak.quiet_gap(log, ticks([(15, "unchanged"), (30, "unchanged"), (45, "unchanged"), (60, "unchanged"), (75, "unchanged")]))
        self.assertTrue(ok, line)

    def test_a_run_with_no_such_gap_is_not_checked_never_pass(self):
        log = timed([("P", 0), ("H", 1), ("P", 30), ("H", 31)])
        data = Sok1GrowthOnlyHeads.data(log, ticks([(15, "unchanged"), (30, "signed")]))
        by = {c: s for c, s, _ in soak.final_verdict(data)}
        self.assertEqual("NOT CHECKED", by["S3"])

    def test_a_gap_with_fewer_than_four_ticks_is_not_enough(self):
        log = timed([("P", 0), ("H", 1), ("P", 80), ("H", 90)])
        ok, _ = soak.quiet_gap(log, ticks([(15, "unchanged"), (30, "unchanged"), (45, "unchanged")]))
        self.assertFalse(ok)

    def test_a_gap_that_is_not_followed_by_a_head_is_not_enough(self):
        log = timed([("P", 0), ("H", 1), ("P", 80)])
        ok, _ = soak.quiet_gap(log, ticks([(15, "unchanged"), (30, "unchanged"), (45, "unchanged"), (60, "unchanged")]))
        self.assertFalse(ok)

    def test_the_schedule_leaves_a_gap_for_a_two_hour_and_a_day_long_run(self):
        for duration in (7200, 86400):
            steps = [s["at"] for s in soak.make_schedule(duration) if s["kind"] == "burst"]
            gaps = [b - a for a, b in zip(steps, steps[1:])]
            self.assertTrue(max(gaps) >= 3600 + 900 + 900, f"{duration}: the largest gap between bursts is {max(gaps)} s")


class Sok4VoidTime(unittest.TestCase):
    def test_a_sample_gap_of_two_intervals_is_void(self):
        s = samples(5)
        s[3:] = [dict(x, wall=x["wall"] + 600, mono=x["mono"] + 600) for x in s[3:]]
        total, intervals = soak.void_seconds(s)
        self.assertEqual(1, len(intervals))
        self.assertAlmostEqual(600, total, delta=1)

    def test_a_sleep_is_seen_by_the_wall_clock_alone_and_a_suspension_by_the_monotonic_one(self):
        base = samples(4)
        slept = [dict(x) for x in base]
        slept[2]["wall"] += 1200  # asleep: the wall clock moved, the monotonic one did not
        slept[3]["wall"] += 1200
        self.assertGreater(soak.void_seconds(slept)[0], 1000)
        stopped = [dict(x) for x in base]
        stopped[2]["mono"] += 1200  # a patched wall clock cannot hide it: the monotonic delta shows the gap
        stopped[3]["mono"] += 1200
        self.assertGreater(soak.void_seconds(stopped)[0], 1000)

    def test_void_over_ten_minutes_is_not_checked_with_exit_8(self):
        s = samples(30)
        s[15:] = [dict(x, wall=x["wall"] + 1200, mono=x["mono"] + 1200) for x in s[15:]]
        data = Sok1GrowthOnlyHeads.data(timed([("P", 0), ("H", 1)]), ticks([(15, "unchanged")]), sample_rows=s)
        rows_out = soak.final_verdict(data)
        by = {c: st for c, st, _ in rows_out}
        self.assertEqual("NOT CHECKED", by["S4"])
        self.assertEqual(8, soak.exit_code(rows_out))

    def test_void_under_ten_minutes_is_reported_and_not_fatal(self):
        s = samples(30)
        s[15:] = [dict(x, wall=x["wall"] + 300, mono=x["mono"] + 300) for x in s[15:]]
        total, _ = soak.void_seconds(s)
        self.assertLess(total, soak.VOID_TOTAL_LIMIT_S)
        self.assertGreater(total, 0)


class Sok5StopRule(unittest.TestCase):
    def sample(self, **kw):
        return dict({"head_age_s": 100, "events_since_head": 0, "growth_wait_s": 0, "events": 500, "disk_free_gb": 100, "rss_kb": 500_000, "last_tick_exit": 0}, **kw)

    def test_each_condition_stops_the_driver(self):
        cases = {
            "5xx": (self.sample(), None, {"unprovoked_5xx": 1}),
            "growth waited more than 60 minutes for a head": (self.sample(head_age_s=7000, events_since_head=3, growth_wait_s=3700), None, {}),
            "events": (self.sample(events=9773), None, {}),
            "disk": (self.sample(disk_free_gb=19), None, {}),
            "rss": (self.sample(rss_kb=1_600_000), 500_000, {}),
            "tick exit 5": (self.sample(last_tick_exit=5), None, {}),
            "tick exit 6": (self.sample(last_tick_exit=6), None, {}),
            "driver errors": (self.sample(), None, {"errors": 51}),
        }
        for name, (sample, baseline, drv) in cases.items():
            self.assertIsNotNone(soak.stop_reason(sample, baseline, drv), name)

    def test_a_series_that_breaches_none_runs_to_its_end(self):
        self.assertIsNone(soak.stop_reason(self.sample(), 500_000, {"unprovoked_5xx": 0, "errors": 3}))

    def test_head_age_does_not_fire_on_a_quiet_log(self):
        self.assertIsNone(soak.stop_reason(self.sample(head_age_s=7200, events_since_head=0)), "an old head over no growth is correct")

    def test_an_old_head_over_a_log_that_has_only_just_grown_is_not_late(self):
        # the first rehearsal's finding: an 85-minute-old head and one entry that arrived a minute ago, the timer's next tick due within 15 minutes
        quiet_then_growth = self.sample(head_age_s=5100, events_since_head=4, growth_wait_s=60)
        self.assertIsNone(soak.stop_reason(quiet_then_growth))
        self.assertEqual("PASS", soak.head_age_verdict([quiet_then_growth])[0])
        late = self.sample(head_age_s=7000, events_since_head=4, growth_wait_s=3700)
        self.assertEqual("FAIL", soak.head_age_verdict([late])[0])

    def test_the_rule_names_nothing_it_halts_but_the_driver(self):
        text = open(os.path.join(HERE, "soak.py"), encoding="utf-8").read()
        body = text[text.index("def stop_reason"):text.index("def void_seconds")]
        self.assertNotIn("kill", body)
        self.assertNotIn("SIGSTOP", body)
        supervise = text[text.index("def supervise"):]
        stops = re.findall(r'open\(os\.path\.join\(out, "STOP"\)', supervise)
        self.assertTrue(stops, "the supervisor writes a STOP file that only the driver reads")
        self.assertEqual(0, len(re.findall(r'"STOP"', text[text.index("def watch"):text.index("def drive")])), "the watcher and the ticker never read STOP")

    def test_memory_rule_needs_three_hours_and_a_warm_up_rise_reads_green(self):
        self.assertEqual("NOT CHECKED", soak.rss_verdict(samples(100), 2 * 3600)[0])
        warm = []
        for i in range(24 * 60):
            wall = T0 + i * 60
            rss = 408_000 + min(i, 120) * 1266 if i < 120 else 560_000  # 408 MB to 560 MB across the warm-up, then flat
            warm.append({"wall": wall, "mono": wall, "rss_kb": rss})
        self.assertEqual("PASS", soak.rss_verdict(warm, 24 * 3600)[0], soak.rss_verdict(warm, 24 * 3600)[1])
        leak = [dict(s, rss_kb=560_000 + max(0, i - 240) * 600) for i, s in enumerate(warm)]
        self.assertEqual("FAIL", soak.rss_verdict(leak, 24 * 3600)[0], soak.rss_verdict(leak, 24 * 3600)[1])

    def test_a_step_to_two_and_a_half_times_the_baseline_then_flat_is_red_by_the_end_rule_alone(self):
        # the slope over the last half is flat, so only "the end is above twice the baseline" can fire (FSOK9 survived while the leak test was the only one)
        step = [{"wall": T0 + i * 60, "mono": T0 + i * 60, "rss_kb": 560_000 if i < 6 * 60 else 1_400_000} for i in range(24 * 60)]
        verdict = soak.rss_verdict(step, 24 * 3600)
        self.assertEqual("FAIL", verdict[0], verdict[1])
        self.assertIn("above twice the baseline", verdict[1])


class Sok6Exits(unittest.TestCase):
    def test_a_fail_anywhere_is_1_a_not_checked_alone_is_8_and_nine_is_not_used(self):
        self.assertEqual(1, soak.exit_code([("S1", "FAIL", "x"), ("S2", "NOT CHECKED", "y")]))
        self.assertEqual(8, soak.exit_code([("S1", "PASS", "x"), ("S2", "NOT CHECKED", "y")]))
        self.assertEqual(0, soak.exit_code([("S1", "PASS", "x")]))
        self.assertNotIn("9", re.findall(r"exit_code.*?return (\d)", open(os.path.join(HERE, "soak.py")).read(), re.S))

    def test_the_reasons_echo_no_response_body_and_no_secret(self):
        secret = "Bearer SECRET-TOKEN-8f3a"
        driver = [{"status": 500, "label": "search", "body": secret, "detail": secret, "type": "curia/x"}, {"status": 200, "label": "head"}]
        data = Sok1GrowthOnlyHeads.data(timed([("P", 0), ("H", 1)]), ticks([(15, "signed")]), driver=driver)
        text = soak.render(soak.final_verdict(data), "header")
        self.assertNotIn("SECRET", text)
        self.assertIn("1 unprovoked 5xx", text)

    def test_a_run_with_too_few_requests_is_not_checked_never_pass(self):
        few = [{"status": 200, "label": "search"}] * 10
        self.assertEqual("NOT CHECKED", soak.driver_verdict(few, 7200)[0])
        enough = [{"status": 200, "label": "search"}] * 300
        self.assertEqual("PASS", soak.driver_verdict(enough, 7200)[0])

    def test_a_5xx_the_driver_provoked_is_not_a_failure(self):
        verdict = soak.driver_verdict([{"status": 503, "provoked": True}, {"status": 200}], 10)
        self.assertEqual("PASS", verdict[0])

    def test_expected_refusals_are_counted_separately(self):
        verdict = soak.driver_verdict([{"status": 403, "expected_refusal": True, "label": "budget-refusal"}, {"status": 200}], 10)
        self.assertIn("403*: 1", verdict[1])


class Sok7TickersCommand(unittest.TestCase):
    unit = open(os.path.join(REPO, "deploy", "systemd", "curia-sign-head.service"), encoding="utf-8").read()
    env_example = open(os.path.join(REPO, "deploy", "systemd", "sign-head.env.example"), encoding="utf-8").read()

    def test_the_ticker_runs_exactly_the_units_arguments_behind_the_built_operator(self):
        unit_argv = soak.unit_exec_argv(self.unit)
        self.assertEqual(["sign-head", "--by", "head-timer", "--if-grown"], unit_argv[1:])
        self.assertEqual(["/built/curia-operator"] + unit_argv[1:], soak.ticker_argv(self.unit, "/built/curia-operator"))

    def test_the_environment_holds_the_log_key_and_never_the_declaration_or_operator_acts_key(self):
        names = set(re.findall(r"^([A-Z_]+)=", self.env_example, re.M))
        self.assertEqual({"CURIA_EVENTS_POSTGRES", "CURIA_LOG_SIGNING_KEY_PEM"}, names)
        env = soak.ticker_env('CURIA_EVENTS_POSTGRES=Host=h\nCURIA_LOG_SIGNING_KEY_PEM="-----BEGIN EC PRIVATE KEY-----\nabc\n-----END EC PRIVATE KEY-----"\n')
        self.assertEqual({"CURIA_EVENTS_POSTGRES", "CURIA_LOG_SIGNING_KEY_PEM"}, {k for k in env if k.startswith("CURIA_")})
        self.assertIn("\nabc\n", env["CURIA_LOG_SIGNING_KEY_PEM"], "the multi-line PEM is read whole")
        for forbidden in soak.FORBIDDEN_KEYS:
            with self.assertRaises(ValueError):
                soak.ticker_env(f'CURIA_EVENTS_POSTGRES=x\nCURIA_LOG_SIGNING_KEY_PEM="k"\n{forbidden}="k"\n')

    def test_the_unit_reads_both_the_environment_file_and_the_command(self):
        self.assertIn("EnvironmentFile=/etc/curia/sign-head.env", self.unit)
        self.assertIn("--if-grown", self.unit)


if __name__ == "__main__":
    unittest.main()
