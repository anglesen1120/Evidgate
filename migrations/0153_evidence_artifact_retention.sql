-- 0153_evidence_artifact_retention.sql
-- Why: nothing ever removed an artifact's object or row. The retention job and the orphan sweeper need one column for
--   the two-sighting rule, partial indexes for their reads, and two narrow owner functions: the app role holds no
--   DELETE on artifact and the sweep role sees no tenant row.
-- What: artifact.object_absent_at (first sweep that found a ready row's object missing), indexes for the due, pending,
--   listing and open-task reads, evidgate.artifact_sweep_org_ids (which tenants to visit) and evidgate.purge_artifact_metadata
--   (remove expired metadata rows, children first; a row another record still names stays and is counted).
-- Order: after 0149; 0150-0152 belong to other work and the migrator refuses a gap, so they land first.
-- Lock: one nullable column, five indexes on artifact and one on task; lock_timeout 5 s stops a deploy that queues
--   behind a writer.
-- Rollback: drop the two functions, the six indexes and the column.
set local lock_timeout = '5s';

alter table public.artifact add column if not exists object_absent_at timestamptz;
grant update (object_absent_at) on public.artifact to evidgate_app;

create index if not exists artifact_ready_created_idx
  on public.artifact (org_id, created_at)
  where state = 'ready';

-- The listing answers keys in byte order, so the range read over ready rows compares under "C".
create index if not exists artifact_ready_key_idx
  on public.artifact (org_id, (object_key collate "C"))
  where state = 'ready';

create index if not exists artifact_pending_delete_idx
  on public.artifact (org_id, id)
  where state = 'pending_delete';

create index if not exists artifact_stale_upload_idx
  on public.artifact (org_id, created_at)
  where state in ('pending_upload', 'uploaded');

create index if not exists artifact_metadata_purge_idx
  on public.artifact (org_id, created_at)
  where state in ('deleted', 'rejected') and attempt_id is null;

-- The due read asks each batch whether any task still needs an artifact; done rows of every tenant stay in the table.
create index if not exists task_open_org_idx
  on public.task (org_id)
  where state <> 'done';

-- Ids only: the caller opens each tenant's own scope before it reads anything of that tenant.
create or replace function evidgate.artifact_sweep_org_ids(p_after uuid, p_limit integer)
returns setof uuid
language plpgsql
security definer
set search_path = ''
as $$
declare
  v_limit integer := least(greatest(coalesce(p_limit, 100), 1), 1000);
  v_ids uuid[];
begin
  -- A skip scan: one index probe per tenant instead of a read of every artifact row.
  with recursive tenants as (
    select (select a.org_id from public.artifact a
             where a.org_id > coalesce(p_after, '00000000-0000-0000-0000-000000000000'::uuid)
             order by a.org_id limit 1) as org_id
    union all
    select (select a.org_id from public.artifact a
             where a.org_id > t.org_id order by a.org_id limit 1)
      from tenants t
     where t.org_id is not null
  )
  select array(select t.org_id from tenants t where t.org_id is not null limit v_limit) into v_ids;

  insert into public.platform_sweep_audit (actor, action, removed, batch_limit, budget_exhausted)
  values ('evidgate_worker_sched', 'artifact.sweep_tenants', cardinality(v_ids), v_limit, cardinality(v_ids) >= v_limit);

  return query select unnest(v_ids);
end
$$;

revoke all on function evidgate.artifact_sweep_org_ids(uuid, integer) from public;
grant execute on function evidgate.artifact_sweep_org_ids(uuid, integer) to evidgate_worker_sched;

-- One tenant's deleted or rejected rows past the project's metadata window. A row frozen into an evidence revision
-- (attempt_id) or named by a raw report, a reprocess or an authoring intake stays. Every predicate names p_org_id:
-- the owner policies are open, so the filter here is the tenant boundary.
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
           or exists (select 1 from public.authoring_intake i where i.org_id = p_org_id and i.artifact_id = a.id))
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
