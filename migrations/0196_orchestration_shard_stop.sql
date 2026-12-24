-- 0196_orchestration_shard_stop.sql
--
-- WHY: the CLI stops a shard when its run is canceled or the shard outlives the manifest's shard_max_duration, and
-- the server must name that reason. The shard says so once, with its finalize: `producer_slot.stopped_by`. The
-- reconciler turns every slot closed with it into the missing code `shard_timeout`, so a run whose cases all
-- reported still ends INCONCLUSIVE, never PASS, because a stopped shard did not run what it was given.
--
-- WHAT:
--   * `producer_slot.stopped_by text null`; the only value is `shard_timeout`, and only a closed slot may carry one
--     (the close and the value are written by the same UPDATE).
--   * column grant: `evidgate_app` may update `stopped_by`, next to `closed_at` and the declared values (0035).
--   * `evidgate.producer_slot_guard()` (0099) and its trigger column list now also freeze `stopped_by` once the
--     slot is closed, like the declared values: a close is written once, with everything it says.
--   * `evidence_revision_missing_check` (0056), `evaluation_missing_check` (0059) and `evaluation_reasons_check`
--     (0175) gain the token `shard_timeout`. All three are re-created byte-equal to their latest version apart from
--     that token, in the CASE shape that runs the dimension test first (`array_position` raises on a
--     multi-dimensional array and CHECK term order is not guaranteed).
--
-- VALIDATION: the three list constraints are added `not valid` and then validated in their own statement, as 0056,
-- 0059 and 0175 did. Each change only ADDS a member, so the scan cannot fail on history; if it ever does, the file
-- rolls back and the database keeps the old constraint. The new column check holds trivially: every existing row has
-- NULL.
--
-- LOCKS: `add column` and the constraint changes take ACCESS EXCLUSIVE on `producer_slot`, `evidence_revision` and
-- `evaluation` for the rest of the transaction (one transaction per script), `validate` scans included. The column is
-- nullable without a default, so no table rewrite. `lock_timeout` 5 s fails the file instead of queuing behind a long
-- reader.
--
-- ORDER: migrate before the app. The new column and tokens are additive; an old application never writes them.
-- Rollback: roll the application back first. The tokens are then unused; dropping them while rows name them would
-- fail, so this file has no down step.

set local lock_timeout = '5s';

alter table public.producer_slot
  add column if not exists stopped_by text;

alter table public.producer_slot
  drop constraint if exists producer_slot_stopped_by_check;

alter table public.producer_slot
  add constraint producer_slot_stopped_by_check check (
    stopped_by is null or (stopped_by = 'shard_timeout' and closed_at is not null)) not valid;

alter table public.producer_slot validate constraint producer_slot_stopped_by_check;

grant update (stopped_by) on public.producer_slot to evidgate_app;

create or replace function evidgate.producer_slot_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if old.closed_at is not null and (
        new.closed_at is distinct from old.closed_at
        or new.declared_last_sequence is distinct from old.declared_last_sequence
        or new.declared_count is distinct from old.declared_count
        or new.stopped_by is distinct from old.stopped_by) then
      raise exception 'producer_slot_slot_reopened: a close is written once'
        using errcode = '23514';
    end if;

    if new.last_sequence < old.last_sequence then
      raise exception 'producer_slot_sequence_regressed: % -> %', old.last_sequence, new.last_sequence
        using errcode = '23514';
    end if;

    return new;
  end;
  $$;

revoke all on function evidgate.producer_slot_guard() from public;

alter function evidgate.producer_slot_guard() owner to evidgate_owner;

drop trigger if exists producer_slot_guard_trg on public.producer_slot;
create trigger producer_slot_guard_trg
  before update of closed_at, last_sequence, declared_last_sequence, declared_count, stopped_by on public.producer_slot
  for each row
  execute function evidgate.producer_slot_guard();

alter table public.evidence_revision
  drop constraint if exists evidence_revision_missing_check;

alter table public.evidence_revision
  add constraint evidence_revision_missing_check check (
    case
      when array_ndims(missing) is null or array_ndims(missing) = 1 then
        missing <@ array['missing_shard', 'count_mismatch', 'artifact_missing', 'build_mismatch',
                         'unknown_status', 'setup_error', 'stale_epoch', 'missing_result',
                         'shard_timeout']::text[]
        and array_position(missing, null) is null
      else false
    end) not valid;

alter table public.evidence_revision validate constraint evidence_revision_missing_check;

alter table public.evaluation drop constraint if exists evaluation_missing_check;

alter table public.evaluation
  add constraint evaluation_missing_check check (
    case
      when array_ndims(missing) is null or array_ndims(missing) = 1 then
        missing <@ array['missing_shard', 'count_mismatch', 'artifact_missing', 'build_mismatch',
                         'unknown_status', 'setup_error', 'stale_epoch', 'missing_result',
                         'shard_timeout']::text[]
        and array_position(missing, null) is null
      else false
    end) not valid;

alter table public.evaluation validate constraint evaluation_missing_check;

alter table public.evaluation drop constraint if exists evaluation_reasons_check;

alter table public.evaluation
  add constraint evaluation_reasons_check check (
    case
      when array_ndims(reasons) is null or array_ndims(reasons) = 1 then
        reasons <@ array['scope_build_policy_pinned', 'required_assertion_failed', 'missing_shard',
                        'count_mismatch', 'artifact_missing', 'build_mismatch', 'unknown_status',
                        'setup_error', 'stale_epoch_only', 'missing_result', 'expected_count_zero',
                        'empty_suite_allowed', 'critical_not_executed', 'unknown_required_artifact_kind',
                        'flaky_budget_exceeded', 'advisory_only_run', 'quarantined_case_failed',
                        'waiver_approved', 'flaky_critical_retry_pass', 'flaky_within_budget',
                        'subset_rerun', 'suite_not_covered', 'shard_timeout']::text[]
        and array_position(reasons, null) is null
      else false
    end) not valid;

alter table public.evaluation validate constraint evaluation_reasons_check;
