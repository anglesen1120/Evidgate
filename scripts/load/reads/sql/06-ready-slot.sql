-- Question: does the planner use the ready-slot index at 100k attempts, and what does building it cost?
-- Source (stmt/06-*.sql): ListRunAttemptsSql FirstPage/NextPage (ListRunAttempts.cs:240-272), assembled as the C#
--   interpolation does; index text from migrations/0113:37-39. take 201 = MaxLimit 200 plus one (:82, :119).
-- Size: a pilot run of 1,500 executions (top of the O1 suite size) x 2 attempts [INFERENCE]; "100k" as one run of
--   10,000 executions (suite member cap) x 10 attempts; 30 further runs, 3 neighbour tenants with 5 runs each
--   (about 250k artifact rows, 0-2 ready per attempt). Build time is taken again at 1,000,000 artifact rows.
-- Verdict [INFERENCE]: close if both runs' pages use artifact_run_slot_ready_idx, warm median <= 50 ms, and the
--   build at 1,000,000 rows is under 60 s (migrator statement timeout is 900 s; the build blocks artifact writes).
--   Keep otherwise. Heap Fetches is reported after VACUUM (expected 0) and after churn without VACUUM.
begin;
select reads.tenant(t) from unnest(array['t0', 'n1', 'n2', 'n3']) as t \g /dev/null
create temp table spec on commit drop as
select 't0' as tenant, 'pilot' as run, greatest((1500 * :scale)::int, 250) as execs, 2 as attempts
union all select 't0', 'cap', greatest((10000 * :scale)::int, 250), 10
union all select 't0', 'other' || g, greatest((1500 * :scale)::int, 250), 2 from generate_series(1, 30) as g
union all select t, 'run' || g, greatest((1500 * :scale)::int, 250), 2
            from unnest(array['n1', 'n2', 'n3']) as t, generate_series(1, 5) as g;
create temp table tenants on commit drop as
select tenant, max(execs) as cases from spec group by tenant;

insert into public.environment (id, org_id, project_id, environment_key, name)
select reads.id('env-' || tenant), reads.id('org-' || tenant), reads.id('project-' || tenant), 'staging', 'Staging'
  from tenants;
