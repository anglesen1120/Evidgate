#!/usr/bin/env bash
set -euo pipefail
# Assertions and the three legs of scripts/cli-e2e.sh: sourced after stack.sh, never
# executed. Reads CE_STATE (scratch directory) and CE_INGEST (the run's ingest token).

# Any 7-64 hex string; fixed, so a second push is the same push.
CE_COMMIT=c11e2e0000000001
CE_SUITE_SLUG=dev-seed-smoke
# The fixture's one failing test: its artifact target, and why every gate reads FAIL.
CE_FAILING_CASE=0198a000-0000-7000-8000-0000000c0202
CE_OUTAGE_SECONDS=60
CE_PRODUCERS=(shard-1 shard-2 shard-3)

assert_eq() {
  local label="$1" want="$2" got="$3"
  # An empty expectation would let an empty read pass.
  [ -n "$want" ] || ce_die "$label: nothing to compare against"
  [ "$want" = "$got" ] || ce_die "$label: expected '$want', observed '$got'"
  ce_info "ok: $label = ${got//$'\n'/; }"
}

# label exit-code command...: keeps stdout in CE_OUT and stderr in CE_ERR.
expect() {
  local label="$1" want="$2" rc=0
  shift 2
  "$@" >"$CE_STATE/out" 2>"$CE_STATE/err" || rc=$?
  CE_OUT="$(cat "$CE_STATE/out")"
  CE_ERR="$(cat "$CE_STATE/err")"
  if [ "$rc" -ne "$want" ]; then
    printf '%s\n%s\n' "$CE_OUT" "$CE_ERR" >&2
    ce_die "$label: expected exit $want, observed $rc"
  fi
  ce_info "ok: $label (exit $rc)"
}

# The last command's JSON field; fails when the field is absent or null.
field() { jq -er "$1" <<<"$CE_OUT" || ce_die "no $1 in: $CE_OUT"; }

# spool args...: the built CLI as its own process. The token stays in the environment.
cli() {
  local spool="$1"
  shift
  EVIDGATE_API_URL="$CE_API_URL" EVIDGATE_PROJECT="$CE_PROJECT_ID" EVIDGATE_INGEST_TOKEN="$CE_INGEST" \
    EVIDGATE_CACHE_DIR="$CE_STATE/cache" EVIDGATE_SPOOL_DIR="$spool" \
    evg_run_scrubbed node "$CE_CLI" "$@"
}

# SQL on stdin, variables bound by psql (:'run', :'project', :'revision'), one column out.
ce_sql() {
  docker exec -i "$EVG_PG_CONTAINER" psql -X -q -At -U postgres -d evidgate -v ON_ERROR_STOP=1 \
    -v "run=${CE_RUN:-}" -v "project=$CE_PROJECT_ID" -v "revision=${CE_REVISION:-}"
}

assert_db() {
  local label="$1" want="$2" got
  got="$(ce_sql <<<"$3")" || ce_die "$label: the query failed"
  assert_eq "$label" "$want" "$got"
}

