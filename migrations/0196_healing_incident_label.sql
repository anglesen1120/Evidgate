-- 0196_healing_incident_label.sql
-- Why: a captured incident gets one explainable first label, and every label ever given stays on record
--   (docs/specs/triage-rules-v1.md). A label is a hypothesis, never ground truth.
-- What: public.incident_label, append only: one current row per incident (superseded_by null), one permitted change
--   (superseded_by null to a later row of the same incident, once), no delete, and a human label never superseded by a
--   rule or model label, for every role. Forced RLS; the app role selects, inserts and updates superseded_by only.
-- Lock: a new table; its foreign keys take brief locks on organization-scoped parents, lock_timeout 5 s stops a
--   deploy that queues behind a writer.
-- Idempotent: the table, indexes, functions, triggers and policies are re-creatable. Rollback: drop the table and the
--   two trigger functions.
set local lock_timeout = '5s';

create table if not exists public.incident_label (
  id uuid not null,
  org_id uuid not null,
  incident_id uuid not null,
  label text not null,
  label_source text not null,
  rule_id text,
  rule_version text,
  evidence_refs jsonb not null,
  reason text,
  created_by uuid,
  created_at timestamptz not null default clock_timestamp(),
  superseded_by uuid,
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint incident_label_pkey primary key (id),
  constraint incident_label_org_id_key unique (org_id, id),
  constraint incident_label_incident_fk foreign key (org_id, incident_id) references public.incident (org_id, id),
  -- Deferred: a new current row is inserted after the old one points at it, inside one transaction.
  constraint incident_label_superseded_by_fk foreign key (org_id, superseded_by)
    references public.incident_label (org_id, id) deferrable initially deferred,
  -- Rule and model rows have no author, and MATCH SIMPLE then leaves the key unenforced.
  constraint incident_label_created_by_fk foreign key (org_id, created_by)
    references public.membership (org_id, id),
  constraint incident_label_label_check
    check (label in ('product_defect', 'test_drift', 'environment', 'data_issue', 'unknown')),
  constraint incident_label_source_check check (label_source in ('rule', 'model', 'human')),
  constraint incident_label_rule_check check (
    (label_source = 'rule') = (rule_id is not null) and (label_source = 'rule') = (rule_version is not null)),
  constraint incident_label_rule_id_check check (rule_id ~ '^[a-z0-9_]{1,64}$'),
  constraint incident_label_rule_version_check check (rule_version ~ '^[a-z0-9]{1,16}$'),
  constraint incident_label_author_check check ((label_source = 'human') = (created_by is not null)),
  constraint incident_label_reason_check
    check (char_length(reason) <= 500 and (label_source <> 'rule' or reason is null)),
  -- Typed pointers only: at most 8 objects of exactly a known type, whose id is a row uuid or a versioned rule id,
  -- so no error or locator text fits.
  constraint incident_label_evidence_check check (
    case when jsonb_typeof(evidence_refs) = 'array' then
      jsonb_array_length(evidence_refs) <= 8
      -- Strict paths: lax mode would unwrap a nested array and accept it.
      and jsonb_array_length(jsonb_path_query_array(evidence_refs,
            'strict $[*] ? (@.type() == "object" && ('
            '((@.type == "incident_context" || @.type == "attempt" || @.type == "artifact")'
            ' && @.id like_regex "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")'
            ' || (@.type == "rule" && @.id like_regex "^tr[0-9]{1,4}/[a-z0-9_]{1,64}$")))'))
          = jsonb_array_length(evidence_refs)
      and not jsonb_path_exists(evidence_refs,
            'strict $[*] ? (@.type() == "object").keyvalue() ? (@.key != "type" && @.key != "id")')
    else false end),
  constraint incident_label_version_check check (version >= 1)
);

create unique index if not exists incident_label_current
  on public.incident_label (org_id, incident_id) where superseded_by is null;
create index if not exists incident_label_org_created on public.incident_label (org_id, created_at);
create index if not exists incident_label_created_by on public.incident_label (org_id, created_by)
  where created_by is not null;

create or replace function public.incident_label_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if tg_op = 'INSERT' then
    if new.superseded_by is not null then
      raise exception 'incident label must be inserted current'
        using errcode = '23514', constraint = 'incident_label_inserted_current';
    end if;
    return new;
  end if;

  if tg_op = 'UPDATE'
     and old.superseded_by is null and new.superseded_by is not null and new.superseded_by <> old.id
     and (to_jsonb(new) - 'superseded_by' - 'updated_at' - 'version')
       = (to_jsonb(old) - 'superseded_by' - 'updated_at' - 'version') then
    return new;
  end if;

  raise exception 'incident_label is append only: % is refused', tg_op
    using errcode = '23514', constraint = 'incident_label_append_only';
end
$$;

revoke all on function public.incident_label_guard() from public;
drop trigger if exists incident_label_guard on public.incident_label;
create trigger incident_label_guard before insert or update or delete on public.incident_label
  for each row execute function public.incident_label_guard();
drop trigger if exists incident_label_set_updated_at_and_version on public.incident_label;
create trigger incident_label_set_updated_at_and_version before update on public.incident_label
  for each row execute function public.set_updated_at_and_version();

-- At commit the superseding row exists, so its incident and source can be read. It must be a later row of the same
-- incident (which also rules out a cycle), and only a human label may replace a human label.
create or replace function public.incident_label_supersede_guard() returns trigger
  language plpgsql
  set search_path = ''
as $$
begin
  if not exists (
    select 1
      from public.incident_label n
     where n.org_id = new.org_id and n.id = new.superseded_by and n.incident_id = new.incident_id
       and n.created_at > new.created_at
       and (new.label_source <> 'human' or n.label_source = 'human')
  ) then
    raise exception 'incident label cannot be superseded by that row' using
      errcode = '23514', constraint = 'incident_label_supersede_guard';
  end if;
  return null;
end
$$;

revoke all on function public.incident_label_supersede_guard() from public;
drop trigger if exists incident_label_supersede_guard on public.incident_label;
create constraint trigger incident_label_supersede_guard after update of superseded_by on public.incident_label
  deferrable initially deferred
  for each row execute function public.incident_label_supersede_guard();

alter table public.incident_label enable row level security;
alter table public.incident_label force row level security;
drop policy if exists incident_label_app_tenant on public.incident_label;
create policy incident_label_app_tenant on public.incident_label for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists incident_label_owner_backfill on public.incident_label;
create policy incident_label_owner_backfill on public.incident_label for all to evidgate_owner
  using (true) with check (true);

revoke all on public.incident_label
  from public, evidgate_app, evidgate_worker, evidgate_worker_sched, evidgate_platform_operator, evidgate_operator;
grant select, insert on public.incident_label to evidgate_app;
grant update (superseded_by) on public.incident_label to evidgate_app;
