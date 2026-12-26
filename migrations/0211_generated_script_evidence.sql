-- 0211_generated_script_evidence.sql
--
-- A generated script owns page evidence. `evidgate generate` uploads the masked outline of the page a step was bound
-- on (`a11y_snapshot`) and, when the project opts in, a `screenshot`, as sensitive files of the SCRIPT: no run, no
-- attempt, no manual run. The rows say so in two new columns:
--   generated_script_id  the owning script (null on every other row)
--   script_step_nos      the steps of that script the file was captured for (smallint[], 1..200 elements)
--
-- Constraints (all added NOT VALID and validated in this file; no stored row sets either column, so the validation
-- reads the table once and cannot fail on old data):
--   artifact_generated_script_fk            (org_id, project_id, generated_script_id) -> generated_script
--                                           (generated_script_project_id_key), so the script is of the file's project
--   artifact_script_owner_check             both columns or neither; a script file is an a11y_snapshot or a screenshot,
--                                           sensitive, and has no run, execution key, attempt, attempt id, manual run or
--                                           manual run case; 1..200 non-null, one-dimensional step numbers, each 1..200
--   artifact_run_scope_check (redefined)    a run-less row may also be script-owned; a run-bound row never is. A run-less
--                                           a11y_snapshot with no owner stays refused
--   artifact_object_key_shape_check         a script file's key is exactly
--   (redefined)                             `org/<org>/project/<p>/script/<script>/<id>`; the `pending/<org>/<id>` staging
--                                           form stays; a script file may not use the input form and a row with no
--                                           script may not use the script form
--
-- Trigger `artifact_script_file_guard_trg` (before insert, script files only). It locks the script row FOR SHARE, so a
-- retire (an UPDATE of the row) and an upload wait for each other: a retire that committed first refuses the upload
-- (`artifact_script_retired`), one that comes later waits for the upload. The app role holds a column grant on
-- `generated_script (state, retire_reason)` and no more, which is all FOR SHARE needs. It then takes the
-- two-key advisory lock `(hashtext('evidgate.script_file'), hashtext(script_id))`, because two uploads of one script
-- share no row to count under, and refuses the 21st file whose state is not `rejected` or `deleted`
-- (`artifact_script_file_limit`, SQLSTATE 23514 with that constraint name). The limit is a per-script count of live
-- files, so a `pending_upload` row holds a place until it completes, is rejected or its orphan is swept.
--
-- `artifact_evidence_guard_trg` (0210) now freezes the two columns too, once a file has left `pending_upload`/`uploaded`.
--
-- Not changed on purpose:
--   * `purge_artifact_metadata` (0207) removes `deleted`/`rejected` rows with no attempt after the metadata window
--     unless a report, intake, manual result or healing row names them; a script file is named by none, so it goes
--     like a patch does and needs no reference table.
--   * Column grants: the app role holds table-level `select, insert` on `artifact` (0028), so both new columns are
--     insertable and neither is updatable, which is what the evidence guard wants.
--   * No shipped code path deletes a `generated_script` (the 0191 guard allows only the owner role), so the key is
--     NO ACTION like the manual-run one: an operator erasing a script removes its file rows first.
--
-- Locks: ACCESS EXCLUSIVE on `public.artifact` for the column adds, the checks and the key (one table scan for the
-- three validations) and SHARE for the index build, all until commit; SHARE ROW EXCLUSIVE on `generated_script` for
-- the key. `lock_timeout` 5 s bounds the wait for a lock, not the hold.
--
-- Deploy: the migrator before the API: the previous build writes no script file and every row it writes satisfies the
-- new checks. Rollback: roll the API back first, then drop the trigger and its function, restore the 0210 trigger body
-- and the 0207/0165 checks, then the key, the index and the two columns; restoring the checks fails while a script
-- file exists.

set local lock_timeout = '5s';

alter table public.artifact
  add column if not exists generated_script_id uuid,
  add column if not exists script_step_nos smallint[];

alter table public.artifact drop constraint if exists artifact_generated_script_fk;
alter table public.artifact
  add constraint artifact_generated_script_fk
  foreign key (org_id, project_id, generated_script_id)
  references public.generated_script (org_id, project_id, id) not valid;
alter table public.artifact validate constraint artifact_generated_script_fk;

