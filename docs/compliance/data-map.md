# Data map: every store of personal data

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. Not a statement of compliance. |
| Owner | [[COMPANY_NAME]] (not yet registered, see legal-register.md §1) |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | First draft for counsel (11.8.1 T3.1, AC4). Written from the code on branch `docs/legal-drafts-s836`. | not reviewed |

Marks: ⚠️ unverified or secondary source. `[INFERENCE]` our own reading. `[OPEN]` undecided, has a receiver. `[COUNSEL Qn]` question in counsel-pack.vi.md.

## 1. Method and the two machine inputs

This map is the record of processing for Evidgate. It lists every place personal data can rest. Each row has a purpose, the personal-data fields, the retention window, a residency flag and the owning sub-processor.

The map must stay honest as two inputs change. It does not copy them. A divergence is an `[OPEN]` in the row, never a silent mismatch.

| Machine input | Path | What this map takes from it |
|---|---|---|
| Retention table (06.4.1) | `plans/features/06-evidence-artifacts/06.4.1-retention-policy.md`, code `src/Modules/Evidgate.Modules.Evidence/Application/Retention/RetentionLimits.cs` | Artifact and metadata windows: default 14 and 90 days, project may set 1-90 and 30-90 days. |
| Backup topology (10.8.1) | `plans/features/10-operations/10.8.1-decision-memo-no-vendor-chosen.md`, `infra/prod/environment.json` | Backup copies, their place and their window. Today: not decided. |

How the tables were read: every `create table` in `migrations/` (209 numbered migrations) was scanned for columns that can hold a person's identity, contact data, network address, free text typed by a person or a credential. Table names below are real. A column not listed was judged not personal. [INFERENCE]

Roles ([INFERENCE], provisional, `DECISIONS.md` §7, Law 91/2025/QH15 Art. 2 definitions 7-9):

- Account data (rows D1-D8): [[COMPANY_NAME]] is the controller.
- Test evidence (rows E1-E12, A1-A4): the customer is the controller, [[COMPANY_NAME]] is the processor. `[COUNSEL Q3]`

State of the product, so no row is read as a promise:

- No production environment holds customer data. Provider, region and account are `[OPEN]` until decision O3 closes (`docs/runbooks/environments.md`, `DECISIONS.md` §8).
- The retention job and the orphan sweeper ship in dry-run mode, so they delete nothing until an operator switches it (`EVIDGATE__RETENTION__DRYRUN`, `EVIDGATE__SWEEP__DRYRUN`, `src/Modules/Evidgate.Modules.Evidence/Application/Deletion/ArtifactRetentionTask.cs`).
- Deletion on request, tenant erasure and the 30-day deletion that includes backups (OI-11-10) are not built.
- Hosted runs are not live.
- Self sign-up is not open: a person who signs in without an invitation or membership is refused (403 `no_membership`). A signed-in member can create further organisations (`POST /v1/orgs`). The first organisation comes from the development seed (`src/Evidgate.Migrator/DevSeed.cs`). No screen or table records a person's acceptance of terms.
- Owner direction of 2026-12-26: individuals will find the service through social media and sign up themselves. Account data then belongs to self-registered people, likely consumers. `[COUNSEL Q27]`
- Before any outside user, the product may be shown only with the owner's own projects and invented data.

## 2. Hosting and residency (applies to every row)

Owner direction of 2026-12-26: AWS, region Singapore (ap-southeast-1). No AWS region exists in Vietnam. `DECISIONS.md` §8 still lists O3 as open; recording the choice is `[OPEN]` (receiver: owner, before the first outside customer).

Evidgate, as SaaS that processes, stores and retrieves information, is **probably** a cloud computing service, so Decree 333/2026/ND-CP Arts. 16, 19 and 20 and Law 24/2023/QH15 Arts. 29.2 and 41 probably apply. `[INFERENCE]` Counsel confirms: applies: counsel `[COUNSEL Q30]`. Basis in legal-register.md §5.

Public offer planned first (owner, 2026-12-26): AI test cases, manual test runs and reports. Hosted runs come later.

**Data that will be collected once public sign-up opens** (not collected today, `[COUNSEL Q30]`): Vietnamese mobile number (or personal ID where there is none), login and logout time, login IP and source port, in a log kept at least 12 months.

