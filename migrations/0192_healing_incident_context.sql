-- 0192_healing_incident_context.sql
-- Why: an incident should keep what the failing attempt said (masked error text, failed locator) and which evidence
--   files belong to that attempt, so a reviewer does not have to rebuild them from raw events that may expire.
-- What: nullable context columns on public.incident, all written by ONE update of the worker that also sets
--   content_hash. context_state stays 'pending' (files that settle later are not linked yet). Composite tenant FKs to
--   the three evidence files and the two pinned revisions; closed-set, size and hash CHECKs; an all-or-nothing CHECK
--   (no context column without content_hash, and the shape of each group); a trigger that refuses an insert carrying
--   any of them and any change of any of them once content_hash is set; a column-scoped UPDATE grant for the app role.
-- Files: only attempt-bound artifact rows are linked. The metadata purge never deletes a row with attempt_id set
--   (0153, 0179), so the NO ACTION foreign key cannot make retention fail. Partial indexes on the three file columns
--   keep that purge's referential check from scanning incident.
-- Lock: ADD COLUMN without a default is a catalogue change; the foreign keys take SHARE ROW EXCLUSIVE on artifact,
--   suite_revision and environment_revision until commit (writes wait, reads continue); lock_timeout 5 s stops a
--   deploy that queues behind a writer.
-- Idempotent: columns, indexes and the trigger are re-creatable; constraints are dropped and re-added, FKs NOT VALID
--   then VALIDATE. Rollback: drop the trigger, function, indexes, constraints and columns this file adds.
set local lock_timeout = '5s';

alter table public.incident
  add column if not exists error_text text,
  add column if not exists error_text_truncated boolean,
  add column if not exists error_class text,
  add column if not exists locator_strategy text,
  add column if not exists old_locator text,
  add column if not exists old_locator_name text,
  add column if not exists locator_action text,
  add column if not exists suite_revision_id uuid,
  add column if not exists environment_revision_id uuid,
  add column if not exists dom_artifact_id uuid,
  add column if not exists a11y_artifact_id uuid,
  add column if not exists trace_artifact_id uuid,
  add column if not exists content_hash text,
  add column if not exists redaction_report_hash text,
  add column if not exists context_missing jsonb;

alter table public.incident
  drop constraint if exists incident_error_class_check,
  drop constraint if exists incident_locator_strategy_check,
  drop constraint if exists incident_error_text_check,
  drop constraint if exists incident_locator_size_check,
  drop constraint if exists incident_content_hash_check,
  drop constraint if exists incident_redaction_report_hash_check,
  drop constraint if exists incident_context_missing_check,
  drop constraint if exists incident_context_all_or_none_check,
  drop constraint if exists incident_context_shape_check;

alter table public.incident
  add constraint incident_error_class_check check (error_class is null or error_class in
    ('locator_not_found', 'strict_mode_violation', 'assertion_mismatch', 'timeout', 'navigation', 'page_closed', 'other')),
  add constraint incident_locator_strategy_check check (locator_strategy is null or locator_strategy in
    ('role', 'label', 'testid', 'text', 'css', 'xpath', 'other')),
  add constraint incident_error_text_check check (error_text is null or octet_length(error_text) between 1 and 8192),
  add constraint incident_locator_size_check check (
    (old_locator is null or char_length(old_locator) between 1 and 512)
    and (old_locator_name is null or char_length(old_locator_name) between 1 and 256)
    and (locator_action is null or char_length(locator_action) between 1 and 40)),
  add constraint incident_content_hash_check check (content_hash is null or content_hash ~ '^sha256:[0-9a-f]{64}$'),
  add constraint incident_redaction_report_hash_check check (
    redaction_report_hash is null or redaction_report_hash ~ '^sha256:[0-9a-f]{64}$'),
  add constraint incident_context_missing_check check (
    context_missing is null
    or (jsonb_typeof(context_missing) = 'array'
        and jsonb_array_length(context_missing) <= 16
        and pg_column_size(context_missing) <= 1024)),
  -- A context is written whole or not at all: without content_hash no context column is set.
  add constraint incident_context_all_or_none_check check (
    content_hash is not null
    or num_nonnulls(error_text, error_text_truncated, error_class, locator_strategy, old_locator, old_locator_name,
                    locator_action, suite_revision_id, environment_revision_id, dom_artifact_id, a11y_artifact_id,
                    trace_artifact_id, redaction_report_hash, context_missing) = 0),
  -- Once written: the always-present members exist, the truncation flag goes with the text, the locator members go
  -- with their strategy, and a name belongs to a role locator only.
  add constraint incident_context_shape_check check (
    content_hash is null
    or (error_class is not null
        and redaction_report_hash is not null
        and context_missing is not null
        and suite_revision_id is not null
        and environment_revision_id is not null
        and (error_text is null) = (error_text_truncated is null)
        and (locator_strategy is null) = (old_locator is null)
        and (old_locator_name is null or locator_strategy = 'role')
        and (locator_action is null or locator_strategy is not null)));

