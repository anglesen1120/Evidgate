-- 0188_task_parse_claim_indexes.sql
--
-- WHY: the parse queue's fair claim picks a turn among the orgs that have due work, then takes the oldest due row of
-- the org whose turn it is. It must do both without reading one org's backlog: a large org can hold 100 000 waiting
-- rows, and a claim runs every poll of every parse slot. Two things are asked of the queue: "which orgs have waiting
-- rows, in order" (a loose index scan, one probe per org) and "when was this org last served" (the newest
-- updated_at among its rows that have ever been claimed or leased). Neither can use the batch claim's
-- task_claim_idx, whose leading column is the queue and which covers every queue's waiting rows.
--
-- WHAT: two partial indexes on the rows the fair claim actually reads. `task_parse_waiting_idx` leads with org_id
-- and carries available_at and id, so the loose scan finds each next org with one index probe and the org's oldest
-- due row comes from the same index in order. `task_parse_served_idx` leads with org_id and orders by updated_at
-- descending, restricted to `version > 1` — every claim, lease release and reclaim bumps version through the shared
-- set_updated_at_and_version trigger — so "last served" is one index probe and never a walk of the org's waiting
-- rows. The predicates are written exactly as ParseQueueSql.FairClaim spells them (`queue = 'parse'`,
-- `state in ('queued', 'retry')`, `version > 1`): a different spelling keeps its own plan instead of reading a subset
-- the predicate never promised.
--
-- GRANTS: none. An index is not a relation a role can be granted on, and evidgate_worker already holds DML on public.task.
-- Neither table carries a row-level-security policy (the dispatcher scans every org by design), so the explicit
-- org_id predicate stays the tenant isolation; the index repeats it as a column, it never replaces it.
--
-- LOCKS: `create index` (not `concurrently`, which cannot run inside the migrator's per-script transaction) takes a
-- SHARE lock on public.task: readers continue, writes queue behind it. `set local lock_timeout` bounds that wait and
-- turns a busy table into a failed migration the operator retries, rather than a stall of every task write.
--
-- Idempotent: `create index if not exists` and no down migration — dropping an index would silently return the fair
-- claim to scanning the backlog, a performance regression rather than a rollback of behaviour.

set local lock_timeout = '5s';

create index if not exists task_parse_waiting_idx
    on public.task (org_id, available_at, id)
 where queue = 'parse' and state in ('queued', 'retry');

create index if not exists task_parse_served_idx
    on public.task (org_id, updated_at desc)
 where queue = 'parse' and version > 1;