insert into public.environment_revision
  (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
select reads.id('envrev-' || tenant), reads.id('org-' || tenant), reads.id('project-' || tenant),
       reads.id('env-' || tenant), 1, '{}', '{}', reads.sha('env'), 'probe'
  from tenants;
insert into public.suite (id, org_id, project_id, name, slug)
select reads.id('suite-' || tenant), reads.id('org-' || tenant), reads.id('project-' || tenant), 'load', 'load'
  from tenants;
insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
select reads.id('suiterev-' || tenant), reads.id('org-' || tenant), reads.id('suite-' || tenant), 1,
       reads.sha('suiterev-' || tenant), '{"kind":"none"}', '{"max_retries":0}'
  from tenants;
insert into public.manifest
  (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, shard_plan,
   matrix, env_needs, planned_count, document, verified_by)
select reads.id('manifest-' || tenant), reads.id('org-' || tenant), reads.id('project-' || tenant),
       reads.sha('manifest-' || tenant), 1, reads.id('suiterev-' || tenant), reads.id('envrev-' || tenant),
       '{}', '{}', '{}', cases, '{}', 'probe'
  from tenants;
insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
select reads.id('case-' || tenant || g), reads.id('org-' || tenant), reads.id('project-' || tenant), uuidv7(),
       'case ' || g, 'playwright', 'abcdef0'
  from tenants, generate_series(1, cases) as g;
insert into public.test_revision
  (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
select reads.id('caserev-' || tenant || g), reads.id('org-' || tenant), reads.id('case-' || tenant || g),
       reads.sha(tenant || g), 'abcdef0', 'tests/case-' || g || '.spec.ts', 'playwright',
       reads.sha(tenant || g), reads.sha(tenant || g)
  from tenants, generate_series(1, cases) as g;
insert into public.run
  (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, collection_deadline_at,
   late_window_minutes)
select reads.id('run-' || tenant || run), reads.id('org-' || tenant), reads.id('project-' || tenant),
       reads.id('manifest-' || tenant), reads.id('suiterev-' || tenant), reads.id('envrev-' || tenant),
       now() + interval '2 hours', 1440
  from spec;

create temp table execution on commit drop as
select s.tenant, s.run, s.attempts, g as case_no, encode(sha256(convert_to(s.tenant || g, 'UTF8')), 'hex') as key
  from spec as s, generate_series(1, s.execs) as g;
insert into public.planned_execution
  (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
select uuidv7(), reads.id('org-' || tenant), reads.id('run-' || tenant || run), key,
       reads.id('caserev-' || tenant || case_no), reads.sha('variant'), 'staging', 'shard-1'
  from execution;
insert into public.case_attempt
  (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, started_at, finished_at,
   duration_ms)
select uuidv7(), reads.id('org-' || tenant), reads.id('run-' || tenant || run), key,
       reads.id('case-' || tenant || case_no), n, 'passed', 'passed', now(), now(), 1200
  from execution, generate_series(1, attempts) as n;
-- 0, 1 or 2 ready artifacts per attempt, and a pending upload on every fifth execution's first attempt.
insert into public.artifact
  (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, bytes, checksum,
   sensitivity, state)
select a.id, reads.id('org-' || a.tenant), reads.id('project-' || a.tenant), reads.id('run-' || a.tenant || a.run),
       a.key, a.n, 'screenshot', 'pending/' || reads.id('org-' || a.tenant)::text || '/' || a.id::text,
       'image/png', 20000, reads.sha('artifact'), 'normal', a.state
  from (
    select uuidv7() as id, e.tenant, e.run, e.key, n, 'ready' as state
      from execution as e, generate_series(1, e.attempts) as n, generate_series(1, (e.case_no + n) % 3) as k
    union all
    select uuidv7(), tenant, run, key, 1, 'pending_upload' from execution where case_no % 5 = 0
  ) as a;
commit;
vacuum (analyze) public.organization, public.project, public.run, public.planned_execution, public.case_attempt,
       public.artifact;

select reads.id('org-t0') as org, reads.id('run-t0pilot') as pilot, reads.id('run-t0cap') as cap \gset
select execution_key as pilot_key, attempt_no as pilot_attempt from public.case_attempt where run_id = :'pilot'
 order by execution_key, attempt_no offset (select count(*) / 2 from public.case_attempt where run_id = :'pilot') limit 1 \gset
select execution_key as cap_key, attempt_no as cap_attempt from public.case_attempt where run_id = :'cap'
 order by execution_key, attempt_no offset (select count(*) / 2 from public.case_attempt where run_id = :'cap') limit 1 \gset
select count(*) as artifact_rows, count(*) filter (where state = 'ready') as ready_rows,
       pg_size_pretty(pg_total_relation_size('public.artifact')) as artifact_total,
       pg_size_pretty(pg_relation_size('public.artifact_run_slot_ready_idx')) as slot_index
  from public.artifact;

--@read vacuumed, pilot run first page | execute s_06_run_attempts_first(:'pilot', 201)
--@read vacuumed, pilot run middle page | execute s_06_run_attempts_next(:'pilot', :'pilot_key', :pilot_attempt, 201)
--@read vacuumed, 100k run first page | execute s_06_run_attempts_first(:'cap', 201)
--@read vacuumed, 100k run middle page | execute s_06_run_attempts_next(:'cap', :'cap_key', :cap_attempt, 201)

-- Fresh uploads leave pages that are not all-visible; analyzed but not vacuumed, so the index-only scan visits the heap.
alter table public.artifact set (autovacuum_enabled = false);
update public.artifact set updated_at = now() where run_id in (:'pilot', :'cap') and state = 'ready';
analyze public.artifact;
--@read churned, pilot run first page | execute s_06_run_attempts_first(:'pilot', 201)
--@read churned, 100k run first page | execute s_06_run_attempts_first(:'cap', 201)

-- Build time and SHARE-lock hold of the index, timed inside a transaction that is rolled back. Five builds each.
vacuum (analyze) public.artifact;
\echo
\echo ### index build, seeded table (one Time line per CREATE INDEX)
begin;
set local lock_timeout = '5s';
drop index public.artifact_run_slot_ready_idx;
savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback;

-- Grow the table to 1,000,000 rows with more ready artifacts on the same slots.
select greatest((1000000 * :scale)::int - count(*), 0) as extra from public.artifact \gset
insert into public.artifact
  (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, bytes, checksum,
   sensitivity, state)
select x.id, x.org_id, x.project_id, x.run_id, x.execution_key, x.attempt_no, x.kind,
       'pending/' || x.org_id::text || '/' || x.id::text, x.media_type, x.bytes, x.checksum, x.sensitivity, 'ready'
  from (select uuidv7() as id, a.org_id, a.project_id, a.run_id, a.execution_key, a.attempt_no, a.kind, a.media_type,
               a.bytes, a.checksum, a.sensitivity
          from public.artifact as a, generate_series(1, 8) as g
         limit :extra) as x;
vacuum (analyze) public.artifact;
select count(*) as artifact_rows, pg_size_pretty(pg_total_relation_size('public.artifact')) as artifact_total,
       pg_size_pretty(pg_relation_size('public.artifact_run_slot_ready_idx')) as slot_index
  from public.artifact;
\echo
\echo ### index build, grown table (one Time line per CREATE INDEX)
begin;
set local lock_timeout = '5s';
drop index public.artifact_run_slot_ready_idx;
savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback to savepoint dropped;
\timing on
--@stmt index-artifact-ready-slot
\timing off
rollback;
--@read grown table, pilot run first page | execute s_06_run_attempts_first(:'pilot', 201)
alter table public.artifact reset (autovacuum_enabled);
