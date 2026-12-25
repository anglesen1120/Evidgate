-- 0205_usage_missing_usage_sweep.sql
-- Why: a lost usage message leaves an accepted batch unbilled, so the consistency sweep looks for such batches and
--   needs to remember how far it has looked. The plan usage function looked batches up under a billing key no writer
--   produces, so a metered batch counted twice. The script stability gate metric needs the organizations that
--   approved a script in a window.
-- What: public.usage_sweep_cursor (one forward-only keyset position per organization), a partial index for the
--   keyset over accepted batches, the corrected evidgate.usage_plan_results_usage and the definer
--   evidgate.gate_metric_script_org_ids.
--
--   | Role                  | Object                                  | Privileges             |
--   | --------------------- | --------------------------------------- | ---------------------- |
--   | evidgate_app          | public.usage_sweep_cursor               | SELECT, INSERT, UPDATE |
--   | evidgate_worker_sched | evidgate.gate_metric_script_org_ids(..) | EXECUTE                |
--   | every other role      | both                                    | none                   |
--
-- Lock: SHARE on event_batch while the index builds, so ingest inserts wait for it; lock_timeout 5 s stops a deploy
--   that queues behind a writer. The other statements touch new objects or replace function bodies.
-- Rollback (Worker first): drop function evidgate.gate_metric_script_org_ids, restore 0178's
--   evidgate.usage_plan_results_usage, drop index public.event_batch_org_accepted, drop table public.usage_sweep_cursor
--   and drop function evidgate.usage_sweep_cursor_guard. A dropped cursor only makes the next sweep look again.
set local lock_timeout = '5s';

create table if not exists public.usage_sweep_cursor (
  id uuid not null,
  org_id uuid not null,
  through_created_at timestamptz not null,
  through_batch_id uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint usage_sweep_cursor_pkey primary key (id),
  constraint usage_sweep_cursor_org_key unique (org_id),
  constraint usage_sweep_cursor_org_id_key unique (org_id, id),
  constraint usage_sweep_cursor_org_fk foreign key (org_id) references public.organization (id),
  constraint usage_sweep_cursor_version_check check (version >= 1)
);

-- A position that moved back would examine batches again; one that names another tenant would skip its own.
create or replace function evidgate.usage_sweep_cursor_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.id is distinct from old.id or new.org_id is distinct from old.org_id then
      raise exception 'usage_sweep_cursor_immutable: a cursor never changes its tenant' using errcode = '23514';
    end if;

    if (new.through_created_at, new.through_batch_id) < (old.through_created_at, old.through_batch_id) then
      raise exception 'usage_sweep_cursor_backward: a sweep position only moves forward' using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.usage_sweep_cursor_guard() from public;

drop trigger if exists usage_sweep_cursor_guard on public.usage_sweep_cursor;
create trigger usage_sweep_cursor_guard before update on public.usage_sweep_cursor
  for each row execute function evidgate.usage_sweep_cursor_guard();

drop trigger if exists usage_sweep_cursor_set_updated_at_and_version on public.usage_sweep_cursor;
create trigger usage_sweep_cursor_set_updated_at_and_version before update on public.usage_sweep_cursor
  for each row execute function public.set_updated_at_and_version();

alter table public.usage_sweep_cursor enable row level security;
alter table public.usage_sweep_cursor force row level security;

drop policy if exists usage_sweep_cursor_app_tenant on public.usage_sweep_cursor;
create policy usage_sweep_cursor_app_tenant on public.usage_sweep_cursor
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists usage_sweep_cursor_owner_backfill on public.usage_sweep_cursor;
create policy usage_sweep_cursor_owner_backfill on public.usage_sweep_cursor
  for all to evidgate_owner
  using (true)
  with check (true);

revoke all on public.usage_sweep_cursor from public;
revoke all on public.usage_sweep_cursor from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert, update on public.usage_sweep_cursor to evidgate_app;

-- The sweep's keyset: one tenant's accepted batches by receipt time. event_batch_run leads with run_id, so it cannot
-- serve that order.
create index if not exists event_batch_org_accepted
  on public.event_batch (org_id, created_at, id) where accepted > 0;

-- What the gate has admitted this UTC month: what the ledger holds, plus the accepted batches no ledger row
-- meters yet. The billing key format is owned by UsageBatchAcceptedContract.BillingKey.
create or replace function evidgate.usage_plan_results_usage(p_org_id uuid)
returns numeric
language sql
stable
set search_path = ''
as $$
  select greatest(
    coalesce((select sum(l.quantity)
                from public.usage_ledger_entry l
               where l.org_id = p_org_id
                 and l.metric = 'results'
                 and l.period = to_char(now() at time zone 'UTC', 'YYYY-MM')
                 -- A row moved here from a billed month was admitted then; a correction was never admitted.
                 and l.original_period is null
                 and l.adjustment_of is null), 0)
    + coalesce((select sum(b.accepted)
                  from public.event_batch b
                 where b.org_id = p_org_id
                   and b.accepted > 0
                   and b.created_at >= date_trunc('month', now() at time zone 'UTC') at time zone 'UTC'
                   and b.created_at
                       < (date_trunc('month', now() at time zone 'UTC') + interval '1 month') at time zone 'UTC'
                   and not exists (
                     select 1
                       from public.usage_ledger_entry l
                      where l.org_id = b.org_id
                        and l.billing_key = 'batch:' || b.id::text || ':event')), 0),
    0)
$$;

-- The script stability job's bounded org scan: orgs that approved a script revision in the half-open UTC window. An
-- approval needs no authoring activity, so gate_metric_org_ids would leave such an org out. Only org ids cross the
-- boundary; the owner_backfill policies let the definer see rows under FORCE RLS.
create or replace function evidgate.gate_metric_script_org_ids(
  p_from date,
  p_to date,
  p_after uuid,
  p_limit integer) returns setof uuid
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    with window_bounds as (
      select (p_from::timestamp at time zone 'UTC') as from_ts,
             (p_to::timestamp at time zone 'UTC') as to_ts
    )
    select o.id
      from public.organization o
     cross join window_bounds w
     where o.id > coalesce(p_after, '00000000-0000-0000-0000-000000000000'::uuid)
       and exists (
             select 1 from public.script_revision r
              where r.org_id = o.id
                and r.approved_at >= w.from_ts and r.approved_at < w.to_ts)
     order by o.id
     limit least(greatest(coalesce(p_limit, 100), 1), 1000)
  $$;

-- lint: audit-deferred shared-org-id-projection evidgate.gate_metric_script_org_ids
-- A per-call audit row has no tenant to belong to: the projection spans orgs and audit_log.org_id is NOT NULL, as for
-- gate_metric_org_ids. The fire is observed through the task row the job writes, so no audit is owed.
revoke all on function evidgate.gate_metric_script_org_ids(date, date, uuid, integer) from public;
grant execute on function evidgate.gate_metric_script_org_ids(date, date, uuid, integer) to evidgate_worker_sched;
