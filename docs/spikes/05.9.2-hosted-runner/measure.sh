#!/usr/bin/env bash
set -euo pipefail
# Acceptance 1: measure.sh [runs]. Cold starts (a new container and VMM each time, no snapshot) of
# the two-test Playwright file, per VMM. Times are taken by the supervisor from the VMM's start.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

runs=${1:-10}
rows="$OUT/measure.tsv"
mkdir -p "$OUT"
printf 'vmm\trun\tstart_ms\ttest_ms\tstop_ms\tvmm_peak_mib\tjob_peak_mib\tpassed\tshots\n' >"$rows"
for vmm in fc ch; do
  for ((run = 1; run <= runs; run++)); do
    require_free_gib 4
    out="$OUT/measure/$vmm-$run"
    rm -rf "$out"
    "$HARNESS/run-job.sh" playwright "$vmm" "$out" >"$OUT/measure-$vmm-$run.log" 2>&1
    passed=$(jq '.stats.expected' "$out/results/report.json")
    shots=$(find "$out/results" -maxdepth 1 -name '*.png' -size +0 | wc -l)
    jq -r --arg vmm "$vmm" --arg run "$run" --arg passed "$passed" --arg shots "$shots" \
      '[$vmm, $run, .marksMs.ready, .marksMs["test-end"] - .marksMs.ready, .endedMs - .marksMs.done,
        (.peakKib / 1024 | floor), (.containerPeakBytes / 1048576 | floor), $passed, $shots] | @tsv' \
      "$out/summary.json" | tee -a "$rows"
  done
done

echo '--- median and worst per VMM'
jq -R -s -r '
  def median: sort | if length % 2 == 1 then .[length / 2 | floor]
    else (.[length / 2 - 1] + .[length / 2]) / 2 end;
  split("\n") | map(select(length > 0) | split("\t")) | .[0] as $head | .[1:]
  | group_by(.[0])[]
  | . as $rows | range(2; 7) as $column
  | ($rows | map(.[$column] | tonumber)) as $values
  | "\($rows[0][0])\t\($head[$column])\tn=\($values | length)\tmedian=\($values | median)\tworst=\($values | max)"
' "$rows"
awk -F'\t' 'NR > 1 && ($8 != 2 || $9 != 2) { bad++ } END { print "runs without 2 passed tests and 2 screenshots: " bad + 0; exit bad > 0 }' "$rows"
