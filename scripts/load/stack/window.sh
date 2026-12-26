#!/usr/bin/env bash
set -euo pipefail
# The whole measurement session, in the order the report quotes it: fresh stack and tenants,
# three 50,000-event bursts, one burst per burst tenant alone (contended and free), the refusal
# cases, the carried reads on a scratch database, and a separate traced burst for spans.
# A failing step is recorded and the next one still runs; the exit code says whether any failed.
#   window.sh            expects the generator built (node26.sh npm ci && npm run build)
cd "$(dirname "$0")/../../.."
export LOAD_RUN_DIR="${LOAD_RUN_DIR:-$PWD/.local/load}"
stack=scripts/load/stack
results="$LOAD_RUN_DIR/results"
mkdir -p "$results"
failed=0

step() {
  local name="$1" rc=0
  shift
  "$@" >"$results/$name.log" 2>&1 || rc=$?
  printf '==STEP %s rc=%s loadavg=%s\n' "$name" "$rc" "$(cut -d' ' -f1-3 /proc/loadavg)"
  [ "$rc" = 0 ] || failed=1
}

load_tokens() {
  set -a
  # shellcheck disable=SC1091
  . "$LOAD_RUN_DIR/tokens.env"
  set +a
}

generator() {
  bash "$stack/node26.sh" node scripts/load/dist/main.js "$@" --host 127.0.0.1:8080 --synthetic-tenant
}

# One tenant alone, so the server-side statement times are that tenant's.
solo() {
  local tenant="$1" name="$2"
  jq --arg t "$tenant" '{tenants: [.tenants[] | select(.name == $t)]}' "$LOAD_RUN_DIR/fixture.json" \
    >"$LOAD_RUN_DIR/fixture-$name.json" || return
  LOAD_FIXTURE="$LOAD_RUN_DIR/fixture-$name.json" bash "$stack/measure.sh" "$name" 10000 12s
}

reads() (
  set -a
  # shellcheck disable=SC1091
  . ./.env.dev || exit
  set +a
  export EVIDGATE_READS_OUT="$results/reads"
  trap 'bash scripts/load/reads/run.sh down' EXIT
  bash scripts/load/reads/run.sh up || exit
  bash scripts/load/reads/run.sh run
)

traced() {
  local started ended
  bash "$stack/up.sh" --observability || return
  cp "$LOAD_RUN_DIR/effective-config.txt" "$results/effective-config-traced.txt" || return
  started="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  generator burst --fixture "$LOAD_RUN_DIR/fixture.json" --events 10000 --window 12s \
    --output "$results/traced.json" || return
  # The collector batches spans before it forwards them.
  sleep 20
  ended="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  node "$stack/spans-report.mjs" --start "$started" --end "$ended" --out "$results/spans.json"
}

step up bash "$stack/up.sh" --reset
cp "$LOAD_RUN_DIR/effective-config.txt" "$results/" 2>/dev/null || true
step seed bash "$stack/seed.sh"
load_tokens
for run in run1 run2 run3; do
  step "$run" bash "$stack/measure.sh" "$run" 50000 60s
done
step contended solo org-a contended
step free solo org-b free
step refusals generator refusals --fixture "$LOAD_RUN_DIR/fixture.json" --output "$results/refusals.json"
step reads reads
step traced traced
printf '==DONE failed=%s\n' "$failed"
exit "$failed"
