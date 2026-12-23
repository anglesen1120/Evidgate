-- 0172_authoring_manual_run.sql
-- Why: a tester runs written cases by hand and the results are evidence. A run pins the authoring version of every case
--   at creation so a later edit cannot change what was tested, results are only ever appended, and a closed run takes
--   nothing more.
-- What: public.manual_run (the run, one state column), public.manual_run_case (the pinned cases, immutable),
--   public.manual_result (append-only attempts), the permission manual_run:write, and two unique keys the composite
--   references need: authoring_version (org_id, project_id, entity_id, id) and release (org_id, project_id, id).
-- Order: after 0171; the migrator refuses a gap.
-- Lock: the two unique indexes are built before they are attached (SHARE, then a brief ACCESS EXCLUSIVE with no scan);
--   authoring_version and release are small. The lock_timeout makes a blocked migration fail instead of queueing.
-- Purge order for the owner erasure path: manual_result, manual_run_case, manual_run, then the authoring versions,
--   cases, releases, environment revisions, memberships and project they name. The app role holds no DELETE.
-- Rollback: stop the routes, then drop the three tables and their functions. The two unique keys and the permission rows
--   may stay: nothing else reads them.
set local lock_timeout = '5s';

create unique index if not exists authoring_version_org_project_entity_id_key
  on public.authoring_version (org_id, project_id, entity_id, id);
create unique index if not exists release_org_project_id_key on public.release (org_id, project_id, id);

do $$
begin
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.authoring_version'::regclass and conname = 'authoring_version_org_project_entity_id_key') then
    alter table public.authoring_version
      add constraint authoring_version_org_project_entity_id_key unique using index authoring_version_org_project_entity_id_key;
  end if;
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.release'::regclass and conname = 'release_org_project_id_key') then
    alter table public.release
      add constraint release_org_project_id_key unique using index release_org_project_id_key;
  end if;
end
$$;

create table if not exists public.manual_run (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  name text not null,
  build_label text not null,
  environment_revision_id uuid,
  release_id uuid,
  state text not null default 'open',
  closed_at timestamptz,
  release_components_hash text,
  created_by uuid,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint manual_run_pkey primary key (id),
  constraint manual_run_org_id_key unique (org_id, id),
  constraint manual_run_project_id_key unique (org_id, project_id, id),
  constraint manual_run_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint manual_run_environment_revision_fk foreign key (org_id, project_id, environment_revision_id)
    references public.environment_revision (org_id, project_id, id),
  constraint manual_run_release_fk foreign key (org_id, project_id, release_id)
    references public.release (org_id, project_id, id),
  -- Nullable: a service credential has no membership row, and MATCH SIMPLE then leaves the key unenforced.
  constraint manual_run_created_by_fk foreign key (org_id, created_by)
    references public.membership (org_id, id),
  constraint manual_run_name_check check (char_length(name) between 1 and 200 and name is nfc normalized),
  constraint manual_run_build_label_check
    check (char_length(build_label) between 1 and 128 and build_label is nfc normalized),
  constraint manual_run_state_check check (state in ('open', 'closed')),
  constraint manual_run_closed_at_check check ((state = 'closed') = (closed_at is not null)),
  constraint manual_run_release_hash_check check (
    release_components_hash is null
    or (state = 'closed' and release_id is not null and release_components_hash ~ '^sha256:[0-9a-f]{64}$')),
  constraint manual_run_version_check check (version >= 1)
);

create table if not exists public.manual_run_case (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  manual_run_id uuid not null,
  manual_test_case_id uuid not null,
  authoring_version_id uuid not null,
  position integer not null,
  constraint manual_run_case_pkey primary key (id),
  constraint manual_run_case_org_id_key unique (org_id, id),
  constraint manual_run_case_run_id_key unique (org_id, project_id, manual_run_id, id),
  constraint manual_run_case_case_key unique (org_id, manual_run_id, manual_test_case_id),
  constraint manual_run_case_position_key unique (org_id, manual_run_id, position),
  constraint manual_run_case_run_fk foreign key (org_id, project_id, manual_run_id)
    references public.manual_run (org_id, project_id, id),
  constraint manual_run_case_case_fk foreign key (org_id, project_id, manual_test_case_id)
    references public.manual_test_case (org_id, project_id, id),
  -- The pinned version is a version of this very case in this project.
  constraint manual_run_case_version_fk foreign key (org_id, project_id, manual_test_case_id, authoring_version_id)
    references public.authoring_version (org_id, project_id, entity_id, id),
  constraint manual_run_case_position_check check (position >= 1)
);

