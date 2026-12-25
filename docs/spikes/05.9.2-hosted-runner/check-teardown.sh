#!/usr/bin/env bash
set -euo pipefail
# Acceptance 4: check-teardown.sh [fc|ch ...]. Normal end, wall clock, a killed VMM and a killed
# worker script; after each, everything a job could leave behind is listed. Then a second job
# looks for the first one's marker.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

name=''
netns=''
log=''
worker=''
failures=0

start_job() { # <case> <vmm> <scenario> <guest-seconds> <wall-seconds>
  name="s807-job-$1-$2"
  log="$OUT/teardown/$1-$2.log"
  rm -rf "$OUT/teardown/$1-$2"
  GUEST_SECONDS=$4 WALL_SECONDS=$5 "$HARNESS/run-job.sh" "$3" "$2" "$OUT/teardown/$1-$2" "$name" >"$log" 2>&1 &
  worker=$!
  for _ in $(seq 100); do
    netns=$(docker inspect -f '{{.NetworkSettings.SandboxKey}}' "$name" 2>/dev/null || true)
    [[ -n "$netns" ]] && grep -q 'SEE marker-written' "$log" && break
    sleep 0.2
  done
  netns=$(basename "$netns")
  echo "running: $(job_processes | wc -l) job processes, netns $netns, $(netns_count "$netns") entry"
}

job_processes() { pgrep -af '/cache/(firecracker|cloud-hypervisor)|/harness/(supervisor|filter|fixtures)' || true; }

netns_count() {
  docker run --rm --label "$LABEL" --network none -v /run/docker/netns:/netns:ro "$JOB_IMAGE" \
    ls /netns | grep -cx "$1" || true
}

leftovers() { # <case> <expected-end>
  local containers processes namespaces taps volumes end
  for _ in $(seq 50); do
    docker inspect "$name" >/dev/null 2>&1 || break
    sleep 0.2
  done
  containers=$(docker ps -a --filter "label=$LABEL" --format '{{.Names}}' | wc -l)
  processes=$(job_processes | wc -l)
  namespaces=$(netns_count "$netns")
  taps=$(ip -o link show | grep -c 'tap0' || true)
  volumes=$(docker volume ls -q --filter "label=$LABEL" | wc -l)
  end=$(jq -r .end "$OUT/teardown/$1/summary.json" 2>/dev/null || echo none)
  echo "$1: end=$end containers=$containers processes=$processes netns=$namespaces host-taps=$taps volumes=$volumes"
  # An end other than the expected one means the case did not test its path.
  [[ "$end" == "$2" ]] && ((containers + processes + namespaces + taps + volumes == 0)) ||
    failures=$((failures + 1))
}

mkdir -p "$OUT/teardown"
for vmm in "${@:-fc ch}"; do
  for one in $vmm; do
    require_free_gib 4
    echo "=== $one"
    start_job normal "$one" marker-write 60 90
    wait "$worker" || true
    leftovers "normal-$one" guest-exit

    start_job wall-clock "$one" marker-hold 600 20
    wait "$worker" || true
    leftovers "wall-clock-$one" wall-clock

    start_job vmm-killed "$one" marker-hold 600 90
    pid=$(sed -n 's/^host: {"vmmPid":\([0-9]*\),.*/\1/p' "$log")
    docker exec "$name" sh -c "kill -9 $pid"
    wait "$worker" || true
    leftovers "vmm-killed-$one" vmm-killed

    start_job worker-killed "$one" marker-hold 600 90
    kill -9 "$worker"
    wait "$worker" 2>/dev/null || true
    leftovers "worker-killed-$one" worker-lost

    out="$OUT/teardown/second-$one"
    rm -rf "$out"
    "$HARNESS/run-job.sh" marker-read "$one" "$out" >"$out.log" 2>&1
    grep -E '^guest: SEE' "$out.log"
    grep -q 'SEE total previous-job hits=0' "$out.log" || failures=$((failures + 1))
    echo "positive control, the first job found its own marker: $(grep -m1 'SEE total own' "$OUT/teardown/normal-$one.log")"
  done
done
echo "teardown failures: $failures"
((failures == 0))
