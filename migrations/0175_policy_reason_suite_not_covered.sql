-- 0175_policy_reason_suite_not_covered.sql
--
-- WHY: the evaluator now judges a run's manifest against the suite revision the run pinned. A manifest narrower than
-- that revision's required members ends the verdict at INCONCLUSIVE under a full-regression policy, naming the new
-- reason `suite_not_covered`, and `evaluation_reasons_check` (0059, widened by 0109, 0124, 0128 and 0173) is a closed
-- list that does not name it, so the handler could not store that verdict.
--
-- SHAPE: the reasons CHECK is the list of 0173 plus `suite_not_covered`, in the CASE shape of 0059 because
-- `array_position` raises on a multi-dimensional array and CHECK term order is not guaranteed, so the dimension test
-- has to run first. A NULL element is refused too. No column changes: coverage is an in-memory input to the verdict,
-- not stored.
--
-- VALIDATION: the constraint is added `not valid` and then validated in its own statement, the three-step form 0056
-- used for the same widening (the TOKEN list): a validation failure names the phase that failed. The old, narrower
-- list already proved every existing row and this change only ADDS a member, so the scan cannot fail on history; if
-- it ever does, the file rolls back and the database keeps the 0173 constraint rather than an unvalidated one.
--
-- GRANTS: none changed. `evidgate_app` keeps table-level SELECT and INSERT on `evaluation`; no UPDATE or DELETE path
-- exists for any role of the application.
--
-- LOCKS: ACCESS EXCLUSIVE on `evaluation` for the drop and the add; one transaction per script, so that lock is held
-- through the `validate constraint` scan to the end of the file; `lock_timeout` 5 s fails the file instead of queuing
-- behind a long reader. Expect one exclusive window roughly as long as a sequential scan of the table, which is
-- insert-only and grows one row per evaluation.
--
-- Forward-only and re-run safe: `drop constraint if exists` before the add; no down migration, because rolling the
-- code back leaves rows naming `suite_not_covered`, which a narrower CHECK would refuse.

set local lock_timeout = '5s';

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
                        'subset_rerun', 'suite_not_covered']::text[]
        and array_position(reasons, null) is null
      else false
    end) not valid;

alter table public.evaluation validate constraint evaluation_reasons_check;
