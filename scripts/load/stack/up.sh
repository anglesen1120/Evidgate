#!/usr/bin/env bash
set -euo pipefail
# Starts the load-measurement stack on a Linux host: PostgreSQL 18 (with pg_stat_statements
# preloaded) and SeaweedFS from infra/compose.dev.yml, the roles and migrations through
# scripts/dev/db-init.sh (seed skipped; seed.sh seeds the synthetic tenants), then
# Evidgate.Api and Evidgate.Worker as plain published processes (never dotnet watch, no web
# app), published the way infra/docker/Dockerfile.{api,worker} publish them. It returns once
# both answer /internal/health/ready, and writes the effective configuration it measured under.
#
# usage: scripts/load/stack/up.sh [--reset] [--observability] [--help]
#   --reset          delete the pg-data and s3-data volumes first (a clean database)
#   --observability  also start the collector and trace store (spans for spans-report.mjs)
# environment:
#   LOAD_RUN_DIR [<checkout>/.local/load]   pids, logs, published binaries, results
#   LOAD_EXTRA_ENV                          space separated KEY=VALUE deployment settings for the
#                                           Api and Worker (for example the ingest rate limits);
#                                           listed in effective-config.txt
#   LOAD_PUBLISH [r2r]                      plain = publish without ReadyToRun (image parity lost)
#   EVIDGATE_UP_READY_TIMEOUT_SECONDS [300]

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
# shellcheck source=../../env/lib-bucket.sh
. "$EVG_ROOT/scripts/env/lib-bucket.sh"
# shellcheck source=../../dev/observability.sh
. "$EVG_ROOT/scripts/dev/observability.sh"

# lib-bucket's default curl runs on the host; the dev stack runs it inside the container.
evg_s3_curl() { lg_compose exec -T seaweedfs curl "$@"; }

READY_TIMEOUT_SECONDS="${EVIDGATE_UP_READY_TIMEOUT_SECONDS:-300}"
START_SECONDS="$SECONDS"

# True when a container of that name exists but was not created with the load override,
# that is another stack's: it is never reused or removed.
foreign_container() {
  local files
  files="$(docker inspect -f '{{index .Config.Labels "com.docker.compose.project.config_files"}}' "$1" 2>/dev/null)" \
    || return 1
  case "$files" in *compose.pgss.yml*) return 1 ;; esac
  return 0
}

preflight() {
  local name port
  for name in "$EVG_PG_CONTAINER" evidgate-dev-seaweedfs; do
    if foreign_container "$name"; then
      die "container $name belongs to another stack on this host; stop that stack first (nothing was changed)"
    fi
  done
  if port_conflict postgres "$EVIDGATE_DB_PORT"; then
    die "port $EVIDGATE_DB_PORT is held by another process; PostgreSQL cannot be published"
  fi
  if port_conflict seaweedfs "$EVIDGATE_S3_PORT"; then
    die "port $EVIDGATE_S3_PORT is held by another process; SeaweedFS cannot be published"
  fi
  for port in 8080 8081 8082; do
    if [ -z "$(lg_host_pid api)$(lg_host_pid worker)" ] && port_is_open "$port"; then
      die "port $port is held by another process; the Api or Worker cannot bind it"
    fi
  done
  info "host load $(cut -d' ' -f1-3 /proc/loadavg), $(docker ps -q | wc -l) other containers running, io pressure: $(head -n1 /proc/pressure/io 2>/dev/null || echo n/a)"
}

export_s3_config() {
  EVIDGATE_SEAWEEDFS_S3_CONFIG="$(<"$EVG_S3_CONFIG_FILE")"
  export EVIDGATE_SEAWEEDFS_S3_CONFIG
}

db_init() {
  EVIDGATE_DB_INIT_SEED=0 \
    EVIDGATE_DB_HOST=127.0.0.1 \
    EVIDGATE_DB_PORT="$EVIDGATE_DB_PORT" \
    EVIDGATE_DB_NAME="$LG_DB" \
    EVIDGATE_DB_SUPERUSER=postgres \
    EVIDGATE_DB_CONTAINER="$EVG_PG_CONTAINER" \
    "$EVG_ROOT/scripts/dev/db-init.sh"
}

# The extension lives in its own schema so nothing is added to public, whose objects the
# boot-time isolation self-check reads. Needs the preload from compose.pgss.yml.
enable_pgss() {
  lg_psql -c "create schema if not exists pgss" \
    -c "create extension if not exists pg_stat_statements schema pgss" >/dev/null
  lg_psql -At -c "show shared_preload_libraries" | grep -q pg_stat_statements \
    || die "pg_stat_statements is not preloaded; the postgres container was not started with compose.pgss.yml"
  info "pg_stat_statements ready (schema pgss, preloaded, track=all)"
}

configure_bucket() {
  local endpoint="http://127.0.0.1:8333"
  evg_s3_configure "$EVIDGATE_S3_ACCESS_KEY" "$EVIDGATE_S3_SECRET_KEY" "${EVIDGATE_S3_REGION:-us-east-1}"
  evg_s3_create_bucket "$EVIDGATE_S3_BUCKET" "$endpoint"
  evg_s3_put_lifecycle "$EVIDGATE_S3_BUCKET" "$endpoint" "$EVG_S3_LIFECYCLE_FILE"
  info "bucket $EVIDGATE_S3_BUCKET ready with the pending/ lifecycle rule"
}

