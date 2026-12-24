# Orphan artifact runbook

Status: **10.7.1-T3.1 written (document half only); the T3.1 staging drill is NOT done, so AC4 is open.**

**Drill pending.** The second-person staging drill in **10.7.1-T3.1** and AC1/AC4 (`plans/features/10-operations/10.7.1-operable-by-a-second-person.md`) has not been performed. This desk check establishes no live provider lifecycle behaviour, database expiry contents or query plans, producer-credential availability, object presence or 404 cause, incident log availability, or staging execution result. Keep these checks pending until a non-author records the live evidence.

> **Sections updated for the shipped retention job and orphan sweeper (§2, §3, §8–§12, §14 rows 15/25/31).** The retention job (`06.4.2`) and the orphan sweeper (`06.4.3`) are now composed by the Worker host. The **10.7.1-T3.1** drill and AC4 are still open: nothing in the updated sections was run against a live bucket or staging.

Legend as in [`../../AGENTS.md`](../../AGENTS.md): ✅ verified with a link · ⚠️ unverified · `[INFERENCE]` · `[DECISION]` · `[OPEN]`. This document was desk-checked against wave `fd69e03b`; citations name symbols, migrations, routes or plan tasks rather than unstable source line numbers. The [evidence table](#14-evidence-table) in §14 maps the claims to those sources; ✅ denotes repository evidence, not a staging drill.

## 1. Scope, audience and rules

**Purpose.** Recognise an artifact whose row and whose stored bytes have diverged, decide what it is, and act only through a path this build supports. 00 §8.4 defines the artifact state machine and the rule this runbook enforces — "an object that exists without `ready` is never treated as evidence" (`plans/00-overview.md`) — and 10.7.1 names the retention-sweep/orphan-reconcile trigger and the `pending_upload` TTL check as the operational surface to document (`plans/features/10-operations/10.7.1-operable-by-a-second-person.md`).

**Audience.** A second on-call operator who did not write 06.1.2/06.2.3, holding a member session with `artifact:read` for triage and `project:write` only if a retention setting must move (`SetRetentionPolicy`). A member session can read here but cannot perform the one repair: a member's resolved tenant carries `ProjectId: null` (`TenantResolver`) and `complete` refuses an unprojected principal with 403 `project_required` (`ArtifactCompletionVerifier`), so §5 needs a project-bound `ci_producer` credential. Any session mutation — the retention `PUT` of §8, for example — additionally needs `X-XSRF-TOKEN` (`SessionXsrfMiddleware`; worked example at `docs/runbooks/kill-switch.md`).

**In scope.** The six states of `artifact.state` (`ArtifactState`, CHECK `migrations/0028_evidence_artifact.sql`): a row in `pending_upload`/`uploaded` that will never be completed, a `ready` row whose object cannot be proven present, a `scan_state = 'pending'` that no worker will decide (`migrations/0028_evidence_artifact.sql`), a `pending_delete` row that nothing deletes, and storage bytes with no row.

**Out of scope.** What a run's verdict should be (`docs/runbooks/stuck-run.md`), generic task triage and replay (`docs/runbooks/dead-letter.md`), breach handling for bytes that were served (`docs/runbooks/breach.md`), and the healing switch (`docs/runbooks/kill-switch.md`).

**Prerequisites.**

- A checkout of the release tag the incident is about; resolve the cited symbols and migration names in that tree.
- The org id, and the artifact id (`GET /v1/artifacts/{a}` — metadata read, `artifact:read`, `GetArtifactMetadata`). That route names no org, so a **member** request must send `X-Evidgate-Org` or it answers 422 `request_invalid` before any lookup (`TenantResolver`); a service token takes the org from its claim and needs no header.
- A database session operating as **`evidgate_app` for Q1–Q3 and Q5–Q7**. The raw-table Q4 instead needs a **separate `evidgate_worker` session**, authorised by `0104_platform_worker_role.sql`; its app INSERT-only grants supersede `0009_platform_outbox_dispatch.sql`. `evidgate_operator` reads zero artifact rows: `0028_evidence_artifact.sql` grants SELECT but supplies no operator policy on `public.artifact`. Do not use the worker role for artifact reads or silently substitute a more privileged role.
- Object-storage **metadata** access only if you must confirm one key by hand. Bucket/endpoint/region are in `EVIDGATE:Object` (`ObjectStorageOptions`). Do not GET artifact bytes or list the bucket: that bypasses the read-route sensitivity gate (`IssueArtifactDownloadUrl`). An authorised HEAD of the one exact derived key is the only incident-object storage call allowed. `scripts/env/bootstrap-bucket.sh <env> verify` is a separately approved **write**, not a metadata check: it PUTs a canary under `bootstrap-verify/`, reads it back, deletes it, and attempts cleanup on failure (`scripts/env/bootstrap-bucket.sh`; `infra/README.md` bootstrap verification).

**Rules.**

1. **Never UPDATE/DELETE an artifact row by hand.** `0028_evidence_artifact.sql` grants the app SELECT/INSERT and lifecycle-column UPDATE, not DELETE; `0066_evidence_masking_event.sql` adds sensitivity UPDATE and an invoker-rights scan guard applying even to owner writes. `0095_evidence_artifact_state_guard.sql` allows only pending_upload → uploaded/ready/rejected, uploaded → ready/rejected, ready → rejected/pending_delete, pending_delete → deleted, or same-state writes; other edges raise 23514. A hand write still bypasses application decisions and writes no application audit row.
2. **Never delete a stored object by hand.** No route deletes a final key. Object deletes happen only in background tasks: the staging delete of one artifact (`ArtifactStagingDeleteTask`), the retention job's delete of a `pending_delete` row's object (§8), and the orphan sweeper's delete of an aged unaccounted object (§10). Each is followed by a `HEAD` and recorded, with the row as the record or an audit row. A hand delete bypasses all of that and leaves the row and the audit trail disagreeing with the bucket.
3. **`complete` is the only repair that exists**, it is safe to call twice (a stored outcome answers unchanged — `ArtifactCompletionVerifier`; handler replay `CompleteArtifactUpload`), and it runs on a project-bound `ci_producer` credential, not on a member session (§5). The only other writers of a lifecycle state are background tasks (§3), not operator surfaces.
4. **Record what you did**: the artifact id, the `X-Request-Id` the response echoes (`RequestIdMiddleware`), and the audit filter you used in §11. A completion is audited; a stale row left alone is not.
5. **A row that is not `ready` is not evidence.** Never cite, screenshot or export its bytes as a result, whatever state you find it in — the download route itself refuses every non-`ready` row (`IssueArtifactDownloadUrl`).

## 2. What "orphan" means here, and what actually ships

00 §8.4 states the transitions and the one rule that governs every case here (`plans/00-overview.md`); 10.7.1 lists the retention-sweep/orphan-reconcile trigger as the runbook's subject (`plans/features/10-operations/10.7.1-operable-by-a-second-person.md`). The two jobs behind that trigger **ship** and are composed only by the Worker host (`AddEvidenceArtifactSweeps` in `WorkerHost`; the Api never registers them): the **artifact retention job** (06.4.2) and the **orphan sweeper** (06.4.3). Both start in dry run (`DRYRUN=true`), which writes nothing, until an operator enables deletion (§8, §10). "Orphan" here is the vocabulary of 00 §8.4: an object the bucket holds that no live row accounts for, or a row whose object the store no longer holds; the sweeper is the only code that looks at both sides (§10).

| Capability | Shipped? | Evidence |
|---|---|---|
| Artifact mint, presigned `PUT`, `complete` with HEAD + checksum + copy + re-HEAD | ✅ | `EvidenceEndpoints`; `ArtifactCompletionVerifier` |
| `artifact_secret_scan`, `artifact_staging_delete`, `artifact_parse`, `raw_report_parse` task types | ✅ | `EvidenceTaskTypes`; successful completion enqueues them through `CompleteArtifactUploadHandler` |
| One-day expiration configured for `pending/` staging bytes | ✅ repository rule; ⚠️ provider application/timing requires the drill | `infra/README.md` §Dev lifecycle stance; `bootstrap-bucket.sh` lifecycle verification |
| Retention policy stored per project | ✅ | `migrations/0062_evidence_retention_policy.sql`; `RetentionEndpoints`; exercised by the retention job |
| Artifact retention job (`pending_delete` → `deleted`, metadata purge) | ✅, dry run by default | `ArtifactRetentionTaskHandler`; `ArtifactDeletion`; `ArtifactSweepStore`; `0153_evidence_artifact_retention.sql`; `ArtifactSweeps.RetentionSchedule` |
| Orphan sweeper, bucket listing (`org/<org>/`, `pending/<org>/`) | ✅, dry run by default | `OrphanSweepTaskHandler`; `OrphanSweepPage`; `IObjectStorageListing`; `S3ObjectStorage.Listing.cs`; `ArtifactSweeps.OrphanSchedule` |
| Stale-upload rejection (`upload_expired`, 24 h) | ✅, sweeper part 0 | `ArtifactFailureCode.UploadExpired`; `ArtifactSweepSql.RejectStaleUploads`; audit `artifact.sweep_rejected` |
| `evidgate_retention_objects_deleted_total`, `evidgate_retention_failures_total{step}`, `evidgate_sweep_orphans_repaired_total{kind}` | ✅ emitted | `EvidgateTelemetry.Retention.cs`; `infra/metrics/catalogue.yaml` |
| `evidgate_sweep_orphans_open`, `evidgate_retention_pending_delete_backlog` (histograms) | ✅ emitted; two rules are data in `infra/metrics/alerts.yaml`, no evaluator and `routing: none`, so nothing pages | `EvidgateTelemetry.Retention.cs`; `infra/metrics/catalogue.yaml`; `infra/metrics/alerts.yaml` |

`RunArtifactSecretScan` moves a secret-rejected row to `pending_delete`; the retention job (§8) or the sweeper's part 0 takes it to `deleted`. `expires_at` is still set by no writer (`Artifact`), so the job falls back to `created_at` plus the project's `artifact_days`, or `DefaultArtifactDays` (14) when unset (`ArtifactSweepSql.Due`; `RetentionLimits`).

> **Not possible yet:** the **10.7.1-T3.1** staging drill and AC4. The jobs ship, but their live behaviour against a real bucket, the provider lifecycle, live query plans and alert deployment are unverified here. The two alert rules exist as data in `infra/metrics/alerts.yaml`; nothing in production evaluates the file and `routing: none`, so nothing pages anyone yet.

## 3. The lifecycle, and the four gaps it once had

`pending_upload` is the only mint state (`ArtifactState`). `complete` is the only writer of `ready` and writes `rejected` for a never-verified upload (`ArtifactCompletionVerifier`, `CompleteArtifactUploadHandler`). `artifact_parse` can also reject an artifact that is already `ready` through `Artifact.MarkRejected` (`ParseArtifactTask`). Secret scanning is the only shipped writer of decided `clean`/`flagged` scan verdicts (`RunArtifactSecretScan`); completion initialises the scan to `pending` through `Artifact.MarkReady`. Secret scanning is the only application-code caller moving `ready → pending_delete` (`Artifact.MarkPendingDelete`); the retention job marks due `ready` rows `pending_delete` in SQL (`ArtifactSweepSql.MarkDue`), and the sweeper rejects stale uploads as `upload_expired` (`ArtifactSweepSql.RejectStaleUploads`) and rows missing across two sweeps as `object_missing` (`ArtifactSweepSql.RejectMissing`).

| Gap | Status now | What you see |
|---|---|---|
| `uploaded` is never written | unchanged | a row that jumps `pending_upload → ready`, or stays `pending_upload` forever |
| `rejected` is terminal; reached from two directions | now also reached by the sweeper: `pending_upload`/`uploaded` older than 24 h (`upload_expired`), a `ready` row missing its object twice at least 45 min apart (`object_missing`) (`ArtifactSweepSql`; `OrphanSweepTaskHandler`) | `pending_upload` rows past 24 h are rejected on the next sweep with `DRYRUN=false`; rejected rows' metadata is purged after the project's metadata window, by the retention job, unless referenced or frozen (`0153_evidence_artifact_retention.sql`) |
| `ready` is not terminal | unchanged: secret scan and parse reject it; now the retention job also marks it `pending_delete` when due (§8), and the sweeper rejects a missing one | a `ready` row whose bytes stopped existing; deleted after two absences, or kept `ready` when the sweeper canary fails (§10) |
| `expires_at` is never populated by a shipped application writer | unchanged; no backfill | the retention job falls back to `created_at + 24 h × coalesce(project artifact_days, 14)` (`ArtifactSweepSql.Due`; `RetentionLimits`); actual database contents remain drill-pending — do not claim every row is NULL without querying |

## 4. Detection (all statements read-only)

Set the guard first, then one tenant at a time — the tenant GUC is `evidgate.org_id` (`0002_foundation_evidgate_schema.sql`), and `public.artifact` is FORCE RLS with a policy per org (`0028_evidence_artifact.sql`). Follow [`dead-letter.md` §3.1](dead-letter.md#31-roles-rls-grants-and-the-read-only-guard). Q1–Q3 and Q5–Q7 use `evidgate_app`; Q4 explicitly switches to a separate worker-role session under `0104_platform_worker_role.sql`.

```sql
-- role: evidgate_app, triage session; then per org:
begin transaction read only;
select set_config('evidgate.org_id', '<org uuid>', true);
set local statement_timeout = '30s';
```

Run Q1–Q3 inside this app-role transaction, then end it with `commit;` or `rollback;` before Q4. Q1 has project and trailing-90-day bounds; Q2/Q3 have project and older-than thresholds but no lower date bound. Q7 reads `audit_log`, not `artifact`, and is scoped by tenant, artifact id and date rather than project. Q5/Q6 are keyed lookups. LIMIT bounds returned rows, not necessarily rows visited: actual plans and runtimes remain drill-pending.

Q1 — rows that are not `ready`, newest first. Every row it returns is one that 00 §8.4's rule forbids treating as evidence (`plans/00-overview.md`), and it is the artifact-side read an operator needs before any action:

```sql
select a.id, a.project_id, a.run_id, a.kind, a.state, a.scan_state,
       a.failure_code, a.created_at, a.updated_at, a.version
  from public.artifact a
 where a.project_id = '<project uuid>'
   and a.created_at >= now() - interval '90 days'
   and a.state <> 'ready'
 order by a.created_at desc
 limit 100;
```

`state` and `scan_state` are closed lists in `0028_evidence_artifact.sql`. That migration defines `artifact_project_idx (org_id, project_id)`, `artifact_run_idx (org_id, run_id) where state <> 'deleted'`, and `artifact_expiry_idx (expires_at) where state = 'ready'`; `0113_artifact_ready_slot_index.sql` adds another ready-only index. Do not infer an org-wide heap scan from the state filter, or promise a short read without a live EXPLAIN. Keep the timeout and project/date bounds; widen the date window only for an older incident.

Q2 — older rows counted by current non-ready state. `pending_delete` is included and was previously `ready` under the shipped secret-rejection path (`Artifact.MarkPendingDelete`, `RunArtifactSecretScan`). `rejected` may also follow `ready` via `ParseArtifactTask`. These counts do not establish that every row never became evidence:

```sql
select a.state, count(*) as rows, min(a.created_at) as oldest
  from public.artifact a
 where a.project_id = '<project uuid>'
   and a.created_at < now() - interval '24 hours'
   and a.state in ('pending_upload', 'uploaded', 'rejected', 'pending_delete')
 group by a.state;
```

24 h is also the sweeper's stale-upload constant (`ArtifactSweeps.StaleUploadAfter`): with `DRYRUN=false` the sweeper rejects a `pending_upload`/`uploaded` row older than 24 h with `upload_expired` (§10), and the configured one-day `pending/` lifecycle expires the bytes; that lifecycle is not an artifact-expiry window (`infra/README.md`, lifecycle stance). Provider application/timing and the presence of any particular object remain drill-pending; age alone does not prove deletion.

Q3 — rows whose masking scan was never decided (`scan_state` default is `pending`, `migrations/0028_evidence_artifact.sql`):

```sql
select a.id, a.created_at, a.scan_state, a.sensitivity
  from public.artifact a
 where a.project_id = '<project uuid>'
   and a.state = 'ready' and a.scan_state = 'pending'
   and a.created_at < now() - interval '1 hour'
 order by a.created_at
 limit 100;
```

An hour is the triage threshold, not a shipped setting: a scan decided minutes ago is still normal, one still `pending` after an hour is the anomaly.

This is not cosmetic: `scan_state <> 'clean'` makes the effective sensitivity `sensitive` and gates the bytes (`ArtifactReadModel`).

Q4 — the background rows behind one artifact. **Finish the app transaction first. Open a separate session operating as `evidgate_worker` and repeat the read-only BEGIN/timeout guard above before this SELECT.** `0104_platform_worker_role.sql` grants worker SELECT on raw `public.outbox`/`public.task`; it revokes app SELECT on those tables. These raw tables have no RLS: retain the explicit org predicate. Completion's keys are `evidence:artifact:<id>:<type>` (`CompleteArtifactUploadHandler`); `outbox_org_idem_uq` is unique per org (`0006_platform_outbox.sql`). `OutboxDispatchSql` derives task key `'outbox:' || outbox.id`; the LEFT JOIN retains undispatched rows. Exact keys support indexed access, but the live plan remains drill-pending.

```sql
select o.id as outbox_id, o.task_type, o.created_at as enqueued_at, o.dispatched_at,
       t.id as task_id, t.queue, t.state, t.attempts, t.max_attempts, t.last_error, t.updated_at
  from public.outbox o
  left join public.task t on t.idempotency_key = 'outbox:' || o.id::text
 where o.org_id = '<org uuid>'
   and o.idempotency_key in (
         'evidence:artifact:<artifact uuid>:secret_scan',
         'evidence:artifact:<artifact uuid>:staging_delete',
         'evidence:artifact:<artifact uuid>:parse',
         'evidence:artifact:<artifact uuid>:raw_report_parse')
 order by o.created_at
 limit 10;
```

A newly successful verified completion writes scan + staging-delete rows; a `raw_report` with out-of-process parsing enabled also gets `parse`/`raw_report_parse` (`CompleteArtifactUploadHandler`). Rejected completions and stored-outcome replays enqueue none. App-role alternatives are `outbox_in_scope`, `task_in_scope`, and `outbox_task_in_scope`, granted by `0104_platform_worker_role.sql`; their reduced projections cannot reproduce every Q4 diagnostic column. App has no outbox DELETE. Task retention is different: `task.sweep` removes only `done`/`dead_letter` rows whose `created_at` is over 30 days old (`TaskSweepTaskHandler`, `EvidgateSweeps`), never queued/retry/active rows. End the worker transaction with COMMIT/ROLLBACK, then reconnect as `evidgate_app` and repeat the guard for Q5–Q7.

Read a `dead_letter` task id with [`dead-letter.md` §3.2 Q5](dead-letter.md#32-the-statements), respecting that runbook's worker-role raw-table access rule.

Q5 — the retention setting that governs the row (read by the retention job, §8):

```sql
select r.artifact_days, r.metadata_days, r.version, r.updated_at
  from public.retention_policy r
 where r.org_id = '<org uuid>'
   and r.project_id = '<project uuid>';
```

No row means the platform defaults are served, not stored (`migrations/0062_evidence_retention_policy.sql`): artifact 14 days, metadata 90 by default, both retunable by `EVIDGATE__RETENTION__*` (`RetentionLimits`). The retention job reads `artifact_days` for the expiry fallback and `metadata_days` for the metadata purge (`ArtifactSweepSql.Due`; `0153_evidence_artifact_retention.sql`).

Q6 — the stored `reject_on_secret` switch (`0028_evidence_artifact.sql`, `artifact_kind_policy`). Use this SQL for the switch. `GET /v1/projects/{p}/artifact-kind-policy` exists and requires `project:read`, but the `ArtifactKindPolicyEndpoints` GET response exposes capture switches and redaction rules, not `reject_on_secret`, `default_sensitivity` or `max_bytes`; it cannot replace this query.

```sql
select kp.kind, kp.capture_enabled, kp.reject_on_secret, kp.default_sensitivity, kp.max_bytes
  from public.artifact_kind_policy kp
 where kp.org_id = '<org uuid>' and kp.project_id = '<project uuid>'
 order by kp.kind;
```

Q7 — the audit rows that exist for this row (§11):

```sql
select al.id, al.created_at, al.action, al.actor_type, al.object_type, al.object_id
  from public.audit_log al
 where al.object_id = '<artifact uuid>'
   and al.object_type = 'artifact'
   and al.created_at >= now() - interval '90 days'
 order by al.created_at desc
 limit 200;
```

`audit_log_org_created_id_idx` is `(org_id, created_at desc, id desc)` (`0015_identity_audit_log.sql`). The date predicate can support selective access but does not prove a particular live plan. Widen only for an older incident and retain LIMIT. `action` is also filterable through `GET /v1/orgs/{o}/audit?action=…` with `audit:read` (`ListAudit`, `AuditEndpoints`).

## 5. Scenario A — a `pending_upload` row that will never be completed

**Detect.** Q1/Q2 with `state = 'pending_upload'` and `created_at` older than 24 h. This exceeds the configured one-day staging-expiration threshold (`infra/README.md`, lifecycle stance), but whether the provider applied the rule or collected this object's bytes remains drill-pending.

**Diagnose.** Read the row (`GET /v1/artifacts/{a}`) and Q4. A `secret_scan` outbox row proves a verified completion made the artifact ready at least once. Its absence alone does not distinguish an uncompleted artifact from a committed rejection, which enqueues no scan; inspect current state, completion failure code and `artifact.complete` audit together (`CompleteArtifactUploadHandler`). If the row is still `pending_upload`, it has no committed completion outcome under the shipped state transitions (`0095_evidence_artifact_state_guard.sql`). Nothing writes an expired marker, and `ArtifactCompletionVerifier` has no expiry branch. Neither completion class declares a dedicated log event, but that does not establish that incident logs are useless: general request failures may be logged by `EnvelopeExceptionMiddleware` (events 1201/1202). Available/retained incident logs remain drill-pending.

**Act.** A member session cannot perform this repair: `TenantResolver` gives it no project, and `ArtifactCompletionVerifier` returns 403 `project_required` before storage reads. The supported credential is a project-bound `ci_producer` token carrying `artifact:write` (`contracts/permissions.json`, `CiProducerTokens`). Use a project-scoped credential for the run; declared CI metadata cannot authorize this repair. **Drill pending:** establish that an unexpired credential for the original binding can actually be issued; a token from a different run/attempt is not a workaround.

**Confirm with the producer before completing.** `complete` promotes the staged object to the final key after re-verifying size and SHA-256, and the outcome is `ready` — still `scan_state = 'pending'`, so the bytes stay sensitive-gated for callers without `artifact:read_sensitive` until a scan decides (`ArtifactCompletionVerifier`; `ArtifactReadModel`). Completing an upload the producer is still writing, or intends to retry, commits a verdict nobody asked for.

The repair is therefore the producer re-running `complete` once with a fresh `Idempotency-Key` on its own credential:

```console
POST $API/v1/artifacts/$ARTIFACT/complete
Authorization: Bearer <ci_producer token for the artifact's project>
Idempotency-Key: <new key>
```

Rules that decide the outcome (`ArtifactCompletionVerifier`): only `pending_upload`/`uploaded` are completable; the staging key is derived; a missing staging object falls through to final-key verification. `object_missing` is a committed 200 rejection when final verification cannot find its object — either on that fallback or after a copy — and therefore does not prove staging was absent. Stored ready/rejected outcomes replay unchanged. A mismatched CI run binding gets the same 404 as an unknown id.

**Verify.** Read `failure_code` from `CompleteResponse` or Q1; `ArtifactMetadataView` does not include it (`EvidenceEndpoints`). `ready` means the final object was found and verified at completion time, not that it remains present now. `rejected` + `object_missing` means final-object verification failed, not necessarily that both keys were absent (`ArtifactCompletionVerifier`). A newly committed completion gains an `artifact.complete` audit row (§11); replaying its same idempotency key must return the identical body (`CompleteArtifactUploadHandler`).

**Rollback.** None exists and none is needed: `rejected` is terminal (`Artifact`), and `ready` is not reversible either — the operator surface has no transition back to `pending_upload`, and the row can only move on (`ready → pending_delete` from a secret rejection or a retention due, `ready → rejected` from a parse verdict or two absent sweeps, §3). Record it, do not try to reverse it; a producer that needs a new attempt mints a new artifact.

## 6. Scenario B — a `ready` row whose object you cannot prove present

**Detect.** A consumer reports storage 404 for a ready row's presigned GET. `ArtifactCompletionVerifier` replays stored ready outcomes without storage reads, and `IssueArtifactDownloadUrl` presigns without HEAD. Parse and scan handlers throw on absent reads, but retry/dead-letter alone does not establish object loss: child-spawn failures and lost scan write races also retry. Q4's `last_error` carries the exception type and first message line, masked and capped at 1000 characters (`TaskErrorText`, `0008_platform_task_queue.sql`). Missing-object indicators include “the artifact's stored object is not readable” (`ParseArtifactTask`), “the raw report's stored object is not readable” (`ParseRawReportTask`), “the reprocessed report's stored object is not readable” (`ReprocessReportTask`), and “the stored object of artifact … is absent” (`RunArtifactSecretScan`). They establish absence at that attempt, not current presence.

**Diagnose.** Q4 can show whether staging deletion ran; that handler deletes only `pending/<org>/<artifact>`, never the final key (`ArtifactStagingDeleteTask`). Storage-side loss or bucket/endpoint misconfiguration are [INFERENCE] hypotheses, not a conclusion from ready + 404. Confirm the intended configuration and exact key with an authorised metadata-only HEAD (§1); actual object presence and the 404 cause remain drill-pending.

**Act.** Do not re-complete to refresh an already-ready artifact: stored-outcome replay performs no storage reconciliation (`ArtifactCompletionVerifier`). Do not delete/rewrite its row. Hand off artifact id, exact key, timestamp, request id and intended storage configuration. `scripts/env/bootstrap-bucket.sh <env> verify` is a separately approved **write**, not metadata-only inspection: it PUTs, reads and deletes a canary (`bootstrap-bucket.sh`, `infra/README.md` bootstrap verification). Never GET/list artifact bytes or prefixes to bypass the sensitivity gate.

**What the sweeper does.** The orphan sweeper (§10) checks every `ready` row against storage: a row whose object a listing page does not list gets a `HEAD`; a first "absent" sets `object_absent_at`, and a sweep at least 45 minutes later that still finds it absent rejects the row with `object_missing` — provided the tenant's canary passed in that task. It cannot restore an object or make the row evidence again; a row it rejects is terminal `rejected`. A failed `HEAD` is never treated as absence.

**Verify / rollback.** This runbook changed no artifact row and no object. If the bootstrap `verify` canary ran, say so in the handoff: it wrote and deleted one object under `bootstrap-verify/`, which is why "nothing was changed" may not be claimed for that step. The loss is counted by the sweeper only once it is visible there (`evidgate_sweep_orphans_repaired_total{kind="object_missing"}`, and the rejection is audited as `artifact.sweep_rejected`). The backlog histogram `evidgate_sweep_orphans_open` and the two rules in `infra/metrics/alerts.yaml` ship as data only (`routing: none`, no production evaluator), so nothing pages anyone yet.

## 7. Scenario C — a `scan_state = 'pending'` that no worker will decide

**Detect.** Use Q3 and Q4's `secret_scan` row. A dead-letter row shows failed attempts, not their root cause; inspect `last_error`. Persistent queued work warrants checking handler registration, the actual routed queue, due time and worker polling/health (`TasksOptions`, `TaskQueueSql`). `dispatched_at is null` means this row has not been dispatched, not that the dispatcher never ran: bounded batches and SKIP LOCKED can leave rows behind (`OutboxDispatchSql`).

**Diagnose.** `RunArtifactSecretScan` logs skips at event **2450** with `absent`, `already_scanned`, `not_ready`, or the write-side race reason `left_scan_pending`; it logs a committed decision at **2451**. A decided replay writes nothing. Task type is `artifact_secret_scan`; `TasksOptions.QueueRoutes` can override its queue, otherwise `DispatchDefaultQueue` applies (default value `default`). Inspect the actual Q4 task queue rather than assuming its routing.

**Act.** Keep the row and escalate with task id and `last_error`; a dead-lettered scan has no usable operator replay today. The pending scan keeps bytes sensitive-gated for callers without `artifact:read_sensitive` (`ArtifactReadModel`). A later scan sets `clean` when it finds no secret hits. It moves ready to `pending_delete` with `secret_rejected` **only when both** `reject_on_secret` is true and at least one secret hit exists (`RunArtifactSecretScan`, `Artifact.MarkPendingDelete`).

> **Not possible yet:** Operator HTTP replay is refused by `StaffSessionOperatorGate` (the tenant-scoped class answers 401 without a staff session and 403 with one; 404 off the operator origin or when `EVIDGATE__OPERATOR__ORIGIN` is unset). The access path is **02.8.1-T2.1**, with the tenant-scoped operator grant still open in `plans/features/02-identity-tenancy/02.8.1-time-boxed-operator-access.md`; a replay route existing is not usable authorisation.

**Verify.** A completed scan decides `clean` or `flagged`; `0066_evidence_masking_event.sql` makes that verdict immutable and prohibits lowering sensitivity. Do not attempt a second decision or reset.

**Audit.** No audit row exists for a scan. Masking findings are events, not audit: `public.masking_event`, one row per artifact and class, `action` `flagged`/`rejected` (`migrations/0066_evidence_masking_event.sql`).

## 8. Scenario D — a `pending_delete` row, and the retention job

**What runs.** The Worker host composes the retention job (`AddEvidenceArtifactSweeps` in `WorkerHost`; the Api never does, because the job holds the right to delete objects). At 03:00 UTC the schedule `evidence-retention-scan` (`0 3 * * *`) fires task `evidence.retention_scan`, which enqueues one `evidence.retention` task per tenant that holds artifacts (`ArtifactTenantScan`, `evidgate.artifact_sweep_org_ids` in `0153_evidence_artifact_retention.sql`). One tenant task does, in order (`ArtifactRetentionTaskHandler`):

1. **Store check (live runs only).** Before marking or deleting anything, the job runs the shared storage canary (`ArtifactStoreCanary`): it `HEAD`s up to 5 of the tenant's newest then oldest `ready` objects. If, in either set, the first answer is a failed call or all are absent, the job changes nothing, logs the warning `Retention for org {Org} changed nothing: the store did not show its newest or oldest evidence. Check the bucket configuration`, counts `evidgate_retention_failures_total{step="canary"}`, records the pending-delete backlog (`evidgate_retention_pending_delete_backlog`) and returns without marking, deleting or enqueueing a continuation. A tenant with no `ready` row passes; dry run skips the canary.
2. **Mark.** A `ready` artifact of a run in `complete`, `incomplete` or `canceled` becomes `pending_delete` when `coalesce(expires_at, created_at + 24 h × coalesce(project artifact_days, DefaultArtifactDays))` is not after now. `DefaultArtifactDays` is 14 unless `EVIDGATE__RETENTION__DEFAULTARTIFACTDAYS` says otherwise (`RetentionLimits`). A row stays while an open `task_in_scope` row or an undispatched `outbox_in_scope` row names the artifact, an `authoring_intake` is `received`/`extracting`, or a `raw_report_reprocess` has no `raw_report` for its parser yet (`ArtifactSweepSql.Due`). A requirement input named by a stored generation is never due, so it is kept with no end until an erase (receiver task 06.4.4). No writer sets `expires_at`, and nothing backfills it, so the project window decides; a changed project policy counts from the next run.
3. **Delete.** Every `pending_delete` row of the tenant, including a `secret_rejected` one: delete the object with no transaction open, `HEAD` it and require the answer "absent" (`ObjectRemoval.Gone`), then move the row to `deleted` and write one `artifact.object_deleted` audit row (actor `system`/`system`) in the same transaction (`ArtifactDeletion`). A storage failure, a `HEAD` that still finds the object, or a failed verifying `HEAD` after the delete leaves the row `pending_delete`; the next run retries and ends with one audit row. After ten failed deletions in a row the job asks the store for the last key: if that `HEAD` also fails, the task fails and the queue retries it; if the store answers, the pass goes on to the other rows. After the pass, if the job attempted deletions and none was verified gone (`Gone`), the task throws so the queue retries and an operator sees it; a store that reads but refuses every delete (credentials, missing bucket) therefore fails the task rather than ending it as done. Watch the `Artifact deletion failed` warnings and `evidgate_retention_failures_total{step="delete"}`. `failure_code` is kept.
4. **Purge metadata.** Rows in `deleted`/`rejected` with no `attempt_id`, older than the project's `metadata_days` (default `DefaultMetadataDays`, 90), and named by no `raw_report`, `raw_report_reprocess` or `authoring_intake` are removed, their `masking_event` rows first, through `evidgate.purge_artifact_metadata` (sweep role only; the app role still has no `DELETE`). Rows a revision froze (`attempt_id`) or another record names stay and are only counted; they wait for **06.4.4**.

Work that does not fit the 200-second budget moves to a continuation task (`<type>:<org>:<cycle>:<part>` is its idempotency key, so a second fire inserts nothing). When a live tenant chain ends without enqueueing a continuation, or a live run fails, the job records `evidgate_retention_pending_delete_backlog` with the count of the tenant's `pending_delete` rows (capped at 10 000); it records nothing in dry run and not for an intermediate continuation part. The rules in `infra/metrics/alerts.yaml` are data only: no production evaluator reads the file and `routing: none`, so nothing pages anyone yet.

**Detect.** Q1/Q2 with `state = 'pending_delete'`, and the worker log line `Retention for org …: N marked, N objects deleted, N rows purged, N expired rows kept as referenced` (or the dry-run line below). A row that stays `pending_delete` across runs means the store refuses the delete or still holds the object: look for the warning `Artifact deletion failed` or `An object is still present after its delete`, and the counter `evidgate_retention_failures_total{step="delete"}`. The metric `evidgate_retention_objects_deleted_total` counts rows moved to `deleted`, and `evidgate_retention_pending_delete_backlog` records the remaining `pending_delete` count when a live chain ends or fails (dry run records none). `infra/metrics/alerts.yaml` holds the "two consecutive windows" rule for it as data only: no evaluator reads the file, `routing: none`, so nothing pages anyone yet.

**Dry run is the default.** `EVIDGATE__RETENTION__DRYRUN` is `true` until an operator sets it to `false` (`RetentionJobOptions`; `infra/config-matrix.json`). In a dry run the job writes no artifact row and deletes no object: it logs `Retention dry run for org …: N due, N pending deletion, N rows purgeable, N expired rows kept as referenced` (counts capped at 10 000, purgeable at one batch of 500). The owner functions still append their own `platform_sweep_audit` rows with `removed = 0`. Consequence: **until the flag is `false`, a secret-rejected artifact keeps its object and sits in `pending_delete`.** `EVIDGATE__RETENTION__ENABLED=false` stops the job before any database or storage call; the scan task then enqueues nothing.

**Enable deletion.** (1) Run a day or two in dry run and read the per-tenant lines: the "due" count must match what the project windows (Q5) predict. (2) Set `EVIDGATE__RETENTION__DRYRUN=false` on the Worker host and restart the worker (the options are read at start). (3) After 03:00 UTC read the `Retention for org …` lines, `evidgate_retention_objects_deleted_total`, `evidgate_retention_pending_delete_backlog` and Q7 with `action = 'artifact.object_deleted'`. To stop, set the flag back to `true` or `ENABLED` to `false`; rows already `deleted` do not come back. **Wrong-bucket risk:** retention now runs the same storage canary as the sweeper (§10) before marking, so a bucket that shows none of the tenant's newest or oldest ready objects stops the run. With fewer than 5 old ready rows the newest and oldest sets overlap, so a single new upload in a switched store can still pass the canary; confirm the bucket with §1's exact-key `HEAD` before the flag moves.

**Diagnose.** `GET /v1/artifacts/{a}/download-url` returns 409 for pending-delete/deleted regardless of sensitive-read permission (`IssueArtifactDownloadUrl`); metadata GET still returns 200 with `content_gated: true` (`GetArtifactMetadata`, `ArtifactReadModel`). The sweeper (§10) also re-drives a `pending_delete` row whose `updated_at` is more than an hour old, when its own dry run is off.

**Act.** Do not hand-delete bytes or hand-update rows: those are unsupported and unaudited; `evidgate_app` has no artifact DELETE grant (`0028_evidence_artifact.sql`). `PUT /v1/projects/{p}/retention` requires `project:write` and changes the window the next run uses (`SetRetentionPolicy`).

**Verify / rollback.** The job is its own recovery: re-running converges. A `deleted` row and its audit row are not reversible. A row purged from metadata is gone from `public.artifact`; its audit rows remain.

## 9. Scenario E — "the retention sweep failed"

**Detect.** The artifact retention job and the orphan sweeper are registered: `evidence-retention-scan` (`0 3 * * *`) and `evidence-orphan-sweep` (`17 * * * *`) on the `maintenance` queue (`ArtifactSweeps`, `AddEvidenceArtifactSweeps`). `WorkerHost` composes seventeen schedules in all: four common Tasks schedules (idempotency purge, authoring-change purge, task sweep, audit-chain verification — `TasksServiceCollectionExtensions`, `EvidgateSweeps`, `AuthoringChangeSweeps`, `AuditSweeps`) and thirteen module schedules: Identity's session cleanup and invite expiry (`IdentityModule`); Orchestrator's collection-deadline reconcile (`OrchestratorModule`); Usage's daily and period-close roll-ups (`UsageModule`); Healing's LLM-budget reset and AI-credit reserve reaper (`HealingModule`); Policy expiry (`PolicyModule`); the authoring tracker-sync sweep (`AddAuthoringTrackerJobs`); the script stability sweep `script-stability-sweep` (`0 * * * *`, `AddAuthoringScriptStabilitySweep`), which applies finished pinned runs to their generated scripts in batches of 500 pins, at most 20 batches per fire (a script that fails is retried by a later fire and does not stop the others); and Evidence's three: the retention job and orphan sweeper (`ArtifactSweeps`), plus the daily storage-usage roll-up `evidence-storage-usage-scan` (`0 2 * * *`, `StorageUsageSweeps`, `AddEvidenceStorageUsage`), which writes `public.storage_usage_daily` (migration `0159_evidence_storage_usage_daily.sql`). `task.sweep` deletes only done/dead-letter task rows older than 30 days by created_at (`TaskSweepTaskHandler`, `EvidgateSweeps`).

**Diagnose.** Tell the five situations apart:

- *Nothing is deleted and no `Retention for org …` line appears.* Either `EVIDGATE__RETENTION__ENABLED` is `false`, or the schedule did not fire (Q-style check: `public.task` rows of type `evidence.retention_scan` — see [`stuck-run.md`](stuck-run.md) for the schedule table), or the tenant has no artifact row.
- *The line `Retention dry run for org …` appears.* The job is in its default dry run (§8). Nothing is wrong; deletion has not been enabled.
- *`Retention for org …` appears, but a due row remains `ready`.* The row is held by an open task or undispatched outbox row, an in-flight authoring intake or a reprocess without a report (§8 step 2), or the run is not `complete`/`incomplete`/`canceled`. A project whose `artifact_days` (Q5) is longer than you expect also lands here.
- *The line `Retention for org … changed nothing` appears.* The live canary failed: the store did not show the tenant's newest or oldest `ready` objects (empty or wrong bucket, endpoint or credentials). The run changed nothing and counted `step="canary"`; fix the configuration (§1) rather than touching rows.
- *Tasks of type `evidence.retention` or `evidence.orphan_sweep` dead-letter.* Read `last_error` with [`dead-letter.md`](dead-letter.md) §3.2. A store that stopped answering during deletion (`object storage failed too many deletions in a row and does not answer`), or a retention pass that attempted deletions and the store confirmed none gone (`retention attempted deletions and the store confirmed none of them gone`, for example a store that answers `HEAD` but refuses every `DELETE`), lands here; a failed listing fails the sweeper task before it changes anything (§10). Both retry through the queue. Do not replay by hand.

**Act.** Fix the cause (store credentials, endpoint, lifecycle policy), not the rows. Evidence must not be destroyed by hand: the audit chain and the run's verdict reference the row, and the app role's grants exist to make this impossible (`migrations/0028_evidence_artifact.sql`). The metadata purge and the tenant scan reach `public.artifact` only through two owner functions, `evidgate.artifact_sweep_org_ids` and `evidgate.purge_artifact_metadata`, executable by `evidgate_worker_sched` alone; each call appends one `platform_sweep_audit` row (`artifact.sweep_tenants`, `artifact.metadata_purge`).

**Verify.** After the fix the next cycle (03:00 UTC for retention, minute 17 of the hour for the sweeper) logs its per-tenant line; `evidgate_retention_failures_total` stops growing.

## 10. Scenario F — objects with no row, and the orphan sweeper

**What runs.** Every hour at minute 17 the schedule `evidence-orphan-sweep` fires `evidence.orphan_sweep_scan`, which enqueues one `evidence.orphan_sweep` task per tenant that holds artifacts (`ArtifactTenantScan`, `OrphanSweepTaskHandler`). The listing seam is `IObjectStorageListing`, separate from `IObjectStorage` (`S3ObjectStorage.Listing.cs`): only the sweep resolves it, and a refused call or a missing bucket throws instead of answering an empty page. A tenant task does, in this order:

1. **Listing probe.** The first page of `org/<org>/` (or the cursor's prefix). If it throws, the task ends and nothing changes.
2. **Canary.** The shared storage canary (`ArtifactStoreCanary`, the same check the retention job runs before marking, §8 step 1) asks the store (`HEAD`) for the newest and then the oldest up to 5 `ready` objects of the tenant. If, in either set, the first answer is a failed call or all of them are absent, the task **changes nothing**, logs the warning `Sweep for org {Org} changed nothing: the store did not show its newest or oldest evidence. Check the bucket configuration` (`OrphanSweepTaskHandler`) and counts `evidgate_retention_failures_total{step="canary"}`. A tenant with no `ready` row passes. The canary runs in dry run too. **What the warning means:** the store does not show the tenant's newest or oldest evidence, which looks the same as a wrong bucket, a wrong endpoint or credentials for another account. It is a configuration alarm, not a repair: check §1's bucket/endpoint facts and an exact-key `HEAD`; do not clear it by touching rows. An org whose newest or oldest five ready objects are all really gone is reported this way and never swept, by design.
3. **Part 0 only.** Reject `pending_upload`/`uploaded` rows older than 24 h as `rejected` with `failure_code = upload_expired` (best-effort delete of the staging key), then finish `pending_delete` rows whose `updated_at` is more than an hour old (§8 step 3).
4. **Reconcile.** List `org/<org>/` and then `pending/<org>/`, 1000 keys per page, at most 10 pages per task and about 200 s; the cursor goes to a continuation task (`{cycle, part, staging, after}`). When a page stops early on the deadline or the ready-row cap, `RemoveOrphansAsync` and `CheckReadyRowsAsync` return the last key they examined, the cursor takes the smallest such stop key, and each page handles at least one item, so no ready row or orphan is passed over.
   - *Object with no row.* The key must parse as one the platform mints (`ArtifactKeyMinter.TryParse`, organization prefix equal to the tenant's; any other key is only counted and left alone). It is deleted when no row accounts for it — a `pending_upload`/`uploaded` row accounts for its object, a `ready` or `pending_delete` row only for its own `object_key`, a row rejected as `object_missing` for its own `object_key` (the bytes came back, so the sweeper keeps them while the row exists; the metadata purge removes an unfrozen, unreferenced row once `metadata_days` have passed since its `created_at`, and the next sweep then deletes the object, so recover it before that), any other `rejected` or a `deleted` row for none — and the store says it was last modified more than **48 hours** ago. The delete is followed by a `HEAD` that must find nothing. `artifact.swept_orphan` is audited when the delete was accepted and the `HEAD` answered absent (`ObjectRemoval.Gone`), and also when the delete was accepted but that verifying `HEAD` threw (`Unverified`, the object may remain and counts open); a refused delete or a `HEAD` that still finds the object is not audited and counts open.
   - *Row with no object.* A `ready` row whose key the page did not list is asked for with `HEAD`. The first "absent" sets `artifact.object_absent_at`; a sweep at least **45 minutes** later that finds it absent again rejects the row with `failure_code = object_missing` (audit `artifact.sweep_rejected`, reason `object_missing`). A failed `HEAD` is never read as absence; a later "present" clears the marker.

In each live task part, a `finally` around the walk records `evidgate_sweep_orphans_open` with the count of orphan objects this part found and did not confirm removed: the delete was refused or the call failed (`Refused`), the `HEAD` still found the object (`Present`), or the verifying `HEAD` failed after an accepted delete (`Unverified`). Dry run records nothing, and a failed canary ends the task before the walk.

The 24 h, 48 h, 45 min and 1 h values are code constants (`ArtifactSweeps`), not settings.

**Too many missing rows.** A task that finds more than 100 `ready` rows without an object rejects none of them, logs `... found N ready rows without an object and rejected none` and counts `step="canary"`. Treat it like a failed canary: check the bucket and endpoint. If the objects really are lost, the rows stay `ready` until someone decides otherwise.

**Restored or cloned database.** Set `EVIDGATE__SWEEP__ENABLED=false` and `EVIDGATE__RETENTION__ENABLED=false` (or both `DRYRUN` flags to `true`) **before** a worker starts on a restored or cloned database: it does not know about objects written since the copy and, pointed at the live bucket, would delete them as orphans.

**Dry run is the default.** `EVIDGATE__SWEEP__DRYRUN` is `true` until an operator sets `false` (`OrphanSweepOptions`; `infra/config-matrix.json`): the sweeper logs `Sweep dry run for org …: N stale uploads` and `Sweep for org … (dry run True): N orphan objects, N rows missing twice, N unrecognised keys left alone`, and changes no row and no object (no marker either); it records no `evidgate_sweep_orphans_open` measurement. `EVIDGATE__SWEEP__ENABLED=false` stops it before any storage call. **Enable deletion** the same way as §8: read the dry-run counts for a day (an orphan count near the bucket's size means a prefix or clock problem, not orphans), set `EVIDGATE__SWEEP__DRYRUN=false`, restart the worker, then read Q7 with `action in ('artifact.swept_orphan', 'artifact.sweep_rejected')`, `evidgate_sweep_orphans_open` and `evidgate_sweep_orphans_repaired_total{kind}` (`orphan_object`, `object_missing`, `upload_expired`). The rules in `infra/metrics/alerts.yaml` are data only: no production evaluator reads the file and `routing: none`, so nothing pages anyone yet.

**Diagnose.** Two leftovers remain by design: staging bytes from an uncompleted/rejected upload (the configured one-day lifecycle, `infra/README.md`, with provider collection still drill-pending, plus the sweeper once the object is 48 h old), and final bytes copied before a failed database commit (`ArtifactCompletionVerifier`) — a later completion can adopt them, and otherwise the sweeper deletes them after 48 h once the artifact row is not `ready`/`pending_delete`, nor rejected as `object_missing`, under that key.

**Act.** No manual cleanup. Never clean up a prefix by hand: a wrong prefix destroys evidence, and the sweeper's deletes are the audited path.

**Verify / rollback.** A deleted object is not restored. A row the sweeper rejected stays `rejected`; the producer mints a new artifact.

## 11. Audit, and what is not recorded

| Action you take | Audit row | Evidence |
|---|---|---|
| `POST /v1/artifacts/{a}/complete` (new committed ready/rejected outcome) | `artifact.complete`, object `artifact`/`<id>` | `CompleteArtifactUploadHandler` audited action; `docs/security/audit-taxonomy.md` |
| Mint / upload-url | `artifact.mint` | `CreateArtifactRecord`; `RequestArtifactUploadUrl`; `docs/security/audit-taxonomy.md` |
| `PUT /v1/projects/{p}/retention` | `project.retention.set` | `SetRetentionPolicy`; absent from `docs/security/audit-taxonomy.md` `[OPEN]` |
| Refused sensitive download | `artifact.download_denied`, metadata `outcome=sensitive_forbidden`, `run_id` | `IssueArtifactDownloadUrl`; absent from the taxonomy `[OPEN]` |
| Staging delete task | none — task row is the record | `ArtifactStagingDeleteTask` |
| Secret scan decision | none — masking events instead (§7) | `RunArtifactSecretScan`; `0066_evidence_masking_event.sql` |
| Retention job moves a row to `deleted` | `artifact.object_deleted`, actor `system`/`system`, object `artifact`/`<id>`, one row per moved artifact; written in the same transaction as the state change | `ArtifactDeletion.CommitDeletedAsync`; `ArtifactSweeps.ObjectDeletedAction`; `docs/security/audit-taxonomy.md` |
| Sweeper rejects a row (`upload_expired`, `object_missing`) | `artifact.sweep_rejected`, actor `system`/`system`, object `artifact`/`<id>`, metadata `reason=<failure code>`; written in the same transaction as the state change | `OrphanSweepTaskHandler.AuditRejectionsAsync`; `ArtifactSweeps.RejectedBySweepAction`; `docs/security/audit-taxonomy.md` |
| Sweeper deletes an orphan object | `artifact.swept_orphan`, actor `system`/`system`, object `artifact`/`<id>` (the id parsed from the key); written when the delete was accepted and the verifying `HEAD` answered absent (`Gone`), and also when the delete was accepted but that `HEAD` threw (`Unverified`, the object may remain); a refused delete or a `HEAD` that still finds the object writes no audit row | `OrphanSweepPage.AuditOrphansAsync`; `ArtifactSweeps.SweptOrphanAction`; `docs/security/audit-taxonomy.md` |
| Retention sweep tenant scan and metadata purge (sweep role) | `platform_sweep_audit` rows `artifact.sweep_tenants` and `artifact.metadata_purge`, actor `evidgate_worker_sched`, with `removed`, `batch_limit`, `budget_exhausted`; a dry-run purge records `removed = 0`. Not in the tenant `audit_log` | `migrations/0153_evidence_artifact_retention.sql` |

The backlog histograms (`evidgate_retention_pending_delete_backlog`, `evidgate_sweep_orphans_open`) are operational signals, not audit rows. The two rules in `infra/metrics/alerts.yaml` reading them are data only: no production evaluator reads the file and `routing: none`, so nothing pages anyone yet; the test suite's evaluator is the only reader.

Read the trail either through the API (`GET /v1/orgs/{o}/audit?action=artifact.complete`, `audit:read`) or Q7. The audit row is written by the pipeline for the committed command — `TenantTransactionBehaviour` commits the command's audit row with the tenant transaction and rolls both back on failure ("the pipeline writes no audit entry for a failing command and rolls the tenant transaction back", `IssueArtifactDownloadUrl` doc comment) — so a `complete` that returns 4xx writes none.

## 12. Known gaps (each with its receiver)

| Gap | Consequence for this runbook | Receiver |
|---|---|---|
| Both jobs start in dry run (`DRYRUN=true`); enabling deletion is an operator setting change | until `DRYRUN=false`, nothing is deleted, no upload is rejected and no orphan is removed; tombstoned rows stay `pending_delete` | owner decision recorded; enable per §8/§10 |
| Shared storage canary (`ArtifactStoreCanary`) is `HEAD` of the newest then oldest up to 5 ready objects and is required by both jobs for any change; with fewer than 5 old ready rows the sets overlap | a valid-but-wrong bucket is refused when none of either set is found; with few old ready rows one new upload in a switched store can still pass it and up to those rows are rejected `object_missing` | owner review recorded; confirm the bucket before enabling (§8) |
| Metadata purge keeps rows frozen into a revision (`attempt_id`) or named by `raw_report`/`raw_report_reprocess`/`authoring_intake`; it is only counted | raw-report text keeps such rows until the next feature handles them | **06.4.4** |
| Tenant-scoped operator routes refused (`StaffSessionOperatorGate`) | **Not possible yet:** HTTP replay of dead-lettered scan/staging-delete work | **02.8.1-T2.1** operator access path, with the open tenant-scoped grant dependency documented in `plans/features/02-identity-tenancy/02.8.1-time-boxed-operator-access.md` |
| No current-object-presence gauge. The counters `evidgate_retention_objects_deleted_total`, `evidgate_retention_failures_total{step}`, `evidgate_sweep_orphans_repaired_total{kind}`, `evidgate_raw_report_enqueued_total{issue}`, `evidgate_ingest_cap_exceeded_total{cap}` and `evidgate_artifact_failure_total{stage,reason}` ship with the histograms `evidgate_retention_pending_delete_backlog` and `evidgate_sweep_orphans_open`; object presence still needs a query. Queue signals are `task_dead_letter_total`, `task_deferred_total`, `task_dispatch_lag_seconds`, `outbox_undispatched` | deletions, rejections, orphan repairs, canary failures, backlog and open orphans are observable; current object presence needs a query | `EvidgateTelemetry`; `EvidgateTelemetry.Retention.cs`; `infra/metrics/catalogue.yaml`; `TaskQueueMetrics` |
| Alert rules are data only: `infra/metrics/alerts.yaml` holds two rules (retention backlog, open sweep orphans), no production evaluator reads the file and every rule has `routing: none`; `docs/security/alert-rules.md` specifies `AR-secret-scanner-flagged` but deploys nothing | the two rules and their thresholds are evaluated only by the test suite; nothing notifies anyone | **10.3.1-T5** (evaluator and routing); `infra/metrics/alerts.yaml` |
| Audit taxonomy lacks `artifact.download_denied` and `project.retention.set` | §11 cites code, not the taxonomy | taxonomy owner, `[OPEN]` |
| Staging drill not evidenced; live lifecycle, data/plans, credentials, storage diagnosis and log availability unverified | drill-pending note above applies; do not claim AC4 or live execution | **10.7.1-T3.1 drill half**, after required **06.4.2/06.4.3** capabilities |

> **Not possible yet:** The backlog and open-orphan histograms are emitted and `infra/metrics/alerts.yaml` holds two data-only rules (`routing: none`); no production evaluator or notification transport reads the file, so nothing pages anyone yet. No live signal or drill is claimed here.

## 13. Related runbooks

- [`dead-letter.md`](dead-letter.md) — classification, Q5 by task id, and the replay route that is denied today.
- [`stuck-run.md`](stuck-run.md) — the run-side half: what "stuck" means and when a run may be reconciled.
- [`telemetry.md`](telemetry.md) — resource attributes, sampling and the app-side redaction list, including what is not shipped.
- [`environments.md`](environments.md) — which host and bucket an operator is looking at.
- [`breach.md`](breach.md) — when bytes may have been served that should not have been.

## 14. Evidence table

| # | Claim | Cite |
|---|---|---|
| 1 | Six artifact states, CHECK, and pending_upload mint default | `0028_evidence_artifact.sql`; `ArtifactState` |
| 2 | scan_state closed list and pending default | `0028_evidence_artifact.sql` |
| 3 | Nullable expires_at exists; no shipped writer populates it; live contents remain drill-pending | `0028_evidence_artifact.sql`; `Artifact` copy/constructor |
| 4 | public.artifact FORCE RLS, org policy, no operator policy | `0028_evidence_artifact.sql` |
| 5 | App artifact SELECT/INSERT, column-scoped UPDATE plus sensitivity, no DELETE | `0028_evidence_artifact.sql`; `0066_evidence_masking_event.sql` |
| 6 | Tenant GUC helper reads evidgate.org_id | `0002_foundation_evidgate_schema.sql`, `evidgate.current_org_id` |
| 7 | Upload-url POST, complete POST, metadata GET, download-url GET | `EvidenceEndpoints`; `contracts/openapi.yaml` artifact routes |
| 8 | Complete requires artifact:write and is audited | `CompleteArtifactUploadHandler` attributes |
| 8a | Member tenant has no project; completion refuses project_required; CI producer carries project and artifact:write | `TenantResolver`; `ArtifactCompletionVerifier`; `CiProducerTokens`; `contracts/permissions.json` |
| 8b | Cookie-authenticated mutation needs X-XSRF-TOKEN | `SessionXsrfMiddleware` |
| 8c | Complete response has failure_code; metadata response does not | `EvidenceEndpoints.CompleteResponse`; `EvidenceEndpoints.ArtifactMetadataView` |
| 9 | Only pending_upload/uploaded are completable; no expiry branch | `ArtifactCompletionVerifier` |
| 10 | Stored outcome replay and project-deleting guard | `ArtifactCompletionVerifier` |
| 11 | Staging HEAD/checksum/copy/final HEAD; object_missing does not prove staging absent | `ArtifactCompletionVerifier` |
| 12 | Service-principal CI-run binding | `ArtifactCompletionVerifier`; `CiProducerTokens` |
| 13 | Successful verified completion enqueues scan/staging delete and conditional raw-report parses; rejected/replayed outcomes enqueue none | `CompleteArtifactUploadHandler` |
| 13a | Completion writes MarkReady or MarkRejected; MarkReady initialises scan pending | `CompleteArtifactUploadHandler`; `Artifact.MarkReady` |
| 13b | Parse can reject a ready row | `ParseArtifactTask`; `Artifact.MarkRejected` |
| 13c | Secret scan is the only shipped pending-delete caller; it requires ready | `RunArtifactSecretScan`; `Artifact.MarkPendingDelete` |
| 13d | Completion outbox keys; dispatcher task key outbox:<outbox id>; worker read grant, not app raw SELECT | `CompleteArtifactUploadHandler`; `OutboxDispatchSql`; `0006_platform_outbox.sql`; `0104_platform_worker_role.sql` |
| 14 | Four completion task types | `EvidenceTaskTypes` |
| 15 | Seventeen schedules: four common plus thirteen module schedules, including `evidence-retention-scan` (`0 3 * * *`), `evidence-orphan-sweep` (`17 * * * *`) and `evidence-storage-usage-scan` (`0 2 * * *`); task sweep retains terminal tasks 30 days by created_at | `TasksServiceCollectionExtensions`; `EvidgateSweeps`; `TaskSweepTaskHandler`; `IdentityModule`; `OrchestratorModule`; `UsageModule`; `HealingModule`; `PolicyModule`; `AddAuthoringTrackerJobs`; `ArtifactSweepServiceCollectionExtensions`; `AddEvidenceStorageUsage`; `StorageUsageSweeps`; `AddAuthoringScriptStabilitySweep`; `WorkerHost` |
| 16 | Four scan skip reasons, no-op decided replay, events 2450/2451 and configurable queue routing | `RunArtifactSecretScan`; `TasksOptions.QueueRoutes`; `TasksOptions.DispatchDefaultQueue` |
| 17 | Decided scan cannot change; sensitivity cannot be lowered | `0066_evidence_masking_event.sql` |
| 18 | Masking events are unique per artifact/pattern and have flagged/rejected actions | `0066_evidence_masking_event.sql` |
| 19 | Nonclean scan implies sensitive content | `ArtifactReadModel` |
| 20 | Download returns 409 for pending-delete/deleted; metadata GET remains 200/content_gated | `IssueArtifactDownloadUrl`; `GetArtifactMetadata`; `contracts/openapi.yaml` artifact metadata/download routes |
| 21 | Retention row optional, keyed by org/project; app cannot DELETE | `0062_evidence_retention_policy.sql` |
| 22 | Retention route permissions, defaults and config section | `RetentionEndpoints`; `SetRetentionPolicy`; `RetentionLimits` |
| 23 | Stored kind policy has reject_on_secret; GET response does not expose it | `0028_evidence_artifact.sql`; `ArtifactKindPolicyEndpoints` |
| 24 | Object storage config section, endpoint/region/bucket | `ObjectStorageOptions` |
| 25 | `IObjectStorage` has single-object operations; listing is the separate `IObjectStorageListing` seam only the sweeper resolves | `IObjectStorage`; `IObjectStorageListing`; `S3ObjectStorage.Listing.cs`; `ObjectStorageServiceCollectionExtensions` |
| 26 | Configured one-day pending lifecycle; verify writes a canary; provider behaviour remains drill-pending | `infra/README.md` lifecycle/bootstrap sections; `scripts/env/bootstrap-bucket.sh` |
| 27 | Task columns, state list, key uniqueness and error-size limit | `0008_platform_task_queue.sql` |
| 28 | Dead-letter events 2306/2320, lease-expiry event 2350 | `TaskConsumer`; `LoggingTaskAlertSink`; `TaskClaimer` |
| 29 | Operator HTTP replay stays refused (tenant-scoped class) | `StaffSessionOperatorGate`; `OperatorEndpoints`; receiver `02.8.1-T2.1` in the operator-access plan |
| 30 | Queue counters/gauges and their tags | `TaskQueueMetrics`; `TaskAlertNotifier`; `TaskConsumer`; `OutboxDispatcher`; `infra/metrics/catalogue.yaml` |
| 31 | Artifact failure counter exists; the retention and sweeper counters `evidgate_retention_objects_deleted_total`, `evidgate_retention_failures_total{step}`, `evidgate_sweep_orphans_repaired_total{kind}` and the histograms `evidgate_retention_pending_delete_backlog`, `evidgate_sweep_orphans_open` are emitted; no current-object-presence gauge exists; `infra/metrics/alerts.yaml` defines two data-only alert rules with `routing: none`, no evaluator or notification transport; secret-scanner alert is only specified | `EvidgateTelemetry`; `EvidgateTelemetry.Retention.cs`; `infra/metrics/catalogue.yaml`; `infra/metrics/alerts.yaml`; `docs/security/alert-rules.md` |
| 32 | Artifact state rule: objects without ready are not evidence | `plans/00-overview.md` §8.4; `10.7.1-T3.1` |
| 33 | Sweeper shipped: states, grace constants, tasks, metrics, shared canary (`ArtifactStoreCanary`), bounded stop-key cursor and open-orphan histogram | `plans/features/06-evidence-artifacts/06.4.3-orphan-sweeper.md`, `06.4.3-T1.1–T1.4`; `OrphanSweepTaskHandler`; `OrphanSweepPage`; `ArtifactStoreCanary`; `ArtifactSweeps` |
| 34 | Orphan/backlog metrics and alert rules ship as data: histograms emitted by retention and sweeper, two rules in `infra/metrics/alerts.yaml` with `routing: none`, no production evaluator or transport | `EvidgateTelemetry.Retention.cs`; `infra/metrics/alerts.yaml`; `plans/features/06-evidence-artifacts/06.4.5-deletion-verification.md` |
| 35 | Taxonomy documents artifact.mint/complete but omits retention.set/download_denied | `docs/security/audit-taxonomy.md`; `SetRetentionPolicy`; `IssueArtifactDownloadUrl` |
| 36 | Document half only; second-person live drill remains open | `plans/features/10-operations/10.7.1-operable-by-a-second-person.md`, `10.7.1-T3.1`, AC1/AC4 |
| 37 | Retention job: 03:00 schedule → per-tenant task → shared canary before marking (failure changes nothing, counts `step=canary`, records backlog), mark due `pending_delete`, delete + `HEAD` absent (`ObjectRemoval.Gone`) + `deleted`, metadata purge; 10 consecutive failures throw; task throws when it attempted deletions and none was verified gone; continuation cursor; `evidgate_retention_pending_delete_backlog` recorded when a live chain ends or fails | `ArtifactSweeps`; `ArtifactRetentionTaskHandler`; `ArtifactDeletion`; `ArtifactStoreCanary`; `ArtifactSweepSql`; `ArtifactSweepStore`; `ArtifactTenantScan`; `EvidgateTelemetry.Retention.cs` |
| 38 | Sweeper: hourly schedule → listing probe, shared canary (5 newest ready `HEAD`; failure/all absent stops the task and counts `step=canary`), part 0 stale uploads 24 h and stuck deletions 1 h, orphan delete after 48 h with audit on `Gone` or `Unverified`, missing after 45 min and two sightings, stop-key cursor, `evidgate_sweep_orphans_open` per live task part; constants not settings | `ArtifactSweeps`; `OrphanSweepTaskHandler`; `OrphanSweepPage`; `ArtifactStoreCanary`; `ArtifactKeyMinter.TryParse`; `ArtifactSweepSql`; `EvidgateTelemetry.Retention.cs` |
| 39 | Settings `EVIDGATE__RETENTION__*` / `EVIDGATE__SWEEP__*` (`ENABLED`, `DRYRUN`) all default true; dry run changes no row and no object; Worker-only composition | `ArtifactSweepSettings.cs`; `AddEvidenceArtifactSweeps`; `WorkerHost`; `infra/config-matrix.json` |
| 40 | Migration `0153`: `artifact.object_absent_at`, five partial indexes on `artifact` and one on `task` (`task_open_org_idx`), definer functions `artifact_sweep_org_ids`/`purge_artifact_metadata` granted to `evidgate_worker_sched` only, `platform_sweep_audit` rows, `lock_timeout` 5 s | `migrations/0153_evidence_artifact_retention.sql` |
| 41 | Migration `0159`: `public.storage_usage_daily` keyed by `(org_id, project_id, day)` with `unique (org_id, id)`, `FORCE RLS`, app SELECT+INSERT only, `artifact_project_state_idx (org_id, project_id, state, updated_at)`; written by the daily storage-usage roll-up | `migrations/0159_evidence_storage_usage_daily.sql`; `StorageUsageStore` |

Desk check: 2026-11-21, wave fd69e03b; §2, §3, §6, §8–§12 and §14 rows 15/25/31/33/37–41 revised 2026-12-23 against the retention job, orphan sweeper and storage-usage roll-up code on the `feature/storage-usage-s736` worktree (no live run). Not checkable without a live environment: staging drill; provider lifecycle; live expiry data and query plans; original-bound producer credentials; object presence and 404 cause; available incident logs.
