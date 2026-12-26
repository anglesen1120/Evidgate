#!/usr/bin/env bash
set -euo pipefail
# Starts or stops the one-second sampler (sampler.mjs) for a measurement.
#
# usage: scripts/load/stack/sample.sh start <output-dir>   writes samples.csv, samples.jsonl
#        scripts/load/stack/sample.sh stop                 stops the sampler this directory started
# The sampler is one extra superuser psql session on the load database and one /metrics read
# per second; that is its whole cost, and it is part of every measurement taken with it.

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

PID_FILE="$EVG_PID_DIR/sampler.pid"

sampler_pid() {
  local pid
  pid="$(cat "$PID_FILE" 2>/dev/null || true)"
  if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
    printf '%s\n' "$pid"
  fi
}

start() {
  local out="${1:?usage: sample.sh start <output-dir>}"
  lg_prepare_dirs
  [ -z "$(sampler_pid)" ] || die "a sampler is already running (pid $(sampler_pid)); sample.sh stop first"
  evg_load_env || die "$EVG_ENV_FILE is missing; run up.sh first"
  mkdir -p "$out"
  nohup node "$SCRIPT_DIR/sampler.mjs" --out "$out" --pids "$EVG_PID_DIR" \
    --pg-container "$EVG_PG_CONTAINER" \
    --metrics-url "http://127.0.0.1:${EVIDGATE__API__MANAGEMENTPORT:-8082}/metrics" \
    >>"$out/sampler.log" 2>&1 &
  echo $! >"$PID_FILE"
  info "sampler started (pid $!), writing $out/samples.csv"
}

stop() {
  local pid
  pid="$(sampler_pid)"
  [ -n "$pid" ] || { info "no sampler running"; return 0; }
  kill -TERM "$pid"
  while kill -0 "$pid" 2>/dev/null; do sleep 0.2; done
  rm -f "$PID_FILE"
  info "sampler stopped"
}

case "${1:-}" in
  start) shift; start "$@" ;;
  stop) stop ;;
  *) die "usage: sample.sh start <output-dir> | stop" ;;
esac
