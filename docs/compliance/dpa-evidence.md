# DPA evidence and conditions not met (internal)

**This document is a draft and is not in force.** It must be approved by a Vietnamese lawyer before use.

| Field | Value |
|---|---|
| Version | 0.1.0 |
| Status | draft |
| Date | 2026-12-26 |
| Notice | not legal advice, not reviewed by counsel. Internal file, not sent to customers. |

## Changelog

| Version | Date | Change | Counsel |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | Evidence table and state of conditions, moved out of `dpa-template.md` (11.8.1). | not reviewed |

The customer text (`dpa-template.md`, `dpa-template.vi.md`) promises only the measures in clause 18.1. This file holds the evidence for them and what is still missing.

## 1. Evidence for Annex A measures

| Item | Source in the repository |
|---|---|
| A1 | `scripts/check-rls.py`; `src/BuildingBlocks/Persistence/Isolation/IsolationSelfCheck.cs`; `contracts/rls-exceptions.txt`; `tests/Isolation.Tests/TenantIsolationGateTests.cs` |
| A2 | `src/BuildingBlocks/SharedKernel/Authorization/PermissionAttribute.cs`; `tests/Architecture.Tests/Rules/ArchitectureRules.cs`; `docs/security/authorization-model.md` |
| A3 | `src/Modules/Evidgate.Modules.Identity/Login/Google/GoogleLoginProvider.cs`; `src/Modules/Evidgate.Modules.Identity/Login/Entra/EntraLoginProvider.cs`; `src/Modules/Evidgate.Modules.Identity/Login/Oidc/OidcCodeExchange.cs` |
| A4 | `src/Modules/Evidgate.Modules.Identity/Sessions/Http/SessionCookieNames.cs`; `src/Modules/Evidgate.Modules.Identity/Sessions/Http/SessionCookieWriter.cs`; `src/Modules/Evidgate.Modules.Identity/Sessions/Http/SessionAntiforgery.cs`; `src/Modules/Evidgate.Modules.Identity/Sessions/SessionOptions.cs`; `migrations/0045_identity_session_hardening.sql` |
| A5 | `migrations/0015_identity_audit_log.sql`; `src/BuildingBlocks/Persistence/Audit/AuditTrail.cs`; `src/BuildingBlocks/Persistence/Audit/AuditHashing.cs`; `src/BuildingBlocks/Persistence/Audit/VerifyAuditChainTask.cs`; `src/Modules/Evidgate.Modules.Identity/Endpoints/AuditEndpoints.cs` |
| A6 | `src/BuildingBlocks/Pipeline/Authorization/AuditActorResolver.cs`; `src/BuildingBlocks/Persistence/Audit/AuditMetadata.cs`; `docs/security/audit-and-deletion-rule.md` |
| A7 | `migrations/0115_identity_support_grant.sql`; `migrations/0158_identity_operator_support_access.sql`; `migrations/0181_support_grant_mail.sql`; `src/Evidgate.Api/OperatorIngress/TenantDirectoryOperatorRoutes.cs`; `contracts/openapi.yaml` (paths `/support-grants/{g}/approve`, `/support-grants/{g}/revoke`, `/orgs/{o}/support-grants`) |
| A8 | `src/BuildingBlocks/SharedKernel/Secrets/EnvironmentSecretProvider.cs`; `src/BuildingBlocks/Observability/Redaction/SecretRedactor.cs`; `scripts/check-no-secret-literals.sh` |
| A9 | `apps/web/scripts/app-origin-csp.json`; `apps/web/scripts/csp.mjs` |
| A10 | `src/BuildingBlocks/ObjectStorage/S3ObjectStorage.cs`; `src/BuildingBlocks/ObjectStorage/ObjectStorageOptionsValidator.cs`; `src/Modules/Evidgate.Modules.Evidence/Infrastructure/Parsing/MediaSniffer.cs`; `src/Modules/Evidgate.Modules.Evidence/Infrastructure/Parsing/SafeXml.cs` |
| A11 | `src/Modules/Evidgate.Modules.Identity/Ci/CiSecrets.cs`; `migrations/0018_identity_ingest_token.sql`; `docs/security/ingest-token-review.md` |
| A12 | `src/Modules/Evidgate.Modules.Healing/Application/AuthoringLlmGateway.cs`; `src/Modules/Evidgate.Modules.Healing/Application/HealingLlmGateway.cs`; `src/Modules/Evidgate.Modules.Healing/Application/RedactionPipeline.cs`; `src/Modules/Evidgate.Modules.Healing/Application/PromptContextBuilder.cs`; `migrations/0135_ai_credit.sql`; `contracts/openapi.yaml` (paths `/orgs/{o}/healing/optin-requests`); `docs/security/ai-boundary.md` |
| A13 | `src/Evidgate.Api/Middleware/ErrorEnvelopeWriter.cs` |
| A14 | `scripts/verify.sh` (stages `licence-scan`, `audit-deps`, `sbom`, `check-action-pins`) |
| A15 | `docs/runbooks/breach.md` |
| A16 | `docs/runbooks/ingress-limits.md`; `src/Evidgate.Api/ApiHost.cs` |
| A17 | `scripts/env/bootstrap-db.sh` |

## 2. Not in force yet

These are conditions, not claims. No Evidence may be accepted before the items that DPA clause 18.2 names are done and added to clause 18.1.

| Item | State |
|---|---|
| Encryption at rest | Not verified in any environment. The key-rotation runbook states that the operator must run storage with encryption. Required before any Evidence is accepted (DPA 8.2). |
| Encryption in transit on every hop in production | Not verified: no production environment exists. A TLS-only header is set in the review stack only. |
| Backups and restore | Not built or tested. |
| Automatic deletion and data subject request tools | Not live. Done by hand (DPA 11.4, 14.2). |
| Copy of account data in Vietnam | Planned (DPA 15.2). |
| Written agreements with sub-processors | None signed (DPA Annex B). Owner decision OI-11-21 does not require one before the first AI call (legal-register.md G8). |
| Self sign-up, click acceptance, record and download of the accepted contract (DPA 1.3, 1.4) | Not built. |
| E-mail sending (sub-processor notices, invitations; DPA 9.2) | Off in every environment. It must work before outside customers are admitted. |
| Automatic deletion at the end of the retention window | Ships in dry-run mode: deletes nothing until an operator switches it. |
| Purge of audit records (DPA 14.4) | None. A 12-month window is planned (OI-11-11). |
| Rehearsal of the breach procedure (DPA 10.5) | Not done. |
| Person in charge of data protection | To be named, [[DPO_NAME]]. Training under Decree 356 Art. 13 is still to be done. |
| Procedure for urgent police requests (DPA 12.2) | None. It must exist before public sign-up. |
| Phone verification at sign-up, and the 12-month log with account, login and logout time, IP and source port | Not built. Needed before public sign-up if Decree 333 applies. `[COUNSEL Q30]` |
| Counsel review of the DPA | Not done. |

## 3. Differences from earlier decisions

- DPA 14 gives 30 days to take the Evidence back, then up to 30 days to delete it from live systems, then up to 30 more days until backup copies expire. OI-11-10 says deletion including backups within 30 days. `[OPEN]` receiver: owner, to record the change against OI-11-10 before acceptance opens.
- DPA 18.2 makes backups and a deletion procedure, as well as encryption, conditions for accepting Evidence. `[OPEN]` receiver: owner, to confirm.
