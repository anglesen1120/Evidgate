#!/usr/bin/env node
// 01.3.1 contract conventions gate (AC2-AC4, AC6).
// Invoked by scripts/check-contract-conventions.sh after the spectral stage.
// Prints "E <check>: <detail>" per violation; exits non-zero if any.
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { basename, dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parse } from 'yaml';
import Ajv2020 from 'ajv/dist/2020.js';
import addFormats from 'ajv-formats';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const errors = [];
const fail = (check, msg) => errors.push(`E ${check}: ${msg}`);

// ---------- load spec ----------
const spec = parse(readFileSync(join(ROOT, 'contracts/openapi.yaml'), 'utf8'));
const METHODS = ['get', 'post', 'put', 'patch', 'delete'];
const MUTATIONS = ['post', 'put', 'patch', 'delete'];

const ops = []; // { path, method, op }
for (const [p, item] of Object.entries(spec.paths ?? {})) {
  for (const m of METHODS) {
    if (item[m]) ops.push({ path: p, method: m, op: item[m] });
  }
}

// ---------- AC3: every 00 §9.3 endpoint row as a stub operation ----------
// Expected table transcribed from plans/00-overview.md §9.3 (paths relative to
// the /v1 server). Update only via a contract change to 00.
const EXPECTED = [
  ['/ci/token', 'post', 'none', 'v1'],
  // The federated-login browser routes are documented by 02 §4.2 and 00 §5.4.8 rather than by
  // the 00 §9.3 core table; they are listed here so the "no undocumented operation" rule below
  // keeps holding, and they are pre-tenant with no permission (02.3.1-T1.1).
  ['/auth/providers', 'get', 'none', 'v1'],
  ['/auth/oidc/{provider}/start', 'get', 'none', 'v1'],
  ['/auth/oidc/{provider}/callback', 'get', 'none', 'v1'],
  // 02.3.1-T2's invite staging and explicit second-provider link (02 §4.2, 00 §5.4.8): the same
  // pre-tenant browser surface, listed for the same reason — these carry no catalogue permission a
  // caller could be denied for (the linking routes act only on the caller's own session), which is
  // also why the viewer and ci_producer deny matrices derive them as unpermissioned.
  ['/auth/invite-token', 'post', 'none', 'v1'],
  // Self-service sign-up start: anonymous pre-tenant browser route, no catalogue permission.
  ['/auth/sign-up', 'post', 'none', 'v1'],
  // Email magic-link sign-in (02.3.4): anonymous pre-tenant browser routes, no catalogue permission.
  ['/auth/magic-link/request', 'post', 'none', 'v1'],
  ['/auth/magic-link/verify', 'post', 'none', 'v1'],
  // Email provider bounce/complaint webhook: anonymous pre-tenant callback, no session, no catalogue permission.
  ['/webhooks/email-provider', 'post', 'none', 'v1'],
  // Development-only sign-in of the seeded dev user: pre-tenant, anonymous, guarded by a config secret.
  ['/dev/session', 'post', 'none', 'v1'],
  ['/auth/link/{provider}', 'post', 'none', 'v1'],
  ['/auth/link/pending', 'get', 'none', 'v1'],
  ['/auth/link/pending', 'delete', 'none', 'v1'],
  ['/auth/link/confirm', 'post', 'none', 'v1'],
  // 02.3.2-T2.1's session surface (02 §5, 02.3.2 §5): the same pre-tenant browser form — the caller is the
  // session the cookie proves, resolved inside the definer, so no catalogue permission is carried (the admin
  // path of the revoke route checks `membership:write` inside the definer, never as a route permission).
  ['/auth/sessions', 'get', 'none', 'v1'],
  ['/auth/sessions/{s}', 'delete', 'none', 'v1'],
  ['/auth/sessions/revoke-all', 'post', 'none', 'v1'],
  ['/auth/logout', 'post', 'none', 'v1'],
  // The admin all-sessions revoke: the same pre-tenant browser form, and the `membership:write` the caller
  // must hold is checked inside the definer against the org the header names, never as a route permission —
  // a route permission would answer a different status for a caller outside the org.
  ['/auth/users/{u}/sessions/revoke-all', 'post', 'none', 'v1'],
  // The account's own profile (02.3.1-T3, 02 §5): the same pre-tenant browser form as the session surface —
  // the caller is the session the cookie proves, resolved inside the definer, so no catalogue permission is
  // carried and no route value or body member names a user.
  ['/me', 'get', 'none', 'v1'],
  ['/me', 'patch', 'none', 'v1'],
  ['/me/permissions', 'get', 'authenticated', 'v1'],
  ['/projects/{p}/manifests', 'post', 'run:create', 'v1'],
  ['/projects/{p}/runs', 'post', 'run:create', 'v1'],
  ['/runs/{r}', 'get', 'run:read', 'v1'],
  // F52 (S143, 09.3.1-T4): the run's attempts read. 00 §9.3 carries it in a row of
  // its own directly under the run read.
  ['/runs/{r}/attempts', 'get', 'run:read', 'v1'],
  // The run's evidence revisions read: 00 §9.3 carries it in a row directly
  // after the attempts read.
  ['/runs/{run_id}/evidence-revisions', 'get', 'run:read', 'v1'],
  // The run's stored files: the run page's file list.
  ['/runs/{r}/artifacts', 'get', 'run:read', 'v1'],
  // The run's stored reports: 00 §9.3 carries it directly above the comparison read.
  ['/runs/{r}/reports', 'get', 'run:read', 'v1'],
  ['/runs/{r}/cancel', 'post', 'run:cancel', 'v1'],
  ['/runs/{r}/events', 'post', 'event:write', 'v1'],
  ['/runs/{r}/finalize', 'post', 'event:write', 'v1'],
  ['/artifacts/upload-url', 'post', 'artifact:write', 'v1'],
  ['/artifacts/{a}/complete', 'post', 'artifact:write', 'v1'],
  ['/runs/{r}/decision', 'get', 'decision:read', 'v1'],
  ['/projects/{p}/runs', 'get', 'run:read', 'v1'],
  ['/projects/{p}/runs/decision-counts', 'get', 'run:read', 'v1'],
  ['/runs/{r}/rerun', 'post', 'run:create', 'v1'],
  ['/projects/{p}/environments/{e}/revisions', 'post', 'environment:write', 'v1'],
  ['/environment-revisions/{id}', 'get', 'run:read', 'v1'],
  ['/projects/{p}/policies', 'post', 'policy:write', 'v1'],
  ['/policies/{id}', 'get', 'policy:read', 'v1'],
  ['/policies/{id}/revisions', 'get', 'policy:read', 'v1'],
  ['/projects/{p}/policy-activation', 'post', 'policy:write', 'v1'],
  // 07.1.1 F18 (S116): the two additive reads of the policy surface. 00 §9.3
  // carries them in the policy-read row that follows the activation row.
  ['/projects/{p}/policy-activation', 'get', 'policy:read', 'v1'],
  ['/projects/{p}/policies/head', 'get', 'policy:read', 'v1'],
  ['/runs/{r}/reports/{report_id}/comparison', 'get', 'run:read', 'v1'],
  ['/runs/{r}/reprocess', 'post', 'run:create', 'v1'],
  ['/projects/{p}/releases', 'post', 'run:create', 'v1'],
  ['/projects/{p}/releases', 'get', 'run:read', 'v1'],
  ['/releases/{id}', 'get', 'run:read', 'v1'],
  ['/releases/{id}/runs', 'post', 'run:create', 'v1'],
  ['/releases/{id}/decision', 'get', 'decision:read', 'v1'],
  ['/artifacts/{a}', 'get', 'artifact:read', 'v1'],
  ['/artifacts/{a}/download-url', 'get', 'artifact:read', 'v1'],
  ['/projects/{p}/artifact-kind-policy', 'get', 'project:read', 'v1'],
  ['/projects/{p}/artifact-kind-policy/{kind}', 'put', 'project:write', 'v1'],
  ['/orgs', 'get', 'authenticated', 'v1'],
  ['/orgs', 'post', 'authenticated', 'v1'],
  ['/orgs/{o}', 'get', 'organization:read', 'v1'],
  ['/orgs/{o}', 'patch', 'organization:write', 'v1'],
  // The organization's optional mail preference (02.10.1): the read carries `organization:read`, the save
  // `organization:write`. The PUT is naturally idempotent under If-Match (the second save of one value is a
  // no-op at the same version), so it is exempt from `Idempotency-Key`.
  ['/orgs/{o}/notification-preferences', 'get', 'organization:read', 'v1'],
  ['/orgs/{o}/notification-preferences', 'put', 'organization:write', 'v1'],
  ['/orgs/{o}/projects', 'post', 'project:create', 'v1'],
  ['/orgs/{o}/projects', 'get', 'project:read', 'v1'],
  ['/projects/{p}', 'get', 'project:read', 'v1'],
  ['/projects/{p}', 'patch', 'project:write', 'v1'],
  // The evidence retention pair: 00 §9.3 carries it in a row of its own; the read needs
  // `project:read`, the upsert `project:write`, and the PUT is naturally idempotent (plan §5), so it
  // is exempt from `Idempotency-Key` below.
  ['/projects/{p}/retention', 'get', 'project:read', 'v1'],
  ['/projects/{p}/retention', 'put', 'project:write', 'v1'],
  ['/orgs/{o}/memberships', 'post', 'membership:write', 'v1'],
  ['/orgs/{o}/memberships', 'get', 'membership:read', 'v1'],
  ['/orgs/{o}/memberships/{m}', 'get', 'membership:read', 'v1'],
  ['/orgs/{o}/memberships/{m}', 'patch', 'membership:write', 'v1'],
  ['/orgs/{o}/memberships/{m}', 'delete', 'membership:write', 'v1'],
  ['/orgs/{o}/memberships/{m}/roles', 'post', 'membership:write', 'v1'],
  ['/orgs/{o}/memberships/{m}/roles/{r}', 'delete', 'membership:write', 'v1'],
  // 02.1.2-T2's two invite-lifecycle routes; 00 §9.3 documents them in the membership row.
  ['/orgs/{o}/memberships/{m}/resend', 'post', 'membership:write', 'v1'],
  ['/orgs/{o}/memberships/{m}/cancel-invite', 'post', 'membership:write', 'v1'],
  ['/permissions', 'get', 'role:read', 'v1'],
  ['/roles', 'get', 'role:read', 'v1'],
  ['/roles', 'post', 'role:write', 'v1'],
  ['/roles/{r}', 'patch', 'role:write', 'v1'],
  ['/projects/{p}/ingest-tokens', 'post', 'ingest_token:write', 'v1'],
  ['/projects/{p}/ingest-tokens', 'get', 'ingest_token:read', 'v1'],
  ['/ingest-tokens/{t}/rotate', 'post', 'ingest_token:write', 'v1'],
  ['/ingest-tokens/{t}', 'delete', 'ingest_token:write', 'v1'],
  // 02.4.4: project API tokens for automation — the create and revoke carry `api_token:write`, the
  // list `api_token:read`; a token can never hold `api_token:*`, so it cannot manage tokens.
  ['/projects/{p}/api-tokens', 'post', 'api_token:write', 'v1'],
  ['/projects/{p}/api-tokens', 'get', 'api_token:read', 'v1'],
  ['/api-tokens/{t}', 'delete', 'api_token:write', 'v1'],
  ['/orgs/{o}/service-identities', 'post', 'service_identity:write', 'v1'],
  ['/orgs/{o}/service-identities', 'get', 'service_identity:read', 'v1'],
  ['/service-identities/{s}', 'delete', 'service_identity:write', 'v1'],
  ['/service-identities/{s}/rotate', 'post', 'service_identity:write', 'v1'],
  ['/agents/token', 'post', 'none', 'v1'],
  // Evidgate's own hosted worker: no tenant, its own token exchange.
  ['/hosted-workers/token', 'post', 'none', 'v1'],
  // 07.6.3: outbound webhook endpoints and their delivery log — the writes carry `webhook:write`,
  // the reads `webhook:read`; the signing secret is returned once by the create and never read again.
  ['/projects/{p}/webhook-endpoints', 'post', 'webhook:write', 'v1'],
  ['/projects/{p}/webhook-endpoints', 'get', 'webhook:read', 'v1'],
  ['/projects/{p}/webhook-endpoints/{e}', 'get', 'webhook:read', 'v1'],
  ['/projects/{p}/webhook-endpoints/{e}', 'patch', 'webhook:write', 'v1'],
  ['/projects/{p}/webhook-endpoints/{e}', 'delete', 'webhook:write', 'v1'],
  ['/projects/{p}/webhook-deliveries', 'get', 'webhook:read', 'v1'],
  ['/projects/{p}/hosted-runs', 'post', 'hosted_run:create', 'v1'],
  // Hosted origins: a project's declared staging sites; the list is bounded, so it takes no cursor.
  ['/projects/{p}/hosted-origins', 'get', 'project:read', 'v1'],
  ['/projects/{p}/hosted-origins', 'post', 'project:write', 'v1'],
  ['/projects/{p}/hosted-origins/{origin}', 'delete', 'project:write', 'v1'],
  ['/orgs/{o}/audit', 'get', 'audit:read', 'v1'],
  ['/orgs/{o}/audit/export', 'get', 'audit:read', 'v1'],
  ['/support-grants/{g}/approve', 'post', 'support:approve', 'v1'],
  ['/support-grants/{g}/revoke', 'post', 'support:approve', 'v1'],
  // The tenant admin's grant list (02.8.1 §5): declared by the story's route table rather than the
  // core 00 §9.3 row, which names only the approve/revoke pair. The operator's request route is
  // POST /internal/operator/support-grants on the operator origin, so it has no row here.
  ['/orgs/{o}/support-grants', 'get', 'support:read', 'v1'],
  ['/orgs/{o}/security-events', 'get', 'security_event:read', 'v1'],
  ['/projects/{p}/case-import-mappings', 'get', 'case:read', 'v1'],
  ['/projects/{p}/case-import-mappings', 'post', 'case:write', 'v1'],
  ['/case-import-mappings/{m}/resolve', 'post', 'case:write', 'v1'],
  ['/projects/{p}/case-registrations', 'post', 'case:write', 'v1'],
  ['/projects/{p}/cases', 'get', 'case:read', 'v1'],
  ['/projects/{p}/cases/{c}', 'patch', 'case:write', 'v1'],
  ['/cases/{c}', 'get', 'case:read', 'v1'],
  ['/cases/{c}', 'patch', 'case:write', 'v1'],
  ['/cases/{c}/revisions', 'get', 'case:read', 'v1'],
  ['/projects/{p}/suites', 'post', 'suite:write', 'v1'],
  ['/projects/{p}/suites', 'get', 'suite:read', 'v1'],
  ['/suites/{s}', 'get', 'suite:read', 'v1'],
  ['/suites/{s}/revisions', 'post', 'suite:write', 'v1'],
  ['/suite-revisions/{r}', 'get', 'suite:read', 'v1'],
  ['/suite-revisions/{r}/diff', 'get', 'suite:read', 'v1'],
  ['/suite-revisions/{r}/execution-plan', 'get', 'suite:plan_read', 'v1'],
  ['/projects/{p}/fixtures', 'post', 'fixture:write', 'v1'],
  ['/projects/{p}/fixtures', 'get', 'suite:read', 'v1'],
  ['/fixtures/{f}', 'get', 'suite:read', 'v1'],
  ['/fixtures/{f}/revisions', 'post', 'fixture:write', 'v1'],
  // The draft read/write pair is v1; its dry-run and PR operations are the v2 rows below. A draft's
  // un-nested routes evaluate the permission against the draft's own project, and another project's
  // draft and an unknown id both answer the same 404 (03.6.1 §8).
  ['/projects/{p}/drafts', 'post', 'draft:write', 'v1'],
  ['/projects/{p}/drafts', 'get', 'case:read', 'v1'],
  ['/drafts/{d}', 'get', 'case:read', 'v1'],
  ['/drafts/{d}', 'patch', 'draft:write', 'v1'],
  ['/drafts/{d}/dry-run', 'post', 'draft:dry_run', 'v2'],
  ['/drafts/{d}/pull-request', 'post', 'draft:merge_request', 'v2'],
  ['/templates', 'get', 'case:read', 'v1'],
  ['/templates/{t}', 'get', 'case:read', 'v1'],
  ['/projects/{p}/incidents', 'get', 'healing:triage', 'v1'],
  ['/incidents/{i}', 'get', 'healing:triage', 'v1'],
  ['/incidents/{i}/label', 'post', 'healing:triage', 'v1'],
  ['/waivers', 'post', 'policy:write', 'v1'],
  ['/waivers/{w}/approve', 'post', 'policy:write', 'v1'],
  ['/waivers/{w}/revoke', 'post', 'policy:write', 'v1'],
  ['/projects/{p}/waivers', 'get', 'policy:read', 'v1'],
  ['/quarantine', 'post', 'quarantine:write', 'v1'],
  ['/quarantine/{q}', 'delete', 'quarantine:write', 'v1'],
  ['/projects/{p}/quarantine', 'get', 'policy:read', 'v1'],
  ['/projects/{p}/deploy-targets', 'get', 'project:read', 'v1'],
  ['/projects/{p}/deploy-targets', 'post', 'project:write', 'v1'],
  ['/projects/{p}/deploy-targets/{t}', 'get', 'project:read', 'v1'],
  ['/projects/{p}/deploy-targets/{t}', 'patch', 'project:write', 'v1'],
  ['/projects/{p}/deploy-targets/{t}', 'delete', 'project:write', 'v1'],
  ['/orgs/{o}/usage/summary', 'get', 'usage:read', 'v1'],
  ['/orgs/{o}/usage/ledger', 'get', 'usage:read', 'v1'],
  ['/orgs/{o}/ai-credit', 'get', 'usage:read', 'v1'],
  ['/orgs/{o}/agent-pools', 'get', 'agent_pool:read', 'v1'],
  ['/orgs/{o}/agent-pools', 'post', 'agent_pool:write', 'v1'],
  ['/orgs/{o}/agent-pools/{pool}', 'get', 'agent_pool:read', 'v1'],
  ['/orgs/{o}/agent-pools/{pool}', 'patch', 'agent_pool:write', 'v1'],
  ['/agents/jobs/claim', 'post', 'job:claim', 'v2'],
  ['/hosted-workers/jobs/claim', 'post', 'job:claim', 'v2'],
  ['/jobs/{j}/heartbeat', 'post', 'job:execute', 'v2'],
  ['/healing/candidates/{c}/approve', 'post', 'healing:approve', 'v2'],
  ['/healing/candidates/{c}/revoke', 'post', 'healing:revoke', 'v2'],
  ['/projects/{p}/healing/candidates', 'get', 'healing:triage', 'v1'],
  ['/healing/candidates/{c}', 'get', 'healing:triage', 'v1'],
  ['/healing/candidates/{c}/reject', 'post', 'healing:approve', 'v2'],
  ['/healing/switch', 'get', 'healing:triage', 'v1'],
  ['/healing/switch', 'put', 'healing:configure', 'v1'],
  ['/orgs/{o}/healing/optin-requests', 'get', 'healing:triage', 'v1'],
  ['/orgs/{o}/healing/optin-requests', 'post', 'healing:configure', 'v1'],
  ['/orgs/{o}/healing/optin-requests/{id}/approve', 'post', 'healing:configure', 'v1'],
  ['/orgs/{o}/healing/optin-requests/{id}/reject', 'post', 'healing:configure', 'v1'],
  ['/orgs/{o}/healing/optin-requests/{id}/revoke', 'post', 'healing:configure', 'v1'],
  ['/projects/{p}/authoring/tree', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/nodes', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/nodes/{n}', 'patch', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/nodes/{n}/reorder', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/nodes/{n}', 'delete', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/checklist-items', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/checklist-items', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/checklist-items/{i}', 'patch', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/checklist-items/{i}', 'delete', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/manual-cases', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}', 'patch', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}', 'delete', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}/state', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}/item', 'post', 'authoring:write', 'v1'],
  // Requirements: CRUD, history and restore.
  ['/projects/{p}/authoring/requirements', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/requirements', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}', 'patch', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}', 'delete', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/versions', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/restore', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/coverage', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/links', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/links/{l}', 'delete', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/links/{l}/relink', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/requirements/{r}/links/{l}/dismiss', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/reports', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/reports', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/reports/{r}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/reports/{r}/download', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/reports/jobs/{j}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/reports/{r}/shares', 'post', 'project:write', 'v1'],
  ['/projects/{p}/authoring/reports/{r}/shares', 'get', 'project:write', 'v1'],
  ['/projects/{p}/authoring/reports/{r}/shares/{s}', 'delete', 'project:write', 'v1'],
  ['/shared-report', 'get', 'none', 'v1'],
  // 13.1.1-T3 (S80): the version timeline (routes 22, 23) and the four restore routes (6, 11, 18, 24).
  // 00 §9.3's authoring row carries them; the two reads are `authoring:read`, the four restores `authoring:write`.
  ['/projects/{p}/authoring/versions', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/versions/{v}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/nodes/{n}/restore', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/checklist-items/{i}/restore', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}/restore', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/versions/{v}/restore', 'post', 'authoring:write', 'v1'],
  // 13.1.1-T5 (S84): route 25, the import/export pair. The import is the one authoring write whose body is a file
  // (CSV/XLSX/JSON) and the export is a download, so both carry `x-version: v1` like the rest of 13.1.1 §5.
  ['/projects/{p}/authoring/import', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/export', 'get', 'authoring:read', 'v1'],
  // Project AI settings: four reads under `authoring:read`, the save under `project:write`.
  ['/projects/{p}/ai-settings', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/ai-settings', 'put', 'project:write', 'v1'],
  ['/projects/{p}/ai-settings/versions', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/ai-settings/versions/{version_no}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/ai-settings/templates', 'get', 'authoring:read', 'v1'],
  // Role profiles: four reads under `authoring:read`, create and save under `project:write`.
  ['/projects/{p}/role-profiles', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/role-profiles', 'post', 'project:write', 'v1'],
  ['/projects/{p}/role-profiles/{id}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/role-profiles/{id}', 'put', 'project:write', 'v1'],
  ['/projects/{p}/role-profiles/{id}/versions', 'get', 'authoring:read', 'v1'],
  ['/role-prompt-templates', 'get', 'authoring:read', 'v1'],
  // 13.1.1-T4 (S208): routes 20 and 21, the manual-case link pair. Both are `authoring:write`; route 12 gained the
  // `covered` filter and the two coverage members without changing shape, so it keeps its T2 row above.
  ['/projects/{p}/authoring/manual-cases/{m}/links', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/manual-cases/{m}/links/{c}', 'delete', 'authoring:write', 'v1'],
  // The pending-changes queue of 00 §9.3's authoring block row: the two reads are `authoring:read`, the
  // queue/discard/apply writes `authoring:write`.
  ['/projects/{p}/authoring/changes', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/changes', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/changes/{c}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/changes/{c}/discard', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/authoring/changes:apply', 'post', 'authoring:write', 'v1'],
  // The generation routes (13.3.1 §5 routes 3-8): estimate, create and cancel are the generation gate, the reads need
  // authoring:read and accept publishes drafts under authoring:write.
  ['/projects/{p}/authoring/generations', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/generations', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/generations/estimate', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/generations/{g}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/generations/{g}/cancel', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/generations/{g}/accept', 'post', 'authoring:write', 'v1'],
  // The requirement intake pair: recording one is gated by `authoring:generate`, reading it by `authoring:read`.
  ['/projects/{p}/authoring/intakes', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/intakes/{i}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/authoring/intakes/{i}/spec-section', 'post', 'authoring:write', 'v1'],
  // The requirement input routes: the upload policy and upload URL are gated by `authoring:generate`, the complete by
  // `authoring:generate` (only the member who asked for the upload URL), and the read by `authoring:read`.
  ['/projects/{p}/authoring/inputs/upload-policy', 'get', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/inputs/upload-url', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/inputs/{a}/complete', 'post', 'authoring:generate', 'v1'],
  ['/projects/{p}/authoring/inputs/{a}', 'get', 'authoring:read', 'v1'],
  // 13.10.4: the read-only tracker connections. The callback sits outside /projects/{p}: the browser returns with a
  // session and no project, and the consent it consumes names the project.
  ['/projects/{p}/tracker-connections/{provider}/authorize', 'post', 'project:write', 'v1'],
  ['/tracker-connections/{provider}/callback', 'get', 'project:write', 'v1'],
  ['/projects/{p}/tracker-connections', 'get', 'project:read', 'v1'],
  ['/projects/{p}/tracker-connections/{c}', 'delete', 'project:write', 'v1'],
  // The imports read the provider with the connecting admin's token, which may see more than a project member
  // should, so listing, previewing and importing are all `project:write`.
  ['/projects/{p}/tracker-connections/{c}/resources', 'get', 'project:write', 'v1'],
  ['/projects/{p}/tracker-connections/{c}/import-preview', 'post', 'project:write', 'v1'],
  ['/projects/{p}/tracker-connections/{c}/import', 'post', 'project:write', 'v1'],
  // The sync pair: requesting a run writes a claim and an outbox row (project:write, Idempotency-Key per the
  // repository-wide rule); reading its state exposes no selection and no token, so it is project:read.
  ['/projects/{p}/tracker-connections/{c}/sync', 'post', 'project:write', 'v1'],
  ['/projects/{p}/tracker-connections/{c}/sync', 'get', 'project:read', 'v1'],
  // Filing a bug: the write consent is the connection admin's (project:write); filing is its own code, for members.
  ['/projects/{p}/tracker-connections/{c}/write-consent', 'post', 'project:write', 'v1'],
  ['/projects/{p}/tracker-connections/{c}/write-consent', 'delete', 'project:write', 'v1'],
  ['/projects/{p}/tracker/issues/preview', 'post', 'tracker:create_issue', 'v1'],
  ['/projects/{p}/tracker/issues', 'post', 'tracker:create_issue', 'v1'],
  ['/projects/{p}/tracker/issues/{operationId}', 'get', 'tracker:create_issue', 'v1'],
  ['/projects/{p}/tracker-bugs', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/tracker-item-links', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/tracker-item-links', 'post', 'authoring:write', 'v1'],
  ['/projects/{p}/tracker-item-links/{l}', 'delete', 'authoring:write', 'v1'],
  // Manual runs: creating one, appending a result and binding a release are `manual_run:write`, the two reads
  // `authoring:read`.
  ['/projects/{p}/manual-runs', 'post', 'manual_run:write', 'v1'],
  ['/projects/{p}/manual-runs', 'get', 'authoring:read', 'v1'],
  ['/manual-runs/{r}', 'get', 'authoring:read', 'v1'],
  ['/manual-runs/{r}/results', 'post', 'manual_run:write', 'v1'],
  ['/manual-runs/{r}/release', 'post', 'manual_run:write', 'v1'],
  // The manual result file routes are `manual_run:write`, and the run summary is an `authoring:read`.
  ['/manual-runs/{r}/summary', 'get', 'authoring:read', 'v1'],
  ['/manual-runs/{r}/cases/{c}/files/upload-url', 'post', 'manual_run:write', 'v1'],
  ['/manual-runs/{r}/cases/{c}/files/{a}/complete', 'post', 'manual_run:write', 'v1'],
  // Generated scripts: the context read and the register are `script:generate`, the reads `authoring:read`.
  ['/projects/{p}/generated-scripts/context', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/generated-scripts/{s}', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/content', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/revision', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/approve', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/stability-check', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/activate', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/retire', 'post', 'script:generate', 'v1'],
  // The page files of a generated script: the two uploads and their list, in a 00 §9.3 row of their own.
  ['/projects/{p}/generated-scripts/{s}/artifacts/upload-url', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete', 'post', 'script:generate', 'v1'],
  ['/projects/{p}/generated-scripts/{s}/artifacts', 'get', 'authoring:read', 'v1'],
  ['/projects/{p}/testability', 'get', 'authoring:read', 'v1'],
  ['/manual-runs/{r}/close', 'post', 'manual_run:write', 'v1'],
];

const byKey = new Map(ops.map((o) => [`${o.method} ${o.path}`, o]));
const expectedKeys = new Set();
for (const [p, m, perm, ver] of EXPECTED) {
  const key = `${m} ${p}`;
  expectedKeys.add(key);
  const found = byKey.get(key);
  if (!found) {
    fail('coverage', `missing operation ${m.toUpperCase()} ${p} (00 §9.3)`);
    continue;
  }
  if (found.op['x-permission'] !== perm)
    fail(
      'coverage',
      `${key}: x-permission '${found.op['x-permission']}' != expected '${perm}' (00 §9.3)`,
    );
  if (found.op['x-version'] !== ver)
    fail('coverage', `${key}: x-version '${found.op['x-version']}' != expected '${ver}' (00 §9.3)`);
  if (!found.op.operationId) fail('coverage', `${key}: missing operationId`);
  if (!Array.isArray(found.op.tags) || found.op.tags.length === 0)
    fail('coverage', `${key}: missing tags`);
}
for (const { path, method } of ops) {
  if (!expectedKeys.has(`${method} ${path}`))
    fail('coverage', `undocumented operation ${method.toUpperCase()} ${path} not in 00 §9.3`);
  if (path.split('/').includes('internal'))
    fail('coverage', `path ${path} uses /internal — forbidden by 00 §9.1`);
}

// ---------- AC2: shared components present and used ----------
const compParams = spec.components?.parameters ?? {};
for (const name of ['Cursor', 'Limit', 'IdempotencyKey', 'IfMatch', 'XsrfToken']) {
  if (!compParams[name]) fail('components', `components/parameters/${name} missing (00 §9.1)`);
}
if (compParams.Limit) {
  const s = compParams.Limit.schema ?? {};
  if (s.default !== 50 || s.maximum !== 200)
    fail('components', 'limit parameter must default 50, max 200 (00 §9.1)');
}
if (compParams.IdempotencyKey) {
  const s = compParams.IdempotencyKey.schema ?? {};
  if (s.maxLength !== 128) fail('components', 'Idempotency-Key must be maxLength 128 (00 §7)');
}
const env = spec.components?.schemas?.ErrorEnvelope?.properties?.error?.properties ?? {};
for (const f of ['code', 'message', 'request_id', 'retryable', 'details']) {
  if (!(f in env)) fail('components', `ErrorEnvelope missing error.${f} (00 §9.2)`);
}
const det = env.details?.items?.properties ?? {};
for (const f of ['index', 'path', 'reason']) {
  if (!(f in det)) fail('components', `ErrorEnvelope error.details[] missing ${f} (00 §9.2)`);
}
const cl = spec.components?.schemas?.CursorList?.properties ?? {};
if (!('items' in cl) || !('next_cursor' in cl))
  fail('components', 'CursorList must have items + next_cursor (00 §9.1)');

// shared params must be referenced, not reinvented (only the tracing header is allowed inline)
const INLINE_PARAM_ALLOWED = new Set(['traceparent']);
// mutations document Idempotency-Key or are exempt — same list as the
// spectral evgIdempotency function (keep both in sync; README lists them too).
// Justifications: ci/token = every exchange mints fresh bearer credentials, never cached;
// events = per-event event_id dedupe (00 §9.4);
// pull-request = idempotent by (branch, commit) (00 §9.3); heartbeat =
// extends only the current epoch (00 §9.3); ingest-tokens/api-tokens/rotate = the
// response carries a one-time secret, and the replay store persists response bodies,
// so they are never replayed (02.4.1, 02.4.2, 02.4.4, 00 §5.7 S3); the auth routes of 02.3.1-T2 =
// the invite staging writes only a short-lived cookie (no resource), and the link surface is
// driven by one staged-link cookie that one confirmation spends, so a replay cannot write twice; the session
// routes of 02.3.2-T2 = revocation is a row state (`revoked_at` set once) and every answer is the same on a
// repeat, so a key could change nothing the second time — the admin all-sessions revoke is the same shape:
// a repeat finds no live row, answers the same 204 and writes no second audit row; the
// own-profile write of 02.3.1-T3 = the body sets one column to one of two values, so a replay would write the
// same state, and the `If-Match` version makes the retry that re-sends the already-applied version answer 412
// instead of applying twice; the retention upsert = a PUT that writes the same two windows for the same body,
// so a replay cannot create a second row or a different answer; tracker consent start creates only a
// pending consent, nothing connected, so a retry mints a fresh state; the tracker import preview writes nothing and
// the import upserts on the provider id and appends a version only for a changed body hash, so a replay adds nothing;
// the generation estimate takes the create body and writes nothing; service-identities answers a one-time private
// key and its revoke is a row state; agents/token mints a fresh credential from a single-use assertion.
const IDEM_EXEMPT = new Set([
  'post /ci/token',
  'post /projects/{p}/ingest-tokens',
  'post /projects/{p}/api-tokens',
  'post /projects/{p}/authoring/generations/estimate',
  // Content idempotent: the same tree writes no catalog or audit row.
  'post /projects/{p}/case-registrations',
  // Reads the case and environment a script is generated from; writes nothing.
  'post /projects/{p}/generated-scripts/context',
  'post /projects/{p}/authoring/reports/{r}/shares',
  'delete /projects/{p}/authoring/reports/{r}/shares/{s}',
  'post /ingest-tokens/{t}/rotate',
  'post /projects/{p}/tracker-connections/{provider}/authorize',
  'post /projects/{p}/tracker-connections/{c}/import-preview',
  'post /projects/{p}/tracker-connections/{c}/import',
  // A retry mints a fresh consent; the preview is a read with a body.
  'post /projects/{p}/tracker-connections/{c}/write-consent',
  'post /projects/{p}/tracker/issues/preview',
  'post /runs/{r}/events',
  'post /drafts/{d}/pull-request',
  'post /jobs/{j}/heartbeat',
  'post /projects/{p}/policies',
  'put /projects/{p}/retention',
  'put /projects/{p}/artifact-kind-policy/{kind}',
  'put /orgs/{o}/notification-preferences',
  'post /auth/invite-token',
  'post /auth/sign-up',
  'post /auth/magic-link/request',
  'post /auth/magic-link/verify',
  // The provider webhook is idempotent by event id: a replacement request would reuse it, so the replay is the
  // same event (204) and a different body under the same id is 409; no client-supplied key applies.
  'post /webhooks/email-provider',
  'post /auth/link/{provider}',
  'delete /auth/link/pending',
  'post /auth/link/confirm',
  'delete /api-tokens/{t}',
  'post /orgs/{o}/service-identities',
  'delete /service-identities/{s}',
  'post /agents/token',
  'post /hosted-workers/token',
  'delete /auth/sessions/{s}',
  'post /auth/sessions/revoke-all',
  'post /auth/users/{u}/sessions/revoke-all',
  'post /auth/logout',
  'post /dev/session',
  'patch /me',
  'post /projects/{p}/webhook-endpoints',
  'patch /projects/{p}/webhook-endpoints/{e}',
  'delete /projects/{p}/webhook-endpoints/{e}',
  'delete /projects/{p}/hosted-origins/{origin}',
]);
for (const { path, method, op } of ops) {
  for (const prm of op.parameters ?? []) {
    if (prm.$ref) {
      if (!prm.$ref.startsWith('#/components/parameters/'))
        fail('components', `${method} ${path}: param $ref '${prm.$ref}' is not a shared component`);
    } else if (!INLINE_PARAM_ALLOWED.has(prm.name)) {
      fail(
        'components',
        `${method} ${path}: inline param '${prm.name}' must be a shared component`,
      );
    }
  }
  // every response carries X-Request-Id (00 §9.1) — resolve one local ref hop
  for (const [code, resp] of Object.entries(op.responses ?? {})) {
    const resolved = resp?.$ref?.startsWith('#/components/responses/')
      ? spec.components.responses[resp.$ref.split('/').pop()]
      : resp;
    const hdrs = Object.keys(resolved?.headers ?? {});
    if (!hdrs.some((h) => h.toLowerCase() === 'x-request-id'))
      fail('components', `${method} ${path} response ${code} lacks X-Request-Id (00 §9.1)`);
  }
  if (MUTATIONS.includes(method)) {
    const params = (op.parameters ?? []).concat(spec.paths[path]?.parameters ?? []);
    const hasKey = params.some(
      (p) =>
        p &&
        (p.$ref === '#/components/parameters/IdempotencyKey' ||
          (p.in === 'header' && /^idempotency-key$/i.test(p.name ?? ''))),
    );
    if (!hasKey && !IDEM_EXEMPT.has(`${method} ${path}`))
      fail('idempotency', `${method} ${path} lacks Idempotency-Key and is not exempt (00 §9.1)`);
  }
}

// ---------- AC4: schema validity via ajv ----------
const ajv = new Ajv2020({ strict: false, allErrors: true });
addFormats(ajv);

const SCHEMA_DIRS = ['contracts/schemas', 'contracts/adapter'];
const loadSchema = (dir, f) => JSON.parse(readFileSync(join(ROOT, dir, f), 'utf8'));
const ex = (f) => JSON.parse(readFileSync(join(ROOT, 'contracts/examples', f), 'utf8'));
const compile = (schema, label) => {
  try {
    return ajv.compile(schema);
  } catch (e) {
    fail(label, `schema does not compile: ${e.message}`);
    return null;
  }
};

const evSchema = loadSchema('contracts/schemas', 'event-envelope.v1.json');
const evValidate = compile(evSchema, 'event-envelope');
const validEvent = ex('event.single.valid.json');
if (evValidate && !evValidate(validEvent))
  fail('event-envelope', `00 §9.4 example rejected: ${JSON.stringify(evValidate.errors)}`);
if (evValidate && !evValidate(ex('event-batch.valid.json')))
  fail('event-envelope', `valid batch rejected: ${JSON.stringify(evValidate.errors)}`);
const bigBatch = { events: Array.from({ length: 501 }, () => ({ ...validEvent })) };
if (evValidate && evValidate(bigBatch))
  fail('event-envelope', '501-event batch accepted (cap is 500, 00 §9.3)');
const badEvent = { events: [{ ...validEvent }] };
delete badEvent.events[0].event_id;
if (evValidate && evValidate(badEvent)) fail('event-envelope', 'event without event_id accepted');
const badKey = { events: [{ ...validEvent, execution_key: 'not-hex' }] };
if (evValidate && evValidate(badKey)) fail('event-envelope', 'non-hex execution_key accepted');
const badFinished = { ...validEvent };
delete badFinished.status;
if (evValidate && evValidate(badFinished))
  fail('event-envelope', 'test.finished without status accepted');

const capSchema = loadSchema('contracts/adapter', 'capability.v1.json');
const capValidate = compile(capSchema, 'capability');
const validCap = ex('capability.valid.json');
if (capValidate && !capValidate(validCap))
  fail('capability', `valid document rejected: ${JSON.stringify(capValidate.errors)}`);
const badCap1 = JSON.parse(JSON.stringify(validCap));
delete badCap1.supports.retry;
if (capValidate && capValidate(badCap1))
  fail('capability', 'document missing supports.retry accepted');
const badCap2 = { ...validCap, mode: 'bogus' };
if (capValidate && capValidate(badCap2)) fail('capability', 'mode=bogus accepted');
const badCap3 = { ...validCap, platforms: [] };
if (capValidate && capValidate(badCap3)) fail('capability', 'empty platforms accepted');

// ---------- AC6: schema dialect + naming ----------
const SNAKE = /^[a-z][a-z0-9_]*$/;
const UPPER_SNAKE = /^[A-Z][A-Z0-9_]*$/;
const LOWER_ENUM = /^[a-z][a-z0-9_.]*$/;

function walkSchema(node, file, trail) {
  if (!node || typeof node !== 'object') return;
  if (node.properties && typeof node.properties === 'object') {
    for (const name of Object.keys(node.properties)) {
      if (!SNAKE.test(name)) fail('naming', `${file}: property '${name}' is not snake_case`);
      walkSchema(node.properties[name], file, [...trail, name]);
    }
  }
  if (Array.isArray(node.enum)) {
    const prop = trail[trail.length - 1];
    for (const v of node.enum) {
      if (typeof v !== 'string') continue;
      if (prop === 'decision') {
        if (!UPPER_SNAKE.test(v))
          fail('naming', `${file}: decision enum '${v}' must be UPPER_CASE (00 §7)`);
      } else if (!LOWER_ENUM.test(v)) {
        fail('naming', `${file}: enum '${v}' (${prop ?? 'anonymous'}) must be lower_snake (00 §7)`);
      }
    }
  }
  for (const k of ['items', 'additionalProperties', 'if', 'then']) {
    if (node[k] && typeof node[k] === 'object') walkSchema(node[k], file, trail);
  }
  for (const k of ['$defs', 'definitions']) {
    if (node[k] && typeof node[k] === 'object')
      for (const sub of Object.values(node[k])) walkSchema(sub, file, trail);
  }
  for (const k of ['allOf', 'anyOf', 'oneOf']) {
    if (Array.isArray(node[k])) for (const sub of node[k]) walkSchema(sub, file, trail);
  }
}

// 04.7.1-T1.4 / 05.1.1-T1.1: every schema file is discovered the way both
// loaders discover it — recursively under contracts/schemas, contracts/adapter
// (so adapter/operations/*.v1.json is covered) and contracts/manifest — and
// its key is the file name without `.json`.
const SCHEMA_ROOTS = ['contracts/schemas', 'contracts/adapter', 'contracts/manifest'];

function* schemaFiles(relativeDirectory) {
  const entries = readdirSync(join(ROOT, relativeDirectory), { withFileTypes: true }).sort(
    (a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0),
  );
  for (const entry of entries) {
    const relative = `${relativeDirectory}/${entry.name}`;
    if (entry.isDirectory()) yield* schemaFiles(relative);
    else if (entry.name.endsWith('.json')) yield relative;
  }
}

const refs = []; // { file, ref }
function collectRefs(node, file) {
  if (!node || typeof node !== 'object') return;
  if (typeof node.$ref === 'string') refs.push({ file, ref: node.$ref });
  for (const value of Object.values(node)) {
    if (Array.isArray(value)) for (const item of value) collectRefs(item, file);
    else if (value && typeof value === 'object') collectRefs(value, file);
  }
}

const schemaKeys = new Set();
for (const root of SCHEMA_ROOTS) {
  if (!existsSync(join(ROOT, root))) continue;
  for (const relative of schemaFiles(root)) {
    const file = basename(relative);
    if (!/\.v\d+\.json$/.test(file))
      fail('dialect', `${relative}: schema filename must carry a .vN version suffix`);
    const schema = JSON.parse(readFileSync(join(ROOT, relative), 'utf8'));
    if (schema.$schema !== 'https://json-schema.org/draft/2020-12/schema')
      fail('dialect', `${relative}: $schema '${schema.$schema}' is not JSON Schema 2020-12`);
    if (typeof schema.$id !== 'string' || !schema.$id.includes(file))
      fail('dialect', `${relative}: $id must reference its .vN filename (got '${schema.$id}')`);
    schemaKeys.add(basename(file, '.json'));
    walkSchema(schema, relative, []);
    collectRefs(schema, relative);
  }
}

// A schema may address a sibling only by its canonical URI
// (urn:evidgate:contract:<key>, the same address the loaders register in their
// in-memory registry); anything else would need file-system or network
// resolution, which both runtimes turn off.
for (const { file, ref } of refs) {
  if (ref.startsWith('#')) continue;
  const target = /^urn:evidgate:contract:([^#]+)(#.*)?$/.exec(ref);
  if (!target) {
    fail(
      'ref',
      `${file}: '$ref: ${ref}' is neither a local pointer nor a urn:evidgate:contract:<key> address`,
    );
  } else if (!schemaKeys.has(target[1])) {
    fail('ref', `${file}: $ref '${ref}' names no loaded contract schema key ('${target[1]}')`);
  }
}

// AC6 also applies to every schema inside openapi.yaml: component schemas and
// inline request/response/parameter schemas (header *names* are exempt — the
// walk only inspects property names and enum values inside schema subtrees).
const specSchemas = [];
for (const [name, s] of Object.entries(spec.components?.schemas ?? {}))
  specSchemas.push([`components.schemas.${name}`, s]);
for (const { path, method, op } of ops) {
  for (const prm of op.parameters ?? []) {
    const resolved = prm.$ref?.startsWith('#/components/parameters/')
      ? spec.components.parameters[prm.$ref.split('/').pop()]
      : prm;
    if (resolved?.schema)
      specSchemas.push([`${method} ${path} param ${resolved.name}`, resolved.schema]);
  }
  const rb = op.requestBody?.content?.['application/json']?.schema;
  if (rb) specSchemas.push([`${method} ${path} requestBody`, rb]);
  for (const [code, resp] of Object.entries(op.responses ?? {})) {
    const resolved = resp?.$ref?.startsWith('#/components/responses/')
      ? spec.components.responses[resp.$ref.split('/').pop()]
      : resp;
    const s = resolved?.content?.['application/json']?.schema;
    if (s) specSchemas.push([`${method} ${path} response ${code}`, s]);
  }
}
for (const [label, schema] of specSchemas) walkSchema(schema, `openapi.yaml ${label}`, []);

// ---------- report ----------
if (errors.length) {
  for (const e of errors) console.error(e);
  process.exit(1);
}
console.log(
  `check-contract-conventions: ${ops.length} operations, ${EXPECTED.length} §9.3 rows, conventions OK`,
);
