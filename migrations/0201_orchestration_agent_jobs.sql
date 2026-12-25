-- 0201_orchestration_agent_jobs.sql
-- Why: a run can be started on the customer's own agents. The server builds the job document, so the pool has to
--   say what runs on it: what to check out, with which engine and limits, and for which projects.
-- What: public.agent_pool gains execution_profile (the job document members a pool admin chooses, without the
--   project list), and public.agent_pool_project holds the projects whose runs the pool may take, one row each,
--   with tenant-composite keys so a pool can never list another organization's project.
-- Guards: the profile is an object of bounded size; its members are validated by the job document schema when it is
--   written. A project row is inserted or deleted, never edited.
-- Lock: ACCESS EXCLUSIVE on public.agent_pool to add the column (no rewrite) and its check; SHARE ROW EXCLUSIVE on
--   agent_pool and project for the new keys; lock_timeout 5 s stops a deploy that queues behind a writer.
set local lock_timeout = '5s';

alter table public.agent_pool add column if not exists execution_profile jsonb;

alter table public.agent_pool drop constraint if exists agent_pool_execution_profile_check;
alter table public.agent_pool
  add constraint agent_pool_execution_profile_check
  check (execution_profile is null
    or (jsonb_typeof(execution_profile) = 'object' and octet_length(execution_profile::text) <= 131072));

grant insert (execution_profile) on public.agent_pool to evidgate_app;
grant update (execution_profile) on public.agent_pool to evidgate_app;

create table if not exists public.agent_pool_project (
  id uuid not null,
  org_id uuid not null,
  pool_id uuid not null,
  project_id uuid not null,
  created_at timestamptz not null default now(),
  constraint agent_pool_project_pkey primary key (id),
  constraint agent_pool_project_org_id_key unique (org_id, id),
  constraint agent_pool_project_pool_project_key unique (org_id, pool_id, project_id),
  constraint agent_pool_project_pool_fk foreign key (org_id, pool_id) references public.agent_pool (org_id, id),
  constraint agent_pool_project_project_fk foreign key (org_id, project_id) references public.project (org_id, id)
);

create index if not exists agent_pool_project_project_idx on public.agent_pool_project (org_id, project_id);

alter table public.agent_pool_project enable row level security;
alter table public.agent_pool_project force row level security;

drop policy if exists agent_pool_project_tenant on public.agent_pool_project;
create policy agent_pool_project_tenant on public.agent_pool_project
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists agent_pool_project_owner_backfill on public.agent_pool_project;
create policy agent_pool_project_owner_backfill on public.agent_pool_project
  for all to evidgate_owner
  using (true)
  with check (true);

-- The operator and worker roles never read a pool's projects.
revoke all on public.agent_pool_project from public;
revoke all on public.agent_pool_project from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, delete on public.agent_pool_project to evidgate_app;
grant insert (id, org_id, pool_id, project_id) on public.agent_pool_project to evidgate_app;
