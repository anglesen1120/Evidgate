#!/usr/bin/env bash
set -euo pipefail
# Hostile result archives: check-results.sh. Runs inside the job container image, without a guest.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

docker run --rm --label "$LABEL" --network none -v "$HARNESS:/harness:ro" "$JOB_IMAGE" \
  node /harness/check-results.mjs
