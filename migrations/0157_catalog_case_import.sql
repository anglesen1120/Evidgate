-- 0157_catalog_case_import.sql
-- Why: a result whose test carries no case identity must still be traceable to one test across runs, without ever
--   being attached to a case by guessing a name. A person binds it, or decides it stands for none.
-- What: public.case_import_identity (one row per project, producer, suite and name; pending, bound or dismissed),
--   its pending-list index, one-case-one-key index, transition guard, FORCE RLS and grants.
-- Lock: one new table; lock_timeout 5 s stops a deploy that queues behind a writer instead of blocking.
-- Purge order for the owner erasure path: case_import_identity rows before run, test_case and project.
--   Every key here is immediate.
set local lock_timeout = '5s';

create table if not exists public.case_import_identity (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  producer_id text not null,
  -- The suite and the name are text from an untrusted report; name_hash covers producer, suite and name.
  suite_key text not null,
  name_hash text not null,
  display_name text not null,
  case_id uuid,
  proposed_case_id uuid,
  state text not null default 'unmapped',
  first_seen_run_id uuid,
  -- The deciding user's id; null for a service principal.
  resolved_by uuid,
  resolved_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint case_import_identity_pkey primary key (id),
  constraint case_import_identity_org_id_key unique (org_id, id),
  constraint case_import_identity_key unique (org_id, project_id, producer_id, suite_key, name_hash),
  constraint case_import_identity_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint case_import_identity_case_fk foreign key (org_id, case_id)
    references public.test_case (org_id, id),
  constraint case_import_identity_proposed_fk foreign key (org_id, proposed_case_id)
    references public.test_case (org_id, id),
  constraint case_import_identity_run_fk foreign key (org_id, first_seen_run_id)
    references public.run (org_id, id),
  constraint case_import_identity_producer_check check (producer_id ~ '^[a-z][a-z0-9-]{0,63}$'),
  constraint case_import_identity_suite_check check (char_length(suite_key) <= 512),
  constraint case_import_identity_hash_check check (name_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint case_import_identity_name_check check (char_length(display_name) between 1 and 512),
  constraint case_import_identity_state_check check (state in ('unmapped', 'mapped', 'conflicted')),
  -- A mapped row is a decision: bound to a case, or (case_id null) dismissed.
  constraint case_import_identity_decision_check check (
    (state = 'mapped') = (resolved_at is not null)
    and (case_id is null or state = 'mapped')
    and (resolved_by is null or state = 'mapped')
    and (proposed_case_id is null or state = 'unmapped'))
);

-- One case stands for one imported key in a project.
create unique index if not exists case_import_identity_case_key
  on public.case_import_identity (org_id, project_id, case_id)
  where case_id is not null;

-- The pending list in (created_at, id) order, and the pending count behind the per-project bound.
create index if not exists case_import_pending_idx
  on public.case_import_identity (org_id, project_id, state, created_at, id);

-- The key and the reported text never change; a bound row is final, a conflict ends only in a decision, and the
-- referenced cases belong to the row's project (test_case has no three-column key to reference).
create or replace function evidgate.case_import_identity_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.state <> 'unmapped' then
        raise exception 'case_import_transition: an identity is created unmapped' using errcode = '23514';
      end if;
    else
      if (new.id, new.org_id, new.project_id, new.producer_id, new.suite_key, new.name_hash, new.display_name,
          new.first_seen_run_id, new.created_at)
         is distinct from
         (old.id, old.org_id, old.project_id, old.producer_id, old.suite_key, old.name_hash, old.display_name,
          old.first_seen_run_id, old.created_at) then
        raise exception 'case_import_immutable: the imported key never changes' using errcode = '23514';
      end if;
      if (old.state = 'mapped' and (new.state <> 'mapped' or (old.case_id is not null and new.case_id is distinct from old.case_id)))
         or (old.state = 'conflicted' and new.state = 'unmapped') then
        raise exception 'case_import_transition: a decision is never undone' using errcode = '23514';
      end if;
    end if;

    if exists (select 1 from public.test_case c
                where c.org_id = new.org_id and c.id in (new.case_id, new.proposed_case_id)
                  and c.project_id <> new.project_id) then
      raise exception 'cross_project_reference: the test case belongs to another project' using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.case_import_identity_guard() from public;
grant execute on function evidgate.case_import_identity_guard() to evidgate_app;

drop trigger if exists case_import_identity_guard on public.case_import_identity;
create trigger case_import_identity_guard
  before insert or update on public.case_import_identity
  for each row execute function evidgate.case_import_identity_guard();

drop trigger if exists case_import_identity_set_updated_at_and_version on public.case_import_identity;
create trigger case_import_identity_set_updated_at_and_version
  before update on public.case_import_identity
  for each row execute function public.set_updated_at_and_version();

-- Row level security: ENABLE + FORCE, the tenant policy for the app role and the owner policy the erasure path needs.
alter table public.case_import_identity enable row level security;
alter table public.case_import_identity force row level security;

drop policy if exists case_import_identity_tenant on public.case_import_identity;
create policy case_import_identity_tenant on public.case_import_identity
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists case_import_identity_owner_backfill on public.case_import_identity;
create policy case_import_identity_owner_backfill on public.case_import_identity
  for all to evidgate_owner using (true) with check (true);

-- Grants: the default privileges give the app role full DML, so the revoke comes first. The operator role gets
-- nothing: the reported names may carry personal data.
revoke update, delete on public.case_import_identity from evidgate_app;
grant select, insert on public.case_import_identity to evidgate_app;
grant update (state, case_id, proposed_case_id, resolved_by, resolved_at)
  on public.case_import_identity to evidgate_app;
revoke all on public.case_import_identity from evidgate_operator;
revoke all on public.case_import_identity from evidgate_worker_sched;
