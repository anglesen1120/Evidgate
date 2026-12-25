-- 0198_orchestration_job_lease.sql
-- Why: an agent can prove who it is and which pool it serves, but no work can reach it. A job is one shard of a run
--   waiting for a pool; a lease is one agent's time-limited right to it, fenced by an epoch so an agent that stopped
--   answering cannot come back and report on work another agent now holds.
-- What: public.job and public.job_lease, two tenant tables under FORCE row level security. The app role inserts a job
--   queued, moves only its state, epoch and execution deadline, and only extends or ends a lease. The permissions
--   job:claim and job:execute stop being reserved, since the routes that enforce them ship now.
-- Guards: a job's identity, pool, document and namespace never change; state follows one adjacency; only a claim
--   raises the epoch, by one; a side-effecting job is never queued again; a final job and an ended lease never change;
--   a job has at most one active lease.
-- Lock: two new tables and two rows of public.permission; the foreign keys take SHARE ROW EXCLUSIVE on run,
--   agent_pool and service_identity for the rest of the transaction (writes wait, reads continue); lock_timeout 5 s
--   stops a deploy that queues behind a writer.
-- Rollback: stop the routes, then drop public.job_lease, public.job, evidgate.job_guard() and
--   evidgate.job_lease_guard(), and set the two permissions reserved again. Nothing else reads them.
set local lock_timeout = '5s';

do $seed$
begin
  update public.permission
     set reserved = false
   where code in ('job:claim', 'job:execute');
end
$seed$;

