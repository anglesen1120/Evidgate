-- 0210_evidence_immutability.sql
--
-- A stored result file can no longer be changed behind a decision. Once an artifact has left `pending_upload` and
-- `uploaded` (so `ready` and every later state), the columns that say which file it is and where it belongs are
-- frozen in the database, for every role, owner included. Late evidence is a new row and a new evidence revision,
-- never an edit of a row a revision already counted.
--
-- Frozen after the upload finished: id, org_id, project_id, run_id, execution_key, attempt_no, manual_run_id,
--   manual_run_case_id, kind, object_key, media_type, bytes, checksum, file_name, created_at.
-- `attempt_id` is frozen too, except the one fill from null to a value while the row is `ready`: the evidence freeze
--   resolves the attempt of an artifact that was minted before its attempt existed (`FreezeSql.ResolveAttemptIds`).
-- Left open on purpose, each written by a shipped statement or carrying no part of the file's identity:
--   state                 the 0095 state machine guards it (ready -> pending_delete | rejected, pending_delete -> deleted)
--   scan_state, sensitivity   one-way facts the masking scan writes, guarded by `artifact_scan_guard` (0066)
--   failure_code          the reason that goes with a state move
--   expires_at            the retention deadline the sweep and the secret scan move
--   object_absent_at      the orphan sweeper's marker (0153)
--   updated_at, version   bookkeeping of `artifact_set_updated_at_and_version`
--   owner_credential_id   only binds which credential may complete the upload and replay that answer; no read,
--                         digest or decision uses it after the file is ready
--
-- The conditions sit in the trigger's WHEN clause, so the lifecycle updates the app issues (state, scan, expiry,
-- absence marker) never call the function. The function is an invoker with an empty search_path, like
-- `artifact_scan_guard` (0066): it only raises. Its trigger name sorts before `artifact_guard_transition_trg` and
-- `artifact_set_updated_at_and_version`, so a refused update never bumps `version` or `updated_at`.
--
-- The app role holds no update grant on most of these columns (0028 grants attempt_id, bytes, scan_state, state,
-- expires_at, failure_code), so it meets SQLSTATE 42501 first there and this trigger's 23514 on bytes and
-- attempt_id; the owner role meets 23514 on every frozen column.
--
-- The last section adds the order of attempt writes and the watermark a revision froze them at (two nullable columns,
-- one sequence and an insert trigger on case_attempt). The file ends with the definer function behind the operator's
-- re-evaluation ask (execute for evidgate_operator_auth only).
--
-- Rollback: drop both triggers and functions, then the two columns and the sequence, and the re-evaluation function
-- as its own comment names it; no data is transformed.
--
-- Deploy: this file first, one transaction. Rows already stored are not touched, so nothing can fail on existing data.

set local lock_timeout = '5s';

create or replace function evidgate.artifact_evidence_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    raise exception 'artifact_evidence_immutable'
      using errcode = '23514',
            hint = 'a stored result file does not change; late evidence opens a new evidence revision';
  end;
  $$;

revoke all on function evidgate.artifact_evidence_guard() from public;

-- Stated so a re-run over a function some other role once created ends owner-owned too.
alter function evidgate.artifact_evidence_guard() owner to evidgate_owner;

drop trigger if exists artifact_evidence_guard_trg on public.artifact;
create trigger artifact_evidence_guard_trg
  before update on public.artifact
  for each row
  when (
    old.state not in ('pending_upload', 'uploaded')
    and (
      new.id is distinct from old.id
      or new.org_id is distinct from old.org_id
      or new.project_id is distinct from old.project_id
      or new.run_id is distinct from old.run_id
      or new.execution_key is distinct from old.execution_key
      or new.attempt_no is distinct from old.attempt_no
      or new.manual_run_id is distinct from old.manual_run_id
      or new.manual_run_case_id is distinct from old.manual_run_case_id
      or new.kind is distinct from old.kind
      or new.object_key is distinct from old.object_key
      or new.media_type is distinct from old.media_type
      or new.bytes is distinct from old.bytes
      or new.checksum is distinct from old.checksum
      or new.file_name is distinct from old.file_name
      or new.created_at is distinct from old.created_at
      or (
        new.attempt_id is distinct from old.attempt_id
        and not (old.state = 'ready' and old.attempt_id is null and new.attempt_id is not null)
      )
    )
  )
  execute function evidgate.artifact_evidence_guard();

-- A revision's attempts are those written before its freeze. Transaction-start stamps do not order two writers; a
-- sequence drawn while the run row is locked does. NULL (rows written before this file) keeps the time rule.
create sequence if not exists evidgate.case_attempt_write_seq as bigint;
grant usage on sequence evidgate.case_attempt_write_seq to evidgate_app;

