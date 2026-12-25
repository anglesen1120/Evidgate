#!/usr/bin/env bash
set -euo pipefail
# The worker side of one job: run-job.sh <scenario> <fc|ch> <result-dir> [name]
# GUEST_SECONDS and WALL_SECONDS bound it inside and outside the guest; FILTERED=false removes the
# network rules (positive control only); STATE=true prints the VMM's process state.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

scenario=$1
vmm=$2
out=$3
name=${4:-s807-job-$scenario-$vmm-$$}

mkdir -p "$out"
options=$(jq -cn --arg vmm "$vmm" --argjson wall "${WALL_SECONDS:-120}" \
  --argjson guest "${GUEST_SECONDS:-90}" \
  --argjson filtered "${FILTERED:-true}" --argjson state "${STATE:-false}" --arg owner "$(id -u):$(id -g)" \
  '{vmm: $vmm, wallMs: ($wall * 1000), guestSeconds: $guest, filtered: $filtered, state: $state,
    owner: $owner}')

job() {
  # The job never touches this machine's disk: it goes to the supervisor over the pipe.
  trap '' PIPE
  tar -C "$HARNESS/job/common" -cf - . -C "$HARNESS/job/$scenario" . | base64
  echo END
  # Heartbeats stop with this script, however it dies; the supervisor then kills the VMM.
  while kill -0 $$ 2>/dev/null; do
    echo beat 2>/dev/null || break
    sleep 1
  done
}

job | docker run -i --rm --name "$name" --label "$LABEL" --network none \
  --cap-drop ALL --cap-add NET_ADMIN --cap-add SETUID --cap-add SETGID --cap-add SETPCAP \
  --cap-add CHOWN --cap-add KILL --cap-add DAC_OVERRIDE \
  --device /dev/kvm --device /dev/net/tun \
  --sysctl net.ipv6.conf.all.disable_ipv6=0 --sysctl net.ipv6.conf.default.disable_ipv6=0 \
  --sysctl net.ipv4.ip_forward=0 \
  --memory 3g --memory-swap 3g --cpus "${CPUS:-2}" --pids-limit 512 \
  -v "$CACHE:/cache:ro" -v "$HARNESS/host:/harness:ro" -v "$out:/out" \
  "$JOB_IMAGE" node /harness/supervisor.mjs "$options"
