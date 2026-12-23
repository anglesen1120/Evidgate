-- 0163_authoring_generation_pins.sql
--
-- WHY: a generation must name the AI settings version and the role profile version it ran under, in a
-- row nobody can rewrite, so a result can be traced to the exact documents after both are edited. 0145
-- created `role_profile_use` with no writer and no link to the run it names; this migration gives the run
-- a pin table for its settings, links both pin tables to the run, and lets the app role write them.
--
-- SHAPE:
--   * `ai_settings_use`  one row per run: either a saved settings version (`source = 'saved'`, pinned by
--                        id, version and hash through a composite key into `project_ai_settings`) or the
--                        platform default template (`source = 'default_template'`, version 0, template
--                        code and version). `ai_run_id` is the id of the `authoring_generation` row.
--   * `role_profile_use` gains the same run key and an INSERT grant for the app role.
-- Both run keys are composite on (org_id, project_id, ai_run_id), so a pin cannot name a run of another
-- project or tenant, and cascade on delete: the owner erasure path that removes a generation removes its
-- pins with it (the referential action runs as the table owner, which the guards below let delete).
--
-- RLS: ENABLE + FORCE, the org policy narrowed to the connection's project when `evidgate.project_id` is
-- set (USING and WITH CHECK), and the permissive `evidgate_owner` policy the foreign-key checks and the
-- erasure sweeps read through. APPEND-ONLY: UPDATE is refused for every role and DELETE for every role but
-- `evidgate_owner`, with 23514, by the guard of 0064.
--
-- GRANTS: the app role holds SELECT and INSERT; operator and sweep roles hold nothing.
--
-- Idempotent in the shape the migration contract allows: `create ... if not exists`, `drop ... if exists`
-- and a constraint existence check before the one `add constraint`.

set local lock_timeout = '5s';

-- The key `ai_settings_use` pins a saved version through: id, version and digest together.
create unique index if not exists project_ai_settings_pin_key
  on public.project_ai_settings (org_id, project_id, id, version_no, content_hash);

create table if not exists public.ai_settings_use (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  ai_run_id uuid not null,
  source text not null,
  settings_id uuid,
  version_no integer not null,
  content_hash text not null,
  template_code text,
  template_version integer,
  created_at timestamptz not null default now(),
  constraint ai_settings_use_pkey primary key (id),
  constraint ai_settings_use_org_id_key unique (org_id, id),
  constraint ai_settings_use_run_key unique (org_id, ai_run_id),
  constraint ai_settings_use_project_fk
    foreign key (org_id, project_id) references public.project (org_id, id),
  constraint ai_settings_use_run_fk
    foreign key (org_id, project_id, ai_run_id)
    references public.authoring_generation (org_id, project_id, id) on delete cascade,
  constraint ai_settings_use_saved_fk
    foreign key (org_id, project_id, settings_id, version_no, content_hash)
    references public.project_ai_settings (org_id, project_id, id, version_no, content_hash),
  constraint ai_settings_use_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  -- Exactly one shape per source. `is not null` is load-bearing: a null member yields UNKNOWN and
  -- PostgreSQL accepts UNKNOWN.
  constraint ai_settings_use_source_check check (
    (source = 'saved' and settings_id is not null and version_no >= 1
      and template_code is null and template_version is null)
    or (source = 'default_template' and settings_id is null and version_no = 0
      and template_code is not null and template_version is not null
      and template_code ~ '^[a-z][a-z0-9_-]{1,31}$' and template_version >= 1))
);

create index if not exists ai_settings_use_project_idx
  on public.ai_settings_use (org_id, project_id, created_at, id);

drop trigger if exists ai_settings_use_immutable on public.ai_settings_use;
create trigger ai_settings_use_immutable
  before update or delete on public.ai_settings_use
  for each row execute function evidgate.authoring_settings_immutable();

alter table public.ai_settings_use enable row level security;
alter table public.ai_settings_use force row level security;

drop policy if exists ai_settings_use_app_tenant on public.ai_settings_use;
create policy ai_settings_use_app_tenant on public.ai_settings_use
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists ai_settings_use_owner_backfill on public.ai_settings_use;
create policy ai_settings_use_owner_backfill on public.ai_settings_use
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first.
revoke all on public.ai_settings_use from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select, insert on public.ai_settings_use to evidgate_app;

-- The profile pin names its run too. The table has had no writer until now, so the key validates over
-- zero rows.
do $fk$
begin
  if not exists (
    select 1
      from pg_catalog.pg_constraint
     where conrelid = 'public.role_profile_use'::regclass
       and conname = 'role_profile_use_run_fk')
  then
    alter table public.role_profile_use
      add constraint role_profile_use_run_fk
      foreign key (org_id, project_id, ai_run_id)
      references public.authoring_generation (org_id, project_id, id) on delete cascade;
  end if;
end
$fk$;

grant insert on public.role_profile_use to evidgate_app;