Cautious working design, `[INFERENCE]`: production in Singapore plus a regular copy in Vietnam of the account data that Decree 333 Art. 19.1 lists. The copy is not built and not designed. `[COUNSEL Q16]`

Every row marked "abroad" below is treated as a cross-border flow under Law 91/2025/QH15 Art. 20.1 until counsel says otherwise. `[INFERENCE]` The transfer dossier process is in `transfer-dossier-process.md`.

### 2.1 Store classes at a glance

| Store class | Retention | Residency (planned) | Detail |
|---|---|---|---|
| Database (PostgreSQL) | Per row: from 24 h to "kept while the tenant exists"; audit log never purged | Singapore, abroad | §3 |
| Object storage | Artifacts 14 days by default; deletion job in dry run | Singapore, abroad | §4 |
| Backups | Not decided, not built | Singapore, abroad; Vietnam copy not built | §5 |
| Logs and traces | Logs 30 days, traces 7 days, metrics 90 days (planned, ADR 0012) | `[OPEN]` backend host | §6 |
| Providers | Per provider terms, not read ⚠️ | Abroad | §7 |

## 3. Database (PostgreSQL, managed, planned in Singapore)

Source: `migrations/`. Columns named are the ones that can hold personal data.

### 3.1 Account and identity data (controller: [[COMPANY_NAME]])

| ID | Tables (migration) | Purpose | Personal-data fields | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| D1 | `public."user"`, `public.user_identity` (`migrations/0041_identity_user.sql`) | Sign-in, who did what | `email`, `display_name`, `last_login_at`, `provider` (Google), `subject`, `email_at_provider` | Kept while the account exists. No deletion path built. | Erasure on request not built (11.9.2). Rows of refused sign-ins are kept with no limit `[OPEN]`: set a period or delete on refusal. Decree 333 Art. 19.1 e-mail copy in Vietnam `[COUNSEL Q16]`. | Singapore, abroad | AWS (planned) |
| D2 | `public.session` (`migrations/0041_identity_user.sql`, cleanup `migrations/0048_identity_session_routes.sql`) | Keep a person signed in; revoke | `ip` (inet), `user_agent`, `expires_at`, `revoked_at` | Deleted 30 days after expiry or revocation by `src/Modules/Evidgate.Modules.Identity/Sessions/SessionCleanupTask.cs` | Applies: counsel. Decree 333 Art. 16.6 asks for account, login and logout time, IP and source port, kept 12 months; Art. 20.1 asks at least 24 months from a request for the Art. 19.1 data. No source port or logout log is stored, and 30 days is shorter. `[OPEN]` receiver: owner, `[COUNSEL Q17, Q18, Q30]`. | Singapore, abroad | AWS (planned) |
| D3 | `public.membership` (`migrations/0011_identity_membership.sql`), `public.invite_mail_secret`, `public.magic_link_challenge`, `public.magic_link_throttle` (`migrations/0166_notification_email.sql`, `migrations/0167_identity_email_magic_link.sql`) | Invite and sign-in by e-mail link | `invited_email`, `invite_token_hash`, sealed invite token, `token_hmac`, `email_hmac` | Invite secrets and magic-link challenges swept after 24 h. The membership row stays while the account exists. | Same erasure gap as D1. | Singapore, abroad | AWS (planned) |
| D4 | `public.organization` (`migrations/0004_identity_organization.sql`), `public.project` | Tenant and project records. Created by the development seed (`src/Evidgate.Migrator/DevSeed.cs`) or by a signed-in member (`POST /v1/orgs`). | `name`, `slug`, `allowed_email_domains`. For an individual user the organisation name can be a person's name. | Kept while the tenant exists | Self sign-up not built. Tenant erasure not built. | Singapore, abroad | AWS (planned) |
| D5 | `public.api_token` (`migrations/0083_identity_api_token.sql`) | Machine access for CI | `name`, `prefix`, `token_hmac`, `created_by`. Only a keyed hash of the token is stored. | Until revoked or expired | No deletion job. | Singapore, abroad | AWS (planned) |
| D6 | `public.platform_operator`, `public.platform_operator_session`, `public.platform_operator_audit`, `public.support_grant` (`migrations/0154_operator_identity.sql`, `migrations/0115_identity_support_grant.sql`) | Staff access to the operator console; customer-approved support access | Operator `issuer` and `subject`, `actor`, free-text `reason`, session `token_hash` | Support grant capped at 72 h. Operator audit rows are not purged. | `[OPEN]` window for staff records. | Singapore, abroad | AWS (planned), Google (staff sign-in) |
| D7 | `public.notification`, `public.email_suppression`, `public.invite_mail_admission` (`migrations/0166_notification_email.sql`, `migrations/0170_notification_suppression_preference_invite_cap.sql`) | Send invite and system e-mail | `recipient_email`; suppression keeps `address_hash` only | `recipient_email` set to null 30 days after the last update of a finished message; row deleted 90 days after creation (function in `migrations/0166_notification_email.sql`) | Provider delivery logs are outside our control, see §7. | Singapore, abroad; mail provider abroad | AWS (planned), Resend |
| D8 | `public.rate_limit_window` (`migrations/0110_identity_rate_limit_windows.sql`), `public.login_state_replay` (`migrations/0100_identity_shared_keys.sql`) | Abuse limits, replay defence | Unsalted SHA-256 digest of the client address (pseudonymous, still linkable by brute force) `[INFERENCE]` | Expired rows swept | `[OPEN]` whether a digest of an IP counts as personal data `[COUNSEL Q6]` | Singapore, abroad | AWS (planned) |