alter table public.artifact drop constraint if exists artifact_script_owner_check;
alter table public.artifact
  add constraint artifact_script_owner_check check (
    (generated_script_id is null) = (script_step_nos is null)
    and (
      generated_script_id is null
      or (
        kind in ('a11y_snapshot', 'screenshot')
        and sensitivity = 'sensitive'
        and run_id is null
        and execution_key is null
        and attempt_no is null
        and attempt_id is null
        and manual_run_id is null
        and manual_run_case_id is null
        and array_ndims(script_step_nos) = 1
        and cardinality(script_step_nos) between 1 and 200
        and array_position(script_step_nos, null) is null
        and 1 <= all (script_step_nos)
        and 200 >= all (script_step_nos)
      )
    )
  ) not valid;
alter table public.artifact validate constraint artifact_script_owner_check;

-- A run-less row is a requirement input, a healing patch, a manual result file or a script file; a run-bound row is
-- none of the last two.
alter table public.artifact drop constraint if exists artifact_run_scope_check;
alter table public.artifact
  add constraint artifact_run_scope_check check (
    (run_id is null and execution_key is null and attempt_no is null and attempt_id is null
      and (kind in ('requirement_document', 'requirement_image', 'patch')
           or manual_run_case_id is not null
           or generated_script_id is not null))
    or (run_id is not null and execution_key is not null and attempt_no is not null
      and manual_run_case_id is null and generated_script_id is null)
  ) not valid;
alter table public.artifact validate constraint artifact_run_scope_check;

alter table public.artifact drop constraint if exists artifact_object_key_shape_check;
alter table public.artifact
  add constraint artifact_object_key_shape_check check (
    object_key = 'pending/' || org_id::text || '/' || id::text
    or (run_id is not null
        and object_key = 'org/' || org_id::text || '/project/' || project_id::text || '/run/' || run_id::text
             || '/attempt/' || execution_key || '/' || attempt_no::text || '/' || id::text)
    or (run_id is null
        and generated_script_id is null
        and object_key = 'org/' || org_id::text || '/project/' || project_id::text || '/input/' || id::text)
    or (generated_script_id is not null
        and object_key = 'org/' || org_id::text || '/project/' || project_id::text || '/script/'
             || generated_script_id::text || '/' || id::text)
  ) not valid;
alter table public.artifact validate constraint artifact_object_key_shape_check;

-- The foreign key's lookup, the cap's count and the script's file list.
create index if not exists artifact_generated_script_idx
  on public.artifact (org_id, generated_script_id, created_at)
  where generated_script_id is not null;

-- The cap and the retired refusal. An invoker function with an empty search_path, like `manual_run_refuse_closed`
-- (0172): everything it names is schema-qualified.
create or replace function evidgate.artifact_script_file_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  declare
    script_state text;
    live_files integer;
  begin
    select g.state into script_state
      from public.generated_script g
     where g.org_id = new.org_id
       and g.project_id = new.project_id
       and g.id = new.generated_script_id
       for share;

    if script_state = 'retired' then
      raise exception 'artifact_script_retired: a retired script takes no more files'
        using errcode = '23514', constraint = 'artifact_script_retired';
    end if;

    perform pg_catalog.pg_advisory_xact_lock(
      pg_catalog.hashtext('evidgate.script_file'),
      pg_catalog.hashtext(new.generated_script_id::text));

    if new.state not in ('rejected', 'deleted') then
      select count(*) into live_files
        from public.artifact a
       where a.org_id = new.org_id
         and a.generated_script_id = new.generated_script_id
         and a.state not in ('rejected', 'deleted');

      if live_files >= 20 then
        raise exception 'artifact_script_file_limit: a script holds at most 20 live files'
          using errcode = '23514', constraint = 'artifact_script_file_limit';
      end if;
    end if;

    return new;
  end;
  $$;

revoke all on function evidgate.artifact_script_file_guard() from public;
alter function evidgate.artifact_script_file_guard() owner to evidgate_owner;

drop trigger if exists artifact_script_file_guard_trg on public.artifact;
create trigger artifact_script_file_guard_trg
  before insert on public.artifact
  for each row
  when (new.generated_script_id is not null)
  execute function evidgate.artifact_script_file_guard();

-- The 0210 guard with the two new columns: the script a file belongs to and the steps it was captured for do not
-- change once the upload finished.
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
      or new.generated_script_id is distinct from old.generated_script_id
      or new.script_step_nos is distinct from old.script_step_nos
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