alter table public.incident
  drop constraint if exists incident_suite_revision_fk,
  drop constraint if exists incident_environment_revision_fk,
  drop constraint if exists incident_dom_artifact_fk,
  drop constraint if exists incident_a11y_artifact_fk,
  drop constraint if exists incident_trace_artifact_fk;

alter table public.incident
  add constraint incident_suite_revision_fk foreign key (org_id, suite_revision_id)
    references public.suite_revision (org_id, id) not valid,
  add constraint incident_environment_revision_fk foreign key (org_id, project_id, environment_revision_id)
    references public.environment_revision (org_id, project_id, id) not valid,
  add constraint incident_dom_artifact_fk foreign key (org_id, project_id, dom_artifact_id)
    references public.artifact (org_id, project_id, id) not valid,
  add constraint incident_a11y_artifact_fk foreign key (org_id, project_id, a11y_artifact_id)
    references public.artifact (org_id, project_id, id) not valid,
  add constraint incident_trace_artifact_fk foreign key (org_id, project_id, trace_artifact_id)
    references public.artifact (org_id, project_id, id) not valid;

-- Every column is new and null in every existing row, so each validation is a cheap scan.
alter table public.incident validate constraint incident_suite_revision_fk;
alter table public.incident validate constraint incident_environment_revision_fk;
alter table public.incident validate constraint incident_dom_artifact_fk;
alter table public.incident validate constraint incident_a11y_artifact_fk;
alter table public.incident validate constraint incident_trace_artifact_fk;

-- The capture reads every state of one execution's files; the run-keyed indexes are partial on state.
create index if not exists artifact_context_idx on public.artifact (org_id, run_id, execution_key)
  where kind in ('trace', 'dom_snapshot', 'a11y_snapshot');
create index if not exists incident_dom_artifact_idx
  on public.incident (org_id, dom_artifact_id) where dom_artifact_id is not null;
create index if not exists incident_a11y_artifact_idx
  on public.incident (org_id, a11y_artifact_id) where a11y_artifact_id is not null;
create index if not exists incident_trace_artifact_idx
  on public.incident (org_id, trace_artifact_id) where trace_artifact_id is not null;

-- The context is evidence: it is written once with its hash, and nothing (the owner included) edits it afterwards.
create or replace function public.incident_context_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if tg_op = 'INSERT' then
    if num_nonnulls(new.error_text, new.error_text_truncated, new.error_class, new.locator_strategy, new.old_locator,
                    new.old_locator_name, new.locator_action, new.suite_revision_id, new.environment_revision_id,
                    new.dom_artifact_id, new.a11y_artifact_id, new.trace_artifact_id, new.content_hash,
                    new.redaction_report_hash, new.context_missing) > 0 then
      raise exception 'incident context is written by the capture update, not by the insert' using errcode = '23514';
    end if;
    return new;
  end if;

  if old.content_hash is not null
     and (new.error_text, new.error_text_truncated, new.error_class, new.locator_strategy, new.old_locator,
          new.old_locator_name, new.locator_action, new.suite_revision_id, new.environment_revision_id,
          new.dom_artifact_id, new.a11y_artifact_id, new.trace_artifact_id, new.content_hash,
          new.redaction_report_hash, new.context_missing)
         is distinct from
         (old.error_text, old.error_text_truncated, old.error_class, old.locator_strategy, old.old_locator,
          old.old_locator_name, old.locator_action, old.suite_revision_id, old.environment_revision_id,
          old.dom_artifact_id, old.a11y_artifact_id, old.trace_artifact_id, old.content_hash,
          old.redaction_report_hash, old.context_missing) then
    raise exception 'incident context is immutable once its hash is set' using errcode = '23514';
  end if;
  return new;
end
$$;

revoke all on function public.incident_context_guard() from public;
drop trigger if exists incident_context_guard on public.incident;
create trigger incident_context_guard before insert or update on public.incident
  for each row execute function public.incident_context_guard();

-- The worker's capture runs as the application role inside a tenant scope; only these columns are new to its UPDATE.
grant update (error_text, error_text_truncated, error_class, locator_strategy, old_locator, old_locator_name,
              locator_action, suite_revision_id, environment_revision_id, dom_artifact_id, a11y_artifact_id,
              trace_artifact_id, content_hash, redaction_report_hash, context_missing)
  on public.incident to evidgate_app;
