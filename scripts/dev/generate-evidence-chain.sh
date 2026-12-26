#!/usr/bin/env bash
# Real-chain proof of the page evidence `evidgate generate` stores, against an ALREADY
# RUNNING local dev stack (built Api and Worker, PostgreSQL, S3). Signed in as the dev
# member it creates a fresh project with an approved manual case and an environment on a
# loopback fixture app, runs the built CLI once without and once with the project's
# `screenshot` capture row, and checks over the HTTP API that the script is registered, the
# masked page outlines sit on the right steps, scan clean, download, match
# contracts/evidence/a11y-snapshot.v1.json and hold none of the fixture's canaries, and that
# screenshots (at most 10) appear only with the row.
#
# The CLI reaches the fixture without a switch: the environment stores a loopback http base
# URL (http://127.0.0.1:<port>), which is the run's one allowed origin.
#
# usage: scripts/dev/generate-evidence-chain.sh
#
# Required environment: EVIDGATE__DEVLOGIN__SECRET, the value the Api runs with.
# Optional: EVIDGATE_PROOF_API_URL (default http://127.0.0.1:8080, loopback http only),
# EVIDGATE__WORKER__HEALTHPORT (default 8081).
#
# Output: one `==STEP <name> rc=<n>` line per step, `DONE` when the run ends; exit 0 only
# when every step passed. No token, secret or cookie is printed.
#
# Start the stack (bash on a Linux host with Docker, Node 26 and .NET 10, from the root of a
# checkout; .env.dev is git-ignored):
#
#   npm ci && npm run build
#   npx playwright install --with-deps chromium
#   node scripts/env/secret-placeholders.mjs --env dev --root . --file .env.dev \
#     --template .env.dev.template
#   printf '%s\n' EVIDGATE__DEVLOGIN__ENABLED=true \
#     "EVIDGATE__DEVLOGIN__SECRET=$(openssl rand -base64 32)" \
#     EVIDGATE__FORWARDEDHEADERS__KNOWNPROXIES=127.0.0.1 >>.env.dev
#   set -a; . ./.env.dev; set +a
#   export EVIDGATE_SEAWEEDFS_S3_CONFIG="$(cat infra/seaweedfs/s3-config.json)"
#   docker compose -f infra/compose.dev.yml up -d --wait
#   EVIDGATE_DB_HOST=127.0.0.1 EVIDGATE_DB_PORT=5432 EVIDGATE_DB_NAME=evidgate \
#     EVIDGATE_DB_SUPERUSER=postgres EVIDGATE_DB_CONTAINER=evidgate-dev-postgres \
#     scripts/dev/db-init.sh
#   scripts/env/bootstrap-bucket.sh dev provision
#   dotnet build src/Evidgate.Api && dotnet build src/Evidgate.Worker
#   mkdir -p .local/dev/pids .local/dev/logs
#   (cd src/Evidgate.Api && exec env -u EVIDGATE__TASKS__WORKERCONNECTIONSTRING \
#     -u EVIDGATE_WORKER_PASSWORD -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD \
#     -u EVIDGATE_OPERATOR_AUTH_PASSWORD nohup dotnet bin/Debug/net10.0/Evidgate.Api.dll) \
#     >.local/dev/logs/api.log 2>&1 &
#   echo $! >.local/dev/pids/api.pid
#   (cd src/Evidgate.Worker && exec env -u EVIDGATE_PLATFORM_OPERATOR_PASSWORD \
#     -u EVIDGATE_OPERATOR_AUTH_PASSWORD -u EVIDGATE__OPERATOR__CONNECTIONSTRING \
#     -u EVIDGATE__OPERATOR__DATACONNECTIONSTRING nohup dotnet bin/Debug/net10.0/Evidgate.Worker.dll) \
#     >.local/dev/logs/worker.log 2>&1 &
#   echo $! >.local/dev/pids/worker.pid
#   curl -fsS --retry 30 --retry-delay 2 --retry-all-errors http://127.0.0.1:8080/internal/health/ready
#   curl -fsS --retry 30 --retry-delay 2 --retry-all-errors http://127.0.0.1:8081/internal/health/ready
#
# Run:  scripts/dev/generate-evidence-chain.sh
# Stop: scripts/dev/down.sh      (keeps the database and bucket volumes)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
HELPER="$SCRIPT_DIR/generate-evidence-chain/generate-evidence-chain.mjs"
NODE="${NODE:-node}"
API_URL="${EVIDGATE_PROOF_API_URL:-http://127.0.0.1:8080}"
WORKER_URL="http://127.0.0.1:${EVIDGATE__WORKER__HEALTHPORT:-8081}"

usage() {
  awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "$0"
}

die() {
  printf '%s: %s\n' "${0##*/}" "$1" >&2
  printf '==STEP preflight rc=1\nDONE\n'
  exit 1
}

ready() {
  curl -fsS --max-time 5 -o /dev/null "$1/internal/health/ready" \
    || die "$2 is not ready at $1 (see the start commands: --help)"
}

case "${1:-}" in
  -h | --help)
    usage
    exit 0
    ;;
  "") ;;
  *) die "unexpected argument '$1' (try --help)" ;;
esac

[ -n "${EVIDGATE__DEVLOGIN__SECRET:-}" ] \
  || die "EVIDGATE__DEVLOGIN__SECRET is not set (set -a; . ./.env.dev; set +a)"
command -v "$NODE" >/dev/null 2>&1 || die "node is not on PATH"
[ -f "$ROOT/packages/cli/dist/bin.js" ] || die "packages/cli is not built (npm ci && npm run build)"
(cd "$ROOT" && "$NODE" -e \
  "process.exit(require('node:fs').existsSync(require('@playwright/test').chromium.executablePath()) ? 0 : 1)") \
  || die "Chromium for Playwright is missing (npx playwright install --with-deps chromium)"
ready "$API_URL" "the Api"
ready "$WORKER_URL" "the Worker"
printf '==STEP preflight rc=0\n'

exec "$NODE" "$HELPER"
