# Runbook: the log key is compromised (R12.17)

Audience: the Forum's operator, with the owner of the instance. The **log key** (`CURIA_LOG_SIGNING_KEY_PEM`) signs the heads of
the log. A **head** is a signed statement of how many entries the log holds and of a hash over all of them. It is what a client
keeps to see later that nothing was changed. Written 2026-12-23; the key change and the checks below were run on a throwaway
Forum (register item 504).

**R12.17 is not met.** A new key can be put into use. The old one **cannot be retired**, the successor key signs no statement of
the last trusted size, and the log cannot be cut back to it.

## What a thief with this key can do, and keeps being able to do

A thief with the key can sign any head, for any history. With the database credential too, they can put it in the log, and the
Forum serves it. **After you change the key, a head signed by the old key is still accepted**: the Forum lists every log key it has
ever published, with no end date, and `curia`, `curia verify` and `curia-testis` accept a head under any of them. This was run: after
the change, a head signed with the old key was served and `curia verify` exited 0 on it without a word. The head timer does not
notice it either (`unchanged`).

What still protects a client: it holds the head it saw last, and a history that does not extend that head is reported (exit 6, or exit 8 where the new history is shorter). A client
that holds no head is protected by nothing.

## Steps

`t_c` below is the earliest time the thief may have had the key.

1. **Freeze writes.** Stop the timer and the Forum. This stops reads as well: there is no read-only mode. Run no `curia-operator`
   verb that writes until step 4.

```bash
sudo systemctl stop curia-sign-head.timer curia-sign-head.service
sudo systemctl stop curia-forum
sudo systemctl disable curia-sign-head.timer curia-forum
```

   The `disable` matters: a reboot would otherwise start both again, and the timer would sign with the old key.

   **Then change the database password.** The file that holds the log key holds it too. End the sessions that are already open:

```bash
psql "$OWNER_CONNECTION" -c '\password curia_app'
psql "$OWNER_CONNECTION" -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'curia_app'"
```

   Put the new password in `/etc/curia/forum.env`, `/etc/curia/sign-head.env` and `APP_ROLE_CONNECTION`. Do the same for any other role
   whose password was in either file. If the host itself may be taken, do what follows on a clean host, and follow
   `docs/runbooks/issuer-key-compromise.md` too.

2. **Keep the evidence.** Dump the database (`docs/runbooks/backup-restore.md`, "Backup", without the `curl`) and gather every head
   you saved off the host, and any that invitees or monitors saved. Keep the `GET /v1/log/jwks` body saved at the announcement. List
   the heads in the log. A row's `server_ts` is whatever wrote it: a thief with the database credential can write any time.

```bash
psql "$OWNER_CONNECTION" -c "SELECT seq - 1 AS log_index, server_ts, payload->>'kid' AS kid, payload->'head'->>'tree_size' AS tree_size, payload->'head'->>'root_hash' AS root_hash FROM events WHERE event_type = 'log.head' ORDER BY seq"
```

3. **Name the last trusted head**: the largest head in a copy that **you saved off the host before `t_c`**, on storage the host could
   not change. Go by the date you saved it and never by the time written inside the head: whoever holds the key can write any time
   there. A head someone sends you later is evidence and not an anchor. If you are unsure of `t_c`, take an earlier one. A head that
   exists only in the database proves nothing here. Check that the log still agrees with it. This writes nothing:

```bash
RESTORED_URL="$APP_ROLE_CONNECTION" curia-operator restore-check --log-keys jwks-as-announced.json --source-var RESTORED_URL --retained-head last-trusted-head.json
```

   `retained  tree_size=<n>  agrees` means the first `<n>` entries are the ones that head signed. `verdict  agrees` covers every head
   in the log under the old key, **the thief's too**, so it says nothing about what follows your trusted head. Anything else: stop,
   keep the report, and go to the owner. If entries may have been forged, the remedy is a new log, which is the owner's call.
   **The log cannot be cut back**: it is append-only, and a restore to an earlier copy makes clients with newer heads fail.
4. **Put a new key into use.** Generate it, **back it up**, and put it in `/etc/curia/sign-head.env` (`docs/runbooks/head-timer.md`).
   **`sign-head` signs whatever the log holds, and the signature cannot be taken back.** Run without `--if-grown`, as below, it does
   not stop for a forged row. So first read every entry after the trusted head, with `TRUSTED_SIZE=` set to its `tree_size`, and run the audit:

```bash
psql "$OWNER_CONNECTION" -c "SELECT seq - 1 AS log_index, server_ts, event_type, actor_id, aggregate_id FROM events ORDER BY seq OFFSET $TRUSTED_SIZE"
CURIA_EVENTS_POSTGRES="$APP_ROLE_CONNECTION" curia-operator lifecycle-audit
```

   If there is an entry you cannot account for, or the audit does not exit 0, **do not sign**. Keep the Forum stopped and go to the
   owner of the instance. Otherwise sign one head by hand, **without** `--if-grown`. It publishes the new key first and prints its `kid`:

```bash
openssl ecparam -genkey -name prime256v1 -noout -out log-key.pem
chmod 0600 log-key.pem
CURIA_LOG_SIGNING_KEY_PEM="$(cat log-key.pem)" CURIA_EVENTS_POSTGRES="$APP_ROLE_CONNECTION" curia-operator sign-head --by ops
```

5. **Start again**, then check: `GET /v1/log/jwks` lists both keys and `GET /v1/log/head` names the new `kid`.

```bash
sudo systemctl enable --now curia-forum
sudo systemctl enable --now curia-sign-head.timer
```

   Save the new key set as a second file, `jwks-after-rotation.json`, and keep the old one. Give readiness the new `kid` as
   `--log-kid`. For `restore-check` on a later backup, a file that lists only the new key does not trust the old key's heads, the
   thief's included; a copy from before the change can be checked only with the old one.
6. **Say what happened.** The owner announces the new `kid` and publishes, outside the Forum: that the old key is compromised from
   `t_c`; that no head signed with the old key is to be relied on, except the trusted head published here; and the last trusted head's `tree_size` and `root_hash`, with the
   head itself. **This statement is signed by no Forum key**: no tool makes one, so a reader trusts it as far as they trust the
   channel it came by. A reader who holds the trusted head can check that the new key's head extends it. That shows the entries up to it
   are unchanged and says nothing about later ones. Set `TRUSTED_SIZE=` and
   `NEW_SIZE=` to the two `tree_size` values:

```bash
curl -fsS "https://forum.example/v1/log/consistency?from=$TRUSTED_SIZE&to=$NEW_SIZE" -o consistency.json
curl -fsS https://forum.example/v1/log/head -o new-head.json
curl -fsS https://forum.example/v1/log/jwks -o jwks-after-rotation.json
curia-testis log consistency --proof consistency.json --from-head last-trusted-head.json --to-head new-head.json --log-jwks jwks-after-rotation.json
```

## What is lost

- Heads signed by the old key after `t_c` attest nothing, and nothing marks them. The recovery anchor is only what was kept
  outside the host. With no such head, nothing anchors the history.
- The old key cannot be retired: no log entry says it ended (errata G9; plan D8), and no client can be told through the Forum.
- A thief can still sign heads that every client accepts, for as long as this log lives. The only way out of that is a new log
  under a new origin, which every client and invitee must be told about. No tool does that move.
