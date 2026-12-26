-- 0208_artifact_run_page_index.sql
--
-- WHY: `GET /v1/runs/{r}/artifacts` lists every file of one run in every state, newest first, as a keyset page
-- on `(created_at, id)`, over the whole run or over one attempt of it (`execution_key` + `attempt_no`).
-- `artifact_run_idx (org_id, run_id)` is partial (`state <> 'deleted'`), so a page that must show deleted rows
-- cannot use it, and no index orders a run's files, so each page would read the run's whole file set and sort it.
-- Without a key on the attempt, the attempt-filtered page would walk the run-wide order and discard the other
-- attempts' rows, which grows with the number of attempts of the run.
--
-- SHAPE: two indexes, neither partial on state, both `(created_at desc, id desc)` last so that a page reads
-- `limit + 1` rows in index order with no sort:
--   * `artifact_run_page_idx (org_id, run_id, created_at desc, id desc)` serves the page over the whole run;
--   * `artifact_run_attempt_page_idx (org_id, run_id, execution_key, attempt_no, created_at desc, id desc)` serves
--     the attempt-filtered page: the two equality columns come before the order columns.
-- `org_id` leads because the tenant policy filters it. `run_id` is nullable (requirement inputs and manual files
-- carry none), and those rows are never listed by run, so they are left out of both indexes. No column, grant or
-- policy changes.
--
-- LOCKS: plain `create index` statements inside the migrator's single transaction (see migrations/README.md
-- "Known limits"); each takes a SHARE lock on `public.artifact` for its build, which blocks writes but not reads,
-- and `lock_timeout` bounds the wait for it.
--
-- ORDER: either order is safe: the statements read the same rows with or without the indexes.
--
-- ROLLBACK: `drop index if exists public.artifact_run_attempt_page_idx; drop index if exists
-- public.artifact_run_page_idx;` An index holds no data, so nothing is lost.

set local lock_timeout = '5s';

create index if not exists artifact_run_page_idx
  on public.artifact (org_id, run_id, created_at desc, id desc)
  where run_id is not null;

create index if not exists artifact_run_attempt_page_idx
  on public.artifact (org_id, run_id, execution_key, attempt_no, created_at desc, id desc)
  where run_id is not null;
