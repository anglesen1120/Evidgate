-- 0156_authoring_generation_cache.sql
-- Why: the same checklist or test-case request should not be paid for twice. A validated model answer is kept
--   under the project and a content key (inputs, settings, role profile, prompt, schema and model), so a later
--   identical run builds its drafts from the stored answer without a call.
-- What: public.authoring_generation_cache, its guard (inserted unhit, only the hit counters move, DELETE for the
--   owner erasure path alone), FORCE RLS narrowed to the connection's project and column-scoped grants.
-- Order: after 0155; the migrator refuses a gap.
set local lock_timeout = '5s';

create table if not exists public.authoring_generation_cache (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  cache_key text not null,
  action text not null,
  output_kind text not null,
  output_schema_version text not null,
  prompt_version text not null,
  model text not null,
  input_hash text not null,
  ai_settings_content_hash text not null,
  role_profile_content_hash text not null,
  run_note_hash text not null,
  output jsonb not null,
  output_hash text not null,
  -- The run whose call produced the answer.
  producer_generation_id uuid not null,
  hits integer not null default 0,
  created_at timestamptz not null default now(),
  last_hit_at timestamptz,
  constraint authoring_generation_cache_pk primary key (id),
  constraint authoring_generation_cache_org_id_uq unique (org_id, id),
  constraint authoring_generation_cache_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint authoring_generation_cache_producer_fk foreign key (org_id, project_id, producer_generation_id)
    references public.authoring_generation (org_id, project_id, id),
  constraint authoring_generation_cache_action_check check (action in ('checklist', 'test_case')),
  constraint authoring_generation_cache_output_kind_check check (char_length(output_kind) between 1 and 64),
  constraint authoring_generation_cache_output_schema_version_check check (
    char_length(output_schema_version) between 1 and 64),
  constraint authoring_generation_cache_prompt_version_check check (char_length(prompt_version) between 1 and 64),
  constraint authoring_generation_cache_model_check check (char_length(model) between 1 and 200),
  constraint authoring_generation_cache_key_check check (cache_key ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_input_hash_check check (input_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_settings_hash_check check (
    ai_settings_content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_profile_hash_check check (
    role_profile_content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_run_note_hash_check check (run_note_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_output_hash_check check (output_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_output_check check (
    jsonb_typeof(output) = 'object' and octet_length(output::text) <= 1048576),
  constraint authoring_generation_cache_hits_check check (hits >= 0)
);

-- One answer per key and project: the key never reaches across a project or a tenant.
create unique index if not exists authoring_generation_cache_key_uq
  on public.authoring_generation_cache (org_id, project_id, cache_key);

-- Serves the composite key's check when a generation row is removed.
create index if not exists authoring_generation_cache_producer_idx
  on public.authoring_generation_cache (org_id, project_id, producer_generation_id);

-- One guard for every role, the owner included.
create or replace function evidgate.authoring_generation_cache_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'authoring_generation_cache_immutable: only the owner erasure path deletes an answer (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if tg_op = 'INSERT' then
      if new.hits <> 0 or new.last_hit_at is not null then
        raise exception 'authoring_generation_cache_invalid: an answer is stored unhit (INSERT)'
          using errcode = '23514';
      end if;
      return new;
    end if;

    if (to_jsonb(new) - 'hits' - 'last_hit_at') is distinct from (to_jsonb(old) - 'hits' - 'last_hit_at')
       or new.hits < old.hits then
      raise exception 'authoring_generation_cache_immutable: a stored answer never changes (UPDATE)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.authoring_generation_cache_guard() from public;
grant execute on function evidgate.authoring_generation_cache_guard() to evidgate_app;

drop trigger if exists authoring_generation_cache_guard on public.authoring_generation_cache;
create trigger authoring_generation_cache_guard
  before insert or update or delete on public.authoring_generation_cache
  for each row execute function evidgate.authoring_generation_cache_guard();

alter table public.authoring_generation_cache enable row level security;
alter table public.authoring_generation_cache force row level security;

-- A connection scoped to one project (a project-scoped credential) sees that project only; an unset
-- project setting leaves the org as the sole boundary.
drop policy if exists authoring_generation_cache_app_tenant on public.authoring_generation_cache;
create policy authoring_generation_cache_app_tenant on public.authoring_generation_cache
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists authoring_generation_cache_owner_backfill on public.authoring_generation_cache;
create policy authoring_generation_cache_owner_backfill on public.authoring_generation_cache
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The answer is
-- customer test content: no operator or scheduler read.
revoke all on public.authoring_generation_cache from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.authoring_generation_cache to evidgate_app;
grant insert (id, org_id, project_id, cache_key, action, output_kind, output_schema_version, prompt_version, model,
    input_hash, ai_settings_content_hash, role_profile_content_hash, run_note_hash, output, output_hash,
    producer_generation_id)
  on public.authoring_generation_cache to evidgate_app;
grant update (hits, last_hit_at) on public.authoring_generation_cache to evidgate_app;
