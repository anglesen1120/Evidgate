#!/usr/bin/env bash
set -euo pipefail
# Checks a finished burst against the database, as the superuser (row-level security would
# hide other tenants' rows from the app role, not from this harness).
#
# It waits until the task and outbox queues are drained and every run of the result file has
# its live evaluation, prints how long that took after the burst ended, then requires per run:
#   events the generator got answered (accepted or duplicate) = planned events = event rows
#   = distinct (producer, sequence) = distinct event_id; no more accepted than rows;
#   event_batch receipts sum to the event rows, and results counted = plannedResults
#   (case_attempt rows, each one distinct execution + attempt).
# Any lost or doubled event, any dead-lettered task, or a run that never gets evaluated fails.
#
# usage: scripts/load/stack/verify.sh <result.json> [--timeout-seconds 900]
# exit:  0 every check passed   1 a check failed   2 not drained within the timeout   64 usage

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

RESULT="${1:-}"
[ -f "$RESULT" ] || { echo "usage: verify.sh <result.json> [--timeout-seconds N]" >&2; exit 64; }
TIMEOUT=900
if [ "${2:-}" = --timeout-seconds ]; then TIMEOUT="${3:?--timeout-seconds needs a number}"; fi
case "$TIMEOUT" in '' | *[!0-9]*) die "the timeout must be a whole number of seconds" ;; esac
command -v jq >/dev/null || die "jq is required"

failures=()
fail() {
  failures+=("$1")
  printf 'FAIL %s\n' "$1"
}

RUN_IDS="$(jq -r '.tenants[].runs[].runId' "$RESULT")"
[ -n "$RUN_IDS" ] || die "$RESULT lists no runs"
# Run ids are interpolated into SQL: only the uuid shape is accepted.
while read -r id; do
  printf '%s' "$id" | grep -Eq '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' \
    || die "run id '$id' in $RESULT is not a uuid"
done <<<"$RUN_IDS"
RUN_VALUES="$(printf '%s\n' "$RUN_IDS" | sed "s/.*/('&'::uuid)/" | paste -sd, -)"
ENDED_MS="$(node -p "Date.parse(process.argv[1])" "$(jq -r .endedAt "$RESULT")")"

# No handler claims these two run notifications, so their rows stay queued for good and are not
# work still to drain; they are counted and printed after the drain instead.
UNCONSUMED="'orchestrator.run.created', 'orchestrator.run.state_changed'"
DRAIN_SQL="with r(id) as (values $RUN_VALUES)
select (select count(*) from public.task where state in ('queued', 'retry', 'active') and (state = 'active' or available_at <= now())
          and not (state = 'queued' and attempts = 0 and task_type in ($UNCONSUMED))),
       (select count(*) from public.outbox where dispatched_at is null),
       (select count(*) from public.task where state = 'dead_letter'),
       (select count(*) from r where not exists (
          select 1 from public.run x where x.id = r.id and x.state in ('complete', 'incomplete')
             and exists (select 1 from public.evaluation e where e.run_id = x.id and e.mode = 'live'
                   and e.evidence_revision = (select max(v.revision_no) from public.evidence_revision v where v.run_id = x.id))))"

RUN_SQL="with r(id) as (values $RUN_VALUES)
select r.id, coalesce(x.state, 'missing'),
       (select count(*) from public.event where run_id = r.id),
       (select count(distinct (producer_id, sequence)) from public.event where run_id = r.id),
       (select count(distinct event_id) from public.event where run_id = r.id),
       (select coalesce(sum(accepted), 0) from public.event_batch where run_id = r.id),
       (select coalesce(sum(duplicate), 0) from public.event_batch where run_id = r.id),
       (select count(*) from public.case_attempt where run_id = r.id),
       (select count(distinct (execution_key, attempt_no)) from public.case_attempt where run_id = r.id),
       coalesce((select string_agg(distinct e.outcome || '/' || e.decision, ',') from public.evaluation e
                  where e.run_id = r.id and e.mode = 'live'), 'none')
  from r left join public.run x on x.id = r.id"

# Polls until three consecutive reads show empty queues and every run evaluated.
wait_drained() {
  local deadline=$((SECONDS + TIMEOUT)) calm=0 row backlog outbox dead unevaluated
  while [ "$SECONDS" -lt "$deadline" ]; do
    row="$(lg_psql -At -F ' ' -c "$DRAIN_SQL")"
    read -r backlog outbox dead unevaluated <<<"$row"
    if [ "$backlog" = 0 ] && [ "$outbox" = 0 ] && [ "$unevaluated" = 0 ]; then
      calm=$((calm + 1))
      [ "$calm" -ge 3 ] && return 0
    else
      calm=0
    fi
    printf 'waiting: task backlog %s, outbox undispatched %s, dead letters %s, runs not evaluated %s\n' \
      "$backlog" "$outbox" "$dead" "$unevaluated"
    sleep 2
  done
  return 1
}

