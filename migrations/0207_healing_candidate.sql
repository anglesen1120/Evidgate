-- 0207_healing_candidate.sql
-- Why: a test that failed because an element moved gets at most three proposed replacement locators, kept as evidence
--   with the base script revision and the incident context they were made from. Nothing is applied or run.
-- What: public.healing_candidate (born `proposed`; a trigger allows only the 00 8.7 jumps and freezes every column the
--   candidate hash covers; no delete), public.incident.context_captured_at (stamped by a trigger when the context is
--   written, so a label older than the context can be refused), the two owed foreign keys of public.healing_llm_call,
--   run-less `patch` artifacts, and evidgate.purge_artifact_metadata keeping a patch row a candidate points at.
-- Lock: one new table; unique indexes on public.incident and public.script_revision (SHARE while they build); one
--   nullable column on public.incident; a CHECK swap on public.artifact added NOT VALID then validated; the foreign
--   keys take SHARE ROW EXCLUSIVE on the referenced tables; lock_timeout 5 s.
-- Rollback: drop the table, the two healing_llm_call keys, the two indexes, the column and its trigger, and restore
--   artifact_run_scope_check and purge_artifact_metadata from 0179.
set local lock_timeout = '5s';

create unique index if not exists incident_candidate_key on public.incident (org_id, project_id, id);
create unique index if not exists script_revision_candidate_key on public.script_revision (org_id, project_id, id);

alter table public.incident add column if not exists context_captured_at timestamptz;

create or replace function public.incident_context_captured() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if tg_op = 'INSERT' then
    new.context_captured_at := null;
  elsif old.content_hash is null and new.content_hash is not null then
    new.context_captured_at := clock_timestamp();
  else
    new.context_captured_at := old.context_captured_at;
  end if;
  return new;
end
$$;

revoke all on function public.incident_context_captured() from public;
drop trigger if exists incident_context_captured on public.incident;
create trigger incident_context_captured before insert or update on public.incident
  for each row execute function public.incident_context_captured();

