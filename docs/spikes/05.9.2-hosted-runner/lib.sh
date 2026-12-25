#!/usr/bin/env bash
set -euo pipefail
# Shared by the harness scripts. Everything the harness writes is under S807_HOME.

HARNESS="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
S807_HOME="${S807_HOME:-$HOME/s807}"
CACHE="$S807_HOME/cache"
OUT="$S807_HOME/out"
JOB_IMAGE='s807-job:spike'
export HARNESS CACHE OUT JOB_IMAGE
# shellcheck source=pins.sh
. "$HARNESS/pins.sh"

job_field() { jq -r "$2" "$1/summary.json"; }

host_available_kib() { awk '/^MemAvailable:/ { print $2 }' /proc/meminfo; }

# Two guests of 2 GiB each need the headroom before they start.
require_free_gib() {
  local free
  free=$(($(host_available_kib) / 1048576))
  if ((free < $1)); then
    echo "refusing to start: ${free} GiB available, $1 required" >&2
    exit 1
  fi
}
