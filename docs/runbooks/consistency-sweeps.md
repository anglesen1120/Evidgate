# Consistency sweeps runbook

Status: **05.10.1-T3 written (S814). Desk-checked against the code and migrations of that branch; the sweep code has database tests (class slices on the LAN host, S814), but no query below was run as written and no staging drill has happened.** ⚠️

Legend as in [`../../AGENTS.md`](../../AGENTS.md): ✅ verified with a link · ⚠️ unverified · `[INFERENCE]` · `[DECISION]` · `[OPEN]`. Citations name symbols, migrations and plan tasks, not line numbers.

## 1. Scope, audience and rules

**Purpose.** Explain the one hourly tick other modules hang their repairs on, what its first participant (missing usage) does and does not repair, and what an operator checks when it reports a failure or leaves a batch unbilled.

**Audience.** The on-call or billing operator who sees a `consistency_sweep_org` task fail, a non-zero `evidgate_usage_unbilled_batches_total`, or a quota counter that looks too high.

**Out of scope.** Task triage and replay in general ([dead-letter](dead-letter.md)), the orphan artifact sweep ([orphan-artifact](orphan-artifact.md)), issuing or re-dating statements ([late-metered-usage](late-metered-usage.md)), and the G2 gate metric job (§8).

**Rules.**

1. **Never hand-write ledger, cursor or counter rows to "help" the sweep.** The ledger refuses `UPDATE` and `DELETE` once a month is issued, `public.usage_sweep_cursor` refuses a backward move, and `public.quota_counter.used` refuses to decrease (`usage_quota_counter_guard`, `0178_usage_plan.sql`). A repair that skips those guards leaves the statement chain and the counters disagreeing.
2. **A batch the sweep reports as unbilled is not an error to retry.** It is logged and counted once and the sweep moves on (§3); what to do with it is a billing decision (§6).
3. Record ids, closed enum values, counts and timestamps in tickets. Never copy a payload or a tenant name.

## 2. The schedule, and how a participant is added

| Part | Value | Where |
| --- | --- | --- |
| Schedule name | `consistency_sweep`, cron `47 * * * *` (minute 47 of every hour), queue `maintenance` | `ConsistencySweeps` (Orchestrator `Application/Sweeps/ConsistencySweepTask.cs`), registered by `OrchestratorModule` |
| Platform scan task | task type `consistency_sweep`, no tenant. Pages organizations 200 at a time from `evidgate.audit_org_ids(after, limit)` (organizations that have at least one audit row, `0015_identity_audit_log.sql`) and enqueues one task each | `ConsistencySweepScanTaskHandler` |
| Per-organization task | task type `consistency_sweep_org`, idempotency key `consistency_sweep_org:<org>:<cycle>` where the cycle is the fire's UTC minute (`yyyy-MM-ddTHH:mm`), so a repeated fire, a second worker or a retry inserts nothing new | `ConsistencySweeps.TenantTask` |
| What one task does | runs every registered participant in registration order; each one in its own DI scope and its own **write** tenant transaction, committed by the dispatcher | `ConsistencySweepOrgTaskHandler` |

