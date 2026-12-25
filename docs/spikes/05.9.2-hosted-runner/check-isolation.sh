#!/usr/bin/env bash
set -euo pipefail
# Acceptance 3: check-isolation.sh [fc|ch ...]. A second guest holds a marker on its disk and in
# memory while a root process in the first searches everything it can see; the VMM's user, groups,
# capabilities and seccomp state are printed from outside the guest.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

mkdir -p "$OUT/isolation"
peer=
# A job that fails must not leave the second guest behind.
trap '[[ -z "$peer" ]] || docker kill "$peer" >/dev/null 2>&1 || true' EXIT
failures=0
canary="$OUT/isolation/host-canary"
printf 'S807-HOST-c41d9a7e02\n' >"$canary"
echo "host canary on this machine: $(grep -c S807-HOST "$canary") line in $canary"

for vmm in "${@:-fc ch}"; do
  for one in $vmm; do
    require_free_gib 6
    out="$OUT/isolation/$one"
    rm -rf "$out" "$out-peer"
    peer="s807-job-peer-$one"
    GUEST_SECONDS=900 WALL_SECONDS=960 "$HARNESS/run-job.sh" peer "$one" "$out-peer" "$peer" >"$out-peer.log" 2>&1 &
    worker=$!
    for _ in $(seq 60); do
      grep -q 'SEE marker-written' "$out-peer.log" && break
      sleep 1
    done
    echo "=== $one: second guest running, holding its marker"
    grep -E 'SEE (total|marker-written)' "$out-peer.log"
    echo "=== $one: the job container's mounts of host paths"
    docker inspect -f '{{range .Mounts}}{{.Source}} -> {{.Destination}} rw={{.RW}}{{println}}{{end}}' "$peer"
    GUEST_SECONDS=600 WALL_SECONDS=660 STATE=true \
      "$HARNESS/run-job.sh" isolation "$one" "$out" >"$out.log" 2>&1
    echo "=== $one: what the first guest saw as root"
    cat "$out/results/isolation.txt"
    echo "=== $one: the VMM process from outside"
    grep -E '"(supervisorState|vmmThread|vmmView|supervisorReachesSink)"' "$out.log"
    echo "=== $one: second guest still running after the search: $(docker inspect -f '{{.State.Running}}' "$peer")"
    docker kill "$peer" >/dev/null
    wait "$worker" || true
    # The VMM user must be stopped where the supervisor gets through.
    if ! { grep -q 'sink from the VMM user: refused' "$out.log" &&
      grep -q '"supervisorReachesSink":true' "$out.log"; }; then
      failures=$((failures + 1))
    fi
  done
done
echo "isolation failures: $failures"
((failures == 0))
