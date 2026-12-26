# Secret reference and resolution review

Owner: 11.3.1-T1.1 (task [11.3.1](../../plans/features/11-security-compliance/11.3.1-secrets-never-leave-a-reference-acceptance.md), AC1, AC2, AC3, AC4). This page records what the code on `develop` at `46f8c2fb4` does with every secret the platform handles: where a value lives, how it gets in, how it dies, which audit row it leaves and where a plaintext copy could escape the process. The feature plan was written before the code; nothing here is copied from it.

Legend: `file:line` = read in this worktree at `46f8c2fb4` · `[OPEN]` = not settled, with a receiver · **F-n** = a finding (§8) · `[DECISION]` = owner decision on 2026-12-26.

Method: symbol discovery went through the codebase-memory graph (`search_graph`, `search_code`, `check_index_coverage`). The graph holds `develop` one merge behind this base and does **not** index `migrations/`; it also returned nothing for the Data Protection call sites in `src/`. Those two gaps were read directly (`rg`, ranged reads) and every cited line was re-read in the worktree.

Out of scope here (other tasks): CI and upload secret scanning, redaction at source, key rotation features, any migration. Key lifecycle detail (ring, peppers, signing keys) is the key-lifecycle review's job; this page only points at it.

## 1. Result in one screen

- **The server never resolves a customer's `secret_ref`.** It stores the reference text, checks its shape, copies it into a job spec and hands it to the agent. The agent reads the value from its own environment variable or file (§2). There is no `secret_ref` table, no resolver and therefore no `secret_ref.resolved` event. [DECISION] AC3 is rewritten around the events that do exist (§5).
- **Every server-held secret is stored as a keyed hash, a SHA-256 digest, a public key or Data Protection ciphertext.** No class stores a plaintext column (§3), with one exception: the Data Protection ring itself, whose keys sit unencrypted in `data_protection_key.key_xml` (F-7). The ciphertext classes (platform settings, tracker tokens, webhook signing secrets, sealed invite tokens) are recoverable by the server because it has to use them, all under one key ring (§3.9).
- **Plaintext is returned exactly once** by the routes that mint a credential, never from an idempotency record, and never from a read route (§3, column "Enters").
- **Nine findings** (§8). None is a confirmed plaintext leak. The weightiest are: the signing secret of a webhook endpoint can be neither rotated nor erased (F-3); the Data Protection ring sits unencrypted in the same database as the ciphertext it protects (F-7, owned by the key review); eight `tracker.connection.*` and the two `api_token.*` audit actions were written but missing from the audit catalogue (F-1, F-2; added in the same change as this review, rows 117-127).

## 2. The customer `secret_ref` chain

| Step | What the code does | Evidence |
|---|---|---|
| 1. Declare | `POST /v1/projects/{p}/environments/{e}/revisions` takes `secret_refs` (optional string array). Permission `environment:write`; audit `environment_revision.create`. | `OrchestratorEndpoints.cs:82`; `EnvironmentRevisions.cs:44-45` |
| 2. Validate | Each entry must be the wire shape `secret:` + 1-64 of `[A-Za-z0-9_.-]` (`SecretShape.IsReference`), must not look like a value (`SecretNameLooksLikeValue`: over 40 characters, a token prefix, or 16+ characters with no `_`) and must not pass `ValueLooksSecret`. A failure answers `secret_value_detected` with the JSON pointer `/secret_refs/{i}`, never the text. | `EnvironmentRevisionRules.cs:70-82`; `SecretShape.cs:49-59,334-336` |
| 3. Store | `environment_revision.secret_refs text[]`, sorted and de-duplicated, at most 64, one regex CHECK that repeats the wire shape. The revision is immutable and hashed. | `0024_orchestration_environment.sql:48,63-66`; `EnvironmentRevisionRules.cs:93-101`; `OrchestratorSql.cs:61-63` |
| 4. Copy | A job spec carries the revision's references. A spec reference must pass the same value test and must be declared by the revision (`secret_ref_undeclared`) and unique (`secret_ref_duplicate`). | `JobSpecRules.cs:133-137,172-183`; `JobSpecSql.cs:15`; `JobSpecWriter.cs:54` |
| 5. Hand over | The agent claims the job (`POST /agents/jobs/claim`, permission `job:claim`, audit `JobAudit.Claim`) and receives the spec with references only. | `ClaimJobCommand.cs:24,37-38`; `Evidgate.Modules.Orchestrator.Contracts/JobSpec.cs:19,38`; `OrchestratorEndpoints.Jobs.cs:22` |
| 6. Resolve | **On the customer's machine.** The agent's own `evidgate-agent.yaml` maps each secret name to one environment variable or one file; the job's `secret:<name>` is looked up there, read, length-checked and registered with the agent's redactor before any job text is logged. A missing mapping, an unset variable, a refused file or a value shorter than the redactor can mask refuses the job (`secret_unavailable`). | `packages/evidgate-agent/src/secrets.ts:57-83`; `packages/evidgate-agent/src/config.ts:107-126`; `runJob.ts:73-74` |
| 7. Report | The agent's refusal log carries the reference name and a problem code, never the value. Artifacts of a job that holds secrets are uploaded `sensitive`. | `runJob.ts:73`; `collect/collect.ts:114`; `jobRunner.ts:193-194` |