-- No default: old rows stay NULL and the table is not rewritten.
alter table public.case_attempt add column if not exists write_seq bigint;

-- The number is drawn under a run lock that conflicts with the freeze, so it cannot be drawn before a freeze and
-- committed after it.
create or replace function evidgate.case_attempt_write_order()
returns trigger
language plpgsql
set search_path = ''
as $$
begin
  perform 1 from public.run r where r.org_id = new.org_id and r.id = new.run_id for share;
  new.write_seq := nextval('evidgate.case_attempt_write_seq');
  return new;
end;
$$;

revoke all on function evidgate.case_attempt_write_order() from public;
alter function evidgate.case_attempt_write_order() owner to evidgate_owner;

drop trigger if exists case_attempt_write_order_trg on public.case_attempt;
create trigger case_attempt_write_order_trg
  before insert on public.case_attempt
  for each row
  execute function evidgate.case_attempt_write_order();

-- The reconcile finisher sets it.
alter table public.evidence_revision add column if not exists attempt_watermark bigint;

-- The operator's re-evaluation ask.
-- Admits one ask for a new evaluation of a run: a live operator session with a sign-in at most 15 minutes old
-- (database clock), a run of the named org that is not canceled, and a frozen evidence revision (the newest, or the
-- one named). The task and the org's audit row commit together; nothing is written on a refusal.
-- Outcomes: queued, unauthenticated, sign_in_required, not_found, run_canceled, no_frozen_revision, revision_unknown,
-- evaluator_changed.
-- Grants: execute to evidgate_operator_auth only. No table privilege changes.
-- Lock: a new function locks nothing existing.
-- Rollback: drop function evidgate.run_reevaluation_request(bytea[], uuid, uuid, integer, text, text, text, text).
create or replace function evidgate.run_reevaluation_request(
  p_token_hashes bytea[],
  p_org_id uuid,
  p_run_id uuid,
  p_revision integer,
  p_queue text,
  p_evaluator_version text,
  p_request_id text,
  p_trace_id text)
returns table (outcome text, task_id uuid, revision_no integer)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_project uuid;
  v_state text;
  v_revision_id uuid;
  v_revision_no integer;
  v_task uuid := pg_catalog.uuidv7();
begin
  if evidgate.current_org_id() is not null then
    raise exception 'a re-evaluation is not asked inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::integer;
    return;
  end if;

  -- A run of another org and a run nobody stored look the same.
  select r.project_id, r.state into v_project, v_state
    from public.run r
   where r.org_id = p_org_id and r.id = p_run_id;
  if v_project is null then
    return query select 'not_found'::text, null::uuid, null::integer;
    return;
  end if;

  if v_state = 'canceled' then
    return query select 'run_canceled'::text, null::uuid, null::integer;
    return;
  end if;

  select e.id, e.revision_no into v_revision_id, v_revision_no
    from public.evidence_revision e
   where e.org_id = p_org_id
     and e.run_id = p_run_id
     and (p_revision is null or e.revision_no = p_revision)
   order by e.revision_no desc
   limit 1;
  if v_revision_id is null then
    return query select case when p_revision is null then 'no_frozen_revision' else 'revision_unknown' end,
                        null::uuid, null::integer;
    return;
  end if;

  -- A revision holds one live verdict. One made by another evaluator version keeps that place, and the task could
  -- only fail on it.
  if exists (select 1 from public.evaluation v
              where v.org_id = p_org_id and v.run_id = p_run_id and v.evidence_revision = v_revision_no
                and v.mode = 'live' and v.evaluator_version <> p_evaluator_version) then
    return query select 'evaluator_changed'::text, null::uuid, null::integer;
    return;
  end if;

  -- Its own task, not the reconcile event: the outbox row of a frozen revision is announced once and also feeds
  -- other subscribers, which must not run again.
  insert into public.task (id, org_id, queue, task_type, payload, idempotency_key)
  values (v_task, p_org_id, p_queue, 'orchestrator.evidence.revision_frozen',
          pg_catalog.jsonb_build_object(
            'org_id', p_org_id, 'project_id', v_project, 'run_id', p_run_id,
            'evidence_revision_id', v_revision_id, 'evidence_revision_no', v_revision_no),
          'reevaluation:' || v_task::text);

  perform evidgate.audit_append_event(
    'platform_operator', 'run.reevaluate', p_org_id, v_operator, 'run', p_run_id::text,
    pg_catalog.jsonb_build_object('evidence_revision', v_revision_no::text), p_request_id, p_trace_id, v_project);

  return query select 'queued'::text, v_task, v_revision_no;
end
$$;

revoke all on function evidgate.run_reevaluation_request(bytea[], uuid, uuid, integer, text, text, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.run_reevaluation_request(bytea[], uuid, uuid, integer, text, text, text, text)
  to evidgate_operator_auth;