### 3.2 Audit and security records (controller: [[COMPANY_NAME]]; customer for its tenant's rows)

| ID | Tables | Purpose | Personal-data fields | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| D9 | `public.audit_log` (`migrations/0015_identity_audit_log.sql`), rule `docs/security/audit-and-deletion-rule.md`, key list `src/BuildingBlocks/Persistence/Audit/AuditMetadata.cs` | Tamper-evident record of actions | `actor_type`, `actor_id` (a pseudonymous id, no e-mail, IP or name), `object_id`, `request_id`. Forbidden keys are refused in `metadata`. | Never purged. Append-only: no UPDATE or DELETE grant. | The 12-month audit window (OI-11-11) is not built. `[OPEN]` against Decree 333 Art. 20.3, 12-month system-log minimum. `[COUNSEL Q17]` | Singapore, abroad | AWS (planned) |
| D10 | `security_event` (`migrations/0053_security_security_event.sql`), `public.platform_sweep_audit` | Security signals | `actor`, `details`, `request_id` | `[OPEN]` no window set | `[OPEN]` receiver: owner. | Singapore, abroad | AWS (planned) |

### 3.3 Test evidence and orchestration (controller: customer; [[COMPANY_NAME]] processor)

The content of these rows is chosen by the customer's tests. The customer terms forbid production or real personal data in test environments (OI-11-21). The product cannot enforce that. A customer test can still put a person's data in a title, an error text, a screenshot or a trace. [INFERENCE]

