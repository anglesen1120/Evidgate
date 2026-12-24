-- 0191_authoring_script_stability.sql
-- Why: a script becomes active only on evidence of the runs that executed its approved revision, so a run pins that
--   revision when it is created, the outcome of each pinned run is kept once, and the script's state follows it.
-- What: public.script_run_pin (the approved hash a run executes, one row per run and script), public.script_run_pending
--   (pins whose run has no evidence yet, or has a newer evidence revision), public.generated_script_run (what one
--   evidence revision of a run showed about one script), a retire reason on public.generated_script with transition stamps written by its guard, column grants so
--   the app can move state along the guarded edges, and the sweep's one read across tenants.
--   Pin and evidence rows are born by INSERT only; only the owner's erasure path deletes one.
-- Foreign keys: composite and tenant-keyed, all NO ACTION: the run and the script (same project), the approved
--   revision (same script and hash), the pin and evidence revision of each evidence row, and the environment and case
--   revisions of a build.
-- Order: after 0186 (script_revision) and 0190.
-- Lock: three new tables; a unique index on public.script_revision (SHARE while it builds; one row per script); two
--   new nullable columns and one more nullable column on public.generated_script (no rewrite); the foreign keys take
--   SHARE ROW EXCLUSIVE on the referenced tables for the rest of the transaction; lock_timeout 5 s.
-- Rollback: drop the three tables, the definer, the added columns and index, and restore the guard of 0174.
set local lock_timeout = '5s';

create unique index if not exists script_revision_pin_key
  on public.script_revision (org_id, project_id, script_id, content_hash);

alter table public.generated_script
  add column if not exists activated_at timestamptz,
  add column if not exists retired_at timestamptz,
  add column if not exists retire_reason text;

alter table public.generated_script
  drop constraint if exists generated_script_retire_reason_check,
  add constraint generated_script_retire_reason_check check (
    retire_reason is null
    or (state = 'retired'
        and retire_reason in ('superseded', 'obsolete_case', 'replaced_by_new_generation', 'withdrawn')));

grant update (state, retire_reason) on public.generated_script to evidgate_app;

-- The 0174 guard with the two transition stamps: the app never writes them.
create or replace function evidgate.generated_script_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user = 'evidgate_owner' then
        return old;
      end if;
      raise exception 'generated_script_delete: only the owner erasure path deletes a script' using errcode = '23514';
    end if;
    if tg_op = 'INSERT' then
      if new.state <> 'draft' then
        raise exception 'generated_script_state: a script starts as draft' using errcode = '23514';
      end if;
      return new;
    end if;
    if (new.id, new.org_id, new.project_id, new.manual_test_case_id, new.manual_case_version_no,
        new.environment_name, new.environment_url_hash, new.content, new.content_hash, new.created_by, new.created_at)
       is distinct from
       (old.id, old.org_id, old.project_id, old.manual_test_case_id, old.manual_case_version_no,
        old.environment_name, old.environment_url_hash, old.content, old.content_hash, old.created_by, old.created_at)
    then
      raise exception 'generated_script_immutable: the script text and its identity do not change' using errcode = '23514';
    end if;
    if old.state = 'retired' then
      raise exception 'generated_script_state: a retired script does not change' using errcode = '23514';
    end if;
    if new.state <> old.state
       and not ((old.state = 'draft' and new.state = 'active')
                or (old.state = 'active' and new.state = 'flaky')
                or (old.state = 'flaky' and new.state in ('active', 'retired')))
    then
      raise exception 'generated_script_state: no transition from % to %', old.state, new.state using errcode = '23514';
    end if;
    if old.state = 'draft' and new.state = 'active' then
      -- The wall clock, not the transaction start: a result recorded after this instant was unknown to the activation.
      new.activated_at := clock_timestamp();
    end if;
    if new.state = 'retired' and old.state <> 'retired' then
      new.retired_at := now();
    end if;
    return new;
  end
  $$;

