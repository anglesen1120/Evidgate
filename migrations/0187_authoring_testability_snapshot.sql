-- 0187_authoring_testability_snapshot.sql
-- Why: a project's testability score is a number the server measured when a script was registered, so a read never
--   computes one and a client never derives one; the measurement is kept so the read is one indexed lookup.
-- What: public.project_testability_snapshot, one row per measurement: the score (null when nothing could be
--   measured, with the reason), the formula version, the evidence counts and the instant of the measurement. A tenant
--   table under FORCE row level security. A snapshot is born by INSERT only: the app role reads and inserts, nothing
--   updates a row, and only the owner's erasure path deletes one.
--   Also one index on public.generated_script, (org, project, case, case version, created_at desc, id desc): the
--   measurement takes the newest script of each approved case with one probe per case. The existing keyset index
--   orders a project's scripts by creation time alone, so it can only answer "newest of the project"; finding a
--   case's newest script through it reads every script of the project and sorts them by case.
-- Foreign keys: composite and tenant-keyed, NO ACTION: the project.
-- Order: after 0186.
-- Lock: one new table; the foreign key takes SHARE ROW EXCLUSIVE on project for the rest of the transaction (writes
--   wait, reads continue); the new index takes SHARE on generated_script while it builds (writes wait, reads
--   continue; the table holds one row per generation); lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: drop the table, the function this file creates and the generated_script index.
set local lock_timeout = '5s';

create table if not exists public.project_testability_snapshot (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  score integer,
  formula_version integer not null,
  evidence_counts jsonb not null,
  unavailable_reason text,
  measured_at timestamptz not null default clock_timestamp(),
  constraint project_testability_snapshot_pkey primary key (id),
  constraint project_testability_snapshot_org_id_key unique (org_id, id),
  constraint project_testability_snapshot_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint project_testability_snapshot_score_check check (score is null or score between 0 and 100),
  constraint project_testability_snapshot_formula_version_check check (formula_version >= 1),
  constraint project_testability_snapshot_evidence_counts_check check (jsonb_typeof(evidence_counts) = 'object'),
  constraint project_testability_snapshot_unavailable_reason_check check (
    unavailable_reason is null or unavailable_reason in ('no_evidence')),
  -- A measurement either has a score or says why it has none.
  constraint project_testability_snapshot_score_reason_check check ((score is null) = (unavailable_reason is not null))
);

-- The newest measurement of one project.
create index if not exists project_testability_snapshot_newest_idx
  on public.project_testability_snapshot (org_id, project_id, measured_at desc, id desc);

create index if not exists generated_script_case_newest_idx
  on public.generated_script (org_id, project_id, manual_test_case_id, manual_case_version_no, created_at desc, id desc);

-- A snapshot is a record of one measurement: no role updates one, and only the owner's erasure path deletes one.
create or replace function evidgate.project_testability_snapshot_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception 'project_testability_snapshot is append-only (%)', tg_op using errcode = '23514';
  end
  $$;

revoke all on function evidgate.project_testability_snapshot_immutable() from public;

drop trigger if exists project_testability_snapshot_immutable on public.project_testability_snapshot;
create trigger project_testability_snapshot_immutable before update or delete on public.project_testability_snapshot
  for each row execute function evidgate.project_testability_snapshot_immutable();

alter table public.project_testability_snapshot enable row level security;
alter table public.project_testability_snapshot force row level security;

drop policy if exists project_testability_snapshot_app_tenant on public.project_testability_snapshot;
create policy project_testability_snapshot_app_tenant on public.project_testability_snapshot
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists project_testability_snapshot_owner_backfill on public.project_testability_snapshot;
create policy project_testability_snapshot_owner_backfill on public.project_testability_snapshot
  for all to evidgate_owner
  using (true)
  with check (true);

revoke all on public.project_testability_snapshot from public;
revoke all on public.project_testability_snapshot from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, insert on public.project_testability_snapshot to evidgate_app;