# The catalog corpus is one file per fixture test: discovery registers a file only when it
# holds exactly one evidgate.id, and the fixture specs hold two each.
ce_prepare_corpus() {
  evg_run_scrubbed node "$CE_PLAYWRIGHT" test --config "$CE_FIXTURE_DIR/playwright.config.mjs" \
    --list --reporter=json >"$CE_STATE/list.json" || ce_die "playwright --list failed"
  mkdir -p "$CE_STATE/corpus"
  local yaml="$CE_STATE/corpus/evidgate.suites.yaml" id file title rows count=0
  printf 'version: 1\nsuites:\n  - slug: %s\n    name: Dev seed smoke\n    members:\n' "$CE_SUITE_SLUG" >"$yaml"
  rows="$(jq -r '.. | objects | select(has("tests") and has("file") and has("title"))
    | [([.tests[0].annotations[] | select(.type == "evidgate.id") | .description][0]), .file, .title]
    | @tsv' "$CE_STATE/list.json")"
  CE_CASE_IDS=""
  while IFS=$'\t' read -r id file title; do
    [[ $id =~ ^[0-9a-f-]{36}$ ]] || ce_die "test '$title' of $file has no evidgate.id"
    count=$((count + 1))
    printf "import { test } from '@playwright/test';\n// evidgate.id: %s\n// %s: %s\n" \
      "$id" "$file" "$title" >"$CE_STATE/corpus/${file%.spec.mjs}-$count.spec.mjs"
    printf '      - evidgate.id: %s\n' "$id" >>"$yaml"
    CE_CASE_IDS+="${CE_CASE_IDS:+,}'$id'"
  done <<<"$rows"
  CE_CASES="$count"
  assert_eq "cases listed by the fixture" "$(jq '.events | map(.case_key) | unique | length' "$CE_FIXTURE_DIR/expected.json")" "$count"
}

# run-id spool: the fixture's shards, last first as the conformance test runs them, each
# spooled by the built reporter. Shard 2 holds the failing test.
ce_run_fixture() {
  local run_id="$1" spool="$2" shard want
  for shard in 3 2 1; do
    want=0
    if [ "$shard" -eq 2 ]; then want=1; fi
    EVIDGATE_SPOOL_DIR="$spool" EVIDGATE_RUN_ID="$run_id" EVIDGATE_TARGET_ENV=dev \
      EVIDGATE_CORPUS_OUTPUT_DIR="$CE_STATE/results" \
      expect "playwright shard $shard/3" "$want" evg_run_scrubbed node "$CE_PLAYWRIGHT" test \
      --config "$CE_FIXTURE_DIR/playwright.config.mjs" "--shard=$shard/3"
  done
  local spooled expected
  spooled="$(jq -r 'select(.type == "test.finished") | "\(.ext.case_id)|\(.producer_id)|\(.sequence)|\(.status)"' \
    "$spool/$run_id"/*/*.jsonl | LC_ALL=C sort)"
  expected="$(jq -r '.events[] | "\(.case_key)|\(.producer_id)|\(.sequence)|\(.raw_status)"' \
    "$CE_FIXTURE_DIR/expected.json" | LC_ALL=C sort)"
  assert_eq "spooled results match expected.json" "$expected" "$spooled"
}

# spool producer: envelopes on disk.
ce_lines() {
  local count
  count="$(cat "$1/$CE_RUN/$2"/*.jsonl | wc -l | tr -d ' ')"
  [ "$count" -gt 0 ] || ce_die "no spooled events for $2"
  printf '%s\n' "$count"
}

ce_total_lines() {
  local producer total=0
  for producer in "${CE_PRODUCERS[@]}"; do
    total=$((total + $(ce_lines "$1" "$producer")))
  done
  printf '%s\n' "$total"
}

# The server holds exactly what the spool holds: events per producer and every attempt.
ce_assert_ingested() {
  local spool="$1" producer per_producer="" attempts stored
  for producer in "${CE_PRODUCERS[@]}"; do
    per_producer+="${per_producer:+$'\n'}$producer|$(ce_lines "$spool" "$producer")"
  done
  assert_db "events per producer" "$per_producer" \
    "select producer_id || '|' || count(*) from public.event where run_id = :'run' group by producer_id order by producer_id"
  attempts="$(jq -r 'select(.type == "test.finished") | "\(.execution_key)|\(.attempt_no)|\(.status)"' \
    "$spool/$CE_RUN"/*/*.jsonl | LC_ALL=C sort)"
  stored="$(ce_sql <<<"select execution_key || '|' || attempt_no || '|' || raw_status from public.case_attempt where run_id = :'run'" | LC_ALL=C sort)"
  assert_eq "stored attempts" "$attempts" "$stored"
}