create table if not exists public.script_run_pin (
  id uuid not null default uuidv7(),
  org_id uuid not null,
  project_id uuid not null,
  run_id uuid not null,
  script_id uuid not null,
  content_hash text not null,
  created_at timestamptz not null default now(),
  constraint script_run_pin_pkey primary key (id),
  constraint script_run_pin_org_id_key unique (org_id, id),
  constraint script_run_pin_run_script_key unique (org_id, run_id, script_id),
  constraint script_run_pin_project_key unique (org_id, project_id, run_id, script_id),
  constraint script_run_pin_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint script_run_pin_run_fk foreign key (org_id, project_id, run_id)
    references public.run (org_id, project_id, id),
  constraint script_run_pin_revision_fk foreign key (org_id, project_id, script_id, content_hash)
    references public.script_revision (org_id, project_id, script_id, content_hash),
  constraint script_run_pin_content_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$')
);

create table if not exists public.script_run_pending (
  id uuid not null default uuidv7(),
  org_id uuid not null,
  project_id uuid not null,
  run_id uuid not null,
  script_id uuid not null,
  checked_at timestamptz not null default now(),
  constraint script_run_pending_pkey primary key (id),
  constraint script_run_pending_org_id_key unique (org_id, id),
  constraint script_run_pending_run_script_key unique (org_id, run_id, script_id),
  constraint script_run_pending_pin_fk foreign key (org_id, project_id, run_id, script_id)
    references public.script_run_pin (org_id, project_id, run_id, script_id)
);

create index if not exists script_run_pending_due_idx on public.script_run_pending (checked_at);
create index if not exists script_run_pending_script_idx on public.script_run_pending (org_id, script_id, checked_at);

create table if not exists public.generated_script_run (
  id uuid not null default uuidv7(),
  org_id uuid not null,
  project_id uuid not null,
  script_id uuid not null,
  run_id uuid not null,
  evidence_revision_id uuid not null,
  revision_no integer not null,
  outcome text not null,
  reason text,
  run_origin text not null,
  test_commit text,
  environment_revision_id uuid,
  components_hash text,
  case_revision_id uuid,
  attempt_no integer,
  finished_at timestamptz not null,
  created_at timestamptz not null default clock_timestamp(),
  -- A late evidence revision of a run adds a row; readers take the newest revision of each run.
  constraint generated_script_run_pkey primary key (id),
  constraint generated_script_run_org_id_key unique (org_id, id),
  constraint generated_script_run_evidence_key unique (org_id, script_id, run_id, evidence_revision_id),
  constraint generated_script_run_revision_no_key unique (org_id, script_id, run_id, revision_no),
  constraint generated_script_run_revision_fk foreign key (org_id, evidence_revision_id)
    references public.evidence_revision (org_id, id),
  constraint generated_script_run_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint generated_script_run_pin_fk foreign key (org_id, project_id, run_id, script_id)
    references public.script_run_pin (org_id, project_id, run_id, script_id),
  constraint generated_script_run_environment_fk foreign key (org_id, environment_revision_id)
    references public.environment_revision (org_id, id),
  constraint generated_script_run_case_revision_fk foreign key (org_id, case_revision_id)
    references public.test_revision (org_id, id),
  constraint generated_script_run_outcome_check check (outcome in ('green', 'retry_green', 'red', 'excluded')),
  constraint generated_script_run_reason_check check (
    (outcome = 'excluded') = (reason is not null)
    and (reason is null
         or reason in ('script_retired', 'origin_not_ci', 'fork_run', 'hash_mismatch', 'no_linked_case',
                       'case_not_run', 'build_incomplete', 'before_approval'))),
  constraint generated_script_run_origin_check check (run_origin in ('ci', 'local', 'unknown')),
  constraint generated_script_run_build_check check (
    outcome = 'excluded'
    or (run_origin = 'ci' and test_commit is not null and environment_revision_id is not null
        and components_hash is not null and case_revision_id is not null and attempt_no >= 1)),
  constraint generated_script_run_components_check check (
    components_hash is null or components_hash ~ '^sha256:[0-9a-f]{64}$')
);

