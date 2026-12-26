-- 0208_artifact_run_page_index.sql
--
-- WHY: `GET /v1/runs/{r}/artifacts` lists every file of one run in every state, newest first, as a keyset page
-- on `(created_at, id)`. `artifact_run_idx (org_id, run_id)` is partial (`state <> 'deleted'`), so a page that
-- must show deleted rows cannot use it, and no index orders a run's files, so each page would read the run's
-- whole file set and sort it.
--
-- SHAPE: `(org_id, run_id, created_at desc, id desc)`, not partial on state. `org_id` leads because the tenant
-- policy filters it; `run_id` is nullable (requirement inputs and manual files carry none), and those rows are
-- never listed by run, so they are left out of the index. The page statement reads `limit + 1` rows in index
-- order with no sort. No column, grant or policy changes.
--
-- LOCKS: a plain `create index` inside the migrator's single transaction (see migrations/README.md "Known
-- limits"); it takes a SHARE lock on `public.artifact` for the build, which blocks writes but not reads, and
-- `lock_timeout` bounds the wait for it.
--
-- ORDER: either order is safe: the statement reads the same rows with or without the index.
--
-- ROLLBACK: `drop index if exists public.artifact_run_page_idx;` An index holds no data, so nothing is lost.

set local lock_timeout = '5s';

create index if not exists artifact_run_page_idx
  on public.artifact (org_id, run_id, created_at desc, id desc)
  where run_id is not null;
