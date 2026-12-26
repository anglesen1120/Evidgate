# Authorization model: tenant, project, object and field access

**Status:** v1. Covers `ASVS-GAP-18` of [`asvs-l2-mapping.md`](asvs-l2-mapping.md). **Date:** 2026-12-26. **Code state described:** develop `94f707799`.
**Legend:** ✅ enforced in code at the named place · ⚠️ enforced in one layer only, with no second line behind it.

This page states the access rules as the code has them. Each rule names the class, function or migration that enforces it.
The attack suite for these rules is `tests/Isolation.Tests` (folder `RedTeam`).

## 1. Tenant isolation

### 1.1 Which tenant a request acts in

`TenantResolver.ResolveAsync` (`src/Evidgate.Api/Tenancy/TenantResolver.cs`) decides from the principal kind. ✅

| Principal | Tenant | Refusals |
|---|---|---|
| `Member` | route `{o}` or header `X-Evidgate-Org`, checked through `evidgate_resolve.member_org` on every request, with no cache | no active membership 403; no org named 422 |
| `ServicePrincipal`, `ApiToken`, `Agent`, `HostedJob` | the org bound in the credential; its bound project travels with it | no bound org 401; `X-Evidgate-Org` is ignored; another org in a `{o}` route 404 |
| any other kind (operator, hosted worker) | none | 403 |

### 1.2 What the database enforces

- A tenant transaction first runs `set_config('evidgate.org_id', …, true)`, plus `evidgate.project_id` when a project is bound. The settings are transaction-local. The connection is the `evidgate_app` one; a support read uses the `evidgate_operator` one. `TenantScope.OpenAsync` (`src/BuildingBlocks/Persistence/Tenancy/TenantScope.cs`) ✅
- Every table with tenant data has row level security enabled and forced, with an app-role policy on `org_id = evidgate.current_org_id()`. An unset setting reads as NULL, so no row matches. `migrations/0002_foundation_evidgate_schema.sql`, `scripts/check-rls.py` ✅
- The exceptions are listed in `contracts/rls-exceptions.txt`. `platform` and `catalogue` tables keep forced RLS with their own policy shape. `mechanism` tables (`task`, `outbox`, `schema_migration`) have none, because the dispatcher and the task claim walk every org. ✅
- `evidgate_app` has no DDL and does not own the tables. `migrations/0001_foundation_roles.sql` raises when a runtime role is SUPERUSER, BYPASSRLS or CREATEDB. ✅
- The process refuses to boot when a non-exempt table lacks enabled and forced RLS or a tenant policy that applies to `evidgate_app`. `IsolationSelfCheck` (`src/BuildingBlocks/Persistence/Isolation/`), mode `Required` by default; `Disabled` is logged at Warning. ✅
- A tenant table declares `unique (org_id, id)`, and a foreign key between tenant tables is `(org_id, <id>)`, so a row cannot name another org's parent. `scripts/check-rls.py`, `tests/Isolation.Tests/CompositeFkTests.cs` ✅
- Lookups made before the tenant is known (membership, share prefix, hosted job queue) are `SECURITY DEFINER` functions in `evidgate_resolve`. ✅
- The hosted queue lookup answers ids only, only to an active and unexpired hosted worker, and only while the platform stop switch is open. Staff read and set that switch through operator functions; no tenant role can read its table (`migrations/0212_orchestration_hosted_slots.sql`). ✅

## 2. Permissions and project confinement

`PermissionEvaluator` (`src/Modules/Evidgate.Modules.Identity/Authorization/PermissionEvaluator.cs`) decides each permission per principal kind. ✅

