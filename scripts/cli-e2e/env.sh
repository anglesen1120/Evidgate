#!/usr/bin/env bash
set -euo pipefail
# Paths and constants of scripts/cli-e2e.sh: sourced, never executed. It reuses
# scripts/dev/lib.sh and moves only the pid and log directories, so a dev stack on the same
# checkout is untouched.

CE_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../dev/lib.sh
. "$CE_DIR/../dev/lib.sh"

# The SDK and the Node tarball of the LAN host are not on a non-interactive PATH.
PATH="$HOME/.dotnet:$HOME/.local/bin:$PATH"
if [ -x "$HOME/.local/node-26.13.0/bin/node" ]; then
  PATH="$HOME/.local/node-26.13.0/bin:$PATH"
fi
export PATH
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
# No build server may outlive the run (the migrator is built by db-init through dotnet run).
export DOTNET_SYSTEM_NET_DISABLEIPV6=1 DOTNET_CLI_USE_MSBUILD_SERVER=0 MSBUILDDISABLENODEREUSE=1
export UseSharedCompilation=false

# Its own compose project: `down -v` here can never delete a developer's volumes.
# Container names stay the dev ones, which scripts/dev/lib.sh uses.
CE_COMPOSE_PROJECT=evidgate-cli-e2e
export COMPOSE_PROJECT_NAME="$CE_COMPOSE_PROJECT"

CE_BASE="$EVG_ROOT/.local/cli-e2e"
EVG_LOG_DIR="$CE_BASE/logs"
EVG_PID_DIR="$CE_BASE/pids"

CE_CLI="$EVG_ROOT/packages/cli/dist/bin.js"
CE_PLAYWRIGHT="$EVG_ROOT/node_modules/@playwright/test/cli.js"
CE_FIXTURE_DIR="$EVG_ROOT/fixtures/playwright-reporter/ci-shards"
CE_API_DLL="$EVG_ROOT/src/Evidgate.Api/bin/Release/net10.0/Evidgate.Api.dll"
CE_WORKER_DLL="$EVG_ROOT/src/Evidgate.Worker/bin/Release/net10.0/Evidgate.Worker.dll"

# The seeded organization and project of src/Evidgate.Migrator/DevSeed.cs.
CE_ORG_ID=0198a000-0000-7000-8000-00000000d001
CE_PROJECT_ID=0198a000-0000-7000-8000-00000000d002

# Every process this run started, for the teardown proof.
CE_PIDS=()

ce_info() { evg_info "$@"; }
ce_die() { evg_die "$@"; }

# True when something accepts TCP on 127.0.0.1:$1.
ce_port_open() { timeout 2 bash -c "exec 3<>/dev/tcp/127.0.0.1/$1" 2>/dev/null; }
