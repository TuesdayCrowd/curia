#!/bin/bash
# fault.sh status | vector-on | vector-off | insert-on | insert-off | log-on | log-off | cut-on <p> | cut-off | hold-on <seconds> <name> | hold-off <name> | all-off
# Faults are REVOKE/GRANT on the throwaway database's events and post_embeddings tables for FH_ROLE, plus the proxy's mode file.
# Nothing else: no server setting, no backend termination, no role limit, no restart.
# Needs FH_DB and FH_ROLE (see common.sh); refuses (exit 2, nothing touched) unless they pass check_pair.
set -euo pipefail
. "$(dirname "$0")/common.sh"
check_pair
act=${1:-status}
PSQL="psql -d $FH_DB -v ON_ERROR_STOP=1 -q"
log(){ echo "$(now_ms) $1 $FH_DB" >> "$FH_DIR/faults.log"; }
priv(){ psql -d "$FH_DB" -Atc "select has_table_privilege('$FH_ROLE','public.$1','$2')"; }
# R11.6 (add.), errata G69: INSERT on events is a grant on the columns the Forum supplies and never seq (db/0006), so it is read and restored by
# column. A table-level read (has_table_privilege INSERT) is false on a migrated database, and a table-level restore re-opens the hole.
# The column list is read from the database, never written here (F-B1: a list of eight went stale when db/0011 added a ninth, and `status` then said "original"
# over a database in which every write failed 42501). The Forum supplies every column of events but seq, so the list is the table's columns without seq,
# in the order the migrations made them; a later migration that adds one needs no edit here.
evcols(){ psql -d "$FH_DB" -Atc "select column_name from information_schema.columns where table_schema='public' and table_name='events' and column_name<>'seq' order by ordinal_position"; }
evcollist(){ evcols | paste -sd, - | sed 's/,/, /g'; }
colpriv(){ psql -d "$FH_DB" -Atc "select has_column_privilege('$FH_ROLE','public.events','$1','INSERT')"; }
# "ok" only if both halves hold: every column the Forum supplies is insertable and seq is not.
events_insert(){ local c cols; cols=$(evcols); [ -n "$cols" ] || { echo "no-columns"; return; }; for c in $cols; do [ "$(colpriv $c)" = "t" ] || { echo "no($c)"; return; }; done; [ "$(colpriv seq)" = "f" ] && echo "ok" || echo "seq-writable"; }
# The write itself, as the role, in a transaction that is rolled back: an INSERT ... SELECT of no rows (nothing is appended, no sequence value is taken)
# whose privileges are checked up front exactly as a real append's are. Prints nothing and returns 0 when the role may write every column the Forum supplies.
write_probe(){
  local list sel; list=$(evcollist); [ -n "$list" ] || { echo "events has no columns to probe"; return 0; }
  sel=$(psql -d "$FH_DB" -Atc "select string_agg('null::' || format_type(atttypid, atttypmod), ', ' order by attnum) from pg_attribute where attrelid='public.events'::regclass and attnum>0 and not attisdropped and attname<>'seq'")
  psql -d "$FH_DB" -v ON_ERROR_STOP=1 -q -c "begin; set local role \"$FH_ROLE\"; insert into public.events ($list) select $sel where false; rollback" 2>&1 >/dev/null | head -1 | sed 's/^psql: //' || true
  return 0
}
mk(){ "$FH_SRC/mark.sh" "$1" > /dev/null; }
privs(){ local s="" p; for p in SELECT INSERT UPDATE DELETE; do s="$s$(priv "$1" $p)"; done; echo "$s"; }
status(){
  local rc=0 open="" mode on off rest last ts age pair probe
  echo "db=$FH_DB role=$FH_ROLE"
  for t in events post_embeddings; do
    printf "%s:" $t; for p in SELECT INSERT UPDATE DELETE; do
      if [ "$t$p" = "eventsINSERT" ]; then printf " INSERT(every column but seq)=%s" "$(events_insert)"; else printf " %s=%s" $p "$(priv $t $p)"; fi
    done; echo
  done
  mode=$(cat "$FH_DIR/pgproxy.mode" 2>/dev/null || echo passthru)
  echo "proxy: mode=$mode $("$FH_SRC/proxy.sh" status 2>&1 | head -1)"
  [ "$(priv events SELECT)$(priv events UPDATE)$(priv events DELETE)" = "tff" ] && [ "$(events_insert)" = "ok" ] || { open="$open events(log-or-insert:$(events_insert))"; rc=1; }
  # the grants read right is not yet the writes working: the probe appends nothing and says what the database answers
  probe=$(write_probe); [ -z "$probe" ] || { open="$open events(write-probe: $probe)"; rc=1; }
  [ "$(privs post_embeddings)" = "tttf" ] || { open="$open post_embeddings(vector)"; rc=1; }
  [ "$mode" = "passthru" ] || { open="$open proxy($mode)"; rc=1; }
  # which window was opened, and for how long (from faults.log; the privileges above are the truth)
  for pair in "vector-on:vector-off" "insert-on:insert-off" "log-on:log-off" "cut-on:cut-off" "hold-on:hold-off"; do
    on=${pair%%:*}; off=${pair#*:}
    last=$(awk -v on="$on" -v off="$off" '$2==on||$2==off||$2=="all-off"{l=$0} END{print l}' "$FH_DIR/faults.log" 2>/dev/null || true)
    case "$last" in *" $on "*) ts=${last%% *}; age=$(( ($(now_ms) - ts) / 1000 )); echo "  open: $on for ${age}s"; [ $age -gt 480 ] && echo "  WARNING over 8 minutes: $on";; esac
  done
  if [ $rc -ne 0 ]; then echo "FAULT OPEN:$open"; else echo "original: events SELECT + INSERT on every column but seq (a rolled-back probe write succeeds), post_embeddings SELECT+INSERT+UPDATE, proxy passthru"; fi
  return $rc
}
case $act in
status) status; exit $? ;;
vector-on)  mk v-open;  $PSQL -c "REVOKE INSERT, UPDATE ON post_embeddings FROM $FH_ROLE"; log vector-on; echo "vector-on" ;;
vector-off) $PSQL -c "GRANT INSERT, UPDATE ON post_embeddings TO $FH_ROLE"; log vector-off; mk v-close; echo "vector-off" ;;
insert-on)  mk c2-open; $PSQL -c "REVOKE INSERT ON events FROM $FH_ROLE"; log insert-on; echo "insert-on" ;;
insert-off) $PSQL -c "GRANT INSERT ($(evcollist)) ON events TO $FH_ROLE"; log insert-off; mk c2-close; echo "insert-off" ;;
log-on)     mk l-open;  $PSQL -c "REVOKE SELECT ON events FROM $FH_ROLE"; log log-on; echo "log-on" ;;
log-off)    $PSQL -c "GRANT SELECT ON events TO $FH_ROLE"; log log-off; mk l-close; echo "log-off" ;;
cut-on)
  p=${2:-}; python3 -I -c "import sys;v=float(sys.argv[1]);assert 0<v<=1" "$p" 2>/dev/null || { echo "usage: fault.sh cut-on <p> with 0 < p <= 1" >&2; exit 2; }
  mk c1-open; "$FH_SRC/proxy.sh" p "$p" >/dev/null; log "cut-on"; echo "cut-on p=$p" ;;