create table if not exists public.manual_result (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  manual_run_id uuid not null,
  manual_run_case_id uuid not null,
  -- The append order of one case, taken under the run's row lock; the latest result is the highest.
  seq integer not null,
  status text not null,
  note text,
  executed_by uuid not null,
  executed_at timestamptz not null default clock_timestamp(),
  constraint manual_result_pkey primary key (id),
  constraint manual_result_org_id_key unique (org_id, id),
  constraint manual_result_seq_key unique (org_id, manual_run_case_id, seq),
  constraint manual_result_run_case_fk foreign key (org_id, project_id, manual_run_id, manual_run_case_id)
    references public.manual_run_case (org_id, project_id, manual_run_id, id),
  constraint manual_result_executed_by_fk foreign key (org_id, executed_by)
    references public.membership (org_id, id),
  constraint manual_result_seq_check check (seq >= 1),
  constraint manual_result_status_check check (status in ('passed', 'failed', 'blocked', 'skipped')),
  constraint manual_result_note_check
    check (note is null or (char_length(note) between 1 and 4000 and note is nfc normalized))
);

-- The run list of one project, newest first, keyset by (created_at, id).
create index if not exists manual_run_project_created_idx
  on public.manual_run (org_id, project_id, created_at desc, id desc);

drop trigger if exists manual_run_set_updated_at_and_version on public.manual_run;
create trigger manual_run_set_updated_at_and_version
  before update on public.manual_run
  for each row execute function public.set_updated_at_and_version();

-- The only transition is open -> closed. A closed run never changes again, what a run is never changes, and only the
-- owner erasure path deletes one.
create or replace function evidgate.manual_run_guard() returns trigger
  language plpgsql
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'manual_run_immutable: only the owner erasure path deletes a run (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if old.state = 'closed' then
      raise exception 'manual_run_closed: a closed run takes no change'
        using errcode = '23514';
    end if;

    if (new.id, new.org_id, new.project_id, new.name, new.build_label, new.environment_revision_id, new.created_by,
        new.created_at)
       is distinct from
       (old.id, old.org_id, old.project_id, old.name, old.build_label, old.environment_revision_id, old.created_by,
        old.created_at) then
      raise exception 'manual_run_immutable: what a run is cannot change'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.manual_run_guard() from public;
grant execute on function evidgate.manual_run_guard() to evidgate_app;

drop trigger if exists manual_run_guard on public.manual_run;
create trigger manual_run_guard
  before update or delete on public.manual_run
  for each row execute function evidgate.manual_run_guard();

-- Pinned cases and results are evidence: UPDATE raises for every role, DELETE except for the owner erasure path.
create or replace function evidgate.manual_run_record_immutable() returns trigger
  language plpgsql
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception '%_immutable: a row is append-only (UPDATE)', tg_table_name
        using errcode = '23514';
    elsif current_user <> 'evidgate_owner' then
      raise exception '%_immutable: only the owner erasure path deletes a row (DELETE)', tg_table_name
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.manual_run_record_immutable() from public;
grant execute on function evidgate.manual_run_record_immutable() to evidgate_app;

drop trigger if exists manual_run_case_immutable on public.manual_run_case;
create trigger manual_run_case_immutable
  before update or delete on public.manual_run_case
  for each row execute function evidgate.manual_run_record_immutable();

drop trigger if exists manual_result_immutable on public.manual_result;
create trigger manual_result_immutable
  before update or delete on public.manual_result
  for each row execute function evidgate.manual_run_record_immutable();