ce_catalog_push() {
  local registered="$1" unchanged="$2" revision
  expect "catalog push" 0 cli "$CE_STATE/unused" catalog push --root "$CE_STATE/corpus" --commit "$CE_COMMIT" --json
  assert_eq "cases registered" "$registered" "$(field .cases.registered)"
  assert_eq "cases unchanged" "$unchanged" "$(field .cases.unchanged)"
  revision="$(field ".suites[] | select(.slug == \"$CE_SUITE_SLUG\") | .suite_revision_id")"
  if [ -n "${CE_REVISION:-}" ]; then
    assert_eq "suite revision is unchanged" "$CE_REVISION" "$revision"
  fi
  CE_REVISION="$revision"
}

# label: build and upload the three-shard manifest from the suite and the list report.
ce_manifest() {
  local file="$CE_STATE/manifest-$1.json"
  expect "manifests build ($1)" 0 cli "$CE_STATE/unused" manifests build --suite-revision "$CE_REVISION" \
    --playwright-list "$CE_STATE/list.json" --out "$file" --target-env dev \
    --environment-revision-id "$CE_ENVIRONMENT" --shards 3
  expect "manifests upload ($1)" 0 cli "$CE_STATE/unused" manifests upload --file "$file" --json
  CE_MANIFEST_ID="$(field .manifest_id)"
  CE_MANIFEST_HASH="$(field .manifest_hash)"
}

# [idempotency-key]: without one the CLI derives it from the manifest.
ce_create_run() {
  expect "runs create" 0 cli "$CE_STATE/unused" runs create --manifest-id "$CE_MANIFEST_ID" \
    --manifest-hash "$CE_MANIFEST_HASH" ${1:+--idempotency-key "$1"} --json
  CE_RUN="$(field .run_id)"
  [[ $CE_RUN =~ ^[0-9a-f-]{36}$ ]] || ce_die "runs create printed no run id: $CE_OUT"
}

# spool batches-label accepted duplicates [send args...]
ce_send() {
  local spool="$1" label="$2" accepted="$3" duplicates="$4"
  shift 4
  expect "events send ($label)" 0 cli "$spool" events send --run "$CE_RUN" --json "$@"
  assert_eq "accepted ($label)" "$accepted" "$(field .accepted)"
  assert_eq "duplicates ($label)" "$duplicates" "$(field .duplicates)"
}

ce_finalize() {
  local spool="$1" shard
  for shard in 1 2 3; do
    expect "runs finalize shard-$shard" 0 cli "$spool" runs finalize --run "$CE_RUN" --producer "shard-$shard" \
      --shard "$shard" --manifest-hash "$CE_MANIFEST_HASH" --keep-spool --json
    assert_eq "finalize state" reconcile_accepted "$(field .state)"
  done
}

# The failing test makes the decision FAIL, exit 1 (contracts/cli.md §2).
ce_gate() {
  expect "gate" 1 cli "$CE_STATE/unused" gate --run "$CE_RUN" --wait 180s --json
  assert_eq "gate status" evaluated "$(field .status)"
  assert_eq "gate decision" FAIL "$(field .decision)"
  CE_EVALUATION="$(field .evaluation_id)"
  assert_db "run state" complete "select state from public.run where id = :'run'"
}

ce_upload_artifact() {
  local spool="$1" key
  key="$(jq -r --arg case "$CE_FAILING_CASE" 'select(.ext.case_id == $case) | .execution_key' \
    "$spool/$CE_RUN/shard-2"/*.jsonl | LC_ALL=C sort -u)"
  [[ $key =~ ^[0-9a-f]{64}$ ]] || ce_die "no single execution key for $CE_FAILING_CASE: $key"
  # A 1x1 PNG.
  base64 -d >"$CE_STATE/shot.png" <<<'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=='
  expect "artifacts upload" 0 cli "$spool" artifacts upload --run "$CE_RUN" --file "$CE_STATE/shot.png" \
    --kind screenshot --producer shard-2 --execution-key "$key" --dir "$CE_STATE" --json
  assert_eq "artifact state" ready "$(field .state)"
  CE_ARTIFACT="$(field .artifact_id)"
}

