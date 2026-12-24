-- 0194_healing_incident_fingerprint.sql
-- Why: the same break must be recognisable across runs, so each captured incident keeps a versioned hash of its
--   masked, stored context (docs/specs/incident-fingerprint-v1.md).
-- What: nullable fingerprint and fingerprint_version on public.incident; CHECKs (hash shape, version shape, no value
--   without a version, no version without a captured context); a trigger that refuses them on insert and refuses any
--   change once a version is written, for every role; a column-scoped UPDATE grant for the app role; the lookup index
--   and the partial index of incidents still to fill; a definer that names the organisations with such incidents.
--   A null fingerprint beside a version means nothing identifies the break.
-- Lock: ADD COLUMN without a default is a catalogue change; both CHECK scans and index builds read incident under
--   locks that stop readers and writers until commit, lock_timeout 5 s stops a deploy that queues behind a writer.
-- Idempotent: columns, indexes, trigger and function are re-creatable; constraints are dropped and re-added.
--   Rollback: drop the function, trigger, indexes, constraints and columns this file adds.
set local lock_timeout = '5s';

alter table public.incident
  add column if not exists fingerprint text,
  add column if not exists fingerprint_version text;

alter table public.incident
  drop constraint if exists incident_fingerprint_check,
  drop constraint if exists incident_fingerprint_version_check,
  drop constraint if exists incident_fingerprint_group_check;

alter table public.incident
  add constraint incident_fingerprint_check check (fingerprint ~ '^sha256:[0-9a-f]{64}$'),
  add constraint incident_fingerprint_version_check check (fingerprint_version ~ '^fp[1-9][0-9]{0,2}$'),
  add constraint incident_fingerprint_group_check check (
    (fingerprint is null or fingerprint_version is not null)
    and (fingerprint_version is null or content_hash is not null));

create index if not exists incident_project_fingerprint
  on public.incident (org_id, project_id, fingerprint) where fingerprint is not null;
create index if not exists incident_fingerprint_due
  on public.incident (org_id, id) where content_hash is not null and fingerprint_version is null;

create or replace function public.incident_fingerprint_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if tg_op = 'INSERT' then
    if new.fingerprint is not null or new.fingerprint_version is not null then
      raise exception 'incident fingerprint cannot be inserted' using errcode = '23514';
    end if;
    return new;
  end if;

  if old.fingerprint_version is not null
     and (new.fingerprint, new.fingerprint_version) is distinct from (old.fingerprint, old.fingerprint_version) then
    raise exception 'incident fingerprint is written once' using errcode = '23514';
  end if;
  return new;
end
$$;

revoke all on function public.incident_fingerprint_guard() from public;
drop trigger if exists incident_fingerprint_guard on public.incident;
create trigger incident_fingerprint_guard before insert or update on public.incident
  for each row execute function public.incident_fingerprint_guard();

grant update (fingerprint, fingerprint_version) on public.incident to evidgate_app;

-- The sweep's one read across tenants: it answers organisation ids only.
create or replace function evidgate.incident_fingerprint_due(p_limit integer)
  returns table (org_id uuid)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select distinct i.org_id
      from public.incident i
     where i.content_hash is not null
       and i.fingerprint_version is null
     order by i.org_id
     limit least(greatest(coalesce(p_limit, 500), 1), 5000)
  $$;

-- lint: audit-deferred platform-retention evidgate.incident_fingerprint_due
-- The due probe changes nothing.
revoke all on function evidgate.incident_fingerprint_due(integer) from public;
grant execute on function evidgate.incident_fingerprint_due(integer) to evidgate_worker_sched;
