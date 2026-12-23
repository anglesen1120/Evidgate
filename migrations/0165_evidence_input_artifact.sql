-- 0165_evidence_input_artifact.sql
-- Why: a signed-in member uploads requirement documents and images before any run exists, then builds an intake from
--   them. The artifact row of such an upload belongs to a project and to no run, so the run coordinates stop being
--   mandatory, and the row needs the file name the member chose.
-- What: public.artifact.run_id, execution_key and attempt_no become nullable; artifact_run_scope_check ties the two
--   shapes together (run-less rows are the two requirement kinds with no execution key, attempt number or resolved
--   attempt; run-bound rows keep a key and a number); artifact_requirement_run_guard refuses a NEW requirement row that
--   names a run (rows written before this migration stay valid and updatable); file_name text with a bound and no
--   control characters, allowed only on a run-less row; artifact_object_key_shape_check gains the input key
--   `org/<org>/project/<project>/input/<artifact id>` and now requires run_id for the run key (a null run_id made that
--   branch NULL, which a CHECK treats as passing).
-- Order: after 0162; the migrator refuses a gap in the numbering.
-- Lock: ACCESS EXCLUSIVE on public.artifact for the whole transaction (column changes, one CHECK scan over every row,
--   the shape CHECK scan, two triggers); lock_timeout 5 s stops a deploy that queues behind a writer. Apply it in a
--   quiet window on a large table.
-- Rollback: delete the run-less rows (as evidgate_owner, after removing their authoring_intake rows), drop the two
--   triggers, the function, artifact_run_scope_check and artifact_file_name_check, restore the 0028 shape CHECK, drop
--   the file_name column and set NOT NULL on run_id, execution_key and attempt_no again.
set local lock_timeout = '5s';

alter table public.artifact
  alter column run_id drop not null,
  alter column execution_key drop not null,
  alter column attempt_no drop not null,
  add column if not exists file_name text;

alter table public.artifact drop constraint if exists artifact_run_scope_check;
alter table public.artifact add constraint artifact_run_scope_check check (
  (run_id is null
    and execution_key is null
    and attempt_no is null
    and attempt_id is null
    and kind in ('requirement_document', 'requirement_image'))
  or (run_id is not null and execution_key is not null and attempt_no is not null));

alter table public.artifact drop constraint if exists artifact_file_name_check;
alter table public.artifact add constraint artifact_file_name_check check (
  file_name is null
  or (run_id is null
      and char_length(file_name) between 1 and 200
      and file_name !~ '[\u0001-\u001f\u007f-\u009f]'));

alter table public.artifact drop constraint if exists artifact_object_key_shape_check;
alter table public.artifact add constraint artifact_object_key_shape_check check (
  object_key = 'pending/' || org_id::text || '/' || id::text
  or (run_id is not null
      and object_key = 'org/' || org_id::text || '/project/' || project_id::text || '/run/' || run_id::text
           || '/attempt/' || execution_key || '/' || attempt_no::text || '/' || id::text)
  or (run_id is null
      and object_key = 'org/' || org_id::text || '/project/' || project_id::text || '/input/' || id::text));

-- A requirement upload is a project input, never run evidence. The CHECK above admits a run-bound requirement row
-- because rows written before this migration are such rows; this guard refuses a new one and any move of an existing
-- row into that shape. An invoker function with an empty search_path: it only raises (0095 precedent).
create or replace function evidgate.artifact_requirement_run_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.run_id is not null and new.kind in ('requirement_document', 'requirement_image') then
      raise exception 'artifact_requirement_run_bound: a requirement artifact belongs to no run'
        using errcode = '23514';
    end if;

    return new;
  end;
  $$;

revoke all on function evidgate.artifact_requirement_run_guard() from public;
alter function evidgate.artifact_requirement_run_guard() owner to evidgate_owner;

drop trigger if exists artifact_requirement_run_guard_insert_trg on public.artifact;
create trigger artifact_requirement_run_guard_insert_trg
  before insert on public.artifact
  for each row
  execute function evidgate.artifact_requirement_run_guard();

-- Only a change of run or kind is checked, so a lifecycle update of an old run-bound requirement row still passes.
drop trigger if exists artifact_requirement_run_guard_update_trg on public.artifact;
create trigger artifact_requirement_run_guard_update_trg
  before update of run_id, kind on public.artifact
  for each row
  when (old.run_id is distinct from new.run_id or old.kind is distinct from new.kind)
  execute function evidgate.artifact_requirement_run_guard();
