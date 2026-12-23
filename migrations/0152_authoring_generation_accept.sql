-- 0152_authoring_generation_accept.sql
-- Why: accepting a generation publishes its drafts, a paid call's cost can be known only after its run has
--   already ended, and a send that is never recorded must keep the call id its credit was held under.
-- What: ai_transfer_intent.credit_call_id; authoring_generation_guard gains two edges on a finished row
--   (accept, late cost record) and refuses accept columns on a live row; app UPDATE grant on the accept columns.
--   Rollback (forward-only in production): revoke the three column grants, restore the 0147 and 0148 function
--   bodies, drop both indexes and the column.
set local lock_timeout = '5s';

-- ---------------------------------------------------------------------------------------------------------------
-- (a) the credit call a send belongs to
-- ---------------------------------------------------------------------------------------------------------------

alter table public.ai_transfer_intent add column if not exists credit_call_id uuid;

-- "Is a send under this call still unrecorded?"
create index if not exists ai_transfer_intent_credit_call_idx
  on public.ai_transfer_intent (org_id, credit_call_id) where resolved_at is null and credit_call_id is not null;

grant insert (credit_call_id) on public.ai_transfer_intent to evidgate_app;

-- "How many live runs of this organization are ahead of one?": the detail read's waiting class.
create index if not exists authoring_generation_live_idx
  on public.authoring_generation (org_id, created_at, id) where state in ('queued', 'running');

create or replace function evidgate.ai_transfer_intent_transition() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if old.resolved_at is not null or new.resolved_at is null then
      raise exception 'ai_transfer_intent_transition: a record is resolved exactly once' using errcode = '23514';
    end if;
    if (new.id, new.org_id, new.project_id, new.incident_id, new.candidate_id, new.purpose, new.model,
        new.prompt_version, new.attempt, new.provider, new.optin_id, new.request_hash, new.redaction_report,
        new.tokens, new.cost, new.created_at, new.credit_call_id)
       is distinct from
       (old.id, old.org_id, old.project_id, old.incident_id, old.candidate_id, old.purpose, old.model,
        old.prompt_version, old.attempt, old.provider, old.optin_id, old.request_hash, old.redaction_report,
        old.tokens, old.cost, old.created_at, old.credit_call_id) then
      raise exception 'ai_transfer_intent_transition: what was sent cannot change' using errcode = '23514';
    end if;
    return new;
  end
  $$;

-- ---------------------------------------------------------------------------------------------------------------
-- (b) the generation guard
-- ---------------------------------------------------------------------------------------------------------------

-- One guard for every role, the owner included. DELETE is the owner erasure path alone
-- (`current_user = 'evidgate_owner'`). A row is created queued and empty; what was asked never changes.
--   queued  -> queued | running | canceled        (accept columns never change on a live row)
--   running -> running | succeeded | failed | blocked | canceled
--   finished rows are frozen except two edges, each changing nothing but its own columns:
--     accept      succeeded only: sets accepted_at, accepted_by, accepted_refs. The first acceptance's time and
--                 member are kept and accepted_refs only grows.
--     late record failed or canceled, after a started run whose cost was not yet known: sets cost_micro, and
--                 ai_run_id when it was still null. Without a call id the cost is 0. Once.
-- A queued row never carries a call id or a cost.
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
      if new.state = old.state
         and new.cache_hit = old.cache_hit
         and new.outcome_code is not distinct from old.outcome_code
         and new.error is not distinct from old.error
         and new.output_refs is not distinct from old.output_refs
         and new.progress is not distinct from old.progress
         and new.started_at is not distinct from old.started_at
         and new.finished_at is not distinct from old.finished_at then
        if old.state = 'succeeded'
           and new.ai_run_id is not distinct from old.ai_run_id
           and new.cost_micro is not distinct from old.cost_micro
           and new.accepted_at is not null
           and new.accepted_refs is not null
           and (old.accepted_at is null
                or (new.accepted_at = old.accepted_at
                    and new.accepted_by is not distinct from old.accepted_by
                    and new.accepted_refs @> old.accepted_refs)) then
          return new;
        end if;
        if old.state in ('failed', 'canceled')
           and old.started_at is not null
           and old.cost_micro is null
           and new.cost_micro is not null
           and (old.ai_run_id is null or new.ai_run_id is not distinct from old.ai_run_id)
           and (new.ai_run_id is not null or new.cost_micro = 0)
           and new.accepted_at is not distinct from old.accepted_at
           and new.accepted_by is not distinct from old.accepted_by
           and new.accepted_refs is not distinct from old.accepted_refs then
          return new;
        end if;
      end if;
      raise exception 'authoring_generation_state_invalid: a % generation never changes (UPDATE)', old.state
        using errcode = '23514';
    end if;

    if not (   (old.state = 'queued' and new.state in ('queued', 'running', 'canceled'))
            or (old.state = 'running' and new.state in ('running', 'succeeded', 'failed', 'blocked', 'canceled'))) then
      raise exception 'authoring_generation_state_invalid: % -> % (UPDATE)', old.state, new.state
        using errcode = '23514';
    end if;

    if new.state = 'queued' and (new.ai_run_id is not null or new.cost_micro is not null) then
      raise exception 'authoring_generation_state_invalid: a queued generation has no call yet (UPDATE)'
        using errcode = '23514';
    end if;

    if new.accepted_at is distinct from old.accepted_at
       or new.accepted_by is distinct from old.accepted_by
       or new.accepted_refs is distinct from old.accepted_refs then
      raise exception 'authoring_generation_state_invalid: only a succeeded generation is accepted (UPDATE)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

grant update (accepted_at, accepted_by, accepted_refs) on public.authoring_generation to evidgate_app;
