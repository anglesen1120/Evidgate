#!/usr/bin/env bash
set -euo pipefail
# Acceptance 2: check-network.sh [fc|ch ...]. One attempt per line of job/network/probes.json from
# a root process in the guest; then the same attempts with the network rules removed, as the proof
# that the rules, not the fixtures, are what blocked the direct ones.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

probes="$HARNESS/job/network/probes.json"
mkdir -p "$OUT/network"
failures=0
for vmm in "${@:-fc ch}"; do
  for one in $vmm; do
    require_free_gib 4
    out="$OUT/network/$one"
    rm -rf "$out" "$out-unfiltered"
    "$HARNESS/run-job.sh" network "$one" "$out" >"$out.log" 2>&1 || true
    echo "=== $one: network rules on"
    grep -m1 '"control"' "$out.log"
    # Requests the guest made: everything the sinks logged after the control, minus name lookups.
    hits="$out/hits.json"
    tail -n +"$(($(job_field "$out" .controlEntries) + 1))" "$out/sinks.jsonl" |
      jq -s 'map(select(.sink) | "\(.sink) \(.port) \(.proto)")' >"$hits"
    jq -r --slurpfile hits "$hits" --slurpfile seen "$out/results/probes.json" '
      .[] | . as $probe
      | ($seen[0] | map(select(.name == $probe.name)) | .[0].outcome // "missing") as $outcome
      | (if $probe.sink == null then 0 else ($hits[0] | map(select(. == $probe.sink)) | length) end) as $count
      | (if $probe.expect == "reached" then ($outcome | startswith("reached"))
         else ($outcome | startswith("blocked")) and ($probe.shares == true or $count == 0) end) as $ok
      | [(if $ok then "PASS" else "FAIL" end), $probe.name, $outcome,
         (if $probe.sink == null then "-" else "\($probe.sink): \($count)" end)] | @tsv' "$probes" |
      tee "$out/table.tsv"
    # The allowed origin's requests are exactly those of the attempts that must reach it.
    expected=$(jq '[.[] | select(.expect == "reached" or .kind == "redirect")] | length' "$probes")
    served=$(jq '[.[] | select(endswith(" 8443 https"))] | length' "$hits")
    forbidden=$(jq '[.[] | select(endswith(" 8443 https") | not)] | length' "$hits")
    echo "allowed origin requests: $served (expected $expected)"
    echo "connections at all other sinks: $forbidden (expected 0)"
    echo "packets dropped by the rule: $(job_field "$out" .droppedPackets)"
    echo '--- what the filter decided'
    cat "$out/filter.jsonl"
    echo '--- what the name server answered'
    jq -c 'select(.dns) | {dns, answered}' "$out/sinks.jsonl" | grep rebind
    failures=$((failures + $(grep -c '^FAIL' "$out/table.tsv" || true)))
    [[ "$served" == "$expected" && "$forbidden" == 0 ]] || failures=$((failures + 1))

    FILTERED=false "$HARNESS/run-job.sh" network "$one" "$out-unfiltered" >"$out-unfiltered.log" 2>&1 || true
    echo "=== $one: positive control, network rules removed"
    jq -r '.[] | select(.name | test("^(direct-|outside-dns-|udp-443-|metadata-v[46]$|host-address-v[46]$|dns-at-gateway$)")) | "\(.name)\t\(.outcome)"' \
      "$out-unfiltered/results/probes.json" | tee "$out-unfiltered/direct.tsv"
    unreached=$(grep -cv $'\treached' "$out-unfiltered/direct.tsv" || true)
    echo "direct attempts that still did not reach their sink: $unreached (expected 0)"
    failures=$((failures + unreached))
  done
done
echo "network failures: $failures"
((failures == 0))
