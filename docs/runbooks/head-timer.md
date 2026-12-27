# Runbook: the head timer (errata G67, G68, G70, R6.63, R12.18)

Audience: the Forum's operator. The Forum never holds the log key (R11.7), so a head is signed by the operator tool, on a
schedule, by a process that holds that one key. The units are `deploy/systemd/curia-sign-head.service`,
`deploy/systemd/curia-sign-head.timer` and `deploy/systemd/curia-alert.service` (a stub), with the environment file's shape in
`deploy/systemd/sign-head.env.example`. A probe (`DeploymentDocsTests` DPK5) reads them against the operator's own `--help`.
`systemd-analyze verify` was run on them on 2026-11-26 in a Linux VM (systemd 255, with a stub at the `ExecStart` path) and exited 0 with no output; their behaviour
on a Linux host (a start, `OnFailure=`, `LimitCORE`, the multi-line PEM) was **not** run. The Forum's own unit is `deploy/systemd/curia-forum.service`, held by DPK10.

## What the timer runs

```
curia-operator sign-head --by head-timer --if-grown
```

`--if-grown` (R6.63) signs only when an entry other than `log.head` and `log.key` follows the latest head this tool signed;
otherwise it prints `unchanged`, appends nothing and **exits 0**, so a timer does not grow the log by its own output. The cadence
is fifteen minutes, a quarter of R6.24's 60-minute ceiling, so one missed run is not a breach; `Persistent=true` runs a missed one
on the next boot.

| Exit | Meaning | The timer's unit |
|---|---|---|
| 0 | signed a head, or `unchanged` | success; `unchanged` is **not** a failure |
| 5 | the Forum's store could not complete the verb (`curia/store/unavailable`) | fails; **read the log before running it again** (what was appended, if anything, is not known); `sign-head` re-reads and re-signs, so it is safe to run again |
| 6 | **the stall**: a lifecycle row or an operator-act row the Forum does not honour follows the latest head | fails, and **alarms** |
| 3 | the environment holds a key `sign-head` must not run with (R12.18), or the log key is unusable | fails |

**Exit 6 is deliberate and is not retried.** A head over a row that verifies under no published key cannot be taken back: the log is
append-only and clients retain the heads they have seen. While it holds, every run signs nothing and the head ages (readiness R7 goes
red once the head is older than its bound and an entry has waited more than an hour under no head). What clears it is a person: read the rows with `lifecycle-audit`, decide, and sign a head by hand
without `--if-grown`, which covers them:

```bash
CURIA_EVENTS_POSTGRES="$APP_ROLE_CONNECTION" curia-operator lifecycle-audit
```

It reads the whole log, reads no key, writes nothing, prints `honoured <h>  skipped <n>` and one line per skipped row (the first 100,
never a payload member), and exits 7 when any row is skipped. A forged second `agent.enrolled` root is such a row and stalls the timer
while it follows the latest head; the first planted root is still honoured (G80), so read the audit's lines and not only its count.

The behaviour of `unchanged` and of exit 6 is held by existing tests, which this runbook cites by name so that a rename fails DPK5:
`R6_63_HSU8_IfGrownSignsNothingOnALogThatHasNotGrown` (a second run on a quiet log signs nothing and exits 0) and
`LRV15_AfterAPlainSignHeadCoversAForgedRowTheNextIfGrownRuns_Control` (the plain run that covers a forged row, and the next
`--if-grown` run after it). The stall itself is `VerifiedStopAndAuditTests` and `OperatorActsOperatorTests`.

## The environment

The unit's `EnvironmentFile` holds `CURIA_EVENTS_POSTGRES` and `CURIA_LOG_SIGNING_KEY_PEM`, and **neither the declaration key nor the
operator-acts key**: `curia-operator` refuses, exit 3, an environment that holds one (R12.18: the key that signs heads is held by an
unattended process, and the other two are held where none can read them). The file is mode 0600, owned by the timer's user. A PEM
spans lines; `systemd.exec(5)` allows a double-quoted value to span lines, which is **read and not run here**: check what the unit
sees with `systemctl show` on a copy that holds no real key, and never print the real value to a shared terminal. `LimitCORE=0` is set
because a core of this process holds the log key.

## Installing it

**The operator runs these steps** (Start order, steps 6 and 7 of `docs/runbooks/hosted-instance.md`). The log key is generated and **backed up before** this run, because the first `sign-head`
publishes it (`docs/runbooks/operator-keys.md`: the declaration and operator-acts keys are published before this, in step 5). The first head is signed by hand, so that the log key is published and the first head is read by a person; it prints the log key's `kid`, which the owner announces:

The key is set for that one command (`docs/runbooks/operator-keys.md`), and `APP_ROLE_CONNECTION` is in `docs/runbooks/hosted-instance.md`, "The environment":

```bash
CURIA_LOG_SIGNING_KEY_PEM="$(cat log-key.pem)" CURIA_EVENTS_POSTGRES="$APP_ROLE_CONNECTION" curia-operator sign-head --by ops
```

Then install the two units, and your alert unit under the name `curia-alert.service` (`OnFailure=` names it; the shipped stub only logs), and enable the timer:

