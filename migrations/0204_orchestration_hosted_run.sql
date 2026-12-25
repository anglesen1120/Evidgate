-- 0204_orchestration_hosted_run.sql
-- Why: a user can ask Evidgate to run an approved script against a staging site the project declared. The request
--   has to be a durable record, its job must be invisible to every customer agent, and the run it creates has to
--   count as evidence exactly like a CI run.
-- What: public.hosted_egress_origin (the sites a project lets the hosted runner reach) and public.hosted_run_request
--   (which revision and origin a hosted run was asked for), both tenant tables under FORCE row level security.
--   public.job gains executor ('agent' | 'hosted'); a hosted job has no pool. run.origin and the script stability
--   record gain 'hosted'. The permission hosted_run:create is seeded. The job sweep's cross-tenant probe also
--   answers organizations with an unclaimed hosted job past its queue timeout.
-- Guards: an origin's host and port never change and it is removed once, never un-removed; a request is append-only;
--   a request names a run, revision and origin of its own project through composite keys; exactly the hosted jobs
--   have no pool.
-- Lock: two new tables; ACCESS EXCLUSIVE on job (metadata, two checks scanning the job table) and on run
--   (metadata only, the check is added NOT VALID); SHARE on script_revision to build its new key; lock_timeout 5 s
--   stops a deploy that queues behind a writer.
-- Rollback: stop hosted admission and roll the API back. The new columns, tables and wider checks may stay.
set local lock_timeout = '5s';

do $seed$
begin
  insert into public.permission (code, resource, action, description, sensitive, reserved, tenant_assignable)
  values ('hosted_run:create', 'hosted_run', 'create',
          'Ask Evidgate to run an approved script against a declared staging origin on the hosted runner.',
          false, false, true)
  on conflict (code) do nothing;

  insert into public.role_permission (id, org_id, role_id, permission_code)
  select uuidv7(), null, r.id, 'hosted_run:create'
    from public.role r
   where r.org_id is null and r.code in ('qa_engineer', 'test_maintainer', 'tenant_admin')
  on conflict (role_id, permission_code) do nothing;
end
$seed$;

create table if not exists public.hosted_egress_origin (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  host text not null,
  port integer not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  removed_at timestamptz,
  constraint hosted_egress_origin_pkey primary key (id),
  constraint hosted_egress_origin_org_id_key unique (org_id, id),
  constraint hosted_egress_origin_project_key unique (org_id, project_id, id),
  constraint hosted_egress_origin_project_fk foreign key (org_id, project_id) references public.project (org_id, id),
  -- The application normalizes; this only keeps a name that is not a lower-case dotted host from being stored.
  constraint hosted_egress_origin_host_check check (
    char_length(host) <= 253
    and host ~ '^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$'),
  constraint hosted_egress_origin_port_check check (port between 1 and 65535)
);

-- One live declaration per site; also serves the project's list.
create unique index if not exists hosted_egress_origin_live_key
  on public.hosted_egress_origin (org_id, project_id, host, port) where removed_at is null;

create or replace function evidgate.hosted_egress_origin_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'hosted_origin_immutable: only the owner erasure path deletes an origin (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if tg_op = 'INSERT' then
      if new.removed_at is not null then
        raise exception 'hosted_origin_immutable: an origin is inserted live' using errcode = '23514';
      end if;
      return new;
    end if;

    if old.removed_at is not null
       or new.removed_at is null
       or (to_jsonb(new) - 'removed_at') is distinct from (to_jsonb(old) - 'removed_at') then
      raise exception 'hosted_origin_immutable: an origin only goes from live to removed (UPDATE)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.hosted_egress_origin_guard() from public;
grant execute on function evidgate.hosted_egress_origin_guard() to evidgate_app;

drop trigger if exists hosted_egress_origin_guard on public.hosted_egress_origin;
create trigger hosted_egress_origin_guard
  before insert or update or delete on public.hosted_egress_origin
  for each row execute function evidgate.hosted_egress_origin_guard();

-- Runs after the guard (trigger names fire in order), so the guard compares the row as the writer sent it.
drop trigger if exists hosted_egress_origin_set_updated_at_and_version on public.hosted_egress_origin;
create trigger hosted_egress_origin_set_updated_at_and_version
  before update on public.hosted_egress_origin
  for each row execute function public.set_updated_at_and_version();

alter table public.script_revision drop constraint if exists script_revision_hosted_key;
alter table public.script_revision
  add constraint script_revision_hosted_key unique (org_id, project_id, id, script_id, content_hash);

create table if not exists public.hosted_run_request (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  run_id uuid not null,
  script_revision_id uuid not null,
  script_id uuid not null,
  content_hash text not null,
  origin_id uuid not null,
  created_at timestamptz not null default now(),
  constraint hosted_run_request_pkey primary key (id),
  constraint hosted_run_request_org_id_key unique (org_id, id),
  constraint hosted_run_request_run_key unique (org_id, run_id),
  constraint hosted_run_request_run_fk foreign key (org_id, project_id, run_id)
    references public.run (org_id, project_id, id),
  constraint hosted_run_request_revision_fk
    foreign key (org_id, project_id, script_revision_id, script_id, content_hash)
    references public.script_revision (org_id, project_id, id, script_id, content_hash),
  constraint hosted_run_request_origin_fk foreign key (org_id, project_id, origin_id)
    references public.hosted_egress_origin (org_id, project_id, id)
);

