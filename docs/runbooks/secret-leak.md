# Secret leak

What to do when a secret value may be known to someone who should not have it: a commit, a log, a screenshot, a ticket, a stolen laptop or a copy of the database. Planned rotation is in [key rotation](key-rotation.md). Where each value is stored is in the [secret reference review](../security/secret-reference-review.md) and the [encryption key review](../security/encryption-key-review.md).

## 1. Order of work

1. **Detect and record.** Note the time, who reported it, the secret class, the environment and where the value appeared. Do not copy the value anywhere. Detection sources are in [breach](breach.md) §2; Evidgate ships no secret scanner for them.
2. **Contain first:** revoke or rotate (§3). Deleting the exposed text does not make the value safe.
3. Assess use (audit rows in [audit taxonomy](../security/audit-taxonomy.md), provider dashboards).
4. Purge copies (§5), accepting what cannot be reached (§6).
5. Decide on notice (§7) and write the closing record (§8).

## 2. Session for the tenant commands

The routes below need a signed-in member with the matching `write` permission. Take the cookie header and the `XSRF-TOKEN` cookie value (URL-decoded) from that browser session. Keep them out of shell history and delete them afterwards: they are a live session.

```bash
API=https://<api-host>; ORG=<org-id>; PROJECT=<project-id>
AUTH=(-H "Cookie: $COOKIE" -H "x-evidgate-org: $ORG" -H "x-xsrf-token: $XSRF")
KEY() { echo "Idempotency-Key: $(uuidgen)"; }
```

## 3. Contain, by class

`[NOT RUN]` marks a command or route that was not executed in the drill (§9). No step inside another product (provider console, tracker, webhook receiver) was performed.

### 3.1 Ingest token

```bash
curl -sS "${AUTH[@]}" "$API/v1/projects/$PROJECT/ingest-tokens"
curl -sS -X DELETE "${AUTH[@]}" -H "$(KEY)" "$API/v1/ingest-tokens/<token-id>"
curl -sS "${AUTH[@]}" -H 'content-type: application/json' -d '{"name":"<name>","scopes":["run:create","event:write"]}' "$API/v1/projects/$PROJECT/ingest-tokens"
```

- Effect: `DELETE` answers 204; the next `POST /v1/ci/token` with that token answers 401 at once.
- Do not use `POST /v1/ingest-tokens/<token-id>/rotate` for a leaked token: the old value keeps exchanging (24 hours). If it was already rotated, revoke both ids.
- **Gap:** CI tokens (JWTs) already exchanged keep working until they expire (at most 60 minutes plus 30 seconds). Only replacing the signing key cuts them (§3.3).

### 3.2 Project API token

```bash
curl -sS "${AUTH[@]}" "$API/v1/projects/$PROJECT/api-tokens"
curl -sS -X DELETE "${AUTH[@]}" "$API/v1/api-tokens/<token-id>"
```

Effect: 204; the next request with the token answers 401 `token_revoked`. Create a replacement with `POST` on the list route (`name`, `permissions`, `expires_at`).

### 3.3 CI signing key and CI pepper

Both are deployment values; change them in secret delivery and restart **every** Api and Worker.

- `EVIDGATE__CI__SIGNINGKEY`: new value. Every issued CI, agent, hosted-worker and hosted-job token answers 401; CI jobs exchange again.
- `EVIDGATE__CI__PEPPER` leaked: set a new pepper, raise `EVIDGATE__CI__PEPPERVERSION`, and **remove** `EVIDGATE__CI__PREVIOUSPEPPER` and `EVIDGATE__CI__PREVIOUSPEPPERVERSION`. Remove the variables; an empty version value stops the start. Every ingest and project API token answers 401 `token_unknown` and every report share link stops resolving: issue them again.
- A previous pepper equal to the current one, or a signing key equal to a pepper, is refused at boot.

### 3.4 AI provider key

Revoke the key in the provider's console first; that is the only step that stops its use by someone else.

