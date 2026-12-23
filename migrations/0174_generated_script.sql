-- 0174_generated_script.sql
-- Why: `evidgate generate` explores the application on the caller's machine and prints a Playwright script for one
--   approved manual case; the server registers it so a reviewer can read it and later runs can pin its revision.
-- What: public.generated_script (one row per generation: the script text, its content address and the state machine
--   draft -> active <-> flaky -> retired) and public.generated_script_step (one binding row per case step: what the
--   exploration found, the one locator a bound step uses and the pre-action check that held). Both tables are tenant
--   tables under FORCE row level security. A script is born draft; its text, hash, case version and environment never
--   change after the insert; steps are append-only. The app role reads and inserts only: nothing in this migration
--   gives code an UPDATE or a DELETE, and only the owner's erasure path deletes.
-- Foreign keys: composite and tenant-keyed, all NO ACTION. A script follows its project, its approved manual case
--   (same project), the catalogue case it is later linked to (nullable) and the membership that created it; a step
--   follows its script in the same project.
-- Order: after 0171; 0172 and 0173 belong to other changes and the migrator refuses a gap in the numbering.
-- Lock: two new tables; the foreign keys take SHARE ROW EXCLUSIVE on project, manual_test_case, test_case and
--   membership for the rest of the transaction (writes wait, reads continue); lock_timeout 5 s stops a deploy that
--   queues behind a writer.
-- Rollback: drop both tables and the two functions this file creates (generated_script_step first).
set local lock_timeout = '5s';