cut-off) "$FH_SRC/proxy.sh" mode passthru >/dev/null; log cut-off; mk c1-close; echo "cut-off" ;;
hold-on)
  # A late commit: every simple-query COMMIT through the proxy is held <seconds>, then forwarded even if the client has gone.
  hs=${2:-}; hn=${3:-}
  python3 -I -c "import sys;v=float(sys.argv[1]);assert 0<v<=900" "$hs" 2>/dev/null || { echo "usage: fault.sh hold-on <seconds> <name> with 0 < seconds <= 900" >&2; exit 2; }
  [[ "$hn" =~ ^[a-z0-9]+$ ]] || { echo "usage: fault.sh hold-on <seconds> <name> (name: lower-case letters and digits)" >&2; exit 2; }
  # The proxy has one mode file: a hold would replace any other mode (cutcommit, dropcancel, another hold) without a word.
  cur=$(cat "$FH_DIR/pgproxy.mode" 2>/dev/null || echo passthru)
  [ "$cur" = "passthru" ] || die "proxy mode is '$cur', not passthru (the modes are exclusive); turn it off first"
  mk "$hn-open"; "$FH_SRC/proxy.sh" mode "delaycommit:$hs" >/dev/null; echo "$(now_ms) hold-on $FH_DB $hn delaycommit:$hs" >> "$FH_DIR/faults.log"; echo "hold-on delaycommit:$hs $hn" ;;
hold-off)
  hn=${2:-}; [[ "$hn" =~ ^[a-z0-9]+$ ]] || { echo "usage: fault.sh hold-off <name>" >&2; exit 2; }
  cur=$(cat "$FH_DIR/pgproxy.mode" 2>/dev/null || echo passthru)
  case "$cur" in delaycommit:*) ;; *) die "no hold is on (proxy mode is '$cur')";; esac
  last=$(awk '$2=="hold-on"||$2=="hold-off"{l=$0} END{print l}' "$FH_DIR/faults.log" 2>/dev/null || true)
  case "$last" in *" hold-on $FH_DB $hn "*) ;; *) die "the open hold was not opened under the name '$hn'";; esac
  "$FH_SRC/proxy.sh" mode passthru >/dev/null; echo "$(now_ms) hold-off $FH_DB $hn" >> "$FH_DIR/faults.log"; mk "$hn-close"; echo "hold-off $hn" ;;
all-off)
  $PSQL -c "GRANT INSERT, UPDATE ON post_embeddings TO $FH_ROLE" -c "GRANT INSERT ($(evcollist)) ON events TO $FH_ROLE" -c "GRANT SELECT ON events TO $FH_ROLE"
  "$FH_SRC/proxy.sh" mode passthru >/dev/null
  log all-off; status; exit $? ;;
*) echo "usage: fault.sh status|vector-on|vector-off|insert-on|insert-off|log-on|log-off|cut-on <p>|cut-off|hold-on <seconds> <name>|hold-off <name>|all-off" >&2; exit 2 ;;
esac
