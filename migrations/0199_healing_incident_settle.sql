-- 0199_healing_incident_settle.sql
-- Closing an incident's context after the run's late window, and the indexes earlier similar incidents are read by.
-- content_hash keeps covering what the capture wrote; a file linked at settle time is not part of it.
-- Lock: ACCESS EXCLUSIVE on incident from the first alter table to the commit, so readers and writers wait while the
--   check scans the table once and the indexes build. lock_timeout 5 s bounds the wait for the lock, not the hold.
-- Every existing row is 'pending' (nothing settled an incident before this file), so the check holds for them.
-- Idempotent. Rollback: drop the definer, indexes, constraint and column, and restore the guard of 0192.
set local lock_timeout = '5s';

alter table public.incident add column if not exists context_settled_at timestamptz;

-- A state other than 'pending' exists only together with the time it was settled.
alter table public.incident drop constraint if exists incident_context_settled_check;
alter table public.incident add constraint incident_context_settled_check
  check ((context_state = 'pending') = (context_settled_at is null));

comment on column public.incident.content_hash is
  'Hash of what the capture wrote. A file linked when the context is settled is not covered.';
comment on column public.incident.context_settled_at is
  'When the context was closed after the late window; written once, together with context_state.';

-- Capture writes the context once. After it, one settle may link files that became ready and drop their reasons.
create or replace function public.incident_context_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
declare
  settling boolean;
  old_codes text[];
  new_codes text[];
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

  -- A file's reason may become its final one; no other reason appears or disappears.
  if exists (select 1 from unnest(new_codes) c
              where c <> all (old_codes)
                and c !~ '^(trace|dom|a11y)_(late|pending|rejected|deleted|other_attempt|absent)$') then
    raise exception 'incident context gains no new missing reason'
      using errcode = '23514', constraint = 'incident_context_missing_new';
  end if;
  if cardinality(new_codes) > cardinality(old_codes)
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

grant update (context_settled_at) on public.incident to evidgate_app;

create index if not exists incident_context_unsettled
  on public.incident (org_id, run_id) where context_state = 'pending';

-- Earlier incidents with the same break, and with the same failure class, newest first.
create index if not exists incident_project_fingerprint_recent
  on public.incident (org_id, project_id, fingerprint, fingerprint_version, created_at desc, id desc)
  where fingerprint is not null;
drop index if exists public.incident_project_fingerprint;
create index if not exists incident_project_error_class
  on public.incident (org_id, project_id, error_class, created_at desc, id desc)
  where content_hash is not null;

-- The sweep's one read across tenants: organisation ids after the last one seen, nothing else. Whether a run's late
-- window is closed is judged per organisation, by the one predicate the run module owns.
create or replace function evidgate.incident_context_settle_due(p_after uuid, p_limit integer)
  returns table (org_id uuid)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select distinct i.org_id
      from public.incident i
     where i.context_state = 'pending'
       and (p_after is null or i.org_id > p_after)
     order by i.org_id
     limit least(greatest(coalesce(p_limit, 500), 1), 5000)
  $$;

-- lint: audit-deferred platform-retention evidgate.incident_context_settle_due
-- The due probe changes nothing.
revoke all on function evidgate.incident_context_settle_due(uuid, integer) from public;
grant execute on function evidgate.incident_context_settle_due(uuid, integer) to evidgate_worker_sched;
