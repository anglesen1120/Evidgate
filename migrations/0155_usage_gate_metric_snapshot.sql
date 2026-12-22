-- 0155_usage_gate_metric_snapshot.sql
--
-- Platform-scope, append-only store of the product phase-gate metrics (G1-G3). One
-- row is an immutable observation of one metric over one period: no org_id and no
-- tenant identifier of any kind, only counts, rates and closed reasons. A
-- recomputation appends a newer row with a fresh computed_at; the read resolves the
-- newest row per metric by (computed_at desc, id desc).
--
-- WHY NO TABLE PRIVILEGE. Every runtime role holds nothing on the table and no
-- policy names one. The write is an owner-owned SECURITY DEFINER function that
-- stamps recorded_by and computed_at, and the operator read is a second definer with
-- EXECUTE for evidgate_app alone. The 0088 pattern granted SELECT to
-- evidgate_operator with no policy, which reads zero rows under FORCE RLS; here a
-- stored row must be readable through the ingress role, so the read goes through
-- the definer instead of a grant.
--
-- Idempotent in the shape the README's file contract allows: create table if not
-- exists, create or replace function, drop trigger/policy if exists before create,
-- re-stated revoke/grant statements.
--
-- Rollback: drop trigger if exists gate_metric_snapshot_append_only on
-- public.gate_metric_snapshot; drop function if exists
-- evidgate.read_gate_metric_snapshots(text, text, date, date, boolean, timestamptz, uuid, integer);
-- drop function if exists evidgate.record_gate_metric_snapshot(jsonb);
-- drop function if exists evidgate.gate_metric_org_ids(date, date, uuid, integer);
-- drop function if exists evidgate.gate_metric_snapshot_append_only();
-- drop table if exists public.gate_metric_snapshot; -- and remove the platform row
-- from contracts/rls-exceptions.txt in the same change.

set local lock_timeout = '5s';

create table if not exists public.gate_metric_snapshot (
  id uuid not null,
  gate text not null,
  metric text not null,
  period_start date not null,
  period_end date not null,
  numerator numeric null,
  denominator numeric null,
  value numeric null,
  unavailable_reason text null,
  sample_counts jsonb not null default '{}'::jsonb,
  metric_version integer not null,
  computed_at timestamptz not null default now(),
  recorded_by text not null,
  constraint gate_metric_snapshot_pkey primary key (id),
  constraint gate_metric_snapshot_gate_check check (gate in ('g1', 'g2', 'g3')),
  constraint gate_metric_snapshot_metric_check check (metric in (
    'g1_active_teams', 'g1_teams_three_weeks', 'g1_weekly_return', 'g1_usage_share',
    'g1_exports', 'g1_cost_per_ai_action',
    'g2_three_of_three_share',
    'g3_drift_class_precision', 'g3_proposal_acceptance_rate', 'g3_false_repair_rate',
    'g3_adjudicated_proposals', 'g3_adjudicated_false_repairs')),
  constraint gate_metric_snapshot_period_check check (period_start <= period_end),
  constraint gate_metric_snapshot_unavailable_reason_check check (
    unavailable_reason is null or unavailable_reason in (
      'insufficient_sample', 'incomplete_cost', 'export_not_recorded', 'not_computed',
      'corpus_unbuilt', 'adjudication_missing', 'no_shipped_scripts', 'threshold_owner_decision_open')),
  constraint gate_metric_snapshot_sample_counts_check check (
    jsonb_typeof(sample_counts) = 'object' and pg_column_size(sample_counts) <= 4096),
  constraint gate_metric_snapshot_metric_version_check check (metric_version >= 1),
  constraint gate_metric_snapshot_recorded_by_check check (recorded_by in ('gate_metrics_snapshot'))
);

create index if not exists gate_metric_snapshot_gate_metric_computed_idx
  on public.gate_metric_snapshot (gate, metric, computed_at desc);

create index if not exists gate_metric_snapshot_period_end_computed_idx
  on public.gate_metric_snapshot (period_end desc, computed_at desc);

