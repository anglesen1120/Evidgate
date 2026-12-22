-- 0148_authoring_generation.sql
-- Why: one row per AI-assisted authoring run. A reviewer asks for a checklist from one or more
--   intakes; the row records what the run was asked (the pinned inputs, the guidance and role profile it ran
--   under, the model route), where it is in its life, what it cost, and which drafts it produced. It carries
--   references and hashes only: never the requirement text, the prompt or the model output.
-- What: public.authoring_generation, its guard (insert shape, frozen identity, the state edges, a frozen
--   terminal row with one late-write exception), FORCE RLS policies narrowed to the connection's project and
--   column-scoped grants (no DELETE; the accept columns have no UPDATE grant yet).
-- Order: after 0145; the migrator refuses a gap, so 0146 and 0147 must land first.
set local lock_timeout = '5s';

create table if not exists public.authoring_generation (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  action text not null,
  intake_ids jsonb not null,
  input_refs jsonb not null,
  -- Set once the LLM call exists; the key is deferred so the call row and this reference commit together.
  ai_run_id uuid,
  ai_settings_ref jsonb not null,
  role_profile_ref jsonb not null,
  output_kind text not null,
  output_schema_version text not null,
  prompt_version text not null,
  model_tier text not null,
  model text not null,
  input_hash text not null,
  cache_key text not null,
  cache_hit boolean not null default false,
  cost_micro bigint,
  state text not null default 'queued',
  progress jsonb not null default '{"stage": "queued"}'::jsonb,
  outcome_code text,
  error jsonb,
  output_refs jsonb not null default '[]'::jsonb,
  accepted_at timestamptz,
  accepted_by uuid,
  accepted_refs jsonb,
  idempotency_key text not null,
  request_hash text not null,
  requested_by uuid,
  created_at timestamptz not null default now(),
  started_at timestamptz,
  finished_at timestamptz,
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint authoring_generation_pkey primary key (id),
  constraint authoring_generation_org_id_key unique (org_id, id),
  constraint authoring_generation_org_project_id_key unique (org_id, project_id, id),
  -- A retried request names its key again and finds the row it created.
  constraint authoring_generation_idempotency_key unique (org_id, project_id, idempotency_key),
  constraint authoring_generation_project_fk foreign key (org_id, project_id) references public.project (org_id, id),
  constraint authoring_generation_ai_run_fk foreign key (org_id, ai_run_id)
    references public.healing_llm_call (org_id, id) deferrable initially deferred,
  -- Nullable people: a service credential has no membership row, and MATCH SIMPLE leaves the key
  -- unenforced then (the authoring_intake precedent).
  constraint authoring_generation_requested_by_fk foreign key (org_id, requested_by)
    references public.membership (org_id, id),
  constraint authoring_generation_accepted_by_fk foreign key (org_id, accepted_by)
    references public.membership (org_id, id),
  constraint authoring_generation_action_check check (action in ('checklist', 'test_case', 'rebuild', 'translate')),
  constraint authoring_generation_output_kind_check check (output_kind in ('checklist', 'test_case')),
  constraint authoring_generation_model_tier_check check (model_tier in ('small', 'large')),
  constraint authoring_generation_state_check check (
    state in ('queued', 'running', 'succeeded', 'failed', 'blocked', 'canceled')),
  constraint authoring_generation_outcome_code_check check (outcome_code is null or outcome_code in (
    'ok', 'timeout', 'llm_schema_violation', 'budget_exceeded', 'error', 'blocked_leak', 'blocked_no_optin',
    'cache_hit', 'blocked_kill_switch', 'canceled')),
  constraint authoring_generation_intake_ids_check check (
    jsonb_typeof(intake_ids) = 'array' and jsonb_array_length(intake_ids) <= 10 and octet_length(intake_ids::text) <= 1024),
  constraint authoring_generation_input_refs_check check (
    jsonb_typeof(input_refs) = 'object' and octet_length(input_refs::text) <= 2048),
  constraint authoring_generation_ai_settings_ref_check check (
    jsonb_typeof(ai_settings_ref) = 'object' and octet_length(ai_settings_ref::text) <= 2048),
  constraint authoring_generation_role_profile_ref_check check (
    jsonb_typeof(role_profile_ref) = 'object' and octet_length(role_profile_ref::text) <= 2048),
  constraint authoring_generation_progress_check check (
    jsonb_typeof(progress) = 'object' and octet_length(progress::text) <= 512
    and progress ->> 'stage' in ('queued', 'generate', 'validate')),
  constraint authoring_generation_error_check check (
    error is null or (jsonb_typeof(error) = 'object' and octet_length(error::text) <= 1024)),
  constraint authoring_generation_output_refs_check check (
    jsonb_typeof(output_refs) = 'array' and octet_length(output_refs::text) <= 65536),
  constraint authoring_generation_accepted_refs_check check (
    accepted_refs is null or (jsonb_typeof(accepted_refs) in ('array', 'object') and octet_length(accepted_refs::text) <= 65536)),
  constraint authoring_generation_output_schema_version_check check (char_length(output_schema_version) between 1 and 64),
  constraint authoring_generation_prompt_version_check check (char_length(prompt_version) between 1 and 64),
  constraint authoring_generation_model_check check (char_length(model) between 1 and 200),
  constraint authoring_generation_idempotency_key_check check (char_length(idempotency_key) between 1 and 200),
  constraint authoring_generation_input_hash_check check (input_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cache_key_check check (cache_key ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_request_hash_check check (request_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint authoring_generation_cost_check check (cost_micro is null or cost_micro >= 0),
  constraint authoring_generation_version_check check (version >= 1),
  -- A terminal row is finished and names how; a live row does neither.
  constraint authoring_generation_finished_check check (
    (state in ('succeeded', 'failed', 'blocked', 'canceled')) = (finished_at is not null)),
  constraint authoring_generation_outcome_state_check check (
    (state in ('succeeded', 'failed', 'blocked', 'canceled')) = (outcome_code is not null)),
  constraint authoring_generation_canceled_outcome_check check (
    (state = 'canceled') = (outcome_code is not distinct from 'canceled')),
  constraint authoring_generation_succeeded_outcome_check check (
    state <> 'succeeded' or outcome_code in ('ok', 'cache_hit')),
  constraint authoring_generation_running_started_check check (state <> 'running' or started_at is not null),
  -- Acceptance is a decision on a produced result: it exists only on a succeeded run, with its references.
  constraint authoring_generation_accepted_check check (
    (accepted_at is null) = (accepted_refs is null)
    and (accepted_by is null or accepted_at is not null)
    and (accepted_at is null or state = 'succeeded'))
);

-- The list keyset `(created_at desc, id desc)` of one project, scanned backwards.
create index if not exists authoring_generation_project_created_idx
  on public.authoring_generation (org_id, project_id, created_at desc, id desc);

create index if not exists authoring_generation_project_state_idx
  on public.authoring_generation (org_id, project_id, state);

-- Serves the deferred composite key's check when an LLM call row is removed.
create index if not exists authoring_generation_ai_run_idx
  on public.authoring_generation (org_id, ai_run_id)
  where ai_run_id is not null;

drop trigger if exists authoring_generation_set_updated_at_and_version on public.authoring_generation;
create trigger authoring_generation_set_updated_at_and_version
  before update on public.authoring_generation
  for each row execute function public.set_updated_at_and_version();

-- One guard for every role, the owner included. DELETE is the owner erasure path alone
-- (`current_user = 'evidgate_owner'`). A row is created queued and empty; what was asked never changes.
--   queued  -> queued | running | canceled
--   running -> running | succeeded | failed | blocked | canceled
--   succeeded, failed, blocked, canceled: frozen, with one exception: a canceled run whose LLM call was still
--     in flight records that call's id and cost afterwards, once (both null before, both set after, nothing
--     else changes).
create or replace function evidgate.authoring_generation_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'authoring_generation_immutable: only the owner erasure path deletes a generation (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if tg_op = 'INSERT' then
      if new.state <> 'queued'
         or new.ai_run_id is not null
         or new.cost_micro is not null
         or new.cache_hit
         or new.outcome_code is not null
         or new.error is not null
         or new.output_refs is distinct from '[]'::jsonb
         or new.progress is distinct from '{"stage": "queued"}'::jsonb
         or new.started_at is not null
         or new.finished_at is not null
         or new.accepted_at is not null
         or new.accepted_by is not null
         or new.accepted_refs is not null then
        raise exception 'authoring_generation_state_invalid: a generation is created queued and empty (INSERT)'
          using errcode = '23514';
      end if;
      return new;
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.project_id is distinct from old.project_id
       or new.action is distinct from old.action
       or new.intake_ids is distinct from old.intake_ids
       or new.input_refs is distinct from old.input_refs
       or new.ai_settings_ref is distinct from old.ai_settings_ref
       or new.role_profile_ref is distinct from old.role_profile_ref
       or new.output_kind is distinct from old.output_kind
       or new.output_schema_version is distinct from old.output_schema_version
       or new.prompt_version is distinct from old.prompt_version
       or new.model_tier is distinct from old.model_tier
       or new.model is distinct from old.model
       or new.input_hash is distinct from old.input_hash
       or new.cache_key is distinct from old.cache_key
       or new.idempotency_key is distinct from old.idempotency_key
       or new.request_hash is distinct from old.request_hash
       or new.requested_by is distinct from old.requested_by
       or new.created_at is distinct from old.created_at then
      raise exception 'authoring_generation_immutable: what a generation was asked never changes (UPDATE)'
        using errcode = '23514';
    end if;

    if old.state in ('succeeded', 'failed', 'blocked', 'canceled') then
      if old.state = 'canceled'
         and old.ai_run_id is null
         and old.cost_micro is null
         and new.ai_run_id is not null
         and new.cost_micro is not null
         and new.state = old.state
         and new.cache_hit = old.cache_hit
         and new.outcome_code is not distinct from old.outcome_code
         and new.error is not distinct from old.error
         and new.output_refs is not distinct from old.output_refs
         and new.progress is not distinct from old.progress
         and new.started_at is not distinct from old.started_at
         and new.finished_at is not distinct from old.finished_at
         and new.accepted_at is not distinct from old.accepted_at
         and new.accepted_by is not distinct from old.accepted_by
         and new.accepted_refs is not distinct from old.accepted_refs then
        return new;
      end if;
      raise exception 'authoring_generation_state_invalid: a % generation never changes (UPDATE)', old.state
        using errcode = '23514';
    end if;

    if not (   (old.state = 'queued' and new.state in ('queued', 'running', 'canceled'))
            or (old.state = 'running' and new.state in ('running', 'succeeded', 'failed', 'blocked', 'canceled'))) then
      raise exception 'authoring_generation_state_invalid: % -> % (UPDATE)', old.state, new.state
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.authoring_generation_guard() from public;
-- The trigger fires for whoever wrote the row, so the app role needs EXECUTE exactly as it does on the
-- authoring_intake guard.
grant execute on function evidgate.authoring_generation_guard() to evidgate_app;

drop trigger if exists authoring_generation_guard on public.authoring_generation;
create trigger authoring_generation_guard
  before insert or update or delete on public.authoring_generation
  for each row execute function evidgate.authoring_generation_guard();

alter table public.authoring_generation enable row level security;
alter table public.authoring_generation force row level security;

-- A connection scoped to one project (a project-scoped credential) sees that project only; an unset
-- project setting leaves the org as the sole boundary.
drop policy if exists authoring_generation_app_tenant on public.authoring_generation;
create policy authoring_generation_app_tenant on public.authoring_generation
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists authoring_generation_owner_backfill on public.authoring_generation;
create policy authoring_generation_owner_backfill on public.authoring_generation
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The row
-- holds references and hashes of customer test data: no operator or scheduler read. The app role writes the
-- request columns on insert and the run-progress columns on update; the accept columns have no grant yet.
revoke all on public.authoring_generation from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.authoring_generation to evidgate_app;
grant insert (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
    output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
    idempotency_key, request_hash, requested_by)
  on public.authoring_generation to evidgate_app;
grant update (state, ai_run_id, cost_micro, cache_hit, outcome_code, error, output_refs, progress,
    started_at, finished_at)
  on public.authoring_generation to evidgate_app;
