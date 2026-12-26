#!/usr/bin/env bash
set -euo pipefail
# Stack lifecycle of scripts/cli-e2e.sh: sourced after env.sh, never executed. PostgreSQL and
# SeaweedFS from infra/compose.dev.yml, the roles, migrations and dev seed through
# scripts/dev/db-init.sh, then the built Api and Worker as plain `dotnet <dll>` processes.

# shellcheck source=../env/lib-bucket.sh
. "$EVG_ROOT/scripts/env/lib-bucket.sh"

# lib-bucket's default curl runs on the host; the dev stack runs it inside the container.
evg_s3_curl() { evg_compose exec -T seaweedfs curl "$@"; }

CE_READY_TIMEOUT_SECONDS=180
CE_STACK_OWNED=false

ce_require_tools() {
  local tool
  for tool in docker dotnet node jq curl flock timeout sha256sum base64; do
    command -v "$tool" >/dev/null 2>&1 || ce_die "$tool is required on PATH"
  done
  case "$(node --version)" in
    v26.*) ;;
    *) ce_die "Node 26 is required, found $(node --version) (expected under ~/.local/node-26.13.0)" ;;
  esac
  docker info >/dev/null 2>&1 || ce_die "cannot reach a docker daemon"
}

# The script tests what was built; it builds nothing but the migrator db-init.sh runs.
ce_require_artifacts() {
  local file
  local node_build="npm ci && npm run build -w @evidgate/sdk -w @evidgate/variant -w @evidgate/cli -w @evidgate/playwright-reporter"
  local dotnet_build="dotnet build src/Evidgate.Api -c Release && dotnet build src/Evidgate.Worker -c Release"
  for file in "$CE_PLAYWRIGHT" "$CE_CLI" "$EVG_ROOT/packages/sdk/dist/src/index.js" \
    "$EVG_ROOT/packages/variant/dist/index.js" "$EVG_ROOT/packages/adapter-playwright/dist/index.js"; do
    [ -f "$file" ] || ce_die "missing $file; build first: $node_build"
  done
  for file in "$CE_API_DLL" "$CE_WORKER_DLL" "${CE_WORKER_DLL%/*}/parser/Evidgate.Parser.dll"; do
    [ -f "$file" ] || ce_die "missing $file; build first: $dotnet_build"
  done
}

# .env.dev plus the ports every later step uses.
ce_load_env() {
  node "$EVG_ROOT/scripts/env/secret-placeholders.mjs" --env dev --root "$EVG_ROOT" \
    --file "$EVG_ENV_FILE" --template "$EVG_ENV_TEMPLATE" >/dev/null || ce_die "could not generate $EVG_ENV_FILE"
  evg_load_env || ce_die "$EVG_ENV_FILE is missing"
  # A project name in that file would point `down -v` at a developer's volumes.
  export COMPOSE_PROJECT_NAME="$CE_COMPOSE_PROJECT"
  CE_DB_PORT="${EVIDGATE_DB_PORT:-5432}"
  CE_S3_PORT="${EVIDGATE_S3_PORT:-8333}"
  CE_API_URL="${ASPNETCORE_URLS:-http://127.0.0.1:8080}"
  CE_API_PORT="${CE_API_URL##*:}"
  CE_WORKER_PORT="${EVIDGATE__WORKER__HEALTHPORT:-8081}"
  CE_MGMT_PORT="${EVIDGATE__API__MANAGEMENTPORT:-8082}"
  EVIDGATE_SEAWEEDFS_S3_CONFIG="$(<"$EVG_S3_CONFIG_FILE")"
  export EVIDGATE_SEAWEEDFS_S3_CONFIG
  local port
  for port in "$CE_DB_PORT" "$CE_S3_PORT" "$CE_API_PORT" "$CE_WORKER_PORT" "$CE_MGMT_PORT"; do
    evg_require_port "port" "$port"
  done
}

# Refuses containers of another stack and held ports; clears only what a crashed run of this
# script left behind.
ce_preflight() {
  local name owner port
  for name in "$EVG_PG_CONTAINER" evidgate-dev-seaweedfs; do
    owner="$(docker inspect -f '{{index .Config.Labels "com.docker.compose.project"}}' "$name" 2>/dev/null)" || continue
    [ "$owner" = "$CE_COMPOSE_PROJECT" ] \
      || ce_die "container $name belongs to compose project '$owner'; stop that stack first (nothing was changed)"
  done
  evg_stop_hosts
  evg_compose down -v --remove-orphans >/dev/null 2>&1 || ce_die "could not remove this script's previous stack"
  for port in "$CE_DB_PORT" "$CE_S3_PORT" "$CE_API_PORT" "$CE_WORKER_PORT" "$CE_MGMT_PORT"; do
    ! ce_port_open "$port" || ce_die "port $port is held by another process"
  done
  # Only from here on is there anything of ours to tear down and prove gone.
  CE_STACK_OWNED=true
}

ce_db_init() {
  # The seed prints a dev token once; it is unused here and must not reach a log.
  if ! EVIDGATE_DB_HOST=127.0.0.1 EVIDGATE_DB_PORT="$CE_DB_PORT" EVIDGATE_DB_NAME=evidgate \
    EVIDGATE_DB_SUPERUSER=postgres EVIDGATE_DB_CONTAINER="$EVG_PG_CONTAINER" \
    "$EVG_ROOT/scripts/dev/db-init.sh" --with-token 9>&- 2>&1 \
    | sed -E 's/egt_[A-Za-z0-9_-]+/egt_<redacted>/g' >"$EVG_LOG_DIR/db-init.log"; then
    tail -n 30 "$EVG_LOG_DIR/db-init.log" >&2
    ce_die "db-init failed; log $EVG_LOG_DIR/db-init.log"
  fi
}

