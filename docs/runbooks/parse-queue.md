# Parse queue runbook

The parse queue is the `parse` task queue the Worker polls for the three out-of-process parse tasks:
`artifact_parse`, `raw_report_parse` and `ingest.reprocess_report`. These tasks are registered only when
`EVIDGATE__PARSE__OUTOFPROCESS` is true (the default stays **false**), and claim rows are written to `task` like any
other task. With the flag off nothing uses this queue and the in-process parser runs as before.

## Cap and slots

Two settings in `EVIDGATE__PARSE__*` bound the queue; both are integers `1..64` and a value outside that range stops
the Worker from starting.

- `EVIDGATE__PARSE__PERORGCONCURRENCY` (default **2**): the most rows one org may hold with a live lease in the
  `parse` queue, across all Workers. This is the fairness cap. An org alone on an idle queue still runs no more than
  its cap; it cannot use the remaining slots.
- `EVIDGATE__PARSE__SLOTS` (default **1**): how many parse tasks one Worker runs at once. This is the queue's own
  concurrency. Total slots are this value summed over every Worker polling `parse`.

Tuning: when the p95 wait alert fires and slots are pinned at the Worker's Slots value, raise `SLOTS` (or add
Workers). When one org's backlog delays the others, lower `PERORGCONCURRENCY` or add slots. With `SLOTS` below
`PERORGCONCURRENCY`, a single Worker never reaches the per-org cap; the cap is reached only when several Workers
claim at the same time.

## Fair claim and starvation bound

Each claim pass returns one due row of the org served longest ago (never-served first, ties by oldest due row),
skipping an org that already holds its cap of live leases in this queue. "Served" is the newest change of any row
of the org that was claimed before, so finishing a parse also moves the org to the back.

Let **N** be the number of orgs with due parse work, **C** the per-org cap and **S** the total slots. A waiting org
below its cap can be moved back at most C-1 times by its own running parses finishing, so its next claim comes
after at most **C x (N-1)** claims of other orgs. An org with nothing running is not moved back, so for it the
bound is **N-1** claims. Its wait also includes the parses already holding the slots:

```
ceil((C x (N - 1) + 1) / S) x T + 1 s
```

**T** is the time one attempt holds a slot: object download, the child (at most
`EVIDGATE__PARSE__WALLCLOCKSECONDS`, default 30 s) and the writes of the result. It is usually seconds; its upper
limit is the lease, `EVIDGATE__TASKS__VISIBILITYTIMEOUTSECONDS` (default 300 s). The 1 s is the poll cadence and
applies only when the queue was empty, because a slot that finishes a parse row polls again immediately.
With the defaults (C=2, S=1) even a single org waits T for its own running parse.

Each claim probes every org that has waiting rows, so its cost grows with the number of such orgs (tested with 51).

## Rolling back

A Worker from before the `parse` queue does not poll it, so rows left there never run. After the new Workers have
stopped, move the waiting and dead-lettered rows back (a replay keeps a row's queue), and repeat once the leases of
rows still `active` have expired. Change only the queue: the `default` queue's own reclaim then requeues an expired
`active` row, or dead-letters it at its attempt cap. Run it as `evidgate_worker`; this is the one exception to the
rule in `dead-letter.md` against hand-written updates, because no state changes.

```sql
update public.task
set queue = 'default'
where queue = 'parse'
  and (state in ('queued', 'retry', 'dead_letter') or (state = 'active' and locked_until < now()));
```

## Upgrade drain

Before this change parse rows were dispatched to the `default` queue. Rows already waiting in `default` still run,
because the `default` loop claims every registered task type, but they run without the per-org cap while they drain.
Count what is left:

```sql
select queue, state, count(*)
from public.task
where task_type in ('artifact_parse', 'raw_report_parse', 'ingest.reprocess_report')
  and state in ('queued', 'retry', 'active', 'dead_letter')
group by queue, state
order by queue, state;
```

A non-zero `default` count means the drain is not finished yet. `active` rows in `default` are in flight on an old
Worker; they finish or their lease expires and they are reclaimed normally.

## Stuck or crashed children

- A child that exceeds its wall clock (`EVIDGATE__PARSE__WALLCLOCKSECONDS`, default 30 s) or its CPU limit is killed
  and the artifact is rejected as `parse_timeout`; a child that reports out-of-memory is `parse_oom`; any other death
  or a broken output stream is `parse_crashed`. `artifact_parse` counts them on
  `evidgate_artifact_failure_total` with `stage="parse"`.
- A Worker that dies holding a lease leaves the row `active`. After `locked_until` passes, the reclaim moves it back
  to `queued` (or to `dead_letter` at the attempt cap), and it runs again on a free slot.
- To inspect stuck work:

```sql
select state, count(*)
from public.task
where queue = 'parse' and task_type in ('artifact_parse', 'raw_report_parse', 'ingest.reprocess_report')
group by state;
```

Rows in `dead_letter` are drained with the dead-letter procedure in `dead-letter.md`.

## Metrics and alerts

Two instruments on the `Evidgate` meter, with no labels at all (no org, file or tier; `tenant_tier` is not present
because no tier exists):

- `evidgate_parse_queue_wait_seconds` (histogram, seconds): wait of each claimed parse row, from `available_at` to
  the claim (database time, clamped at zero).
- `evidgate_parse_slots_in_use` (observable gauge, `{slot}`): parse attempts running in this process now. Sum it
  across Workers for total slots in use.

Two alert rules in `infra/metrics/alerts.yaml` (data only; nothing pages yet):

- `parse-queue-wait-high`: p95 of `evidgate_parse_queue_wait_seconds` strictly above 60 s for two consecutive
  five-minute windows. Check `evidgate_parse_slots_in_use` against `SLOTS` times Workers, and whether one org's
  backlog is holding its cap.
- `parse-crash-rate-high`: sum of `evidgate_artifact_failure_total` selected by `stage="parse",reason="parse_crashed"`
  strictly above 10 for two consecutive hourly windows. Check Worker and parser logs for child kill or protocol
  failure; `parse_oom` is counted separately and does not fire this rule.