create index if not exists generated_script_run_history_idx
  on public.generated_script_run (org_id, script_id, finished_at desc, run_id desc);
-- The counted history stops at a limit; excluded runs (every local one) must not be walked to reach it.
create index if not exists generated_script_run_counted_idx
  on public.generated_script_run (org_id, script_id, finished_at desc, run_id desc)
  where outcome <> 'excluded';

create or replace function evidgate.script_run_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception '% is append-only (%)', tg_table_name, tg_op using errcode = '23514';
  end
  $$;

revoke all on function evidgate.script_run_immutable() from public;

drop trigger if exists script_run_pin_immutable on public.script_run_pin;
create trigger script_run_pin_immutable before update or delete on public.script_run_pin
  for each row execute function evidgate.script_run_immutable();
drop trigger if exists generated_script_run_immutable on public.generated_script_run;
create trigger generated_script_run_immutable before update or delete on public.generated_script_run
  for each row execute function evidgate.script_run_immutable();

alter table public.script_run_pin enable row level security;
alter table public.script_run_pin force row level security;
alter table public.script_run_pending enable row level security;
alter table public.script_run_pending force row level security;
alter table public.generated_script_run enable row level security;
alter table public.generated_script_run force row level security;

drop policy if exists script_run_pin_app_tenant on public.script_run_pin;
create policy script_run_pin_app_tenant on public.script_run_pin
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());
drop policy if exists script_run_pin_owner_backfill on public.script_run_pin;
create policy script_run_pin_owner_backfill on public.script_run_pin
  for all to evidgate_owner
  using (true)
  with check (true);

drop policy if exists script_run_pending_app_tenant on public.script_run_pending;
create policy script_run_pending_app_tenant on public.script_run_pending
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());
drop policy if exists script_run_pending_owner_backfill on public.script_run_pending;
create policy script_run_pending_owner_backfill on public.script_run_pending
  for all to evidgate_owner
  using (true)
  with check (true);

drop policy if exists generated_script_run_app_tenant on public.generated_script_run;
create policy generated_script_run_app_tenant on public.generated_script_run
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());
drop policy if exists generated_script_run_owner_backfill on public.generated_script_run;
create policy generated_script_run_owner_backfill on public.generated_script_run
  for all to evidgate_owner
  using (true)
  with check (true);

revoke all on public.script_run_pin, public.script_run_pending, public.generated_script_run from public;
revoke all on public.script_run_pin, public.script_run_pending, public.generated_script_run
  from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert on public.script_run_pin, public.generated_script_run to evidgate_app;
grant select, insert, delete on public.script_run_pending to evidgate_app;
grant update (checked_at) on public.script_run_pending to evidgate_app;

-- The sweep's one read across tenants: the scripts behind the oldest pins not looked at since p_before. It answers ids
-- only, and reads at most p_limit pending rows.
create or replace function evidgate.script_stability_due(p_before timestamptz, p_limit integer)
  returns table (org_id uuid, project_id uuid, script_id uuid)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select d.org_id, d.project_id, d.script_id
      from (select p.org_id, p.project_id, p.script_id, p.checked_at
              from public.script_run_pending p
             where p.checked_at < p_before
             order by p.checked_at
             limit least(greatest(coalesce(p_limit, 500), 1), 5000)) d
     group by d.org_id, d.project_id, d.script_id
     order by min(d.checked_at)
  $$;

-- lint: audit-deferred platform-retention evidgate.script_stability_due
-- The due probe changes nothing.
revoke all on function evidgate.script_stability_due(timestamptz, integer) from public;
grant execute on function evidgate.script_stability_due(timestamptz, integer) to evidgate_worker_sched;
