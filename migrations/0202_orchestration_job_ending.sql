-- 0202_orchestration_job_ending.sql
--
-- WHY: a customer agent could only say that it stopped. It now says that a shard's tests could not start or finish
--   (finalize `stopped_by = 'setup_error'`) and why its job ended (the `finished` heartbeat's `reason`).
-- WHAT:
--   * `job.finish_reason text null`: one of eight codes, only on a finished job. The app role may update it. A final
--     job never changes (`evidgate.job_guard()`, 0198), so the reason is written once, with the state. Existing rows
--     keep NULL.
--   * `producer_slot_stopped_by_check` (0197) gains `setup_error`; the column, its grant and the guard are unchanged.
--     The missing code `setup_error` is already in the closed lists, so they are not touched.
-- VALIDATION: both constraints are added `not valid`, then validated; no stored row can fail them.
-- LOCKS: ACCESS EXCLUSIVE on `job`, then `producer_slot` (the order a finalize takes them), until commit; the column
--   is nullable without a default, so no rewrite; `lock_timeout` 5 s fails the file instead of queuing.
-- ORDER: migrate before the app. Rollback: roll the application back first; the column and the wider check are then
--   unused, and narrowing the check fails while a row names `setup_error`, so this file has no down step.

set local lock_timeout = '5s';

alter table public.job
  add column if not exists finish_reason text;

alter table public.job
  drop constraint if exists job_finish_reason_check;

alter table public.job
  add constraint job_finish_reason_check check (
    finish_reason is null or (state = 'finished' and finish_reason in (
      'completed', 'tests_failed', 'jobspec_invalid', 'secret_unavailable',
      'setup_failed', 'limit_reached', 'artifact_policy', 'runner_error'))) not valid;

alter table public.job validate constraint job_finish_reason_check;

grant update (finish_reason) on public.job to evidgate_app;

alter table public.producer_slot
  drop constraint if exists producer_slot_stopped_by_check;

alter table public.producer_slot
  add constraint producer_slot_stopped_by_check check (
    stopped_by is null or (stopped_by in ('shard_timeout', 'setup_error') and closed_at is not null)) not valid;

alter table public.producer_slot validate constraint producer_slot_stopped_by_check;
