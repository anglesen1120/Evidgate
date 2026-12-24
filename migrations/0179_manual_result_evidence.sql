-- 0179_manual_result_evidence.sql
-- Why: a tester attaches screenshots, videos and traces to a manual result. The file has no CI producer slot, so its
--   owner is the run case of an open manual run, and the frozen evidence names the files by content.
-- What: artifact.manual_run_id and manual_run_case_id (the second run-less owner), public.manual_result_artifact
--   (append-only link, one result per file), manual_evidence_revision.canonical_version, and a metadata purge that
--   keeps a row a result names.
-- Order: after 0178; the migrator refuses a gap.
-- Lock: artifact takes ACCESS EXCLUSIVE for two nullable columns, the constraint swap and the trigger, with no scan:
--   the checks and the foreign key are NOT VALID (they bind every new row; existing rows have both columns null and
--   satisfy them). manual_result and manual_run_case each build one index. The lock_timeout makes a blocked migration
--   fail instead of queueing.
-- Purge order for the owner erasure path: manual_result_artifact, then the artifacts of manual run cases, then
--   manual_evidence_revision, manual_result, manual_run_case and manual_run. The app role holds no DELETE.
-- Rollback: stop the routes, drop the table, the case index, the two artifact triggers and checks, the foreign key, the columns and
--   the canonical_version column, restore artifact_run_scope_check and purge_artifact_metadata from 0153/0165.
set local lock_timeout = '5s';

alter table public.artifact add column if not exists manual_run_id uuid;
alter table public.artifact add column if not exists manual_run_case_id uuid;

-- A run-less row is a requirement input or a manual result file, never both, and a run-bound row is neither.
alter table public.artifact drop constraint if exists artifact_run_scope_check;
alter table public.artifact
  add constraint artifact_run_scope_check check (
    (run_id is null and execution_key is null and attempt_no is null and attempt_id is null
      and (kind in ('requirement_document', 'requirement_image') or manual_run_case_id is not null))
    or (run_id is not null and execution_key is not null and attempt_no is not null and manual_run_case_id is null)
  ) not valid;

alter table public.artifact drop constraint if exists artifact_manual_owner_check;
alter table public.artifact
  add constraint artifact_manual_owner_check check (
    (manual_run_id is null) = (manual_run_case_id is null)
    and (manual_run_case_id is null or kind in ('screenshot', 'video', 'trace'))
  ) not valid;

alter table public.artifact drop constraint if exists artifact_manual_run_case_fk;
alter table public.artifact
  add constraint artifact_manual_run_case_fk
  foreign key (org_id, project_id, manual_run_id, manual_run_case_id)
  references public.manual_run_case (org_id, project_id, manual_run_id, id) not valid;

drop trigger if exists artifact_manual_run_open on public.artifact;
create trigger artifact_manual_run_open
  before insert on public.artifact
  for each row when (new.manual_run_id is not null)
  execute function evidgate.manual_run_refuse_closed();

-- The link below names a result together with its run case.
create unique index if not exists manual_result_org_project_case_id_key
  on public.manual_result (org_id, project_id, manual_run_case_id, id);

do $$
begin
  if not exists (select 1 from pg_constraint
                  where conname = 'manual_result_org_project_case_id_key'
                    and conrelid = 'public.manual_result'::regclass) then
    alter table public.manual_result
      add constraint manual_result_org_project_case_id_key
      unique using index manual_result_org_project_case_id_key;
  end if;
end
$$;

-- Coverage and reports look runs up by case; no earlier key of manual_run_case can seek by case without a run id.
create index if not exists manual_run_case_case_idx
  on public.manual_run_case (org_id, project_id, manual_test_case_id);

create table if not exists public.manual_result_artifact (
  id                  uuid not null,
  org_id              uuid not null,
  project_id          uuid not null,
  manual_run_id       uuid not null,
  manual_run_case_id  uuid not null,
  result_id           uuid not null,
  artifact_id         uuid not null,
  sha256              text not null,
  constraint manual_result_artifact_pkey primary key (id),
  constraint manual_result_artifact_org_id_key unique (org_id, id),
  constraint manual_result_artifact_artifact_key unique (org_id, artifact_id),
  constraint manual_result_artifact_run_case_fk
    foreign key (org_id, project_id, manual_run_id, manual_run_case_id)
    references public.manual_run_case (org_id, project_id, manual_run_id, id),
  constraint manual_result_artifact_result_fk
    foreign key (org_id, project_id, manual_run_case_id, result_id)
    references public.manual_result (org_id, project_id, manual_run_case_id, id),
  constraint manual_result_artifact_artifact_fk
    foreign key (org_id, artifact_id) references public.artifact (org_id, id),
  constraint manual_result_artifact_sha256_check check (sha256 ~ '^sha256:[0-9a-f]{64}$')
);

create index if not exists manual_result_artifact_result_idx on public.manual_result_artifact (org_id, result_id);

-- A foreign key cannot say "of the same run case, verified, with these bytes".
create or replace function evidgate.manual_result_artifact_matches() returns trigger
  language plpgsql
  as $$
  begin
    if not exists (select 1 from public.artifact a
                    where a.org_id = new.org_id and a.id = new.artifact_id
                      and a.project_id = new.project_id
                      and a.manual_run_case_id = new.manual_run_case_id
                      and a.state = 'ready' and a.checksum = new.sha256) then
      raise exception 'manual_evidence_foreign: a result takes only a ready file of its own run case'
        using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.manual_result_artifact_matches() from public;
grant execute on function evidgate.manual_result_artifact_matches() to evidgate_app;

