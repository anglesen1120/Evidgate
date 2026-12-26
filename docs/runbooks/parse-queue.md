# Parse queue runbook

The parse queue is the `parse` task queue the Worker polls for the three out-of-process parse tasks:
`artifact_parse`, `raw_report_parse` and `ingest.reprocess_report`. These tasks are registered only when
`EVIDGATE__PARSE__OUTOFPROCESS` is true, which is the **default** in every environment, and claim rows are written to
`task` like any other task. With the flag off nothing uses this queue and an uploaded report is stored and not read.

## Start check

With the flag on, a Worker runs a `<testsuite/>` document through the parse child before it claims a task or reports
ready. A failed run is tried again, three attempts in all, each bounded by `EVIDGATE__PARSE__WALLCLOCKSECONDS`; a
missing child assembly is not retried. If the check fails the Worker exits with **code 4** and one line on stderr:

```
Parse child check failed: <reason> (child path: <absolute path>)
```

`<reason>` is `the child assembly is missing`, `the probe report did not parse: <failure>, child exit <code|none>` or
`the probe run threw <type>`. Each failed attempt also logs a warning with the child's stderr excerpt. Only this check
ends the process; a child that dies later fails one task, which the queue retries. The Worker never reads a report in
its own process.

What to do:

1. Check that the file named in the line exists and is readable by the Worker's user. The worker image carries it at
   `/app/parser/`, and a local build at `parser/` beside the Worker's binary. `EVIDGATE__PARSE__CHILDPATH` overrides
   the location; unset it unless the layout is not the default one.
2. If the file is there, read the attempt warnings. `SpawnFailed` means `dotnet` could not be started.
   `ExitedAbnormally` with a child exit code means the child ran and refused or crashed. `WallClockExceeded` means the
   host is too slow or out of memory for one start within the wall clock; give the Worker more CPU or memory. The
   child needs room for its own heap (`EVIDGATE__PARSE__MEMORYLIMITBYTES`) inside the container limit.
3. To run without reading reports while you fix it, switch reading off (below).

## Switching reading off

Set `EVIDGATE__PARSE__OUTOFPROCESS=false` on **both** the Api and the Worker and restart them. The Api stops writing
parse rows for new uploads, and the Worker runs no parse child and logs at start:

```
Uploaded reports are stored and will not be read: EVIDGATE__PARSE__OUTOFPROCESS is false, so this Worker runs no parse child.
```

Uploads are still accepted and stored. Rows already in the `parse` queue wait until reading is on again, and so does a
run holding one: before its collection deadline it stays collecting, past the deadline it closes with
`artifact_missing`, and late events or a reprocess add no revision until the parse ran. Remove the setting to turn it
back on.

An upload the Api refused (`rejected` in `unread[]`: wrong checksum, size or media type) counts with the switch on or
off: it keeps `artifact_missing` until a later report of the same execution and attempt is read with a result, which
cannot happen while reading is off. A refused HTML page does not count, unless it was refused for not being one.

## A run waiting on a report

A reconcile of a run puts itself back (5 s, `awaits_report` in the reconcile line) while one of its reports is still
being checked or parsed. It stops waiting when the parse ends or the collection deadline passes; past the deadline the
report is recorded as `artifact_missing` and a later parse writes a new revision. `GET /v1/runs/{r}/reports` lists under
`unread[]` each report that was not read and why: `pending`, `rejected`, `malformed`, `gave_up` (dead-lettered: see
`dead-letter.md`; a replay reads it), `skipped` (the parse ended without results, for example the run was already
closed to evidence) or one of the producer words below. On Linux and macOS only: on a Windows developer host the child
refuses the CPU limit, so set the switch to `false` there.

## Name the producer

The server picks the parser from the run manifest, `shard_plan.shards[].producer_hint` (for a pytest JUnit report:
`pytest-junitxml`). Without it, an XML or JSON report is never read: the run lists it as `producer_unknown` and records
`artifact_missing`, so it cannot pass. An HTML page with no producer word, and a named producer that has no parser (for
example `playwright`), count as nothing to read. `producer_ambiguous` (shards name different producers),
`producer_invalid` (not lowercase letters, digits and `-`) and `parser_unavailable` (this Worker has not loaded the
parser) also count as unread. `evidgate manifests build --producer-kind <word>` writes the word on every shard
(`contracts/cli.md`, `manifests build`).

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

Measured with the defaults (one Worker image, one slot, a shared test host, 2026-12-26): a report of 100,000 mapped
cases (8 MB) held the slot for 55 s, and 20 small reports of three organizations waited 29 to 64 s behind it,
whichever organization they belonged to; after it they were served in turn. A 5 MB report (61,681 mapped cases) on an
otherwise idle queue waited 1.7 s and took 35 s. One large report therefore delays other organizations by the length
of one parse: run more than one slot or Worker where that matters.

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
- A child killed from outside (`SIGKILL` or `SIGTERM` the Worker did not send: the kernel's out-of-memory killer, an
  operator, a dying container) is not a verdict. The task retries with back-off, at most 3 attempts, then
  dead-letters as `TaskRetryException: parse_child_killed`; the artifact stays `ready` and the run lists the report
  as `gave_up`. Find why the child was killed (container memory limit first), then replay the task. A file that is
  too big for the child's own memory limit does not end this way: it is `parse_oom`.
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
  strictly above 10 for two consecutive hourly windows. Check Worker and parser logs for a crash or protocol
  failure; `parse_oom` is counted separately and does not fire this rule.
