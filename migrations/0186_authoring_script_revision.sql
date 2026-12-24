-- 0186_authoring_script_revision.sql
-- Why: a reviewer approves one registered script exactly as stored, so a later run can pin an immutable revision of
--   it; the script itself stays a draft and never changes.
-- What: public.script_revision, one row per approved script: a copy of the script text, its content address, the
--   approved case and its version, the lint state and the member who approved it. A tenant table under FORCE row
--   level security. A revision is born by INSERT only: the app role reads and inserts, nothing updates a row, and only
--   the owner's erasure path deletes one (before its script).
-- Guard: a BEFORE INSERT trigger refuses any row whose text, hash, case, case version, catalogue case or lint state
--   differs from its script, or whose script still has an unbound step, so no code path can store a revision that
--   is not the script's own bytes.
-- Foreign keys: composite and tenant-keyed, all NO ACTION: the project, the script (same project), the approved
--   manual case (same project), the catalogue case it is linked to (nullable) and the approving membership.
-- Order: after 0174 (generated_script), whose rows the guard reads.
-- Lock: one new table; the foreign keys take SHARE ROW EXCLUSIVE on project, generated_script, manual_test_case,
--   test_case and membership for the rest of the transaction (writes wait, reads continue); lock_timeout 5 s stops a
--   deploy that queues behind a writer.
-- Rollback: drop the table and the two functions this file creates.
set local lock_timeout = '5s';

create table if not exists public.script_revision (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  script_id uuid not null,
  manual_test_case_id uuid not null,
  manual_case_version_no integer not null,
  test_case_id uuid,
  -- What the `evidgate.id` annotation of a run names: the catalogue case, once the manual case is linked.
  evidgate_id text generated always as (test_case_id::text) stored,
  content text not null,
  content_hash text not null,
  lint_state text not null,
  approved_by uuid not null,
  approved_at timestamptz not null default now(),
  constraint script_revision_pkey primary key (id),
  constraint script_revision_org_id_key unique (org_id, id),
  -- One revision per script: the arbiter of two parallel approvals.
  constraint script_revision_script_key unique (org_id, script_id),
  constraint script_revision_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint script_revision_script_fk foreign key (org_id, project_id, script_id)
    references public.generated_script (org_id, project_id, id),
  constraint script_revision_manual_case_fk foreign key (org_id, project_id, manual_test_case_id)
    references public.manual_test_case (org_id, project_id, id),
  constraint script_revision_test_case_fk foreign key (org_id, test_case_id)
    references public.test_case (org_id, id),
  constraint script_revision_approved_by_fk foreign key (org_id, approved_by)
    references public.membership (org_id, id),
  constraint script_revision_case_version_check check (manual_case_version_no >= 1),
  constraint script_revision_content_check check (octet_length(content) between 1 and 262144),
  constraint script_revision_content_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  -- A failed lint never reaches a revision.
  constraint script_revision_lint_state_check check (lint_state in ('passed', 'unavailable'))
);

-- A revision is the script's own bytes under the script's own identity, and only a script without an unbound step.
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
    return new;
  end
  $$;

revoke all on function evidgate.script_revision_guard() from public;

drop trigger if exists script_revision_guard on public.script_revision;
create trigger script_revision_guard before insert on public.script_revision
  for each row execute function evidgate.script_revision_guard();

-- No role updates a revision; DELETE is the owner's erasure path alone.
create or replace function evidgate.script_revision_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception 'script_revision is append-only (%)', tg_op using errcode = '23514';
  end
  $$;

revoke all on function evidgate.script_revision_immutable() from public;

drop trigger if exists script_revision_immutable on public.script_revision;
create trigger script_revision_immutable before update or delete on public.script_revision
  for each row execute function evidgate.script_revision_immutable();

alter table public.script_revision enable row level security;
alter table public.script_revision force row level security;

drop policy if exists script_revision_app_tenant on public.script_revision;
create policy script_revision_app_tenant on public.script_revision
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists script_revision_owner_backfill on public.script_revision;
create policy script_revision_owner_backfill on public.script_revision
  for all to evidgate_owner
  using (true)
  with check (true);

revoke all on public.script_revision from public;
revoke all on public.script_revision from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert on public.script_revision to evidgate_app;