An organization with no audit row is not swept. [INFERENCE] creating an organization writes one (the scan's own comment says so); this was not checked against a freshly created organization.

**Adding a participant.** One module change, no schedule of its own:

1. Implement `IConsistencySweepParticipant` (`Evidgate.Modules.Orchestrator.Contracts`): a closed snake_case `Name` (it labels the log and the metric, never a tenant, id or free text) and `SweepAsync(orgId, ct)` that returns the number of repairs it made.
2. Register it scoped with `services.TryAddEnumerable(ServiceDescriptor.Scoped<IConsistencySweepParticipant, YourParticipant>())` in the module's `AddXModule`, as `UsageModule` does.
3. The participant runs inside the dispatcher's transaction: it never commits, it must be idempotent (repair only what is missing), and it must bound its own work per pass. If it throws, only its own writes roll back (§5).
4. `tests/Tenancy.IntegrationTests/ConsistencySweepTests.cs` is the pattern for a probe participant. A module that needs a storage listing instead of a tenant transaction keeps its own schedule, as the orphan artifact sweep does.

## 3. Missing usage: rules and bounds

Participant `missing_usage` (`MissingUsageSweepParticipant`, `MissingUsageSweepStore`, migration `0205_usage_missing_usage_sweep.sql`). It finds accepted event batches whose usage message was lost and bills them through the same entry builder the metering task uses (`AcceptedBatchMetering`), so a late delivery of the original message is a duplicate, never a conflict.

| Rule | Value |
| --- | --- |
| Which batches | `public.event_batch` rows with `accepted > 0` of the organization, received more than **1 hour** ago (a younger batch may still have its message on the way) |
| How far back | from the first day of the **previous UTC month** (`00:00 UTC`) or the stored position, whichever is later. A batch received before that day is never examined (§6 lists them) |
| Position | `public.usage_sweep_cursor`: one row per organization, `(through_created_at, through_batch_id)`, forward only (a trigger refuses a backward move or a change of tenant). It moves past every batch the pass examined and is saved in the pass's own transaction |
| Bounds per pass | pages of 1000 batches, at most **20 pages**, at most **50 repairs**. A larger backlog is finished by later hourly passes; the position keeps what was done |
| One pass at a time | a transaction advisory lock per organization (`pg_advisory_xact_lock` namespace 7424) |
| Is it billed | a ledger row with billing key `batch:<batch id>:event` (`UsageBatchAcceptedContract.BillingKey`) in `public.usage_ledger_entry`. One that exists means billed |
| What a repair writes | one ledger entry: metric `results`, quantity = the batch's `accepted`, unit `batch`, the run's project, `occurred_at` = the batch's receipt time, period = the UTC month of receipt, billing key as above |
| Issued month | when `public.billing_statement` holds any row for the organization and that period, the batch is **not billed**: log `2493`, metric `reason=period_closed`, and the position passes it, so it is reported once. No `gap_flag` is set: the daily roll-up recompute clears it |
| A ledger row already exists under the key | taken as billed; its quantity, project and period are **not** compared |
| The key is taken by another payload between that check and the insert | `Conflict` outcome: log `2494`, metric `reason=conflict`, not billed, position passes it |
| Audit | one `usage.missing_recorded` row (object type `usage_ledger`, object id = the organization, metadata `count`, actor `system`), only when the pass repaired something |

`[DECISION]` (coordinator, on owner delegation; the owner may override): one hourly `consistency_sweep`, the orphan artifact sweep keeps its own schedule; missing usage looks back to the previous month only; a batch of an issued month is logged and counted, never billed by the sweep.

The same migration corrects `evidgate.usage_plan_results_usage`, which looked up `batch:<id>:results` while every writer produces `batch:<id>:event` (§7).

## 4. What to look at: log events and metrics

| Signal | Level | Meaning |
| --- | --- | --- |
| log `2485` | Information | scan: "enqueued N of M organization task(s) for cycle C". N below M on a repeated fire is normal (idempotent keys) |
| log `2486` | Error | a participant threw for one organization; its writes rolled back and the task retries. Carries the participant name, the organization and the exception |
| log `2487` | Debug | a participant made N repairs in an organization |
| log `2493` | Warning | an accepted batch has no ledger row and its month is issued; not billed. Carries batch, organization, period |
| log `2494` | Warning | a batch whose billing key holds a different payload; not billed |
| `evidgate_consistency_sweep_total{participant,result}` | counter | one per participant pass over one organization; `result` is `ok` or `failed` |
| `evidgate_usage_unbilled_batches_total{reason}` | counter | batches found without a ledger row and not billed; `reason` is `period_closed`, `conflict` (or `other`) |

No organization or batch id is ever a metric label. Both metrics are in `infra/metrics/catalogue.yaml`; no rule in `infra/metrics/alerts.yaml` names either of them, so nothing pages on them today ⚠️ `[OPEN]`. Look for them in the dashboard or query the counter.

## 5. A failed participant

What it looks like: log `2486` and `result="failed"`. The organization's other participants still ran and committed; the task then throws one aggregate error ("consistency sweep failed for N participant(s) of one organization"), so the queue retries it with the usual backoff and, after `max_attempts` (default 8, `public.task`), moves it to `dead_letter` (log `2320`, see [dead-letter](dead-letter.md) §2).

- A retry is safe: participants repair only what is missing. The next hourly fire also creates a new task for the organization, with a new cycle key.
- The failed pass rolled back **everything** of that participant, including its position, so it examines the same batches again. A batch that makes the pass throw every time (for example a batch whose run is not visible to the tenant, which `AcceptedBatchMetering` refuses with an exception that names the batch id) stalls the organization's missing-usage repair on each hourly pass until it is dealt with or until it falls before the previous UTC month: the pass then starts after it, and it is never billed or counted (§6 still lists it). Unbilled batches behind it can fall out of range the same way. There is no switch to skip one batch. ⚠️ Find it from the exception in log `2486`, and treat the data as the incident.
- Find dead-lettered sweep tasks as `evidgate_worker` in a **read-only** transaction (no tenant filter exists on `public.task`; see [dead-letter](dead-letter.md) §3.1 for the role and the guard):

```sql
select id, org_id, state, attempts, max_attempts, available_at, left(last_error, 200) as last_error
  from public.task
 where task_type = 'consistency_sweep_org'
   and state = 'dead_letter'
 order by updated_at desc
 limit 50;
```

Replay goes through the operator route described in [dead-letter](dead-letter.md) §5, once, after the cause is understood.

## 6. Batches with no ledger row, including the ones the sweep does not reach

Run as `evidgate_app` (row security bounds every table to one organization) in a **read-only** transaction with the tenant setting, the form [dead-letter](dead-letter.md) §3.2 and [late-metered-usage](late-metered-usage.md) §6 use. `:org` is a psql variable holding the organization id:

```sql
begin read only;
select set_config('evidgate.org_id', :'org', true);

select b.id as batch_id,
       b.created_at as received_at,
       to_char(b.created_at at time zone 'UTC', 'YYYY-MM') as period,
       b.accepted,
       exists (select 1
                 from public.billing_statement s
                where s.org_id = b.org_id
                  and s.period = to_char(b.created_at at time zone 'UTC', 'YYYY-MM')) as period_issued,
       b.created_at >= date_trunc('month', now() at time zone 'UTC' - interval '1 month') at time zone 'UTC'
         as in_sweep_range
  from public.event_batch b
 where b.org_id = current_setting('evidgate.org_id')::uuid
   and b.accepted > 0
   and b.created_at < now() - interval '1 hour'
   and not exists (select 1
                     from public.usage_ledger_entry l
                    where l.org_id = b.org_id
                      and l.billing_key = 'batch:' || b.id::text || ':event')
 order by b.created_at, b.id
 limit 200;

rollback;
```

The ledger row of a late batch may carry a later `period` (a re-date, [late-metered-usage](late-metered-usage.md)), which is why the query asks for the billing key, not for a period.

| `in_sweep_range` | `period_issued` | What it means |
| --- | --- | --- |
| true | false | A healthy pass bills it, at most 50 per organization per hour (§3), so a backlog takes hours or days: run the query again after a pass. A count that does not fall points to a failing pass (§5). Batches still waiting when the month's statement is issued are not billed, so drain the backlog first |
| true | true | The sweep logged `2493` once and will never bill it. Not billed by decision (§3). The sweep has no route to bill it into another month, and no hand `insert` is allowed (rule 1); record it for the billing owner |
| false | any | Older than the previous month: the sweep no longer examines it, and one that arrived in that range unseen is never examined, whatever its month's state. A billing decision as well, and a known limit (`docs/status-carried.md`, row "The missing-usage sweep looks back one month") |

## 7. Quota counters seeded twice by the old `:results` key

**What happened.** `evidgate.usage_plan_results_usage(org)` (`0178_usage_plan.sql`) adds the ledger's `results` quantity of the current UTC month to the accepted batches "no ledger row meters yet". It looked for the row under `batch:<id>:results`, but writers produce `batch:<id>:event`, so every metered batch was found in the ledger **and** counted as unmetered: it was counted twice. Two places used that number: the **first plan assignment** (`usage_plan_assign`) writes it into the organization's tenant counter `public.quota_counter.used` (project null, metric `results`, that month), and the plan view (`usage_plan_assignment_view`) shows it when no counter exists. `0205` replaces the function with the `:event` key, so new assignments seed correctly. No data repair was made: `[DECISION]` (coordinator, on owner delegation) no customer data exists yet.

**What stays wrong.** A counter written by the old function keeps its inflated `used`, and the guard refuses any decrease. Changing it is an owner decision and a migration, never a hand `update`. [INFERENCE] only the month of the first assignment is affected: later months get their counters from admissions, not from the function.

**Find a counter that is too high.** Same session form as §6. It compares each tenant `results` counter with what the ledger and the unmetered batches hold for that month, using the same filters as the function (`original_period is null`, no adjustments, the `:event` key):

```sql
begin read only;
select set_config('evidgate.org_id', :'org', true);

with ledger as (
  select l.period, sum(l.quantity) as quantity
    from public.usage_ledger_entry l
   where l.org_id = current_setting('evidgate.org_id')::uuid
     and l.metric = 'results'
     and l.original_period is null
     and l.adjustment_of is null
   group by l.period),
unmetered as (
  select to_char(b.created_at at time zone 'UTC', 'YYYY-MM') as period, sum(b.accepted) as quantity
    from public.event_batch b
   where b.org_id = current_setting('evidgate.org_id')::uuid
     and b.accepted > 0
     and not exists (select 1
                       from public.usage_ledger_entry l
                      where l.org_id = b.org_id
                        and l.billing_key = 'batch:' || b.id::text || ':event')
   group by 1)
select c.period,
       c.used,
       coalesce(l.quantity, 0) + coalesce(u.quantity, 0) as ledger_plus_unmetered,
       c.used - (coalesce(l.quantity, 0) + coalesce(u.quantity, 0)) as excess,
       (select min(a.effective_at)
          from public.usage_plan_assignment a
         where a.org_id = c.org_id) as first_assignment_at
  from public.quota_counter c
  left join ledger l on l.period = c.period
  left join unmetered u on u.period = c.period
 where c.org_id = current_setting('evidgate.org_id')::uuid
   and c.project_id is null
   and c.metric = 'results'
 order by c.period;

rollback;
```

An `excess` close to the month's metered quantity, in the month of `first_assignment_at`, is the signature. [INFERENCE] a small positive or negative difference can come from admissions the counter saw before their batch was stored, or from re-dated and corrected rows the function leaves out; it is not the old defect. Do not edit the counter: record organization, period, `used` and the computed figure, and hand it to the billing owner.

## 8. What is not part of this sweep

- **The G2 gate metric job** is not a participant. It is the daily gate-metric snapshot job (`GateMetricSweeps`, its own schedule, minute 5 of hour 0), reading approved script lineages through the definer `evidgate.gate_metric_script_org_ids` added by `0205`. Its definition (v1) and known limits are in `plans/features/13-product-phases/13.9.1-gate-metrics.md`, task T2, and `plans/open-items/05-product-phases-g1.md`, row `OI-13-515`.
- **The orphan artifact sweep** needs a storage listing, not a tenant transaction, and keeps its own schedule ([orphan-artifact](orphan-artifact.md)).