create table if not exists public.healing_candidate (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  incident_id uuid not null,
  state text not null default 'proposed',
  strategy text not null,
  candidate_hash text not null,
  base_script_revision uuid not null,
  base_content_hash text not null,
  context_hash text not null,
  rule_version text not null,
  step_no integer not null,
  old_locator jsonb not null,
  new_locator jsonb not null,
  patch_artifact_id uuid not null,
  uniqueness text not null,
  confidence numeric(4, 3) not null,
  retrieval_refs jsonb not null default '[]'::jsonb,
  requested_by uuid,
  edited_by uuid,
  model_version text,
  prompt_version text,
  expires_at timestamptz not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint healing_candidate_pkey primary key (id),
  constraint healing_candidate_org_id_key unique (org_id, id),
  constraint healing_candidate_hash_key unique (org_id, incident_id, candidate_hash),
  constraint healing_candidate_project_fk foreign key (org_id, project_id) references public.project (org_id, id),
  constraint healing_candidate_incident_fk foreign key (org_id, project_id, incident_id)
    references public.incident (org_id, project_id, id),
  constraint healing_candidate_base_revision_fk foreign key (org_id, project_id, base_script_revision)
    references public.script_revision (org_id, project_id, id),
  constraint healing_candidate_patch_artifact_fk foreign key (org_id, project_id, patch_artifact_id)
    references public.artifact (org_id, project_id, id),
  constraint healing_candidate_requested_by_fk foreign key (org_id, requested_by)
    references public.membership (org_id, id),
  constraint healing_candidate_edited_by_fk foreign key (org_id, edited_by)
    references public.membership (org_id, id),
  constraint healing_candidate_state_check check (state in
    ('proposed', 'validated', 'approved', 'applied', 'rejected', 'insufficient_evidence', 'expired', 'revoked')),
  constraint healing_candidate_strategy_check check (strategy in ('role', 'label', 'testid', 'text')),
  constraint healing_candidate_hash_check check (candidate_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint healing_candidate_base_hash_check check (base_content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint healing_candidate_context_hash_check check (context_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint healing_candidate_rule_version_check check (rule_version ~ '^[a-z0-9-]{1,32}$'),
  constraint healing_candidate_step_check check (step_no between 1 and 200),
  -- The closed shape is contracts/healing/healing-patch.v1.json; the column only bounds it.
  constraint healing_candidate_locator_check check (
    jsonb_typeof(old_locator) = 'object' and jsonb_typeof(new_locator) = 'object'
    and pg_column_size(old_locator) <= 4096 and pg_column_size(new_locator) <= 4096),
  constraint healing_candidate_uniqueness_check check (uniqueness in ('proven', 'not_proven')),
  constraint healing_candidate_confidence_check check (confidence between 0 and 1),
  constraint healing_candidate_retrieval_check check (
    jsonb_typeof(retrieval_refs) = 'array' and jsonb_array_length(retrieval_refs) <= 20),
  constraint healing_candidate_version_check check (version >= 1)
);

create index if not exists healing_candidate_project_list
  on public.healing_candidate (org_id, project_id, created_at desc, id);
create index if not exists healing_candidate_project_state
  on public.healing_candidate (org_id, project_id, state, created_at desc, id);
create index if not exists healing_candidate_incident on public.healing_candidate (org_id, incident_id, state);
create index if not exists healing_candidate_expiry
  on public.healing_candidate (org_id, expires_at) where state in ('proposed', 'validated');
create index if not exists healing_candidate_patch_artifact
  on public.healing_candidate (org_id, patch_artifact_id);

create or replace function public.healing_candidate_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if tg_op = 'INSERT' then
    if new.state <> 'proposed' or new.version <> 1 then
      raise exception 'a healing candidate starts proposed at version 1' using errcode = '23514';
    end if;
    return new;
  end if;

  if tg_op = 'DELETE' then
    raise exception 'healing_candidate rows are evidence: delete is refused' using errcode = '23514';
  end if;

  if (to_jsonb(new) - 'state' - 'updated_at' - 'version') is distinct from
     (to_jsonb(old) - 'state' - 'updated_at' - 'version') then
    raise exception 'healing candidate content is immutable: a change is a new candidate' using errcode = '23514';
  end if;

  if new.state is distinct from old.state and not (
    (old.state = 'proposed' and new.state in ('validated', 'rejected', 'insufficient_evidence', 'expired', 'revoked')) or
    (old.state = 'validated' and new.state in ('approved', 'rejected', 'expired', 'revoked')) or
    (old.state = 'approved' and new.state in ('applied', 'rejected', 'expired', 'revoked')) or
    (old.state = 'applied' and new.state = 'revoked')
  ) then
    raise exception 'healing candidate cannot move from % to %', old.state, new.state using errcode = '23514';
  end if;
  return new;
end
$$;

revoke all on function public.healing_candidate_guard() from public;
drop trigger if exists healing_candidate_guard on public.healing_candidate;
create trigger healing_candidate_guard before insert or update or delete on public.healing_candidate
  for each row execute function public.healing_candidate_guard();
drop trigger if exists healing_candidate_set_updated_at_and_version on public.healing_candidate;
create trigger healing_candidate_set_updated_at_and_version before update on public.healing_candidate
  for each row execute function public.set_updated_at_and_version();

alter table public.healing_candidate enable row level security;
alter table public.healing_candidate force row level security;
drop policy if exists healing_candidate_app_tenant on public.healing_candidate;
create policy healing_candidate_app_tenant on public.healing_candidate for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists healing_candidate_owner_backfill on public.healing_candidate;
create policy healing_candidate_owner_backfill on public.healing_candidate for all to evidgate_owner
  using (true) with check (true);

revoke all on public.healing_candidate
  from public, evidgate_app, evidgate_worker, evidgate_worker_sched, evidgate_platform_operator, evidgate_operator;
grant select, insert on public.healing_candidate to evidgate_app;
grant update (state, version, updated_at) on public.healing_candidate to evidgate_app;

alter table public.healing_llm_call
  drop constraint if exists healing_llm_call_incident_fk,
  drop constraint if exists healing_llm_call_candidate_fk;
alter table public.healing_llm_call
  add constraint healing_llm_call_incident_fk foreign key (org_id, incident_id)
    references public.incident (org_id, id) not valid,
  add constraint healing_llm_call_candidate_fk foreign key (org_id, candidate_id)
    references public.healing_candidate (org_id, id) not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_incident_fk;
alter table public.healing_llm_call validate constraint healing_llm_call_candidate_fk;

-- A healing patch is written by the server for a project, never for a run: a run-bound row would enter the run's
-- frozen evidence.
alter table public.artifact drop constraint if exists artifact_run_scope_check;
alter table public.artifact
  add constraint artifact_run_scope_check check (
    (run_id is null and execution_key is null and attempt_no is null and attempt_id is null
      and (kind in ('requirement_document', 'requirement_image', 'patch') or manual_run_case_id is not null))
    or (run_id is not null and execution_key is not null and attempt_no is not null and manual_run_case_id is null)
  ) not valid;
alter table public.artifact validate constraint artifact_run_scope_check;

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
       and not exists (select 1 from public.healing_candidate c
                        where c.org_id = p_org_id and c.patch_artifact_id = a.id)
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
                       where m.org_id = p_org_id and m.artifact_id = a.id)
           or exists (select 1 from public.healing_candidate c
                       where c.org_id = p_org_id and c.patch_artifact_id = a.id))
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

-- The incident context settle (0199) gains one reason: a run whose evidence freeze is refused for good settles its
-- incidents as partial without new links and adds 'freeze_refused'. Nothing else in the guard changes.
create or replace function public.incident_context_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
declare
  settling boolean;
  old_codes text[];
  new_codes text[];
  refused integer;
  file record;
begin
  if tg_op = 'INSERT' then
    if num_nonnulls(new.error_text, new.error_text_truncated, new.error_class, new.locator_strategy,
        new.old_locator, new.old_locator_name, new.locator_action, new.suite_revision_id,
        new.environment_revision_id, new.dom_artifact_id, new.a11y_artifact_id, new.trace_artifact_id,
        new.content_hash, new.redaction_report_hash, new.context_missing, new.context_settled_at) > 0 then
      raise exception 'incident context is written by the capture update, not by the insert'
        using errcode = '23514', constraint = 'incident_context_insert';
    end if;
    return new;
  end if;

  settling := old.context_settled_at is null and new.context_settled_at is not null;
  if old.context_settled_at is not null
     and (new.context_state, new.context_settled_at)
         is distinct from (old.context_state, old.context_settled_at) then
    raise exception 'incident context is settled once'
      using errcode = '23514', constraint = 'incident_context_settled_once';
  end if;
  if new.context_state is distinct from old.context_state and not settling then
    raise exception 'incident context state changes only with its settle time'
      using errcode = '23514', constraint = 'incident_context_settle_time';
  end if;

  if old.content_hash is null then
    -- Nothing was captured: the settle closes the incident as partial and writes no context.
    if settling and (new.context_state <> 'partial'
        or num_nonnulls(new.error_text, new.error_text_truncated, new.error_class, new.locator_strategy,
          new.old_locator, new.old_locator_name, new.locator_action, new.suite_revision_id,
          new.environment_revision_id, new.dom_artifact_id, new.a11y_artifact_id, new.trace_artifact_id,
          new.content_hash, new.redaction_report_hash, new.context_missing) > 0) then
      raise exception 'an uncaptured incident settles as partial without context'
        using errcode = '23514', constraint = 'incident_context_settle_uncaptured';
    end if;
    return new;
  end if;

  if (new.error_text, new.error_text_truncated, new.error_class, new.locator_strategy, new.old_locator,
      new.old_locator_name, new.locator_action, new.suite_revision_id, new.environment_revision_id,
      new.content_hash, new.redaction_report_hash)
     is distinct from
     (old.error_text, old.error_text_truncated, old.error_class, old.locator_strategy, old.old_locator,
      old.old_locator_name, old.locator_action, old.suite_revision_id, old.environment_revision_id,
      old.content_hash, old.redaction_report_hash)
     or (not settling
         and (new.dom_artifact_id, new.a11y_artifact_id, new.trace_artifact_id, new.context_missing)
             is distinct from
             (old.dom_artifact_id, old.a11y_artifact_id, old.trace_artifact_id, old.context_missing)) then
    raise exception 'incident context is immutable once its hash is set'
      using errcode = '23514', constraint = 'incident_context_immutable';
  end if;
  if not settling then
    return new;
  end if;

  old_codes := array(select jsonb_array_elements_text(old.context_missing));
  new_codes := array(select jsonb_array_elements_text(new.context_missing));
  for file in
    select * from (values
      ('trace', 'trace', old.trace_artifact_id, new.trace_artifact_id),
      ('dom', 'dom_snapshot', old.dom_artifact_id, new.dom_artifact_id),
      ('a11y', 'a11y_snapshot', old.a11y_artifact_id, new.a11y_artifact_id)
    ) as f(prefix, kind, was, becomes)
  loop
    if file.was is not null and file.becomes is distinct from file.was then
      raise exception 'a linked incident file is never changed or cleared'
        using errcode = '23514', constraint = 'incident_context_file_kept';
    end if;
    -- Only a bound file is safe to reference: the metadata purge never deletes one.
    if file.was is null and file.becomes is not null and not exists (
         select 1 from public.artifact a
          where a.org_id = new.org_id and a.id = file.becomes and a.project_id = new.project_id
            and a.run_id = new.run_id and a.execution_key = new.execution_key
            and a.attempt_id = new.attempt_id and a.kind = file.kind and a.state = 'ready') then
      raise exception 'incident context links only a ready % file of its attempt', file.prefix
        using errcode = '23514', constraint = 'incident_context_file_ready';
    end if;
    -- A linked file has no reason left; a file still lacking keeps exactly as many as the capture gave it.
    if (select count(*) from unnest(new_codes) c where starts_with(c, file.prefix || '_'))
       <> (case when file.becomes is null
                then (select count(*) from unnest(old_codes) o where starts_with(o, file.prefix || '_'))
                else 0 end) then
      raise exception 'incident context keeps a reason for every file it lacks'
        using errcode = '23514', constraint = 'incident_context_missing_kept';
    end if;
  end loop;

  -- A file's reason may become its final one. The one other reason that may appear is 'freeze_refused': once, and only
  -- when the settle links nothing and a file is still lacking.
  refused := cardinality(array_positions(new_codes, 'freeze_refused'));
  if refused > 0 and (refused > 1
      or num_nulls(new.trace_artifact_id, new.dom_artifact_id, new.a11y_artifact_id) = 0
      or (new.trace_artifact_id, new.dom_artifact_id, new.a11y_artifact_id)
         is distinct from (old.trace_artifact_id, old.dom_artifact_id, old.a11y_artifact_id)) then
    raise exception 'incident context gains no new missing reason'
      using errcode = '23514', constraint = 'incident_context_missing_new';
  end if;
  if exists (select 1 from unnest(new_codes) c
              where c <> all (old_codes)
                and c <> 'freeze_refused'
                and c !~ '^(trace|dom|a11y)_(late|pending|rejected|deleted|other_attempt|absent)$') then
    raise exception 'incident context gains no new missing reason'
      using errcode = '23514', constraint = 'incident_context_missing_new';
  end if;
  if cardinality(new_codes) > cardinality(old_codes) + refused
     or exists (select 1 from unnest(old_codes) o where o !~ '^(trace|dom|a11y)_' and o <> all (new_codes)) then
    raise exception 'incident context keeps a reason for every file it lacks'
      using errcode = '23514', constraint = 'incident_context_missing_kept';
  end if;
  if (new.context_state = 'complete') <> (cardinality(new_codes) = 0) then
    raise exception 'incident context is complete exactly when nothing is missing'
      using errcode = '23514', constraint = 'incident_context_complete';
  end if;
  return new;
end
$$;

revoke all on function public.incident_context_guard() from public;