- A published platform key (it wins over the environment): a staff operator, signed in less than 15 minutes ago, reads `GET /internal/operator/settings/ai` and sends `PUT` with that `ETag` as `If-Match` and `secrets.provider_key` `[NOT RUN]` (staff sign-in needs a real Google Workspace identity). The publish makes one provider call; a call already admitted finishes with the old key. The old ciphertext is erased by the hourly retire task after one hour.
- Nothing published yet: replace `EVIDGATE__HEALING__LLM__APIKEY` in secret delivery and restart the Api and Worker. The drill restarted with a new value; that a provider receives the new key was **not** exercised.

Stop AI calls altogether: [kill switch](kill-switch.md) `[NOT RUN]`.

### 3.5 Webhook signing secret

```bash
curl -sS "${AUTH[@]}" "$API/v1/projects/$PROJECT/webhook-endpoints"
curl -sS -X DELETE "${AUTH[@]}" "$API/v1/projects/$PROJECT/webhook-endpoints/<endpoint-id>"
curl -sS "${AUTH[@]}" -H 'content-type: application/json' -d '{"url":"https://<receiver>","event_types":["evaluation.created"]}' "$API/v1/projects/$PROJECT/webhook-endpoints"
```

There is no rotate route. Delete (204), then register again: the new secret is returned once; put it into the receiver and make the receiver drop the old one. A live URL is unique, so the delete comes first. **Gap:** a deleted endpoint's row keeps its sealed secret.

### 3.6 Tracker tokens and tracker app secret

```bash
curl -sS "${AUTH[@]}" "$API/v1/projects/$PROJECT/tracker-connections"
curl -sS -X DELETE "${AUTH[@]}" -H "$(KEY)" "$API/v1/projects/$PROJECT/tracker-connections/<connection-id>"   # [NOT RUN]: no tracker app in the drill
```

Also revoke the app's access inside Jira or Linear. For a leaked app client secret, rotate it at the tracker, then replace `EVIDGATE__TRACKERS__JIRACLOUD__CLIENTSECRET` or `EVIDGATE__TRACKERS__LINEAR__CLIENTSECRET` and restart `[NOT RUN]`.

### 3.7 Sessions

```bash
curl -sS "${AUTH[@]}" "$API/v1/auth/sessions"
curl -sS -X DELETE "${AUTH[@]}" "$API/v1/auth/sessions/<session-id>"
curl -sS "${AUTH[@]}" -H 'content-type: application/json' -d '{"keep_current":false}' "$API/v1/auth/sessions/revoke-all"
curl -sS -X POST "${AUTH[@]}" "$API/v1/auth/logout"
curl -sS -X POST "${AUTH[@]}" "$API/v1/auth/users/<user-id>/sessions/revoke-all"   # [NOT RUN]: administrator, other member; drill had one user
```

Effect: immediate. A leaked session pepper (`EVIDGATE__SESSION__PEPPER`): set a new one, raise the version, set **no** previous pair and restart; every session ends.

### 3.8 Pending invite

```bash
curl -sS -X POST "${AUTH[@]}" -H "$(KEY)" "$API/v1/orgs/$ORG/memberships/<membership-id>/cancel-invite"
curl -sS -X POST "${AUTH[@]}" -H "$(KEY)" "$API/v1/orgs/$ORG/memberships/<membership-id>/resend"
```

Cancel (204) ends the link; resend (202) issues a new one.

### 3.9 Report share link

```bash
curl -sS "${AUTH[@]}" "$API/v1/projects/$PROJECT/authoring/reports/<report-id>/shares"
curl -sS -X DELETE "${AUTH[@]}" "$API/v1/projects/$PROJECT/authoring/reports/<report-id>/shares/<share-id>"
```

Effect: 204; the link answers 404 at once. What was already read cannot be taken back.

### 3.10 Agent identity key

```bash
curl -sS "${AUTH[@]}" "$API/v1/orgs/$ORG/service-identities"
curl -sS -X DELETE "${AUTH[@]}" "$API/v1/service-identities/<identity-id>"
```