-- A closed run takes no case and no result, whoever writes them. FOR SHARE makes an insert and a close wait for
-- each other.
create or replace function evidgate.manual_run_refuse_closed() returns trigger
  language plpgsql
  as $$
  declare
    run_state text;
  begin
    select r.state into run_state
      from public.manual_run r
     where r.org_id = new.org_id and r.id = new.manual_run_id
       for share;

    if run_state = 'closed' then
      raise exception 'manual_run_closed: a closed run takes nothing more'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.manual_run_refuse_closed() from public;
grant execute on function evidgate.manual_run_refuse_closed() to evidgate_app;

drop trigger if exists manual_run_case_refuse_closed on public.manual_run_case;
create trigger manual_run_case_refuse_closed
  before insert on public.manual_run_case
  for each row execute function evidgate.manual_run_refuse_closed();

drop trigger if exists manual_result_refuse_closed on public.manual_result;
create trigger manual_result_refuse_closed
  before insert on public.manual_result
  for each row execute function evidgate.manual_run_refuse_closed();

alter table public.manual_run enable row level security;
alter table public.manual_run force row level security;
alter table public.manual_run_case enable row level security;
alter table public.manual_run_case force row level security;
alter table public.manual_result enable row level security;
alter table public.manual_result force row level security;

drop policy if exists manual_run_tenant on public.manual_run;
create policy manual_run_tenant on public.manual_run
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists manual_run_owner_backfill on public.manual_run;
create policy manual_run_owner_backfill on public.manual_run
  for all to evidgate_owner using (true) with check (true);

drop policy if exists manual_run_case_tenant on public.manual_run_case;
create policy manual_run_case_tenant on public.manual_run_case
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists manual_run_case_owner_backfill on public.manual_run_case;
create policy manual_run_case_owner_backfill on public.manual_run_case
  for all to evidgate_owner using (true) with check (true);

drop policy if exists manual_result_tenant on public.manual_result;
create policy manual_result_tenant on public.manual_result
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists manual_result_owner_backfill on public.manual_result;
create policy manual_result_owner_backfill on public.manual_result
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. Inserts are
-- column-scoped so a run cannot be born closed and a result cannot be backdated. The one column the app may change is
-- the release binding (which also lets it lock the run row).
revoke insert, update, delete, truncate on public.manual_run, public.manual_run_case, public.manual_result
  from evidgate_app;
grant select on public.manual_run, public.manual_run_case, public.manual_result to evidgate_app;
grant insert (id, org_id, project_id, name, build_label, environment_revision_id, release_id, created_by)
  on public.manual_run to evidgate_app;
grant update (release_id) on public.manual_run to evidgate_app;
grant insert (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
  on public.manual_run_case to evidgate_app;
grant insert (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, note, executed_by)
  on public.manual_result to evidgate_app;
revoke all on public.manual_run, public.manual_run_case, public.manual_result from evidgate_operator;
revoke all on public.manual_run, public.manual_run_case, public.manual_result from evidgate_worker_sched;

do $seed$
declare
  permissions jsonb := '[
    {"code": "manual_run:write", "resource": "manual_run", "action": "write",
     "description": "Start a manual test run, record its results and bind it to a release.",
     "sensitive": false, "reserved": false, "tenant_assignable": true}
  ]'::jsonb;
begin
  insert into public.permission (code, resource, action, description, sensitive, reserved, tenant_assignable)
  select p.code, p.resource, p.action, p.description, p.sensitive, p.reserved, p.tenant_assignable
    from jsonb_to_recordset(permissions)
      as p(code text, resource text, action text, description text,
           sensitive boolean, reserved boolean, tenant_assignable boolean)
  on conflict (code) do nothing;

  insert into public.role_permission (id, org_id, role_id, permission_code)
  select uuidv7(), null, r.id, 'manual_run:write'
    from public.role r
   where r.org_id is null and r.code in ('qa_engineer', 'test_maintainer', 'tenant_admin')
  on conflict (role_id, permission_code) do nothing;
end
$seed$;
