-- 0180_policy_release_decision_manual.sql
--
-- WHY: a release decision can now rest on frozen manual evidence (policy `release_evidence` manual or both). The row
-- has to record which manual revisions it used, which cases it required and at which versions, so that `inputs_hash`
-- covers them and a reader can see why a case did not pass. That record is one document, only ever read whole, so it
-- stays a jsonb column next to `component_evaluations`.
--
-- WHAT: `manual_inputs` (the whole stored document; null for an automated aggregate) and `manual_inputs_hash` (the
-- RFC 8785 sha256 of that document, the same format as `inputs_hash`); the two are both null or both set. The reasons
-- list gains the four closed manual codes.
--
-- EXISTING ROWS: untouched and valid. Both new columns are null for every stored decision, so an automated aggregate
-- keeps the exact bytes and `inputs_hash` it had.
--
-- GRANTS AND RLS: none changed. 0129 grants `evidgate_app` table-level SELECT and INSERT and forces row level
-- security on the table, so the new columns follow; no UPDATE or DELETE path exists for any role of the application
-- and `release_decision_immutable` still refuses both.
--
-- VALIDATION: every constraint is added `not valid` and validated in its own statement, the three-step form 0175
-- used. The new checks hold trivially for old rows (both columns null); the widened reasons list only ADDS members to
-- the list 0129 proved, so no scan can fail on history.
--
-- LOCKS: `add column` with no default is a catalogue change; the constraint adds take ACCESS EXCLUSIVE on
-- `release_decision` and the file runs in one transaction, so `lock_timeout` 5 s fails the file instead of queuing
-- behind a long reader.
--
-- Forward-only and re-run safe (`if not exists` / `drop constraint if exists`); no down migration, because rolling the
-- code back leaves rows naming the manual codes, which the narrower list would refuse.

set local lock_timeout = '5s';

alter table public.release_decision
  add column if not exists manual_inputs jsonb,
  add column if not exists manual_inputs_hash text;

alter table public.release_decision drop constraint if exists release_decision_manual_pair_check;
alter table public.release_decision drop constraint if exists release_decision_manual_inputs_check;
alter table public.release_decision drop constraint if exists release_decision_manual_hash_check;

-- Both columns are set together or not at all: a document without its hash (or the reverse) is never stored.
alter table public.release_decision
  add constraint release_decision_manual_pair_check
    check ((manual_inputs is null) = (manual_inputs_hash is null)) not valid;

-- The document is an object and stays under 1 MiB (a stored aggregate is read whole on every GET).
alter table public.release_decision
  add constraint release_decision_manual_inputs_check
    check (manual_inputs is null
           or (jsonb_typeof(manual_inputs) = 'object' and pg_column_size(manual_inputs) <= 1048576)) not valid;

alter table public.release_decision
  add constraint release_decision_manual_hash_check
    check (manual_inputs_hash is null or manual_inputs_hash ~ '^sha256:[0-9a-f]{64}$') not valid;

alter table public.release_decision validate constraint release_decision_manual_pair_check;
alter table public.release_decision validate constraint release_decision_manual_inputs_check;
alter table public.release_decision validate constraint release_decision_manual_hash_check;

-- The reasons list of 0129 plus the four manual codes, in the CASE shape of 0129/0175: `array_position` raises on a
-- multi-dimensional array and CHECK term order is not guaranteed, so the dimension test has to run first.
alter table public.release_decision drop constraint if exists release_decision_reasons_check;

alter table public.release_decision
  add constraint release_decision_reasons_check check (
    case
      when array_ndims(reasons) is null or array_ndims(reasons) = 1 then
        reasons <@ array['component_digest_mismatch', 'component_run_unbound', 'component_not_evaluated',
                         'component_failed', 'component_inconclusive', 'mixed_policy_revisions',
                         'aggregation_bound_exceeded', 'manual_evidence_missing', 'manual_case_not_passed',
                         'manual_case_not_executed', 'manual_release_mismatch']::text[]
        and array_position(reasons, null) is null
      else false
    end) not valid;

alter table public.release_decision validate constraint release_decision_reasons_check;