What the server therefore **knows**: reference names, who declared them and when. What it **validates**: shape, name-is-not-a-value, declared-before-used. What it **never does**: fetch, cache, derive from or audit a value. The validation is a heuristic (`SecretShape.cs:7-12` says so): a real secret typed as a plausible-looking reference name is the residual risk, and the reference text then sits in `environment_revision.secret_refs` and in every job spec that copies it (F-9 records the missing guard rail).

Two things the plan implied that are not so: (a) `catalog` git `webhook_secret_ref` existed (`0106_*.sql:29,51-52`) but its table `git_repo_binding` was dropped by the GitHub removal (`0137_github_app_removal.sql:98`); (b) the only `secret_ref`-named column left is `environment_revision.secret_refs`.

Platform-side secret resolution does exist and is separate: `ISecretProvider` reads the platform's own environment-injected secrets by name from `SecretNames.All` (27 names, `SecretNames.cs:121-150`); a name outside the list is refused. That is §4.

## 3. Secrets the server holds in the database

Columns: **Lives** = `table.column`, form. **Enters** = route or command, permission, whether plaintext comes back. **Dies** = revoke/rotate/delete path, effect, latency. **Audit** = action, `file:line`, what can reach the row. **Leak sites** = places a plaintext could leave the process, as reviewed.

### 3.1 Platform setting secrets (AI provider key, sign-in client secrets, mail provider key)

| | |
|---|---|
| Lives | `platform_secret_version.ciphertext`, Data Protection ciphertext sealed under purpose `Evidgate.PlatformSettings.Secret.v1` chained with group, slot and version id (`0162_identity_platform_settings.sql:88`; `PlatformSecretProtector.cs:10-19`). Slots: `ai.provider_key` (`AiSettingsContract.cs:7,16`), `signin.google` / `signin.entra` `client_secret` (`SignInSettings.cs:16-19,78`), `mail.provider` (`MailProviderSettings.cs:17,73`). `platform_setting_revision.changed_secrets` lists slot names and version ids only. |
| Enters | `PUT /internal/operator/settings/{group}` with `If-Match` = revision id and body `{fields, secrets}` (`PlatformSettingsOperatorRoutes.cs:18,36`); operator ingress, hidden from OpenAPI; permission `RequireOperatorSettingsPublish`; a sign-in younger than 15 minutes when a secret is sent (`PlatformSettingsAdministration.cs:119-125`). The group check may first send the new secret to its provider (`:127-130,295-322`); a failure logs the exception type only (`:376-378`). **Plaintext is never returned**: `ViewOfAsync` answers `{rotated, at}` per slot (`:329-349`). |
| Dies | Replace only: publish a new value. The superseded version is read until the hourly task `platform_secret.retire` (cron `20 * * * *`) nulls its ciphertext after 1 hour; a staged version never published goes the same way (`PlatformSecretRetireTask.cs:21-29`; `0162:506-541`). The active version is never erased and a publish cannot drop a slot (F-4). |
| Audit | `platform_setting.bootstrap` (`0162:268`), `platform_setting.secret.stage` (`0162:310`), `platform_setting.publish` (`0162:416`, one per revision, `0162:227-228`) into `platform_operator_audit`; `platform_secret.retire` into `platform_sweep_audit` (`0162:537`). No value, hash or ciphertext is in a row. All four are catalogued: `audit-taxonomy.md:186`. These rows have no organization, so `GET /v1/orgs/{o}/audit` never shows them. `evidgate.platform_secret_read` is not audited (`0162:569`, F-5). |
| Leak sites | The reader failure log passes the group and the exception object (`PlatformSettingsReader.cs:130-135`; `[OPEN]` O-2: whether such an exception message can carry key text); `PlatformSettingsCandidate.ToString` prints the type name. Existing proof: `AiSettingsSecretLeakTests.cs:13,57,93`, `MailSettingsLeakTests.cs:16`, `MailSettingsLeakTelemetryTests.cs:15`. |

The same AI key can also arrive as the environment secret `EVIDGATE__HEALING__LLM__APIKEY` (`SecretNames.HealingLlmApiKey`; inventory store `secret-store`). Containing a leaked AI key needs both: the environment value and the published value (F-4).

### 3.2 Tracker credentials (Jira Cloud, Linear)