| Principal | What it can hold | Project bound |
|---|---|---|
| `Member` | the permissions of its roles | none: roles are org-wide |
| `ServicePrincipal` (CI producer) | claims inside `ServiceRoleCeiling`; a claim outside it voids the token | its project only |
| `ApiToken` | its claims, never a code in `Permissions.TokenDenied` (checked at use) | its project only |
| `Agent` | `AgentTokenPermissions`: artifact write, event write, job claim, job execute | none: bounded by its pool |
| `HostedWorker` | job claim | none |
| `HostedJob` | artifact write, authoring read, event write, job execute | its project only |
| `Operator` | the one permission of the support grant in force, in that org | the grant's projects |

- A handler answering `Result` with no `[Permission]`, `[AuthenticatedMember]` or `[CredentialAuthenticated]` is denied. `AuthorizationBehaviour` (`src/BuildingBlocks/Pipeline/Behaviours/AuthorizationBehaviour.cs`) ✅ A handler with another response type is not checked at run time; `ArchitectureRules` (`tests/Architecture.Tests/Rules/ArchitectureRules.cs`) fails the build for a handler without a gate. ✅
- An API token reads GET and HEAD routes that name its project in the path, plus by-id GET routes marked `AllowApiToken`. It writes only where `AllowApiTokenWrite` marks a route that also names a project. `ApiTokenRouteRules.Refuse` (`src/Modules/Evidgate.Modules.Identity/Tokens/ApiTokenRouteRules.cs`); the open set is pinned by `tests/Hosts.IntegrationTests/ApiTokenOpenRouteTableTests.cs`. ✅
- Run, environment revision and artifact rows carry no project policy (migrations 0072 and 0082 give the reason: project-wide reads span the org). Handlers compare the row's project with the credential's and the request's through module helpers such as `EvidenceProjectScope.Project` and `OrchestratorScope.Project`. ⚠️
- `role_profile`, `role_profile_version`, `role_profile_use`, `authoring_generation`, `authoring_generation_cache` and `ai_settings_use` also narrow by `evidgate.current_project_id()` in their policy (migrations 0145, 0148, 0156, 0163). ✅
- An agent pool runs jobs only of the projects on its list: `ClaimJobCommandHandler` reads `JobLeaseSql.PoolProjects` and discards a queued job of any other project. ✅

## 3. Object rules

- **By id.** The read runs in the tenant scope, so another org's row is absent. `ArtifactDownloadGate` decides the base permission before it reads the row, and answers another project's id, for a caller narrowed to one project, with the same 404 as an unknown id. ✅
- **Agent.** The token names an org and a pool. `AgentAuthenticator` reads the identity row on every request and refuses a revoked or expired identity, an inactive org or another pool. Only routes marked `AllowAgent` accept it. ✅
- **Job writers.** An agent or hosted job writes to a run through `IAgentJobAccess`: a job is found only for the holder of a lease on it, and a hosted token is bound to one job and one lease epoch. Anything else is `AgentJobErrors.NotFound`. `AgentJobAccess` (`src/Modules/Evidgate.Modules.Orchestrator/Infrastructure/Persistence/AgentJobAccess.cs`) ✅
- **CI producer.** The token carries `org_id`, `project_id` and `perm` and is validated without a database read (`CiProducerTokens.ValidateAsync`). §7 names the residual. ✅
- **Operator.** An operator has no standing access inside a tenant. `StaffSessionOperatorGate` passes a tenant-scoped or billing route only when it declares a permission and names the org, the first only for GET; it passes `Session`-class routes and staff platform commands without a grant. For a tenant-scoped read `SupportGrantAccess` asks `evidgate.operator_grant_lookup` for an active tenant-approved grant covering the permission and project. In the database, `evidgate.operator_current_grant` (migration 0158) admits only an approved, unrevoked, unexpired grant of an enabled operator, and the read is recorded at commit. ✅
- **Share link.** `GET /v1/shared-report` is anonymous. The token travels in `X-Evidgate-Share-Token`, never in the URL; `resolve_report_share` maps its prefix to the tenant. `TestReportShareSql.ReadShared` requires an unrevoked, unexpired share of a project and org that are not deleted, then the secret's HMAC is checked. A bad, revoked or expired token gets one and the same 404. A link lives 1 to 90 days. `ReadSharedTestReportQueryHandler` ✅
- **Viewer address.** A signed token names one org, project, artifact and kind, lives 60 s and may be replayed inside that window (`ViewerTokens`). `ViewerContentSource.OpenAsync` re-reads the row under the tenant's RLS and refuses a deleted, unready, flagged or changed one. The token names no user, so the issuer's permissions are not re-checked. ⚠️
- **Signed storage URL.** Upload and download URLs live `PresignExpirySeconds`, default 900 and limited to 1..900 (`ObjectStorageOptionsValidator`). A signed GET forces `Content-Disposition: attachment`. ✅

