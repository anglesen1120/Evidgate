# migrations/

Plain SQL, forward-only, expand/contract migrations applied by
`src/Evidgate.Migrator` as the `evidgate_owner` role via DbUp 7 (00 §5.2,
DECISIONS §4.1, [ADR-0003](../docs/adr/0003-migrator-and-db-role-split.md)).
The playbook for changing a table without breaking the running version is
[`docs/migrations-expand-contract.md`](../docs/migrations-expand-contract.md).

## File contract

- Name: `NNNN_<module>_<change>.sql` — exactly four digits, then a lowercase
  snake_case slug (`[a-z0-9]+(_[a-z0-9]+)*`), then `.sql`. A name that does not
  match stops the runner before it touches the database (exit `1`).
- The rule is case-sensitive and enforced on every platform: the runner looks at
  every file whose extension is `.sql` **case-insensitively**, then validates the
  whole name, so `0002_b.SQL` is rejected (exit `1`) instead of silently skipped
  on a case-sensitive filesystem. Files with another extension (this README, notes)
  are ignored.
- Numbering is a **contiguous run from `0001`**: no gaps, no duplicates, and the
  lexical order is the apply order. A module claims the next free block (today
  `0001`–`0003` are the foundation files from 01, `0004`–`0005` are 02.1.1's
  `organization`/`project` tables, and `0006`–`0008` are 01.5.1's mechanism
  tables `outbox`, `idempotency_record` and `task`, `0009` is 01.5.1-T3's
  dispatcher grant on `outbox`, `0010` is 02.2.1-T1's permission
  catalogue — 01.5.1-T4 shipped its operator read path without a migration, so
  its `0010` reservation lapsed — and `0011` is 02.1.2-T1's `membership` /
  `membership_role` tables, `0012` is 02.1.1-T2's slug grammar (DECISIONS §8.1
  D-A1), `0013` is 02.1.1-T3's tenant limit columns and `0014` is 02.6.1-T3's first
  `evidgate_resolve` resolvers, `0015` is 02.7.1-T1's `audit_log`, `0026` is 04.7.1-T2's
  `adapter_capability`, `0027` is 07.3.1-T1's `waiver`, `0028` is 06.1.1-T1's
  `artifact`/`artifact_kind_policy`, `0029` is 04.1.2-T4's `producer_slot`, `0030` is 07.3.1-T2's
  `quarantine_entry` plus its `quarantine:write` catalogue permission, `0031` is 05.2.1-T1's
  `run`/`planned_execution` plus the deferred `artifact`/`producer_slot` run keys and `0032` is
  05.3.3-T1's `case_attempt` plus the deferred `artifact` attempt key, `0033` is 07.1.1-T4's
  `policy_activation` (the project's policy pointer) plus the `policy_revision` state grant, its
  one-active partial unique index and the widened `run.late_window_minutes` bound, `0034` is
  04.1.1-T1's `event`/`event_batch` plus the `producer_slot.last_sequence` column grant, and `0035` is
  04.1.2-T5's `producer_slot` declared-values columns (`declared_last_sequence`/`declared_count`) plus
  their non-negative CHECKs, the all-or-none `closed_at`/declared-values CHECK and the `closed_at`/declared-values column grant, and `0036` is
  05.3.1-T1's `run.current_evidence_revision_id` nullable pointer column (no FK yet: `evidence_revision`
  arrives with 05.3.2-T5, and `0049` then adds the composite FK) plus the `update (state)` column grant on `run`, and `0037` is 05.2.2-T1's
  `run` branch/PR/commit identity columns (`ref_kind`, `ref_name`, `pr_number`, `head_sha`, `base_sha`,
  `trigger_event`, `is_fork`, `unverified_ref`) with their bound CHECKs, the `run_pr_requires_number`
  cross-column rule and the `run_identity_immutable` BEFORE UPDATE trigger that refuses any change to them,
  plus the `ci_token_issue_run_idx` index on the Identity-owned `ci_token_issue`
  (`project_id`, `repository_id`, `run_id`, `run_attempt`, `created_at desc`) that the verified-caller
  check reads — it keys on the minted token's run reference, not on the credential `jti`, which the
  exchange never stores (D-S45-Q2, 2026-10-13)
  and `0038` is 05.2.2-T2.2's `run_project_ref_idx (project_id, ref_name, created_at, id)` on `run`, the
  keyset index of the run list's `ref_name` filter (plain `create index`, one transaction, no
  `concurrently`: see the file header), and `0039` is 13.1.1-T1.1's authoring tree — `feature_node`,
  `checklist_item`, `manual_test_case`, `authoring_code_counter` and the append-only
  `authoring_version` (FORCE RLS, the tenant and owner policies, the `nulls not distinct` partial
  sibling-position index) plus `project.case_prefix` with `evidgate.case_prefix_stem()`, the
  dedupe backfill, `project_org_case_prefix_uq` and the `project_case_prefix_default` insert
  trigger, and `0040` is 13.1.1-T2.1's authoring permission seed — the four 00 §2:60 strings
  (`authoring:read`, `authoring:write`, `authoring:generate`, `script:generate`) with their default
  built-in role grants, no DDL (the file header records why), `0041` is 02.3.1-T1's `user`,
  `user_identity` and `session` (platform scope, D12: FORCE ROW LEVEL SECURITY with an owner-only
  policy and no privilege for the app role; access is through `SECURITY DEFINER` `evidgate_resolve`
  functions added by 02.3.1-T1.4 and 02.3.2), and `0042` is 02.3.1-T1.4's login resolvers — the
  `session.cookie_hmac`/`session.pepper_version` credential columns with their unique lookup index and
  `evidgate_resolve.login_upsert_identity`/`session_create`, the two `SECURITY DEFINER` writers of the
  platform identity tables (a cookie is stored only as an HMAC, the login upsert is race-safe on
  `(provider, subject)`, and a disabled account is a returned status rather than an exception), and `0043`
  is 02.1.2-T2's invite flow — `membership.invite_pepper_version` with the `membership_invite_token_all_or_none`
  CHECK (the three token columns plus the expiry move together), `organization.invite_autobind_verified_domain`,
  the `evidgate_resolve.invite_by_secret`/`invite_autobind_candidates` lookups of T75 and the
  `evidgate.expire_pending_invites` sweep (T80: `evidgate_worker_sched` only), and `0044` is
  02.3.1-T2's login binding and linking schema — the deferred `membership_user_fk`
  (`membership.user_id → public."user"`, added `not valid`, orphan-checked, then validated, with the
  `membership_user_idx` parent-side index), the read-only `evidgate_resolve.session_user` session
  lookup and the `evidgate_resolve.login_link_identity` writer that inserts, re-confirms or moves one
  `(provider, subject)` identity and answers `conflict` rather than merging accounts, and `0045` is
  02.3.2-T1's session hardening — `session.rotation_required_at` (a privilege change marks the live
  sessions and the next authenticated request rotates, then clears the mark), the fillfactor-80 rewrite
  and the index swap (`session_user_revoked_expires_idx` becomes `(user_id) where revoked_at is null` so
  the sliding `expires_at` is not indexed; the full unique `session_cookie_hmac_key` stays the hot-path
  index because a partial one could not tell `session_revoked` from `unauthenticated`), the
  `session_authenticate`/`session_rotate`/`session_revoke_all_for_user`/`session_require_rotation`
  functions, the `session_create` predecessor parameter (the forwarded cookie's row is revoked in the
  same statement) together with a `p_now` clock parameter (`created_at` and `last_seen_at` are stamped
  from the caller's clock, so the idle slide compares one clock — the 9-arg signature is revoked and
  dropped, not left behind), the `login_link_identity` cookie input, and the drop of the read-only
  `evidgate_resolve.session_user` lookup the cookie path no longer uses, `0046` is 12.3.1-T1.1's
  `usage_ledger_entry` — the append-only, tenant-scoped usage ledger every metered metric writes one
  deduplicated row into (`unique (org_id, billing_key)`, T43/AC1; the composite `adjustment_of`
  self-reference plus the reason CHECK that makes a correction a new row, AC2; the quantity CHECK
  that allows a negative quantity only on an adjustment and the 1-32 character `unit` CHECK;
  `revoke update, delete` for the app role, the SQL half of C6/AC3), and `0047` is 12.3.1-T1.2's
  `usage_rollup` — the per-`(org, project, period, metric)` aggregate whose coalesce-project unique
  index is the idempotent recompute's upsert target (AC6, NFR-12-1), created `with (fillfactor =