| | |
|---|---|
| Lives | `tracker_connection.access_token_cipher`, `refresh_token_cipher` (`0139_tracker_connection.sql:31-32`), sealed under `Evidgate.Trackers.Token.v1.jira_cloud\|linear` (`TrackerTokenProtector.cs`); `tracker_oauth_state.pkce_verifier_cipher` (`0139:153`, purpose `Evidgate.Trackers.Pkce.v1`) and `state_hash` (`0139:151`). The app role can `SELECT` the cipher columns (`0139:13-17`, F-6). |
| Enters | `POST /v1/projects/{p}/tracker-connections/{provider}/authorize` (`AuthoringTrackerEndpoints.cs:28`) then the browser returns to `GET /v1/tracker-connections/{provider}/callback` (`:33`); permission `project:write` on the connect (`TrackerCallbackCommands.cs:128`). The user types no token: the code is exchanged server-side (`TrackerProviderClient.cs:112,158`, bounded body). Write consent: `POST\|DELETE .../{c}/write-consent` (`AuthoringTrackerIssueEndpoints.cs:30,35`). No route returns a token (`AuthoringTrackerDtos.cs:15`). |
| Dies | `DELETE /v1/projects/{p}/tracker-connections/{c}` (`AuthoringTrackerEndpoints.cs:42`) sets state `disconnected` and nulls both ciphers in the same statement, effect immediate (`TrackerConnectionSql.cs:157-161`). A refresh failure or revoked consent does the same (`MarkNeedsReauth`, `TrackerConnectionSql.cs:219-236,311-312`). Spent consent states: `evidgate.tracker_consent_sweep` deletes them a day past expiry (`0143_tracker_sync.sql:178-190`, called from `TrackerSyncSweepTask.cs:153`); the migration comment `0139:190-192` saying no job does is stale (F-6). |
| Audit | `tracker.connection.authorize` (`AuthorizeTrackerConnectionCommand.cs:37`), `.consent_take` (`TrackerCallbackCommands.cs:54`), `.connect` (`:127`, metadata provider and outcome only), `.disconnect` (`DisconnectTrackerConnectionCommand.cs:31`), `.write_authorize\|write_enable\|write_withdraw` (`TrackerWriteConsentCommands.cs:69,140,216`), `.needs_reauth` (`TrackerSyncJob.Unit.cs:319`, `TrackerTokenSource.cs:213`). Catalogued at `audit-taxonomy.md` rows 119-126 (added with this review, F-1). |
| Leak sites | The callback query carries `code` and `state`; the server span loses the query for this route (`LoginTraceRedaction.cs:31,51-66`; test `LoginTraceRedactionTests.cs`). `TrackerToken.ToString` prints the type name (`ITrackerProviderClient.cs:15`); the protector throws without echoing plaintext. No log template in `TrackerProviderClient.cs` names a token. Existing canary proof: `TrackerCallbackEndpointTests.World.cs:91` (access, refresh and client secret). |

### 3.3 Webhook endpoint signing secrets

| | |
|---|---|
| Lives | `webhook_endpoint.secret_ciphertext`, `secret_hint` (last 4 characters), `secret_version` (`0131:19-21`); sealed under `Evidgate.Policy.Webhooks.EndpointSecret.v1`; secret is `whsec_` + 32 random bytes (`WebhookSecretProtector.cs:14`). |
| Enters | `POST /v1/projects/{p}/webhook-endpoints` (`WebhookEndpointRoutes.cs:29`), permission `webhook:write`. **Plaintext is returned once** in the 201 with `Cache-Control: no-store` (`RegisterWebhookEndpoint.cs:144`; `WebhookEndpointRoutes.cs:72`); the command is deliberately not idempotent so no record stores it (`RegisterWebhookEndpoint.cs:21`). List and get return `secret_hint` (`WebhookEndpointDtos.cs:9,20,44`), a 4-character derivative that is accepted. |
| Dies | `DELETE .../webhook-endpoints/{e}` is a soft delete (`state='deleted'`, `deleted_at`, `WebhookEndpointSql.cs:74-79`); the table is immutable by trigger, so the ciphertext is never erased (`0131:122,155`). `secret_version` has no writer and there is no rotate route (F-3). A deleted endpoint never delivers. |
| Audit | `webhook_endpoint.create\|update\|delete` (`RegisterWebhookEndpoint.cs:36`), catalogued at `audit-taxonomy.md:334-336`, note "never the URL or the signing secret" at `:380`. |
| Leak sites | Delivery unseals at send time (`WebhookDeliveryHandler.cs:128`), a `CryptographicException` returns `SecretUnreadable` (`:132`) with no text. The signature header is a digest. Existing proof: `WebhookEndpointTests.cs:45-75` (list, read, ciphertext column, `audit_log`) and the route-level canary suite (§6.1); the delivery path in the Worker is `[OPEN]` (O-1). |

### 3.4 Ingest tokens and API tokens (project machine credentials)

