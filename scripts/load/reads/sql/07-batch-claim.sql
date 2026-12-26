-- Question: the batch claim can sort the whole queue without statistics on `task`; what does that cost?
-- Source (stmt/07-task-claim-batch.sql): TaskQueueSql.ClaimBatch, TaskQueueSql.cs:190-237; parameters as
--   TaskClaimer.cs:247-257 binds them. batch 50 and visibility 300 s are the TasksOptions defaults (:22, :34).
--   `task` has no row security; the statement runs as evidgate_worker.
-- Size: 1,000 waiting rows [INFERENCE: a 50,000-event burst is about 100 batches] and 100,050, the shape of the
--   reported problem, beside 100,000 rows of another queue; 2 task types, and 10 to see whether the plan changes.
-- States: "no statistics" = autovacuum off and the pg_statistic rows deleted; then ANALYZE; then VACUUM; "stale" =
--   analyzed while the table held only other task types, then the burst arrives with no new ANALYZE.
-- Verdict [INFERENCE]: close if the claim without statistics and with stale ones is <= 10 ms median at 1,000 and
--   <= 100 ms at 100,050 (a tenth of the 1 s dispatch poll). Keep otherwise. A disk sort is the recorded symptom.
--@role evidgate_worker
select reads.id('org-t0') as org \gset
alter table public.task set (autovacuum_enabled = false);
select greatest((1000 * :scale)::int, 100) as small, greatest((100050 * :scale)::int, 1000) as large \gset

select reads.tasks('default', 'load.type-', :small) \g /dev/null
delete from pg_catalog.pg_statistic where starelid = 'public.task'::regclass
    or starelid in (select indexrelid from pg_catalog.pg_index where indrelid = 'public.task'::regclass);
--@write 1k waiting, no statistics, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)
analyze public.task;
--@write 1k waiting, analyzed, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)

truncate public.task;
select reads.tasks('default', 'load.type-', :large), reads.tasks('other', 'load.type-', :large) \g /dev/null
delete from pg_catalog.pg_statistic where starelid = 'public.task'::regclass
    or starelid in (select indexrelid from pg_catalog.pg_index where indrelid = 'public.task'::regclass);
--@write 100k waiting, no statistics, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)
--@write 100k waiting, no statistics, 10 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2,load.type-3,load.type-4,load.type-5,load.type-6,load.type-7,load.type-8,load.type-9,load.type-10}', 50)
analyze public.task;
--@write 100k waiting, analyzed, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)
--@write 100k waiting, analyzed, 10 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2,load.type-3,load.type-4,load.type-5,load.type-6,load.type-7,load.type-8,load.type-9,load.type-10}', 50)
vacuum (analyze) public.task;
--@write 100k waiting, vacuumed, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)

truncate public.task;
select reads.tasks('default', 'load.old-', :small) \g /dev/null
analyze public.task;
truncate public.task;
select reads.tasks('default', 'load.type-', :large) \g /dev/null
--@write 100k waiting, stale statistics, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)
truncate public.task;
select reads.tasks('default', 'load.type-', :small) \g /dev/null
--@write 1k waiting, stale statistics, 2 types | execute s_07_task_claim_batch(300, 'default', '{load.type-1,load.type-2}', 50)
alter table public.task reset (autovacuum_enabled);