80` and granted a column-scoped app-role UPDATE, and `0048` is
  02.3.2-T2.1's session ROUTES — `session.expired_at` plus the `SECURITY DEFINER`
  `evidgate_resolve.session_list` / `session_revoke_current` / `session_revoke_one` /
  `session_revoke_others` functions the four `/v1/auth` session endpoints call and the
  bounded `evidgate.session_cleanup` sweep the `session-cleanup` task loops (the
  acting user resolved from the presented cookie hash INSIDE every definer, and EXECUTE
  on the sweep granted to `evidgate_worker_sched` alone), and `0049` is 05.3.2-T5's
  `evidence_revision` — one immutable row per frozen evidence set of a run (`unique (org_id, run_id,
revision_no)`, the closed `missing[]` code CHECK of 00 §8.5 including `setup_error`, the
  `completeness`/`outcome`/watermark CHECKs, `revoke update, delete` for the app role, the SQL half of
  C6/AC9), a BEFORE INSERT trigger that makes `revision_no` gap-free by taking the run row first, and
  the pointer wiring 0036 deferred — the composite FK `run_current_evidence_revision_fk`
  (`(org_id, current_evidence_revision_id) → evidence_revision (org_id, id)`), the
  `update (current_evidence_revision_id)` column grant on `run`, the `run_evidence_pointer_guard`
  trigger that only lets the pointer move to the latest revision of the same run (an owner-only clear
  for erasure), and the `run_evidence_pointer_insert_guard` trigger that keeps a fresh run's pointer
  NULL, and `0050` is F55's administrative session-revoke audit — `evidgate_resolve.session_revoke_one`
  re-created with the same signature so that the revoke and its `audit_log` row (actor the admin,
  action `auth.session_revoke_admin`, object the revoked `session`, metadata `target_user_id`,
  `org_id = p_org_id`) commit or roll back in ONE transaction, the row chained in SQL under the
  application writer's `hashtext('audit:' || org)` advisory lock and 2000 ms `lock_timeout`, while a
  self revoke and every refusal write nothing (the rows carry `request_id`/`trace_id` as NULL — a
  declared, non-blocking loss: a definition cannot see the caller's `Activity`), and `0051` is F58's
  closure of that loss — `session_revoke_one` re-created as the SIX-argument definition
  (`p_cookie_hmacs, p_session_id, p_org_id, p_now, p_request_id default null, p_trace_id default null`),
  the two ids validated in SQL (`^[!-~]{1,128}$` for the request id, `^[0-9a-f]{32}$` and not the
  all-zero value for the trace id — anything else is NULLED, never refused) and then stored AND hashed
  as the escaped RFC 8785 string the C# writer produces; **deploy order is migrate before app** (an old
  four-argument caller still binds through the defaults, a new six-argument caller needs the file
  first), and the 0050 rows keep their NULL ids and still verify, and `0052` is 08.6.3-T1's
  `healing_switch` — one kill-switch row per scope (`system`/`tenant`/`project`), three partial unique
  indexes carrying the identity, the `(org_id, project_id) → project (org_id, id)` composite FK, the
  closed `mode in ('enabled','shadow','disabled')` vocabulary (`unavailable` is a runtime observation,
  never a stored mode), the `catalogue` read policy that lets every tenant read the tenant-less system
  row while the write policy keeps that row unreachable from a tenant transaction, and the
  `evidgate.healing_switch_set_system` definer the operator route writes the system row through —
  which itself refuses a call made inside a tenant transaction (`23514`, nothing written), because a
  definer runs as the owner and row level security cannot confine it
  (`contracts/rls-exceptions.txt` lists the table because of its NULL-org row);
  and `0053` is 11.5.1-T5's `security_event` (shape and emitter contract in its own notes below);
  and `0054` is 08.5.1-T1.1's LLM gateway tables — `healing_llm_call` (one append-only row per provider
  attempt: the `(org_id, project_id) → project (org_id, id)` composite FK, the closed
  `purpose`/`status` vocabularies and the authoring-versus-incident attribution CHECKs) and
  `healing_llm_budget` (one counter row per project, day and period, whose unique key is the atomic
  consume target, with both caps deliberately outside the app role's grant and an owner/definer
  provisioning path owed to 08.5.1-T1.4/T1.7) — shape, grants and the deferred incident/candidate FKs
  in its own notes below; and `0055` is the tenant-policy role fix — `tenant_isolation` re-created
  `TO evidgate_app` on `security_event` (`0053`) and on `healing_llm_call`/`healing_llm_budget` (`0054`),
  whose policy was declared without a `TO` clause and therefore applied to PUBLIC, plus the
  `evidgate_operator` `select` revoked on all three tables (notes at the end of this file);
  and `0056` is the reconciler's plan-coverage reason — `evidence_revision_missing_check` re-created over
  the `0049` list with `missing_result` appended (added `not valid`, then validated), so a planned
  execution that never produced an attempt can be recorded instead of the revision insert being refused —
  plus the partial index `run_collecting_idx` on `public.run (org_id, id)` `where state = 'collecting'`
  and the collection-deadline scan `evidgate.reconcile_overdue_runs`, a read-only `security definer`
  projection of `(org_id, run_id, collection_deadline_at)` for the overdue and still-collectable runs of
  every tenant, which `evidgate_worker_sched` alone may execute: `public.run` stays ungranted to the sweep
  role, so a platform sweep can name the runs to reconcile without reading a tenant's row
  (notes at the end of this file); and `0057` is 06.5.1's parse-state indexes — `task_parse_artifact_idx` on
  `public.task` and `outbox_parse_artifact_idx` on `public.outbox`, each `(org_id, (payload ->>
'artifact_id'))` and partial on the rows the freeze's "is this artifact's parse verdict still owed"
  anti-joins ask about, so neither lookup is a scan of a mechanism table once per ready artifact
  (notes at the end of this file); and `0058` is the overdue-run half of the same sweep — `evidgate.reconcile_overdue_runs`
  re-created to name `queued` and `running` runs past `collection_deadline_at` beside `collecting` (same signature,
  definer posture and keyset cursor), with the partial index `run_overdue_idx` over those three states replacing
  `run_collecting_idx`, which it subsumes, so a run whose producers never started or never finalized is finally decided
  `incomplete` instead of staying open forever (notes at the end of this file); and `0059` is the stored
  evaluation — the Policy-owned `evaluation` table with its idempotency keys (one row per
  `(org_id, run_id, evidence_revision, policy_revision_id, evaluator_version, mode)`, at most one `live` row
  per frozen evidence revision), its closed token CHECKs, the composite tenant keys to `run` and
  `policy_revision`, the immutability trigger and SELECT/INSERT-only app grant (notes at the end of this
  file); and `0104` is the worker-role split tracked as CR-16 decision B — `evidgate_worker` owns the outbox dispatcher
  and the whole task queue (`SELECT`, `INSERT`, `UPDATE`, `DELETE` on `public.task`, `SELECT` plus
  `UPDATE (dispatched_at)` on `public.outbox`), while `evidgate_app` keeps `INSERT` on both, reads
  the queue only through the owner-owned `security_barrier` views `public.task_in_scope`,
  `public.outbox_in_scope` and the joined `public.outbox_task_in_scope`, and reaches the operator
  dead-letter page (over the partial index `task_dead_org_idx`) and its replay through two
  `evidgate` definers it alone may execute (notes at the end of this file); and `0105` is the
  platform-operator split for the healing kill switch — `evidgate_platform_operator` alone may execute
  `evidgate.healing_switch_set_system`, which now appends one `public.platform_operator_audit` row per
  call in the same transaction, while `evidgate_app` loses that `EXECUTE` so no Api request can reach
  the tenant-less row (notes at the end of this file); and `0106` is the commit-registration schema —
  `git_repo_binding` (one repository per project, one binding per repository across the installation,
  `active`/`disabled` by installation events),
  `webhook_delivery` (deduped by the global `(provider, delivery_id)` key) and `catalog_sync`
  (idempotent by `(binding_id, commit_sha)`, `queued -> running -> done | failed`, `failed -> queued`
  replay, terminal `done` frozen), with its list index and column-scoped app grants (notes at the end
  of this file); and `0107` is the daily healing LLM budget roll — `evidgate.roll_healing_llm_budget(date)`
  opens each project's row for the new UTC day with the earlier caps and zero usage, executable by
  `evidgate_worker_sched` alone (notes at the end of this file); and `0126` is the waiver and quarantine
  expiry sweep — two owner-side definers, `evidgate.exception_expiry_org_ids` (the due orgs' ids, executable by
  `evidgate_worker_sched` alone) and `evidgate.sweep_expired_exceptions` (one tenant's due rows to `expired`,
  executable by `evidgate_app` alone and refused for any org but the caller's), backed by partial indexes
  on `(org_id, expires_at, id)` for approved waivers and active quarantines (notes at the end of this file);
  the next free number is one above the highest file in this folder (`ls migrations/*.sql`), and this README does not
  track it; a gap means two branches invented the same sequence and neither history can be trusted.
- One file runs in one transaction (`WithTransactionPerScript`), so PostgreSQL
  DDL is atomic with the journal row: a failed file leaves nothing behind and
  writes no journal row.
- An applied file is immutable. Editing it makes the runner refuse to start with
  a checksum mismatch (exit `2`) before it applies anything; `--status` names the
  drifted file. A fix is a new file, never an edit.
- Statements that cannot run inside a transaction (`create index concurrently`,
  `vacuum`) do not belong here — see the playbook's "Known limits".
- A statement has **no command timeout by default** (`0`): a long index build or
  backfill must not be cut in half by a driver default. `EVIDGATE_MIGRATOR__COMMANDTIMEOUTSECONDS=<n>`
  bounds every statement the runner issues, and a statement that outruns it is
  reported as a timeout, rolled back and left unjournalled (exit `3`).
- Only **one apply runs at a time per database**: the apply path takes a
  session-level advisory lock (`pg_advisory_lock`, key `0x6576696467617465`), so a
  second runner waits — and says so — instead of applying the same file twice.
  `--status` and `--dry-run` never take the lock: a read-only check must not queue
  behind a migration.

## Journal

The runner records every applied file in `public.schema_migration`
(`name text primary key`, `checksum text not null` = lowercase hex SHA-256 of the
file bytes, `applied_at timestamptz not null default now()`, `duration_ms int`).
`name` is the file name **including `.sql`**; the head is the lexically greatest
`name` and is what `Evidgate.Api`/`Evidgate.Worker` compare against at boot
(01.1.2-T1.3). The Migrator is the only writer: `evidgate_app` and
`evidgate_operator` hold `SELECT` on it and nothing else.

Files created by `evidgate_owner` in schema `public` inherit the default
privileges granted by `0001` (DML for `evidgate_app`, `SELECT` for
`evidgate_operator`); a module creating its own schema repeats those two
`alter default privileges` statements for it.

## Roles and credentials

`0001_foundation_roles.sql` creates the four application roles **without LOGIN** and without
passwords: a credential is environment state, and a password in a committed file
would stay in git history forever. The split is:

| Role                         | Created by                                               | LOGIN + password granted by                                            | Needs                                                                                                                                                                                                               |
| ---------------------------- | -------------------------------------------------------- | ---------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `evidgate_owner`             | the superuser bootstrap, before the first migration runs | the superuser bootstrap (`scripts/dev/db-init.sh`, deploy gate 10.2.2) | LOGIN (it connects to migrate), CREATEROLE (it creates the other three roles in `0001`), never SUPERUSER/BYPASSRLS/CREATEDB                                                                                         |
| `evidgate_app`               | `0001`                                                   | the superuser bootstrap                                                | DML on business tables (`INSERT` only on `public.task`/`public.outbox`, whose tenant reads are the scoped views), `EXECUTE` on the `evidgate` helpers, not the owner, no `BYPASSRLS`                                |
| `evidgate_operator`          | `0001`                                                   | the superuser bootstrap                                                | `SELECT` only (audited read path, TL T76)                                                                                                                                                                           |
| `evidgate_worker_sched`      | `0001`                                                   | the superuser bootstrap                                                | `EXECUTE` per function on owner `SECURITY DEFINER` sweeps (TL T80); no table privileges                                                                                                                             |
| `evidgate_worker`            | `0104`                                                   | the superuser bootstrap                                                | `SELECT, INSERT, UPDATE, DELETE` on `public.task`; `SELECT` + `UPDATE (dispatched_at)` on `public.outbox`; no other table and no `EXECUTE`                                                                          |
| `evidgate_platform_operator` | `0105`                                                   | the superuser bootstrap                                                | `USAGE` on schema `evidgate` and `EXECUTE` on `evidgate.healing_switch_set_system` only; no table privilege at all, no owner, no `BYPASSRLS`                                                                        |
| `evidgate_operator_auth`     | `0154`                                                   | the superuser bootstrap                                                | `USAGE` on schema `evidgate` and `EXECUTE` on `operator_session_open`, `operator_session_use`, `operator_session_sign_out` and `operator_sign_in_refused` only; no table privilege at all, no owner, no `BYPASSRLS` |

Two consequences worth knowing before writing a new migration:

- A non-superuser role cannot grant or revoke `SUPERUSER`/`BYPASSRLS`, so the
  migration role **re-asserts nothing** on an existing role; the bootstrap owns
  those attributes. `0001` does fail loudly when one of its roles carries an
  attribute that would break isolation, and `0104` repeats that check for
  `evidgate_worker`.
- `ALTER DEFAULT PRIVILEGES` entries are **additive** to the built-in defaults, so
  a per-schema `revoke execute on functions from public` does nothing. `0001`
  revokes it with the schema-less form, which is why a new function created by
  `evidgate_owner` starts owner-only and must be granted explicitly.

The `evidgate.current_org_id()` / `current_project_id()` helpers (0002) return
NULL when the tenant setting is unset or empty — that case yields zero rows, no
error and no unfiltered rows (00 §5.4.7). A _malformed_ value is a different
case: the `::uuid` cast raises 22P02 inside the policy, so the statement fails
closed with an error instead of comparing to NULL. Accepted because the setting
is written by the tenant-scope primitive, never from request input.

## Notes on the current head (01.5.1 mechanism tables)

- `0006` says "`created_at` is the only time column the mechanism needs" — the
  mechanism also uses `dispatched_at` (the `dispatched_at is null` predicate and
  the dispatch-lag metric). And `0007` calls the `version` column the thing that
  "keeps that write honest": `CompleteSql` has no `version` predicate, so a
  second `CompleteAsync` for the same record silently overwrites (version still
  advances 1→2→3). Both files are checksum-locked once applied; the corrections
  live here, not in edits (QA wave 4).
- `public.rls_probe` (`0003`) predates the audit-column convention: it has
  `created_at` but no `updated_at`/`version` and no
  `set_updated_at_and_version` trigger, and the schema-convention scan exempts
  it. Do not read `0003` as a template for new tenant tables.
- `0008` revoked `evidgate_operator` SELECT on `task` (same posture as
  `outbox`): without an RLS policy a standing SELECT grant reads every org's
  payloads. 01.5.1-T4.2's operator dead-letter list therefore needs an owner
  `SECURITY DEFINER` read function (with the T76 audit trail) or a deliberate
  grant — an open decision for that task, not something to grant early.
- `0009` (01.5.1-T3.1) pays the grant `0006`'s header promised the dispatcher:
  `select` on `public.outbox` plus `update (dispatched_at)` only — column-scoped
  on purpose, so `evidgate_app` can claim and stamp rows but still cannot
  rewrite `payload`, `task_type`, `org_id` or `idempotency_key` of a committed
  row. With that file applied, `has_table_privilege('evidgate_app',
'public.outbox','UPDATE')` stays false while the dispatcher runs as the app
  role; `select … for update skip locked` needs `select`, not table-level
  `update` (measured on the pinned postgres:18.6).
- T80's "every call audited" for `evidgate.purge_expired_idempotency` is met
  without `audit_log`, which is per-org (`org_id` NOT NULL and a per-org hash
  chain, 0015) while this purge is cross-tenant platform work: naming one org
  would take N per-org chain locks for a delete that spans N orgs. `0088` adds
  the platform-scope append-only `platform_sweep_audit` and the
  `evidgate.record_sweep_audit` definer that `evidgate_worker_sched` alone may
  execute; one row per fire carries the action, the number removed, the batch
  limit and whether the time budget stopped the drain. The handler still logs
  the same facts at Information (EventId 2322).

## Notes on the platform sweep audit (01.5.1-T6.2, `0088`)

- `platform_sweep_audit` is the platform-scope counterpart of `audit_log`, not a
  tenant audit table. It carries no `org_id` at all and is listed as `platform`
  in `contracts/rls-exceptions.txt`, next to `organization`, the platform
  identity tables and `ai_settings_template`. Per-org `audit_log` rows were
  rejected for this record: its `org_id` is NOT NULL and every row is
  hash-chained per org (0015), so a purge that deletes across every tenant would
  have to name one org and take that org's chain lock once per org touched.
- Append-only is enforced at two layers, and neither of them alone covers every
  statement. A guard trigger (`evidgate.platform_sweep_audit_append_only`)
  raises 23514 for UPDATE and DELETE of a row, the same guard 0064, 0072 and 0081
  ship. Row level security is the other layer, and it is where this table differs
  from those three: they also hand the owner a `for all … using (true)` policy, so
  the trigger is what refuses the owner there, while here the owner holds `insert`
  and `select` policies only — an UPDATE or DELETE as the owner changes zero rows
  and no row trigger ever fires (`0015`'s `audit_log` has the same owner
  read/insert shape). The trigger therefore covers the statements row level
  security does not filter: the superuser, and any future role granted an UPDATE
  or DELETE policy. Every runtime role's DML is revoked except the operator's
  `select`. TRUNCATE is not subject to row triggers; the only statement that
  empties the table is the test harness's reset, which runs as the table owner
  (`tests/Shared/RespawnCheckpoint.cs` truncates every table it finds and seeds
  nothing here, which is correct for an append-only audit table).
- There is exactly one writer: `evidgate.record_sweep_audit`, a `SECURITY
DEFINER` function owned by the migration role with a pinned empty
  `search_path`. It stamps `actor = 'evidgate_worker_sched'` itself and returns
  the new row's id; `evidgate_worker_sched` holds EXECUTE on it and no table
  privilege, `evidgate_app` holds nothing and has no policy, and
  `evidgate_operator` holds the `select` grant with no policy — the grant-gated
  read posture 0052:196-199 records for `healing_switch`, so the operator reads
  zero rows until 02.8.1's operator scope opens the grant.
  `scripts/check-rls.py` therefore needs no `DEFINER_AUDIT_EXEMPT` entry: the
  function's body inserts into a table whose name ends in `audit`, which is the
  lint's own per-call-audit signal.
- Known limit of the trail: each purge batch autocommits (every function call is
  its own transaction) and the audit row is written after the loop ends, so a
  hard process kill between a committed batch and that write leaves the removed
  rows unaudited — no in-process path can write that row. Failure and
  cancellation inside the handler are covered on a best-effort basis: the recovery
  write records what the fire had already removed, on a fresh connection within
  5 seconds, and is only logged if that write itself fails.
- Rollback is recorded in the file header. Dropping the table loses the sweep
  history only; no tenant row references it.

## Notes on the usage tables (12.3.1-T1, `0046`/`0047`)

- `0046`'s `usage_ledger_entry` is append-only by grant, not by trigger, and
  the grant binds the app role only: `evidgate_app` holds `select, insert` and
  nothing else, so a correction is an adjustment row (`adjustment_of` → the
  corrected row's `(org_id, id)`, the reason CHECK requiring a 1-2000 character
  reason) and the original row is never rewritten. The owner/migration role
  keeps `update` and `delete` for periods that hold no statement; `0092`
  refuses both for an issued period, for every role. `DELETE` is owner-path
  only; the `usage_ledger_entry_owner_backfill`
  policy is what lets that owner path (and a backfill) see the rows under FORCE
  row level security. That policy is the accepted `0004`/`0028` precedent —
  `for all to evidgate_owner using (true) with check (true)` — because FORCE row
  level security applies to the table owner too and the alternative,
  `BYPASSRLS`, is what DECISIONS F5 rejects.
- `0046` bounds the two numeric-ish columns the emitters cannot police alone:
  `usage_ledger_entry_quantity_check` (`adjustment_of is not null or quantity >=
0`) makes a negative quantity legal only on an adjustment row, and
  `usage_ledger_entry_unit_check` (`char_length(unit) between 1 and 32`) keeps
  `unit` a nonempty short label (PostgreSQL `char_length` counts characters, so
  a 32-character multibyte unit is inside the bound). Both are backstops for the
  domain rules of `RecordUsageBatch`, which answer 422 first, and the 32 is the
  contract's `IUsageLedger.MaxUnitLength`. Both bounds are additive to the
  feature plan §4, whose column list gives `quantity numeric not null` and
  `unit text not null` with no CHECK on either — recorded here and in the
  migration header, not read from the plan.
- `0047`'s `usage_rollup` is the recompute's upsert target, and it is the one
  place where the plan's `unique (org_id, project_id, period, metric)` needed a
  correction: a plain unique key treats every NULL `project_id` as distinct, so
  an org-level aggregate (support hours, tenant-wide limits) would be appended
  again on every recompute instead of updated. The index is therefore
  `usage_rollup_scope_key` over
  `(org_id, coalesce(project_id, '00000000-0000-0000-0000-000000000000'), period,
metric)` and the recompute declares exactly that expression as its `on
conflict` arbiter. The all-zero UUID cannot collide with a real project: ids
  are UUIDv7 (00 §7). `nulls not distinct` (0007/0039) would carry the same
  equality; the coalesce form is used so the arbiter names the null rule
  explicitly in the same expression the index is built on. `evidgate_app` may
  `update` only the derived columns
  (`total_quantity`, `total_amount`, `currency`, `row_count`, `gap_flag`,
  `computed_at`) — never the key it belongs to — and may not `delete`. The table
  is created `with (fillfactor = 80)` (P-2), additive to the plan §4, which gives
  no storage parameters: every row is an upsert target that is rewritten once per
  recompute, so leaving headroom in each page keeps the new tuple on the same page
  instead of fanning the table out over HOT chains.
- **Known gap, 12.3.1-T2.2 (T60).** `usage_ledger_entry.quantity` is
  `numeric not null`, the literal of the feature plan §4. T60 and the same plan's
  §7/§9 say `egress_gb` rows must carry `quantity null` with a reason until
  `IObjectStore` reports egress ("unavailable, never 0"). Both cannot hold for
  one column. `0046` keeps the plan's NOT NULL and records the conflict in its
  header; 12.3.1-T2.2 owns the resolution (a follow-up migration relaxing the
  column with a reason-required CHECK, or the plan dropping the null-quantity
  rule). Until then no null-quantity `egress_gb` row can exist — the column
  refuses it — while a numeric one can (a measured egress byte count is an
  ordinary ledger row), so AC8's "unavailable, never 0" is a read-path decision
  of the summary query (12.3.1-T6 / 09.7.1), not something this schema can
  express.

## Notes on the session routes (02.3.2-T2, `0048`)

- `session.expired_at` is the reporting half of the `active → revoked | expired` machine
  (00 §8.9) and nothing reads it on the request path: expiry stays DERIVED from
  `expires_at`/`absolute_expires_at` (`0045:381`), so the column is nullable with no
  default and no backfill, and a revoked row keeps it null. `session-cleanup` stamps it
  once per dead row and never re-stamps.
- The sweep deletes LEAF FIRST, and that is a data rule: `session.rotated_from` is the
  self-FK of `0041:146` with no `on delete` action, so a row a remaining row still
  references cannot be deleted at all. The delete skips any row with a referrer, which
  unwinds a rotation chain from its tip across calls instead of failing; the task loops
  bounded batches until a call comes back EMPTY (a short batch is not the stop signal,
  because one chain layer per call is normal), and `MaxBatchesPerFire` still bounds the fire.
- `session_cleanup` clamps its `p_now` to `clock_timestamp()`, so a caller can look back but
  never ahead: a future instant cannot stamp or delete a live row, and only moves the
  30-day cutoff forward.
- EXECUTE is scoped per function: `evidgate_app` for the four route statements,
  `evidgate_worker_sched` alone for `session_cleanup` (the `0043:208-211`
  `expire_pending_invites` posture). `SessionRoutesStore.CleanupAsync` therefore takes
  `IWorkerSchedDataSource`, not the app-role data source, and `AddSessions` registers that
  building block so a host without the task mechanism (the Api) can still resolve the
  store — there it is the fail-closed placeholder, and no Api path calls the sweep.
- No new index was added; `0048`'s header records the measurement reasoning (a partial
  index on a deadline, or on the nullable `expired_at`, would be rewritten by every idle
  slide or stamp, moving cost from a bounded sweep onto every authenticated request).
- Per-call audit rows for the other three routes (`session_list`, `session_revoke_current`,
  `session_revoke_others`) are NOT written, and that is now a recorded decision rather than a
  pending deferral: `0048` deferred them to 02.7.1-T2.2 with the other definers (its
  `lint: audit-deferred` line, D-S75-Q4), that receiver task is merged, and S122/F58 re-pointed
  the whole session family into `scripts/check-rls.py`'s `DEFINER_AUDIT_EXEMPT` — one exact
  qualified name each, with its reason: pre-tenant `auth.login`/`auth.link` written by
  `IdentityAuditWriter`; the lifecycle and privilege-change definers (`session_revoke_all_for_user`,
  `session_require_rotation`) because the calling org-scoped command's own `[AuditedAction]` row
  (`membership.remove`, `membership.update` or a role change) already covers the effect they
  cause; a `security_event` for self-service revokes under D-S102-Q3 (the table exists since `0053`;
  its emitter is an open receiver); or a T80 sweep observed via the task row). The ADMIN revoke is
  not exempt: `0050` has
  `session_revoke_one` append its own `auth.session_revoke_admin` row inside the same
  transaction, so the revocation and its record commit or roll back together, and `0051` keeps
  that while adding the ids. The "a definer
  cannot extend a hash chain" reasoning of `0048`'s header and of its `lint: audit-deferred`
  entry holds only where the RFC 8785 canonical fields cannot be reproduced in SQL; `0050`'s
  header names the three C# sources it mirrors (`AuditHashing.CanonicalFields`,
  `JsonCanonicalizer`, `AuditSql.AdvisoryLock`/`LockTimeout`) and is verified by the existing
  `AuditChainVerifier`, never by a second hashing implementation.

## Notes on the revoke's correlation ids (F58, `0051`)

- `session_revoke_one` is now the SIX-argument definition: 0050's four arguments plus
  `p_request_id text default null` and `p_trace_id text default null`. `drop function`
  (required — a signature change cannot be `create or replace`) discards the ACL, so `0051`
  re-states it: `revoke all ... from public`, `grant execute ... to evidgate_app`. Exactly one
  `session_revoke_one` exists in the catalogue; the four-argument one is dropped, not left as an
  overload.
- **Deploy order: migrate before app.** The defaults keep the old four-argument call binding, so
  an already-running API keeps working the moment the file is applied. The new build binds six
  arguments, so deploying it before the migration answers `42883` on every administrative revoke:
  apply `0051`, then deploy.
- The ids are untrusted input and are validated inside the definer: the request id only in
  `CorrelationNames.IsSafeRequestId`'s shape (`^[!-~]{1,128}$`, visible ASCII, 1-128 —
  `CorrelationNames.cs:53,70-88`), the trace id only as 32 lowercase hex digits that are not the
  all-zero (W3C-invalid) value. An unacceptable value is NULLED — never an error, never a
  refusal — so a malformed correlation id can neither block a revocation nor steer the chain.
- The validated ids reach BOTH the row's `request_id`/`trace_id` columns and the canonical string
  the chain hashes, in the spelling the C# writer produces: a JSON string (`to_jsonb(<text>)::text`,
  which escapes `"` and `\` per RFC 8785 for the accepted ASCII) or the literal `null`. So the
  rows an upgraded definer writes verify with `AuditChainVerifier` next to the application's own
  rows, and the 0050 rows keep `null` ids and keep verifying.
- `0051` is idempotent (`drop function if exists` + `create or replace function` + re-stated
  grants) and touches no data. Rollback is the reverse file: drop the six-argument definition and
  re-state 0050's four-argument one (`0050:108-290`), with the OLD application build in place
  first; rows already written keep their ids.

## Notes on `healing_switch` (08.6.3-T1, `0052`)

- One row per scope, and the scope IS the identity: `healing_switch_system_key (scope) where scope =
'system'`, `healing_switch_tenant_key (org_id) where scope = 'tenant'` and
  `healing_switch_project_key (org_id, project_id) where scope = 'project'`. The resolver reads
  `where scope = 'system' or (org_id = <org> and scope in ('tenant','project'))` and takes the most
  restrictive row (`disabled` > `shadow` > `enabled`); with no row at any scope it resolves to
  `shadow` (the V1 posture: shadow healing that never applies), which is a resolver rule, not a
  stored value — this file inserts nothing.
- `mode` is a closed vocabulary and `'unavailable'` is deliberately NOT in it: availability is a
  runtime observation of a dependency (`dependency_health`, 08.6.3 §5), never something an operator
  stores. `healing_switch_mode_check` refuses the value at the database, so a caller cannot widen the
  vocabulary by skipping the route's validation.
- The tenant-less `scope = 'system'` row (`org_id IS NULL`) is why the table is listed in
  `contracts/rls-exceptions.txt` as `catalogue`: its read policy is the documented all-org read shape
  (`org_id IS NULL OR org_id = evidgate.current_org_id()`), which the boot self-check
  (`permissive_policy_unscoped`) accepts only for that kind. The write policy is the plain tenant
  predicate, so a tenant transaction reads the system row but cannot touch it: an app-role UPDATE of
  it affects zero rows, a DELETE is a privilege error (no DELETE grant exists), and an INSERT with
  `org_id` NULL fails the WITH CHECK (`42501`).
- The system row's only writer is `evidgate.healing_switch_set_system` (`SECURITY DEFINER`, pinned
  `search_path = ''`, EXECUTE to `evidgate_app` alone, and exempt from the per-call audit row because
  `audit_log` is chained per org and this row has no org). It upserts and returns the stored row,
  refuses a mode outside the three with `22023`, survives a concurrent first write by re-running its
  update on the `unique_violation`, and — because it runs with `evidgate_owner`'s rights, which row
  level security does not confine — refuses a call made from inside a tenant transaction with `23514`
  before it touches a row. What attests a system write instead of an audit row is the operator route
  `POST /internal/operator/healing/switch` (behind 02.8.1's fail-closed `RequireOperatorFilter`),
  which writes a structured operator log event (mode, set_by, version — never the reason text) on
  every write, plus the `platform_security_event` row that is still owed: `0053` ships
  `security_event`, and its `org_id` is NOT NULL, so a platform-scope (no-tenant) write has no
  row — D-S137-OWNER (DECISIONS §8.2, decided 2026-10-29) puts such an event in that separate
  table, never a nullable `org_id`; table and emitter are still owed — neither exists yet.
- The app role holds `select`, `insert (id, scope, org_id, project_id, mode, reason, set_by, at)` and
  `update (mode, reason, set_by, at, updated_at, version)`: INSERT is column-level on purpose, so a
  caller cannot name `created_at`, `updated_at` or `version` and backdate a switch change or pin its
  concurrency token. A switch's identity (`id`, `scope`, `org_id`, `project_id`) is unwritable and
  there is no DELETE at all, so a tenant can move its own switch between
  `enabled`/`shadow`/`disabled` and nothing else.
- `reason` is a free text of at most 2000 characters, counted by `char_length` — code points, the
  same unit the routes count — and an empty string passes that CHECK (the routes refuse an empty
  `reason` themselves, 422 `request_invalid` `reason: empty`, so nothing empty arrives through them).
  The column is a stored justification, not a control input: the resolver never reads it.
- Rollback: `drop function if exists evidgate.healing_switch_set_system(text, text, uuid); drop table
if exists public.healing_switch;` plus the `contracts/rls-exceptions.txt` line, in the same change.
  The table holds configuration only.

## Notes on `evidence_revision` (05.3.2-T5, `0049`)

- `0049`'s `evidence_revision` is append-only by grant, not by trigger:
  `evidgate_app` holds `select, insert`, and the `revoke update, delete`
  sits in the same file, so a rewrite is `42501` before any trigger or
  policy sees the row (`0028`/`0034`/`0046` precedent). `evidgate_operator`
  keeps `select` only (no policy until 02.8.1, TL T76/D1) and
  `evidgate_worker_sched` holds nothing.
- `revision_no` is gap-free, not merely unique: the BEFORE INSERT trigger
  `guard_evidence_revision_insert` takes the run row `for no key update` and
  refuses any value other than `max + 1` (1 for the first) with `23514`, so
  two concurrent inserts of one run serialise on the run row instead of
  racing into a unique violation.
- Lock order is run first, in the blocking mode: every writer takes the `run`
  row `for no key update`, THEN inserts the `evidence_revision` row, then
  moves the pointer, all in one transaction. The insert trigger re-takes that
  same lock, which is a no-op only for a holder already in that mode: a caller
  holding `for share` alone is upgraded, and two such callers can deadlock
  (`40P01`), so the 05.3.2-T2/T3/T4 reconciler and `LateEvidenceRevisionTask`
  must take `for no key update` on the run before any other read of it.
  `FinalizeShardCommand` (`OrchestratorSql.ShareLockRunForFinalize`) and
  `RunEventScopeReader` read the run `for share` today and must not be chained
  with an evidence insert in one transaction. With the run taken first, an
  inserter cannot deadlock against 05.3.1's transition, which also locks `run`
  first; the reconciler must not lock an `evidence_revision` row before the
  run.
- The pointer is four pieces: `run_current_evidence_revision_fk` (the
  composite FK `0036` deferred — NULL stays legal, MATCH SIMPLE, so another
  tenant's revision is structurally impossible), the
  `update (current_evidence_revision_id)` column grant so the reconciler can
  move it, `run_evidence_pointer_guard`, which accepts only the LATEST
  revision of the SAME run, and `run_evidence_pointer_insert_guard`, which
  refuses a non-NULL pointer on INSERT that resolves to a revision visible in
  the caller's org (`23514`: a fresh run has no revisions, and the composite FK
  alone would accept another run's revision of the same org). A pointer that
  resolves to nothing visible (a missing id or another org's revision, hidden
  by RLS) is left to the composite FK's `23503`, which is the structural
  backstop for the cross-org case. Clearing a set pointer is refused (`23514`)
  except for `current_user = 'evidgate_owner'`: the erasure sweep must clear
  the pointer, then delete the revisions, then delete the runs, because the
  `run` <-> `evidence_revision` FK cycle has no ON DELETE action. Both guards
  run with invoker rights, so their reads go through the caller's RLS scope;
  `GetRun` already selects the column and needs no change.
- The pointer is the latest revision only WHEN IT IS MOVED. The guards check
  the value they are given, so a writer that commits the insert and the
  pointer move in two transactions leaves the pointer one revision behind in
  between, and indefinitely if the second transaction never runs. Keeping both
  in one transaction closes that window: they commit or roll back together, so
  a crash leaves neither a revision without its pointer move nor a stale
  pointer behind.
- `missing[]`'s code list is a CHECK over the closed 00 §8.5 list (`<@`,
  `setup_error` included), so a new reason code is a migration, not a code
  change; a multi-dimensional array is refused (`array_ndims(missing) is null
or 1`, wrapped in a `CASE` because `array_position` raises `0A000` on a
  nested array and CHECK term order is not guaranteed; duplicates are
  tolerated); `completeness = 'complete'` requires
  `missing = '{}'` (AC4), while the converse is the reconciler's rule. An
  incomplete row may carry an empty `missing[]`, and `outcome` is not tied to
  `completeness` (only its value set is constrained), so a reader keys on
  `completeness` alone and never infers it from `missing` or `outcome`.
- Idempotent like `0025`/`0027`/`0028`/`0046`: `if not exists` / `drop … if
exists` and a catalog check around the FK add, so a re-run is a no-op; one
  file runs in one transaction.

## Notes on `security_event` (11.5.1-T5, `0053`)

- Shape: `id uuid primary key` (a UUIDv7 the emitter picks), `org_id uuid not null`, `project_id uuid`
  (null = the event belongs to no project), `type text not null`, `severity text not null`,
  `actor jsonb not null`, `details jsonb not null default '{}'`, `request_id text`,
  `created_at`/`updated_at timestamptz not null default now()` and `version int not null default 1`.
  `unique (org_id, id)` is the target of any later composite tenant FK; nothing references the table
  yet, so `0053` adds no foreign key.
- `type` and `severity` are closed vocabularies — `auth_failure`, `cross_tenant_probe`,
  `secret_scanner_alert`, `kill_switch_used`, `support_access`; `info`, `warning`, `critical` — owned
  by `docs/security/security-event-baseline.md` and mirrored by the route's `Types`/`Severities`
  arrays and the OpenAPI description, and deliberately NOT by the database: no CHECK, no enum. A new
  type is a taxonomy change first (11.1.1-T4.1), and a CHECK would turn every addition into a
  migration; the cost is that the database cannot refuse a value no reader knows.
- `actor` is the closed `{kind, id}` object of whoever caused the event. `details` carries ids, hashes
  and counts only: never a raw payload, a secret or free-text reason. Neither rule is enforced in
  SQL, so an emitter that writes a payload is a defect its own review must catch (11.5.1 §8, S3).
- RLS is the ordinary tenant shape: `ENABLE` + `FORCE ROW LEVEL SECURITY`. `tenant_isolation` is the
  tenant policy — `org_id = evidgate.current_org_id()` in `USING`, applied as `WITH CHECK` too, and with
  no `TO` clause it applies to PUBLIC, so the app role reaches only its own scope. That PUBLIC scope is
  closed by `0055`, which re-creates the policy `TO evidgate_app` (notes at the end of this file); the
  predicate and the app role's behaviour are unchanged. `security_event_owner_backfill`
  is the house second policy (`FOR ALL TO evidgate_owner USING (true) WITH CHECK (true)`,
  `0004`/`0005`/`0028`/`0046`/`0049`/`0052` precedent): `FORCE` applies to the owner as well, so a
  migration or fixture write would otherwise be refused. It names `evidgate_owner` only and grants the
  app role nothing. The table is absent from `contracts/rls-exceptions.txt` on purpose: `org_id` is NOT
  NULL, so there is no NULL-org read row, and the boot self-check sees a plain scoped tenant policy.
- Two indexes, one per read shape. `security_event_org_created_idx (org_id, created_at desc, id desc)`
  serves the unfiltered page and the `from`/`to` window: those reads filter on `org_id` alone and
  keyset on `(created_at, id)` descending, so the page is index-ordered (P3/P4).
  `security_event_list_idx (org_id, project_id, type, severity, created_at desc, id desc)` narrows a
  read that binds all three filter columns: those equalities come first and the cursor tuple follows,
  so an index scan returns the page already ordered. Two planner choices still sort, legitimately: a
  bitmap scan (cheaper for a small selective page, and it keeps no order) and a partial bind on the
  three filters (an unbound column precedes `created_at` in the key). The plan test explains the
  ordered path. An emitter inserts `insert into public.security_event (id, org_id, project_id, type, severity, actor, details, request_id)` with `org_id` from the tenant scope, inside its own tenant transaction, and needs no definer, no trigger and no outbox row.
- Append-only by grant, the way `0049`'s `evidence_revision` is: the table rides `0001`'s default
  privileges, so `evidgate_app` starts with full DML, and `0053` closes with
  `revoke update, delete, truncate on public.security_event from evidgate_app;`. `select` and `insert`
  remain — exactly what an emitter needs: the application role can record an event and read it back, but
  cannot rewrite or remove one after the fact. The reason: a security record an ordinary tenant request
  could edit is not evidence, and no retention sweep exists yet, so nothing legitimate updates or deletes
  a row today. (A future sweep, if any, is a definer task of its own, like `0015`'s purge.)
  `evidgate_operator` kept `0001`'s default `select` until `0055` revoked it: with the policy applying
  to PUBLIC, that grant let an operator session set `evidgate.org_id` and read any tenant's events
  (notes at the end of this file).
- `updated_at` and `version` belong to the database: `security_event_set_updated_at_and_version` is the
  `0004` convention trigger (`BEFORE UPDATE … FOR EACH ROW`, `public.set_updated_at_and_version()`), so a
  privileged backfill stamps the time and increments `version`. No route writes them — the app role may
  not UPDATE at all (the revoke above) — and a reader must never treat `version` as a concurrency token.
- Platform-scope events do NOT fit: `org_id` is NOT NULL, so neither the NULL-org system healing
  switch (`0052`, 08.6.3-T1) nor the verifier fault (G8, 02.7.1 AC6) has a row here. D-S137-OWNER
  (DECISIONS §8.2, decided 2026-10-29) settles where they go: a separate `platform_security_event`
  table, never a nullable `org_id` here; that table and its emitter are still owed and recorded in
  the 11.5.1 plan Notes and the carried row "Platform security event table (D-S137-OWNER)".
- Rollback: `drop table if exists public.security_event;` — the two policies, both indexes and the trigger
  go with it, and nothing else references the table.

## Notes on `healing_llm_call` / `healing_llm_budget` (08.5.1-T1.1, `0054`)

- Two tables in one file, because the recorder and the budget gate are one command's transaction
  (08.5.1-T1.4): `healing_llm_call` is the ledger of every provider ATTEMPT and `healing_llm_budget`
  is the rolling daily cap a project consumes before a call is placed. Both are new in this story, so
  nothing binds to them before the file is applied (**migrate before app**).
- `healing_llm_call` shape: `id uuid primary key`, `org_id uuid not null`, `project_id uuid not null`,
  `incident_id`/`candidate_id uuid` (nullable), `purpose text not null`, `model text not null`,
  `prompt_version text not null`, `tokens int not null default 0`,
  `cost numeric(12,6) not null default 0`, `status text not null`, `attempt int not null default 1`,
  `redaction_report_hash text`, `created_at timestamptz not null default now()`, plus the 00 §7
  convention columns `updated_at timestamptz not null default now()` and
  `version int not null default 1` (with `healing_llm_call_version_check`, the shape `0052` gives
  `healing_switch`). One row per ATTEMPT, not per invocation: AC1's schema-violation retry and AC2's
  timeout abort are facts about one provider call, so attempt 1 and attempt 2 of a failing
  invocation are two rows. `attempt` is the ordinal inside one invocation and is in no unique key
  (two invocations of one incident both have an attempt 1).
- The ledger is append-only by GRANT, not by shape: no UPDATE and no DELETE for the application role,
  and `created_at`/`updated_at`/`version` are all outside its column-level INSERT. The 00 §7 audit
  columns and the shared `set_updated_at_and_version` trigger exist because §7 requires them on every
  table (the convention scan enforces it), and they are inert here: no app statement names them, so
  they stay at their defaults and the trigger only fires if a privileged backfill ever moves a row. A
  row is written once, with the status the attempt ended in (the recorder inserts after the attempt
  ends), so nothing has to be corrected in place. `tokens`/`cost` are the loss-free replacement for
  the payload, and the budget and the cost report sum them.
- AC6 (S3) is a column-count rule here: there is NO secret, API-key, prompt-text, model-response or
  payload column at all, only `redaction_report_hash` (a hash of the 08.5.3 report, nullable until
  that task lands) and the model/prompt-version labels. The schema test pins the exact column list,
  so an added content column fails a test instead of passing review.
- Attribution (AC4, AC7, T30): `project_id` is NOT NULL on both tables — every call is attributable
  to a project and therefore to a tenant, and it is the column the budget and the cost report read.
  `purpose` is closed: `authoring_generation` (13.3.1-T2's generation, a project generation and not
  an incident), `triage_hypothesis` (08.2.2) and `candidate_generation` (08.5.4).
  `healing_llm_call_authoring_attribution_check` keeps an authoring row free of incident and
  candidate; `healing_llm_call_incident_required_check` makes every other purpose name its incident;
  `healing_llm_call_candidate_incident_check` keeps a candidate inside an incident-scoped call (it is
  implied by the other two and kept so a future purpose cannot introduce the shape by omission).
- `status` is closed: `ok`, `timeout`, `llm_schema_violation`, `budget_exceeded`, `error` — the same
  five values 08.5.1-T1.2's seam constants carry. The plan §4 shorthand `schema_violation` is not
  storable; the retry outcome is `llm_schema_violation`.
- DEFERRED FOREIGN KEYS: `incident_id` and `candidate_id` carry NO key yet, because `incident` and
  `healing_candidate` do not exist. The migration that creates each table owes the composite
  `(org_id, incident_id) → incident (org_id, id)` and `(org_id, candidate_id) → healing_candidate
(org_id, id)` keys, so a call can only ever name an incident/candidate of its OWN org — the same
  reason `(org_id, project_id) → project (org_id, id)` is composite today. Until then the
  attribution CHECKs still bound the row and only application code could write a dangling id.
- Keys and indexes: `unique (org_id, id)` is the composite tenant-FK target every business table
  declares (TL T3). `healing_llm_call_project_created_idx (org_id, project_id, created_at)` serves
  the budget-window sum and `healing_llm_call_project_purpose_created_idx (org_id, project_id,
purpose, created_at)` the per-purpose cost report; both are range scans over a window, not keyset
  pages, so `created_at` is ascending. The project reference cascades on delete, as 0052 does: a
  project row is hard-deleted only by the tenant-erasure path (06.4.4, and the app role holds no
  DELETE), and a ledger or budget row must not block that delete with a `23503`.
- `healing_llm_budget` shape: `id`, `org_id`, `project_id`, `period text not null`, `period_start
date not null`, `period_cap_cost numeric(12,6)`, `period_cap_tokens int`, `used_cost numeric(12,6)
default 0`, `used_tokens int default 0`, `created_at`/`updated_at`/`version`, all NOT NULL.
  `healing_llm_budget_period_key unique (org_id, project_id, period, period_start)` IS the
  atomic-consume target of AC3: T1.4's hard stop is one `update … set used_cost = used_cost + @cost,
used_tokens = used_tokens + @tokens where org_id = … and project_id = … and period = 'daily' and
period_start = … and used_cost + @cost <= period_cap_cost and used_tokens + @tokens <=
period_cap_tokens returning id`, whose zero-row result means no call is placed (the `healing_quota`
  T32 pattern). No consumption code ships in this slice — the key and the column grants are the plan
  that statement needs. `period` is `'daily'` alone: a second value is a new value in the vocabulary
  and a migration, which is what T1.7's reset schedule and the consume statement both spell.
  `period_start` is a `date` because the boundary is a calendar day the caller resolves.
- RLS is the ordinary tenant shape on both tables: `ENABLE` + `FORCE ROW LEVEL SECURITY`,
  `tenant_isolation` as `org_id = evidgate.current_org_id()` in USING and as WITH CHECK, declared
  without `TO` so it applies to PUBLIC — `0055` re-creates both policies `TO evidgate_app`, with the
  same predicate and the same app-role result (notes at the end of this file) — plus the house
  `_owner_backfill` policy (`FOR ALL TO
evidgate_owner USING (true) WITH CHECK (true)`) that `FORCE` makes necessary for a migration or
  fixture write. Neither table is in `contracts/rls-exceptions.txt`: `org_id` is NOT NULL on both, so
  there is no NULL-org read row and the boot self-check sees a plain scoped tenant policy. There is
  no `SECURITY DEFINER` on either table — the tenant write path is a plain app-role statement inside
  the caller's tenant transaction (00 §5.5 C6 prefers a grant to a definer).
- Grants (the revoke first, because `0001`'s default privileges hand `evidgate_app` full DML):
  `healing_llm_call` = `select` + `insert` of exactly its thirteen writable columns (no `created_at`,
  no `updated_at`, no `version`, so an attempt can neither be backdated nor carry a caller-chosen
  token) and nothing else. `healing_llm_budget` = `select` + `insert` of
  the five identity/period columns (`id`, `org_id`, `project_id`, `period`, `period_start`) + `update`
  of exactly the two columns the consume and reset statements move (`used_cost`, `used_tokens`) — two
  columns, not the four-plus-two an earlier revision of this note counted. The identity columns and
  the period stay unwritable, so a consume cannot re-target or backdate the row it matched, and
  neither table has a DELETE. `evidgate_operator` kept a read-only `select` (TL T76) until `0055`
  revoked it — that grant under a PUBLIC policy could read any tenant's ledger and budget rows — and
  `evidgate_worker_sched` holds nothing — the gateway runs in a tenant context, never as a sweep.
- THE CAP WRITER IS OWED, NOT GRANTED: `period_cap_cost`/`period_cap_tokens` are in neither the
  app-role INSERT nor its UPDATE grant, because a tenant transaction able to write either one could
  raise its own ceiling. Both caps are NOT NULL, so the residual app-role INSERT (the five
  identity/period columns) cannot complete a row either: it fails `23502` on `period_cap_cost`, which
  is the intended state and not a gap. The row is provisioned by the OWNER/definer path owed to
  `08.5.1-T1.4` (the budget gate and its atomic hard stop) and `T1.7` (the reset schedule), tracked as
  the carried row `healing_llm_budget cap writer owed (S145)`. Until that path lands no budget row
  exists, so nothing can be consumed — the hard stop itself is T1.4's to implement, not this
  migration's.
- `updated_at`/`version` are outside the app-role grant on purpose and the trigger still runs:
  `set_updated_at_and_version()` (`0004`) is invoker-rights plpgsql (no `SECURITY DEFINER`) with
  EXECUTE granted to `evidgate_app`, and PostgreSQL checks column privileges against the columns a
  statement NAMES, never against the columns a trigger assigns to NEW. `0039`'s `feature_node` is the
  exact precedent — it carries both the `version` column and this trigger while its app-role grant
  (`update (parent_id, kind, title, position, deleted_at)`) leaves `updated_at`/`version` out, as
  `0027`'s `waiver` and `0028`'s `artifact` also do. A consume that sets only
  `used_cost`/`used_tokens` therefore still stamps `updated_at` and increments `version`, while the
  caller itself can never write the token it is validated against.
- Both tables carry the trigger, and on `healing_llm_call` it is INERT by design: 00 §7 (`M1W3-01`)
  requires it on every table with a `version` column, so the convention scan cannot be satisfied by
  the columns alone, but no statement any role may issue updates a call row (there is no UPDATE grant
  at all). Its `updated_at`/`version` therefore stay at the defaults `0054` gives them; the trigger
  exists for the shape and only fires if a privileged backfill ever moves a row.
- Rollback: `drop table if exists public.healing_llm_budget;` then
  `drop table if exists public.healing_llm_call;` — the policies, indexes, the trigger and the grants
  go with them, and both tables hold derived telemetry (calls made, budget consumed), so a rollback
  loses cost attribution history and nothing that the provider's own billing cannot re-derive.

## Tests and fixtures

Test migration directories live with their test project
(`tests/Migrator.IntegrationTests/Fixtures/`), never here: the repository's
`migrations/` is the production history and must contain only real changes.
`tests/Isolation.Tests` proves the tenancy contract by applying these files
through the real runner against a throwaway PostgreSQL 18 container.

## Notes on tenant policy roles (`0055`)

- Why the file exists: `tenant_isolation` reached public.security_event (`0053`) and
  public.healing_llm_call / public.healing_llm_budget (`0054`) without a `TO` clause, so PostgreSQL
  applied it to PUBLIC — every role. `evidgate_operator` held `SELECT` on all three (from `0001`'s
  default privileges and, for the two LLM tables, explicitly at the end of `0054`) and a role may
  `set evidgate.org_id` itself, so an operator session could read any tenant's security events, call
  ledger and budget counters. No application path read these tables as the operator — the tenant
  routes and the recorder run as `evidgate_app` — so the grant bought no read path, only the exposure.
- What changed: all three policies are dropped and re-created as `FOR ALL TO evidgate_app` with the
  same predicate (`org_id = evidgate.current_org_id()` in `USING`, the same expression in
  `WITH CHECK`; `0053` declared `USING` only, and a policy's `WITH CHECK` defaults to its `USING`, so
  the app role's behaviour is identical), and `revoke all on public.<table> from evidgate_operator`
  runs on each. The table-level revoke is the whole of it because no column-level grant to the
  operator exists on those tables. The statements are `drop policy if exists` + `create policy` +
  a repeatable `revoke`, and the file has no down migration. The policy keeps its `tenant_isolation`
  name — the house policy naming rule's `<table>_app_tenant` is the template for a table this
  repository creates from now on — because this file corrects the role clause of one existing policy,
  and a rename would split that policy's history in two and break the lint's exact
  `(file, policy, table)` exemption keys.
- What did NOT change: `0053` and `0054` are applied files and stay byte-identical (the runner refuses
  a checksum mismatch); their notes above are kept as the history of what those files did, with the
  operator sentences marked as superseded here. `ENABLE`/`FORCE ROW LEVEL SECURITY`, the
  `_owner_backfill` policies, the app-role grants, `contracts/rls-exceptions.txt` and `0001`'s role
  definitions are untouched, and no privilege is granted by this file.
- The default privileges still hand `SELECT` to `evidgate_operator` on every table `evidgate_owner`
  creates in `public`; `0055` deliberately does not change them, because some tables are granted to
  the operator on purpose — `schema_migration` (`0001`), and `0003`'s probe table carries an
  `rls_probe_operator_read` policy — and a default-privilege change would silently rewrite that
  decision for every future table instead of deciding it once per table. A new tenant table is safe
  only when its own file names the app role in its policy and decides the operator's grant
  explicitly — revoke it, or add a `TO evidgate_operator` read policy whose predicate compares
  `org_id` to something the session cannot set (`0003`'s `rls_probe_operator_read` reads the session
  on purpose: the probe table exists to show that RLS filters a role that picks its own tenant).
  `scripts/check-rls.py` now enforces both halves: `policy_no_role`
  rejects a `create policy` (or `alter policy`) whose roles are absent, `public`, or a session
  pseudo-role such as `current_user`, and `operator_select_no_policy` rejects a business table whose
  effective policy admits the operator (not role-scoped, or scoped to a role the operator is a member
  of) while the operator still holds `SELECT` and no `TO evidgate_operator` policy confines it. The only
  exemptions are the three superseded `tenant_isolation` statements of `0053`/`0054` (exact
  `(file, policy, table)` entries in `POLICY_TO_EXEMPT`), and an exemption is honoured only while the
  replayed schema's effective policy for that table and name is a later definition that names
  `evidgate_app` — which is exactly what `0055` supplies, so deleting its `create policy` statements
  turns the exemptions back into findings. The second list, `OPERATOR_GATE_EXEMPT`, accepts one operator predicate the text lint cannot
  judge — keyed by the exact `(file, policy, table)` the replay leaves in place, and only while
  that statement is not an open `using (true)`: `0003`'s `rls_probe_operator_read`, for the
  reason it carries.
- Deployment: migrate before app, and the file takes an exclusive lock on three tables that live
  traffic writes, so it sets `lock_timeout = '5s'`; that timeout bounds each lock wait, not the file
  as a whole, and the runner applies the file in one transaction, so its three table locks are held
  together until it commits — apply it while Healing traffic is idle. Exit 3 means "apply again
  while the table is quiet", not a defect. Rollback restores nothing and needs to restore nothing:
  re-granting `SELECT` to `evidgate_operator` without a `TO evidgate_operator` policy still reads
  zero rows, and a file that re-created the policies without `TO` would fail the lint.

- How far `check-rls` reads a migration: a policy, grant, revoke or table statement written inside
  `do $body$ … $body$` (any tag) or an `execute '…'` string runs at migration time, so the lint replays
  it in execution order and reads an `execute` argument written as `'…'`, `E'…'` or `$tag$…$tag$`.
  SQL it cannot read from the file is a finding, not a pass: `embedded_dynamic` reports an `execute`
  of a variable and an `execute format(…)` whose template builds DDL, because the arguments could
  change the table or the role.
- Conservative by design, in both rules: a column-level `revoke` removes no table privilege and a
  `revoke grant option for` removes no `SELECT`, so both leave the operator's table `SELECT` counted;
  an operator policy's predicate is read as text, so a predicate that never compares `org_id`
  (`org_id is not null`, a role check) is a finding, while one that compares it to a value, a
  subquery or a function call counts as a gate (the lint cannot tell whether that table is
  operator-writable or that function checks a scope); and a `do` body nested past three levels is
  reported rather than recursed.

## Notes on the plan-coverage reason (`0056`)

- Why the file exists: `0049` closed the `missing[]` vocabulary at the seven codes the event
  comparison and the artifact freeze can name. The reconciler also decides completeness from the
  run's plan — a `planned_execution` with no recorded `case_attempt` never reported a status — and
  the code for it, `missing_result`, had to enter the CHECK or the revision insert would fail 23514
  and the attempt would be retried until the queue dead-lettered it.
- What changed: `evidence_revision_missing_check` is dropped and re-created with the same predicate
  and the same `CASE`/`array_position` shape, over an array literal with `missing_result` appended.
  The dimension guard and the null-element guard are copied verbatim: a CHECK's term order is not
  guaranteed, and `array_position` raises `0A000` on a multi-dimensional array, so the dimension test
  must run and short-circuit first.
- Why `not valid` + `validate`: the row scan becomes its own statement, so a failure names the phase
  that failed, and the shape matches the three-step form `0031` used for its deferred foreign keys.
  It buys **no** lock relief here: the migrator applies one transaction per script
  (`WithTransactionPerScript`, `Src/Evidgate.Migrator/MigratorRunner.cs`), so the ACCESS EXCLUSIVE the
  `drop`/`add constraint` takes is held until the file commits and the `validate constraint` scan runs
  under it — readers of `evidence_revision` wait for the scan, and `lock_timeout = '5s'` bounds only
  the wait to acquire, never the hold. Both phases sit inside that one transaction, so no reader ever
  sees an unvalidated constraint. Every row of the old list is a member of the new one, so the
  validation cannot fail on existing history.
- What did NOT change: `0049` stays byte-identical (the runner refuses a checksum mismatch) and its
  table, trigger, pointer FK, grants and index are untouched — this file only replaces one CHECK.
  Its notes above keep describing `0049`; the code list they quote is superseded here.
- Deployment: migrate before app. The literal is additive in both directions — an old application
  never writes `missing_result` and the widened CHECK accepts every code it does write — so the only
  order that fails is an application writing the new code before this file has run. The file holds an
  exclusive lock on one live table from its first `alter table` to its commit — acquisition is bounded
  by `lock_timeout = '5s'` (exit 3 means "apply again while the table is quiet", not a defect), the
  hold is not, so apply it in a quiet window rather than relying on the timeout to shorten it. Rollback needs to restore nothing, but a code rollback after rows
  name `missing_result` would refuse those rows under a narrower CHECK, which is why there is no down
  migration.

## Notes on the collection-deadline scan (`0056`)

- Why the function exists: a reconcile is enqueued only by the finalize that closes a producer slot,
  and the attempt itself compares `collection_deadline_at` with the database clock. A run whose last
  shard never finalizes therefore gets no attempt and stays `collecting` past its deadline, with no
  outbox row and no platform path that looks at it again. The missing piece is a periodic scan, and the
  platform sweeps run as `evidgate_worker_sched`, which `0031` grants no privilege on `public.run`
  (and which has no system GUC to read around row level security). `evidgate.audit_org_ids` (`0015`) is
  the same shape for the audit walk: the sweep role reaches one owner `security definer` function that
  projects only the identifiers it needs, and every write it then performs runs in the tenant's own
  scope as `evidgate_app`.
- What it exposes: `(org_id, run_id, collection_deadline_at)` for the rows of `public.run` whose
  `state` is `collecting` and whose `collection_deadline_at` is at or before `now()` — nothing else, no
  business column, no event, no plan. `running` is excluded on purpose: the reconcile the sweep queues
  refuses every state but `collecting` (it gates on the state before it reads the deadline), and only a
  finalize moves `running -> collecting`, so a queued attempt for a `running` run could never do
  anything while its key — one per run — would mark that run's deadline attempt as spent. The run this
  sweep exists for is the one whose shard never finalizes, and that run is stuck in `collecting`.
  Four properties are part of the contract:
  the deadline is compared by the database (a caller cannot widen the window, and the clock is the one
  the triggered attempt will use); the scan is keyset-paged on `(org_id, id)`, ordered on the primary
  key's tenant prefix then the id, so a page boundary can neither repeat nor skip a run whatever else
  commits meanwhile; the row limit is clamped inside the body (`1..1000`, default `100`), so a caller
  cannot ask for the whole table; and the body is `stable`, one snapshot per call. `set search_path = ''`
  and a schema-qualified relation keep the definer body immune to a caller's `search_path`.
- The index: `run_collecting_idx` on `public.run (org_id, id)` `where state = 'collecting'`. The scan seeks
  and orders on exactly that pair inside one state, while the table keeps every finished run forever, so a
  partial index keeps the seek proportional to the runs a sweep can name instead of the run history. It is
  reached through the definer function alone, so it needs no grant; `create index` runs inside the migrator's
  per-script transaction, which is why it is not `concurrently` — the SHARE lock it takes lets readers
  continue and queues inserts and updates behind it, under the file's `lock_timeout`.
- Grants: `security definer` on `evidgate_owner` (the posture of every sweep helper — the owner is the
  only role with a policy-free view, and `scripts/check-rls.py` audits the body), `public` revoked,
  `EXECUTE` granted to `evidgate_worker_sched` alone. `evidgate_app` and `evidgate_operator` cannot call
  it; their path to a run is the tenant routes. The function is read-only, so it is exempt from the
  role-scoped-policy and operator-gate rules the same lint applies to a table: it takes no lock on
  `public.run` beyond the reader's and writes nothing.
- How `check-rls` reads it: the new entry in `DEFINER_AUDIT_EXEMPT` names this function and the reason
  its unqualified body reference is not a finding (the relation is `public.`-qualified and the function
  names no `join`/`update` target at all); `tests/Isolation.Tests/Rls/ResolverTests.cs` pins the same
  decision in its owner-definer allow-list, so deleting either the function or its grant turns the
  other list into a finding rather than a silent pass.
- Deployment: migrate before app. Nothing existing calls the function — it is inert until the Worker
  that scans is rolled out — and the statements are catalog writes on a function no other session has
  executed yet, so `lock_timeout = '5s'` is the only contended wait. `create or replace` + repeatable
  `revoke`/`grant`, so a re-run is a no-op in substance, and there is no down migration: dropping the
  function would make the sweep fail loudly instead of silently skipping every run.

## Notes on the parse-state indexes (`0057`)

- Why it exists: 06.5.1's freeze refuses to count a ready raw report until its parse verdict exists, and
  reads two rows for that: an `artifact_parse` task row that has not reached `done`, and the completion's
  undispatched `artifact_parse` outbox row — the window between the upload commit and the dispatcher's
  task insert, where no task row exists yet. The queue keeps a finished row only until `task.sweep`
  deletes it (`state in ('done','dead_letter')` past the retention setting), so a dead-lettered parse
  older than that leaves its report looking unparsed again, and that window is the freeze's documented
  bound. The freeze evaluates both anti-joins once per ready artifact, up to
  `FreezeRequest.MaxReadyArtifacts` (50 000) in one call, so each lookup must be an index probe and never
  a scan of a mechanism table: 00 §5.7 P4 forbids a per-row path that reads a table the caller does not
  need.
- The shape: two partial expression indexes over `(org_id, (payload ->> 'artifact_id'))`, on
  `public.task` `where task_type = 'artifact_parse' and state <> 'done'` and on `public.outbox`
  `where task_type = 'artifact_parse' and dispatched_at is null`. `org_id` is a column because both
  tables carry no policy, so the anti-join's org equality has to come from the index too; the expression
  is `jsonb_object_field_text`, which is immutable and therefore legal, and the value is the lowercase
  `D` GUID `CompleteArtifactUpload` serialises, the same form `artifact.id::text` gives. The partial
  predicates spell the freeze's terms verbatim, and a statement that spells a filter differently does
  not match the predicate and simply keeps its own plan instead of reading a subset the predicate never
  promised.
- Locks and deployment: the file runs in the migrator's per-script transaction, so each index is built
  with a plain `create index` (SHARE lock: readers continue, writes queue) and the file's
  `set local lock_timeout = '5s'` bounds the wait for that lock — a busy table fails the migration for a
  retry instead of stalling every task write. `if not exists` makes a re-run a no-op.
- Grants and policy: none change. An index is not granted on, `evidgate_app` already holds `select` on
  both tables, and neither deliberately carries a row-level-security policy (`0008`/`0006`: the claim
  and the dispatcher scan every org by design), so tenant separation is the explicit
  `t.org_id = a.org_id` / `o.org_id = a.org_id` predicate every statement on them must keep — the
  freeze's anti-joins included. The index repeats `org_id` as a column, it never replaces the predicate,
  and a reader must not treat the missing policy as covered by an index. No `security definer` function is involved, so neither
  `scripts/check-rls.py`'s `DEFINER_AUDIT_EXEMPT` nor the isolation suite's owner-definer allow-list
  gains an entry.
- No down migration: dropping the index would not roll back behaviour, it would silently return the
  freeze to a sequential scan of the queue.

## Notes on the overdue `queued`/`running` runs (`0058`)

- Why the predicate widens: `0056`'s scan named `collecting` runs only, on the reasoning that the reconcile it
  queues refused every other state, so an attempt on one would only spend the run's single deadline key. The
  stall that leaves is the state before collecting: a reconcile is enqueued only by the finalize that closes a
  producer slot, so a run whose producers never started (`queued`) or died before their first finalize
  (`running`) is never named by anything and stays open past `collection_deadline_at` forever. The deadline is
  the run's promise, so past it the run is closed from the evidence that arrived — never as a pass, because
  missing evidence never reads as one.
- What it exposes: the same `(org_id, run_id, collection_deadline_at)` projection with the same signature,
  return shape, `security definer` posture, `search_path = ''`, database-clock comparison, keyset cursor on
  `(org_id, id)` and clamped limit (`1..1000`, default `100`) as `0056`; the predicate becomes
  `state in ('queued', 'running', 'collecting')`. Those three are exactly the states the run machine declares
  an edge to `incomplete` from. `created` stays out: no shard plan is committed for it and
  `created -> incomplete` is not a declared edge, so a deadline verdict there would invent a transition; the
  terminal states have no outgoing edge, so their verdict stands and the scan never names them.
- The index: `run_overdue_idx` on `public.run (org_id, id)` with the scan's own predicate. `run_collecting_idx`
  (`0056`) is dropped in the same file because the wider predicate covers it — a statement written as
  `state = 'collecting'` implies the partial predicate, so the planner reads the new index — and keeping both
  would write a second entry per collecting run on every insert and state update, for no reader. The new
  index is created before the old one is dropped, so no statement runs without a usable one.
- Grants: unchanged, and repeated in the file so it is self-contained — `security definer` on
  `evidgate_owner`, `public` revoked, `EXECUTE` for `evidgate_worker_sched` alone.
- How `check-rls` reads it: `DEFINER_AUDIT_EXEMPT` carries the new create-site cite
  (`0058_reconcile_overdue_running.sql:65`) and `tests/Isolation.Tests/Rls/ResolverTests.cs` pins the same
  decision in its owner-definer allow-list, so a moved or deleted definition turns one of the two into a
  finding instead of a silent pass.
- Deployment: migrate before app, in the same deploy. The widened scan is what lets the sweep queue a
  `queued` or `running` run at all, and only the reconciler shipped with this file decides one; an older
  application answers `NotCollectable` for such an attempt and spends that run's deadline key, which would
  leave the run open exactly as before. The rest is additive for an older application: it never sees a row
  the old scan did not also return.
- Locks: `create index` takes a SHARE lock on `public.run` (readers continue, writes queue) and `drop index`
  an ACCESS EXCLUSIVE lock for the catalog change alone — no rewrite — both under the file's
  `set local lock_timeout = '5s'`; a busy table fails the migration for a retry instead of stalling run
  writes. `create or replace` and the repeatable `revoke`/`grant` are catalog writes on the function.
- No down migration: restoring the collecting-only predicate would not roll back a behaviour, it would
  return the platform to a run past its deadline that nothing ever decides.

## Notes on the stored evaluation (`0059`)

- Why it exists: the evaluator's verdict has to survive the process that computed it, and the reconcile that
  freezes evidence can be redelivered — so the same question arrives twice and must leave one row. The table
  is the arbiter: the unique key `evaluation_result_key
(org_id, run_id, evidence_revision, policy_revision_id, evaluator_version, mode)` makes a second identical
  `INSERT` fail 23505, and the handler reads the winner back instead of writing a second verdict.
- Why two keys: `shadow` is a second opinion about the same evidence, not a later state of the `live` row, so
  the pair is legal while two `live` rows for one evidence revision are not. `evaluation_live_key` is a
  partial unique index on `(org_id, run_id, evidence_revision) where mode = 'live'`; the wider key carries
  `mode` as its last column. Neither is a candidate for an `UPDATE`: a rerun writes a new row.
- Why every value is a CHECK: the columns store the evaluator's own wire tokens (`complete`/`incomplete`,
  `all_passed`/`has_failures`/`no_results`, `PASS`/`FAIL`/`INCONCLUSIVE`, `live`/`shadow`), the closed
  `missing[]` and `reasons[]` code sets and the `sha256:<64 hex>` shape of both content addresses, so a
  stored row reads back into the contract without a mapping layer. A new token is a new migration. The
  array checks are a `CASE` on `array_ndims` first, because `array_position` raises on a multi-dimensional
  array and CHECK term order is not guaranteed.
- Why the keys are composite: `(org_id, run_id)` and `(org_id, policy_revision_id)` reference
  `run`/`policy_revision` on their `(org_id, id)` keys, so a row cannot name another tenant's run or policy
  revision even if a bug let the policy pass (D3). No `ON DELETE`: a run with a stored verdict is erased
  through the owner's one erasure path, never by a cascade that would delete the evidence of a decision.
- Immutability: `evidgate_app` holds `SELECT, INSERT` only (the revoke precedes the grant because 0001's
  default privileges would otherwise leave full DML in place), so an `UPDATE`/`DELETE` is refused 42501 by the
  ACL; the `evaluation_immutable` trigger raises 23514 for every role, which is the backstop for the owner and
  for any future grant. `evaluation_run_idx (org_id, run_id, created_at desc)` serves the newest-first read of
  a run's evaluations, which the partial unique index cannot.
- Row security: one `for all to evidgate_app` tenant policy plus the owner backfill policy, like 0025/0049.
  `evaluation` carries `org_id` and is therefore not an entry in `contracts/rls-exceptions.txt`; no operator
  policy, and the operator keeps `SELECT` only (D1); `evidgate_worker_sched` holds nothing.
- Deployment and locks: additive for every existing reader, so migrate before the worker that writes rows.
  Everything is a catalog write or a `create index` under the file's `set local lock_timeout = '5s'`; a busy
  table fails the migration for a retry instead of stalling writes, and `if not exists` / `create or replace`
  / `drop … if exists` make a re-run a no-op. No down migration: dropping the table would delete every stored
  verdict, which no rollback restores.

## Notes on the CI token purge ACL (`0089`)

- `0019` rewrote `evidgate.purge_expired_ci_token_issue` with `create or replace` and no `revoke`/`grant`, so the
  worker-only EXECUTE it runs under is still the one `0017` set. `0089` restates it (PUBLIC and every runtime role
  revoked, then EXECUTE to `evidgate_worker_sched`) and changes no function body. It is a no-op on a database that
  already carries the `0017` grant. The other function `0019` touches, `ingest_token_keep_version_on_touch`,
  restates its own ACL, so nothing else needed restating.

## Notes on the session revoke helpers (`0090`)

- `0085` `session_revoke_all_admin` had copied the `membership:write` join and the audit-chain append of `0051`
  `session_revoke_one`. `0090` moves both into two `evidgate` helpers, `session_admin_may_revoke(actor, org,
target)` and `session_revoke_audit_append(org, actor, object_type, object_id, metadata, request_id, trace_id)`,
  and re-creates both definers (same signatures, `security definer`, pinned `search_path`, `lock_timeout`) so they
  call them. Results, error codes, audit payloads and entry hashes are unchanged.
- The helpers are invoker-rights functions like `session_user_lock` (`0065`): EXECUTE is revoked from PUBLIC,
  `evidgate_app`, `evidgate_operator` and `evidgate_worker_sched`, so only the owner-run definers reach them (a
  tenant-facing role must never be able to append a chain row for any org). `DefinerExecuteScopeTests` pins the
  exact grantee list.
- Behaviour fix: `session_revoke_all_admin` now proves the caller and the target again after it holds the
  target's user lock, so a removal that commits during the lock wait refuses the call (`not_found`, nothing
  revoked or recorded). This narrows the window to the statements after the check; it does not make the check
  and the update one atomic step.
- Deploy: any order; the helpers and the definers change in one transaction. Rollback: re-state the `0051` and
  `0085` bodies with `create or replace`, then drop the two helpers.

## Notes on the revoke-all hierarchy (`0091`)

- `session_revoke_all_admin` let any `membership:write` holder end every session of any active member, a
  `tenant_admin` included. `0091` adds `session_admin_may_revoke_all` (the old check, the caller is not the target,
  and `session_admin_rank(org, actor) >= session_admin_rank(org, target)`), and the definer asks it before and
  after the target's user lock. Every refusal stays the one `not_found`.
- Rank has one source, `evidgate.session_admin_rank`: 2 = built-in `tenant_admin` in the acting org, 1 = `membership:write`
  through another role, 0 = otherwise. Another org's grants never count. The `membership:write` join of `0090` now
  lives in `session_admin_holds_write`; `session_admin_may_revoke` (used by the single revoke) answers as before.
- The audit row stays in the acting org's chain only. `session_admin_may_revoke`, `session_admin_may_revoke_all` and
  `session_revoke_audit_append` stay owner-only (`DefinerExecuteScopeTests`); `0093` later grants the app role
  EXECUTE on `session_admin_rank` and `session_admin_holds_write`, the two the member commands ask (see its note
  below).
- Deploy: any order, one transaction. Rollback: re-state the `0090` bodies of `session_revoke_all_admin` and
  `session_admin_may_revoke`, then drop the three new helpers.
- Residual, accepted pending an owner decision: sessions are per user, so an administrator of any org the target
  belongs to at a lower rank can still end the target's sessions in every org. `RemoveMember`, `UpdateMembership`
  and `RevokeRole` are no longer in this residual: they compare actor and target with the same
  `session_admin_rank`, which `0093` makes reachable from the app role. `session_revoke_one` stays outside the
  hierarchy on purpose: it ends ONE session of an addressed target under `session_admin_may_revoke`, and the
  hierarchy exists for the revoke-all path, whose blast radius is every session the person holds.

## Notes on the issued-period mutation guard (`0092`)

- `0087` refused INSERTs into an issued billing period; `0092` refuses UPDATE and DELETE too, for every role, the owner included, with plain row triggers (`usage_ledger_entry_issued_mutation`, `billing_statement_issued_mutation`), not grants or policies. A statement row exists only once its period is issued, so every statement UPDATE/DELETE is refused; a ledger row is refused when its (org_id, period) has a statement, or when an UPDATE moves it into such a period. SQLSTATE `23514`, constraint label = trigger name.
- No code path mutates either table (the app role holds no UPDATE/DELETE grant; issue and re-issue only insert and read). Existing rows in issued periods are not backfilled. Accepted residuals: the table owner or a superuser can still `DROP`/`DISABLE TRIGGER`, `TRUNCATE` (row triggers do not fire) or set `session_replication_role = replica`. An owner repair of an issued period is one transaction: `alter table ... disable trigger`, repair, `enable trigger`, commit (SHARE ROW EXCLUSIVE lock). A bulk owner statement takes one shared advisory lock per distinct (org_id, period): batch by org.
- The ledger guard takes the `0087` shared advisory lock on the old and the new period key and refuses non-READ COMMITTED writers, like the insert guard.
- Deploy: any order, one transaction. Rollback: drop the two triggers, then the two `evidgate.*_issued_mutation_guard` functions.

## Notes on the member rank grant (`0093`)

- The member commands (`RemoveMember`, `UpdateMembership`, `RevokeRole`) refuse an actor whose admin rank in the
  org is below the target's, and the rank has one source, `0091`'s `evidgate.session_admin_rank(org, user)` (2 =
  the built-in `tenant_admin` of that org, 1 = `membership:write` through another role, 0 = otherwise), which
  delegates its write probe to `evidgate.session_admin_holds_write`. Both are invoker-rights, so the command runs
  them under its own privileges and `evidgate_app` needs EXECUTE on both; `0093` grants exactly that, on those two
  functions. No function body, table, column, row or policy changes. Read the signatures before calling either
  directly: `session_admin_rank(org, user)` takes the org first, `session_admin_holds_write(actor, org)` the actor.
- Invoker rights is also the isolation: the answer is computed under the request's `evidgate.org_id`, so the
  policies of `membership`, `membership_role`, `role` and `role_permission` apply as usual. Another org's
  administrator ranks 0 here even when that org's id is passed explicitly — the rows are hidden, not filtered after
  the fact. `MemberRankGrantTests` pins own-org owner 2, another org's owner 0 under this org, another org's owner 0
  when its own id is named, and the no-scope answer 0.
- The app role is the only grantee added: PUBLIC, `evidgate_operator` and `evidgate_worker_sched` are restated as
  EXECUTE-less in the same file, and `DefinerExecuteScopeTests` pins each grantee list to the owner and
  `evidgate_app`. `session_admin_may_revoke`, `session_admin_may_revoke_all` and `session_revoke_audit_append` stay
  owner-only: they are reached through the owner-run definers.
- Deploy the migration first, then the application: the commands call both functions, so an application
  deployed ahead of `0093` fails every member mutation on the missing EXECUTE. Rollback in the other order — roll
  the application back before `revoke execute` on both functions from `evidgate_app` (the `0091` ACL), because a
  host that still calls them answers 500. The file only widens an ACL, so it is a no-op on a database that already
  carries it.
- Closed by `0096`: the non-atomic comparison and the rank-0 removed or pending targets that this file used to list as
  residuals (see the `0096` notes below).

## Notes on the late-usage re-date (`0094`)

- `0087` refused a ledger INSERT into an issued billing period, so a source that metered after month-end dead-lettered instead of billing. Owner decision D-S314-M1 (B): the insert is re-dated into the next open period, keeps the period it was metered for in the new `original_period` column (null when nothing moved), and is audited as `usage.entry_redated` in the same transaction. No row is dropped, none enters an issued period, and `billing_key` still arbitrates dedupe, so a batch whose keys are all on file answers `Duplicates` and writes nothing — except at the exhausted end of the calendar, where the walk's refusal comes first (next bullet).
- The decision stays inside `evidgate.usage_ledger_entry_period_issued_guard()` (`0087`, replaced by `0087`'s body plus the walk). The trigger holds the requested period's shared advisory lock as before, then takes that lock for each candidate month before probing `billing_statement`; an issue takes the matching exclusive lock, so a month the walk found open cannot be issued before this transaction commits, and statements are never deleted (`0092`), so an issued month cannot reopen. The candidate month is incremented as text (`substr` and `lpad`, month 12 → next year's `01`), never through `to_date`/`to_char`: `to_date('0000-01', 'YYYY-MM-DD')` is 1 BC, so a round trip through `date` would rewrite year 0000 as 0001. A walk that finds every remaining month from the requested one through `9999-12` already issued refuses with SQLSTATE `23514` and constraint `usage_ledger_entry_no_open_period`; an INSERT that supplies `original_period` itself is refused before the probe with `usage_ledger_entry_original_period_supplied`, for an open month as well as an issued one, and the message never repeats the supplied value, because the marker is the trigger's decision alone. The trigger runs before `ON CONFLICT … DO NOTHING`, so a replay of a key already on file answers `Duplicates` only while the walk can name a month; a replay whose requested month's chain is exhausted at `9999-12` meets the same named refusal, and nothing is written either way. Accepted cost: one shared lock and one probe per issued month per row, bounded by the calendar rather than by a step count, so a long issued chain makes a late write slower by design.
- `original_period` carries the same `YYYY-MM` shape check as `period` and a forward-only check (`original_period < period`); both compare as text, which is chronological in that form. Both checks are added `not valid` and validated in the same file: the add writes the catalogue only, so a data failure surfaces in the named `validate` rather than inside the add, and an operator applying the pair to a large live table outside the runner can add and commit, then run `validate constraint` alone under SHARE UPDATE EXCLUSIVE. Inside the runner the lock is the same either way — one file is one transaction (`WithTransactionPerScript`, this README), so the column add's and the two adds' ACCESS EXCLUSIVE lock on the ledger is held until the file commits and both scans run under it, blocking reads and writes for the file's duration; each scan reads the ledger once and rejects nothing, because every row's `original_period` is null when it runs. The column is nullable with no backfill, so every existing row keeps null and existing statement digests are unchanged.
- Deploy: any order, one transaction. `lock_timeout` bounds only the wait for each lock, not a statement's duration; the budget section above covers the rest of the runner's behaviour. Rollback: drop the two constraints and the column, then re-state the `0087` body of the guard function.

## Notes on the artifact state guard (`0095`)

- `0095` adds `evidgate.artifact_guard_transition()` and the `artifact_guard_transition_trg` BEFORE UPDATE OF `state` trigger on `artifact`: the 00 §8.4 state machine as an allow-list (`pending_upload` → `uploaded|ready|rejected`, `uploaded` → `ready|rejected`, `ready` → `rejected|pending_delete`, `pending_delete` → `deleted`; same-state writes pass). Anything else raises SQLSTATE `23514` `artifact_illegal_transition`, for every role including the owner, and the row (`version`, `updated_at` too) stays untouched because the trigger sorts before `artifact_set_updated_at_and_version`. Accepted residuals: the table owner can still `DROP`/`DISABLE` the trigger, and a superuser can set `session_replication_role = replica`. It guards UPDATE transitions only, so an `INSERT` that names a non-initial state is outside it.
- `rejected` and `deleted` are terminal. `ready → rejected` is the parse verdict of 06.3.6 (recorded in 00 §8.4 and §15). The C# aggregate (`ArtifactState.IsAllowedMove`) carries the same list; `CompleteArtifactUpload` maps the trigger's refusal to `409 artifact_state_conflict`.
- Deploy: any order, one transaction; the trigger only refuses writes the aggregate never issues, so an older app version is unaffected. Rollback: drop the trigger and the function; no data is transformed.

## Notes on the member rank target (`0096`)

- Rank of a TARGET is now read from its membership row, whatever the status: `evidgate.membership_rank(org, membership)` = 2 (built-in `tenant_admin` of the org), 1 (`membership:write` through another member role), 0, with no status filter, so a removed owner's row or a pending invite carrying admin roles keeps its rank. An unbound invite has no user, which is why the key is the membership id. `evidgate.membership_holds_write(org, membership)` carries the `membership:write` join; the user-keyed `session_admin_holds_write` and `session_admin_rank` (active memberships only: the ACTOR, and the revoke-all definer) keep their signatures and answers and delegate to the pair, so the rule still has one copy.
- Both new functions are invoker-rights (`set search_path = ''`), `EXECUTE` to `evidgate_app` only, PUBLIC/`evidgate_operator`/`evidgate_worker_sched` restated EXECUTE-less; `DefinerExecuteScopeTests` pins the grantee lists. No table, column, row or policy changes.
- Atomicity is the commands' job (`MemberRankGuard.LockedActorOutranksOrEqualsAsync`): after the last-admin guard, `RemoveMember`, `UpdateMembership`, `RevokeRole` and `CancelInvite` lock the target and actor membership rows (`for update`, one statement ordered by id) and only then read both ranks; a grant insert takes a key-share lock on its membership row through the foreign key, so it waits for that lock, and every command that lowers a rank takes the same lock. The unlocked comparison before the state branches stays only so a refusal does not reveal whether a row exists. Residual: a change to a custom role's permissions (`UpdateRole`) is not covered by the membership lock; the last-admin guard's row locks and this lock are taken in different statements, so a deadlock (40P01) raised by the pair lock (a lock timeout 55P03 is mapped too, but the guard sets no `lock_timeout`, so a plain wait is unbounded) answers 503 `unavailable` (retryable) and changes nothing; the same SQLSTATE raised inside the last-admin guard's own statement is not mapped and would surface as a 500.
- Sibling paths: `CancelInvite` and `ResendInvite` are guarded like the member commands (cancelling undoes the issuer's grant; a resend hands the caller a fresh working token of a higher-rank invite). `GrantRole` and `InviteMember` gain a grant ceiling, `evidgate.role_rank(org, role)` (2 built-in `tenant_admin`, 1 `membership:write`, 0): the caller's rank must be at least the rank of every role it grants or invites with, because the permission-subset check alone let an administrator holding every `tenant_admin` permission through a custom role (rank 1) grant the built-in role (rank 2). `session_revoke_one` stays outside the hierarchy as documented in the `0091` notes.
- Deploy the migration first, then the application. Rollback: re-state the `0091` bodies of `session_admin_holds_write` and `session_admin_rank`, then drop `membership_rank` and `membership_holds_write`.

## Notes on the membership role key (`0097`)

- `0097` adds the non-deferrable `membership_role_role_fk` (`role_id -> role (id)`, `ON DELETE NO ACTION`, single column because a built-in role has `org_id IS NULL`), the BEFORE INSERT/UPDATE trigger `membership_role_guard_role_trg` (role must be `kind = 'member'` and built-in or of the grant's own org, else SQLSTATE `23514`, constraint `membership_role_role_guard`) and `role_guard_granted_scope_trg`, which refuses a change of `kind` or `org_id` on a role that a `membership_role` row references. Both functions are invoker-rights, `set search_path = ''`, PUBLIC-EXECUTE revoked, owned by `evidgate_owner`.
- The file never rewrites data: a pre-check raises with the count of existing rows that reference a missing, non-member or foreign-org role. Under RLS an app-role write sees only built-in and own-org roles, so another org's role reads as missing and is refused by the same trigger. `SchemaConventionScan` and `TenantFkScan` carry an allowance for this one key.
- Both guards take a two-key transaction advisory lock, namespace `evidgate.membership_role` plus the role id hash, before checking the other table: the grant guard takes it shared (grants never block each other, so a founder inserting several grants cannot deadlock concurrent orgs), the role guard exclusive. Residuals: a transaction changing the kind of several roles, or an owner moving a role to another org, can still deadlock with a grant (40P01); the commands map 40P01/55P03 on a grant to the retryable 503, and no command changes a role kind or org today. Under READ COMMITTED a waiting check sees the winner's committed row, serializing grant inserts with role kind/org changes; the role-side trigger takes it only when kind or org changes.
- Accepted residual: the table owner can `DISABLE TRIGGER` and a superuser can set `session_replication_role = replica`, bypassing the two guards. The FK is only an existence backstop, not a kind/org guard, and replication mode can bypass its triggers too.
- Deploy: any order, one transaction. Rollback: drop the two triggers, two functions and the key; no data is transformed.

## Notes on the usage ledger payload hash (`0098`)

- `0098` adds the nullable `usage_ledger_entry.payload_hash` and its shape check `usage_ledger_entry_payload_hash_check` (`^sha256:[0-9a-f]{64}$`, the shared `CanonicalHash` form). A billing key is the row's natural identity, so a reused key with a different billable payload must be a conflict, never a silent `on conflict … do nothing` (rule D6). The hash covers the metric wire name, the project id (or JSON null), the normalised quantity, the unit and the requested period; `billing_key` is the identity itself and `occurred_at` is excluded, so a source re-deriving the instant from another clock still bills the same fact.
- `null` marks a legacy row written before this file. There is no backfill and no placeholder hash: the application recomputes a legacy row's hash from its stored billable columns, using `coalesce(original_period, period)` as the requested period, so a re-dated row compares like any other.
- No grant, policy or trigger changes. `evidgate_app` holds only `SELECT` and `INSERT` on the table (`0046`), so a written hash is immutable by ACL for the app role only: the table owner (`evidgate_owner`) can still update an unissued row, and such a repair must recompute the hash from that row's billable columns in the same statement, or a later write under the key compares its payload against a digest the row no longer matches. The write path compares a skipped key against the stored row after `ON CONFLICT DO NOTHING`, which has already waited for any concurrent writer of that key. A conflict rolls the whole batch back behind a savepoint, writes no duplicate tally, counts `evidgate_usage_billing_key_conflicts_total` and logs the key with both digests, never the payload.
- Deploy this expansion first, then the application that writes `payload_hash`; an older application leaves the column null, which the new one reads as a legacy row. Rollback: deploy the older application first, then drop the check and the column. No ledger payload is transformed either way.

## Notes on the run and producer-slot guards (`0099`)

- `0099` adds `evidgate.run_guard_transition()` with the `run_guard_transition_trg` BEFORE UPDATE OF `state` trigger on `run`: the 00 §8.1 machine as an allow-list (`created` → `queued|canceled`, `queued` → `running|incomplete|canceled`, `running` → `collecting|incomplete|canceled`, `collecting` → `complete|incomplete|canceled`; `complete`, `incomplete`, `canceled` are terminal; a same-state write is not a move and never fires the trigger). Anything else raises SQLSTATE `23514` `run_illegal_transition`, for every role including the owner. It is the same table as `RunStateMachine.DeclaredEdges`; `TransitionRunStateCommand` classifies under a row lock first, so the trigger only refuses writes the aggregate never issues and no endpoint can reach it (no 409 mapping is needed).
- It also adds `evidgate.producer_slot_guard()` and `producer_slot_guard_trg` (BEFORE UPDATE OF `closed_at`, `last_sequence`, `declared_last_sequence`, `declared_count` on `producer_slot`): a set `closed_at` can be neither cleared nor changed, and a closed slot's `declared_last_sequence`/`declared_count` cannot change (`producer_slot_slot_reopened`); and `last_sequence` cannot decrease (`producer_slot_sequence_regressed`), both 23514. A closed slot may still raise `last_sequence`. Every writer already uses `greatest(...)` and `CloseSlotAsync` writes `where closed_at is null`.
- Both functions are invoker-rights with `search_path = ''`, owned by `evidgate_owner`, and the trigger names sort before the `*_set_updated_at_and_version` triggers, so a refused update leaves `version` and `updated_at` untouched. `artifact.state` is guarded by `0095`. Accepted residuals as in `0095`: INSERT is outside both guards (the raw-report worker inserts a pre-closed slot on purpose), the owner can drop or disable the triggers and a superuser can use `session_replication_role = replica`.
- Deploy: any order, one transaction. Rollback: drop the two triggers and functions; no data is transformed.

## Notes on the shared Data Protection keys and login replay set (`0100`)

- `0100` adds two platform tables (no `org_id`, listed `platform` in `contracts/rls-exceptions.txt`): `data_protection_key` (`friendly_name` unique, `key_xml`) and `login_state_replay` (`state_hash` = SHA-256 of `provider:state`, `expires_at`, index on `expires_at`). Both are `FORCE` row level security with only the owner-only `*_owner_backfill` policy, and every privilege is revoked from `evidgate_app`, `evidgate_operator` and `evidgate_worker_sched` (the `session` precedent of `0041`).
- Access is three `security definer` functions in `evidgate_resolve` (`search_path = ''`, `EXECUTE` to `evidgate_app` only): `data_protection_key_list()`, `data_protection_key_store(name, xml)` (insert-if-absent) and `login_state_replay_consume(hash, lifetime_seconds)` (`bytea, integer`; true on first use). The replay function takes a lifetime, never a timestamp: both ends of a record are database time (`clock_timestamp()`), so a replica whose clock is off can neither shorten nor extend another replica's record, and no clock sync between replicas is needed for the replay set. A record expires at `now + lifetime_seconds + 120 s` — the cookie's lifetime plus its 60 s future-skew tolerance, so a still-valid cookie never finds its record swept. Each call writes its own row first (`insert … on conflict do nothing`, then `get diagnostics` for its result) and sweeps up to 100 expired rows of other hashes afterwards with `for update skip locked`: that sweep is the cleanup path (no scheduled sweep exists) and its position after the write keeps two concurrent consumers from closing a lock cycle. A null hash or a lifetime outside 1..86400 raises `22023`. Per-call audit is deferred like the session routes (`-- lint: audit-deferred`).
- Keys are stored as the framework writes them. At-rest protection is the database's storage encryption (00 §5.7 S8); the table is secret-grade (see `docs/runbooks/key-rotation.md` §2.7). Application-level key protection (`ProtectKeysWith*`) waits for 10.1.1 to provision a certificate or KMS key.
- Deploy the migration first, then the application; an older application keeps its in-process ring and set. Rollback the application first for the same reason — an older build never calls these functions — then drop `evidgate_resolve.login_state_replay_consume(bytea, integer)`, `data_protection_key_list()`, `data_protection_key_store(text, text)` and the two tables; the ring is regenerated on the next start (existing login cookies fail once).

## Notes on the admin revoke rank and the atomic link audit (`0101`)

- `0101` replaces `evidgate_resolve.session_revoke_one` so the single-session admin revoke asks `evidgate.session_admin_may_revoke_all` (active `membership:write`, active target, rank of the caller >= rank of the target), the question `session_revoke_all_admin` already asks (`0091`). A refusal is the same `not_found` as an unknown id; a self revoke keeps its own branch and writes no audit row. Sessions stay user-wide (`0041`): an administrator of an org the target belongs to at a lower rank can still end the target's sessions everywhere. That residual is the accepted owner decision recorded in `0091`; the alternative (refuse unless the actor administers every org of the target) was not taken because it would remove an incident tool.
- It adds `evidgate.audit_append_user_event(action, org, actor, object_type, object_id, metadata, request_id, trace_id)`, the `0090` chain append with the action as an argument; `session_revoke_audit_append` keeps its signature and delegates to it, so existing rows keep their bytes and hashes. Both are invoker-rights, owner-only (EXECUTE revoked from `PUBLIC`, `evidgate_app`, `evidgate_operator`, `evidgate_worker_sched`).
- It adds the `security definer` function `evidgate_resolve.login_link_identity_audited(bytea[], timestamptz, text, text, text, uuid, text, text)` (`search_path = ''`, `lock_timeout = 2000`, EXECUTE to `evidgate_app` only). It calls `login_link_identity` and, in the same transaction, appends `auth.link` (plus `auth.link_move` carrying `previous_id` on a move) to the chain of every active org of the acting user in org-id order. A failing append (lock timeout, chain guard) aborts the call, so the link rolls back with it; an `already_linked` answer writes nothing. `login_link_identity` stays and is no longer called by the application directly.
- Deploy the migration first, then the application (the new application calls the new definer). Rollback: the application first, then drop `login_link_identity_audited`, re-grant `EXECUTE` on the six-argument `login_link_identity` to `evidgate_app`, re-state the `0090` bodies of `session_revoke_one` and `session_revoke_audit_append`, and drop `audit_append_user_event`. No table or row changes.

## Notes on the run project keys (`0102`)

- `0102` adds `run_project_fk (org_id, project_id) -> project` and turns `run_manifest_fk`, `run_environment_revision_fk` and `run_policy_revision_fk` into 3-column keys `(org_id, project_id, <ref>_id)` against new `(org_id, project_id, id)` unique keys, so a run cannot reference another project's manifest or revisions (SQLSTATE `23503`, constraint names kept). `suite_revision` has no `project_id` and is sealed, so its project check is the `run_suite_revision_project_guard` trigger (insert and update of `org_id`, `project_id`, `suite_revision_id`; invoker rights, fails closed; `suite.project_id` is immutable via `suite_guard`). Accepted residuals: the table owner can drop or disable the trigger and a superuser can set `session_replication_role = replica` (which also skips the keys); the app role can do neither.
- A pre-check counts violating rows per rule and raises `23503` with the counts; it never repairs data. Keys are added `NOT VALID` then validated in the same transaction; the header lists the lock of each statement. Deploy: any order. Rollback: drop the new keys, the trigger and its function, re-add the three 2-column keys.

## Notes on the manifest suite and parent run keys (`0103`)

- `0103` closes the three run references `0102` left on org-only keys. A manifest's suite revision must belong to a suite of the manifest's project: `manifest_suite_revision_project_guard` (BEFORE INSERT, invoker rights, fails closed, SQLSTATE `23503`; a manifest is append-only, so there is no update case). A run's `suite_revision_id` must EQUAL its manifest's: `run_manifest_suite_revision_fk (org_id, manifest_id, suite_revision_id) -> manifest`, against the new unique key `manifest_org_id_suite_revision_key`. `run_parent_run_fk` becomes `(org_id, project_id, parent_run_id) -> run (org_id, project_id, id)` against `run_org_project_id_key`, so a rerun's parent is of the same project. Constraint names are kept or named after the check, so callers see `23503` with a stable name.
- A pre-check counts the violating rows per rule and raises `23503` with the counts; it never repairs data. Keys are added `NOT VALID` then validated in the same transaction. Lock order is the same as `0102` (`manifest`, then `run`); the header lists each statement's lock. Deploy: any order. Rollback: drop the trigger and function, then `run_parent_run_fk` and `run_manifest_suite_revision_fk` (the parent key depends on `run_org_project_id_key`), then the two unique keys, and re-add the 2-column `run_parent_run_fk`. The `run` lock is `NOWAIT` (SQLSTATE `55P03` when a reader or writer holds it): rerun at a quiet moment.

## Notes on the worker role split (`0104`)

- `0104` gives the outbox dispatcher and the task queue machinery their own role. `evidgate_worker` holds `SELECT`, `INSERT`, `UPDATE` and `DELETE` on `public.task` (claim, lease transitions, the dispatcher's enqueue, the queue-state gauge, the retention delete) and `SELECT` plus column-scoped `UPDATE (dispatched_at)` on `public.outbox` (the 0009 posture, kept), and nothing else: no other table, no sequence, no `EXECUTE` (nothing the machinery issues calls an `evidgate` function, and a trigger's `EXECUTE` is checked at `CREATE TRIGGER`, not at fire time). It is created `nologin noinherit` in 0001's shape, with the same fail-loud unsafe-attribute check.
- `evidgate_app` keeps `INSERT` on both tables and nothing else: the file revokes all privileges on both tables from `PUBLIC`, `evidgate_app` and `evidgate_operator`, so 0001's default grants and any hand-widened ACL converge, and it then revokes the column-scoped `UPDATE (dispatched_at)` 0009 granted to the app role, which a table-level `REVOKE` of `UPDATE` does not remove. A producer statement may therefore not use `RETURNING` on either table (PostgreSQL requires `SELECT` on every column a `RETURNING` list names); the dispatcher enqueue reports its inserted id from the affected row count instead.
- The tenant path to the queue is three owner-owned `security_barrier` views, all filtered by `org_id = evidgate.current_org_id()` and exposing only the columns the module statements name: `public.task_in_scope` (`id, org_id, task_type, state, idempotency_key, artifact_id`), `public.outbox_in_scope` (`id, org_id, task_type, dispatched_at, idempotency_key, artifact_id`) and `public.outbox_task_in_scope`, which carries one outbox row left-joined to the task it became (`task.idempotency_key = 'outbox:' || outbox.id` and the same org) as `id, org_id, idempotency_key, dispatched_at, task_state, last_error` — the keyed join has to stay inside the barrier, because a caller-side join on the derived key would pair the task side before the tenant filter. No view exposes `payload`: `artifact_id` is the views' projection of `payload ->> 'artifact_id'`, the expression 0057's partial indexes are built on, so the freeze's `artifact_id = a.id::text` anti-joins are leakproof text comparisons the planner may push into those indexes. `SELECT` goes to `evidgate_app` alone; the views are relations, so 0001's default privileges would otherwise hand the app role DML and the operator a standing `SELECT` on them — both are revoked here (0088's precedent).
- The operator dead-letter page and replay are two owner `SECURITY DEFINER` functions in `evidgate` (`search_path = ''`, `EXECUTE` revoked from `PUBLIC` and granted to `evidgate_app` only, so the Api needs no worker credential): `list_dead_letter_tasks(text, timestamptz, uuid, integer)` is a `stable` keyset page over the new partial index `task_dead_org_idx (org_id, created_at, id) where state = 'dead_letter'` (0008's older `task_dead_idx` is ordered for all orgs, so a page scoped to one org walked the other orgs' rows), clamped to 201 rows, and `replay_dead_letter_task(uuid, uuid)` is the guarded `dead_letter → queued` transition (`attempts` reset to 0, `locked_until` cleared, `last_error` kept; `set lock_timeout = '2000'` bounds the wait on a row a consumer is claiming, 0101's definer posture) that appends one `task.dead_letter_replay` row to the org's audit chain through `evidgate.audit_append_user_event` in the same transaction. Both take the org from `evidgate.current_org_id()` and never from an argument: a row of another org answers `not_found`, a missing tenant scope raises `23514`, a half cursor `22023` and a missing actor `22004`. The listing writes no audit row because it writes nothing; the replay refuses an unattributed call instead of writing one.
- Locks: `GRANT`/`REVOKE` take ACCESS SHARE on each named table plus a catalogue update of its ACL — no row is read, rewritten or scanned, writers are not blocked, and the lock ends with this file's transaction; creating or replacing a view parses its definition, so each source table takes ACCESS SHARE (a reader's mode: only DDL on those tables waits, never a writer) until commit, and the replace or drop locks the view itself. `CREATE INDEX` is the one writer-blocking statement: it is not `CONCURRENTLY` (impossible inside the migrator's per-script transaction) and takes SHARE on `public.task` for its build. `lock_timeout = 5s` bounds every wait, so a busy queue fails the file with `55P03` (rerun at a quieter moment) instead of stalling dispatchers behind a queued lock.
- Deploy: the migrator first (it creates the role), then the bootstrap's `credentials` step (LOGIN + `EVIDGATE_WORKER_PASSWORD`), then the Worker with `EVIDGATE__TASKS__WORKERCONNECTIONSTRING`; the Api takes no worker string. Rollback: the application first, then drop the two functions, the three views, `task_dead_org_idx`, re-grant `SELECT`/`UPDATE`/`DELETE` on `public.task` and `SELECT` plus `UPDATE (dispatched_at)` on `public.outbox` to `evidgate_app`, revoke the worker's privileges and schema `USAGE`, and only then `drop role evidgate_worker` (PostgreSQL refuses to drop a role that still holds a privilege). No row is transformed either way.
- Open owner decisions, recorded in the header and not changed by the file: the dead-letter list writes no audit row (it reads, and the replay under it audits), and platform dead-letter tasks (`org_id` null: `idempotency.purge`, `task.sweep`) are neither listable nor replayable through these routes, because both take the org from `evidgate.current_org_id()`.

## Notes on the platform operator role (`0105`)

- `0105` moves the platform healing kill switch off the app role. `evidgate.healing_switch_set_system` keeps its signature, its tenant-transaction refusal (`23514`) and its argument refusals (`22023`), and now appends one `public.platform_operator_audit` row per call — `actor` (the `p_set_by` the caller names), `action` (`healing.switch.system_set`), `old_mode` (`NULL` only when the call creates the system row, read under `select … for update` so a concurrent pair records what each call replaced), `new_mode`, `version` — in the same transaction as the switch write, so a refused call writes neither.
- `EXECUTE` is `evidgate_platform_operator`'s alone: `nologin noinherit` in `0001`'s shape with `0104`'s fail-loud unsafe-attribute check, `USAGE` on schema `evidgate` and no privilege on either table (the function is `SECURITY DEFINER` and reaches both as `evidgate_owner`). The file revokes the `0052` grant from `evidgate_app`, so the Api cannot reach the tenant-less row at all and the route fails closed; `evidgate_operator`, `evidgate_worker`, `evidgate_worker_sched` and `PUBLIC` hold nothing.
- `public.platform_operator_audit` is platform scope for the reason `0088` records for `platform_sweep_audit`: the system row belongs to no tenant, `public.audit_log.org_id` is NOT NULL and chained per org, so forcing an org would misattribute a platform act and take one tenant's chain lock. It is append-only at two layers: a `23514` guard trigger refuses `UPDATE` and `DELETE` (which is what a superuser, bypassing row level security, hits), and `FORCE` row level security carries owner insert/select policies only, so the owner's own `UPDATE`/`DELETE` matches zero rows. `evidgate_app` holds no privilege and no policy, and `evidgate_operator` holds the read grant with no policy (grant-gated, `0052`'s posture).
- Locks: the table is new, so `create table`, its trigger and its policies lock nothing existing; `create or replace function` locks the function; `GRANT`/`REVOKE` take ACCESS SHARE on the named tables plus a catalogue ACL update, so no writer of `healing_switch` is blocked, and `lock_timeout = 5s` bounds every wait (`55P03` instead of stalling the queue).
- Deploy: the migrator first (role and definer), then the bootstrap's `credentials` step (LOGIN + `EVIDGATE_PLATFORM_OPERATOR_PASSWORD`), and from then on the flip is a human `psql` session that logs in as `evidgate_platform_operator` and calls the definer — no host, route or script carries that connection string, and the Api takes neither variable. Rollback: the application first, re-grant `EXECUTE` to `evidgate_app`, re-create the `0052` body from history, then drop the trigger, its function and the table, revoke the schema `USAGE`, and only then `drop role evidgate_platform_operator`; remove the `platform` line from `contracts/rls-exceptions.txt` in the same change.

## Notes on the commit-registration tables (`0106`)

- `0106` creates the three tables of the Git binding flow. `git_repo_binding` holds one repository per project (`unique (org_id, project_id, provider, repository_id)`), one binding per repository across the installation for the tenant-less resolver (`unique (provider, installation_id, repository_id)` — two orgs cannot bind one repository), the installation, the default branch, the two commit pointers and `webhook_secret_ref`; its `unique (org_id, project_id, id)` is the target of `catalog_sync`'s three-column FK, so a sync row names a binding of its own project and never a sibling's. `webhook_delivery` records a received payload and dedupes it by the deliberately global `unique (provider, delivery_id)` (a re-delivery keeps its id even when re-issued against the same repository), and `catalog_sync` is idempotent by `unique (org_id, binding_id, commit_sha)`, lists newest-first through `catalog_sync_list (org_id, project_id, created_at desc, id)` and serves its binding FK through `catalog_sync_binding (org_id, project_id, binding_id)`.
- `webhook_secret_ref` carries a secret-store reference in `0024`'s `secret:<name>` form and its CHECK refuses anything else, so a raw token cannot be stored in the column the webhook receiver reads (S3). `payload_hash` is the `sha256:<64 hex>` content address (`0034`), and `commit_sha`/`head_commit`/`last_synced_commit` close to `^[0-9a-f]{7,64}$` (`0021`).
- State columns carry guards per `D2`: `git_repo_binding_guard` moves `sync_state` only between `active` and `disabled` (installation events) and freezes the repository identity and the secret reference after the write; `catalog_sync_guard` allows `queued -> running -> done | failed` and `failed -> queued` (dead-letter replay) and refuses any change to a `done` row; `webhook_delivery_guard` allows `accepted -> duplicate | processed` once and freezes the payload identity. All three raise `23514`.
- Grants follow `0104`'s split: `evidgate_app` holds SELECT, INSERT and a column-scoped UPDATE — the binding's `sync_state`, `head_commit`, `last_synced_commit`, `default_branch`, `updated_at` and `version`; the delivery's `state`; the sync's `state`, `counts`, `error`, `started_at` and `finished_at` — and no DELETE. `evidgate_worker` and `evidgate_worker_sched` hold nothing: the queue machinery never reads tenant catalog data, and the sync handler runs inside a tenant transaction as `evidgate_app`. `evidgate_operator` keeps its `0001` SELECT and has no policy, the same posture as every other business table.
- Locks: the tables are new, so `create table`, the triggers and the policies lock nothing existing; `GRANT`/`REVOKE` take ACCESS SHARE plus a catalogue ACL update, and `lock_timeout = 5s` bounds every wait. The resolver `evidgate_resolve.github_repo` is not part of this file (its own migration). Rollback: drop the three tables and the three guard functions; nothing existing is altered.

## Notes on the healing LLM budget roll (`0107`)

- `0107` adds one function and no table. `evidgate.roll_healing_llm_budget(p_day date)` inserts, per project, a row for the day with the caps of the latest earlier row and zero usage, and answers the number of rows it opened. It never updates a row: a call that reserved on an earlier day settles on that day's row (`period_start` is part of the unique key and of the settle statement), so a roll under a running call cannot erase or double-release its hold. `p_day` is clamped to the server's UTC date; a rerun opens nothing (`on conflict do nothing`).
- `SECURITY DEFINER`, owner-owned, `search_path = ''`; the owner reaches the tenant table through `0054`'s `_owner_backfill` policy. `EXECUTE` is `evidgate_worker_sched`'s alone and PUBLIC holds none. Each call appends one `public.platform_sweep_audit` row (action `healing.llm_budget_reset`, the opened count as `removed`), because the roll spans every org.
- Locks: `create or replace function` and `GRANT`/`REVOKE` only, under `lock_timeout = '5s'`; the function itself takes row-level inserts on `healing_llm_budget` and an index probe per project. It reads the daily history once per fire (`distinct on`, all three sort keys descending so the unique key can serve the order by a backward scan; no further index is needed, and the scan grows with the retained history). Budget rows now accrue one per project per day; their retention is not part of this file.
- Deploy: migrator first, then the Worker's `llm-budget-reset` schedule (daily 00:05 UTC) calls it; until the schedule fires, a new day's calls are refused for want of a row, which is the fail-closed direction.

## Notes on the GitHub installation tables (`0108`)

- `0108` creates the two tables of the install flow. `github_installation` stores the org's installation without any credential: GitHub's `installation_id` (unique across every org, because the webhook resolves it before a tenant is known), the account login/id, the granted `permissions` object (capped at 8 KiB), the `active|suspended|deleted` state with `suspended_at`, who installed it, `unique (org_id, id)` and a partial `github_installation_active_org_key on (org_id) where state <> 'deleted'` — one live installation per org, while a `deleted` row keeps its identity and a reinstall writes a new one. `github_install_state` holds the OAuth nonce as its 32-byte digest primary key (never the value), scoped to `(org_id, user_id)` with `expires_at` and `used_at`.
- State guards: `github_installation_guard` freezes the identity (org, installation id, account id/login) after the write, keeps `deleted` terminal, allows only `active <-> suspended` and `active|suspended -> deleted`, and keeps `suspended_at` in agreement with a live state; every refusal is `23514`. `github_install_state_guard` permits exactly one edit — setting `used_at` once — so a replayed or extended nonce is refused.
- Grants follow `0104`/`0106`: `evidgate_app` holds `SELECT`, `INSERT` and a column-scoped `UPDATE` (`state`, `suspended_at`, `permissions`, `account_login`; the nonce's `used_at`) and no `DELETE`; `evidgate_worker` and `evidgate_worker_sched` hold nothing.
- `evidgate_resolve.installation_by_id(bigint)` answers exactly `(org_id, status)`, `SECURITY DEFINER` with `search_path = ''` and `EXECUTE` granted to `evidgate_app` only. Each call appends one `public.platform_sweep_audit` row: the lookup runs before any tenant is known, so the org-chained `audit_log` cannot hold it, and the row names no tenant, row id or payload. `evidgate.purge_expired_github_install_state(integer)` is the bounded expiry sweep (`for update skip locked`, clamped to `[0, 10000]`, one audit row per call), `EXECUTE` granted to `evidgate_worker_sched` only.
- Locks: both tables are new, so `create table`, the triggers, the policies and the index builds lock nothing existing; `create or replace function` and `GRANT`/`REVOKE` take ACCESS SHARE plus a catalogue ACL update, and `lock_timeout = 5s` bounds every wait. Deploy: the migrator only. Rollback: drop both tables with their trigger functions, then the resolver and the purge function; nothing existing is altered and no row is transformed either way.

## Notes on the advisory-only evaluation reason (`0109`)

- `0109` replaces the `evaluation_reasons_check` of `0059` with the same closed list plus `advisory_only_run`, the reason the evaluator reports when it holds an otherwise passing fork run at `INCONCLUSIVE`. No column, index, grant or row changes; every stored row holds a token of the old list, so the wider list validates without a data rewrite.
- The list is read from the head, not retyped from the plan: `0059` is the only file that defined the constraint, and no later migration widened it.
- Locks: `ACCESS EXCLUSIVE` on `evaluation` for the drop and the add, in one transaction under a 5 s `lock_timeout`; the table is insert-only.

## Notes on the shared pre-tenant rate-limit windows (`0110`)

- `0110` adds one platform table (no `org_id`, listed `platform` in `contracts/rls-exceptions.txt`): `rate_limit_window` keyed by `(surface, key_hash)` — `surface` the throttled route family (`login`, `link`, `invite`, `ci_exchange`), `key_hash` the unsalted SHA-256 of the caller key (the address, repository id or token prefix; never the value), which is pseudonymous rather than anonymous, plus `window_start` and `hit_count`, with `rate_limit_window_surface_window_start_idx on (surface, window_start)`. It follows the `0100` posture: `FORCE` row level security with only the owner-only `rate_limit_window_owner_backfill` policy, and every privilege revoked from `evidgate_app`, `evidgate_operator` and `evidgate_worker_sched`.
- Access is one `security definer` function in `evidgate_resolve`, `search_path = ''`, `EXECUTE` to `evidgate_app` only: `rate_limit_acquire(surface, key_hash, limit, window_seconds, max_keys) -> (allowed, retry_after_seconds)`. It is the single decision point for the login, link, invite and CI-exchange budgets that used to live in process memory, where N replicas allowed N times the configured limit. The caller passes durations, never timestamps: the window opens and resets on `clock_timestamp()`, so a replica whose clock is off can neither shorten nor extend another replica's window, and no clock sync between replicas is needed for the budget.
- One `insert ... on conflict (surface, key_hash) do update` both resets an expired window and increments, so two replicas racing on one key cannot both observe the same count; the stored count is clamped at `limit + 1`, which keeps `count <= limit` overflow-free and charges a refused caller too, so retrying at the limit cannot widen the budget. A refusal answers `retry_after_seconds` = the seconds left in the window (at least 1); the route turns that into 429 `rate_limited` with `Retry-After`.
- A full surface evicts instead of refusing: only the insert path of a new key does housekeeping, so a hit costs one primary-key upsert. That path first deletes up to 100 expired windows of its own surface (`window_start <= clock_timestamp() - window`, never the caller's row, selected `for update skip locked` in a `MATERIALIZED` CTE so the delete cannot rescan the locking subquery past that cap); one new key in 16 by digest (`get_byte(key_hash, 0) < 16`) then runs the capacity check — an index-only count over at most `max_keys + 100` rows of that surface — and deletes at most 100 of that surface's oldest windows beyond `max_keys`, selected the same way, never the caller's own row. The bound is therefore approximate: a surface can sit above `max_keys` by the keys admitted between two sampled checks, and each sampled check removes that excess up to 100 rows, so it converges; a new client is never refused for capacity. Surfaces never touch each other's rows.
- Locks: the table is new, so `create table` and the index build lock nothing existing; `create or replace function` and `GRANT`/`REVOKE` take ACCESS SHARE plus a catalogue ACL update, under `lock_timeout = 5s`. Deploy: migration first, then the application; an older application keeps its in-process windows until replaced. Rollback: the application first, then drop `evidgate_resolve.rate_limit_acquire(text, bytea, integer, integer, integer)` and the table. Live budgets are lost in either direction — a client at its limit gets a fresh window — and no row of any tenant table is read or transformed.

## Notes on the suite execution-plan permission (`0111`)

- `0111` adds one catalogue row, `suite:plan_read`, and no table. The route it serves (`GET /v1/suite-revisions/{r}/execution-plan`) is the manifest builder's read: it answers each member's `case_id`, `variant_hash` and `case_revision_id` without the `suite:read` that would also expose the revision body and every suite of the project.
- Grants are read from the rows, not listed: `ci_producer` gets the grant, and so does every built-in member role that already holds `suite:read` (viewer, qa_engineer, test_maintainer, release_approver and tenant_admin today), so a future move of `suite:read` does not need this file edited. `ci_producer` still never holds `suite:read`; `SeedMatrixTests` diffs the grants against `contracts/permissions.json` and `ServiceRoleCeiling` / the minting commands carry the same code.
- `ingest_token_scopes_check` widens to five codes, because a token's menu is the `ci_producer` set: a token that could not carry `suite:plan_read` would mint a producer token without it. Existing tokens already satisfy the wider check, so the constraint is replaced without a backfill, but a token minted before this migration holds no plan scope: it must be re-minted to read the plan.
- `suite_member_plan_idx (org_id, suite_revision_id, ordinal, id)` is the route's keyset index: `(ordinal, id)` is the page order and `org_id` leads because both the policy and the statement filter it. `suite_member_order_idx (suite_revision_id, ordinal)` stays, because the revision-detail aggregate orders by `ordinal` without an org prefix in its index.
- Locks: `insert` on two identity tables and a `CREATE INDEX` on the append-only `suite_member` take no `ACCESS EXCLUSIVE` beyond the new index's `SHARE` on that table; the constraint swap takes `ACCESS EXCLUSIVE` on `ingest_token` in the same transaction, under `lock_timeout = 5s`. Deploy: the migrator first, then the CLI that walks the plan, and every API and Worker pod must run the new code before the CI exchange can mint `suite:plan_read` — a pod still on the previous build does not know the permission and refuses the token, so a CI job fails for one token TTL until the rollout completes. Rollback: the CLI first, then drop the index; the five-code constraint must stay once any token carries `suite:plan_read`, because re-adding the four-code one would leave those rows invalid. The grant and the catalogue row may stay, since a permission no route reads grants nothing.

## Notes on the rate-limit acquire cost (`0112`)

- `0112` adds a six-argument `rate_limit_acquire(surface, key_hash, limit, window_seconds, max_keys, cost)` and keeps the `0110` five-argument signature as a cost-1 wrapper over it, so a route that charges several units makes one round trip and there is still one copy of the decision logic. Both statements are `create or replace`; a re-run rewrites the same definitions and nothing else. The table, its policy, its index and its ACL are not touched.
- `cost` is the units one call spends, bounded to `1..16` (outside the bound the function raises SQLSTATE `22023` like the other argument checks). The first unit decides exactly as two sequential calls did: the call is admitted when the window is absent, expired or live with `hit_count < limit`, and an admitted call then spends all `cost` units clamped at `limit + 1`, the stored ceiling `0110` set. A call refused by the early index read writes and locks nothing, and the stored count may now rest at `limit` instead of being charged up to `limit + 1`. The refusal and its `retry_after_seconds` (`greatest(1, ceil(window_start + window - now))`) are unchanged; the route still turns them into 429 `rate_limited`.
- The admit path is one upsert whose update is guarded by `expired or hit_count < limit`, so two replicas racing on one key still cannot both be admitted past the limit. With C concurrent callers, at most C-1 whose early read predates the call that reached the limit still take the row lock and write a lock record, but no tuple version. A guard-refused call reads the window again for retry-after; only eviction in between can leave it absent, in which case the call fails closed with refusal and retry 1. Capacity sampling moved off the key: a new-key insert runs the bounded capacity check on `random() < 0.0625` instead of the first byte of `key_hash`, so a caller can no longer steer the one-in-sixteen sample by choosing keys. Expired-window and excess-window reclamation are otherwise the `0110` statements.
- Grants stay the `0110` posture on both signatures: `revoke all … from public` then `grant execute … to evidgate_app`, `security definer`, `search_path = ''`; `evidgate_owner` keeps its implicit execute and no other role gains one.
- Locks: no table DDL and no table lock at all — the file only replaces two function objects and their own ACL rows, under `lock_timeout = 5s`. Deploy: the migration first, then the application, which calls the six-argument form; a pod still on the previous build keeps calling the five-argument wrapper and gets the same decisions, so the two can run side by side during a rollout. Rollback: the application first (the wrapper still serves the older build), then, in ONE transaction, `create or replace` the five-argument function with its body from `0110_identity_rate_limit_windows.sql` BEFORE dropping `evidgate_resolve.rate_limit_acquire(text, bytea, integer, integer, integer, integer)` (the migrator does not re-run `0110`, so paste its body). The wrapper late-binds to the six-argument function: dropping it first breaks old builds with SQLSTATE `42883` and 503. Live budgets survive either direction, because the table and its rows are never touched. The next free number is `0113`.

## Notes on the ready-artifact slot index (`0113`)

- `0113` adds one index and no table, column, grant or policy: `artifact_run_slot_ready_idx on public.artifact (org_id, run_id, execution_key, attempt_no) where state = 'ready'`. It serves the attempts page's only aggregate — the run's `ready` artifacts counted per `(execution_key, attempt_no)` slot, restricted to the page's own slots (at most `limit + 1` slots: the page's rows plus the lookahead row the next cursor is derived from) — which `artifact_run_idx (org_id, run_id) where state <> 'deleted'` could only answer by reading every non-deleted artifact of the run in every other state and filtering afterwards.
- The predicate is the aggregate's own `state = 'ready'`, so the not-yet-ready, rejected and superseded rows of the run stay out of the index and the `count(*)` grouping is a key count. `org_id` leads for the tenant policy and the statement's RLS filter; `execution_key`/`attempt_no` follow the filter and the `group by`. Both slot columns are NOT NULL on `public.artifact` (0028), so every `ready` row is in the index and no NULLS handling is part of its key.
- Locks: a plain `create index` in the migrator's one transaction (the 0038 and later index migrations' posture; `create index concurrently` cannot run there), which holds a SHARE lock on `public.artifact` for the build — writes to that table wait, reads do not — under `lock_timeout = 5s`. On the pilot-size table the build is a single-digit number of seconds [INFERENCE: not measured here; the table carries no production volume yet]. Deploy: the migration first, then the application; either order is safe, because the page statements return the same rows with or without the index and it only changes their plan. Rollback: `drop index if exists public.artifact_run_slot_ready_idx` — an index holds no data, so nothing is lost and no application change is needed. Re-running the file is a no-op.

## Notes on the run completion instant (`0114`)

- `0114` adds `run.completed_at timestamptz` (nullable) and no backfill. Existing `complete` rows keep it `NULL` and stay closed (fail closed): late evidence is refused `409 run_closed`. The guard refuses even an owner's `NULL -> value` update. The supported repair is an owner transaction that lifts the guard for that statement: `begin; alter table public.run disable trigger run_completed_at_guard_trg;` update the intended row's completion instant; `alter table public.run enable trigger run_completed_at_guard_trg; commit;` (SHARE ROW EXCLUSIVE lock). Accepted residuals: the table owner can `DROP`/`DISABLE TRIGGER`, and a superuser can set `session_replication_role = replica`.
- The column is stamped only by `evidgate.run_guard_transition()` (replaced here) on the allowed `collecting -> complete` edge, with `now()` (transaction time), and it never moves afterwards. A `BEFORE UPDATE OF completed_at` invoker guard (`run_completed_at_guard_trg`, owner-owned, revoked from `public`, empty `search_path`) raises `23514 run_completed_at_immutable` for every role, owner included. A `BEFORE INSERT` invoker guard (`run_completed_at_insert_guard_trg`) raises `23514 run_completed_at_insert_refused` when a caller supplies at insert. `run_completed_at_state_check` (plain, validated) keeps the instant only on `complete` rows.
- Grants: no column grant is added, so no `UPDATE` of the column exists for `evidgate_app` (`42501`). The table-level `INSERT` grant from `0031` still covers the new column, which is why the insert guard is a trigger rather than a privilege: a direct app insert of a `complete` row with a chosen instant is refused by the guard, while a `NULL` instant is allowed and stays closed. `evidgate_operator` keeps its default `SELECT` (no policy, zero rows) and `evidgate_worker_sched` holds nothing.
- Readers: the one late-window predicate lives in `RunAdmissionPolicy.LateWindowOpenSql` and is composed (const string concatenation) into `RunEventScopeReader.ReadScope`, `ParseRawReportTask.Events.RunFactsSql` and `ReprocessReportTask.Transaction.RunGateSql`; no SQL function is added and the three statements differ only in their other columns and locking clause. `incomplete` runs read `collection_deadline_at + late_window_minutes`, `complete` runs `completed_at + late_window_minutes`, and any other state or a `NULL` instant answers false.
- Locks: `ALTER TABLE … ADD COLUMN` and `ADD CONSTRAINT CHECK` take `ACCESS EXCLUSIVE` on `public.run`; the validated CHECK scans the table even though existing instants are `NULL`. There is no table rewrite. `lock_timeout = 5s` bounds only the lock-acquisition wait, not the scan. The table is small at pilot size [INFERENCE: production volume and scan duration are not measured here]. Deploy: the migration and the readers may ship in either order during a rollout — an older reader ignores the column, a newer reader on an unmigrated database fails its statement rather than admitting evidence, so migrate first. Rollback: deploy the previous readers, restore `evidgate.run_guard_transition()` from `0099_run_slot_transition_guards.sql`, then drop both triggers and functions, the CHECK and the column; dropping the column loses completion instants, never evidence revisions.

## Notes on the support-grant model (`0115`)

- `0115` adds `public.support_grant` and its guard: requested → approved → revoked, or requested → revoked, and nothing else. The identity, scope and expiry are immutable after insert; approval and revocation are write-once; a deleted row is refused; an expired request cannot be approved. CHECKs carry the maximum 72-hour window, the approval pair and the approver ≠ requester rule. `expired` is derived from `expires_at`, never stored.
- The five `evidgate` definers (`operator_grant_org`, `operator_grant_id`, `operator_grant_read_projects`, `operator_grant_ok`, `resolve_active_grant`) are owner-owned, `SECURITY DEFINER`, `STABLE`, `search_path = ''` and write nothing; `EXECUTE` is `evidgate_operator`'s alone. The first operator read-policy set covers `support_grant`, `organization`, `project` and `test_case`. Every other tenant table keeps its `SELECT` with no operator policy and reads zero rows, and no operator write policy or DML grant is added. The two grant settings name a claim, not a credential: the operator ingress and the per-read audit remain separate work, and a policy predicate cannot write an audit row (the file records that deferral).
- Locks: the foreign keys take `SHARE ROW EXCLUSIVE` on `organization` and `"user"`, and each `create policy` takes `ACCESS EXCLUSIVE` on its target table; the file's `set local lock_timeout = '5s'` bounds those waits. Rollback, application first: drop the four operator policies, then `resolve_active_grant`, `operator_grant_ok`, `operator_grant_read_projects`, `operator_grant_id`, `operator_grant_org`, the table and its guard function. Grants already filed are lost with the table and the operator falls back to zero rows, so export them first if their history must survive.

## Notes on the support-grant approver rule (`0116`)

- `0116` replaces only `public.support_grant_guard()`. Approval now requires `approved_by` to be an active member of the grant's organization holding the built-in `tenant_admin` role (`role.org_id is null and role.is_builtin`), so a custom role that happens to be coded `tenant_admin` does not qualify. The existing approver ≠ requester CHECK is unchanged. The guard cannot bind `approved_by` to the session user: `ApproveSupportGrant` is the only application writer of approval identity and takes the approver from the authenticated principal, never from request input.
- Accepted residuals: the guard is a normal row trigger, so a superuser using `session_replication_role = replica`, or the table owner disabling or dropping the trigger, bypasses its membership and transition checks; `evidgate_app` cannot. Table CHECKs still fire. Approval also takes `FOR SHARE OF m, mr` on the matched `membership` and `membership_role` rows, without `NOWAIT`, until the approving transaction ends: a concurrent removal or role revocation either commits first and is seen, or waits. The file's `set local lock_timeout = '5s'` bounds the migration's own DDL wait and is not a runtime bound on later approvals.
- Deploy: the migration before serving approval commands. Rollback: restore the `support_grant_guard()` body from `0115_identity_support_grant.sql`; `0116` adds no table, index, trigger, policy or privilege, so nothing else is dropped. The rollback removes the database tenant-admin check only; the handler's principal and tenant-admin checks remain.

## Notes on the template key reuse guard (`0121`)

- `0121` adds `public.template_key_reuse_guard()` and a row trigger on `public.template`: an org row may not carry the `(kind, name, version)` of a built-in, and a built-in may not take a key an org row holds (SQLSTATE `23505`, constraint name `template_key_reuse`). The function is `SECURITY INVOKER` with `search_path = ''` on purpose: it relies on every write of a built-in (`org_id IS NULL`) running as the owner, whose policy sees all orgs; a future tenant writer must not be granted `org_id IS NULL` writes, and if one ever is, the function must become an owner-owned definer first.
- Accepted residuals: the guard is a normal row trigger, so a superuser using `session_replication_role = replica`, or the table owner disabling or dropping the trigger, bypasses it. The advisory lock key is global and its wait is bounded only by the calling session's timeouts.
- Deploy: the migration before any tenant writer ships. Rollback: drop the trigger, the function and `template_org_kind_name_version_idx`; no row changes.

## Notes on the incident record (`0122`)

- `0122` adds `public.incident` (one row per failing execution of a run: composite tenant FKs to project, run, test case, test revision and case attempt, `unique (org_id, run_id, execution_key)`) and the append-only `public.incident_attempt` (one row per retry, `unique (org_id, incident_id, attempt_id)`). The run key is `(org_id, project_id, run_id)` against `run_org_project_id_key`, so an incident cannot name another project's run. Ids are application-generated UUIDv7; `incident` carries the shared `updated_at`/`version` trigger, `incident_attempt` keeps `created_at` only.
- `public.incident_guard()` refuses an insert that is not `open`/`pending` at version 1, any change to the linkage columns (ids, run, attempt, case, revision, execution key, engine, `created_at`), a state move other than `open → triaged → closed`, and a context move other than `pending → complete|partial`, all with SQLSTATE 23514. `incident_attempt_append_only` raises 23514 on every UPDATE and DELETE for every role, the table owner included.
- `public.incident_linkage_guard()` and `public.incident_attempt_linkage_guard()` are `AFTER INSERT` row triggers (SQLSTATE `23503`, constraint names of the same name): an incident's attempt must belong to its run and execution key, its case and revision must be the attempt's planned execution, and its project must be its run's and case's; an `incident_attempt` must repeat its attempt's run, execution key, case, number and result. `test_case`/`test_revision` have no `(org_id, project_id, id)` key and `case_attempt` has no project or enforced case alignment (0032), so a composite FK cannot say this. They run after the foreign-key checks (trigger names sort after `RI_ConstraintTrigger_*`), so a bad foreign key still reports its own constraint. `incident_project_execution (org_id, project_id, execution_key, created_at desc, id)` serves a per-execution history list.
- Grants: `evidgate_app` holds SELECT + INSERT and a column-scoped `UPDATE (state, context_state, version, updated_at)` on `incident`, SELECT + INSERT on `incident_attempt`; no worker or operator role holds a standing grant. Both tables have RLS forced with `TO evidgate_app` and `TO evidgate_owner` policies.
- Accepted residuals: the triggers are normal row triggers, so a superuser using `session_replication_role = replica`, or the table owner disabling or dropping a trigger, bypasses them; the app role cannot. `healing_llm_call.incident_id` stays unconstrained until a later migration adds its composite FK to `public.incident`.
- Deploy: the migration before the recorder ships. Rollback: drop `incident_attempt`, then `incident`, then the four functions; no other table changes.

## Notes on the incident read view (`0123`)

- (Superseded by `0125`, which drops the view.) `public.incident_list` uses `security_invoker` to preserve the caller's RLS on incidents and retries. Only the app role gets a standing `SELECT` grant. The attempt count includes the first failure stored on `incident`; the unfiltered page uses `0122`'s `(org_id, project_id, created_at DESC, id ASC)` index and a `state`-filtered page uses `incident_project_state_list` `(org_id, project_id, state, created_at DESC, id ASC)`, added here because `0122`'s `incident_project_state` stops at `state` and would force a sort.
- Deploy before enabling incident reads. To roll back, stop serving those reads and drop the view and `incident_project_state_list`; no base rows change.

## Notes on the evaluation exception effects (`0124`)

- `0124` adds `evaluation.quarantined_cases uuid[] not null default '{}'` (the catalog case ids whose confirmed failure a quarantine entry excluded, written sorted ascending) with `evaluation_quarantined_cases_check` (one dimension, no NULL element, CASE shape of `0059`), and replaces `evaluation_reasons_check` with the closed list of `0109` plus `quarantined_case_failed` and `waiver_approved`. The column has no foreign key: the row is an immutable verdict and a case id is an audit fact.
- No grant, index, policy or trigger changes: `evidgate_app` keeps table-level `SELECT` + `INSERT` on `evaluation` (`0059`), so the new column is insertable like the others, and no UPDATE or DELETE path exists. The constant default means existing rows read `{}` without a rewrite, and both checks validate in place.
- Locks: `ACCESS EXCLUSIVE` on `evaluation` for one `alter table` statement (the drops, the add column and both adds, one scan of the table) in one transaction under a 5 s `lock_timeout`; the table is insert-only and grows one row per evaluation. Deploy: the migrator before the worker that stores the new reasons. Rollback: drop `evaluation_quarantined_cases_check` and the column, then restore the `0109` reason list (only valid while no stored row holds a new token).

## Notes on dropping the incident list view (`0125`)

- `0125` drops `public.incident_list` (created by `0123`; the `0123` file is unchanged and its `incident_project_state_list` index stays). The role-and-privilege scan admits an `evidgate_app`-readable view only with `security_barrier = true`, and a barrier view stays a subquery scan, so the state-filtered keyset page sorted instead of streaming from `incident_project_state_list`.
- `evidgate_app` already holds `SELECT` on `incident` and `incident_attempt` (`0122`), so the list statements read `incident` directly under FORCE RLS with an explicit `org_id` predicate and compute `attempt_count` inline. No grant, index, policy or trigger changes. Locks: `ACCESS EXCLUSIVE` on the view for one `drop view`, under a 5 s `lock_timeout`.

## Notes on the audit project tag (`0127`)

- `0127` adds the nullable `audit_log.project_id uuid` and the partial index `audit_log_org_project_created_id_idx (org_id, project_id, created_at desc, id desc) where project_id is not null`, so the project-filtered audit page streams from the index without a sort. No backfill: rows written before this migration, and actions that belong to no project, keep NULL and are never matched by a project filter.
- Threat model: `project_id` is a non-evidentiary tag. It is NOT part of `entry_hash` (the 14 canonical fields of `AuditHashing` are unchanged, so every existing chain verifies): the chain proves the action happened, not which project it was tagged with. A reader must not treat the tag as tamper-evident.
- No foreign key: audit rows outlive the project they describe, like the text `object_id`. Append-only is unchanged: `evidgate_app` holds only `SELECT` + `INSERT` on `audit_log` (`0015` revoked `UPDATE`, `DELETE`, `TRUNCATE`), so the tag cannot be rewritten after the insert; no grant, policy or trigger changes.
- Locks: the runner applies the file in one transaction, so the `ACCESS EXCLUSIVE` lock of `add column` is held until commit, through the index build: reads and inserts on `audit_log` wait for the whole file, under a 5 s `lock_timeout` for acquiring it. Operator note, same known limit as `0038`: on a large table, out of band and in this order, (1) `alter table public.audit_log add column project_id uuid;` and commit (the index needs the column), (2) `create index concurrently audit_log_org_project_created_id_idx on public.audit_log (org_id, project_id, created_at desc, id desc) where project_id is not null;` outside a transaction, then (3) run this migration: its two `if not exists` clauses adopt the column and the index. Deploy: the migrator before the API that writes the tag (a writer that omits it still inserts). Rollback: drop the index and the column; no other table changes.
- Numbering: `0127` follows `0126` from a sibling lane; the migrator refuses a gap, so run this migration only on a tree that holds `0126`.

## Notes on the waiver and quarantine expiry sweep (`0126`)

- `0126` adds two functions and two partial indexes; it adds no table, column, policy or grant on a table. The guards of `0027` and `0030` still refuse a raw `UPDATE ... SET state = 'expired'` from `evidgate_app`; the sweep runs as the owner.
- `evidgate.exception_expiry_org_ids(p_after uuid, p_limit integer)` returns `setof uuid`: one keyset page, in id order, of the orgs that hold an `approved` waiver or an `active` quarantine entry with `expires_at <= now()`. It answers org ids only, the limit is clamped to 1..1000, and `EXECUTE` is `evidgate_worker_sched`'s alone. Its `audit-deferred` line follows `0076`: the projection spans orgs and `audit_log.org_id` is NOT NULL.
- `evidgate.sweep_expired_exceptions(p_org_id uuid, p_limit integer)` returns the rows it moved (`kind`, `id`, `project_id`, `expires_at`). The task handler writes one audit row per returned row in the same tenant transaction; a direct `evidgate_app` call bypasses the handler but can only expire already-due rows in its current org. `EXECUTE` is `evidgate_app`'s alone; a null or mismatched tenant raises `42501`. The cutoff is the transaction's `now()`, inclusive. A single limit (1..1000) covers both kinds, oldest due first. Locked candidates are skipped; rows locked but not selected stay locked until transaction end.
- Indexes: `waiver_org_due_idx` (approved waivers) and `quarantine_entry_org_due_idx` (active quarantine entries) order `(org_id, expires_at, id)` without the existing indexes' project prefix. They serve both the per-org sweep and the cross-org due-org probe; the per-project indexes remain in place.
- Locks: `create index` takes a `SHARE` lock on each small table of human-created entries, blocking writes until commit; `lock_timeout` is 5 s. Deploy the migration before enabling the Worker's `waiver_and_quarantine_expiry` schedule. For rollback, disable the schedule and drop both functions and both new indexes. Already-expired rows stay expired.

## Notes on the evaluation flaky reasons (`0128`)

- `0128` replaces `evaluation_reasons_check` with the closed list of `0124` plus `flaky_critical_retry_pass` and `flaky_within_budget` (CASE shape of `0059`, one dimension, no NULL element). No column is added: flaky facts are an in-memory input of the verdict and are not stored.
- No grant, index, policy or trigger changes: `evidgate_app` keeps table-level `SELECT` + `INSERT` on `evaluation`, and no UPDATE or DELETE path exists. Existing rows hold only old tokens, so the check validates in place.
- Locks: `ACCESS EXCLUSIVE` on `evaluation` for one `alter table` statement (the drop and the add, one scan of the table) in one transaction under a 5 s `lock_timeout`; the table is insert-only and grows one row per evaluation. Numbers `0126` and `0127` belong to sibling changes. Deploy: the migrator before the worker that stores the new reasons. Rollback: restore the `0124` reason list (only valid while no stored row holds a new token).

## Notes on the release decision (`0129`)

- `0129` adds `release_decision`: one immutable aggregate of a release's per-component decisions, keyed `(org_id, id)` with composite foreign keys to `release` and `policy_revision`. `unique (org_id, release_id, policy_revision_id, inputs_hash)` is the dedupe key: the aggregation inserts with `on conflict do nothing` and reads the winner, so a retried task or a second trigger over equal inputs writes nothing.
- Checks pin the closed decision, completeness and reason token sets, require `complete` for `PASS`, bound `component_evaluations` to 200 elements and require the `sha256:<64 hex>` hash shape. The trigger `evidgate.release_decision_immutable` refuses `UPDATE` and `DELETE` (23514) for every role.
- RLS is forced; the tenant policy is `TO evidgate_app`, the backfill policy `TO evidgate_owner`. The app role holds `SELECT` and `INSERT`, the operator `SELECT`; `evidgate_worker_sched` holds nothing. No `SECURITY DEFINER` function is added.
- `release_decision_release_created_idx (org_id, release_id, created_at desc, id desc)` serves the newest-aggregate read without a sort. The table is new, so `create index` locks nothing that exists.
- No backfill: releases bound before the migration get their first aggregate on the next live evaluation of a bound run or the next bind.
- `release_run_release_created_idx (org_id, release_id, created_at, id)` on `release_run` serves the aggregation's capped, ordered binding read without a sort. It is a plain `CREATE INDEX` in the migration transaction (SHARE lock on `release_run` for the build); `release_run` is append-only and small at pilot volume, so a concurrent out-of-band build is not planned.
- `reasons` also admits `aggregation_bound_exceeded`: a release holding more bindings than one aggregation reads (2000) stores an incomplete `INCONCLUSIVE` aggregate with every component missing, under the revision of its last aggregate, instead of keeping an older `PASS` current.

## Notes on deploy targets (`0130`)

- `0130` adds `public.deploy_target` (a named, ordered release destination per project, optional pinned policy revision) and `unique (org_id, project_id, id)` on `policy_revision` so the pin's composite FK names the target's own project. The unique name index is on `lower(name)`, across `active` and `disabled`.
- A target is never deleted: the guard trigger refuses `DELETE` for every role and allows only `active` <-> `disabled`; identity columns are immutable. `evidgate_app` may insert six columns and update four; `version` and `updated_at` belong to the shared trigger.
- Locks: the added unique constraint builds its index under `ACCESS EXCLUSIVE` on `policy_revision` until the migration commits (an append-only table, small, but treat it as a blocking migration); the rest creates new objects. The constraint is added only when absent, so re-running is a no-op. Number `0129` belongs to a sibling change; `0131` follows.

## Notes on outbound webhooks (`0131`)

- `0131` adds `public.webhook_endpoint` (URL, encrypted secret and its last-four hint, event-type list, soft-delete state) and `public.webhook_outbound_delivery` (one row per endpoint and event: `unique (org_id, endpoint_id, event_id)`). The inbound CI table `public.webhook_delivery` of `0106` is unchanged. Both tables have `unique (org_id, id)`, FORCE RLS with `TO evidgate_app` and `TO evidgate_owner` policies, and the `set_updated_at_and_version` trigger.
- Keys: the delivery's endpoint FK is `(org_id, project_id, endpoint_id)` against `webhook_endpoint_org_project_id_key`, so a delivery cannot name an endpoint of another project; `(org_id, event_id)` references `evaluation`, so a delivery cannot outlive its evaluation and carries no expiry of its own. A deleted endpoint keeps its row, and the partial unique `(org_id, project_id, url) where state <> 'deleted'` lets the URL be registered again.
- `webhook_endpoint.created_by` is a composite FK `(org_id, created_by)` to `membership (org_id, id)`, the shape of `api_token.created_by`. The replay function's `p_actor` is the operator's audit actor id (not a tenant member), so it carries no FK.
- Guards (SQLSTATE `23514`): an endpoint moves `active <-> disabled` and either to the terminal `deleted`; a delivery moves `queued -> sending -> delivered | retrying | dead_letter`, `retrying -> sending | dead_letter`, and `dead_letter -> queued` only when the caller is not `evidgate_app`. Neither table can be deleted from.
- Grants: `evidgate_app` holds SELECT, column-scoped INSERT and column-scoped UPDATE on both tables; the operator and sweep roles hold nothing (the endpoint row holds the encrypted secret).
- `evidgate.replay_webhook_delivery(p_event_id uuid, p_actor uuid)` returns `table (delivery_id uuid)`: owner-run, tenant-scoped, `EXECUTE` for `evidgate_app` only; it re-queues `dead_letter` deliveries of active endpoints and audits `webhook_delivery.replay` per row in the same transaction.
- Locks: new tables only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0130`. Deploy: the migrator before any API or Worker that registers endpoints or queues deliveries. Rollback: stop those, then drop the function, `webhook_outbound_delivery`, then `webhook_endpoint`.

## Notes on requirement intake (`0133`)

- `0133` adds `public.authoring_intake` (one row per submitted requirement: `text`, `docx`, `pdf` or `image`; its state, caps snapshot, extracted text and failure code) and `public.authoring_intake_slot` (the per-tenant extraction slots). Both have `unique (org_id, id)`, FORCE RLS with `TO evidgate_app` and `TO evidgate_owner` policies, and the `set_updated_at_and_version` trigger.
- Keys: the intake FKs are `(org_id, project_id)`, `(org_id, project_id, feature_node_id)`, `(org_id, project_id, artifact_id)` and `(org_id, created_by)`, so an intake cannot name a node or artifact of another project. The artifact key needs the new `artifact_org_project_id_key unique (org_id, project_id, id)`, added only when absent. `unique (org_id, artifact_id)` allows one intake per artifact. `created_by` is null for a service principal. The slot FK `(org_id, intake_id)` does not cascade.
- Artifact kinds: `artifact_kind_check`, `artifact_kind_policy_kind_check` and `redaction_rule_kind_check` gain `requirement_document` and `requirement_image`; the default caps and media types of the two kinds live in `ArtifactKindDefaults`, not in rows.
- Guard (SQLSTATE `23514`): an intake is inserted `received` and empty; what was submitted (identity, project, node, artifact, kind, text, media type, declared size, author, the `caps` snapshot, `created_at`) never changes, for the owner too; `received -> extracting | rejected`, `received -> ready` for `text` and `image` only, `extracting -> extracting | ready | rejected`; `ready` and `rejected` are frozen and a write that changes nothing passes. `DELETE` is allowed only when `current_user` is `evidgate_owner`.
- Grants: `evidgate_app` holds SELECT, column-scoped INSERT (the submitted columns and `caps`) and column-scoped UPDATE (`state`, `extracted_text`, `extracted_text_hash`, `failure_code`; never `caps`, which is written once at insert) on the intake, and SELECT, INSERT, DELETE and column-scoped UPDATE (`expires_at` only, the lease renewal; `slot` and `lease_id` never change) on the slot; the operator and sweep roles hold nothing (the extracted text is customer test data). `authoring_intake_pending_created_idx` is a partial index on `(org_id, created_at, id) where state in ('received', 'extracting')`, which the queue-position count reads.
- Erasure: the owner deletes a project's slots before its intakes (the slot key does not cascade), and an intake before its artifact.
- Locks: the `artifact` unique-index build blocks artifact writes until it finishes, and the three kind checks are dropped and added `NOT VALID` and then validated in the same transaction, so the `ACCESS EXCLUSIVE` lock of the drop and add is held until commit (the comment in the file says `SHARE UPDATE EXCLUSIVE`, which is wrong); the rest creates new objects and `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0132`. Deploy: the migrator before any API or Worker that accepts an intake or uploads a requirement artifact. Rollback: stop those, then drop `authoring_intake_slot`, `authoring_intake` and the guard function; the kind checks stay widened because rows of the new kinds may exist.

## Notes on requirements (`0132`)

- `0132` adds `public.requirement` (stable identity: kind, title, optional external ref, optional feature node, optional parent, `head_version_no`, soft-delete stamp) and `public.requirement_version` (append-only body log: `version_no`, NFC body capped at 20 000 code points, `content_hash`, `source`, author membership, reason). Both have `unique (org_id, id)`, FORCE RLS with `TO evidgate_app` and `TO evidgate_owner` policies.
- Keys: every reference is composite. `requirement` references `project`, `feature_node (org_id, project_id, id)` and itself (`parent`), so a parent or node of another project cannot be named; `requirement_version` references `requirement (org_id, project_id, id)` and `membership`. `unique (org_id, requirement_id, version_no)` is the duplicate-number guard; `unique (org_id, requirement_id, id)` is the pin target of later link tables. There is deliberately no key from the head number to a version row: the single writer moves the head in the transaction that inserts the version.
- Guards (SQLSTATE `23514`): `requirement_parent_acyclic` refuses a cycle under a per-project advisory lock; `requirement_head_step` lets `head_version_no` move only forward by one; `requirement_version_immutable` refuses every UPDATE of a version and any DELETE except by `evidgate_owner`.
- Grants: `evidgate_app` holds SELECT and INSERT on both tables and column-scoped UPDATE on `requirement` only; no DELETE (removal is the `deleted_at` stamp). The operator and sweep roles hold nothing (no policy admits them).
- Purge order (owner erasure): delete `requirement_version` rows first, then `requirement` rows. Deleting the identity first fails with `23503`.
- Locks: new tables only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0131`. Rollback: stop the writer, then drop `requirement_version`, then `requirement`.

## Notes on the GitHub Actions exchange removal (`0134`)

- `0134` drops `evidgate_resolve.resolve_ci_binding(text, bigint, bytea[])`, `evidgate.purge_expired_ci_token_issue(integer)` (the `0017`/`0019`/`0089` sweep and its worker-only ACL), `ci_token_issue_run_idx` (`0037`), then `public.ci_token_issue` and `public.ci_binding`, in that foreign-key order. Grants on the functions and tables are revoked first; there is no `CASCADE`, so an unexpected dependent object fails the file.
- Kept: `ingest_token`, `evidgate_resolve.resolve_ingest_token(text)` with its app-only grant, and every `permission` and `role_permission` row. `ci_binding:write` stays catalogued and granted because other integration operations still use it; `ingest_token:write` is unaffected. `audit_log` has no reference to these tables, so earlier `ci_binding.*` rows keep their text.
- The permission retention above describes `0134` only: `0137` removes the CI-binding permission and its role grants after the last GitHub App consumer is retired.
- Locks: `ACCESS EXCLUSIVE` on both tables until commit, 5 s `lock_timeout`. Only the removed exchange wrote them: stop the previous API and Worker before applying, then deploy the release without the exchange. A blocked file rolls back whole and is not journalled.
- Rollback: restore from backup; the tables and their rows are not recreated by a later migration. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0133`.

## Notes on the AI credit tables (`0135`)

- `0135` adds `public.ai_credit_account` (one row per organization: `balance_micro` available and `reserved_micro` held, both `>= 0`) and `public.ai_credit_entry` (append-only log: `kind` grant|reserve|consume|refund|expire|adjust, `amount_micro` magnitude (signed only for `adjust`), optional `call_id`, `billing_key`, `payload_hash`, reason, actor). Both have `unique (org_id, id)`, FORCE RLS with `TO evidgate_app` and `TO evidgate_owner` policies. The usage `metric` checks of `usage_ledger_entry`, `usage_rollup`, `usage_price` and `quota_counter` also accept `ai_credit`.
- Keys: `ai_credit_entry` references `ai_credit_account (org_id, id)` and `healing_llm_call (org_id, id)` (no cascade). `unique (org_id, billing_key)` is the replay guard and equals the usage ledger billing key of the entry's ledger row; a partial unique index on `(org_id, call_id, kind)` allows one entry of each kind per call.
- Guards (SQLSTATE `23514`): `ai_credit_entry_immutable` refuses every UPDATE of an entry and any DELETE except by `evidgate_owner`. The app role holds SELECT + INSERT on entries and SELECT + INSERT + UPDATE of the two balance columns on accounts; operator and sweep roles hold nothing.
- Purge order (owner erasure): delete `ai_credit_entry` rows before `healing_llm_call` rows or the project; the call key has no cascade and fails with `23503`.
- Locks: new tables; the four metric checks are re-added `NOT VALID`, validated, then swapped; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0134`. Rollback: forward-only; stop the writer and keep both tables and the widened checks, because ledger rows with metric `ai_credit` and the credit balances must survive.

## Notes on healing redaction reports (`0136`)

- `0136` adds `public.healing_redaction_report` (one row per provider call: `purpose`, `rule_version`, the `report` jsonb of rule ids, field paths and counts, and its `report_hash`) and widens `healing_llm_call`: the status check gains `blocked_leak`, `redaction_report_hash` must be a `sha256:` digest, and a `blocked_leak` row must name its report. The report never holds a value; the hash is the RFC 8785 digest of the report JSON.
- Keys: `(org_id, project_id)` to `project` and `(org_id, incident_id)` to `incident` (nullable, so an authoring generation names none); `unique (org_id, id)`. `candidate_id` has no key because `healing_candidate` does not exist yet.
- Guard (SQLSTATE `23514`): `healing_redaction_report_immutable` refuses every UPDATE and any DELETE except by `evidgate_owner`. RLS is FORCE with `TO evidgate_app` and `TO evidgate_owner` policies.
- Grants: `evidgate_app` holds SELECT and column-scoped INSERT only (`created_at`, `updated_at`, `version` stay at their defaults); the operator and sweep roles hold nothing.
- Purge order (owner erasure): `healing_redaction_report` rows before the incident rows they name (`23503` otherwise).
- Locks: the three constraints on `healing_llm_call` are added `NOT VALID` then validated, and take ACCESS EXCLUSIVE until the migrator's single transaction commits; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0135`. Deploy: the migrator before any Api or Worker that calls the gateway, because the first attempt of every call inserts a report row. Rollback: stop the gateway, delete or recode `blocked_leak` rows, drop the three constraints, restore the old status check, then drop the table.

## Notes on the artifact owner and the GitHub App removal (`0137`)

- One file, two parts. Part 1 adds the nullable `public.artifact.owner_credential_id` (1..256 characters when set), written once at insert by the minting credential; it is not in the `evidgate_app` column-level UPDATE grant, so no transition changes it. Rows minted before the file keep a NULL owner and the earlier any-authorised-caller rule, because nothing expires a `pending_upload` row. Part 2 retires the GitHub App.
- Part 2 drops `evidgate_resolve.installation_by_id(bigint)` and `evidgate.purge_expired_github_install_state(integer)` (both from `0108`), the indexes of the five tables, then `public.catalog_sync`, `public.git_repo_binding`, `public.webhook_delivery` (the inbound ledger of `0106`), `public.github_install_state` and `public.github_installation`, and last their five guard functions (`catalog_sync_guard`, `git_repo_binding_guard`, `webhook_delivery_guard`, `github_install_state_guard`, `github_installation_guard`). `catalog_sync` goes before `git_repo_binding` (the sync table holds the foreign key). Grants on the functions and tables are revoked first, each guarded; there is no `CASCADE`, so an unexpected dependent object fails the file.
- Part 2 also deletes every built-in and tenant `role_permission` grant for `ci_binding:write`, then its `permission` row, in foreign-key order. The guarded deletes can be replayed after the rows are absent. `ingest_token:write`, its grants, and historical `audit_log` rows (including `ci_binding.create` action text) remain unchanged.
- Kept: `user` and `user_identity` (GitHub login is unchanged), `public.webhook_endpoint` and `public.webhook_outbound_delivery` (`0131`, outbound Policy webhooks), `evidgate.replay_webhook_delivery`, `public.set_updated_at_and_version`, and `public.platform_sweep_audit` with its earlier `github_installation.resolve` and `github_install_state.purge` rows (append-only history).
- Locks: `ACCESS EXCLUSIVE` on `public.artifact` (part 1) and on the five GitHub tables (part 2) until commit, 5 s `lock_timeout`. The tables are written only by the removed install, binding and sync code, so stop the previous API and Worker before applying. A blocked file rolls back whole and is not journalled.
- Rollback: before commit the file rolls back whole. After commit the GitHub rows are gone: restore from backup, because no later migration recreates the tables. The artifact column may stay if the release is reverted (old code ignores it). Numbering: the migrator refuses a gap, so apply only on a tree that holds `0136`.

## Notes on requirement links (`0138`)

- `0138` adds `public.requirement_link`: one row per (requirement, target) where the target is exactly one live checklist item or one manual test case, pinned to one `requirement_version`. It has `unique (org_id, id)` and FORCE RLS with `TO evidgate_app` and `TO evidgate_owner` policies. `requirement_link_one_target_check` (`num_nonnulls(checklist_item_id, manual_test_case_id) = 1`) refuses a row with both or neither target (SQLSTATE `23514`).
- Keys: every reference is composite. The requirement key `(org_id, project_id, requirement_id)` and the item and case keys `(org_id, project_id, …)` keep both ends in one project; the version key `(org_id, requirement_id, requirement_version_id)` (the `0132` pin target) makes a version of another requirement impossible. The unique key `requirement_link_target_key` (`NULLS NOT DISTINCT` over project, requirement and both target columns) allows one link per requirement and target, whatever the version, so a case is never counted twice (`23505`).
- Grants: `evidgate_app` holds SELECT, INSERT and DELETE (an unlink is a delete); UPDATE is revoked until the relink migration grants the pin column. Operator and sweep roles hold nothing. The table has no audit columns or version trigger and is listed in `SchemaConventionScan.Exemptions` like `manual_case_link`.
- Purge order (owner erasure): delete `requirement_link` rows first, then `requirement_version` and `requirement` rows, and before any checklist item or manual test case a link names. Deleting a parent first fails with `23503`.
- Locks: new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0137`. Rollback: stop the writer, then drop `requirement_link`; no other table changes.

## Notes on tracker connections (`0139`)

- `0139` adds `public.tracker_connection` (one live read-only connection per project and provider; `state` active|needs_reauth|disconnected; `access_token_cipher` and `refresh_token_cipher` hold ciphertext only; `granted_scopes` is the space-delimited OAuth string; `create_issue_enabled` defaults to false), `public.tracker_item` (the read-through cache of tracker items: `provider_id`, `provider_key`, `kind`, display-only `url`, `content_hash`, `removed_at`) and `public.tracker_oauth_state` (the single-use consent state: SHA-256 `state_hash`, optional PKCE verifier ciphertext, `expires_at`, `consumed_at`, `completed_at`, `cancelled_at`), and the nullable `requirement.tracker_item_id` that `0132` left out.
- Keys: every reference is composite. `tracker_item` references `tracker_connection (org_id, project_id, id)`; `requirement (org_id, project_id, tracker_item_id)` references `tracker_item (org_id, project_id, id)`, so a link cannot cross projects or tenants. `tracker_oauth_state.user_id` references `public."user"` (the `0108` precedent). `0137` and `0138` are sibling lanes: the migrator refuses a gap, so apply only on a tree that holds `0138`.
- Guards (SQLSTATE `23514`): `tracker_connection_guard` makes a new connection active and read-only, freezes the identity columns, makes `disconnected` terminal (no token can be written back) and lets `upstream_resource_id` be set once. `tracker_oauth_state_guard` lets only `consumed_at`, `completed_at` and `cancelled_at` change, each from NULL to a value once; a CHECK requires `consumed_at` before either, and forbids both. A disconnect cancels the project's and provider's consents that have not completed, so an exchange still in flight cannot reconnect it: completing a consent and storing its connection is one statement. CHECKs keep a disconnected row free of both token columns and an active row holding an access token.
- Grants: `evidgate_app` holds SELECT and INSERT on all three tables and column-scoped UPDATE (connection: state, tokens, expiry, scopes, upstream id, `disconnected_at`; item: key, kind, url, hash, `last_seen_at`, `removed_at`; consent state: `consumed_at`, `completed_at`, `cancelled_at`); never DELETE and never UPDATE of `create_issue_enabled`. The operator and sweep roles hold nothing. These grants are column-scoped, not a token boundary: the app role can SELECT the cipher columns because the connect statement names them (only `TrackerConnectionSql` does; a test pins that). Carried, with receiver 13.10.4-T2: the first task whose connector reads tokens adds a security-definer read or a dedicated role and removes the cipher read from the connect statement.
- Purge order (owner erasure): clear or delete `requirement.tracker_item_id` rows first, then `tracker_item`, then `tracker_connection` and `tracker_oauth_state`, then the project. Consent states stay inert after they expire (a spent or expired state can never be taken, and each user's unspent states are capped at 10); `0143` adds the sweep of those expired states.
- Locks: new tables plus one nullable column and one composite key on `requirement`; `lock_timeout` is 5 s. Rollback: forward-only; stop the writer, drop the `requirement` key and column, then `tracker_item`, then the other two tables.

## Notes on test reports (`0140`)

- `0140` adds `public.test_report`: one immutable snapshot per report job (scope kind and selected ids, ordered sections, `language` `vi|en`, `schema_version`, the pinned requirement and case versions, the canonical `payload` with display values, and its `content_hash`). `job_id` is the task's logical key and `unique (org_id, project_id, job_id)` makes a redelivered job publish one report. `payload` is capped at 8 MiB by `test_report_payload_size_check`; a larger source fails the job instead of being truncated.
- Keys: `(org_id, project_id)` to `project` and the nullable `(org_id, created_by)` to `membership`; `unique (org_id, id)` and `unique (org_id, project_id, id)`. The scope kinds `manual_run` and `release` are allowed by the check although the routes refuse them until their source tables exist.
- Guard (SQLSTATE `23514`): `test_report_immutable` refuses every UPDATE and any DELETE except by `evidgate_owner`. RLS is FORCE with `TO evidgate_app` and `TO evidgate_owner` policies.
- Grants: `evidgate_app` holds SELECT and column-scoped INSERT only (`created_at`, `updated_at`, `version` stay at their defaults); the operator and sweep roles hold nothing.
- Purge order (owner erasure): delete `test_report` rows before the project or the membership they name (`23503` otherwise).
- Locks: new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0139`; `0139` belongs to another change and may not be on this branch yet. Rollback: stop the writer, then drop `test_report` and `evidgate.test_report_immutable()`.

## Notes on healing AI opt-in (`0142`)

- `0142` adds `public.healing_optin` (one AI consent per provider: states `requested|active|rejected|expired|revoked`, provider, canonical scope, requester and approver, test-data-only acknowledgement, close and revocation fields), `public.cross_border_transfer_evidence` (append-only evidence per sent attempt) and `healing_llm_call.optin_id`, `healing_llm_call.request_hash`, plus the `blocked_no_optin` status. No signatory, DPA or transfer-assessment fields exist (owner decision 2026-11-27, item 7).
- Keys and guards on `healing_optin`: `unique (org_id, id)`; a partial unique index on `(org_id, provider)` where `state in ('requested', 'active')` so any terminal state frees the provider; `healing_optin_approver_check` (`approved_by is null or approved_by <> requested_by`), `healing_optin_approval_check` (active/revoked require an approver, approval time and the acknowledgement), `healing_optin_scope_check` (exactly `{"all": true}` or 1..100 project ids), `healing_optin_window_check` and the reason length checks. `evidgate.healing_optin_transition()` (trigger, SQLSTATE `23514`) allows only the five legal transitions, freezes the request fields and the approval of an active consent, and makes an aged request unapprovable (only `requested -> expired` once the window passed, never `active`). The two-person rule is held by the database as well as the handlers.
- Grants on `healing_optin`: `evidgate_app` holds SELECT and column-scoped INSERT only on `id, org_id, provider, scope, requested_by, requested_expires_at` (state and decision columns stay at their defaults, so the app role cannot insert a born-approved row) and column-scoped UPDATE on `state` and the decision/close/revocation columns. RLS is FORCE with `evidgate_app` (tenant `org_id`) and `evidgate_owner` policies; operator and sweep roles hold nothing.
- `cross_border_transfer_evidence`: composite FKs `(org_id, project_id)` to `project`, `(org_id, optin_id)` to `healing_optin`, `(org_id, call_id)` to `healing_llm_call`, `unique (org_id, call_id)`, provider/hash/category checks. `evidgate.cross_border_transfer_evidence_immutable()` refuses every UPDATE and any DELETE except by `evidgate_owner` (SQLSTATE `23514`): the app role holds SELECT and column-scoped INSERT only.
- `healing_llm_call`: `healing_llm_call_optin_fk` on `(org_id, optin_id)`, `request_hash` in `sha256:<64 hex>` form, and `healing_llm_call_no_optin_check` requires `blocked_no_optin` rows to cost zero and carry neither an optin nor a request hash; the app role may insert `optin_id` and `request_hash`.
- Purge order (owner erasure): `cross_border_transfer_evidence`, then `healing_llm_call`, then `healing_optin`.
- Locks: new tables plus the ALTERs on `healing_llm_call` (which hold `ACCESS EXCLUSIVE` until the migrator commits); `lock_timeout` is 5 s. Numbering: apply only on a tree that holds `0141`. Rollback: drop the evidence table, then `healing_llm_call_optin_fk` and the two columns, re-add the status check without `blocked_no_optin`, then drop `healing_optin`.

## Notes on tracker sync (`0143`)

- `0143` adds `public.tracker_sync` (one row per connection: the `selection` object it was last imported with and its `selection_hash` content address, the run claim `run_id`/`run_state` idle|queued|running/`run_trigger` manual|scheduled/`lease_until`, `next_sync_at`, the scan checkpoint `scan_started_at`/`scan_cursor`/`scan_pending`/`scan_counts`, and the last result `last_finished_at`/`last_completed_at`/`last_outcome` completed|partial|failed/`last_reason`/`last_counts`), `tracker_item.selection_hash` (which selection last saw the item), `tracker_connection.refresh_claim_id`/`refresh_claim_until`, and one index on `tracker_oauth_state.expires_at`. It also creates the two sweep definers `evidgate.tracker_sync_due(timestamptz, uuid, integer)` and `evidgate.tracker_consent_sweep(integer)`.
- Keys: `tracker_sync` has `unique (org_id, id)` and `(org_id, connection_id)` as identity, so one sync row exists per connection; its composite key `(org_id, project_id, connection_id)` references `tracker_connection (org_id, project_id, id)`, so a sync row cannot name another project's or tenant's connection. `selection` is an object of at most 16 KiB; `selection_hash` and `tracker_item.selection_hash` are `sha256:` content addresses; `scan_pending` is an array of at most 2 MiB and the count objects are at most 1 KiB.
- Guards (SQLSTATE `23514`): `evidgate.tracker_sync_guard` requires a new row to be idle, freezes the identity columns (`id`, `org_id`, `project_id`, `connection_id`, `created_at`), refuses `idle -> running` (a run is queued first) and refuses a `run_id` change while running. `tracker_sync_claim_check` ties `run_id`, `run_trigger` and `lease_until` to `run_state`: all three are null exactly when idle and all present otherwise. `last_outcome` and `last_reason` are checked against the fixed vocabulary. RLS is FORCE with `TO evidgate_app` (`tracker_sync_tenant`) and `TO evidgate_owner` (`tracker_sync_owner_backfill`) policies.
- Definers and grants: `evidgate.tracker_sync_due` and `evidgate.tracker_consent_sweep` are `SECURITY DEFINER` with an empty `search_path`, `PUBLIC` revoked and `EXECUTE` granted to `evidgate_worker_sched` only; the sweep role holds no table privilege on `tracker_sync`. `evidgate_app` holds SELECT, INSERT and column-scoped UPDATE of the sync, claim, scan and result columns (never the identity columns, `created_at`, `updated_at` or `version`), and never DELETE; `evidgate_operator` and `evidgate_worker_sched` hold nothing on the table. The app role also gains UPDATE of `tracker_item.selection_hash` and the `tracker_connection.refresh_claim_id`/`refresh_claim_until` columns.
- Purge order (owner erasure): delete `tracker_sync` rows before the `tracker_connection` rows they name (`23503` otherwise).
- Locks: one new table, nullable columns on `tracker_item` and `tracker_connection`, and one index on `tracker_oauth_state`; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0142`. Rollback: drop the two definers, then `public.tracker_sync` and `evidgate.tracker_sync_guard()`, then the added columns and the index; items already marked removed keep their mark.

## Notes on report share links (`0144`)

- `0144` adds `public.test_report_share`: one read-only share link per row for one `test_report` (public prefix, HMAC-SHA256 of the secret under the shared credential pepper ring with a purpose label, pepper version, mandatory `expires_at` at most 90 days after creation, nullable `revoked_at`). The token itself is never stored.
- Keys: composite `(org_id, project_id, report_id)` to `test_report` and nullable `(org_id, created_by)` to `membership`; `unique (org_id, id)` and platform-wide `unique (prefix)`. A share cannot cross projects or tenants.
- Guard (SQLSTATE `23514`): `evidgate.test_report_share_guard` freezes the credential, report and expiry columns, refuses a second write or clearing of `revoked_at`, and refuses DELETE except by `evidgate_owner`. RLS is FORCE with `TO evidgate_app` and `TO evidgate_owner` policies.
- Grants: `evidgate_app` holds SELECT, column-scoped INSERT and UPDATE on `revoked_at` only, never DELETE; the operator and sweep roles hold nothing.
- Resolver: `evidgate_resolve.resolve_report_share(text)` returns `(org_id, project_id, share_id)` only; revocation, expiry and a deleted project or organization are judged in the tenant-scoped read, before the HMAC is checked.
- Purge order (owner erasure): delete `test_report_share` rows before the `test_report` rows they name (`23503` otherwise).
- Locks: new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0143`. Rollback: stop the writer, then drop the resolver, the table and `evidgate.test_report_share_guard()`.

## Notes on role profiles (`0145`)

- `0145` adds `public.role_prompt_template` (the platform seed catalogue; ships EMPTY with no placeholder rows), `public.role_profile` (one identity per custom profile, project-scoped, recording the seed it was cloned from), `public.role_profile_version` (one immutable row per saved version: `content`, `retired`, `content_hash`, author, reason) and `public.role_profile_use` (the profile and version a generation was pinned to, by custom version or by direct seed; one row per AI run).
- Keys: `role_prompt_template` is keyed by `(seed_code, seed_version, output_kind, locale)` with a secondary `(id, seed_version, content_hash)` pin key; `role_profile` carries `unique (org_id, id)` and `unique (org_id, project_id, id)`; `role_profile_version` carries `unique (org_id, id)`, `unique (org_id, project_id, profile_id, version_no)` and the pin key `(org_id, project_id, profile_id, version_no, content_hash)`; `role_profile_use` carries `unique (org_id, id)` and `unique (org_id, ai_run_id)`. Every tenant reference is composite: `project`, `role_profile`, `role_profile_version` and `membership` all carry `org_id`; `role_profile.seed_*` is `match full` so the four seed-copy columns are all null or all name a catalogue row; `role_profile_use` names a custom version through `(org_id, project_id, custom_profile_id, version_no, content_hash)` and a seed through `(seed_template_id, version_no, content_hash)`, with an exclusive CHECK tying the backing key to `profile_id`. There is deliberately no unique key on `content_hash`.
- Guards (SQLSTATE `23514`): `evidgate.role_profile_immutable()` is attached to all four tables and refuses every UPDATE for every role and any DELETE except by `evidgate_owner`.
- Grants: `evidgate_app` holds SELECT + INSERT on `role_profile` and `role_profile_version`, SELECT only on `role_profile_use` (its writer and the run foreign key land together) and SELECT on the catalogue; UPDATE/DELETE/TRUNCATE are revoked, and operator and sweep roles hold nothing on the three tenant tables (operator keeps SELECT on the catalogue). RLS is ENABLE + FORCE with `TO evidgate_app` and `TO evidgate_owner` policies on every table; the tenant policies add `evidgate.current_project_id()` narrowing when a project setting is present.
- Purge order (owner erasure): `role_profile_use`, then `role_profile_version`, then `role_profile`; never a shared `role_prompt_template` row a profile or a run still names (`23503`).
- Locks: new tables only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds the preceding migration. Rollback: stop the writer, then drop the four tables and `evidgate.role_profile_immutable()`.

## Notes on requirement link review (`0146`)

- `0146` adds `public.requirement_link_review`: one append-only row per (link, pinned version, reviewed head version), holding the normalised `reason`, nullable `reviewed_by_membership_id` and `reviewed_at`. `link_id` has no foreign key on purpose: a review outlives an unlink and a relink reuses the link id with a new pin. Keys: composite `(org_id, project_id)` to `project`, `(org_id, project_id, requirement_id)` to `requirement`, `(org_id, requirement_id, pinned_version_id)` and `(org_id, requirement_id, reviewed_version_id)` to `requirement_version`, and `(org_id, reviewed_by_membership_id)` to `membership`; `unique (org_id, id)` and `unique (org_id, requirement_id, link_id, pinned_version_id, reviewed_version_id)`.
- Guards (SQLSTATE `23514`): `requirement_link_review_reason_check` (1..500 characters, non-blank) and `requirement_link_review_distinct_check` (`pinned_version_id <> reviewed_version_id`). `evidgate.requirement_link_review_immutable` refuses UPDATE for every role and DELETE for every role but `evidgate_owner` (the erasure path reads `current_user`). RLS is FORCE with `TO evidgate_app` (`requirement_link_review_tenant`) and `TO evidgate_owner` (`requirement_link_review_owner_backfill`) policies.
- Grants: `evidgate_app` holds SELECT and INSERT only (UPDATE, DELETE and TRUNCATE revoked); `evidgate_operator` and `evidgate_worker_sched` hold nothing.
- Purge order (owner erasure): delete `requirement_link_review` rows before the `requirement_link`, `requirement_version`, `requirement`, `membership` and `project` rows they name (`23503` otherwise).
- Locks: new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number up to `0145`. Rollback: drop the trigger and `evidgate.requirement_link_review_immutable()`, then the table.

## Notes on AI spend control (`0147`)

- `0147` adds `public.ai_spend_global` (platform table: micro-credit held or spent per UTC day and the alert claim), `public.ai_credit_open_reserve` (one row per unsettled reserve), `public.ai_transfer_intent` (written before a send, resolved once), `ai_credit_account.period_cap_micro`, `period_start`, `period_spent_micro`, `healing_llm_call.cost_micro` and `unavailable_reason`.
- Guard: the `AFTER INSERT` definer `evidgate.ai_credit_entry_spend()` on `ai_credit_entry` is the only writer of the counters and refuses a reserve with SQLSTATE `EG001` (platform day, ceiling read from the transaction setting `evidgate.ai_spend_cap_micro`) or `EG002` (tenant month). `evidgate.ai_transfer_intent_transition` allows one resolution (`23514`).
- Grants: the application role cannot touch `ai_spend_global`, only reads `ai_credit_open_reserve`, and on `ai_transfer_intent` holds SELECT, column-scoped INSERT and UPDATE on `call_id, resolved_at`. `evidgate_worker_sched` executes `stale_ai_credit_reserves` (now reading the open table) and `stale_ai_transfer_intents`.
- Purge order (owner erasure): delete `ai_transfer_intent` before the `healing_llm_call` and `healing_optin` rows it names; open reserves go with their entry (cascade).
- Locks: new tables plus nullable or defaulted columns; the backfill reads the whole credit history once; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0146`. Rollback: drop the spend trigger and function, restore the `0141` reaper function and its index, drop the three tables and the added columns.

## Notes on authoring generations (`0148`)

- `0148` adds `public.authoring_generation`: one row per AI-assisted authoring run. It stores what the run was asked (action, intake ids, input references, pinned AI-settings and role-profile references, output kind, schema and prompt versions, model tier and model, input/cache/request hashes), where it is in its life (`state`, `progress`, `outcome_code`, `error`), what it cost (`cost_micro`, `cache_hit`, nullable `ai_run_id`), the output references, and the acceptance columns (`accepted_at`, `accepted_by`, `accepted_refs`). It carries references and hashes only, never requirement text, prompt or model output.
- Keys: `unique (org_id, id)`, `unique (org_id, project_id, id)` and `unique (org_id, project_id, idempotency_key)`; composite FKs `(org_id, project_id)` to `project`, `(org_id, ai_run_id)` to `healing_llm_call` (the only one, DEFERRABLE INITIALLY DEFERRED, so the call row and this reference commit together), and nullable `(org_id, requested_by)` / `(org_id, accepted_by)` to `membership`. Indexes on `(org_id, project_id, created_at desc, id desc)`, `(org_id, project_id, state)` and the partial `(org_id, ai_run_id)`.
- Guard (SQLSTATE `23514`): `evidgate.authoring_generation_guard()` runs for every role. INSERT must be `queued` with every produced column null/default; UPDATE never changes the identity columns (all insert columns plus `created_at`); edges are `queued -> queued|running|canceled` and `running -> running|succeeded|failed|blocked|canceled`; a terminal row never changes except one late write on a `canceled` row that records its in-flight call (`ai_run_id` and `cost_micro` both move from null to set, nothing else). DELETE is `evidgate_owner` only. Checks couple terminal state to `finished_at` and `outcome_code` (`canceled` names `canceled`, `succeeded` names `ok` or `cache_hit`), `running` to `started_at`, acceptance to a `succeeded` row, and bound every text and jsonb column.
- RLS is ENABLE + FORCE with `authoring_generation_app_tenant` (org, narrowed to `evidgate.current_project_id()` when set) and `authoring_generation_owner_backfill`. Grants: `evidgate_app` holds SELECT, column-scoped INSERT of the request columns and column-scoped UPDATE of the run-progress columns (`state`, `ai_run_id`, `cost_micro`, `cache_hit`, `outcome_code`, `error`, `output_refs`, `progress`, `started_at`, `finished_at`), never DELETE; the `accepted_*` columns have no UPDATE grant yet (the accept lane adds it); operator and sweep roles hold nothing.
- Purge order (owner erasure): delete `authoring_generation` rows before the rows they name (`project`, `membership`, `healing_llm_call`).
- Locks: new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0147`. Rollback: stop the writer, then drop the table and `evidgate.authoring_generation_guard()`.

## Notes on tracker bug links (`0149`)

- `0149` adds `public.tracker_item_link` (one bug item to exactly one manual or automated test case of the same project), plus `tracker_item.title` (NFC, 1..200 code points) and `tracker_item.is_open` (null until a sync reads the provider status; `false` when closed, `true` when open).
- Keys: `tracker_item_link` carries `unique (org_id, id)`, `unique nulls not distinct (org_id, project_id, tracker_item_id, manual_test_case_id, test_case_id)` and the `one_target_check` on `num_nonnulls(manual_test_case_id, test_case_id) = 1`; composite FKs pin the project, the item and the manual case, the catalog key is `(org_id, test_case_id)` as in `0063`, and the membership key is nullable for service principals.
- Guard (SQLSTATE `23514`): `evidgate.tracker_item_link_guard()` refuses a test case of another project and an item whose kind is not `bug`. RLS is ENABLE + FORCE with `TO evidgate_app` (tenant) and `TO evidgate_owner` (backfill) policies.
- Grants: `evidgate_app` holds SELECT, INSERT and DELETE on `tracker_item_link` (never UPDATE) and gains column UPDATE of `tracker_item.title` and `tracker_item.is_open`; operator and sweep roles hold nothing on the link table.
- Purge order (owner erasure): delete `tracker_item_link` rows before `tracker_item`, `manual_test_case`, `test_case` or `membership` rows they name (`23503` otherwise).
- Locks: one new table and two nullable columns on `tracker_item`; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0148` (0146-0148 land first). Rollback: drop `public.tracker_item_link` and `evidgate.tracker_item_link_guard()`, then drop the two columns and their check.

## Notes on checklist item lineage and case filters (`0150`)

- `0150` adds `public.checklist_item_lineage`: one append-only row per (source item, result item, relation, change) that an applied merge (`merged_into`, source to survivor) or split (`split_from`, original to new item) writes, with the change and batch that wrote it. Composite `(org_id, project_id, …)` keys to `project`, both `checklist_item` rows and `authoring_change`.
- Guards (SQLSTATE `23514`): the relation and not-self checks; `evidgate.authoring_lineage_immutable` refuses UPDATE for every role and DELETE for every role but `evidgate_owner`.
- Grants: `evidgate_app` holds SELECT and INSERT only; `evidgate_operator` holds SELECT and no policy; `evidgate_worker_sched` holds nothing.
- Purge order (owner erasure): delete lineage rows before the `checklist_item`, `authoring_change` and `project` rows they name (`23503` otherwise).
- Also adds `manual_test_case_source_idx` (live cases by source in `(code, id)` order) and `authoring_version_case_creator_idx` (the first versions of cases by author), for the manual-case `source` and `owner` filters.
- Locks: one new table plus two non-concurrent index builds, which block writes to `manual_test_case` and `authoring_version` while they build. Rollback: drop the two indexes, the trigger and `evidgate.authoring_lineage_immutable()`, then the table.

## Notes on the role prompt seed library (`0151`)

- `0151` inserts version 1 of the platform seed catalogue into `public.role_prompt_template` (`0145`): eight rows, `ba` and `qa`, `checklist` and `test_case`, `vi` and `en`. It adds no table, column, grant or policy.
- The reviewed text is `docs/research/role-prompts-seed-library-v1.md`; `RolePromptLibraryTests` compares the installed rows with it. A changed text is a new seed version in a new migration, never an edit of these rows.
- Idempotent: the insert conflicts on `(seed_code, seed_version, output_kind, locale)`, and a closing check aborts the run when a row with that key differs in body, profile document, content hash or provenance.
- Rollback: an owner deletes the eight rows while no `role_profile` or `role_profile_use` row names them; a referenced seed stays (the foreign keys refuse the delete).

## Notes on generation acceptance and late cost records (`0152`)

- `0152` adds `ai_transfer_intent.credit_call_id` (nullable: the call id the send's credit is held under; application INSERT grant, frozen afterwards) with a partial index on unresolved rows, and replaces the two guard functions `evidgate.ai_transfer_intent_transition()` and `evidgate.authoring_generation_guard()`.
- `authoring_generation` finished rows gain two edges, each changing only its own columns (`23514` otherwise): accept (`succeeded` only; `accepted_at`, `accepted_by`, `accepted_refs`; the first time and member are kept and `accepted_refs` only grows) and late record (`failed` or `canceled`, `started_at` set, `cost_micro` still null; sets `cost_micro`, and `ai_run_id` when null, once; without a call id the cost is 0). It replaces the canceled-only late write of `0148`. A live row's accept columns cannot change, and a queued row carries no call id or cost.
- Grants: `evidgate_app` gains UPDATE on `accepted_at`, `accepted_by` and `accepted_refs`.
- Indexes: `authoring_generation_live_idx` (`org_id, created_at, id` of queued and running rows) serves the detail read's waiting class.
- Locks: one nullable column and two partial indexes on small tables; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0151`. Deploy: the migrator before the API and Worker of this change. Rollback: stop them, then revoke the three column grants, restore the `0147` and `0148` function bodies, drop both indexes and the column.

## Notes on evidence retention (`0153`)

- `0153` adds `public.artifact.object_absent_at timestamptz` (the first sweep that found a `ready` row's object missing; cleared when the object is present again), five partial indexes on `public.artifact` (`artifact_ready_created_idx (org_id, created_at) where state = 'ready'`, `artifact_ready_key_idx (org_id, (object_key collate "C")) where state = 'ready'`, `artifact_pending_delete_idx (org_id, id) where state = 'pending_delete'`, `artifact_stale_upload_idx (org_id, created_at) where state in ('pending_upload', 'uploaded')`, `artifact_metadata_purge_idx (org_id, created_at) where state in ('deleted', 'rejected') and attempt_id is null`), one partial index on `public.task` (`task_open_org_idx (org_id) where state <> 'done'`, read by the due query), and two definers in schema `evidgate`: `evidgate.artifact_sweep_org_ids(p_after uuid, p_limit integer) returns setof uuid` (tenant ids that hold artifacts, limit 1..1000) and `evidgate.purge_artifact_metadata(p_org_id uuid, p_default_days integer, p_as_of timestamptz, p_limit integer, p_dry_run boolean) returns table (removed integer, referenced integer)` (rows in `deleted`/`rejected` with no `attempt_id`, older than the project's `metadata_days` or the default, named by no `raw_report`, `raw_report_reprocess` or `authoring_intake`; `masking_event` rows deleted first; `p_as_of` clamped to `now()`; `p_limit` 1..500; a dry run deletes nothing and reports `removed = 0`). `artifact_expiry_idx` predates this migration (`0028`). No table is added.
- Grants: `evidgate_app` gains `UPDATE (object_absent_at)` on `public.artifact`; `PUBLIC` is revoked on both functions and `EXECUTE` is granted to `evidgate_worker_sched` only. The sweep role holds no table privilege on `artifact`; every purge predicate names `p_org_id` because the owner policies are open, so that filter is the tenant boundary.
- Definers: both are `SECURITY DEFINER` with `set search_path = ''` and schema-qualified bodies. Each call appends one `public.platform_sweep_audit` row (actor `evidgate_worker_sched`, `removed`, `batch_limit`, `budget_exhausted`): `artifact_sweep_org_ids` writes action `artifact.sweep_tenants`, `purge_artifact_metadata` writes `artifact.metadata_purge` (`removed = 0` on a dry run).
- Locks: one nullable column and five indexes on `public.artifact` and one on `public.task` (plain `CREATE INDEX`, so task writes wait while that one builds), with `set local lock_timeout = '5s'` at the top; `purge_artifact_metadata` sets the same 5 s `lock_timeout` and selects its batch with `FOR UPDATE SKIP LOCKED` (at most 500 rows). Numbering: the migrator refuses a gap, so apply only on a tree that holds `0149` (0150–0152 belong to other work and land first). Rollback: revoke and drop the two functions, drop the six indexes (`public.task_open_org_idx` among them) and `public.artifact.object_absent_at`.

## Notes on operator identity and staff sessions (`0154`)

- `0154` adds `public.platform_operator` (one row per provisioned `(issuer, subject)` pair, `state` `enabled`/`disabled` with `disabled_at` coupled by a CHECK) and `public.platform_operator_session` (one row per staff session: 32-byte `token_hash`, `idle_expires_at <= absolute_expires_at`, `revoked_at`/`revoke_reason` coupled by a CHECK), and extends `public.platform_operator_audit` with nullable `operator_id`, `session_id` and `reason` so identity acts share the platform trail. Both tables carry no `org_id`; they are listed as `platform` in `contracts/rls-exceptions.txt`.
- Keys: `platform_operator` has `unique (issuer, subject)`; `platform_operator_session` references `platform_operator (id)`, is `unique (token_hash)`, and indexes live sessions per operator and `absolute_expires_at`. Its guard trigger freezes `id`, `operator_id`, `token_hash`, `created_at` and `absolute_expires_at`, and a revoked row is final; `platform_operator`'s guard freezes `id`, `issuer` and `subject`. Both tables are ENABLE + FORCE with an `evidgate_owner` policy only, and every runtime role holds no table privilege.
- Definers: `evidgate.platform_operator_manage` (`add`/`disable`/`list`, executable by `evidgate_platform_operator` only) writes the operator row, ends live sessions on disable through `evidgate.operator_sessions_end` and appends one audit row per actual change (a disable that ends live sessions adds one `operator.session.ended_disabled` row covering them); `evidgate.operator_session_open` (30 min idle, 8 h absolute, rotation of presented hashes with one `operator.session.ended_rotated` audit row per ended session, disabled/unknown outcomes), `evidgate.operator_session_use` (re-reads the operator state every request, slides idle without passing the absolute end), `evidgate.operator_session_sign_out` (idempotent revoke) and `evidgate.operator_sign_in_refused` (listed operators only) are executable by `evidgate_operator_auth` only. All five refuse a call inside a tenant transaction (`23514`) and pin `search_path = ''`; the audit row shares the call's transaction, so a failed audit insert rolls the change back.
- Locks: new tables, plus ACCESS EXCLUSIVE on `platform_operator_audit` with one CHECK scan; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0153`. Rollback: application first, then drop the five functions, `evidgate.operator_sessions_end`, the two guard functions, both tables, the two `platform` lines in `contracts/rls-exceptions.txt`, and finally `evidgate_operator_auth`'s `USAGE` on `evidgate` and the role itself once no connection names it. The added audit columns and relaxed NOT NULLs stay: rows already written use them.

## Notes on the gate metric snapshot store (`0155`)

- `0155` adds `public.gate_metric_snapshot`: one append-only observation of one phase-gate metric over one period, holding counts, rates and closed reasons only, with no `org_id` or any tenant identifier. `gate`, `metric`, `unavailable_reason`, `recorded_by` and `metric_version` are closed checks; `sample_counts` is a JSON object capped at 4 KiB; `period_start <= period_end`.
- One guard trigger (`evidgate.gate_metric_snapshot_append_only`, SQLSTATE `23514`) refuses UPDATE and DELETE; TRUNCATE is revoked from every runtime role. ENABLE + FORCE RLS with owner insert/select policies only; `revoke all` from `public`, `evidgate_app`, `evidgate_operator` and `evidgate_worker_sched`, so no runtime role holds a table privilege.
- Three owner-owned definers with `set search_path = ''`: `evidgate.gate_metric_org_ids(date, date, uuid, integer)` and `evidgate.record_gate_metric_snapshot(jsonb)` grant EXECUTE to `evidgate_worker_sched` only; `evidgate.read_gate_metric_snapshots(text, text, date, date, boolean, timestamptz, uuid, integer)` grants EXECUTE to `evidgate_app` only.
- `contracts/rls-exceptions.txt` carries the matching `platform` row. Rollback: drop the trigger, the three definers and the trigger function, then the table, and remove that row in the same change.

## Notes on the generation answer cache (`0156`)

- `0156` adds `public.authoring_generation_cache`: one validated model answer per organization, project and content key, with FORCE RLS narrowed to the connection's project. The application role selects, inserts the answer columns and updates only `hits`/`last_hit_at`; no operator or scheduler grant.
- A trigger refuses any other update and any delete but the owner's. No erasure sweep removes these rows yet; the project erasure path must delete them before `authoring_generation` and the project.
- Locks: a new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0155`. Deploy: the migrator before the API and Worker of this change. Rollback: stop them, then drop the table and its guard function.

## Notes on imported test identities (`0157`)

- `0157` adds `public.case_import_identity`: one row per imported test identity (producer kind, suite key and name hash, with the untrusted display name) a report named that no planned execution matched. `state` is `unmapped`, `mapped` or `conflicted`; a decided row is `mapped` with `case_id` set (bound) or null (dismissed). `proposed_case_id` is a unique-match proposal that binds nothing.
- Keys: `unique (org_id, id)`, `unique (org_id, project_id, producer_id, suite_key, name_hash)` and a partial unique index `case_import_identity_case_key` on `(org_id, project_id, case_id) where case_id is not null` (a case stands for one identity). Composite FKs pin the project, the bound case, the proposed case and the first-seen run; `case_import_pending_idx` serves the state-filtered keyset page.
- Constraints (SQLSTATE `23514`): `producer_id` is a lowercase word of 1–64 characters, `suite_key` at most 512 characters, `name_hash` a `sha256:` content address, `display_name` 1–512 characters, `state` closed, and `decision_check` ties `mapped` to `resolved_at`, keeps `resolved_by` and `case_id` on decided rows and `proposed_case_id` on `unmapped` rows only.
- Guard (SQLSTATE `23514`): `evidgate.case_import_identity_guard()` creates rows `unmapped`, freezes the identity columns, refuses undoing a decision (`mapped` stays `mapped`, `conflicted` never returns to `unmapped`) and refuses a case of another project. RLS is ENABLE + FORCE with a tenant policy `TO evidgate_app` and a backfill policy `TO evidgate_owner`.
- Grants: `evidgate_app` holds SELECT, INSERT and column UPDATE of `state`, `case_id`, `proposed_case_id`, `resolved_by` and `resolved_at` (never DELETE); `evidgate_operator` and `evidgate_worker_sched` hold nothing on the table.
- Purge order (owner erasure): delete `case_import_identity` rows before the `run`, `test_case` or `project` rows they name (`23503` otherwise).
- Locks: one new table only; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0157` (sibling lanes land first). Rollback: drop the trigger and `evidgate.case_import_identity_guard()`, then the table.

## Notes on operator support access (`0158`)

- `0158` repoints `support_grant.operator_user_id` at `public.platform_operator`, drops the `approver <> operator` CHECK, adds `request_key`/`request_hash` (one idempotency key per operator) and the trigger `support_grant_separation_guard`, which refuses an approval by the user whose linked Google identity is the requesting operator's, or any approval when the operator's issuer is not Google. It stops, changing nothing, when a grant names an operator that is not provisioned.
- Functions: the `0115` grant predicates now also require the operator to be enabled; `resolve_active_grant` is replaced by `operator_grant_lookup`; `audit_append_event` is the `0101` chain writer with the actor kind as a parameter; `support_read_record` writes the `support.read` audit row and the `support_access` event inside the read transaction and raises `EG001` when the grant is no longer live.
- Grants: `evidgate_operator_auth` gains `EXECUTE` on `support_grant_file` and `support_grant_mine`; `evidgate_operator` gains `EXECUTE` on `operator_grant_lookup`, `support_read_record` and `support_access_refused`. No table privilege changes; the application and worker roles gain nothing.
- Locks: `ACCESS EXCLUSIVE` on `support_grant` with one foreign-key and one CHECK validation over support requests only, `ACCESS EXCLUSIVE` on `public."user"` (dropping the old foreign key) and `SHARE ROW EXCLUSIVE` on `platform_operator` (adding the new one), all held to the end of the migration, so apply it in a quiet window; `lock_timeout` is 5 s. Rollback is in the file header.

## Notes on the storage usage roll-up (`0159`)

- `0159` adds `public.storage_usage_daily`: one row per organization, project and closed UTC day (`bytes_stored`, `objects`, `byte_seconds`, `gb_month`, `artifact_failures`, and `egress_bytes`, which is null with `egress_unavailable_reason = 'unavailable'` because nothing measures downloads), `unique (org_id, id)`, `unique (org_id, project_id, day)` and a composite foreign key to `public.project`. It also adds `artifact_project_state_idx (org_id, project_id, state, updated_at)`.
- Grants: the table is append-only for the runtime. `evidgate_app` holds `SELECT` and `INSERT`; `PUBLIC`, `evidgate_operator` and `evidgate_worker_sched` hold nothing. `FORCE` row level security with a tenant policy for `evidgate_app` and a backfill policy for `evidgate_owner`.
- Rows are billing evidence: keep them at least 400 days; no purge job exists.
- Locks: one new table and one plain `CREATE INDEX` on `public.artifact` (artifact writes wait while it builds), with `set local lock_timeout = '5s'` at the top. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0156`-`0158`. Rollback: drop the index and the table after the Worker that writes it is rolled back.

## Notes on the answer cache actions (`0160`)

- `0160` widens `authoring_generation_cache_action_check` to the four generation actions, so a rebuild and a translation can store their validated answer. No table, column, grant or policy changes.
- Locks: ACCESS EXCLUSIVE on `authoring_generation_cache` with one CHECK scan; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0159`. Deploy: the migrator before the API and Worker of this change. Rollback: stop them, delete the `rebuild` and `translate` rows as `evidgate_owner`, then restore the two-action check.

## Notes on login providers (`0161`)

- `0161` deletes `public.user_identity` rows whose `provider` is `github` and sets `user_identity_provider_check` to `provider in ('google', 'entra')`; `user`, `membership`, invites, `session` and `audit_log` rows stay. Before the delete it loads a count-only notice of how many users lose their only identity. Running the file again deletes nothing and leaves the same named constraints.
- `organization.allowed_entra_tenant_ids uuid[]` (null = no list, empty array = admits nobody) carries three named checks: `organization_entra_tenants_count_check` (at most 16 ids), `organization_entra_tenants_null_element_check` (no NULL element) and `organization_entra_tenants_reserved_check` (neither the all-zero id nor `9188040d-6c67-4c5b-b112-36a304b66dad`, Microsoft's personal-accounts tenant). `evidgate_app` already has table-level UPDATE on `organization` (0004), so no grant changes.
- `evidgate_resolve.login_upsert_identity` (re-created from 0042): an unknown identity with a null or blank `p_email` creates nothing and returns no row; a known identity signs in without an address. `evidgate_resolve.entra_tenant_admits_user(uuid, uuid)` (security definer, `search_path = ''`, EXECUTE revoked from PUBLIC and granted to `evidgate_app`): true only when the user holds at least one `active` membership in a non-deleted organization and every such organization lists the tenant (null or empty list does not list it; suspended organizations count; no row limit).
- Locks: one `user_identity` scan and an ACCESS EXCLUSIVE constraint swap on the same table, plus a nullable column add and three constraint adds on `organization`, with `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree holding every number below `0161` (sibling lanes land first). Rollback: drop the three organization checks, the column and `entra_tenant_admits_user`, restore 0042's upsert body and 0041's provider check, and restore the deleted rows from the pre-deploy backup.

## Notes on live platform settings (`0162`)

- `0162` adds `platform_setting_revision` (append-only for every role, the owner included), `platform_setting_current` (one row per group, composite FK `(group_name, revision_id)` so a group cannot point at another group's revision), `platform_setting_notice` (append-only; its insert sends `pg_notify('evidgate_platform_setting', <group>)`) and `platform_secret_version` (ciphertext only; `staged → active → superseded → retired`, at most one active per group and slot, retiring erases the ciphertext). It adds `setting_group` and `setting_revision_id` to `platform_operator_audit`.
- Grants: no application role holds any privilege on the new tables. `evidgate_operator_auth` executes `platform_setting_bootstrap`, `platform_setting_publish`, `platform_setting_view`, `platform_setting_history` and `platform_secret_stage` (each derives the operator from the live session's token hashes); `evidgate_app` executes `platform_setting_effective` and `platform_secret_read`; `evidgate_worker_sched` executes `platform_secret_retire_unused`.
- A publish takes the group's pointer row lock, compares it with the revision the caller read and writes revision, audit row, pointer, secret state changes and notice in one transaction. A secret write also needs a session signed in within the last 15 minutes, by the database clock.
- Locks: new tables, plus two nullable columns, constraints and one unique index on `platform_operator_audit` (a short exclusive lock on a small table); `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0162`. Deploy: the migrator before the API and Worker of this change. Rollback: deploy the previous API and Worker; the objects may stay. They then read the configured values again, so a limit lowered through the console no longer applies until the configuration carries it.

## Notes on generation pins (`0163`)

- `0163` adds `public.ai_settings_use` (one append-only row per generation run: a saved settings version pinned through `project_ai_settings_pin_key`, or the platform default template at version 0) and links both use tables to `public.authoring_generation` through `(org_id, project_id, ai_run_id)` with `on delete cascade`. A pin cannot name a run of another project or tenant. The app role gains INSERT on `public.ai_settings_use` (SELECT + INSERT, with the tenant policy and an owner policy) and on `public.role_profile_use` (SELECT + INSERT); operator and sweep roles hold nothing. Both tables keep the 0145 append-only guard (`evidgate.role_profile_immutable` for the profile pin, `evidgate.authoring_settings_immutable` for the settings pin), so the cascade runs as the table owner and the owner erasure path that removes a generation removes its pins.
- Locks: one unique index on `project_ai_settings` (small table) and one validated foreign key on `role_profile_use` (empty before this change, no writer yet), plus the new table; `lock_timeout` is 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds `0162`. Deploy: the migrator before the API and Worker of this change. Rollback: revoke INSERT on `public.role_profile_use`, drop `role_profile_use_run_fk`, drop `public.ai_settings_use` and `project_ai_settings_pin_key`.

## Notes on the console healing switch (`0164`)

- `0164` adds `evidgate.healing_switch_set_system_operator` (EXECUTE: `evidgate_operator_auth` only) and the nullable `platform_operator_audit.request_id`. `healing_switch_set_system` and its grant to `evidgate_platform_operator` are unchanged, so the `psql` runbook path is too.
- The function takes session token hashes, not an operator id, and the version the caller read (0 while there is no system row); a different version writes nothing. A console write leaves two audit rows: the switch definer's and `healing.switch.console_set`.
- Locks: one nullable column and one check on `platform_operator_audit` (a short exclusive lock on a small table), `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0164`. Deploy: the migrator before the API of this change. Rollback: deploy the previous API; the function may stay or be dropped, the column may stay.

## Notes on requirement input artifacts (`0165`)

- `0165` makes `public.artifact.run_id`, `execution_key` and `attempt_no` nullable and adds `file_name text`, so a signed-in member can upload a requirement document or image before any run exists. `artifact_run_scope_check` ties the two shapes together: a run-less row is a `requirement_document`/`requirement_image` with no execution key, attempt number or resolved attempt; a run-bound row keeps a key and a number.
- `artifact_requirement_run_guard` (BEFORE INSERT, and BEFORE UPDATE OF `run_id, kind` when either changes) refuses a requirement row that names a run; rows written before the migration stay valid and updatable. `artifact_file_name_check` bounds the name to 200 characters, forbids control characters and allows it only on a run-less row.
- `artifact_object_key_shape_check` gains the input key `org/<org>/project/<project>/input/<artifact id>` and requires `run_id` for the run key (a null `run_id` made the old branch NULL, which a CHECK treated as passing). Staging stays `pending/<org>/<id>`.
- Grants, policies and the existing triggers of 0028/0066/0095/0153 are unchanged.
- Locks: ACCESS EXCLUSIVE on `public.artifact` for the transaction (column changes, one `ALTER TABLE` adding the three CHECK constraints over one scan of every row, two triggers), `lock_timeout` 5 s. Numbering: `0165` follows `0164`; the migrator refuses a gap, so apply only on a tree that holds `0164`. Rollback: delete the run-less rows as `evidgate_owner` after removing their `authoring_intake` rows, drop the two triggers, the function and the two checks, restore the 0028 shape check, drop `file_name` and set NOT NULL on the three columns.

## Notes on outbound email (`0166`)

- `0166` adds `public.notification` (one row per organisation and `notification_key`; forced RLS; `evidgate_app` reads, inserts the request columns and moves `state`, `attempts`, `provider_message_id`, `last_error_code`, `sent_at`; no delete). `notification_guard` allows `pending -> sending|failed` and `sending -> sending|pending|sent|failed|dead_letter`; a terminal row changes only by blanking `recipient_email`. `notification_params_valid` bounds `params` to allowlisted scalar keys and refuses an invite token.
- `public.invite_mail_secret` holds the invite token sealed with the Data Protection ring (one row per membership, `evidgate_app` only). A trigger on `membership` deletes it when `status` leaves `pending` or `invite_token_hash` changes. A dump plus the key ring opens a row while it exists.
- `evidgate.invite_recipient_locale(uuid)` (security definer, current tenant and pending invite only, `evidgate_app`) and `evidgate.notification_retention(int)` (security definer, `evidgate_worker_sched` only, one `platform_sweep_audit` row per call): sealed tokens older than 24 h, open rows 24 h past their usefulness (`sending` → `dead_letter`/`outcome_unknown`, `pending` → `failed`/`expired_before_send`), addresses 30 days after a terminal state, notifications 90 days after creation.
- Both new tables cascade from their organisation or membership (deviation from the NO ACTION default, reason in the file).
- Locks: new tables; `CREATE TRIGGER` takes SHARE ROW EXCLUSIVE on `public.membership` until commit, `lock_timeout` 5 s. Numbering: `0166` follows `0165`; the migrator refuses a gap. Deploy: the migrator before the API and Worker of this change.

## Notes on email magic-link sign-in (`0167`)

- `0167` adds `organization.magic_link_enabled boolean not null default true` and two pre-tenant tables listed as `platform` in `contracts/rls-exceptions.txt`: `public.magic_link_challenge` (one-time challenge: user, token and browser HMACs, pepper version, lifetime at most 15 minutes, consumed stamp, failed attempts 0..5) and `public.magic_link_throttle` (one row per keyed address HMAC with its window start and clamped attempt count). Both use `ENABLE` + `FORCE` row level security with the owner-only `*_owner_backfill` policy, and every runtime role holds no table privilege; all access goes through the definers.
- Functions: `evidgate.magic_link_admitting_orgs(uuid, text)` is the shared admission rule (invoker rights, owner-only). `evidgate_resolve.magic_link_issue(...)` (EXECUTE: `evidgate_app`) throttles by address, resolves the user, evicts all but the newest two live challenges, inserts the challenge and appends one `auth.magic_link_requested` audit row per admitting organization in one call; it answers one row with outcome `issued`, `throttled`, `busy` (an audit chain stayed locked; nothing but the throttle count is kept), `ineligible` or `ambiguous`, and recipient/locale only when issued. `evidgate_resolve.magic_link_consume(bytea, bytea)` (EXECUTE: `evidgate_app`) consumes with one conditional update (one winner), counts a wrong browser up to five attempts without consuming, and answers `ok`, `wrong_browser`, `gone`, `no_membership` or `account_disabled` with one row `(outcome, user_id)`. `evidgate.magic_link_cleanup(integer)` (EXECUTE: `evidgate_worker_sched`) deletes challenges and throttle windows older than 24 hours by the database clock in bounded batches and returns the number of rows deleted, at most 10 000 per table.
- The throttle upsert holds the address row until commit, so parallel requests for one address serialize the limit and the keep-newest-three step; the definers bound their waits with `lock_timeout` 2 s. Out of scope of this file: the verify route's `auth.login` row (`provider = email`).
- Locks: one `not null` column add on `public."organization"` with a constant default (metadata only in PostgreSQL 18), two new tables and their indexes, `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0167` (sibling lanes land first). Rollback: roll the application back first, then drop the three functions, the helper, both tables and `organization.magic_link_enabled`; existing throttle windows are lost.

## Notes on run capture configuration (`0168`)

- `0168` adds `public.run.capture_config text` (the `config.v1` document the create answered with, at most 131072 bytes) and `public.producer_slot.capture_control boolean` (what the slot's capability declared; NULL until one arrives). `evidgate_app` inserts `capture_config` and has no UPDATE on it; it gets UPDATE on `capture_control`. Rows that already exist stay NULL, nothing is back-filled.
- `producer_slot_capture_guard` (BEFORE UPDATE OF `capture_control`) refuses to change a `false`, or to clear a `true`: `producer_slot_capture_control_reverted`, SQLSTATE `23514`.
- Locks: ACCESS EXCLUSIVE on `public.run` and `public.producer_slot` for the transaction; adding the size CHECK scans `run` once; `lock_timeout` 5 s. Numbering: `0168` follows `0167`; the migrator refuses a gap. Deploy: the migrator before the API of this change. Rollback: deploy the previous API; both columns, the trigger and the grant may stay.

## Notes on the console switch sign-in age (`0169`)

- `0169` replaces `evidgate.healing_switch_set_system_operator` so that a sign-in older than 15 minutes answers `sign_in_required` and writes nothing, and adds `evidgate.operator_signed_in_recently` (EXECUTE: `evidgate_operator_auth` only), which the API asks before a new secret is sent to an outside check. `healing_switch_set_system` and its `psql` path are unchanged.
- Locks: none on tables; `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0169`. Deploy: the migrator before the API of this change. Rollback: roll the API back first (it calls the new function on a secret write), then restore the `0164` function and drop `operator_signed_in_recently`.

## Notes on mail suppression, preferences and the invite-mail cap (`0170`)

- `public.email_suppression` (`platform` in `contracts/rls-exceptions.txt`) holds an HMAC of each address mail stops for, the reason, the provider event id and a hash of the event body. No runtime role has a table privilege: `evidgate_resolve.email_is_suppressed(bytea)` and `evidgate_resolve.email_suppression_record(...)` (EXECUTE: `evidgate_app`) read and add; `evidgate.email_suppression_lift(bytea, uuid)` is for the database owner only and writes one `platform_operator_audit` row.
- `public.notification_preference` (tenant; only `quota_warning`) and `public.invite_mail_admission` (tenant; rows older than 24 h go on the organisation's next admission). `evidgate.invite_mail_admit(text)` (invoker rights, `evidgate_app`) admits at most 3 invite mails per address and 50 per organisation in 24 hours, under a two-key advisory lock.
- `public.notification` gains the terminal state `suppressed` (`pending|sending -> suppressed`); the guard, both CHECKs that list states, the blank-due index and `notification_retention` are redefined for it.
- Locks: ACCESS EXCLUSIVE on `public.notification` while two CHECKs are added and one index is rebuilt; `lock_timeout` 5 s. Numbering: `0170` follows `0169`; the migrator refuses a gap. Deploy: the migrator before the API and Worker of this change.

## Notes on the API token audit actor (`0171`)

- `0171` widens `audit_log_actor_type_check` to admit `api_token`, so a bearer request authenticated by a project API token can be recorded in `audit_log`.
- It adds `evidgate.api_token_creator_disabled(uuid)`: one boolean for a token id of the current organization (unknown or foreign = disabled), `security definer`, `search_path = ''`, EXECUTE for `evidgate_app` only. `evidgate_app` holds no privilege on `public."user"`.
- Locks: the check is dropped and re-added NOT VALID and not validated (the old, narrower check already proved every existing row), so there is no table scan; `lock_timeout` is 5 s. Numbering: `0171` follows `0170`; the migrator refuses a gap. Deploy: the migrator before the API of this change. Rollback: deploy the previous API; the function and the wider check may stay.

## Notes on manual runs (`0172`)

`manual_run`, `manual_run_case` and `manual_result` are tenant tables. The application role may insert the listed
columns and update only `manual_run.release_id`; pinned cases and results are append-only for every role. The only
state change is `open` to `closed`, and a closed run takes no update and no result. An owner erasure deletes
`manual_result`, then `manual_run_case`, then `manual_run`, before the authoring versions, cases, releases,
environment revisions, memberships and project they reference.

## Notes on reruns and stuck-run repair (`0173`)

- `0173` adds `public.run.source_evidence_revision_id` (the parent revision a `failed_subset` rerun was selected from), the guard `run_rerun_link_guard` (no writer changes `parent_run_id`, `rerun_scope` or that column after insert), the reason `subset_rerun`, the table `public.run_repair` (one `reconcile_retry` and one `stuck_alert` row per run) and `evidgate.stuck_runs` (EXECUTE: `evidgate_worker_sched` only).
- Locks: ACCESS EXCLUSIVE on `public.run` for the transaction, plus one scan per index and one of `public.evaluation` for the check; `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0173`. Deploy: the migrator before the API and Worker of this change. Rollback: roll the applications back; the older ones ignore the column, the table and the function, but must not have written runs that depend on them.

## Notes on the suite coverage reason (`0175`)

- `0175` replaces `evaluation_reasons_check` with the closed list of `0173` plus `suite_not_covered` (CASE shape of `0059`, one dimension, no NULL element), the reason a verdict names when a run's manifest does not cover every required member of the suite revision it pinned. No column is added: coverage is an in-memory input of the verdict and is not stored, and stored evaluations are never recomputed.
- No grant, index, policy or trigger changes: `evidgate_app` keeps table-level `SELECT` + `INSERT` on `evaluation`, and no UPDATE or DELETE path exists. The constraint is added `not valid` and then validated in its own statement (the form `0056` used): the old list already proved every existing row and the change only adds a member, so the scan cannot fail on history.
- Locks: ACCESS EXCLUSIVE on `evaluation` for the drop and the add, held through the validation scan to the end of the file (one transaction per script); `lock_timeout` 5 s. The table is insert-only and grows one row per evaluation. Numbering: `0175` follows `0174`; the migrator refuses a gap, so apply only on a tree that holds every number below `0175`. Deploy: the migrator before the evaluator of this change. Rollback: restore the `0173` reason list (valid only while no stored row holds `suite_not_covered`).

## Notes on the mail diagnostic (`0177`)

- `0177` adds `public.mail_diagnostic` (platform scope, one row per test send, no address and no provider text), its transition guard and the `evidgate.mail_diagnostic_request|view|read|finish` definers (`evidgate_operator_auth`: request and view; `evidgate_app`: read and finish; no runtime role holds a table privilege), and re-creates `evidgate.platform_setting_publish` so that a publish of the sign-in default or mail provider group needs a sign-in from the last 15 minutes with or without a secret.
- Locks: none on existing tables; `lock_timeout` 5 s. Numbering: `0177` follows `0176`; the migrator refuses a gap. Deploy: the migrator before the API and Worker of this change. Rollback: roll the applications back first, then drop the four functions, the guard and the table, and restore `evidgate.platform_setting_publish` from `0162`.

## Notes on plans and plan assignment (`0178`)

- `0178` adds `public.usage_plan_revision` (platform, immutable) and `public.usage_plan_assignment` (tenant, append-only), the five `evidgate.usage_plan_*` functions (EXECUTE: `evidgate_operator_auth` only), the support scope `billing:write`, and makes `quota_counter.quota_limit` nullable (null = no operator cap). The AI credit hold trigger takes the stricter of the account cap and the plan ceiling. No plan is seeded.
- Locks: ACCESS EXCLUSIVE for catalogue changes on `quota_counter` and `platform_operator_audit`, the latter also held for one CHECK scan, one foreign key validation and one index build over one row per operator act; `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0178`. Deploy: the migrator before the API and Worker of this change. Rollback: roll the applications back first, then as the file header lists.

## Notes on manual result files (`0179`)

- `0179` adds `artifact.manual_run_id` and `manual_run_case_id` (the second run-less owner, `screenshot`, `video` and `trace` only), `public.manual_result_artifact` (append-only, one result per file, at most ten per result), `manual_evidence_revision.canonical_version`, a case index on `manual_run_case`, and a metadata purge that keeps a row a result names. The new checks and the foreign key on `artifact` are `NOT VALID`: they bind every new row, and existing rows have both columns null.
- Locks: ACCESS EXCLUSIVE on `artifact` for two nullable columns, the constraint swap and the trigger, with no scan; `manual_result` and `manual_run_case` each build one index; `lock_timeout` 5 s. Numbering: `0179` follows `0178`; the migrator refuses a gap. Deploy: the migrator before the API and Worker of this change.

## Notes on manual evidence in the release decision (`0180`)

- `0180` adds `public.release_decision.manual_inputs` and `manual_inputs_hash` (both null for an automated aggregate, both set otherwise) and widens `release_decision_reasons_check` with the four manual reason codes. No grant, RLS or trigger change; stored rows are untouched.
- Locks: ACCESS EXCLUSIVE on `release_decision` while the columns and checks are added and validated; `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0180`. Deploy: the migrator before the API and Worker of this change. Rollback: roll the applications back first; the narrower reason list can only be restored while no row holds a manual code.

## Notes on support grant mail (`0181`)

- `0181` widens `notification_template_check` with `support_grant_requested` and `support_grant_expired` (added `NOT VALID`, then validated) and adds the `scopes` key to `notification_params_valid`. `evidgate.support_grant_file` is 0178's body plus one `public.outbox` row (`identity.support_grant.notify`, kind `requested`) for a newly filed grant only; a replay or a refusal writes none. `evidgate.tenant_admin_mail_recipients(integer)` (security definer, `evidgate_app` only, current tenant) lists the active holders of the built-in `tenant_admin` role, oldest membership first, with the address they were invited under, their account language (`en` when unset), the organization name and the total count.
- Locks: `notification` takes ACCESS EXCLUSIVE for the check swap with no scan, the validate takes SHARE UPDATE EXCLUSIVE; the function replacements take no table lock; `lock_timeout` 5 s. Numbering: `0181` follows `0180`; the migrator refuses a gap. Deploy: the migrator before the API and Worker of this change. Rollback: roll the applications back first, then as the file header lists.

## Notes on the organization directory and the usage read (`0182`)

- `0182` adds `evidgate.operator_organization_directory` and `evidgate.operator_grant_usage_org` (EXECUTE: `evidgate_operator` only), two `platform_operator_audit` columns (`page_limit`, `row_count`) with their check, the support scope `usage:read` (a request for it alone names no project; `support_grant_file` is re-created from 0181's body; `operator_grant_ok` and `operator_grant_read_projects` are re-created so it never counts as a generic read), column-level SELECT for `evidgate_operator` on `quota_counter` and `usage_plan_assignment`, and one `usage:read` row policy on each of those and `usage_rollup`.
- Locks: ACCESS EXCLUSIVE for catalogue changes on `platform_operator_audit` (also held for one CHECK scan over one row per operator act), `quota_counter`, `usage_plan_assignment` and `usage_rollup`; `lock_timeout` 5 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0182`. Deploy: the migrator before the API of this change. Rollback: roll the applications back first, then as the file header lists.

## Notes on the operator's support grant relinquish (`0184`)

- `0184` adds `evidgate.support_grant_relinquish(bytea[], uuid, text, text)` (EXECUTE: `evidgate_operator_auth` only): the session's own grant ends under a row lock, writing one `support_grant.revoke` audit row and one `support_access` `revoked` event, no mail and no outbox row; an ended or expired grant returns its state and writes nothing. `evidgate.support_read_record` is re-created from `0158` with the same signature, owner and grantee, adding `period` to the audit metadata of a `usage_summary` read.
- Locks: `create or replace` takes no table lock; the grant row is locked `FOR NO KEY UPDATE` before the audit chain's advisory lock, because `FOR UPDATE` conflicts with the key lock a plan assignment's foreign key takes while it holds that advisory lock, with `lock_timeout` 2 s. Numbering: the migrator refuses a gap, so apply only on a tree that holds every number below `0184`. Deploy: the migrator before the API of this change. Rollback: roll the applications back first, then as the file header lists.

## Notes on the parse claim indexes (`0188`)

- `0188` adds two partial indexes on `public.task` for `queue = 'parse'` rows only: `task_parse_waiting_idx` and `task_parse_served_idx`. No column, grant or policy changes, so the running version is unaffected (expand only).
- Locks: `create index` (not `CONCURRENTLY`, DbUp runs it in a transaction) takes SHARE on `public.task` and blocks writes while each index scans the table once; `lock_timeout` 5 s.

## Notes on agent pools (`0193`)

- `0193` creates `public.agent_pool` (FORCE RLS; app role: select, column-limited insert and update, no delete) with `evidgate.agent_pool_guard()`, and clears `reserved` on `agent_pool:read` and `agent_pool:write`. A new table, so the running version is unaffected (expand only).
- Locks: the foreign key takes SHARE ROW EXCLUSIVE on `public.organization` until commit; `lock_timeout` 5 s. Numbering: apply only on a tree that holds every number below `0193`. Deploy: the migrator before the API of this change. Rollback: roll the API back first, then as the file header lists.

## Notes on agent identities (`0195`)

- `0195` creates `public.service_identity` and `public.agent_token_issue` (FORCE RLS) with `evidgate.service_identity_guard()` (revocation is final; org, pool and public key never change, for the owner too), the pre-tenant resolver `evidgate_resolve.resolve_service_identity(uuid)`, the purge `evidgate.purge_expired_agent_token_issue(integer)`, and clears `reserved` on `service_identity:read` and `service_identity:write`. New tables, so the running version is unaffected (expand only).
- Locks: the foreign keys take SHARE ROW EXCLUSIVE on `public.organization`, `public.agent_pool` and `public.membership` until commit; `lock_timeout` 5 s. Numbering: apply only on a tree that holds every number below `0195`. Deploy: the migrator before the API of this change. Rollback: roll the API back first, then as the file header lists.

## Notes on orchestration shard stop (`0197`)

- `0197` adds nullable `public.producer_slot.stopped_by` (only `shard_timeout` on a closed row, CHECK `producer_slot_stopped_by_check`), grants column-level UPDATE to `evidgate_app`, and widens the three closed check lists (`evidence_revision_missing_check`, `evaluation_missing_check`, `evaluation_reasons_check`) with `shard_timeout`. The `producer_slot_guard` trigger and function are re-created to freeze `stopped_by` after close alongside `closed_at` and the declared values. No row is backfilled; open rows keep null.
- Locks: ACCESS EXCLUSIVE on `producer_slot`, `evidence_revision` and `evaluation` while the column, checks and trigger are added/validated; `lock_timeout` 5 s. Numbering: `0197` follows `0196`; the migrator refuses a gap. Deploy: the migrator before the API. Rollback: roll the API back first, then as the file header lists.

## Notes on job leases (`0198`)

- `0198` creates `public.job` and `public.job_lease` (FORCE RLS; app role: select, column-limited insert and update, no delete) with `evidgate.job_guard()` and `evidgate.job_lease_guard()`, and clears `reserved` on `job:claim` and `job:execute`. New tables, so the running version is unaffected (expand only).
- Locks: the foreign keys take SHARE ROW EXCLUSIVE on `public.run`, `public.agent_pool` and `public.service_identity` until commit; `lock_timeout` 5 s. Numbering: apply only on a tree that holds every number below `0198`. Deploy: the migrator before the API of this change. Rollback: roll the API back first, then as the file header lists.

## Notes on incident context settle (`0199`)

- `0199` adds nullable `public.incident.context_settled_at` with CHECK `incident_context_settled_check` (set exactly when `context_state` is not `pending`), re-creates `public.incident_context_guard()` to allow one settle that links late files, adds the definer `evidgate.incident_context_settle_due` for the sweep role, and replaces the index `incident_project_fingerprint` with `incident_project_fingerprint_recent`, plus `incident_context_unsettled` and `incident_project_error_class`.
- Locks: ACCESS EXCLUSIVE on `incident` until commit, so reads and writes of it wait while the check scans the table once and the indexes build; `lock_timeout` 5 s bounds the wait for the lock, not the hold. No row is backfilled. Numbering: apply only on a tree that holds every number below `0199`. Deploy: the migrator before the Worker. Rollback: roll the Worker back first, then drop the definer, indexes, constraint and column and restore the guard of `0192`.

## Notes on agent ingest and the lease sweep (`0200`)

- `0200` rebuilds `event_run_producer_sequence_key` as a unique index on `(org_id, run_id, producer_id, sequence, (coalesce(case when job_id is not null then epoch end, 0)))`: events naming a job are unique per lease epoch, events without a job keep today's key. It adds `event_job_fk` (`event.(org_id, job_id)` → `job.(org_id, id)`) and `case_attempt_job_fk` (`case_attempt.(org_id, job_id)` → `job.(org_id, id)`), both `NOT VALID` so new rows are checked and old rows are not read; validate each only after the old-row query in `docs/runbooks/stuck-run.md` §4.5 answers none. It adds `job_lease_expiry_idx` (active leases by `expires_at`), `job_open_idx` (jobs in `queued`/`leased`/`running` by run) and the definer `evidgate.orgs_with_job_lease_work(p_limit)` (org ids only, `search_path = ''`, `evidgate_worker_sched` EXECUTE) that names the organizations with lease work for the sweep. No row is backfilled.
- Locks: `event` is held ACCESS EXCLUSIVE while the sequence key is dropped and rebuilt (writes and reads of events wait); `event`, `case_attempt` and `job` take SHARE ROW EXCLUSIVE for the foreign keys; `lock_timeout` 5 s. Deploy: the migrator before the API; the API and sweep that read `event.job_id` and call the definer need `0200` applied. Numbering: `0200` follows `0199`. Rollback: stop the sweep and roll the API back first, then drop `evidgate.orgs_with_job_lease_work`, the two indexes and the two foreign keys, and restore `event_run_producer_sequence_key` as a unique constraint on `(org_id, run_id, producer_id, sequence)` — which fails while two epochs of a job hold the same sequence.

## Notes on job ending (`0202`)

- `0202` adds nullable `public.job.finish_reason` (eight closed codes, only on a `finished` job, CHECK `job_finish_reason_check`) with a column UPDATE grant to `evidgate_app`, and widens `producer_slot_stopped_by_check` with `setup_error`. No row is backfilled.
- Locks: ACCESS EXCLUSIVE on `job` then `producer_slot` until commit; `lock_timeout` 5 s. Numbering: `0202` follows `0201`; the migrator refuses a gap. Deploy: the migrator before the API. Rollback: roll the API back first; narrowing the check fails while a slot holds `setup_error`.

## Notes on the missing-usage sweep (`0205`)

- `0205` adds `public.usage_sweep_cursor` (FORCE RLS; app role: select, insert, update; a trigger refuses a backward move) and the partial index `event_batch_org_accepted` on `public.event_batch (org_id, created_at, id) where accepted > 0`, re-creates `evidgate.usage_plan_results_usage` with the billing key writers really use (`batch:<id>:event`), and adds the definer `evidgate.gate_metric_script_org_ids` for the sweep role. No row is backfilled; a quota counter or plan assignment already computed with the old key is not rewritten.
- Locks: SHARE on `event_batch` while the index builds, so ingest inserts wait; `lock_timeout` 5 s bounds the wait for the lock, not the hold. Numbering: `0205` follows `0204`; the migrator refuses a gap. Deploy: the migrator before the Worker. Rollback: roll the Worker back first, then as the file header lists.

## Notes on the healing candidate (`0207`)

- `0207` creates `public.healing_candidate` (FORCE RLS; app role: select, insert and UPDATE of `state`, `version`, `updated_at`; a trigger allows only the listed state jumps, freezes the rest of the row and refuses delete), adds `public.incident.context_captured_at` (stamped by a trigger when the context is written; null for a context written earlier), adds the foreign keys `healing_llm_call_incident_fk` and `healing_llm_call_candidate_fk`, lets a `patch` artifact have no run, and re-creates `evidgate.purge_artifact_metadata` so it keeps an artifact a candidate names. No row is backfilled; the two ledger keys are validated, so a ledger row naming a missing incident or candidate fails the migration.
- Locks: SHARE on `incident` and `script_revision` while the unique indexes build, SHARE ROW EXCLUSIVE on the referenced tables for the new keys, and ACCESS EXCLUSIVE on `incident` and `artifact` for the new column and check, all until commit; `lock_timeout` 5 s bounds the wait for a lock, not the hold. Numbering: `0207` follows `0206`; the migrator refuses a gap. Deploy: the migrator before the API and the Worker. Rollback: roll the API and the Worker back first, then as the file header lists; restoring the run-scope check fails while a run-less `patch` row exists.

## Notes on the hosted worker claim (`0209`)

- `0209` creates `public.hosted_worker` and `public.hosted_worker_token_issue` (no `org_id`, FORCE RLS with an owner policy only, no runtime-role table grant), adds `public.job_lease.hosted_worker_id` and `claim_key` (a lease names a service identity or a hosted worker, exactly one, matching `job.executor`), adds the index `job_hosted_next_idx`, and adds the `evidgate_resolve` lookups and `evidgate` operator functions the header lists. No row is backfilled; existing agent leases satisfy the new checks.
- Locks: ACCESS EXCLUSIVE on `job_lease` (one scan of its rows for the checks) and `platform_operator_audit`, SHARE on `job` while the claim index builds, all until commit; `lock_timeout` 5 s bounds the wait for a lock, not the hold. Numbering: `0209` follows `0208`; the migrator refuses a gap. Deploy: the migrator before the API and the Worker. Rollback: keep hosted admission off and roll the API back; the previous build writes agent leases only, which the new checks accept.

## Notes on generated script files (`0211`)

- `0211` adds `public.artifact.generated_script_id` (foreign key to `generated_script`) and `script_step_nos`, the check `artifact_script_owner_check`, new versions of `artifact_run_scope_check` and `artifact_object_key_shape_check`, the index `artifact_generated_script_idx`, the trigger `artifact_script_file_guard_trg` (no file for a retired script, at most 20 live files per script) and the two columns in `artifact_evidence_guard_trg`. No row is backfilled.
- Locks: ACCESS EXCLUSIVE on `artifact` while the checks are validated and the index builds. Deploy: the migrator before the API. Rollback: roll the API back; the previous build writes no script file. See the migration header for removing the schema.

## Notes on consent by the only member and budget provisioning (`0214`)

- `0214` adds `healing_optin.mode` (`two_person` by default, or `sole_member`) with `healing_optin_mode_check`, replaces `healing_optin_approver_check` of `0142` (equal requester and approver are allowed for `sole_member` only, and then required) and `evidgate.healing_optin_transition()` so the mode of an active consent is frozen with the rest of its approval. The app role gains UPDATE of `mode`. The database cannot count members: the approve handler locks the organization row that member joins take and counts one active member in the same transaction.
- It also adds `evidgate.healing_llm_default_caps()` (5 USD and 5,000,000 tokens a day; no role may call it) and `evidgate.provision_healing_llm_budget(org, project)`, `SECURITY DEFINER` with an empty `search_path`, `PUBLIC` revoked and `EXECUTE` to `evidgate_app`. It refuses any organization but the current one, opens a project's first daily `healing_llm_budget` row only, and takes no cap from the caller. The daily roll of `0107` copies caps forward, so a lowered cap stays.
- Locks: `ACCESS EXCLUSIVE` on `healing_optin` until the migrator commits; `lock_timeout` is 5 s. Numbering: apply only on a tree that holds `0213`. Rollback: delete `sole_member` consents on the owner path, restore the approver check and the transition function of `0142`, drop the column and the two functions; budget rows already opened stay.