| | Ingest token (`egt_<prefix>_<secret>`) | Project API token |
|---|---|---|
| Lives | `ingest_token.token_hmac` + `pepper_version` + public `prefix` (`0018_identity_ingest_token.sql:19-20`); HMAC-SHA256 under the CI pepper | `api_token.token_hmac` + `pepper_version` (`0083:70-71`), same pepper |
| Enters | `POST /v1/projects/{p}/ingest-tokens` (`CiAdminEndpoints.cs:30`), permission `ingest_token:write`, plaintext in the 201 once (`IngestTokenCommands.cs:158`); rotate `POST /ingest-tokens/{t}/rotate` returns the successor once | `POST /v1/projects/{p}/api-tokens` (`ApiTokenEndpoints.cs:41`), permission `api_token:write`, plaintext once, create is not response-replayed (`CreateApiToken.cs:25`) |
| Dies | `DELETE /v1/ingest-tokens/{t}` sets `revoked_at` immediately (`IngestTokenCommands.cs:321-334`); rotation keeps the predecessor 24 h (`:207`) and a delete cuts it. No default or maximum expiry (`ingest-token-review.md` §2.3). A minted `ci_producer` JWT (at most 60 min, `CiAuthOptions.cs:33-34`) cannot be revoked (§2.4 of that review). | `DELETE /api-tokens/{t}` (`ApiTokenEndpoints.cs:49`); every token expires, at most 365 days (`ApiTokenOptions.cs:20`) |
| Audit | `ingest_token.create\|rotate\|revoke` (`IngestTokenCommands.cs:101,195,299`), catalogued rows 25-27; "the secret is never in the row". `ingest_token.exchange` row 11. | `api_token.create` (`CreateApiToken.cs:77`), `api_token.revoke` (`RevokeApiToken.cs:26`): catalogued at rows 117-118 (added with this review, F-2). `api_token.use_denied` row 100 is. |
| Leak sites | Token travels in the body of `POST /v1/ci/token` and the `Authorization` header, never a URL. Idempotency: ingest create, rotate and API create are not `IIdempotentCommand`, so the stored response body cannot hold a plaintext (`IdempotencyBehaviour.cs:104-110`); revoke is idempotent and returns 204 (`IngestTokenCommands.cs:296`). Reviewed in depth in [ingest-token-review.md](ingest-token-review.md). Existing proof: `CiAuthTests.IngestTokens.cs:17-45`, `CiAuthTests.cs:55-70`, `ApiTokenTests.cs:43-80`, `ApiTokenQaTests.cs:222` (list, row, audit); logs, spans and error bodies are `[OPEN]` (O-1). |

### 3.5 Sessions, invites, magic links, report shares

| Class | Lives | Enters | Dies | Audit | Leak sites |
|---|---|---|---|---|---|
| Browser session cookie | `session.cookie_hmac` + `pepper_version` (`0042:72-73`); cookie `__Host-` prefixed, value never stored | Login (`auth.login`, `IdentityAuditWriter.cs:89`) or dev sign-in `POST /v1/dev/session` (`DevSessionEndpoints.cs:93`, needs `DevLoginSecret`, constant-time compare, route unmapped while unset) | `POST /v1/auth/logout`, `DELETE /v1/auth/sessions/{s}`, `POST /v1/auth/sessions/revoke-all` (`SessionEndpoints.cs:101-120`), admin revoke; idle 28 800 s, absolute 604 800 s (`SessionOptions.cs:71,78`); rows hard-deleted 30 days after the last deadline by `SessionCleanupTask` | Admin revoke only: `auth.session_revoke_admin` (taxonomy row 65; route `AdminSessionEndpoints.cs:22`). A member revoking their own session writes no row (accepted: own action). | Cookie value is a `__Host-` name; the redactor masks cookie headers (`LogRedactionPipelineTests.cs:63-76`) |
| Invite token (`evgi_`) | `membership.invite_token_hash`, `invite_secret_prefix`, `invite_pepper_version` (`0011:63-64`, `0043:90,132`) | `POST /v1/orgs/{o}/memberships` and `.../{m}/resend`, permission `membership:write`; plaintext in the response once, carried outside the command result so an idempotency replay returns `invite_token: null` (`InviteIssuedView.cs:7-26`) | `.../{m}/cancel-invite` (`MembershipEndpoints.cs:74`); 7 days default (`InviteLifetime.cs:16`) | `membership.invite`, `invite_resend`, `invite_cancel` (taxonomy rows 18-20) | Mail job payload is ids only (`InviteNotifications.cs:14,51-56`); the staged cookie is sealed (`InviteTokenCookie.cs`) |
| Sealed invite token | `invite_mail_secret.sealed_token` under `Evidgate.Identity.InviteMailSecret.v1` + org + membership (`0166:157`; `InviteMailSecrets.cs:21,102`) | Written with the invite while mail is on | Deleted when its notification finishes (`InviteMailSecrets.cs:93-100`; `NotificationSendHandler.cs:170`) and by trigger when the invite leaves `pending` or its hash changes (`0166:191-204`) | None of its own | Opens to plaintext while the ring is intact (§3.9) |
| Magic-link token | `magic_link_challenge.token_hmac`, `browser_hmac`, `pepper_version` (`0167:39-41`); `magic_link_throttle.email_hmac` (`0167:64`) | `POST /v1/auth/magic-link/request` (always 202) and `/verify` (`MagicLinkEndpoints.cs:61,68`); the link is mailed through an in-memory queue, never stored (`MagicLinkMailDispatcher.cs:9-14`) | Single use; 15-minute browser cookie (`MagicLinkCookie.cs:16`) | `auth.magic_link_requested` (taxonomy row 102) | Token travels in a POST body, not a URL |
| Report share token | `test_report_share.token_hmac` + `pepper_version` (`0144:36-37`) | `POST /v1/projects/{p}/authoring/reports/{r}/shares`, permission `project:write`; plaintext once; default 30, maximum 90 days (`TestReportShareCommands.cs:50,53`) | `DELETE .../shares/{s}` (`AuthoringReportShareEndpoints.cs:50`) | `authoring.report.share.create\|revoke` (`TestReportShareCommands.cs:38,174`; rows 75-76), no token, prefix or hash | Public read takes the token in a header, not a URL (`SharedReportEndpoints.cs:25,62`); answers carry no-store, no-referrer (`ReportShareEndpointFilter.cs:9`) |

