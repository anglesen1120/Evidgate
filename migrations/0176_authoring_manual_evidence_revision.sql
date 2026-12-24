-- 0176_authoring_manual_evidence_revision.sql
-- Why: closing a manual run freezes what was executed as release evidence, and a release must be able to name a build
--   that has no digest.
-- What: public.manual_evidence_revision (one immutable row per closed run), the close transition for the app role,
--   and release_component.label with digest and environment_revision_id made optional.
-- Order: after 0175; the migrator refuses a gap.
-- Lock: release_component takes a brief ACCESS EXCLUSIVE with no scan: the new column has no default, dropping NOT NULL
--   is catalog only, and the new checks are NOT VALID (they bind every new row; existing rows already satisfy them,
--   each having a digest and an environment revision and no label). manual_run takes the same brief lock for its
--   trigger. The lock_timeout makes a blocked migration fail instead of queueing.
-- Purge order for the owner erasure path: manual_evidence_revision before manual_result, manual_run_case and
--   manual_run. The app role holds no DELETE.
-- Rollback: stop the routes, drop the two constraint triggers, their function, the table and the manual_run update
--   grant. The release_component changes may stay once a label-only component exists.
set local lock_timeout = '5s';

alter table public.release_component add column if not exists label text;
alter table public.release_component alter column digest drop not null;
alter table public.release_component alter column environment_revision_id drop not null;

do $$
begin
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.release_component'::regclass and conname = 'release_component_label_check') then
    alter table public.release_component
      add constraint release_component_label_check check (
        label is null
        or (char_length(label) between 1 and 128
            and label is nfc normalized
            and label = btrim(label)
            and label !~ '[[:cntrl:]]'
            and label !~ '[\u00AD\u200B-\u200F\u202A-\u202E\u2060-\u2064\uFEFF\u2028\u2029]')) not valid;
  end if;
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.release_component'::regclass and conname = 'release_component_named_build_check') then
    alter table public.release_component
      add constraint release_component_named_build_check check (digest is not null or label is not null) not valid;
  end if;
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.release_component'::regclass and conname = 'release_component_environment_check') then
    alter table public.release_component
      add constraint release_component_environment_check
        check (digest is null or environment_revision_id is not null) not valid;
  end if;
end
$$;

create table if not exists public.manual_evidence_revision (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  manual_run_id uuid not null,
  release_id uuid,
  release_components_hash text,
  results jsonb not null,
  content_hash text not null,
  closed_at timestamptz not null default clock_timestamp(),
  constraint manual_evidence_revision_pkey primary key (id),
  constraint manual_evidence_revision_org_id_key unique (org_id, id),
  constraint manual_evidence_revision_run_key unique (org_id, manual_run_id),
  constraint manual_evidence_revision_run_fk foreign key (org_id, project_id, manual_run_id)
    references public.manual_run (org_id, project_id, id),
  constraint manual_evidence_revision_release_fk foreign key (org_id, project_id, release_id)
    references public.release (org_id, project_id, id),
  constraint manual_evidence_revision_release_hash_check check (
    (release_id is null) = (release_components_hash is null)
    and (release_components_hash is null or release_components_hash ~ '^sha256:[0-9a-f]{64}$')),
  constraint manual_evidence_revision_results_check check (
    case when jsonb_typeof(results) = 'array'
      then jsonb_array_length(results) between 1 and 500 and octet_length(results::text) <= 1048576
      else false
    end),
  constraint manual_evidence_revision_content_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$')
);

-- The revisions of one release in close order, for the decision that reads them.
create index if not exists manual_evidence_revision_release_idx
  on public.manual_evidence_revision (org_id, release_id, closed_at, id)
  where release_id is not null;

drop trigger if exists manual_evidence_revision_immutable on public.manual_evidence_revision;
create trigger manual_evidence_revision_immutable
  before update or delete on public.manual_evidence_revision
  for each row execute function evidgate.manual_run_record_immutable();

-- At commit, a revision's run is closed with the same release, hash and time, and a run that was closed has that
-- revision. Deferred, because one transaction writes the revision and then the state.
create or replace function evidgate.manual_run_evidence_matches() returns trigger
  language plpgsql
  as $$
  declare
    run_id uuid;
  begin
    if tg_table_name = 'manual_run' then
      run_id := new.id;
    else
      run_id := new.manual_run_id;
    end if;

    if not exists (
      select 1
        from public.manual_run r
        join public.manual_evidence_revision v on v.org_id = r.org_id and v.manual_run_id = r.id
       where r.org_id = new.org_id
         and r.id = run_id
         and r.state = 'closed'
         and v.closed_at = r.closed_at
         and v.release_id is not distinct from r.release_id
         and v.release_components_hash is not distinct from r.release_components_hash) then
      raise exception 'manual_evidence_unmatched: a run closes together with the one revision that freezes it'
        using errcode = '23514';
    end if;

    return null;
  end
  $$;

revoke all on function evidgate.manual_run_evidence_matches() from public;
grant execute on function evidgate.manual_run_evidence_matches() to evidgate_app;

drop trigger if exists manual_evidence_revision_matches_run on public.manual_evidence_revision;
create constraint trigger manual_evidence_revision_matches_run
  after insert on public.manual_evidence_revision
  deferrable initially deferred
  for each row execute function evidgate.manual_run_evidence_matches();

drop trigger if exists manual_run_closed_with_evidence on public.manual_run;
create constraint trigger manual_run_closed_with_evidence
  after update on public.manual_run
  deferrable initially deferred
  for each row when (new.state = 'closed')
  execute function evidgate.manual_run_evidence_matches();

alter table public.manual_evidence_revision enable row level security;
alter table public.manual_evidence_revision force row level security;

drop policy if exists manual_evidence_revision_tenant on public.manual_evidence_revision;
create policy manual_evidence_revision_tenant on public.manual_evidence_revision
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists manual_evidence_revision_owner_backfill on public.manual_evidence_revision;
create policy manual_evidence_revision_owner_backfill on public.manual_evidence_revision
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. closed_at is left to
-- its default, so a revision cannot be backdated.
revoke insert, update, delete, truncate on public.manual_evidence_revision from evidgate_app;
grant select on public.manual_evidence_revision to evidgate_app;
grant insert (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash)
  on public.manual_evidence_revision to evidgate_app;
revoke all on public.manual_evidence_revision from evidgate_operator;
revoke all on public.manual_evidence_revision from evidgate_worker_sched;

-- The close transition; the guard trigger keeps open -> closed the only one.
grant update (state, closed_at, release_components_hash) on public.manual_run to evidgate_app;