Effect: 204; ends on its next call. Staff, all identities of an organization: `POST /internal/operator/orgs/<org-id>/service-identities/revoke-all` `[NOT RUN]` (no staff sign-in). Hosted worker: `POST /internal/operator/hosted-workers/<id>/revoke` `[NOT RUN]` (same reason).

### 3.11 Other deployment values

Database credentials, object-store keys, sign-in client secrets, staff client secret, magic-link and invite peppers and the report viewer key: follow [key rotation](key-rotation.md) §2 and §3, compromised variant where one exists `[NOT RUN]`. Mail: revoke at Resend, then publish `mail.provider` `secrets.api_key` as an operator, or replace `EVIDGATE__NOTIFICATIONS__RESENDAPIKEY` and `EVIDGATE__NOTIFICATIONS__RESENDWEBHOOKSECRET` ([notification email](notification-email.md)) `[NOT RUN]`.

## 4. A copy of the database leaked

The Data Protection key ring is **plaintext** in the database (`public.data_protection_key`). Whoever holds a copy can open everything it seals and can forge login-state, link and antiforgery cookies until the ring is replaced. Session cookies cannot be forged from a copy: they are HMACs under a pepper that is not in the database. Token and share hashes are useless without their pepper.

1. **List every sealed secret** (read-only, as `evidgate_owner`; the columns are the ciphertext set of `scripts/secret-columns-allow.txt`). No supported route lists these across tenants.

```sql
set role evidgate_owner;
select 'webhook', org_id, id, state, secret_hint from public.webhook_endpoint;  -- deleted rows too
select 'tracker', org_id, id, provider, state from public.tracker_connection where access_token_cipher is not null or refresh_token_cipher is not null;
select 'tracker_oauth', count(*) from public.tracker_oauth_state where pkce_verifier_cipher is not null;
select 'platform_secret', group_name, slot, state from public.platform_secret_version where ciphertext is not null;
select 'invite_mail', org_id, membership_id, created_at from public.invite_mail_secret;
```

2. **Rotate every listed value at its owner**, not only inside Evidgate: each webhook signing secret (§3.5, tell each receiver), each tracker token (revoke in Jira or Linear), the AI provider key, the mail key and each sign-in client secret (at the provider), and each pending invite (cancel, §3.8).
3. **Replace the ring:** as `evidgate_owner`, run the delete, keep `public.login_state_replay`, then restart **every** Api and Worker together.

```sql
set role evidgate_owner;
delete from public.data_protection_key;
```

4. **Recover what the delete breaks.** Nothing sealed under the old ring can be opened again:

| Sealed value | What fails | Recovery |
|---|---|---|
| Platform secrets (AI, mail, sign-in) | calls, mail or that sign-in are refused, with no fall back to the environment value | publish each again `[NOT RUN]` |
| Webhook secrets | deliveries fail with `secret_unreadable`; nothing unsigned is sent | delete and register each endpoint |
| Tracker tokens | the connection has no usable token | disconnect and connect again `[NOT RUN]` |
| Pending tracker consent | the callback fails | start the consent again `[NOT RUN]` |
| Pending invite mail | the mail has no link | resend or cancel and invite again |
| Login, link, antiforgery cookies | fail once | the user starts again; sessions stay signed in |

5. Rotate the database passwords ([key rotation](key-rotation.md) §2.5) `[NOT RUN]` and treat the personal data in the copy under [breach](breach.md).

## 5. Purge copies

Only after containment.

- **Repository, ticket, chat:** delete the text and ask for the history to be removed where the tool allows it; assume clones exist.
- **Logs and traces:** no supported command removes one record. The review stack caps container logs (`json-file`, 10 MB per file); recreating a container removes its log `[NOT RUN]`. In the development observability stack (logs 30 days, traces 7, metrics 90) the only purge is stopping it and deleting the volumes `obs_victorialogs_data`, `obs_victoriatraces_data`, `obs_prometheus_data` `[NOT RUN]`. No production log store is provisioned ([telemetry](telemetry.md)).

## 6. What a purge cannot reach