### 3.6 Agent and hosted-worker identity keys

| | |
|---|---|
| Lives | `service_identity.public_key` (DER SPKI, 91 bytes, `0195:30,46`); `hosted_worker.public_key` (`0209:30`). The server holds the **public** key only. `agent_token_issue` remembers each assertion id once. |
| Enters | `POST /v1/orgs/{o}/service-identities` (`ServiceIdentityEndpoints.cs:35`), permission `service_identity:write`; the 201 carries the enrolment bundle with the private key once (`CreateServiceIdentity.cs:25-26`, `ServiceIdentityDtos.cs:59-66`); the bundle's `ToString` omits the key (`:68-73`). Rotate (`ServiceIdentityEndpoints.cs:48`) is idempotent but the key bundle is `[JsonIgnore]` and never printed (`RotateServiceIdentity.cs:36-41`). Hosted workers: operator route, `Cache-Control: no-store` (`HostedWorkerOperatorRoutes.cs:32-40`). Tokens: `POST /v1/agents/token` exchanges a signed assertion for a 15-minute HS256 token (`AgentTokens.cs:26`, `MintAgentToken.cs:29`). |
| Dies | `DELETE /v1/service-identities/{s}` is immediate and final; every request re-reads the row, so a minted token stops working at once (`RevokeServiceIdentity.cs:24-25`; `AgentAuthenticator.cs:44-46`). Rotate keeps the old key for 0-4320 minutes (default 1440). Operator `POST .../service-identities/revoke-all` and hosted `.../revoke` (`HostedWorkerOperatorRoutes.cs:40`). Identities expire within 8760 hours (`0195` check). |
| Audit | `service_identity.create\|revoke\|rotate\|token_mint` and `service_identity.revoke_all` (taxonomy rows 109-113); `hosted_worker.create\|revoke` go to `platform_operator_audit` (`0209:327,410`), named in the taxonomy's staff note (F-1). No key material in any row. |
| Leak sites | Private key is shown once, never stored. The derived HS256 key comes from the CI signing key (`DerivedTokenSigner.cs:22-30`): an agent-token key leak is a CI signing key leak (key review). |

### 3.7 Operator sessions

`platform_operator_session.token_hash` is a 32-byte HMAC of a random token under the **session pepper**, domain-separated by `operator-session:` (`0154:89`; `OperatorSessions.cs:40,99,160-165`), so a session pepper change also ends staff sessions. Entry: the staff OIDC sign-in with `OperatorClientSecret` (env; routes `OperatorSessionEndpoints.cs:26-29`). Death: sign-out, operator disable and rotation. Audit: `operator.sign_in`, `operator.sign_out`, `operator.sign_in.refused`, `operator.session.ended_disabled|ended_rotated` into `platform_operator_audit` (`0154:200,313,325,342,418`), named in the taxonomy's staff note (F-1). No plaintext column exists.

### 3.8 Rate-limit and replay keys (hashes of attacker-chosen input)

`rate_limit_window.key_hash` (`0110:39`), `login_state_replay.state_hash` (`0100:49`), `tracker_oauth_state.state_hash` (`0139:151`), `producer_slot.bound_token_jti` (`0029:61`). These hold digests or ids, not secrets.

### 3.9 Plaintext the server can recover on purpose

Four classes are Data Protection ciphertext the server opens to use: platform setting secrets (§3.1), tracker tokens and the PKCE verifier (§3.2), webhook signing secrets (§3.3) and the sealed invite token (§3.5, until its mail is finished). Whoever holds the ring and a database copy can open all of them (F-7). Every other class is one-way (HMAC, digest) or public key only.

## 4. Platform secrets injected from the environment

`infra/secrets-inventory.json` lists 39 names; all but four have `store: env-injection` (`HealingLlmApiKey` and the three notification secrets say `secret-store`, while the `open` array records that no managed store exists yet, `store-secret-store`). 27 are resolved through `ISecretProvider` (`SecretNames.cs:85-114`); 12 are dev-stack or bootstrap values read by compose or scripts only.