# Compares one run's database row with the generator's own account of it.
check_run() {
  local tenant="$1" run="$2" planned_events="$3" accepted="$4" answered_dup="$5" planned_results="$6" \
    state="$7" events="$8" distinct_seq="$9" distinct_id="${10}" receipts="${11}" dups="${12}" results="${13}" \
    distinct_results="${14}" outcome="${15}"
  printf 'run %s %s: planned %s accepted %s | event rows %s receipts %s duplicates %s | results %s planned %s | %s %s\n' \
    "$tenant" "$run" "$planned_events" "$accepted" "$events" "$receipts" "$dups" "$results" "$planned_results" \
    "$state" "$outcome"
  [ "$((accepted + answered_dup))" = "$planned_events" ] \
    || fail "$run: the generator got $accepted accepted and $answered_dup duplicate of $planned_events events"
  [ "$events" = "$planned_events" ] || fail "$run: $events event rows for $planned_events planned events (lost or doubled)"
  [ "$events" = "$distinct_seq" ] || fail "$run: event rows repeat a (producer, sequence): $events rows, $distinct_seq distinct"
  [ "$events" = "$distinct_id" ] || fail "$run: event rows repeat an event_id: $events rows, $distinct_id distinct"
  [ "$receipts" = "$events" ] || fail "$run: event_batch receipts sum to $receipts accepted, event rows are $events"
  [ "$results" = "$planned_results" ] || fail "$run: $results results counted, $planned_results planned"
  [ "$results" = "$distinct_results" ] || fail "$run: results repeat an execution and attempt: $results rows, $distinct_results distinct"
}

drained=true
if ! wait_drained; then
  drained=false
fi
NOW_MS="$(node -p 'Date.now()')"
# The three reads are 2 s apart, so this is when the drain was confirmed, not when it happened.
printf 'drain: %s, confirmed %.1f s after burst end\n' "$([ "$drained" = true ] && echo drained || echo 'NOT drained')" \
  "$(awk -v a="$NOW_MS" -v b="$ENDED_MS" 'BEGIN { printf "%.1f", (a - b) / 1000 }')"
lg_psql -At -F ' ' -c "select 'last non-schedule task finished', to_char(max(updated_at) at time zone 'UTC', 'HH24:MI:SS.MS')
  from public.task where state = 'done' and schedule_name is null" \
  -c "select 'dead-lettered tasks', count(*) from public.task where state = 'dead_letter'" \
  -c "select 'queued with no consumer', task_type, count(*) from public.task
  where state = 'queued' and task_type in ($UNCONSUMED) group by task_type order by task_type"
printf 'burst ended at %s (result.json)\n' "$(jq -r .endedAt "$RESULT")"

if [ "$drained" != true ]; then
  lg_psql -At -F ' ' -c "select 'tasks', queue, state, count(*) from public.task
      where state in ('queued', 'retry', 'active', 'dead_letter') group by 2, 3 order by 2, 3" \
    -c "select 'outbox undispatched', count(*) from public.outbox where dispatched_at is null"
  echo "RESULT: NOT DRAINED within ${TIMEOUT}s"
  exit 2
fi

dead="$(lg_psql -At -c "select count(*) from public.task where state = 'dead_letter'")"
[ "$dead" = 0 ] || fail "$dead task(s) dead-lettered"

# Read once, outside the loop: lg_psql is `docker exec -i` and would eat the loop's input.
RUN_ROWS="$(lg_psql -At -F '|' -c "$RUN_SQL")"
checked=0
while IFS='|' read -r tenant run planned_events accepted answered_dup planned_results; do
  checked=$((checked + 1))
  row="$(grep "^$run|" <<<"$RUN_ROWS" || true)"
  [ -n "$row" ] || { fail "$run: no row in the database"; continue; }
  IFS='|' read -r _ state events distinct_seq distinct_id receipts dups results distinct_results outcome <<<"$row"
  check_run "$tenant" "$run" "$planned_events" "$accepted" "$answered_dup" "$planned_results" "$state" "$events" \
    "$distinct_seq" "$distinct_id" "$receipts" "$dups" "$results" "$distinct_results" "$outcome"
done < <(jq -r '.tenants[] | .name as $t | .runs[] |
  [$t, .runId, ([.producers[].events] | add), ([.producers[].accepted] | add),
   ([.producers[].duplicates // 0] | add), .plannedResults] | join("|")' "$RESULT")
runs="$(wc -l <<<"$RUN_IDS" | tr -d ' ')"
[ "$checked" = "$runs" ] || fail "checked $checked of the $runs runs in $RESULT"

printf 'generator totals: planned %s accepted %s duplicates %s rejected %s\n' \
  "$(jq .plannedEvents "$RESULT")" "$(jq .accepted "$RESULT")" "$(jq .duplicates "$RESULT")" \
  "$(jq -c .rejectedByCode "$RESULT")"
lg_psql -At -F ' ' -c "select 'quota counters', coalesce(o.slug, c.org_id::text), c.metric, c.used, c.quota_limit
    from public.quota_counter c left join public.organization o on o.id = c.org_id
   where c.project_id is null order by 2"

if [ "${#failures[@]}" -gt 0 ]; then
  echo "RESULT: FAIL (${#failures[@]} problem(s))"
  exit 1
fi
echo "RESULT: PASS (every event accounted for, every result counted, queues drained)"
