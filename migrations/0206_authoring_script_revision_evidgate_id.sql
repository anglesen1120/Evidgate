-- 0206_authoring_script_revision_evidgate_id.sql
-- Why: a script names its case in the test file by `evidgate.id`, which is the catalogue case's annotation_id; 0186
--   generated script_revision.evidgate_id from the server's test_case.id, so results of the script never matched.
-- What: evidgate_id becomes a plain column the BEFORE INSERT guard fills from test_case.annotation_id, whatever the
--   caller sent. Rows approved earlier keep their value: it is what their stored bytes carry.
-- Lock: ACCESS EXCLUSIVE on script_revision for a catalogue-only change (no rewrite); lock_timeout 5 s stops a deploy
--   that queues behind a writer.
-- Rollback: restore the 0186 guard function; the column stays a plain column.
set local lock_timeout = '5s';

alter table public.script_revision alter column evidgate_id drop expression if exists;

create or replace function evidgate.script_revision_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if not exists (
      select 1
        from public.generated_script g
       where g.org_id = new.org_id
         and g.project_id = new.project_id
         and g.id = new.script_id
         and g.content = new.content
         and g.content_hash = new.content_hash
         and g.manual_test_case_id = new.manual_test_case_id
         and g.manual_case_version_no = new.manual_case_version_no
         and g.test_case_id is not distinct from new.test_case_id
         and g.lint_state = new.lint_state
         and g.unbound_count = 0) then
      raise exception 'script_revision_parent: a revision is the stored text and identity of a script without unbound steps'
        using errcode = '23514';
    end if;
    new.evidgate_id := (
      select c.annotation_id::text
        from public.test_case c
       where c.org_id = new.org_id
         and c.project_id = new.project_id
         and c.id = new.test_case_id);
    return new;
  end
  $$;

revoke all on function evidgate.script_revision_guard() from public;