# Every row leg A creates, as label|count lines, for the replay comparison.
ce_snapshot() {
  ce_sql <<SQL
select 'run|' || count(*) from public.run where project_id = :'project'
union all select 'manifest|' || count(*) from public.manifest where project_id = :'project'
union all select 'planned_execution|' || count(*) from public.planned_execution where run_id = :'run'
union all select 'producer_slot|' || count(*) from public.producer_slot where run_id = :'run'
union all select 'event|' || count(*) from public.event where run_id = :'run'
union all select 'case_attempt|' || count(*) from public.case_attempt where run_id = :'run'
union all select 'artifact|' || count(*) from public.artifact where run_id = :'run'
union all select 'evidence_revision|' || count(*) from public.evidence_revision where run_id = :'run'
union all select 'evaluation|' || count(*) from public.evaluation where run_id = :'run'
union all select 'ingest_token|' || count(*) from public.ingest_token where name = 'cli-e2e'
union all select 'test_case|' || count(*) from public.test_case where annotation_id in ($CE_CASE_IDS)
union all select 'suite_member|' || count(*) from public.suite_member where suite_revision_id = :'revision'
union all select 'suite_revision|' || count(*) from public.suite_revision r join public.suite s on s.id = r.suite_id where s.slug = '$CE_SUITE_SLUG'
order by 1
SQL
}

ce_leg_a_first() {
  local spool="$CE_STATE/spool-a" total producer slots="" shard=0
  ce_catalog_push "$CE_CASES" 0
  ce_manifest a1
  ce_create_run
  CE_RUN_A="$CE_RUN"
  CE_MANIFEST_A="$CE_MANIFEST_ID"
  ce_run_fixture "$CE_RUN" "$spool"
  total="$(ce_total_lines "$spool")"
  ce_send "$spool" "first send" "$total" 0
  ce_upload_artifact "$spool"
  ce_finalize "$spool"
  ce_gate
  ce_assert_ingested "$spool"
  for producer in "${CE_PRODUCERS[@]}"; do
    shard=$((shard + 1))
    slots+="${slots:+$'\n'}$producer|$shard|$(ce_lines "$spool" "$producer")|true"
  done
  assert_db "closed producer slots" "$slots" \
    "select producer_id || '|' || shard_index || '|' || last_sequence || '|' || (closed_at is not null) from public.producer_slot where run_id = :'run' order by producer_id"
  CE_EVALUATION_A="$CE_EVALUATION"
  assert_eq "rows after leg A" "$(printf '%s\n' "artifact|1" "case_attempt|$(jq '.events | length' "$CE_FIXTURE_DIR/expected.json")" \
    "evaluation|1" "event|$total" "evidence_revision|1" "ingest_token|1" "manifest|1" "planned_execution|$CE_CASES" "producer_slot|3" "run|1" \
    "suite_member|$CE_CASES" "suite_revision|2" "test_case|$CE_CASES")" "$(ce_snapshot)"
}