create table if not exists public.job (
  id uuid not null,
  org_id uuid not null,
  run_id uuid not null,
  shard_id text not null,
  pool_id uuid not null,
  capability_requirement jsonb not null,
  -- No reference: a document that is missing must be detected by the claim, not assumed present.
  job_spec_hash text not null,
  side_effecting boolean not null,
  run_namespace text not null,
  state text not null default 'queued',
  -- The number of leases the job has had; only a claim raises it.
  epoch integer not null default 0,
  queue_timeout_at timestamptz,
  execution_timeout_at timestamptz,
  attempt_count integer not null default 1,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint job_pkey primary key (id),
  constraint job_org_id_key unique (org_id, id),
  constraint job_shard_attempt_key unique (org_id, run_id, shard_id, attempt_count),
  constraint job_run_fk foreign key (org_id, run_id) references public.run (org_id, id),
  constraint job_pool_fk foreign key (org_id, pool_id) references public.agent_pool (org_id, id),
  constraint job_shard_id_check check (shard_id ~ '^shard-[1-9][0-9]*$' and char_length(shard_id) <= 128),
  constraint job_capability_requirement_check check (jsonb_typeof(capability_requirement) = 'object'),
  constraint job_capability_requirement_size_check check (octet_length(capability_requirement::text) <= 32768),
  constraint job_spec_hash_check check (job_spec_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint job_run_namespace_check check (char_length(run_namespace) between 1 and 128),
  constraint job_state_check check (
    state in ('queued', 'leased', 'running', 'finished', 'lost', 'canceled', 'unschedulable')),
  constraint job_epoch_check check (epoch >= 0),
  constraint job_attempt_count_check check (attempt_count >= 1),
  constraint job_version_check check (version >= 1)
);

-- The claim walks one pool's queued jobs oldest first without sorting.
create index if not exists job_claim_idx on public.job (org_id, pool_id, created_at, id) where state = 'queued';
-- The expiry sweep of a claim reads only the pool's held jobs.
create index if not exists job_held_idx on public.job (org_id, pool_id) where state in ('leased', 'running');

create table if not exists public.job_lease (
  id uuid not null,
  org_id uuid not null,
  job_id uuid not null,
  service_identity_id uuid not null,
  epoch integer not null,
  leased_at timestamptz not null,
  heartbeat_at timestamptz not null,
  expires_at timestamptz not null,
  outcome text not null default 'active',
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint job_lease_pkey primary key (id),
  constraint job_lease_org_id_key unique (org_id, id),
  constraint job_lease_epoch_key unique (org_id, job_id, epoch),
  constraint job_lease_job_fk foreign key (org_id, job_id) references public.job (org_id, id),
  constraint job_lease_identity_fk foreign key (org_id, service_identity_id)
    references public.service_identity (org_id, id),
  constraint job_lease_epoch_check check (epoch >= 1),
  constraint job_lease_outcome_check check (outcome in ('active', 'completed', 'expired', 'released')),
  constraint job_lease_version_check check (version >= 1)
);

create unique index if not exists job_lease_active_key on public.job_lease (org_id, job_id) where outcome = 'active';
create index if not exists job_lease_identity_idx on public.job_lease (org_id, service_identity_id);

drop trigger if exists job_set_updated_at_and_version on public.job;
create trigger job_set_updated_at_and_version
  before update on public.job
  for each row execute function public.set_updated_at_and_version();

drop trigger if exists job_lease_set_updated_at_and_version on public.job_lease;
create trigger job_lease_set_updated_at_and_version
  before update on public.job_lease
  for each row execute function public.set_updated_at_and_version();

create or replace function evidgate.job_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.state <> 'queued' or new.epoch <> 0 then
        raise exception 'job_state_invalid: a job is inserted queued with epoch 0' using errcode = '23514';
      end if;
      return new;
    end if;

    if old.state in ('finished', 'lost', 'canceled', 'unschedulable') then
      raise exception 'job_final: a % job never changes', old.state using errcode = '23514';
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.run_id is distinct from old.run_id
       or new.shard_id is distinct from old.shard_id
       or new.pool_id is distinct from old.pool_id
       or new.capability_requirement is distinct from old.capability_requirement
       or new.job_spec_hash is distinct from old.job_spec_hash
       or new.side_effecting is distinct from old.side_effecting
       or new.run_namespace is distinct from old.run_namespace
       or new.queue_timeout_at is distinct from old.queue_timeout_at
       or new.attempt_count is distinct from old.attempt_count
       or new.created_at is distinct from old.created_at then
      raise exception 'job_immutable: what a job is never changes (UPDATE)' using errcode = '23514';
    end if;

    if new.state is distinct from old.state
       and not ((old.state = 'queued' and new.state in ('leased', 'canceled', 'unschedulable'))
                or (old.state = 'leased' and new.state in ('running', 'finished', 'queued', 'lost', 'canceled'))
                or (old.state = 'running' and new.state in ('finished', 'queued', 'lost', 'canceled'))) then
      raise exception 'job_state_invalid: % -> %', old.state, new.state using errcode = '23514';
    end if;

    if old.state = 'queued' and new.state = 'leased' then
      if new.epoch <> old.epoch + 1 then
        raise exception 'job_epoch_invalid: a claim raises the epoch by one' using errcode = '23514';
      end if;
    elsif new.epoch <> old.epoch or new.execution_timeout_at is distinct from old.execution_timeout_at then
      raise exception 'job_epoch_invalid: only a claim moves the epoch and the deadline' using errcode = '23514';
    end if;

    if old.side_effecting and old.state <> 'queued' and new.state = 'queued' then
      raise exception 'job_state_invalid: a side-effecting job is never queued again' using errcode = '23514';
    end if;

    return new;
  end
  $$;

create or replace function evidgate.job_lease_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.outcome <> 'active' then
        raise exception 'job_lease_state_invalid: a lease is inserted active' using errcode = '23514';
      end if;
      return new;
    end if;

    if old.outcome <> 'active' then
      raise exception 'job_lease_final: an ended lease never changes' using errcode = '23514';
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.job_id is distinct from old.job_id
       or new.service_identity_id is distinct from old.service_identity_id
       or new.epoch is distinct from old.epoch
       or new.leased_at is distinct from old.leased_at
       or new.created_at is distinct from old.created_at then
      raise exception 'job_lease_immutable: who holds a lease never changes (UPDATE)' using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.job_guard() from public;
grant execute on function evidgate.job_guard() to evidgate_app;
revoke all on function evidgate.job_lease_guard() from public;
grant execute on function evidgate.job_lease_guard() to evidgate_app;

drop trigger if exists job_guard on public.job;
create trigger job_guard
  before insert or update on public.job
  for each row execute function evidgate.job_guard();

drop trigger if exists job_lease_guard on public.job_lease;
create trigger job_lease_guard
  before insert or update on public.job_lease
  for each row execute function evidgate.job_lease_guard();

alter table public.job enable row level security;
alter table public.job force row level security;
alter table public.job_lease enable row level security;
alter table public.job_lease force row level security;

drop policy if exists job_app_tenant on public.job;
create policy job_app_tenant on public.job
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists job_lease_app_tenant on public.job_lease;
create policy job_lease_app_tenant on public.job_lease
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

-- `force row level security` applies to the table owner too: the migration and erasure role needs its own policy.
drop policy if exists job_owner_backfill on public.job;
create policy job_owner_backfill on public.job
  for all to evidgate_owner using (true) with check (true);

drop policy if exists job_lease_owner_backfill on public.job_lease;
create policy job_lease_owner_backfill on public.job_lease
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The inserts leave
-- state, epoch, outcome, version and both timestamps at their defaults. The operator and worker roles read neither.
revoke all on public.job from public;
revoke all on public.job from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.job to evidgate_app;
grant insert (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
              run_namespace, queue_timeout_at, attempt_count) on public.job to evidgate_app;
grant update (state, epoch, execution_timeout_at) on public.job to evidgate_app;

revoke all on public.job_lease from public;
revoke all on public.job_lease from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.job_lease to evidgate_app;
grant insert (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
  on public.job_lease to evidgate_app;
grant update (heartbeat_at, expires_at, outcome) on public.job_lease to evidgate_app;
