-- 0189_orchestration_job_spec.sql
-- Why: the document an agent executes for a run must stay what it was when the run was dispatched. It is validated
--   against contracts/schemas/jobspec.v1.json, canonicalised (RFC 8785) and hashed, then stored once per organization
--   and hash; no later change of a suite, environment or setting can alter what a claimed job runs.
-- What: public.job_spec, a tenant table under FORCE row level security. One row holds the canonical-hash key
--   (job_spec_hash), the document (spec) and the run it was written for. The app role reads and inserts only, so a row
--   never changes: UPDATE raises for every role and DELETE raises except for the owner's erasure path.
-- Foreign key: composite and tenant-keyed, NO ACTION, with its own index. A run with a stored document cannot be
--   deleted before that document, so the owner erasure path deletes job_spec rows first and the run after them.
-- Order: after 0185; 0186 to 0188 belong to other changes and the migrator refuses a gap in the numbering.
-- Lock: one new table; the foreign key takes SHARE ROW EXCLUSIVE on run for the rest of the transaction (writes wait,
--   reads continue); lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: stop the writer, then drop public.job_spec and evidgate.job_spec_immutable(); nothing else reads them.
set local lock_timeout = '5s';

create table if not exists public.job_spec (
  id uuid not null,
  org_id uuid not null,
  run_id uuid not null,
  job_spec_hash text not null,
  spec jsonb not null,
  created_at timestamptz not null default now(),
  constraint job_spec_pkey primary key (id),
  constraint job_spec_org_id_key unique (org_id, id),
  -- One row per content in an organization: the same document written again finds this row.
  constraint job_spec_hash_key unique (org_id, job_spec_hash),
  constraint job_spec_run_fk foreign key (org_id, run_id)
    references public.run (org_id, id),
  constraint job_spec_hash_check check (job_spec_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint job_spec_spec_check check (jsonb_typeof(spec) = 'object'),
  -- The schema caps the canonical text at 65536 bytes; jsonb prints a space after every ":" and ",", so the stored
  -- text may be larger than the canonical one and this bound leaves room for that.
  constraint job_spec_size_check check (octet_length(spec::text) <= 131072)
);

-- The composite key above is left-prefixed by org_id only; this index serves the run join and the foreign key check.
create index if not exists job_spec_run_idx on public.job_spec (org_id, run_id);

-- A stored document is the record of what was dispatched: UPDATE raises for every role, DELETE raises except for the
-- owner's erasure path.
create or replace function evidgate.job_spec_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception 'job_spec_immutable: a job spec is append-only (UPDATE)'
        using errcode = '23514';
    elsif current_user <> 'evidgate_owner' then
      raise exception 'job_spec_immutable: only the owner erasure path deletes a job spec (DELETE)'
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.job_spec_immutable() from public;
grant execute on function evidgate.job_spec_immutable() to evidgate_app;

drop trigger if exists job_spec_immutable on public.job_spec;
create trigger job_spec_immutable
  before update or delete on public.job_spec
  for each row execute function evidgate.job_spec_immutable();

alter table public.job_spec enable row level security;
alter table public.job_spec force row level security;

drop policy if exists job_spec_tenant on public.job_spec;
create policy job_spec_tenant on public.job_spec
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

-- `force row level security` applies to the table owner too: the migration and erasure role needs its own policy.
drop policy if exists job_spec_owner_backfill on public.job_spec;
create policy job_spec_owner_backfill on public.job_spec
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. Both grants are
-- column-scoped; the insert leaves created_at at its default so a document cannot be backdated. The operator and
-- worker roles never read a job document here.
revoke all on public.job_spec from public;
revoke all on public.job_spec from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select (id, org_id, run_id, job_spec_hash, spec, created_at) on public.job_spec to evidgate_app;
grant insert (id, org_id, run_id, job_spec_hash, spec) on public.job_spec to evidgate_app;