| Group (inventory names) | Class | Rotation, death | Runbook |
|---|---|---|---|
| Database connection strings (`DATABASE`, `TASKS__SWEEP`, `TASKS__WORKER`, `OPERATOR`, `OPERATOR__DATA`, `MIGRATOR`) | Env, 180 days | Change the role password and the variable, restart | `key-rotation.md` §2.5 |
| `CI__SIGNINGKEY`, `CI__PEPPER`, `CI__PREVIOUSPEPPER` | Env, 365 days; signing key is restart-only | Pepper rotation uses the previous slot; the signing key also derives agent and hosted-worker tokens | §2.3, §3.1 |
| `SESSION__PEPPER`, `INVITE__PEPPER`, `MAGICLINK__PEPPER`, `NOTIFICATIONS__SUPPRESSIONPEPPER` | Env, 365 days | Previous-pepper slot where one exists (session); otherwise outstanding links die | §3.2, §3.3, §3.5 |
| `OIDC__GOOGLE\|ENTRA__CLIENTSECRET`, `TRACKERS__JIRACLOUD\|LINEAR__CLIENTSECRET`, `OPERATOR__CLIENTSECRET` | Env client secrets, 365 days; the sign-in pair can be overridden by a published platform setting (§3.1) | Provider console, then variable | §2.6; `operator-sign-in.md` |
| `HEALING__LLM__APIKEY`, `NOTIFICATIONS__RESENDAPIKEY`, `NOTIFICATIONS__RESENDWEBHOOKSECRET` | Env, 180 days; the AI and mail keys can also be published (§3.1) | Provider console, then variable | `healing-llm-provider.md`; `notification-email.md` |
| `OBJECT__ACCESSKEY\|SECRETKEY`, `VIEWER__KEY`, `VIEWER__PREVIOUSKEY` | Env, 365 days | Previous-key slot for the viewer | §2.6, §2.10 |
| `DEVLOGIN__SECRET`, `DEV_TOKEN` and the dev-stack passwords | Dev only; `DEV_TOKEN` is deliberately not in `SecretNames.All` and is only printed by `seed-dev --with-token` (`SecretNames.cs:90-94`) | Re-run the dev stack | `environments.md` |

Resolution of these names is audited nowhere and need not be: they are read at start-up or at send time from the process environment (`SecretProviderBootTests.cs`, `SecretProviderQaTests.cs`). `[OPEN]` the inventory rows still carry `lastRotated: null`; receiver 10.7.1-T4.2 drill.

## 5. Audited events for server-held secrets (AC3, as it is)

| Event | Written by | Catalogued | Carries |
|---|---|---|---|
| Platform setting published (includes a secret slot) | `platform_setting.secret.stage` + `platform_setting.publish` (`0162:310,416`), `platform_operator_audit` | Yes, `audit-taxonomy.md:186` (paragraph, no table row) | group, revision, slot names; never value, hash or ciphertext |
| Project AI key set | **Does not exist.** The project AI settings command holds no key (`SaveAiSettingsCommand.cs`; `authoring.ai_settings.update` records a settings version). The provider key is platform-level (above). | `authoring.ai_settings.update` is catalogued at row 126 | n/a |
| Tracker credential set | `tracker.connection.connect` (`TrackerCallbackCommands.cs:127`) | Yes, rows 119-126 | provider, outcome |
| Webhook signing secret created | `webhook_endpoint.create` | Yes, `audit-taxonomy.md:334` | endpoint id; never URL or secret |
| Ingest and API tokens created, rotated, revoked | `ingest_token.*`; `api_token.create\|revoke` | Yes; API rows 117-118 | ids |
| Agent identity | `service_identity.*` | Yes (rows 109-113) | ids |
| Hosted worker identity | `hosted_worker.create\|revoke` (`0209:327,410`), `platform_operator_audit` | Named in the staff note | ids |
| Reference resolved | **None, by design**: the server never resolves a reference (§2) | n/a | n/a |

A completeness check ran over every `[AuditedAction("…")]` and `audit.Record("…")` literal in `src/` (150 names) against the catalogue; 51 are missing. Ten are secret-relevant (eight `tracker.connection.*`, two `api_token.*`: F-1, F-2); the other 41 (authoring, catalog, manual runs, tracker sync and issues, hosted origins, usage, retention, healing) are one catalogue drift for the taxonomy owner. Actions written only by SQL definers are outside that check; `operator.*` and `hosted_worker.*` were checked by hand. The ten secret-relevant rows and a note for the definer actions were added with this review; the other 41 are still missing.

## 6. Plaintext leak-site review