-- Append-only at two layers, as 0088 records: the guard refuses UPDATE and DELETE
-- with 23514 for every statement that reaches a row, and FORCE RLS gives the owner
-- insert/select policies only, so the owner's own UPDATE/DELETE matches zero rows.
create or replace function evidgate.gate_metric_snapshot_append_only() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    raise exception 'gate_metric_snapshot is append-only: % is refused', tg_op
      using errcode = '23514';
  end
  $$;

revoke all on function evidgate.gate_metric_snapshot_append_only() from public;

drop trigger if exists gate_metric_snapshot_append_only on public.gate_metric_snapshot;
create trigger gate_metric_snapshot_append_only
  before update or delete on public.gate_metric_snapshot
  for each row execute function evidgate.gate_metric_snapshot_append_only();

alter table public.gate_metric_snapshot enable row level security;
alter table public.gate_metric_snapshot force row level security;

drop policy if exists gate_metric_snapshot_owner_insert on public.gate_metric_snapshot;
create policy gate_metric_snapshot_owner_insert on public.gate_metric_snapshot
  for insert
  to evidgate_owner
  with check (true);

drop policy if exists gate_metric_snapshot_owner_read on public.gate_metric_snapshot;
create policy gate_metric_snapshot_owner_read on public.gate_metric_snapshot
  for select
  to evidgate_owner
  using (true);

-- No `TO evidgate_operator` policy: the operator read goes through
-- evidgate.read_gate_metric_snapshots, EXECUTE'd by evidgate_app, and the table
-- carries no tenant column for an operator predicate to judge.
drop policy if exists gate_metric_snapshot_operator_read on public.gate_metric_snapshot;

-- 0001's default privileges hand evidgate_app full DML and evidgate_operator SELECT
-- on every table created in public, so these revokes are load-bearing. TRUNCATE is
-- revoked for every runtime role with the same statement (the owner is not a
-- runtime role and empties the table only through a documented owner purge).
revoke all on public.gate_metric_snapshot from public;
revoke all on public.gate_metric_snapshot from evidgate_app;
revoke all on public.gate_metric_snapshot from evidgate_operator;
revoke all on public.gate_metric_snapshot from evidgate_worker_sched;