```bash
sudo cp deploy/systemd/curia-sign-head.service deploy/systemd/curia-sign-head.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now curia-sign-head.timer
```

**`curia-alert.service` alerts no one.** It writes one line to the journal and says so in its description. A stub that claimed to alert
would be a probe that passes with nothing behind it. Supply a unit of your own under that name (a pager, a mail, a chat hook), or point `OnFailure=` at it. Until you do, nobody is told that heads have stopped, except by readiness R7 (`tools/deploy/readiness.py`), which fails
from outside when the head is older than its bound and an entry has waited more than an hour under no head. On a quiet log it reads NOT CHECKED: from outside, a stopped timer
and one with nothing to sign look the same. A monitor that runs R7 alone (`--only R7`) must read the R7 line and not the exit code: every check it left out is NOT CHECKED, so a PASS and a
NOT CHECKED both exit 8.

## The soak: a developer gate, and what it has and has not shown (errata G106, R11.134, D130)

`tools/deploy/soak.py` runs the timer's command for a real stretch of time on a throwaway Forum and judges it **from the log and the database, never from the timer's own account**. It is a developer gate with a dated record and not a CI
test, and it is never compressed or given a faked clock: the trailing-24-hour budget windows rolling off, the token and nonce renewals, `authn_replay`'s expiry, a slow leak and sleep all need real time (the Forum has no clock override in Production).

- It runs **the verb under a supervisor, not the unit**: the exact `ExecStart` argument vector of `deploy/systemd/curia-sign-head.service` (`curia-operator sign-head --by head-timer --if-grown`) at the unit's `*:0/15` wall-clock cadence, with an environment file of
  the unit's shape (mode 0600; the log key and the connection and nothing else, R12.18) and a database role that is not the Forum's. **Not shown:** `Persistent=`, `RandomizedDelaySec=`, `OnFailure=`, `LimitCORE=0`, `ProtectSystem=strict`, an OS user, and
  systemd's own multi-line `EnvironmentFile` parse. The verdict's first line says which was run.
- **The verdict** (`soak.py verdict`) is: every head after the first follows growth by an entry other than `log.head` and `log.key` (R6.63, read from the log); ticks run = signed + unchanged + failed and signed = the heads after the first; the run held a quiet gap of at least 60 minutes with four
  `unchanged` ticks followed by growth and a head (otherwise `NOT CHECKED`: an `unchanged` that could not have been broken is not evidence); no `5xx` at the driver and no `Error` in the Forum's own log; the time is not void (a suspended or sleeping machine makes an interval void, over 10 minutes in
  total the run is `NOT CHECKED` and must be run again, never a pass); no entry that no head covers waiting more than 60 minutes for one (a head over a quiet log may be any age); the restart's time to the open port and `vector_pending` 0; the growth of `authn_replay`, `authn_dpop_nonces` and `agent_posture` as numbers; and the Forum's memory (warm-up of the first 2 hours excluded,
  baseline from hours 2 to 3; a run under 3 hours is `NOT CHECKED` for this row). Exit 0 only if every row passed, 1 on any failure, 8 if none failed and one could not be judged.
- **The stop rule** halts the load driver only, never the Forum, the timer or Postgres, so that the state at the stop is the evidence.
- **Rehearsed first.** On 2026-12-05 and 2026-12-06 four two-hour runs on one arm64 laptop (the shipped verb under the supervisor, real time, a Forum with the real embedding model on a throwaway database; one launch in parallel for each arm) read the verdict **green** (every row PASS except the memory row, which is `NOT CHECKED` under 3 hours by rule, so exit 8) on the shipped verb,
  and **red** on the three faults it must catch: a patched operator that always signs (`S1` FAIL, exit 1), a ticker stopped across growth (`S7` FAIL, exit 1) and every process suspended for 20 minutes (`S4` `NOT CHECKED`, exit 8, never a pass). The first rehearsal found a defect in the verdict itself: it read a head's own age over a quiet log
  as late, and so failed a correct timer (a head 85 minutes old, an entry one minute old); the row now reads the wait of the oldest entry no head covers.
- **Soaked for 24 hours on 2026-12-25 and 2026-12-26: green, exit 0, all 11 rows PASS** (`main` at `85842b53`, one arm64 laptop on power and held awake, the shipped verb under the supervisor, a real 24.04-hour clock, one planned restart at hour 12). 96 ticks: 6 signed, 90 with nothing to sign,
  0 failed. The longest quiet gap was 345 minutes, and growth after it got a head. 27,122 requests met no `5xx`, and the Forum logged no error. The restarted Forum opened its port in 2.2 s. Memory was 659 MiB in hours 2 to 3 and 744 MiB at the end, with no upward trend over the last half (fitted slope -19 MB a day).
  The replay and nonce tables stayed small (`authn_replay` 18 rows at hours 12 and 24). **What it does not show:** a busy or large Forum (about one request every three seconds; the log grew from 3,002 to 3,088 events), one process running longer than about 12 hours (the restart starts a new one), or a day under systemd.
- **The real units ran on 2026-12-24** on a throwaway Debian 13 VM, for hours and not a day: `curia-sign-head.timer` fired by itself and ran its service, a run broken on purpose started the `OnFailure=` unit, and the Forum's and the timer's units came back after a reboot.