| Site | Result | Evidence |
|---|---|---|
| Logs: redaction layer | Erases values whose **key** names a secret and known token shapes; it cannot hide a bare secret that is the whole message (`SecretRedactor.cs` header comment). A code path that interpolates a secret into prose is therefore not covered by the layer. | `Observability/Redaction/`; `LogRedactionPipelineTests.cs:63-76` |
| Logs: templates | A pattern search over single-line `Log*(…)` and `[LoggerMessage]` templates in `src/` for placeholders naming a token, key, secret, password, pepper or cookie finds three; each carries a name or an id, not a value (`ConfigurationKey`, `TokenId`, `BillingKey`). Templates split over lines are not covered by the search. | `PlatformSettingsReader.cs:267`; `ApiTokenVerifier.cs:140`; `UsageLedgerStore.Conflicts.cs:180` |
| Spans | Login, operator and tracker callbacks lose `url.query`/`url.full`/`http.url`; report viewer URLs are redacted by `ViewerTraceRedaction`. Share and invite tokens travel in a header or a body. | `LoginTraceRedaction.cs:31,51-66`; `ApiHost.cs:104-112` |
| Metric labels | Labels come from route templates and fixed enums; the library histogram labels by template, not URL. | `ApiHost.cs:118-120`; `MetricCardinalityTests.cs` |
| Outbox and task payloads | Invite mail payload is ids and version (`InviteNotifications.cs:51-56`); `task.last_error` masks secret-shaped text, first line only, 1 000 characters (`TaskErrorText.cs`); the platform-setting scan finds no marker in `outbox` (`AiSettingsSecretLeakTests.cs:57`). | cited |
| Error `details` | Validation failures answer a JSON pointer and a code (`secret_value_detected`), never the text (`EnvironmentRevisionRules.cs:79`). A refused platform check answers `settings_check_failed` with the slot and a code (`AiSettingsGroups.cs:114-189`; `AiProviderKeyCheck.cs:19-24`: "nothing the provider answers is kept or repeated"). | cited |
| Idempotency records | A mutation that returns a plaintext must not be `IIdempotentCommand`, or must keep the secret out of the stored result. Today: invite (carrier), service-identity rotate (`[JsonIgnore]`), the rest not idempotent. **No automated test fails if a new idempotent command returns a secret** (F-9). | `IdempotencyBehaviour.cs:104-110`; `InviteIssuedView.cs:12-21`; `RotateServiceIdentity.cs:36-41` |
| Process memory and DTO printing | `ToString` of `HealingProviderCredential`, `TrackerToken`, `EnrolmentBundle`, `MintAgentTokenCommand`, `RotatedServiceIdentityResult` omit the value. | `AiSettingsContract.cs:32`; `ITrackerProviderClient.cs:15`; `ServiceIdentityDtos.cs:68-73`; `MintAgentToken.cs:24-25`; `RotateServiceIdentity.cs:45-60` |

No confirmed plaintext leak site was found in the paths read. What is **not** proven is listed as `[OPEN]` in §7.

### 6.1 Canary proof that exists today

`tests/Hosts.IntegrationTests/SecretCanary/` boots one API host in the production composition, plants a synthetic value for each of 16 route-reachable classes (`CanaryModel.cs`, `CanaryClasses.Required`) and for the configurable environment secrets, then looks for it in every text, JSON and `bytea` column (audit and outbox included), logs, spans, metric tags, answer bodies and headers, and the organization audit feed (`SecretCanaryLeakTests.cs`). The one exemption is the answer that issues a generated secret.

What it does not cover:

- **Environment names it cannot plant**, each with its reason in `CanaryEnvironment.NotReachable`: the Entra and Jira client secrets (same code path as the Google and Linear ones), object store keys, the sweep and migrator connection strings, `EVIDGATE_DEV_TOKEN` and the dev-stack passwords and keys. The dev-login secret is neither configured nor scanned: its route is mapped only in a Development host.
- **Worker-side paths**, since no Worker runs: webhook delivery, notification mail dispatch (the magic link goes to a fake mail seam), tracker token refresh and AI generation with the provider key.

The older per-class tests assert narrower sets of surfaces:

| Class | Surfaces asserted | Test |
|---|---|---|
| Platform settings | responses, every column, audit, outbox, logs, telemetry | `AiSettingsSecretLeakTests.cs:13,57,93`; `MailSettingsLeakTests.cs:16` |
| Invite token | logs, traces, metrics, database scan | `InviteMailTests.Boundaries.cs:210-295` |
| Magic link | tables, audit, logs, metric tags, traces | `MagicLinkHttpRedactionTests.cs:23-118` |
| Tracker tokens | ciphertext columns, responses, list, logs, audit, redirect | `TrackerCallbackEndpointTests.cs:105-125`, `TrackerCallbackEndpointTests.World.cs:199-212`, `TrackerCallbackEndpointTests.Redirect.cs:45` |
| Report share | row, audit, error bodies | `ReportShareTests.Leakage.cs:13-40` |
| Webhook | list, read, ciphertext column, audit | `WebhookEndpointTests.cs:45-75` |
| Ingest and API tokens | list, row, audit | `CiAuthTests.IngestTokens.cs:17`, `ApiTokenTests.cs:43` |
| Service identity, hosted worker | list, stored idempotency response | `AgentEnrolmentTests.cs:65-86`, `AgentKeyRotationIdempotencyTests.cs:107`, `HostedWorkerOperatorTests.cs:47-48` |

## 7. Open items

