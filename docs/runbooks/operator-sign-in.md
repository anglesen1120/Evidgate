# Platform staff sign-in

Status: **written with 13.12.1-T2; no deployed environment has run it yet.** Everything below is derived from this checkout (`migrations/0154_operator_identity.sql`, `src/Modules/Evidgate.Modules.Identity/Operators/`, `infra/config-matrix.json`); nothing was exercised against a real Google Workspace.

Legend as in [`../../AGENTS.md`](../../AGENTS.md): ✅ verified with a link · ⚠️ unverified · `[INFERENCE]` · `[DECISION]` · `[OPEN]`.

## Scope and what exists today

Platform staff (the people who run the platform, not customers) sign in through Google Workspace on a separate **operator origin**. A successful sign-in opens a server-side staff session in the cookie `__Host-evidgate_operator`. A staff session is not a tenant session: it opens nothing under `/v1`, and a tenant cookie opens nothing on the operator origin.

Available now:

| Route (operator origin only) | Purpose |
|---|---|
| `GET /internal/operator/auth/start` | begins the Google sign-in |
| `GET /internal/operator/auth/callback` | completes it and opens the session |
| `GET /internal/operator/session` | returns `display_id`, `idle_expires_at`, `absolute_expires_at` and nothing else |
| `POST /internal/operator/session/sign-out` | ends the session; needs the antiforgery proof of that same session |
| `GET, HEAD /internal/operator/console/{**path}` | the staff console pages and build files under the operator origin (see [Serving the console](#serving-the-console)) |

A refused browser sign-in lands on the console's sign-in page with a fixed reason; every other caller keeps the JSON answer.

Not available yet:

- **The console's host name and edge address allow-list** are deployment work; the ingress host is still `[OPEN]` (OI-13-824 in `plans/features/13-product-phases/13.12.1-console-shell-and-operator-sign-in.md`).
- **Every other operator route stays closed.** A signed-in operator is still refused by every operator route that opens a tenant scope (for example the dead-letter list and replay), except the grant-scoped uses described in [Support access](#support-access): one read, and plan assignment ([plan-assignment](plan-assignment.md)). Signing in grants no tenant, billing or support permission.
- **No step-up** before destructive commands (OI-13-823 is `[OPEN]`).

Session limits are fixed in the database: 30 minutes idle (each use slides it) and 8 hours absolute (activity never extends it), both judged on the database clock.

Sign-in is **off** until every setting below is present, and no session can exist before then:

- no `Origin`: every operator path answers 404;
- client id, client secret, hosted domain, connection string or session pepper missing: `GET /internal/operator/auth/start` answers 503 `unavailable`;
- attestation missing, older than 90 days or dated in the future: 403 `forbidden` with reason `assurance_missing`, `assurance_expired` or `assurance_future`.

None of these writes an audit row; the refusals on the two sign-in routes count on the login metric.

## Settings

All are optional at boot; a present value that is malformed fails the boot, naming the key and never the value. Rows are in `infra/config-matrix.json`; per-environment origins in `infra/<env>/environment.json`.

| Key | Meaning |
|---|---|
| `EVIDGATE__OPERATOR__ORIGIN` | https origin of the operator ingress, no path. Must not share a host name with `EVIDGATE__LOGIN__PUBLICBASEURL`. Every operator path, the callback included, answers 404 on any other host. |
| `EVIDGATE__OPERATOR__CLIENTID` | client id of the dedicated staff client; must differ from the customer login client |
| `EVIDGATE__OPERATOR__CLIENTSECRET` | secret of that client (secret store); must differ from the customer client's secret |
| `EVIDGATE__OPERATOR__HOSTEDDOMAIN` | the one Workspace domain the ID token's `hd` claim must equal |
| `EVIDGATE__OPERATOR__ASSURANCE__CHECKEDBY`, `…__CHECKEDON` (yyyy-MM-dd), `…__EVIDENCE` | the 2-step verification attestation (see below) |
| `EVIDGATE__OPERATOR__CONSOLEDIRECTORY` | directory of the built console, default `operator-console` relative to the content root (see [Serving the console](#serving-the-console)) |
| `EVIDGATE__OPERATOR__CONNECTIONSTRING` | connection string of the `evidgate_operator_auth` role (secret store) |
| `EVIDGATE__OPERATOR__DATACONNECTIONSTRING` | connection string of the `evidgate_operator` role, used to serve a read under an approved support grant, and required for plan assignment under one (secret store; see [Support access](#support-access)). Optional: absent means support access is off. |

The role `evidgate_operator_auth` is created by migration 0154 without login. `scripts/env/bootstrap-db.sh <env> credentials` (and `scripts/dev/db-init.sh` in dev) gives it LOGIN and the password `EVIDGATE_OPERATOR_AUTH_PASSWORD`. It can execute the four operator-session functions plus the two that file and list a person's own support requests, and has no table privilege. The dev stack sets only the connection strings, so sign-in stays off there.

The role `evidgate_operator` comes from migration 0001 without login; the same two scripts, and the review stack's `db-init grants`, give it LOGIN and the password `EVIDGATE_OPERATOR_PASSWORD`. The data connection string must use `Username=evidgate_operator` (any other user fails the boot, naming the key). Only the Api holds it: the dev stack starts the Worker without it, and the review stack does not inject it, so there is no review-host env upgrade for it (`EVIDGATE_OPERATOR_PASSWORD` is already in every `.env.review`).

## Serving the console

The staff console is a second web build, served by the Api host on the operator origin under `/internal/operator/console/` and nowhere else: any other host name, a forged `X-Forwarded-Host` included, gets the same 404 as every operator route. The console is served through the same operator ingress, so it is off the public OpenAPI document and opens no tenant scope.

- **Directory.** `EVIDGATE__OPERATOR__CONSOLEDIRECTORY` (default `operator-console`, a relative path resolved against the host content root) holds `en/` and `vi/` (each with `index.html`, hashed `.js`/`.css`, `theme-init.js`, `media/` and `fonts-licences/`) and `csp-template.txt`. The web build writes the template as one line: the CSP header value with the literal `{nonce}` where the per-response nonce goes. The server holds no directive list of its own.
- **Presence.** The console counts as present only when both locale `index.html` files and a template with `{nonce}` and `frame-ancestors 'none'` exist. Otherwise every console path answers 404, one warning is logged at start and the host starts normally. The console is checked once at start.
- **Paths.** `/internal/operator/console` and `/internal/operator/console/{**path}` answer `GET` and `HEAD` with no credential. A path without a leading `en` or `vi` segment redirects 302 to the same path under the default locale `vi`, query kept (same choice as the review stack's nginx). A file that exists is served with its content type; a path without a file extension is a deep link and answers that locale's `index.html` with a fresh nonce written where `index.html` carries `__CSP_NONCE__`. A missing file with an extension is a 404. Traversal, encoded separators and odd segments never leave the locale directory.
- **Cache.** Build files whose name carries the Angular content hash (for example `main-JOOPAYKZ.js`, `styles-EL7W4UZS.css`, `…-NRMW37G5.woff2`) answer `Cache-Control: private, max-age=31536000, immutable`. Everything else — `index.html`, `theme-init.js`, licence texts — answers `no-store`; the document carries a per-response nonce, so a stored copy must never be replayed.
- **Headers.** Every console response carries the CSP from `csp-template.txt` with the fresh nonce (style-src only; the build ships no inline scripts), `Referrer-Policy: no-referrer` and `X-Content-Type-Options: nosniff`.
- **Refused sign-in.** When `auth/start` or `auth/callback` refuses a browser navigation (`Sec-Fetch-Mode: navigate`, or that header absent and `Accept` names `text/html`) and the console is present, the answer is a 302 to `/internal/operator/console/<en|vi>/sign-in?reason=<code>[&wait=<whole seconds>][&returnUrl=<console path>]`, with the locale from `Accept-Language` (default `vi`). The reason is one of a fixed list; no provider text, e-mail, code, token or exception message is ever put in the address or the log:

| Refusal | `reason` |
|---|---|
| attempt budget refused (429) | `throttled`, plus `wait` from `Retry-After` |
| attestation missing, expired or in the future (403) | `closed` |
| sign-in not configured / session store unavailable (503) | `unavailable` |
| the account may not sign in (tenant mismatch, unknown or disabled operator) | `refused` |
| pending state missing, expired, replayed or mismatched, provider error or rejected code | `attempt` |

  Every other caller (a script call, a JSON request, any request while the console is absent) keeps the JSON answer the route gave before, and `Retry-After` is not sent on the redirect.
- **Return path.** `returnUrl` accepts `/internal/operator/session`, `/internal/operator/`, or a console path starting `/internal/operator/console/` of at most 200 characters built only from ASCII letters, digits, `_`, `-` and single `/` (no `//`, scheme, backslash, percent-encoding, dot segment or control character). Anything else, or an absent value, returns to `/internal/operator/console/` when the console is present and `/internal/operator/session` otherwise.

Deployment work still open: the operator ingress host name and its address allow-list at the edge are not part of this repository state.

## Create the Google Workspace client

1. In the owner's Google Cloud project for the Workspace, create an OAuth client of type **Web application**, separate from the customer login client. Name it for staff use only.
2. Set the OAuth consent screen's user type to **Internal** so that only accounts of the Workspace can authorize. ⚠️ unverified: the console labels and the exact effect are Google's; check them in the Google documentation when you do this.
3. Register one redirect URI: `<EVIDGATE__OPERATOR__ORIGIN>/internal/operator/auth/callback`, with the origin exactly as configured (https, no trailing path).
4. Deliver the client id as `EVIDGATE__OPERATOR__CLIENTID`, the secret as `EVIDGATE__OPERATOR__CLIENTSECRET`, and the Workspace domain as `EVIDGATE__OPERATOR__HOSTEDDOMAIN`. Never put the secret in a ticket or a file in the repo.

The sign-in checks the ID token's issuer (`https://accounts.google.com`), audience, signature and expiry, and then that `hd` equals `EVIDGATE__OPERATOR__HOSTEDDOMAIN`. An account outside the domain is refused and, when its subject is on the operator list, the refusal is audited as `tenant_mismatch`.

## Two-step verification attestation

Google's ID token carries no multi-factor claim, so the deployment states it instead.

1. A Workspace administrator opens the Admin console and confirms that 2-step verification is **enforced** (not merely allowed) for the organizational unit holding the staff accounts. ⚠️ unverified: the console path and wording are Google's and were not checked here.
2. Keep the proof (a screenshot or export) in the owner's evidence store and note its ticket or document reference.
3. Set `EVIDGATE__OPERATOR__ASSURANCE__CHECKEDBY` (who), `…__CHECKEDON` (the day, `yyyy-MM-dd`) and `…__EVIDENCE` (the reference, not the proof). Redeploy.

The attestation is valid for 90 days: on day 91 sign-in is refused. The refusal is closed and names one reason in the 403 body (`/operator/assurance`): `assurance_missing` (any of the three absent or the date unreadable), `assurance_expired`, or `assurance_future` (a date after today). No staff session opens while it is not current, and nothing else bypasses it. Repeat steps 1 to 3 before day 90.

## Provision, disable and list a person

Provisioning is a human act in `psql`; no sign-in ever creates a person, and nobody is matched by e-mail or domain. A person is identified by the exact pair (issuer, subject).

1. Get the person's subject: the Google account's stable numeric id. ⚠️ unverified: use the Google Admin SDK Directory API `users.get` and read the `id` field. That this equals the ID token's OIDC `sub` is expected but not confirmed here; confirm it with one sign-in in a staging run before relying on it (a subject that is not listed is refused and writes no audit row).
2. Connect as `evidgate_platform_operator` (the password is the one used for the [kill-switch runbook](kill-switch.md) §5.2; read it with `read -rs`, never put it on a command line).
3. Run, with your own actor uuid (the audit row records it):

```sql
select * from evidgate.platform_operator_manage('add', 'https://accounts.google.com', '<sub>', '<actor uuid>');
select * from evidgate.platform_operator_manage('list', null, null, null);
select * from evidgate.platform_operator_manage('disable', 'https://accounts.google.com', '<sub>', '<actor uuid>');
```

`add` also re-enables a disabled person. `list` returns every person with `state` (`enabled` or `disabled`). Each add and disable writes one `public.platform_operator_audit` row (`operator.add`, `operator.disable`) in the same transaction, and a failed audit write rolls the change back. The function refuses to run inside a tenant transaction.

## Disable and incident steps

Disabling a person is the way to end access:

- Their **open sessions end in the same transaction** (audit `operator.session.ended_disabled`).
- Their **next request is refused** even before that, because every request checks the operator list.
- A new sign-in by them is refused as `disabled` (audit `operator.sign_in.refused`).

Disabling a person also ends their support access: a disabled operator is answered 401 on every operator route, and an approved grant they hold is never read again. To end **all** sessions of a suspected account: run `disable` for that person. To end every staff session at once, disable every listed person, or clear `EVIDGATE__OPERATOR__CONNECTIONSTRING` (or `…__ORIGIN`) and restart the Api: sign-in and the session route then stop working. ⚠️ the second route also stops the session checks; the rows stay open in the database until their limits, so prefer `disable` when you want the rows ended.

Also for a suspected account: suspend it in Google Workspace, and rotate the client secret if the compromise may include it. Read the audit with the `public.platform_operator_audit` rows for `operator_id`; the table holds `operator.add`, `operator.disable`, `operator.sign_in`, `operator.sign_in.refused` (reasons `disabled`, `tenant_mismatch`), `operator.sign_out`, `operator.session.ended_disabled` and `operator.session.ended_rotated` (a sign-in ended a session the same browser still presented; `actor` is the person signing in, `operator_id` and `session_id` name the ended session).

## Support access

A signed-in operator can read a tenant's **project list** or its **usage totals** only while a tenant administrator has approved a time-boxed grant that names the operator and the scope (and, for projects, each project). Apart from the plan view under `billing:write` ([plan-assignment](plan-assignment.md)), these are the only tenant-scoped reads open to staff.

**Find the organization (operator, no grant).** `GET /internal/operator/orgs?limit&cursor` pages through every organization that is not deleted: `{"items": [{"id", "status"}], "next_cursor"}`, 1 to 200 per page (default 50), in id order. It shows no name, contact or project: **look a customer up by the organization id** they give you. Each page writes one `organization_directory.read` row to `public.platform_operator_audit` with the page size and the number returned, never the ids; if that row cannot be written, no page is returned. A limit outside the range and a cursor the route did not issue are 422; 403 `operator_data_off` means `EVIDGATE__OPERATOR__DATACONNECTIONSTRING` is not set.

**Request (operator).** All routes are on the operator origin, need the staff session cookie, and are not in the OpenAPI contract.

- `POST /internal/operator/support-grants` with header `Idempotency-Key` (1 to 128 characters), the `X-XSRF-TOKEN` of the staff session (as for sign-out), and the operator origin. Body: `{"org_id": "<uuid>", "scopes": ["project:read"], "project_ids": ["<uuid>", ...1 to 100], "reason": "<1 to 1000 characters, no secret>", "expires_at": "<RFC 3339>"}`. 201 returns `{id, created_at, expires_at}`; the same key and body returns the same 201.
- **Usage totals:** `"scopes": ["usage:read"]` with `"project_ids": []`, because the totals belong to the organization. A request that also names another scope still needs 1 to 100 projects. `billing:write` does not imply `usage:read`.
- Refusals: 400 missing key or bad body; 401 no session; 404 unknown or deleted org, or a project of another org (one answer for both); 409 `idempotency_conflict` (key reused with a different body) or `too_many_open_requests` (20 open per operator); 422 `scope_not_allowed` (only `project:read`, `billing:write` and `usage:read`), `grant_window_too_long` (more than **72 hours** from now), `grant_window_invalid` (in the past), `secret_value_detected` (the reason looks like a credential), `validation_failed`.
- `GET /internal/operator/support-grants/mine?cursor&limit` lists the operator's own requests.
- `POST /internal/operator/support-grants/{id}/relinquish` (with the `X-XSRF-TOKEN` of the staff session and the operator origin, no body, no `Idempotency-Key`, any sign-in age) gives back one of your **own** grants: a pending request is withdrawn and an approved grant ends at once, so the operator's next read is refused (`support_grant_expired`). 200 `{id, state}` where `state` is `revoked`, or `expired` when the grant had already expired (nothing written). Another operator's grant and an unknown id give the same 404; 401 without a live session. No mail is sent and no outbox row is written.

**Approve or revoke (tenant administrator).** The request appears in the tenant's support-grant list. `POST /v1/support-grants/{id}/approve` and `…/revoke` (with `Idempotency-Key`) are the existing tenant routes. Tenant administrators are told by mail (below); when mail is off or fails, tell them out of band. A grant that is requested but not approved reads nothing.

**Tenant mail.** Filing a request mails the organization's active tenant administrators (at most 20, oldest first; the rest are only counted in a log line), and so do approval and the expiry of an approved grant. A revoke mails nobody. With mail switched off the rows wait as every other mail does ([notification-email](notification-email.md)).

**Read (operator).** `GET /internal/operator/orgs/{org}/projects` lists only the grant's projects, with `X-Evidgate-Support-Access: <grant id>` and `Cache-Control: no-store`. 403 `no_support_grant` covers no grant, a request not yet approved, another operator's grant and a project outside the grant; 403 `support_grant_expired` covers a revoked or expired grant.

**Usage (operator).** `GET /internal/operator/orgs/{org}/usage` under a `usage:read` grant, with the same access header and `no-store`: the current period and, per metric, `used`, `limit`, `limit_source` (`plan` when the assigned plan's ceiling is the lower limit, `own`, `equal`, or null without a limit), `warned_at`, `blocked_at` and `unavailable_reason`. It is the tenant's own usage summary without the per-project rows. A metric that cannot be reported has a null `used` and says why; it is never zero. An unknown organization gets the same 403 `no_support_grant` as a missing grant.

**Same-identity rule.** An approval is refused (422 `approver_must_differ`) when the approver's linked Google identity (issuer and subject) is the requesting operator's, or when the operator's issuer is not `https://accounts.google.com`, which the guard cannot compare. ⚠️ Limit: two different Google accounts of one person are **not** detected by any database rule; the administrator must know who is asking.

**What is logged.**

- `public.audit_log`: `support_grant.request`, the operator's own `support_grant.revoke` (relinquish) and, in the same transaction as each read, `support.read`, all with actor type `platform_operator`; a tenant administrator's `support_grant.revoke` has actor type `user`. Closed metadata only; a `usage_summary` read also names the billing `period` it read.
- `security_event` type `support_access` (visible to the tenant) on request, approve, revoke, each sensitive read and each refused out-of-scope use (at most one refused event per grant and minute for sequential calls, so it is not a count of attempts). Neither carries the reason text.

**What stays denied.** Every write except the plan assignment under `billing:write`; every other tenant read; any scope other than `project:read`, `billing:write` and `usage:read`; any project not named by the grant; any organization other than the grant's; a grant that is unapproved, revoked or past `expires_at`.

**Disable support access.** Clear `EVIDGATE__OPERATOR__DATACONNECTIONSTRING` and restart the Api: every tenant-scoped operator route is then denied, while staff sign-in keeps working. To end one grant, the tenant administrator revokes it, which takes effect on the next read. The setting is optional at boot; a present value that is not PostgreSQL or not `Username=evidgate_operator` fails the boot.

**Roll back migration 0158.** It is forward-only; the full manual restore sequence is in the file header and needs the application rolled back first. Grants filed by operators cannot satisfy the old foreign key to `public."user"`: export them first. On the way forward, 0158 stops, changing nothing, when a `support_grant` row names an operator that is not in `public.platform_operator`. Check with `select id, org_id, operator_user_id from public.support_grant g where not exists (select 1 from public.platform_operator o where o.id = g.operator_user_id)`. Before 0158 no route could file a request, so zero rows is expected `[INFERENCE]`. If rows appear: export them, record them with the owner, and do not delete them (the table's guard refuses deletes by design); the owner decides whether to provision a matching operator or to change the migration, and then runs the migrator again.

## Secret rotation

- **Workforce client secret.** Create a new secret on the Google client, set `EVIDGATE__OPERATOR__CLIENTSECRET` in the secret delivery, restart the Api, check a sign-in, then delete the old secret at Google. ⚠️ unverified: whether Google allows two active secrets on one client at the same time; if it does not, expect a short window in which sign-in is refused. See also [key-rotation §2.6](key-rotation.md#26-provider-keys).
- **Database credential.** Change the password of `evidgate_operator_auth` with `scripts/env/bootstrap-db.sh <env> credentials` (variable `EVIDGATE_OPERATOR_AUTH_PASSWORD`), update `EVIDGATE__OPERATOR__CONNECTIONSTRING`, restart the Api. See [key-rotation §2.5](key-rotation.md#25-database-credentials). Open sessions survive a credential change; they live in the database.
- **Support-access credential.** Change the password of `evidgate_operator` with `scripts/env/bootstrap-db.sh <env> credentials` (variable `EVIDGATE_OPERATOR_PASSWORD`), update `EVIDGATE__OPERATOR__DATACONNECTIONSTRING`, restart the Api. Grants are rows in the database and survive it.
- **Session pepper.** Staff session tokens are hashed with the session pepper (`EVIDGATE__SESSION__PEPPER`); rotating it follows [key-rotation §3.2](key-rotation.md#32-session-pepper) and ends the sessions whose hash no longer matches. ⚠️ unverified for the operator cookie: confirm the previous-pepper window applies to it before relying on a rolling change.

## Related

- [environments](environments.md): per-environment configuration and the dev-stack credentials.
- [key-rotation](key-rotation.md): secret classes and procedures.
- [kill-switch](kill-switch.md): the other `psql`-only platform role.