# Same recipe as the images: locked restore with ReadyToRun, framework-dependent publish for
# the container's RID. The parse child ships beside the Worker, restored without the flag.
publish_hosts() {
  local rid project r2r=(-p:PublishReadyToRun=true)
  case "$(uname -m)" in
    x86_64) rid=linux-x64 ;;
    aarch64 | arm64) rid=linux-arm64 ;;
    *) die "unsupported machine $(uname -m)" ;;
  esac
  if [ "${LOAD_PUBLISH:-r2r}" = plain ]; then r2r=(); fi
  for project in Api Worker; do
    info "publishing Evidgate.$project ($rid, Release, ${r2r[*]:-no ReadyToRun})"
    evg_run_scrubbed dotnet restore --disable-build-servers --locked-mode "${r2r[@]}" "$EVG_ROOT/src/Evidgate.$project/Evidgate.$project.csproj" >/dev/null
    evg_run_scrubbed dotnet publish "$EVG_ROOT/src/Evidgate.$project/Evidgate.$project.csproj" \
      --disable-build-servers --configuration Release --no-restore --runtime "$rid" --self-contained false "${r2r[@]}" \
      --nologo -v q --output "$LG_APP_DIR/${project,,}"
  done
  evg_run_scrubbed dotnet restore --disable-build-servers --locked-mode "$EVG_ROOT/src/Evidgate.Parser/Evidgate.Parser.csproj" >/dev/null
  # A build server left behind keeps the caller's open files, a gate lock among them.
  evg_run_scrubbed dotnet publish "$EVG_ROOT/src/Evidgate.Parser/Evidgate.Parser.csproj" \
    --disable-build-servers --configuration Release --no-restore --runtime "$rid" --self-contained false \
    --nologo -v q --output "$LG_APP_DIR/worker/parser"
}

# name dll [env args...]: a plain `dotnet <dll>` under nohup, pid and log in the run directory.
start_app() {
  local name="$1" dll="$2" pid
  shift 2
  printf '\n===== %s: started %s =====\n' "$name" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" >>"$EVG_LOG_DIR/$name.log"
  (
    cd "$(dirname "$dll")"
    nohup env "$@" dotnet "$dll" >>"$EVG_LOG_DIR/$name.log" 2>&1 &
    echo $! >"$EVG_PID_DIR/$name.pid"
  )
  pid="$(cat "$EVG_PID_DIR/$name.pid")"
  info "started $name (pid $pid, log $EVG_LOG_DIR/$name.log)"
}

wait_ready() {
  local name="$1" url="$2" deadline=$((SECONDS + READY_TIMEOUT_SECONDS)) status
  while [ "$SECONDS" -lt "$deadline" ]; do
    if [ -z "$(lg_host_pid "$name")" ]; then
      tail -n 15 "$EVG_LOG_DIR/$name.log" >&2 || true
      die "$name exited during startup; log $EVG_LOG_DIR/$name.log"
    fi
    status="$(curl -s -o /dev/null -w '%{http_code}' --max-time 2 "$url" || true)"
    if [ "$status" = 200 ]; then
      info "$name is ready ($url)"
      return 0
    fi
    sleep 1
  done
  tail -n 15 "$EVG_LOG_DIR/$name.log" >&2 || true
  die "$name was not ready at $url within ${READY_TIMEOUT_SECONDS}s"
}

reset=false
observability=false
for arg in "$@"; do
  case "$arg" in
    --reset) reset=true ;;
    --observability) observability=true ;;
    -h | --help)
      sed -n '3,19p' "$0"
      exit 0
      ;;
    *) die "unexpected argument '$arg' (try --help)" ;;
  esac
done

lg_require_tools
lg_prepare_dirs
node "$EVG_ROOT/scripts/env/secret-placeholders.mjs" --env dev --root "$EVG_ROOT" \
  --file "$EVG_ENV_FILE" --template "$EVG_ENV_TEMPLATE" || die "could not generate $EVG_ENV_FILE"
lg_load_env
evg_require_port EVIDGATE_DB_PORT "$EVIDGATE_DB_PORT"
evg_require_port EVIDGATE_S3_PORT "$EVIDGATE_S3_PORT"
preflight
if [ "$observability" = true ]; then
  evg_obs_configure
  evg_obs_preflight
fi
evg_stop_hosts
export_s3_config
if [ "$reset" = true ]; then
  COMPOSE_PROFILES=observability lg_compose down -v
  lg_forget_seed
fi
lg_compose up -d --wait
db_init
enable_pgss
configure_bucket
publish_hosts

# The Api never holds the worker credential and neither host holds the platform operator's,
# exactly as scripts/dev/up.sh starts them.
start_app api "$LG_APP_DIR/api/Evidgate.Api.dll" -u EVIDGATE__TASKS__WORKERCONNECTIONSTRING \
  -u EVIDGATE_WORKER_PASSWORD -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD -u EVIDGATE_OPERATOR_AUTH_PASSWORD
start_app worker "$LG_APP_DIR/worker/Evidgate.Worker.dll" -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD \
  -u EVIDGATE_OPERATOR_AUTH_PASSWORD -u EVIDGATE__OPERATOR__CONNECTIONSTRING \
  -u EVIDGATE__OPERATOR__DATACONNECTIONSTRING
wait_ready api "${ASPNETCORE_URLS}/internal/health/ready"
wait_ready worker "http://127.0.0.1:${EVIDGATE__WORKER__HEALTHPORT}/internal/health/ready"

"$SCRIPT_DIR/config.sh" >"$LG_RUN_DIR/effective-config.txt"
info "load stack up in $((SECONDS - START_SECONDS))s; effective configuration: $LG_RUN_DIR/effective-config.txt"
info "Api ${ASPNETCORE_URLS}   Worker http://127.0.0.1:${EVIDGATE__WORKER__HEALTHPORT}   next: seed.sh"