| Id | Item | Receiver |
|---|---|---|
| O-1 | The canary suite (§6.1) scans the API routes. The Worker-side paths (webhook delivery, mail dispatch, tracker refresh, AI generation) and the environment names in `CanaryEnvironment.NotReachable` are unproven, not known leaks. | T2 test author |
| O-2 | Whether a provider or Npgsql exception message can carry key text on the reader and check paths (`PlatformSettingsReader.cs:130-135`, `PlatformSettingsAdministration.cs:376-378`). | T2 test author |
| O-3 | Leak-drill containment per class (§3 "Dies") and the cadence rows with `lastRotated: null`. | T2 runbook author; 10.7.1-T4.2 |
| O-4 | The Data Protection ring and key lifecycle (F-7). | [encryption-key-review.md](encryption-key-review.md) §9; owner |
| O-5 | 41 non-secret `[AuditedAction]` literals are still missing from the catalogue, and no test compares literals with the catalogue. | Audit taxonomy owner |

## 8. Findings

Severities were triaged with one `judge_batch` (`typesafe/jev-1.14.0`, advisory) and set by hand where the judge's class disagreed with the code.

| Id | Sev | Where | What and scenario | Smallest fix |
|---|---|---|---|---|
| F-1 | P3 | `AuthorizeTrackerConnectionCommand.cs:37`, `TrackerCallbackCommands.cs:54,127`, `DisconnectTrackerConnectionCommand.cs:31`, `TrackerWriteConsentCommands.cs:69,140,216`, `TrackerSyncJob.Unit.cs:319`, `TrackerTokenSource.cs:213` | Eight tracker credential audit actions are written but missing from `audit-taxonomy.md`; an auditor reading the catalogue sees no record of a tracker credential being set or dropped. 51 code literals in all are uncatalogued, and so are the `operator.*` and `hosted_worker.*` definer actions. | Fixed for the secret actions (rows 119-126, staff note). Still open: the other literals and a diff test (O-5). |
| F-2 | P3 | `CreateApiToken.cs:77`, `RevokeApiToken.cs:26` | `api_token.create` and `api_token.revoke` are not catalogued. | Fixed: rows 117-118. |
| F-3 | P2 | `WebhookEndpointSql.cs:74-79`; `0131:19-21,122,155` | A leaked webhook signing secret cannot be rotated: no route writes `secret_version`, and delete keeps the sealed ciphertext forever. Contain = delete the endpoint, register a new one, update the receiver; the old ciphertext remains under the ring (reachable with F-7). | Add `POST .../webhook-endpoints/{e}/rotate` (new ciphertext, bump `secret_version`, overlap), and let delete null the ciphertext. Needs a migration: not this lane. |
| F-4 | P3 | `0162` (no clear path); `PlatformSecretRetireTask.cs:21-29` | An active platform secret cannot be cleared, only replaced; a replaced value stays readable for up to 1 hour. The AI key may also be set in the environment (§3.1), so containment needs both. | State both paths in the leak runbook; optional operator "retire now" definer later. |
| F-5 | P3 | `0162:569` | `platform_secret_read` is not audited. A compromised host process reading every platform secret leaves no row. | Accept and record in the runbook, or add a read audit as a later migration. |
| F-6 | P3 | `0139:13-17,190-192`; `TrackerConnectionSql.cs:176-177` | The app role can `SELECT` the tracker cipher columns. The migration says the first task that reads tokens must move the read behind a definer or a dedicated role; token reads now exist and still select the columns directly. Any SQL reachable as the app role inside a tenant reads that tenant's token ciphertext. Separately, the comment that no job sweeps spent states is stale (`0143:178-190` does). | Move the read behind a definer and drop the column `SELECT` (a later migration, not this lane); correct the comment note in `migrations/README.md`. |
| F-7 | P2 | `0100_identity_shared_keys.sql:41`; `FederatedLoginServiceCollectionExtensions.cs` (no `ProtectKeys*`) | The ring XML is stored unencrypted in `public.data_protection_key.key_xml`, in the database that holds every ciphertext it protects. A read-only database leak (backup, snapshot) yields the ring and the ciphertext together. The runbook relies on storage encryption (`key-rotation.md` §2.7). | As finding F5 of [encryption-key-review.md](encryption-key-review.md) (the same defect): `ProtectKeysWithCertificate` or a KMS wrapper; owner decision (O-4). |
| F-8 | P3 | `ingest-token-review.md` §2.3-2.4 | Minted `ci_producer` JWT is not revocable; ingest tokens have no maximum expiry. Already recorded there; repeated for the register. | As in that review. |
| F-9 | P3 | `EnvironmentRevisionRules.cs:70-82`; `IdempotencyBehaviour.cs:104-110` | (a) The reference shape check is heuristic: a secret typed as a plausible reference name is stored in `environment_revision.secret_refs` and every job spec. (b) No test stops a future idempotent command from returning a plaintext into the stored response. | (a) Accept, residual risk named; (b) architecture test over `IIdempotentCommand` results with a `[JsonIgnore]` or carrier rule. |

## 9. How the plan changes

AC3 and §4/§5/§8/§9 and T1.1/T1.2 of the feature plan are amended in place, each change marked `[DECISION] owner review 2026-12-26`: the reference is never resolved by the server, so the audited events of §5 replace `secret_ref.resolved`.
