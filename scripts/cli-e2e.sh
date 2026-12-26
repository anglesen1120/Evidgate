#!/usr/bin/env bash
set -euo pipefail
# Proves the built CLI end to end against a local stack, from the Playwright fixture run in
# fixtures/playwright-reporter/ci-shards:
#   leg A  catalog push, manifest, run, events, artifact, finalize, gate; then all of it again
#   leg B  the Api is down for 60s during `events send`, which retries until it is back
#   leg C  the Api stays down past the send deadline; the spool survives and is resent
# It needs Linux, docker, Node 26, the .NET SDK, jq and a built checkout (it names the build
# command when an artifact is missing). It uses its own compose project on the dev ports,
# refuses another stack's containers or held ports, and removes everything it created.
#
# usage: scripts/cli-e2e.sh [--keep] [--again] [--help]
#   --keep   leave the stack, its processes and the scratch directory; the next run without
#            --again removes the stack
#   --again  run the fixture job once more on the stack a --keep run left: every event must
#            be a duplicate and no row may be added

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=cli-e2e/env.sh
. "$SCRIPT_DIR/cli-e2e/env.sh"
# shellcheck source=cli-e2e/stack.sh
. "$SCRIPT_DIR/cli-e2e/stack.sh"
# shellcheck source=cli-e2e/legs.sh
. "$SCRIPT_DIR/cli-e2e/legs.sh"

keep=false
again=false
CE_STATE=""
CE_BG_PID=""

cleanup() {
  local status=$?
  trap - EXIT
  set +e
  if [ -n "$CE_BG_PID" ]; then
    evg_kill_tree "$CE_BG_PID" KILL
  fi
  if [ "$keep" = true ]; then
    ce_info "kept: compose project $CE_COMPOSE_PROJECT, logs $EVG_LOG_DIR, scratch $CE_STATE"
  else
    if ! ce_stack_down; then
      ce_info "teardown left something behind"
      [ "$status" -ne 0 ] || status=1
    fi
    if [ -n "$CE_STATE" ]; then
      rm -rf -- "$CE_STATE" "$CE_BASE/kept.env"
    fi
  fi
  ce_info "exit $status"
  exit "$status"
}

# Ports and docker are checked before anything is created.
ce_setup() {
  ce_require_tools
  ce_require_artifacts
  umask 077
  mkdir -p "$CE_BASE" "$EVG_LOG_DIR" "$EVG_PID_DIR"
  exec 9>"$CE_BASE/lock"
  flock -n 9 || ce_die "another cli-e2e run holds $CE_BASE/lock"
  # Settings of the caller's shell must not reach the CLI or the reporter.
  unset EVIDGATE_ENV EVIDGATE_DEV_TOKEN EVIDGATE_API_TOKEN EVIDGATE_INGEST_TOKEN \
    EVIDGATE_SEND_DEADLINE EVIDGATE_SPOOL_MAX_BYTES
  ce_load_env
  if [ "$again" = true ]; then
    ce_attach
    return 0
  fi
  rm -f -- "$EVG_LOG_DIR"/*.log
  ce_preflight
  rm -rf -- "$CE_BASE"/state.* "$CE_BASE/kept.env"
  CE_STATE="$(mktemp -d "$CE_BASE/state.XXXXXX")"
}

# What a later --again needs: the scratch directory, the token and leg A's answers.
ce_save_kept() {
  local name
  for name in CE_STATE CE_INGEST CE_ENVIRONMENT CE_REVISION CE_CASES CE_CASE_IDS \
    CE_RUN_A CE_MANIFEST_A CE_ARTIFACT CE_EVALUATION_A; do
    printf '%s=%q\n' "$name" "${!name}"
  done >"$CE_BASE/kept.env"
}

# Takes over the stack of a --keep run; nothing is started or seeded.
ce_attach() {
  local pid_file
  [ -f "$CE_BASE/kept.env" ] || ce_die "no kept stack; run scripts/cli-e2e.sh --keep first"
  # shellcheck disable=SC1091 # written by ce_save_kept
  . "$CE_BASE/kept.env"
  for pid_file in "$EVG_PID_DIR"/*.pid; do
    [ -f "$pid_file" ] && CE_PIDS+=("$(cat "$pid_file")")
  done
  # shellcheck disable=SC2034 # read by stack.sh
  CE_STACK_OWNED=true
  ce_wait_ready api "$CE_API_URL/internal/health/ready"
  ce_wait_ready worker "http://127.0.0.1:$CE_WORKER_PORT/internal/health/ready"
}

ce_fresh_run() {
  ce_stack_up
  # shellcheck disable=SC2034 # read by legs.sh
  CE_INGEST="$(CE_API_URL="$CE_API_URL" CE_PROJECT_ID="$CE_PROJECT_ID" CE_ORG_ID="$CE_ORG_ID" \
    EVIDGATE__DEVLOGIN__SECRET="$CE_LOGIN_KEY" \
    node "$CE_DIR/mint-token.mjs")" || ce_die "could not issue the ingest token"
  CE_ENVIRONMENT="$(ce_sql <<<"select current_revision_id from public.environment where project_id = :'project' and environment_key = 'dev'")"
  [ -n "$CE_ENVIRONMENT" ] || ce_die "the dev seed left no environment revision"
  CE_NONCE="$SECONDS-$$"
  ce_prepare_corpus

  ce_info "leg A: the fixture job"
  ce_leg_a_first
  ce_info "leg A again: the same job replayed"
  ce_leg_a_replay
  ce_info "leg B: ${CE_OUTAGE_SECONDS}s Api outage during the send"
  ce_leg_b
  ce_info "leg C: outage past the send deadline"
  ce_leg_c
  if [ "$keep" = true ]; then
    ce_save_kept
  fi
}

main() {
  local arg started=$SECONDS
  for arg in "$@"; do
    case "$arg" in
      --keep) keep=true ;;
      --again) again=true ;;
      -h | --help)
        sed -n '3,16s/^# \{0,1\}//p' "$0"
        exit 0
        ;;
      *) ce_die "unexpected argument '$arg' (try --help)" ;;
    esac
  done
  trap cleanup EXIT
  trap 'exit 130' INT
  trap 'exit 143' TERM

  ce_setup
  if [ "$again" = true ]; then
    ce_info "leg A once more on the kept stack"
    ce_leg_a_replay
  else
    ce_fresh_run
  fi
  ce_info "PASS in $((SECONDS - started))s"
}

main "$@"
