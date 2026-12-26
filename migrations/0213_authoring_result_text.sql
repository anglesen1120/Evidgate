-- 0213_authoring_result_text.sql
-- Why: a release summary and a first look at failed tests are written by a model from stored results. They are two
--   more actions of the generation pipeline, but their answer is text with citations, not drafts, so it gets its own
--   immutable row beside the generation.
-- What: the action and output kind checks of authoring_generation, its cache and the seed catalogue widen to
--   release_summary and failure_triage; such a generation is never accepted; public.authoring_result_text holds one
--   row per succeeded one, FORCE RLS, inserted while the generation runs and never updated by any role.

set local lock_timeout = '5s';

alter table public.authoring_generation
  drop constraint if exists authoring_generation_action_check;
alter table public.authoring_generation
  add constraint authoring_generation_action_check
  check (action in ('checklist', 'test_case', 'rebuild', 'translate', 'release_summary', 'failure_triage'));

alter table public.authoring_generation
  drop constraint if exists authoring_generation_output_kind_check;
alter table public.authoring_generation
  add constraint authoring_generation_output_kind_check
  check (output_kind in ('checklist', 'test_case', 'release_summary', 'failure_triage'));

-- A result text kind is both the action and the output kind of its run.
alter table public.authoring_generation
  drop constraint if exists authoring_generation_result_kind_check;
alter table public.authoring_generation
  add constraint authoring_generation_result_kind_check
  check (action = output_kind
    or (action not in ('release_summary', 'failure_triage')
      and output_kind not in ('release_summary', 'failure_triage')));

alter table public.authoring_generation
  drop constraint if exists authoring_generation_result_not_accepted_check;
alter table public.authoring_generation
  add constraint authoring_generation_result_not_accepted_check
  check (accepted_at is null or output_kind in ('checklist', 'test_case'));

alter table public.authoring_generation_cache
  drop constraint if exists authoring_generation_cache_action_check;
alter table public.authoring_generation_cache
  add constraint authoring_generation_cache_action_check
  check (action in ('checklist', 'test_case', 'rebuild', 'translate', 'release_summary', 'failure_triage'));

alter table public.role_prompt_template
  drop constraint if exists role_prompt_template_kind_check;
alter table public.role_prompt_template
  add constraint role_prompt_template_kind_check
  check (output_kind in ('checklist', 'test_case', 'release_summary', 'failure_triage'));

create table if not exists public.authoring_result_text (
  -- The generation the text answers.
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  output_kind text not null,
  -- The statements with the numbers of the facts each one cites.
  statements jsonb not null,
  -- The numbered facts the model was given, as sent: redacted and capped before this row is written.
  facts jsonb not null,
  created_at timestamptz not null default now(),
  constraint authoring_result_text_pkey primary key (id),
  constraint authoring_result_text_org_id_key unique (org_id, id),
  constraint authoring_result_text_generation_fk foreign key (org_id, project_id, id)
    references public.authoring_generation (org_id, project_id, id),
  constraint authoring_result_text_kind_check check (output_kind in ('release_summary', 'failure_triage')),
  constraint authoring_result_text_statements_check check (
    case when jsonb_typeof(statements) = 'array'
      then jsonb_array_length(statements) between 1 and 12 and octet_length(statements::text) <= 65536
      else false
    end),
  constraint authoring_result_text_facts_check check (
    jsonb_typeof(facts) = 'object' and octet_length(facts::text) <= 262144)
);

-- One guard for every role, the owner included.
create or replace function evidgate.authoring_result_text_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'authoring_result_text_immutable: only the owner erasure path deletes a text (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if tg_op = 'UPDATE' then
      raise exception 'authoring_result_text_immutable: a stored text never changes (UPDATE)'
        using errcode = '23514';
    end if;

    if not exists (
      select 1
        from public.authoring_generation g
       where g.org_id = new.org_id and g.project_id = new.project_id and g.id = new.id
         and g.output_kind = new.output_kind and g.state = 'running') then
      raise exception 'authoring_result_text_invalid: a text is stored while its run of that kind is running (INSERT)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.authoring_result_text_guard() from public;
grant execute on function evidgate.authoring_result_text_guard() to evidgate_app;

drop trigger if exists authoring_result_text_guard on public.authoring_result_text;
create trigger authoring_result_text_guard
  before insert or update or delete on public.authoring_result_text
  for each row execute function evidgate.authoring_result_text_guard();

alter table public.authoring_result_text enable row level security;
alter table public.authoring_result_text force row level security;

-- A connection scoped to one project (a project-scoped credential) sees that project only; an unset
-- project setting leaves the org as the sole boundary.
drop policy if exists authoring_result_text_app_tenant on public.authoring_result_text;
create policy authoring_result_text_app_tenant on public.authoring_result_text
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists authoring_result_text_owner_backfill on public.authoring_result_text;
create policy authoring_result_text_owner_backfill on public.authoring_result_text
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The text restates
-- customer test results: no operator or scheduler read.
revoke all on public.authoring_result_text from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.authoring_result_text to evidgate_app;
grant insert (id, org_id, project_id, output_kind, statements, facts) on public.authoring_result_text to evidgate_app;