ce_configure_bucket() {
  local endpoint="http://127.0.0.1:$CE_S3_PORT"
  evg_s3_configure "$EVIDGATE_S3_ACCESS_KEY" "$EVIDGATE_S3_SECRET_KEY" "${EVIDGATE_S3_REGION:-us-east-1}"
  evg_s3_create_bucket "$EVIDGATE_S3_BUCKET" "$endpoint"
  evg_s3_put_lifecycle "$EVIDGATE_S3_BUCKET" "$endpoint" "$EVG_S3_LIFECYCLE_FILE"
}

# name dll [env options...]: `dotnet <dll>` under nohup, pid and log in the run directory.
ce_start_app() {
  local name="$1" dll="$2"
  shift 2
  (
    cd "${dll%/*}"
    nohup env "$@" dotnet "$dll" >>"$EVG_LOG_DIR/$name.log" 2>&1 9>&- &
    echo $! >"$EVG_PID_DIR/$name.pid"
  )
  CE_PIDS+=("$(cat "$EVG_PID_DIR/$name.pid")")
}

ce_wait_ready() {
  local name="$1" url="$2" deadline=$((SECONDS + CE_READY_TIMEOUT_SECONDS)) status
  while [ "$SECONDS" -lt "$deadline" ]; do
    if ! kill -0 "$(cat "$EVG_PID_DIR/$name.pid")" 2>/dev/null; then
      tail -n 20 "$EVG_LOG_DIR/$name.log" >&2
      ce_die "$name exited during startup; log $EVG_LOG_DIR/$name.log"
    fi
    status="$(curl -s -o /dev/null -w '%{http_code}' --max-time 2 "$url" || true)"
    if [ "$status" = 200 ]; then
      ce_info "$name is ready ($url)"
      return 0
    fi
    sleep 1
  done
  tail -n 20 "$EVG_LOG_DIR/$name.log" >&2
  ce_die "$name was not ready at $url within ${CE_READY_TIMEOUT_SECONDS}s"
}

# The Api never holds the worker credential and neither host holds the platform operator's,
# as in scripts/dev/up.sh. The development login exists only for minting the run's token;
# its values are passed through the environment so they never show in a process list.
ce_start_api() {
  EVIDGATE__DEVLOGIN__ENABLED=true EVIDGATE__DEVLOGIN__SECRET="$CE_LOGIN_KEY" \
    EVIDGATE__FORWARDEDHEADERS__KNOWNPROXIES=127.0.0.1 \
    ce_start_app api "$CE_API_DLL" -u EVIDGATE__TASKS__WORKERCONNECTIONSTRING \
    -u EVIDGATE_WORKER_PASSWORD -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD -u EVIDGATE_OPERATOR_AUTH_PASSWORD
  ce_wait_ready api "$CE_API_URL/internal/health/ready"
}

ce_stack_up() {
  ce_info "starting PostgreSQL and SeaweedFS (compose project $CE_COMPOSE_PROJECT)"
  evg_compose up -d --wait 9>&-
  ce_db_init
  ce_configure_bucket
  CE_LOGIN_KEY="$(node -e 'process.stdout.write(require("node:crypto").randomBytes(32).toString("base64"))')"
  ce_start_api
  ce_start_app worker "$CE_WORKER_DLL" -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD \
    -u EVIDGATE_OPERATOR_AUTH_PASSWORD -u EVIDGATE__OPERATOR__CONNECTIONSTRING \
    -u EVIDGATE__OPERATOR__DATACONNECTIONSTRING
  ce_wait_ready worker "http://127.0.0.1:$CE_WORKER_PORT/internal/health/ready"
}

# Removes this script's processes, containers, volumes and networks, then proves it.
ce_stack_down() {
  [ "$CE_STACK_OWNED" = true ] || return 0
  evg_stop_hosts
  evg_compose down -v --remove-orphans 9>&- || ce_info "compose down failed; the proof below decides"
  local filter="label=com.docker.compose.project=$CE_COMPOSE_PROJECT"
  local containers volumes networks pid port alive="" held deadline=$((SECONDS + 15))
  containers="$(docker ps -a -q --filter "$filter")" || return 1
  volumes="$(docker volume ls -q --filter "$filter")" || return 1
  networks="$(docker network ls -q --filter "$filter")" || return 1
  for pid in ${CE_PIDS[@]+"${CE_PIDS[@]}"}; do
    ! kill -0 "$pid" 2>/dev/null || alive+=" $pid"
  done
  while :; do
    held=""
    for port in "$CE_DB_PORT" "$CE_S3_PORT" "$CE_API_PORT" "$CE_WORKER_PORT" "$CE_MGMT_PORT"; do
      ! ce_port_open "$port" || held+=" $port"
    done
    { [ -n "$held" ] && [ "$SECONDS" -lt "$deadline" ]; } || break
    sleep 0.5
  done
  ce_info "teardown proof: containers=[$containers] volumes=[$volumes] networks=[$networks] processes=[${alive# }] ports_held=[${held# }] (ports checked: $CE_DB_PORT $CE_S3_PORT $CE_API_PORT $CE_WORKER_PORT $CE_MGMT_PORT)"
  [ -z "$containers$volumes$networks$alive$held" ]
}
