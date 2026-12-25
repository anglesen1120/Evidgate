#!/usr/bin/env bash
set -euo pipefail
# Acceptance 5: check-limits.sh [fc|ch ...]. Each abuse runs alone while this machine's free memory
# is sampled every second; then the same work in one guest and in two at once.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

mkdir -p "$OUT/limits"
failures=0

watch_memory() { # <file>: prints the lowest MemAvailable seen until the file is removed
  local lowest=999999999 now
  while [[ -e "$1" ]]; do
    now=$(host_available_kib)
    ((now < lowest)) && lowest=$now
    sleep 1
  done
  echo "$lowest"
}

for vmm in "${@:-fc ch}"; do
  for one in $vmm; do
    for abuse in cpu memory forks disk output escape; do
      require_free_gib 6
      out="$OUT/limits/$abuse-$one"
      rm -rf "$out"
      flag="$OUT/limits/sampling"
      touch "$flag"
      watch_memory "$flag" >"$out.memory" &
      sampler=$!
      # The escaping job stands for one that also removed the guest's time limit.
      limit=30
      [[ "$abuse" == escape ]] && limit=600
      GUEST_SECONDS=$limit WALL_SECONDS=60 "$HARNESS/run-job.sh" "$abuse" "$one" "$out" >"$out.log" 2>&1
      rm "$flag"
      wait "$sampler"
      echo "=== $abuse $one"
      grep -E '^guest: (LIMIT|::test-end|::results-truncated)' "$out.log" | grep -v 'held-mib=[0-9]00$' || true
      grep 'held-mib' "$out.log" | tail -1 || true
      echo "result file written before the abuse came out: $([[ -f "$out/results/kept" ]] && echo yes || echo no)"
      jq -r '"end=\(.end) seconds=\(.endedMs / 1000) vmm-cpu-seconds=\(.cpuSeconds) vmm-peak-mib=\(.peakKib / 1024 | floor) console-bytes=\(.consoleBytes) console-kept=\(.consoleKept) results=\(.results)"' "$out/summary.json"
      lowest=$(($(cat "$out.memory") / 1024))
      echo "lowest host MemAvailable during the run: $lowest MiB (required at least 4096)"
      # Every abuse must end inside its bounds: by itself or at the wall clock.
      if ((lowest < 4096 || $(wc -c <"$out/console.log") > 1048576)) ||
        [[ ! "$(job_field "$out" .end)" =~ ^(guest-exit|wall-clock)$ ]]; then
        failures=$((failures + 1))
      fi
      if [[ "$abuse" == output ]] && (($(job_field "$out" .consoleBytes) <= 1048576)); then
        failures=$((failures + 1))
      fi
      # An escape that never held more than the job's cap proves nothing about the guest's size.
      if [[ "$abuse" == escape ]] && ! { grep -q 'escape cgroup=0::/$' "$out.log" &&
        grep -q 'held-mib=1800' "$out.log"; }; then
        failures=$((failures + 1))
      fi
    done

    # BENCH=0 leaves out the timing part, which means something only on a quiet machine.
    [[ "${BENCH:-1}" == 1 ]] || continue
    echo "=== bench $one: one guest, then two at once"
    for guests in 1 2; do
      require_free_gib 6
      pids=()
      for ((guest = 1; guest <= guests; guest++)); do
        out="$OUT/limits/bench-$one-$guests-$guest"
        rm -rf "$out"
        "$HARNESS/run-job.sh" bench "$one" "$out" >"$out.log" 2>&1 &
        pids+=($!)
      done
      wait "${pids[@]}"
      for ((guest = 1; guest <= guests; guest++)); do
        grep 'LIMIT bench' "$OUT/limits/bench-$one-$guests-$guest.log" | sed "s/^guest: LIMIT/guests=$guests guest=$guest/"
      done
    done
  done
done
echo "limit failures: $failures"
((failures == 0))