Database and volume backups and snapshots until they age out; copies a customer downloaded (reports, exports, artifacts, webhook payloads); mail already delivered; clones, forks and caches outside our control. Rotation, not deletion, is what protects against these.

## 7. Customer notice

A notice is needed when the exposed value could reach a customer's data or systems, or a database or object-store copy left our control. Severity, deadline, template and sender are in [breach](breach.md) §3 and §4; do not decide them here.

## 8. Closing record

Record without any secret value: class and identifiers (ids, hint, never the value); when and how it was found; containment commands with UTC times and status codes; evidence of use or none; purged and unreachable copies; notice decision with its owner; follow-up defects.

## 9. Drill record

**Technical drill run by an agent on 2026-12-26, not a tabletop: no named people took part.** `[OPEN]` The human rehearsal (a person follows this page under time) has not happened; receiver: the owner.

Stack: throwaway, on the LAN test host, PostgreSQL and SeaweedFS from `infra/compose.dev.yml` with the built Api and Worker, development seed and development login, synthetic data. Up 11:46:02Z; torn down 11:57:49Z (no containers, volumes, networks, processes or held ports left; run directory removed).

| Time (UTC) | Action | Observed |
|---|---|---|
| 11:54:59 | ingest token rotate, then exchange with the old one | 200, then 200 |
| 11:54:59 | revoke predecessor and successor | 204, 204; exchange 401 `token_expired` and 401 `token_revoked` |
| 11:55:08 | ingest token revoke, then use of the JWT exchanged before it | 204; exchange 401; JWT **still accepted** (422 on an empty run body; a bad bearer gets 401) |
| 11:55:08 | API token revoke | 204; next use 401 `token_revoked` |
| 11:55:20 | webhook delete and register the same URL | 204, 201 with a new secret |
| 11:55:20 | session revoke one, revoke all, logout | 204; old cookie 401 `session_revoked` |
| 11:55:20 | invite, resend, cancel | 201, 202, 204 |
| 11:55:52 | agent identity revoke | 204; listed `revoked` |
| 11:56:15 | report share open, revoke, open | 200, 204, 404 |
| 11:56:33 | new CI signing key, restart | old JWT 401; new exchange 200 |
| 11:56:37 | new session pepper **with** previous pair | old cookie 200 |
| 11:56:40 | new session pepper, no previous pair | old cookie 401; new sign-in 200 |
| 11:56:44 | new CI pepper **with** previous pair | old ingest, API token and share still work |
| 11:56:49 | previous CI variables set empty | Api did not start: `Failed to convert configuration value ''` |
| 11:57:00 | new CI pepper, previous variables removed | old ingest and API token 401 `token_unknown`; old share 404; a token created afterwards exchanges (11:57:09) |
| 11:57:29 | delete all ring rows, restart | existing session still 200; a new ring row was written |
| 11:57:33 | new AI key in the environment, restart | hosts ready; **no provider call made** |
| 11:57:37 | previous CI pepper equal to current | start refused: `EVIDGATE:Ci:PreviousPepper must differ from EVIDGATE:Ci:Pepper` |
| 11:57:49 | owner inventory queries | the live and the deleted webhook rows, both with ciphertext; no tracker, platform or invite-mail rows existed |

Not exercised: the kill switch, the boot refusal of a signing key equal to a pepper, the end of agent and hosted tokens on a signing-key change (read from code), operator publish and staff routes, a real AI, mail, sign-in or tracker provider, webhook delivery and the other rows of the §4 table after the ring delete, log purge, database password change.

Defects and gaps found:

- An empty `EVIDGATE__CI__PREVIOUSPEPPERVERSION` stops the start, while the empty session counterpart is accepted (`src/Modules/Evidgate.Modules.Identity/Ci/CiAuthOptions.cs`).
- Revoking an ingest token does not end JWTs already exchanged (accepted residual, §3.1).
- No webhook secret rotate route; a deleted endpoint keeps its ciphertext.
- No supported cross-tenant inventory of sealed secrets.
