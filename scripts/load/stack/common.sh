#!/usr/bin/env bash
set -euo pipefail
# Shared by the load-stack scripts: sourced, never executed. It reuses scripts/dev/lib.sh
# (paths, .env.dev loading, host-process control) and only moves the pid and log
# directories into the load run directory, so a dev stack on the same checkout is untouched.

LG_STACK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../dev/lib.sh
. "$LG_STACK_DIR/../../dev/lib.sh"

# The SDK and node tarball layouts of the LAN host are not on a non-interactive PATH.
PATH="$HOME/.dotnet:$HOME/.local/bin:$PATH"
export PATH
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"

LG_RUN_DIR="${LOAD_RUN_DIR:-$EVG_ROOT/.local/load}"
# Where an unpacked Node 26 is looked for (node26.sh); the other scripts run on any current node.
# shellcheck disable=SC2034 # read by node26.sh
LG_NODE_DIR="${LOAD_NODE_DIR:-$HOME/.local/node-26.13.0}"
LG_APP_DIR="$LG_RUN_DIR/app"
LG_COMPOSE_OVERRIDE="$LG_STACK_DIR/compose.pgss.yml"
EVG_LOG_DIR="$LG_RUN_DIR/logs"
EVG_PID_DIR="$LG_RUN_DIR/pids"
LG_DB=evidgate

info() { evg_info "$@"; }
die() { evg_die "$@"; }

# Its own compose project, so its volumes are never the dev stack's: `down -v` here cannot
# delete a developer's database. Container names stay the dev ones (the dev lib uses them).
export COMPOSE_PROJECT_NAME=evidgate-load

# Tenants and tokens live in the database; drop their records whenever its volume goes.
lg_forget_seed() { rm -rf "$LG_RUN_DIR/fixture.d" "$LG_RUN_DIR/tokens.env" "$LG_RUN_DIR"/fixture*.json; }

# The dev compose file plus the pg_stat_statements override.
lg_compose() { docker compose -f "$EVG_COMPOSE_FILE" -f "$LG_COMPOSE_OVERRIDE" "$@"; }

# psql as the superuser through the container's unix socket, which is trust inside the
# image (db-init.sh uses the same path); it bypasses RLS, so it is for the harness only.
lg_psql() {
  docker exec -i "$EVG_PG_CONTAINER" psql -X -q -U postgres -d "$LG_DB" -v ON_ERROR_STOP=1 "$@"
}

lg_prepare_dirs() {
  umask 077
  mkdir -p "$LG_RUN_DIR" "$LG_APP_DIR" "$EVG_LOG_DIR" "$EVG_PID_DIR"
}

lg_require_tools() {
  local tool
  for tool in docker dotnet node jq curl; do
    command -v "$tool" >/dev/null 2>&1 || die "$tool is required on PATH"
  done
  docker info >/dev/null 2>&1 || die "cannot reach a docker daemon"
}

# Loads .env.dev, then applies LOAD_EXTRA_ENV (space separated KEY=VALUE pairs of
# deployment-style configuration, never a secret) so the override beats the file.
lg_load_env() {
  evg_load_env || die "$EVG_ENV_FILE is missing; run up.sh first"
  local pair
  for pair in ${LOAD_EXTRA_ENV:-}; do
    case "$pair" in
      *=*) export "${pair%%=*}=${pair#*=}" ;;
      *) die "LOAD_EXTRA_ENV entry '$pair' is not KEY=VALUE" ;;
    esac
  done
}

# True when something accepts TCP on 127.0.0.1:$1.
port_is_open() { timeout 2 bash -c "exec 3<>/dev/tcp/127.0.0.1/$1" 2>/dev/null; }

# observability.sh's preflight asks this; a port held while our own container is gone is a conflict.
port_conflict() {
  local service="$1" port="$2"
  if [ "$service" != "-" ] && [ -n "$(lg_compose ps --status running -q "$service" 2>/dev/null || true)" ]; then
    return 1
  fi
  port_is_open "$port"
}

# Pid of the Api or Worker this directory started, empty when it is not running.
lg_host_pid() {
  local pid
  pid="$(cat "$EVG_PID_DIR/$1.pid" 2>/dev/null || true)"
  if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
    printf '%s\n' "$pid"
  fi
}

# Replaces a Npgsql password with a marker, so a connection string can be printed.
lg_redact_dsn() { sed -E 's/(Password|Pwd)=[^;]*/\1=<redacted>/Ig'; }
