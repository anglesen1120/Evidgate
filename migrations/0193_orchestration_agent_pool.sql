-- 0193_orchestration_agent_pool.sql
-- Why: a tenant administrator declares the pools a tenant's own agents run in. A pool has a key unique in its
--   organization, a concurrency cap and a capability document; jobs are matched against it when they are claimed.
-- What: public.agent_pool, a tenant table under FORCE row level security. A pool is disabled, never deleted by the
--   application: the app role holds no DELETE grant and may update only the cap, the capability and the state. The
--   permissions agent_pool:read and agent_pool:write stop being reserved, since the routes that enforce them ship now.
-- Guards: the key, the organization, the id and created_at never change for any role; state moves only between
--   active and disabled.
-- Lock: one new table and two rows of public.permission; the foreign key takes SHARE ROW EXCLUSIVE on organization
--   for the rest of the transaction (writes wait, reads continue); lock_timeout 5 s stops a deploy that queues behind
--   a writer.
-- Rollback: stop the routes, then drop public.agent_pool and evidgate.agent_pool_guard(), and set the two permissions
--   reserved again. Nothing else reads them.
set local lock_timeout = '5s';

do $seed$
begin
  update public.permission
     set reserved = false
   where code in ('agent_pool:read', 'agent_pool:write');
end
$seed$;

create table if not exists public.agent_pool (
  id uuid not null,
  org_id uuid not null,
  pool_key text not null,
  concurrency_cap integer not null,
  capability jsonb not null,
  state text not null default 'active',
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint agent_pool_pkey primary key (id),
  constraint agent_pool_org_id_key unique (org_id, id),
  constraint agent_pool_pool_key_key unique (org_id, pool_key),
  constraint agent_pool_org_fk foreign key (org_id) references public.organization (id),
  constraint agent_pool_pool_key_check check (pool_key ~ '^[a-z0-9-]{1,64}$'),
  constraint agent_pool_concurrency_cap_check check (concurrency_cap between 1 and 100),
  constraint agent_pool_state_check check (state in ('active', 'disabled')),
  constraint agent_pool_capability_check check (jsonb_typeof(capability) = 'object'),
  -- The schema caps the sent text at 16384 bytes; jsonb prints a space after every ":" and ",", so the stored text
  -- may be larger and this bound leaves room for that.
  constraint agent_pool_capability_size_check check (octet_length(capability::text) <= 32768),
  constraint agent_pool_version_check check (version >= 1)
);

-- The list walks one organization oldest first.
create index if not exists agent_pool_org_created_idx on public.agent_pool (org_id, created_at, id);

drop trigger if exists agent_pool_set_updated_at_and_version on public.agent_pool;
create trigger agent_pool_set_updated_at_and_version
  before update on public.agent_pool
  for each row execute function public.set_updated_at_and_version();

create or replace function evidgate.agent_pool_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.pool_key is distinct from old.pool_key
       or new.created_at is distinct from old.created_at then
      raise exception 'agent_pool_immutable: a pool identity and key never change (UPDATE)'
        using errcode = '23514';
    end if;

    if new.state is distinct from old.state
       and not ((old.state = 'active' and new.state = 'disabled')
                or (old.state = 'disabled' and new.state = 'active')) then
      raise exception 'agent_pool_state_invalid: % -> %', old.state, new.state
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.agent_pool_guard() from public;
grant execute on function evidgate.agent_pool_guard() to evidgate_app;

drop trigger if exists agent_pool_guard on public.agent_pool;
create trigger agent_pool_guard
  before update on public.agent_pool
  for each row execute function evidgate.agent_pool_guard();

alter table public.agent_pool enable row level security;
alter table public.agent_pool force row level security;

drop policy if exists agent_pool_app_tenant on public.agent_pool;
create policy agent_pool_app_tenant on public.agent_pool
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

-- `force row level security` applies to the table owner too: the migration and erasure role needs its own policy.
drop policy if exists agent_pool_owner_backfill on public.agent_pool;
create policy agent_pool_owner_backfill on public.agent_pool
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The insert leaves
-- state, version and both timestamps at their defaults. The operator and worker roles never read a pool.
revoke all on public.agent_pool from public;
revoke all on public.agent_pool from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.agent_pool to evidgate_app;
grant insert (id, org_id, pool_key, concurrency_cap, capability) on public.agent_pool to evidgate_app;
grant update (concurrency_cap, capability, state) on public.agent_pool to evidgate_app;