-- The job's bounded org scan: orgs with an authoring version, an authoring
-- generation or an authoring.import/authoring.export audit row in the half-open
-- window. Only org ids cross the boundary; the per-org counts are read inside each
-- org's own tenant scope.
create or replace function evidgate.gate_metric_org_ids(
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
       and (exists (
              select 1 from public.authoring_version v
               where v.org_id = o.id
                 and v.created_at >= w.from_ts and v.created_at < w.to_ts)
            or exists (
              select 1 from public.authoring_generation g
               where g.org_id = o.id
                 and g.created_at >= w.from_ts and g.created_at < w.to_ts)
            or exists (
              select 1 from public.audit_log a
               where a.org_id = o.id
                 and a.action in ('authoring.import', 'authoring.export')
                 and a.created_at >= w.from_ts and a.created_at < w.to_ts))
     order by o.id
     limit least(greatest(coalesce(p_limit, 100), 1), 1000)
  $$;

-- lint: audit-deferred shared-org-id-projection evidgate.gate_metric_org_ids
-- A per-call audit row has no tenant to belong to: the projection spans orgs and
-- audit_log.org_id is NOT NULL, exactly like usage_ledger_org_ids. The fire and its
-- org count are observed through the task row the job writes, so no audit is owed.
-- lint: audit-deferred platform-metric-store evidgate.record_gate_metric_snapshot, evidgate.read_gate_metric_snapshots
-- The rows belong to no tenant, so no audit_log row can name one. The job is observed through its task row and the
-- operator read through a counter.
revoke all on function evidgate.gate_metric_org_ids(date, date, uuid, integer) from public;
grant execute on function evidgate.gate_metric_org_ids(date, date, uuid, integer) to evidgate_worker_sched;

-- The job's only write: the whole set of rows in one statement, with recorded_by
-- and computed_at stamped here and never accepted from the caller.
create or replace function evidgate.record_gate_metric_snapshot(p_rows jsonb)
  returns integer
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_inserted integer;
  begin
    if p_rows is null or jsonb_typeof(p_rows) <> 'array' then
      raise exception 'gate metric snapshot rows must be a json array'
        using errcode = '22023';
    end if;

    insert into public.gate_metric_snapshot
      (id, gate, metric, period_start, period_end, numerator, denominator, value,
       unavailable_reason, sample_counts, metric_version, computed_at, recorded_by)
    select r.id, r.gate, r.metric, r.period_start, r.period_end, r.numerator, r.denominator,
           r.value, r.unavailable_reason, coalesce(r.sample_counts, '{}'::jsonb),
           r.metric_version, now(), 'gate_metrics_snapshot'
      from jsonb_to_recordset(p_rows) as r(
        id uuid,
        gate text,
        metric text,
        period_start date,
        period_end date,
        numerator numeric,
        denominator numeric,
        value numeric,
        unavailable_reason text,
        sample_counts jsonb,
        metric_version integer);

    get diagnostics v_inserted = row_count;
    if v_inserted = 0 then
      raise exception 'gate metric snapshot rows must not be empty'
        using errcode = '22023';
    end if;

    return v_inserted;
  end
  $$;

revoke all on function evidgate.record_gate_metric_snapshot(jsonb) from public;
grant execute on function evidgate.record_gate_metric_snapshot(jsonb) to evidgate_worker_sched;

-- The operator read path: filters period_end, clamps the page to 1..200, and in
-- latest mode returns one row per metric by (computed_at desc, id desc). It runs
-- as the owner because no runtime role holds a table privilege.
create or replace function evidgate.read_gate_metric_snapshots(
  p_gate text,
  p_metric text,
  p_from date,
  p_to date,
  p_latest_only boolean,
  p_after_ts timestamptz,
  p_after_id uuid,
  p_limit integer) returns setof public.gate_metric_snapshot
  language plpgsql
  stable
  security definer
  set search_path = ''
  as $$
  declare
    v_limit integer := least(greatest(coalesce(p_limit, 200), 1), 200);
  begin
    if coalesce(p_latest_only, false) then
      return query
        select t.id, t.gate, t.metric, t.period_start, t.period_end, t.numerator,
               t.denominator, t.value, t.unavailable_reason, t.sample_counts,
               t.metric_version, t.computed_at, t.recorded_by
          from (
            select distinct on (s.metric) s.*
              from public.gate_metric_snapshot s
             where (p_gate is null or s.gate = p_gate)
               and (p_metric is null or s.metric = p_metric)
               and (p_from is null or s.period_end >= p_from)
               and (p_to is null or s.period_end <= p_to)
             order by s.metric, s.computed_at desc, s.id desc
          ) t
         order by t.computed_at desc, t.id desc
         limit v_limit;
    else
      return query
        select s.id, s.gate, s.metric, s.period_start, s.period_end, s.numerator,
               s.denominator, s.value, s.unavailable_reason, s.sample_counts,
               s.metric_version, s.computed_at, s.recorded_by
          from public.gate_metric_snapshot s
         where (p_gate is null or s.gate = p_gate)
           and (p_metric is null or s.metric = p_metric)
           and (p_from is null or s.period_end >= p_from)
           and (p_to is null or s.period_end <= p_to)
           and (p_after_ts is null or (s.computed_at, s.id) < (p_after_ts, coalesce(p_after_id, '00000000-0000-0000-0000-000000000000'::uuid)))
         order by s.computed_at desc, s.id desc
         limit v_limit;
    end if;
  end
  $$;

revoke all on function evidgate.read_gate_metric_snapshots(text, text, date, date, boolean, timestamptz, uuid, integer) from public;
grant execute on function evidgate.read_gate_metric_snapshots(text, text, date, date, boolean, timestamptz, uuid, integer) to evidgate_app;
