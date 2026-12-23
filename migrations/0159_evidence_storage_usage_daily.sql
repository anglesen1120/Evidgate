-- One row per project and closed UTC day: what the day-end snapshot held, how long bytes were held, and how
-- many artifacts were rejected that day. The Worker writes it in the same transaction as the usage-ledger entry
-- and never rewrites it, so the billed figure and this row cannot drift apart. Keep rows at least 400 days.

set local lock_timeout = '5s';

create table if not exists public.storage_usage_daily (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  day date not null,
  bytes_stored bigint not null,
  objects integer not null,
  byte_seconds numeric not null,
  gb_month numeric not null,
  -- Nothing measures egress yet: the figure is null and the reason says why, never a zero.
  egress_bytes bigint,
  egress_unavailable_reason text default 'unavailable',
  artifact_failures integer not null,
  created_at timestamptz not null default now(),
  constraint storage_usage_daily_pkey primary key (id),
  constraint storage_usage_daily_org_id_uq unique (org_id, id),
  constraint storage_usage_daily_day_uq unique (org_id, project_id, day),
  constraint storage_usage_daily_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint storage_usage_daily_non_negative_chk check (
    bytes_stored >= 0 and objects >= 0 and byte_seconds >= 0 and gb_month >= 0 and artifact_failures >= 0
    and (egress_bytes is null or egress_bytes >= 0)),
  constraint storage_usage_daily_egress_chk check (
    (egress_bytes is null) = (egress_unavailable_reason is not null)),
  constraint storage_usage_daily_egress_reason_chk check (
    egress_unavailable_reason is null or egress_unavailable_reason = 'unavailable')
);

alter table public.storage_usage_daily enable row level security;
alter table public.storage_usage_daily force row level security;

drop policy if exists storage_usage_daily_tenant on public.storage_usage_daily;
create policy storage_usage_daily_tenant on public.storage_usage_daily
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists storage_usage_daily_owner_backfill on public.storage_usage_daily;
create policy storage_usage_daily_owner_backfill on public.storage_usage_daily
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges hand evidgate_app full DML and evidgate_operator SELECT on every new table.
revoke all on public.storage_usage_daily from public;
revoke all on public.storage_usage_daily from evidgate_app;
revoke all on public.storage_usage_daily from evidgate_operator;
revoke all on public.storage_usage_daily from evidgate_worker_sched;
grant select, insert on public.storage_usage_daily to evidgate_app;

-- The daily roll-up reads one project's artifacts by state and by the instant they left it.
create index if not exists artifact_project_state_idx
  on public.artifact (org_id, project_id, state, updated_at);