# The same job again: every step succeeds and creates nothing.
ce_leg_a_replay() {
  local spool="$CE_STATE/spool-a" total artifact="$CE_ARTIFACT" before
  CE_RUN="$CE_RUN_A"
  before="$(ce_snapshot)"
  total="$(ce_total_lines "$spool")"
  ce_catalog_push 0 "$CE_CASES"
  ce_manifest "replay-$$"
  assert_eq "manifest id is unchanged" "$CE_MANIFEST_A" "$CE_MANIFEST_ID"
  ce_create_run
  assert_eq "run id is unchanged" "$CE_RUN_A" "$CE_RUN"
  ce_send "$spool" "acked spool" 0 0
  # Losing the ack cursor makes the CLI resend everything; the server must dedupe it all.
  rm -- "$spool/$CE_RUN"/*/cursor.json
  ce_send "$spool" "resend" 0 "$total"
  ce_upload_artifact "$spool"
  assert_eq "artifact id is unchanged" "$artifact" "$CE_ARTIFACT"
  ce_finalize "$spool"
  ce_gate
  assert_eq "evaluation is unchanged" "$CE_EVALUATION_A" "$CE_EVALUATION"
  assert_eq "rows after the replay" "$before" "$(ce_snapshot)"
}

# Outage during the send: the CLI keeps retrying and delivers after the Api is back.
ce_leg_b() {
  local spool="$CE_STATE/spool-b" first rest
  ce_create_run "cli-e2e-b-$CE_NONCE"
  ce_run_fixture "$CE_RUN" "$spool"
  first="$(ce_lines "$spool" shard-1)"
  rest=$(($(ce_total_lines "$spool") - first))
  ce_send "$spool" "shard-1 before the outage" "$first" 0 --producer shard-1
  evg_stop_host api
  EVIDGATE_SEND_DEADLINE=300 cli "$spool" events send --run "$CE_RUN" --json \
    >"$CE_STATE/b.out" 2>"$CE_STATE/b.err" &
  CE_BG_PID=$!
  ce_info "Api down for ${CE_OUTAGE_SECONDS}s while events send retries"
  # The outage length is the scenario, not a synchronisation.
  sleep "$CE_OUTAGE_SECONDS"
  kill -0 "$CE_BG_PID" 2>/dev/null || ce_die "events send gave up during the outage: $(cat "$CE_STATE/b.err")"
  ce_start_api
  local rc=0
  wait "$CE_BG_PID" || rc=$?
  CE_BG_PID=""
  CE_OUT="$(cat "$CE_STATE/b.out")"
  assert_eq "events send across the outage, exit code (stderr: $(cat "$CE_STATE/b.err"))" 0 "$rc"
  assert_eq "accepted after the outage" "$rest" "$(field .accepted)"
  assert_eq "duplicates after the outage" 0 "$(field .duplicates)"
  ce_finalize "$spool"
  ce_gate
  ce_assert_ingested "$spool"
}

# Every spooled envelope and checkpoint with its digest.
ce_spool_digest() {
  (cd "$1" && find . -type f \( -name '*.jsonl' -o -name shards.json \) -print0 | LC_ALL=C sort -z | xargs -0 sha256sum)
}

# An outage longer than the deadline: a named failure, nothing lost, and a later rerun sends all.
ce_leg_c() {
  local spool="$CE_STATE/spool-c" total before started reason acked
  ce_create_run "cli-e2e-c-$CE_NONCE"
  ce_run_fixture "$CE_RUN" "$spool"
  total="$(ce_total_lines "$spool")"
  before="$(ce_spool_digest "$spool")"
  evg_stop_host api
  started=$SECONDS
  EVIDGATE_SEND_DEADLINE=5s expect "events send with the Api down" 3 cli "$spool" events send --run "$CE_RUN" --json
  [[ $CE_ERR == *deadline_exceeded* ]] || ce_die "expected deadline_exceeded on stderr, observed: $CE_ERR"
  ce_info "ok: events send failed with deadline_exceeded after $((SECONDS - started))s"
  [ $((SECONDS - started)) -lt 60 ] || ce_die "expected the 5s deadline to end the send within 60s"
  assert_eq "spool is unchanged" "$before" "$(ce_spool_digest "$spool")"
  acked="$(find "$spool" -name cursor.json -exec jq -s 'map(.acked_count) | add' {} +)"
  assert_eq "acknowledged envelopes" 0 "${acked:-0}"
  assert_db "events stored during the outage" 0 "select count(*) from public.event where run_id = :'run'"
  ce_start_api
  ce_send "$spool" "after the outage" "$total" 0
  ce_finalize "$spool"
  ce_gate
  ce_assert_ingested "$spool"
}