## 4. Field rules

- An artifact is sensitive when it was minted so, when the project's kind policy says so now, or when its scan state is not `clean`. A kind override is an audited command (`artifact_kind_policy.set`). `ArtifactReadModel`, `SetArtifactKindPolicyOverride` ✅
- Without `artifact:read_sensitive`, the statement itself returns NULL for `object_key`, `checksum` and `bytes` and sets `content_gated`. A row being deleted is gated for every caller. ✅
- A gated download is 403 `sensitivity_forbidden` and writes `artifact.download_denied`; a granted sensitive one writes `artifact.download`. A run-less input also needs `authoring:read`. A manual result file is served only when its scan is clean. ✅
- Object keys are built by the server from ids (`ArtifactKeyMinter`). An uploaded file name is cleaned (`InputFileName.Clean`) and stored as data only. ✅
- Download audit rows carry the artifact, run and outcome, never the URL, key or checksum. The signed URL is never logged. ✅
- The shared report removes `scope.selected_ids` from the stored snapshot before it answers. `ReadSharedTestReportQueryHandler` ✅
- Session routes never return or log the cookie, its hash or the pepper, and answer `Cache-Control: no-store`. `SessionEndpoints` ✅

## 5. Session-only routes

These routes act for a signed-in person, and no token is accepted on them: `/auth/link/*`, `/me`, `/me/permissions`, `/auth/sessions*`, `/auth/logout`, `/auth/users/{u}/sessions/revoke-all`, `GET` and `POST /orgs` (`x-auth: user_session` in `contracts/openapi.yaml`).

- The account, linking and session endpoints resolve the caller through `ISessionRequestAuthenticator`. `SessionRequestAuthenticator` rejects a request that carries an `Authorization` header, so a bearer token never acts as a session. The acting user comes from the `session` row, never from the route or body. ✅
- `/me/permissions` and organization creation are `[AuthenticatedMember]` handlers, and the organization list and create endpoints check the principal too: every caller but a signed-in `Member` is refused. `AuthorizationBehaviour`, `TenancyEndpoints` ✅
- A cookie-authenticated mutation needs the antiforgery header, or `SessionXsrfMiddleware` answers 403 `csrf_failed` before any handler. Exempt: a request with an `Authorization` header, the paths `SessionXsrfPolicy` lists, and endpoints marked `XsrfExemptMetadata` (magic link, invite token, dev session). ✅

## 6. Background work

- The `outbox` row takes its org from the producing scope (`OutboxWriter`). ✅
- `TaskConsumer` takes the tenant from the claimed `task.org_id`, and a tenant handler on a row without one goes to the dead letter. A handler that makes network calls opens its own transactions with that org. `src/BuildingBlocks/Persistence/Tasks/TaskConsumer.cs` ✅
- An id in a task payload is read under that tenant, so RLS narrows it. Some handlers also compare the payload's org with the scope. ⚠️

## 7. Accepted residuals

A CI producer token outlives the revocation of its parent until it expires: [`ingest-token-review.md`](ingest-token-review.md) abuse case 5 and gap T3-G2, with the operator steps in [`../runbooks/key-rotation.md`](../runbooks/key-rotation.md). Open ASVS gaps are in [`asvs-l2-mapping.md`](asvs-l2-mapping.md) §4.