create table if not exists public.generated_script (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  manual_test_case_id uuid not null,
  manual_case_version_no integer not null,
  test_case_id uuid,
  environment_name text not null,
  environment_url_hash text not null,
  state text not null default 'draft',
  content text not null,
  content_hash text not null,
  lint_state text not null,
  bound_count integer not null,
  unbound_count integer not null,
  not_applicable_count integer not null,
  created_by uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint generated_script_pkey primary key (id),
  constraint generated_script_org_id_key unique (org_id, id),
  -- The composite-FK target of generated_script_step_script_fk.
  constraint generated_script_project_id_key unique (org_id, project_id, id),
  constraint generated_script_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint generated_script_manual_case_fk foreign key (org_id, project_id, manual_test_case_id)
    references public.manual_test_case (org_id, project_id, id),
  constraint generated_script_test_case_fk foreign key (org_id, test_case_id)
    references public.test_case (org_id, id),
  constraint generated_script_created_by_fk foreign key (org_id, created_by)
    references public.membership (org_id, id),
  constraint generated_script_case_version_check check (manual_case_version_no >= 1),
  -- The environment key grammar of contracts/schemas/generated-script.v1.json; the revision hash is a content address.
  constraint generated_script_environment_name_check check (environment_name ~ '^[a-z0-9][a-z0-9_-]{0,63}$'),
  constraint generated_script_environment_url_hash_check check (environment_url_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint generated_script_state_check check (state in ('draft', 'active', 'flaky', 'retired')),
  constraint generated_script_content_check check (octet_length(content) between 1 and 262144),
  constraint generated_script_content_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint generated_script_lint_state_check check (lint_state in ('passed', 'failed', 'unavailable')),
  -- One count per binding state; a script has 1..200 steps, so the three add up to that.
  constraint generated_script_counts_check check (
    bound_count between 0 and 200
    and unbound_count between 0 and 200
    and not_applicable_count between 0 and 200
    and bound_count + unbound_count + not_applicable_count between 1 and 200)
);

-- Keyset page of a project's scripts, newest first, and the state filter.
create index if not exists generated_script_keyset_idx
  on public.generated_script (org_id, project_id, created_at desc, id desc);
create index if not exists generated_script_state_idx
  on public.generated_script (org_id, project_id, state);

create table if not exists public.generated_script_step (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  script_id uuid not null,
  step_no integer not null,
  binding_state text not null,
  binding_source text not null,
  reason text,
  locator_strategy text,
  locator_value text,
  locator_name text,
  pre_action_check jsonb,
  created_at timestamptz not null default now(),
  constraint generated_script_step_pkey primary key (id),
  constraint generated_script_step_org_id_key unique (org_id, id),
  constraint generated_script_step_no_key unique (org_id, script_id, step_no),
  constraint generated_script_step_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint generated_script_step_script_fk foreign key (org_id, project_id, script_id)
    references public.generated_script (org_id, project_id, id),
  constraint generated_script_step_no_check check (step_no between 1 and 200),
  constraint generated_script_step_binding_state_check check (binding_state in ('bound', 'unbound', 'not_applicable')),
  constraint generated_script_step_binding_source_check check (binding_source in ('rules', 'model', 'none')),
  -- contracts/schemas/script-step-binding.v1.json: each unbound or not-applicable state has its own closed list, and
  -- a bound step has no reason at all.
  constraint generated_script_step_reason_check check (
    case binding_state
      when 'bound' then reason is null
      when 'unbound' then reason is not null and reason in (
        'ambiguous_match', 'no_candidate', 'element_not_reached', 'origin_refused', 'model_unmapped',
        'pre_check_failed', 'capture_unavailable')
      else reason is not null and reason in ('navigation_only', 'data_setup', 'assertion_on_absence')
    end),
  constraint generated_script_step_locator_strategy_check check (
    locator_strategy is null or locator_strategy in ('role', 'label', 'testid', 'text', 'css')),
  constraint generated_script_step_locator_value_check check (
    locator_value is null or char_length(locator_value) between 1 and 200),
  constraint generated_script_step_locator_name_check check (
    locator_name is null or char_length(locator_name) between 1 and 200),
  -- A role locator is an ARIA role plus the accessible name; no other strategy has a name.
  constraint generated_script_step_locator_shape_check check (
    (locator_strategy is null) = (locator_value is null)
    and (locator_name is not null) = coalesce(locator_strategy = 'role', false)
    and (locator_strategy is distinct from 'role' or locator_value ~ '^[a-z]+$')),
  -- Bound is the only state with a locator and a pre-action check, and the check is true in every member.
  constraint generated_script_step_bound_check check (
    case binding_state
      when 'bound' then
        locator_strategy is not null
        and binding_source in ('rules', 'model')
        and pre_action_check is not null
        and pre_action_check = '{"exists": true, "unique": true, "visible": true, "enabled": true}'::jsonb
      else locator_strategy is null and pre_action_check is null and binding_source in ('rules', 'none')
    end)
);

-- A script is born draft and only moves along the arcs below; its text, hash, case version, environment and
-- identity never change, and a retired script changes no more. DELETE is the owner's erasure path alone.
create or replace function evidgate.generated_script_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user = 'evidgate_owner' then
        return old;
      end if;
      raise exception 'generated_script_delete: only the owner erasure path deletes a script' using errcode = '23514';
    end if;
    if tg_op = 'INSERT' then
      if new.state <> 'draft' then
        raise exception 'generated_script_state: a script starts as draft' using errcode = '23514';
      end if;
      return new;
    end if;
    if (new.id, new.org_id, new.project_id, new.manual_test_case_id, new.manual_case_version_no,
        new.environment_name, new.environment_url_hash, new.content, new.content_hash, new.created_by, new.created_at)
       is distinct from
       (old.id, old.org_id, old.project_id, old.manual_test_case_id, old.manual_case_version_no,
        old.environment_name, old.environment_url_hash, old.content, old.content_hash, old.created_by, old.created_at)
    then
      raise exception 'generated_script_immutable: the script text and its identity do not change' using errcode = '23514';
    end if;
    if old.state = 'retired' then
      raise exception 'generated_script_state: a retired script does not change' using errcode = '23514';
    end if;
    if new.state <> old.state
       and not ((old.state = 'draft' and new.state = 'active')
                or (old.state = 'active' and new.state in ('flaky', 'retired'))
                or (old.state = 'flaky' and new.state in ('active', 'retired'))) then
      raise exception 'generated_script_state: % to % is not allowed', old.state, new.state using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.generated_script_guard() from public;

drop trigger if exists generated_script_guard on public.generated_script;
create trigger generated_script_guard before insert or update or delete on public.generated_script
  for each row execute function evidgate.generated_script_guard();
drop trigger if exists generated_script_set_updated_at_and_version on public.generated_script;
create trigger generated_script_set_updated_at_and_version before update on public.generated_script
  for each row execute function public.set_updated_at_and_version();

-- Steps are the record of one exploration: no role updates one, and only the owner's erasure path deletes one.
create or replace function evidgate.generated_script_step_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception 'generated_script_step is append-only (%)', tg_op using errcode = '23514';
  end
  $$;

revoke all on function evidgate.generated_script_step_immutable() from public;

drop trigger if exists generated_script_step_immutable on public.generated_script_step;
create trigger generated_script_step_immutable before update or delete on public.generated_script_step
  for each row execute function evidgate.generated_script_step_immutable();

alter table public.generated_script enable row level security;
alter table public.generated_script force row level security;

drop policy if exists generated_script_app_tenant on public.generated_script;
create policy generated_script_app_tenant on public.generated_script
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists generated_script_owner_backfill on public.generated_script;
create policy generated_script_owner_backfill on public.generated_script
  for all to evidgate_owner
  using (true)
  with check (true);

alter table public.generated_script_step enable row level security;
alter table public.generated_script_step force row level security;

drop policy if exists generated_script_step_app_tenant on public.generated_script_step;
create policy generated_script_step_app_tenant on public.generated_script_step
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists generated_script_step_owner_backfill on public.generated_script_step;
create policy generated_script_step_owner_backfill on public.generated_script_step
  for all to evidgate_owner
  using (true)
  with check (true);

revoke all on public.generated_script from public;
revoke all on public.generated_script from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert on public.generated_script to evidgate_app;

revoke all on public.generated_script_step from public;
revoke all on public.generated_script_step from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert on public.generated_script_step to evidgate_app;