| ID | Tables | Purpose | Personal-data fields (possible) | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| E1 | `public.artifact` (`migrations/0028_evidence_artifact.sql`), `public.artifact_kind_policy`, `public.masking_event` (`migrations/0066_evidence_masking_event.sql`) | Index of stored files; secret scan result | `object_key` (ids only). `masking_event` keeps only a pattern class and a count. | Per project: artifacts 14 days default, metadata 90 days (`public.retention_policy`, `migrations/0062_evidence_retention_policy.sql`). Job ships in dry run. | Job deletes nothing until switched on. `[OPEN]` | Singapore, abroad | AWS (planned) |
| E2 | `public.event`, `public.event_batch` (`migrations/0034_ingestion_event_and_batch.sql`), `public.raw_report` (`migrations/0078_evidence_raw_report.sql`), `public.run`, `public.case_attempt` | Test results and timing | `payload` (JSON from the customer's reporter), error messages, `ci_run_ref`, `test_commit` | Metadata window above | Same dry-run gap. | Singapore, abroad | AWS (planned) |
| E3 | `public.incident` (`migrations/0122_healing_incident.sql`) | A failed test case and its context | `error_text` | Metadata window above `[INFERENCE]` | `[OPEN]` confirm the job covers it. | Singapore, abroad | AWS (planned) |
| E4 | `public.test_report`, `public.test_report_share` (`migrations/0140_authoring_test_report.sql`) | Reports and share links | `payload`, `created_by`, share `token_hmac` | Share link capped at 90 days | `[OPEN]` report window. | Singapore, abroad | AWS (planned) |
| E5 | `public.manual_run`, `public.manual_result` (`migrations/0172_authoring_manual_run.sql`) | Manual test execution | free-text `note`, `executed_by` | `[OPEN]` | Free text typed by a person. | Singapore, abroad | AWS (planned) |
| E6 | `public.requirement`, `public.requirement_version`, `public.authoring_intake` (`migrations/0132_authoring_requirement.sql`, `migrations/0133_authoring_intake.sql`) | Requirements the user writes or uploads; the source for AI test cases | `body`, `input_text`, `extracted_text` (free text) | Discarded authoring changes purged at 180 days (`migrations/0067_authoring_authoring_change.sql`). Other rows `[OPEN]`. | May hold personal data in documents. | Singapore, abroad | AWS (planned) |
| E7 | `public.draft`, `public.generated_script` (`migrations/0117_catalog_draft.sql`, `migrations/0174_generated_script.sql`) | Drafted and generated test scripts | `content`, `author_membership_id` | `[OPEN]` | | Singapore, abroad | AWS (planned) |
| E8 | `public.idempotency_record` | Safe retry of API calls | `response_body` | Purged after 24 h (`src/BuildingBlocks/Persistence/Idempotency/IdempotencyStore.cs`) | None. | Singapore, abroad | AWS (planned) |
| E9 | `public.webhook_endpoint` (`migrations/0131_policy_webhooks.sql`), `public.platform_secret_version` | Customer webhooks | `url`, `secret_ciphertext` (sealed) | Soft delete (`deleted_at`). `[OPEN]` purge. | | Singapore, abroad | AWS (planned) |
| E10 | `public.tracker_connection`, `public.tracker_item`, `public.tracker_oauth_state` (`migrations/0139_tracker_connection.sql`) | File defects to the customer's tracker | `access_token_cipher`, `refresh_token_cipher` (sealed), item `url`, `title` | `public.tracker_consent_sweep` exists. `[OPEN]` item window. | | Singapore, abroad | AWS (planned) |
| E11 | `public.redaction_rule` (`migrations/0071_evidence_redaction_rule.sql`) | Customer rules for what the reporter strips | rule names only | Kept | None. | Singapore, abroad | AWS (planned) |
| E12 | `public.role_profile_use` | Role-profile runs | `run_note`, stored redacted only | `[OPEN]` | | Singapore, abroad | AWS (planned) |

The GitHub App store is gone: `migrations/0137_github_app_removal.sql` drops `public.github_installation`. D-NO-GITHUB (2026-11-27) means no customer repo connection and no GitHub login.

### 3.4 AI and healing records (controller: customer; [[COMPANY_NAME]] processor)

| ID | Tables | Purpose | Personal-data fields | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| H1 | `public.healing_optin`, `public.cross_border_transfer_evidence` (`migrations/0142_healing_optin.sql`, `migrations/0214_healing_optin_sole_member.sql`) | Two-person opt-in (the approver must differ from the requester, except in an organisation with exactly one active member, whose own approval is recorded as such, `[COUNSEL Q31]`); one append-only row per attempt sent to the AI provider | requester and approver ids, acknowledgement that only test data is sent | Append-only. Purge order for the owner erasure path is noted in the migration header. | `[OPEN]` window. | Singapore, abroad | AWS (planned) |
| H2 | `public.healing_llm_call`, `public.healing_redaction_report`, `public.healing_candidate`, `public.ai_transfer_intent` (`migrations/0054_healing_llm_call.sql`, `migrations/0136_healing_redaction_report.sql`, `migrations/0147_ai_spend_global.sql`) | Record each AI call, cost, redaction result | `request_hash`, model, tokens, cost, locators. `public.healing_llm_call` has no prompt-text column. | `[OPEN]` | | Singapore, abroad | AWS (planned) |

## 4. Object storage (S3 API, planned AWS Singapore)

Code: `src/BuildingBlocks/ObjectStorage/`. Region and endpoint are configuration and `[OPEN]` until O3. Presigned URLs expire after 900 s by default (`EVIDGATE__OBJECT__PRESIGNEXPIRYSECONDS`). The development stack uses SeaweedFS (`infra/compose.dev.yml`), not a cloud.

| ID | Prefix | Purpose | Personal-data fields (possible) | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| A1 | `pending/<org_id>/<artifact_id>` | Upload in progress | file content | Orphan sweeper (dry run). Runbook `docs/runbooks/orphan-artifact.md` | Dry run. | Singapore, abroad | AWS (planned) |
| A2 | `org/<org>/project/<project>/run/<run>/attempt/<execution_key>/<attempt_no>/<id>`, kinds trace, video, screenshot, raw_report, dom_snapshot, a11y_snapshot, patch, ui_hierarchy | Test evidence | Screens can show a person's name, e-mail or data. Traces are `sensitive` by default. | Project window, 14 days default, 1-90 days allowed | Dry run. Lifecycle and versioning provisioned per `infra/prod/environment.json`: a versioned copy may outlive the delete `[OPEN]`. | Singapore, abroad | AWS (planned) |
| A3 | Requirement documents and images (`requirement_document`, `requirement_image`, `contracts/evidence/artifact-kind-defaults.v1.json`) | Customer requirement files | file content | `[OPEN]` | | Singapore, abroad | AWS (planned) |
| A4 | Share and export files | Report download | as A2 | `[OPEN]` | | Singapore, abroad | AWS (planned) |

## 5. Backups

| ID | Copy | Purpose | Personal-data fields | Retention built today | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| B1 | Managed PostgreSQL point-in-time recovery (`infra/prod/environment.json`, 10.5.1) | Recover within RPO 15 min, RTO 4 h | the whole database | Not decided, not built, not drilled | `[OPEN]` window and place (10.8.1). OI-11-10 says deletion covers backups in 30 days. That cannot hold with a longer legal retention. `[COUNSEL Q17]` | If cross-region copy is enabled: a second foreign place `[OPEN]` | AWS (planned) |
| B2 | Object storage versions | Recover deleted files | as A2 | Per lifecycle `[OPEN]` | as B1 | as B1 | AWS (planned) |
| B3 | Vietnam copy of account data | Decree 333 Art. 19.1 | e-mail, account name, time of use, last login and logout IP, phone once collected | Not designed, not built | Applies: counsel. `[OPEN]` receiver: owner. `[COUNSEL Q16, Q30]` | Vietnam | `[OPEN]` a Vietnam host |

## 6. Logs, traces and metrics

Source: `docs/adr/0012-observability-backend-and-retention.md`, `docs/runbooks/telemetry.md`, `infra/observability/otel-collector.yaml`. The collector fails closed on redaction. The ADR sets ids and route templates only, operator-only access.

| ID | Signal | Purpose | Personal-data fields | Retention (ADR default, provisional) | Gap or `[OPEN]` | Residency | Sub-processor |
|---|---|---|---|---|---|---|---|
| L1 | Application logs | Operate and debug | Ids only by rule. OI-11-04 says no IP in logs. | 30 days | A request log without client IP may not meet Decree 333 Art. 20.3 and Law 116/2025/QH15 Art. 25.2.b (system log, period set by law). Applies: counsel. `[COUNSEL Q17, Q18, Q30]` | `[OPEN]` backend host | `[OPEN]` |
| L2 | Traces | Latency analysis | Ids and route templates | 7 days | `[OPEN]` | as L1 | `[OPEN]` |
| L3 | Metrics | Capacity and alerts | none by design | 90 days | None. | as L1 | `[OPEN]` |
| L4 | Reverse proxy and edge logs | Not designed | client IP likely | not decided | `[OPEN]` receiver: owner, with the WAF decision `docs/decisions/10.11.1-waf-edge-decision-record.md` | `[OPEN]` | `[OPEN]` |

## 7. Provider calls (data leaves our database)

| ID | Provider | Purpose | Data sent | Retention at the provider | Residency | Status |
|---|---|---|---|---|---|---|
| P1 | Anthropic (API) | AI test cases (authoring) and AI healing | For test cases: requirement title and body or extracted document text, role-profile text and run note. For healing: failure context and locators. Secret scan and pattern redaction (e-mail, phone, credential shapes; not names) run before calls (`docs/security/ai-boundary.md`, `src/Modules/Evidgate.Modules.Healing/Application/RedactionRules.cs`). Only after the two-person opt-in, and only when `EVIDGATE__HEALING__LLM__PROVIDER` is `http` (`src/Modules/Evidgate.Modules.Healing/Application/AuthoringLlmGateway.cs`). | ⚠️ unverified: no provider terms read for this draft | United States, abroad `[INFERENCE]` ⚠️ | Selected (OI-08-01). OI-11-21: provider DPA, transfer impact assessment and zero-retention terms are not prerequisites for the first real call. `[COUNSEL Q25]` |
| P2 | Resend | Invite and system e-mail | Recipient address, message content (invite link, product name) | ⚠️ unverified | ⚠️ unverified `[INFERENCE]` abroad | Transport per `docs/runbooks/notification-email.md`. Never exercised against a live account ⚠️. |
| P3 | Google (OIDC sign-in); optionally Microsoft Entra ID | Customer and staff sign-in | Browser redirect. We receive e-mail, `subject`, name. We send no personal data about the person. | The provider's own terms | Abroad | Built (`src/Modules/Evidgate.Modules.Identity/Login/Google/GoogleLoginOptions.cs`, `src/Modules/Evidgate.Modules.Identity/Login/Entra`). `[INFERENCE]` the identity provider acts for its own purposes, not as our processor. |
| P4 | AWS | Compute, database, object storage, backups | Everything in §3-§5 | AWS terms ⚠️ not read | Singapore, abroad | Planned for production, owner direction. An account exists and has run a stopped review host. |
| P5 | Cloudflare (tunnel) | Review deployment only (`docs/runbooks/review-deploy.md`) | Web traffic to a review host | ⚠️ unverified | ⚠️ unverified | Review host only. Used with a live review host (`docs/status-carried.md`). Not a production store. |

Sub-processor list for customers: P1, P2, P4 as soon as they carry customer data. 30-day notice and objection window is a proposal (OI-11-09), not agreed. `[COUNSEL Q13]`

OpenCode Go is not in this table: it is used only for the owner's own trial with invented data, is not a sub-processor and may not receive customer data. Its terms, item 14, forbid making the service available to third parties (https://opencode.ai/legal/terms-of-service). The AI provider for real users stays Anthropic.

## 8. Coverage check

Store classes required by 11.8.1 AC4: database (§3), object storage (§4), backups (§5), logs and traces (§6), provider calls (§7). All five appear with a retention and a residency column.

Divergences from the built behaviour, listed so none is hidden:

1. 30-day deletion everywhere (OI-11-10) against Decree 333 Art. 20.1 (24 months from a request) and Art. 20.3 (12 months for system logs). Applies: counsel. Not resolved. `[COUNSEL Q17, Q30]`
2. "No IP in logs" (OI-11-04) against Decree 333 Art. 16.6 and Art. 19.1 (login and logout IP). Applies: counsel. Login IP is stored today in `public.session`, deleted at 30 days. `[COUNSEL Q18, Q30]`
3. Audit log is never purged, the plan says 12 months. `[OPEN]` receiver: owner.
4. Retention job in dry run: stored evidence is not deleted when the window ends.
5. No police-request procedure (Law 116/2025/QH15 Art. 25.2.a and Decree 333 Art. 16.3: 24 h, 3 h urgent). Applies: counsel. `[COUNSEL Q19, Q30]`

Sources, read 2026-12-26: Law 91/2025/QH15 Arts. 2, 20, 21, 37 (https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf); Decree 333/2026/ND-CP Arts. 19, 20 (https://congbaocdn.chinhphu.vn/180507251028987904/2026/9/4/470335-1787890927_v1_1788486330_signed.pdf); Law 116/2025/QH15 Art. 25 (https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/23/116signed-1769163678477753319408.pdf); Law 24/2023/QH15 Art. 3, consolidated 135/VBHN-VPQH (https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/9/135-vbhn-vpqh.signed.pdf).