create index if not exists hosted_run_request_origin_idx
  on public.hosted_run_request (org_id, project_id, origin_id);
create index if not exists hosted_run_request_revision_idx
  on public.hosted_run_request (org_id, project_id, script_revision_id);

create or replace function evidgate.hosted_run_request_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception 'hosted_run_request_immutable: a request is append-only (UPDATE)' using errcode = '23514';
    elsif current_user <> 'evidgate_owner' then
      raise exception 'hosted_run_request_immutable: only the owner erasure path deletes a request (DELETE)'
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.hosted_run_request_immutable() from public;
grant execute on function evidgate.hosted_run_request_immutable() to evidgate_app;

drop trigger if exists hosted_run_request_immutable on public.hosted_run_request;
create trigger hosted_run_request_immutable
  before update or delete on public.hosted_run_request
  for each row execute function evidgate.hosted_run_request_immutable();

alter table public.hosted_egress_origin enable row level security;
alter table public.hosted_egress_origin force row level security;
alter table public.hosted_run_request enable row level security;
alter table public.hosted_run_request force row level security;

drop policy if exists hosted_egress_origin_app_tenant on public.hosted_egress_origin;
create policy hosted_egress_origin_app_tenant on public.hosted_egress_origin
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists hosted_run_request_app_tenant on public.hosted_run_request;
create policy hosted_run_request_app_tenant on public.hosted_run_request
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists hosted_egress_origin_owner_backfill on public.hosted_egress_origin;
create policy hosted_egress_origin_owner_backfill on public.hosted_egress_origin
  for all to evidgate_owner using (true) with check (true);

drop policy if exists hosted_run_request_owner_backfill on public.hosted_run_request;
create policy hosted_run_request_owner_backfill on public.hosted_run_request
  for all to evidgate_owner using (true) with check (true);

-- The operator and worker roles read neither table.
revoke all on public.hosted_egress_origin from public;
revoke all on public.hosted_egress_origin from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.hosted_egress_origin to evidgate_app;
grant insert (id, org_id, project_id, host, port) on public.hosted_egress_origin to evidgate_app;
grant update (removed_at) on public.hosted_egress_origin to evidgate_app;

revoke all on public.hosted_run_request from public;
revoke all on public.hosted_run_request from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.hosted_run_request to evidgate_app;
grant insert (id, org_id, project_id, run_id, script_revision_id, script_id, content_hash, origin_id)
  on public.hosted_run_request to evidgate_app;

-- A hosted job belongs to no customer pool, so no agent's claim can select it.
alter table public.job add column if not exists executor text not null default 'agent';
alter table public.job alter column pool_id drop not null;
alter table public.job drop constraint if exists job_executor_check;
alter table public.job add constraint job_executor_check check (executor in ('agent', 'hosted'));
alter table public.job drop constraint if exists job_executor_pool_check;
alter table public.job add constraint job_executor_pool_check check ((executor = 'hosted') = (pool_id is null));
grant insert (executor) on public.job to evidgate_app;

-- The sweep ends hosted jobs that no runner claimed in time.
create index if not exists job_hosted_queued_idx
  on public.job (org_id, queue_timeout_at) where executor = 'hosted' and state = 'queued';

-- 0198's guard with executor added to what never changes.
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
       or new.executor is distinct from old.executor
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

-- 0200's probe with one more source of work; it answers organization ids only.
create or replace function evidgate.orgs_with_job_lease_work(p_limit integer)
  returns table (org_id uuid)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select w.org_id
      from (
        select l.org_id
          from public.job_lease l
         where l.outcome = 'active'
           and l.expires_at <= now()
        union
        select j.org_id
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.state in ('queued', 'leased', 'running')
           and r.state in ('complete', 'incomplete')
        union
        select j.org_id
          from public.job j
         where j.executor = 'hosted'
           and j.state = 'queued'
           and j.queue_timeout_at <= now()
      ) w
     order by w.org_id
     limit least(greatest(coalesce(p_limit, 500), 1), 5000)
  $$;

-- lint: audit-deferred platform-retention evidgate.orgs_with_job_lease_work
-- The probe changes nothing.
revoke all on function evidgate.orgs_with_job_lease_work(integer) from public;
grant execute on function evidgate.orgs_with_job_lease_work(integer) to evidgate_worker_sched;

-- A hosted run is evidence like a CI run: the run may carry the origin and the stability record may count it.
-- NOT VALID: the narrower checks already proved every existing row.
alter table public.run
  drop constraint if exists run_origin_check,
  add constraint run_origin_check check (origin in ('ci', 'local', 'unknown', 'hosted')) not valid;

alter table public.generated_script_run
  drop constraint if exists generated_script_run_origin_check,
  add constraint generated_script_run_origin_check
    check (run_origin in ('ci', 'local', 'unknown', 'hosted')) not valid;

alter table public.generated_script_run
  drop constraint if exists generated_script_run_build_check,
  add constraint generated_script_run_build_check check (
    outcome = 'excluded'
    or (run_origin in ('ci', 'hosted') and test_commit is not null and environment_revision_id is not null
        and components_hash is not null and case_revision_id is not null and attempt_no >= 1)) not valid;
