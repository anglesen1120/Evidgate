#!/usr/bin/env bash
set -euo pipefail
# One measured burst with everything recorded around it: host condition, table sizes, statement
# statistics, the 1 s sampler, the generator result and the exact-count check.
#   measure.sh <run-name> [events] [window]        exit 1 when the burst or the check failed
# Needs the stack up, seed.sh done and the tokens exported; LOAD_FIXTURE picks another fixture.
cd "$(dirname "$0")/../../.."
name="${1:?usage: measure.sh <run-name> [events] [window]}"
events="${2:-50000}"
window="${3:-60s}"
: "${LOAD_RUN_DIR:?LOAD_RUN_DIR is required}"
stack=scripts/load/stack
out="$LOAD_RUN_DIR/results/$name"
mkdir -p "$out"
rm -f "$out/result.json" "$out/verify.log" # a reused name must not be checked against an old burst

host_condition() {
  printf '%s loadavg=%s\n' "$1" "$(cut -d' ' -f1-3 /proc/loadavg)"
  free -m | sed -n "s/^Mem:/$1 mem_mib total used free shared cache available:/p"
  sed "s/^/$1 io_pressure /" /proc/pressure/io
}

trap 'bash "$stack/sample.sh" stop >/dev/null 2>&1 || true' EXIT
host_condition before >"$out/host.txt"
bash "$stack/stats.sh" reset # also zeroes the inserted-row counters the snapshot reads
bash "$stack/row-size.sh" snapshot "$out/size-before.csv"
bash "$stack/sample.sh" start "$out/sampler"
rc=0
bash "$stack/node26.sh" node scripts/load/dist/main.js burst --host 127.0.0.1:8080 --synthetic-tenant \
  --fixture "${LOAD_FIXTURE:-$LOAD_RUN_DIR/fixture.json}" --events "$events" --window "$window" \
  --output "$out/result.json" || rc=$?
host_condition after_burst >>"$out/host.txt"
printf '==STEP %s burst rc=%s\n' "$name" "$rc"
verify=1
if [ -f "$out/result.json" ]; then
  verify=0
  bash "$stack/verify.sh" "$out/result.json" >"$out/verify.log" 2>&1 || verify=$?
fi
printf '==STEP %s verify rc=%s\n' "$name" "$verify"
bash "$stack/sample.sh" stop
bash "$stack/stats.sh" dump "$out/stats"
bash "$stack/row-size.sh" snapshot "$out/size-after.csv"
bash "$stack/row-size.sh" report "$out/size-before.csv" "$out/size-after.csv" >"$out/row-size.csv"
host_condition after_drain >>"$out/host.txt"
[ "$rc" = 0 ] && [ "$verify" = 0 ]