drop trigger if exists manual_result_artifact_matches on public.manual_result_artifact;
create trigger manual_result_artifact_matches
  before insert on public.manual_result_artifact
  for each row execute function evidgate.manual_result_artifact_matches();

drop trigger if exists manual_result_artifact_refuse_closed on public.manual_result_artifact;
create trigger manual_result_artifact_refuse_closed
  before insert on public.manual_result_artifact
  for each row execute function evidgate.manual_run_refuse_closed();

drop trigger if exists manual_result_artifact_immutable on public.manual_result_artifact;
create trigger manual_result_artifact_immutable
  before update or delete on public.manual_result_artifact
  for each row execute function evidgate.manual_run_record_immutable();

alter table public.manual_result_artifact enable row level security;
alter table public.manual_result_artifact force row level security;

drop policy if exists manual_result_artifact_tenant on public.manual_result_artifact;
create policy manual_result_artifact_tenant on public.manual_result_artifact
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists manual_result_artifact_owner_backfill on public.manual_result_artifact;
create policy manual_result_artifact_owner_backfill on public.manual_result_artifact
  for all to evidgate_owner
  using (true)
  with check (true);

revoke insert, update, delete, truncate on public.manual_result_artifact from evidgate_app;
grant select on public.manual_result_artifact to evidgate_app;
grant insert (id, org_id, project_id, manual_run_id, manual_run_case_id, result_id, artifact_id, sha256)
  on public.manual_result_artifact to evidgate_app;
revoke all on public.manual_result_artifact from evidgate_operator, evidgate_worker_sched;

-- Which canonical form the content hash was taken over; version 1 rows carry no files.
alter table public.manual_evidence_revision add column if not exists canonical_version smallint not null default 1;
alter table public.manual_evidence_revision drop constraint if exists manual_evidence_revision_canonical_version_check;
alter table public.manual_evidence_revision
  add constraint manual_evidence_revision_canonical_version_check check (canonical_version in (1, 2)) not valid;
grant insert (canonical_version) on public.manual_evidence_revision to evidgate_app;

-- 0153's purge, with one more holder of a metadata row: a manual result that names the file.
create or replace function evidgate.purge_artifact_metadata(
  p_org_id uuid,
  p_default_days integer,
  p_as_of timestamptz,
  p_limit integer,
  p_dry_run boolean)
returns table (removed integer, referenced integer)
language plpgsql
security definer
set search_path = ''
as $$
declare
  v_limit integer := least(greatest(coalesce(p_limit, 500), 1), 500);
  -- The caller's instant is capped at the database's clock, so a fast application clock removes nothing extra.
  v_as_of timestamptz := least(p_as_of, now());
  v_ids uuid[];
  v_referenced integer;
begin
  if p_org_id is null or p_as_of is null or p_default_days is null or p_default_days < 1 then
    raise exception 'purge_artifact_metadata: org, instant and a positive default window are required'
      using errcode = '22023';
  end if;
  set local lock_timeout = '5s';

  select array(
    select a.id
      from public.artifact a
     where a.org_id = p_org_id
       and a.state in ('deleted', 'rejected')
       and a.attempt_id is null
       and a.created_at <= v_as_of - make_interval(days => coalesce(
             (select p.metadata_days from public.retention_policy p
               where p.org_id = a.org_id and p.project_id = a.project_id), p_default_days))
       and not exists (select 1 from public.raw_report r where r.org_id = p_org_id and r.artifact_id = a.id)
       and not exists (select 1 from public.raw_report_reprocess r
                        where r.org_id = p_org_id and r.artifact_id = a.id)
       and not exists (select 1 from public.authoring_intake i where i.org_id = p_org_id and i.artifact_id = a.id)
       and not exists (select 1 from public.manual_result_artifact m
                        where m.org_id = p_org_id and m.artifact_id = a.id)
     order by a.id
     limit v_limit
       for update skip locked) into v_ids;

  -- Capped: the number is a report, and rows kept for evidence only ever accumulate.
  select count(*)::integer into v_referenced
    from (
      select 1
        from public.artifact a
        left join public.retention_policy p on p.org_id = a.org_id and p.project_id = a.project_id
       where a.org_id = p_org_id
         and a.state in ('deleted', 'rejected')
         and a.created_at <= v_as_of - make_interval(days => coalesce(p.metadata_days, p_default_days))
         and (a.attempt_id is not null
           or exists (select 1 from public.raw_report r where r.org_id = p_org_id and r.artifact_id = a.id)
           or exists (select 1 from public.raw_report_reprocess r
                       where r.org_id = p_org_id and r.artifact_id = a.id)
           or exists (select 1 from public.authoring_intake i where i.org_id = p_org_id and i.artifact_id = a.id)
           or exists (select 1 from public.manual_result_artifact m
                       where m.org_id = p_org_id and m.artifact_id = a.id))
       limit 10000) kept;

  if not coalesce(p_dry_run, true) then
    delete from public.masking_event m where m.org_id = p_org_id and m.artifact_id = any (v_ids);
    delete from public.artifact a where a.org_id = p_org_id and a.id = any (v_ids);
  end if;

  insert into public.platform_sweep_audit (actor, action, removed, batch_limit, budget_exhausted)
  values ('evidgate_worker_sched', 'artifact.metadata_purge',
    case when coalesce(p_dry_run, true) then 0 else cardinality(v_ids) end, v_limit, cardinality(v_ids) >= v_limit);

  return query select cardinality(v_ids), v_referenced;
end
$$;

revoke all on function evidgate.purge_artifact_metadata(uuid, integer, timestamptz, integer, boolean) from public;
grant execute on function evidgate.purge_artifact_metadata(uuid, integer, timestamptz, integer, boolean)
  to evidgate_worker_sched;
