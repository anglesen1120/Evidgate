# Operator console: design (13.12.1-T1)

**Status: approved by the owner, 2026-12-23** (`console-design v1`). The approval is the owner's word, not the merge; console screens are built from this version.

**Artifact version:** `console-design v1`, designed against server code at `9e5352278`. A changed screen, state or copy string raises the version and needs approval again.

The console is a separate application on its own operator origin. It shares tokens and components with the web app and shares no navigation, session or route with it. This folder is a static prototype and its specification: no Angular and no server code.

## 1. Open the prototype

Open [`index.html`](index.html) from disk (`file://`). Every state has its own address; the "Prototype state" disclosure at the foot of each page sets the same values and is not part of the product.

| Query | Values | Default |
|---|---|---|
| `state` | see section 4 | `default` |
| `theme` | `light`, `dark` | system |
| `lang` | `en`, `vi` | `en` |

| File | Surface | Phase |
|---|---|---|
| [`01-sign-in.html`](01-sign-in.html) | Workforce sign-in, refusals, sign-out | G1 |
| [`02-settings.html`](02-settings.html) | Shell, session, current settings, revision history | G1 |
| [`03-ai-settings.html`](03-ai-settings.html) | AI provider, model, credential, daily cap, kill switch | G1 |
| [`04-customer-sign-in.html`](04-customer-sign-in.html) | Customer OIDC (G1); magic-link default and mail (G2) | G1 + G2 |
| [`05-plans.html`](05-plans.html) | Plans, quotas, assignment, AI credit | G2 |
| [`06-tenants.html`](06-tenants.html) | Directory, usage, support grants, deletion | G2 |
| [`07-hosted-runner.html`](07-hosted-runner.html) | Concurrency, timeout, allowed images | G2 |

Every state, including the outcomes the prototype cannot produce by itself (both re-sign-in dialogs, `shadow`, session loss), is chosen from the "Prototype state" disclosure at the foot of each page. No simulation control sits among product controls.

Shared: [`console.css`](console.css) (shell and the few console layouts), [`console.js`](console.js) (states, shell, session banners, re-sign-in dialogs, secret fields). Styles come from [`tokens.css`](../../../apps/web/src/styles/tokens.css), [`fonts.css`](../../../apps/web/src/styles/fonts.css) and [`components-v3.css`](../web-ui-v3/assets/components-v3.css). **No new token.**

### Data marking

A `later: <task id>` badge on a screen or panel means the server cannot supply that data or accept that action at this head. All values are invented examples. The only live data the console can show today is the session and the settings group `identity.api_token`.

## 2. What the server offers at this head

Operator ingress only; every path below starts with `/internal/operator`. Wire names are `snake_case`.

| Route | State | Note |
|---|---|---|
| `GET auth/start`, `GET auth/callback` | open, anonymous | The plan's `auth/login` and `auth/logout` are not the real names |
| `GET session` | open | `display_id`, `idle_expires_at`, `absolute_expires_at`. **No name, no e-mail**: the console never draws them |
| `POST session/sign-out` | open | 204 |
| `GET settings/{group}` | open | `group`, `schema_version`, `revision{id, seq, actor_type, actor_id, request_id, created_at}`, `fields`, `secrets{slot:{configured, rotated_at}}`, strong `ETag` |
| `GET settings/{group}/history` | open | Cursor pages, newest first. Actor is an id; secrets appear only as changed slot names |
| `PUT settings/{group}` | open | `If-Match` required. Only group registered: `identity.api_token` (`max_lifetime_days`, 1..3650). No secret slot yet |
| `POST support-grants`, `GET support-grants/mine` | open | Scope `project:read`, 1..100 project ids, reason up to 1000 characters, at most 72 hours, `Idempotency-Key` |
| `GET orgs/{o}/projects` | open with an approved grant | |
| `healing/switch`, billing quota and statements, usage ledger, reconciliation, invoice worksheet, cost, dead-letter and webhook replay, `GET gate-metrics`, `GET gate-metrics/{gate}/latest` | mapped, **closed by the operator gate** | A signed-in operator is refused today |
| `GET orgs`, `GET orgs/{o}/usage`, `POST orgs/{o}/deletion`, `GET hosted-runner/settings`, `PUT ai-spend/global-cap`, `POST orgs/{o}/ai-credit`, plan catalog, mail test send | **do not exist** | Planned |

Session: idle 30 minutes, absolute 8 hours. Writing a secret needs a sign-in from the last 15 minutes (403 `sign_in_required`). Two-step verification happens at Google Workspace; the console has no code screen and receives no MFA claim.

## 3. Surfaces, routes, actions and who may do them

Console client routes are a proposal for 13.12.1-T4.1, under `/internal/operator/console/`. There is one operator role, `platform_operator`. **Platform** means it applies to the whole deployment. **Grant** means an organization administrator must first approve a support grant; the console cannot approve it.

"Proposed" marks a route name that no plan fixes yet; the receiving task owns the final name.

Revision history is drawn once, for `identity.api_token`. The AI, customer sign-in and mail, plan and hosted-runner screens show a disabled "Revision history" control marked `later:`; each receiving task draws that group's list and details in the same layout.

A support-access badge in the top bar appears only on views that show one organization's data (plans with an organization chosen, and an opened organization). Platform views show none.

### 3.1 Sign-in, settings and history (G1)

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| Sign in (`/internal/operator/console/sign-in`) | `GET auth/start` → `GET auth/callback` | exists | anonymous | 13.12.1-T4.2 |
| Session line, expiry warning | `GET session` | exists | platform | 13.12.1-T4.2 |
| "Stay signed in" on the expiry warning | `GET session` | exists | platform | 13.12.1-T4.2 |
| Sign out | `POST session/sign-out` | exists | platform | 13.12.1-T4.2 |
| Current value (`/console/settings`) | `GET settings/identity.api_token` | exists | platform | 13.12.1-T4.3 |
| Publish a revision | `PUT settings/identity.api_token` | exists | platform | 13.12.1-T4.3 |
| History, revision details | `GET settings/identity.api_token/history` | exists | platform | 13.12.1-T4.3 |
| Copy earlier values into the form | none (client only), then `PUT` | proposal, OI-13-828 | platform | 13.12.1-T4.3 |
| Shell, navigation, language, theme | none | n/a | n/a | 13.12.1-T4.1, T4.4 |

### 3.2 AI settings (G1, `/console/ai`)

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| Read provider (fixed: Anthropic API), model, catalog, key status | `GET settings/{group}` | group planned | platform | 13.12.2-T1.1, screen T2.1 |
| Publish model and key | `PUT settings/{group}` | group planned | platform, recent sign-in for the key | 13.12.2-T1.2, screen T2.1 |
| Daily spend cap ("cap not set" when empty, UTC day) | `PUT ai-spend/global-cap` | planned | platform (`billing:write`) | 13.12.2-T1.3, screen T2.2 |
| Stop AI; restore as `enabled` or `shadow`, no preselection | `POST healing/switch` | mapped, closed to operators | platform | 13.12.2-T1.4, screen T2.2 |
| Revision history of this group (`later:`, not drawn) | `GET settings/{group}/history` | group planned | platform | 13.12.2-T2.2 |

### 3.3 Customer sign-in and mail (`/console/customer-sign-in`)

Changes affect customers only. Operator sign-in does not change here.

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| G1: provider client ID and secret status | `GET settings/{group}` | group planned | platform | 13.12.3-T1.1, screen T2.1 |
| G1: publish client ID, rotate secret | `PUT settings/{group}` | group planned | platform, recent sign-in for the secret | 13.12.3-T1.1, screen T2.1, states T2.2 |
| G2: magic-link default for new organizations | `PUT settings/{group}` | group planned | platform | 13.12.3-T3.1, screen T4.1 |
| G2: mail sender (provider fixed: Resend) and API key | `PUT settings/{group}` | group planned | platform, recent sign-in for the key | 13.12.3-T3.2, screen T4.1 |
| G2: send a test message to the deployment's mailbox | `POST mail/test` | proposed | platform, rate limited | 13.12.3-T3.4, screen T4.2 |
| Revision history of each group (`later:`, not drawn) | `GET settings/{group}/history` | group planned | platform | 13.12.3-T2.1 |

### 3.4 Plans and quotas (G2, `/console/plans`)

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| Plan catalog and revisions | `GET plans` | proposed | platform | 13.12.4-T1.1, screen T3.1 |
| Publish a revision of a chosen plan, or a new plan id | `PUT plans/{plan}` with `If-Match` | proposed | platform (`billing:write`) | 13.12.4-T1.1, screen T3.1 |
| Plan revision history (`later:`, not drawn) | proposed by the task | proposed | platform | 13.12.4-T3.1 |
| Organizations the operator may choose | `GET support-grants/mine` (approved rows) | exists | platform, own rows | 13.12.4-T3.2 |
| Read an organization's assignment and use (results, runner minutes, AI credit) | `GET orgs/{o}/plan` | proposed | grant (billing read) | 13.12.4-T2.1, screen T3.2 |
| Assign a plan revision | `PUT orgs/{o}/plan` with `If-Match` and idempotency key | proposed | grant (`billing:write`) | 13.12.4-T2.1, screen T3.2 |
| Grant AI credit (second approver above the threshold) | `POST orgs/{o}/ai-credit` | planned (08.5.5-T5) | grant (`billing:write`) | 13.12.4-T2.2, screen T3.2 |

### 3.5 Tenants and support (G2, `/console/tenants`)

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| Organization directory: id and status only | `GET orgs` | planned | platform | 13.12.5-T1.1, T1.2, screen T3.1 |
| Projects of one organization | `GET orgs/{o}/projects` | exists | grant with `project:read` | 13.12.5-T3.1 |
| Organization usage for one period (period selector `later:`); unavailable is never zero | `GET orgs/{o}/usage` | planned | grant with `usage:read` scope; without it the panel says so | 13.12.5-T1.3, screen T3.1 |
| Request `usage:read` and `tenant_deletion` scopes (drawn disabled) | `POST support-grants` | planned: only `project:read` is accepted today | platform | 13.12.5-T2.1 |
| File a support request | `POST support-grants` | exists | platform (grants nothing until approved) | 13.12.5-T2.1, screen T3.1 |
| My requests | `GET support-grants/mine` | exists | platform, own rows | 13.12.5-T2.1, screen T3.1 |
| Withdraw own request or relinquish own grant (drawn disabled) | `POST support-grants/{id}/relinquish` | proposed | own grant | 13.12.5-T2.1 |
| Request deletion, with the administrator's one-time token | `POST orgs/{o}/deletion` | planned | grant with `tenant_deletion` scope; without it the button is off | 13.12.5-T2.2, screen T3.2 |
| Deletion job status (the screen polls; "Check status" reads it at once) | `GET orgs/{o}/deletion/{job}` | proposed | grant | 13.12.5-T2.2, screen T3.2 |

### 3.6 Hosted runner (G2, `/console/hosted-runner`)

| Action or data | API route | Status | Who | Receiving task |
|---|---|---|---|---|
| Active revision, bounds, approved images | `GET hosted-runner/settings` | planned | platform | 13.12.6-T1.1, T1.2, screen T2.1 |
| Publish concurrency, timeout and image digests | `PUT hosted-runner/settings` with `If-Match` | planned | platform | 13.12.6-T1.2, screen T2.2 |
| Revision history (`later:`, not drawn) | proposed by the task | proposed | platform | 13.12.6-T2.1 |

## 4. State matrix

`yes` = drawn and rendered; the word is the `state` value when it differs from the column.

| State | 01 Sign-in | 02 Settings | 03 AI | 04 Sign-in and mail | 05 Plans | 06 Tenants | 07 Runner |
|---|---|---|---|---|---|---|---|
| default | yes | yes | yes | yes | yes | yes | yes |
| loading | yes | yes | yes | yes | yes | yes | yes |
| empty | n/a: no collection | yes (only revision 1: a read creates it, so history is never empty) | yes (cap and key not set) | yes (never configured) | yes (no plan) | yes | yes |
| error | `unavailable`, `attempt`, `throttled`, `closed` | yes | yes | yes | yes | yes | yes |
| success | `signed-out` | yes | yes + `success-cap` | yes (Google) + `success-entra`, `success-other` | yes + `published-starter`, `published-new` | yes | yes |
| invalid (field) | n/a: no field | yes | yes | yes | yes | yes | yes |
| stale revision | n/a: no revision | yes + `stale-current`, `stale-kept`, `stale-published` | same four | same four | same four | n/a: no revisioned resource | same four |
| refused | yes | yes | yes (spend cap) | yes | yes (one organization; the catalog stays) | yes (no grant) | yes |
| expired session | yes | yes, plus `expiring` | yes | yes | yes | yes | yes |
| recent sign-in | n/a: it is the sign-in | n/a: group has no secret | `reauth` (secret), `reauth-command` | `reauth` | `reauth-command` | `reauth-command` | n/a: no secret, not destructive |
| other | — | `revision`, `copied` | `stopped`, `shadow`, `confirm-disable`, `confirm-restore` | `test-queued`, `test-accepted`, `test-failed` | `exhausted`, `confirm-assign`, `assigned`, `approval`, `new-plan`, `no-grant`, `grant-expired` | `pending`, `granted`, `granted-read`, `grant-expired`, `confirm-delete`, `delete-queued`, `delete-running`, `delete-done`, `delete-failed` | — |

## 5. Behaviour specification

### 5.1 Refusals

| Server answer | Console behaviour |
|---|---|
| `auth/callback` 403 (unknown, disabled or wrong Workspace tenant) | One message; never say which check failed |
| `auth/callback` 401 `token_invalid` | `attempt`: start again |
| `auth/callback` 503, provider unavailable | `unavailable`: nobody is signed in |
| `auth/start` and `auth/callback` 503, sign-in not configured | `unavailable`: nobody is signed in |
| `auth/start` and `auth/callback` 403, attestation missing, expired or future | `closed` |
| `auth/start`, `auth/callback` or another call: 429 with `Retry-After` | `throttled`: state the wait from the header |
| 401 on any call | Session loss (5.2) |
| 403 `sign_in_required` | Re-sign-in dialog (5.5) |
| 403, other | `refused`: nothing was read or changed, show the request id. A refusal of one panel (spend cap, one organization's billing) leaves the panels the operator may read |
| 403 `csrf_failed` | Treat as `error`: re-read the session, then let the person retry |
| 422 `request_invalid` (a value outside the group's definition) | Field error at the `details` pointer; the working value stays in use |
| 422 `settings_check_failed` (no registered group declares a check yet), 400 | Field error; the working value stays in use |
| 409 `secret_unavailable` | Secret field error; the secret is discarded |
| 412 `precondition_failed` | Stale comparison (5.3) |
| 428 `precondition_required` | A console defect: show `error`, never retry without `If-Match` |
| Support request: `request_invalid`, `scope_not_allowed`, `grant_window_invalid`, `grant_window_too_long`, `too_many_open_requests`, idempotency conflict, 404 | Message beside the field or above the form; input that is not secret is kept |
| Support request: 422 `secret_value_detected` (the reason looks like a credential) | Field error on the reason. The text stays in the field so the person can remove the credential; the console does not log or store it |

Refusals at `auth/start` and `auth/callback` arrive as JSON, not as a redirect to a page. 13.12.1-T4.2 must decide how the console presents them (open item O-1).

### 5.2 Session expiry

- `GET session` gives both limits. Show them in the top bar; warn two minutes before the idle limit (`expiring`).
- "Stay signed in" calls `GET session`. Each authenticated lookup moves the idle limit 30 minutes ahead, never past the 8-hour limit, which cannot be extended (migration `0154`).
- On 401 or at either limit: discard all typed input including secrets, clear all data and navigation, show `expired`, move focus to its heading.
- Sign-out calls the server first. It does not sign the person out of Google Workspace, and the screen says so.

### 5.3 Stale revision

1. 412 carries the current revision id and **no values**. The console discards typed secrets and reads the group again.
2. It shows a table: field, "Yours (not saved)", "Current on the server".
3. The person chooses "Use the current values" or "Keep my values and review". Neither sends anything.
4. Publishing again uses the new `ETag`. The console never retries a publish by itself.

Both choices lead to a screen that shows the newer revision in the revision panel, history and labels:

| State | Form holds | Publish |
|---|---|---|
| `stale` | the unsaved draft, beside the comparison table | creates the revision after the newer one (`stale-published`) |
| `stale-current` | the server's current values | off until a value changes |
| `stale-kept` | the unsaved draft | creates the revision after the newer one (`stale-published`) |

Secrets are empty in all three. Any later outcome reached from these screens keeps showing the newer revision. On the AI screen the daily cap is its own route, so it is not part of the comparison.

### 5.4 Write-only secret field

- Always empty. Never prefilled, echoed, masked with placeholder characters or read back.
- Shows only "Configured · last rotated <time>" or "Not configured".
- Blank keeps the current version. The first save requires a value.
- `type="password"`, `autocomplete="new-password"`, no spell check, no capitalization.
- Emptied on: publish, any refusal, conflict, validation failure, opening any dialog, language or theme change, navigation, `pagehide` and session loss. Never in a URL, storage or log.
- The deletion confirmation token is the same control with "Used for this request only" instead of a stored status.

### 5.5 Recent sign-in

- Secret writes: the server enforces it today.
- Commands (stop and restore AI, plan assignment, credit, deletion): **proposal**. OI-13-823 recommends it for kill-switch commands; nothing enforces it (owner question Q-2).
- The dialog says nothing was sent and input is not kept. Sign-in can only return to `/internal/operator/session` or `/internal/operator/`, so the person lands on the start page and reopens the screen (open item O-2).

### 5.6 Localization

- `en` and `vi` for every string, accessible name and table heading; `lang` set on the document. The language button is labelled in the target language.
- Not translated: ids, field and scope names, modes (`enabled`, `shadow`), revision states and the `later:` marks.
- Times are absolute and in UTC. Numbers in micro-units are integers with the unit named.
- Vietnamese copy is a draft for the owner to read; it wraps and does not truncate.

### 5.7 Responsive

- 390 px and 1440 px are rendered. At narrow width the side navigation becomes a "Menu" disclosure, columns stack, tables with `v3-table--stack` become labelled rows and the comparison table stacks per field.
- No horizontal page scroll at 390 px.
- The console is desktop-first; phone width must stay usable for stop AI and sign-out.

## 6. Copy for the five safety messages

| Where | English | Tiếng Việt |
|---|---|---|
| Secret status | Configured · last rotated {time} / Not configured | Đã cấu hình · đổi lần cuối {time} / Chưa cấu hình |
| Secret hint | Leave blank to keep the current one. The stored value is never shown. | Để trống để giữ khoá hiện tại. Giá trị đã lưu không bao giờ được hiển thị. |
| Secret hint, first save | Required for the first save. It is not shown again after saving. | Bắt buộc ở lần lưu đầu tiên. Sau khi lưu sẽ không hiển thị lại. |
| Secret rejected | The server could not validate this value. The working one is still in use. Type it again. | Máy chủ không xác thực được giá trị này. Khoá đang dùng vẫn giữ nguyên. Hãy nhập lại. |
| Stale title | Someone else published a newer revision | Người khác đã công bố bản sửa đổi mới hơn |
| Stale body | Your change was not saved. The values below were read again from the server. | Thay đổi của bạn chưa được lưu. Các giá trị dưới đây được đọc lại từ máy chủ. |
| Stale, secret | The secret you typed was discarded. Type it again if you still want to change it. | Khoá bí mật bạn đã nhập đã bị huỷ. Hãy nhập lại nếu bạn vẫn muốn thay đổi. |
| Stale actions | Use the current values / Keep my values and review / Nothing is sent until you publish again. | Dùng giá trị hiện tại / Giữ giá trị của tôi để xem lại / Không có gì được gửi cho đến khi bạn công bố lại. |
| Refused on a screen | The server refused this request. You are signed in, but this operator account may not open or change this screen. Nothing was changed. | Máy chủ từ chối yêu cầu này. Bạn đã đăng nhập, nhưng tài khoản vận hành này không được mở hoặc thay đổi màn hình này. Không có gì bị thay đổi. |
| Refused at sign-in | This account may not sign in to the operator console. | Tài khoản này không được phép đăng nhập vào bảng điều khiển vận hành. |
| Session loss | Your session ended. Anything you typed was discarded, including secrets, and nothing more was saved. Sign in again to continue. | Phiên của bạn đã kết thúc. Mọi nội dung bạn đã nhập đều bị huỷ, kể cả khoá bí mật, và không có gì được lưu thêm. Hãy đăng nhập lại để tiếp tục. |
| Re-sign-in, secret | Sign in again to change a secret. The server accepts a secret only from a sign-in made in the last 15 minutes. Nothing was saved. | Đăng nhập lại để thay đổi khoá bí mật. Máy chủ chỉ nhận khoá bí mật từ lần đăng nhập trong vòng 15 phút gần nhất. Chưa có gì được lưu. |
| Re-sign-in, command (proposed) | Sign in again to continue. This command needs a sign-in made in the last 15 minutes. Nothing was sent. | Đăng nhập lại để tiếp tục. Lệnh này cần lần đăng nhập trong vòng 15 phút gần nhất. Chưa có gì được gửi. |
| Re-sign-in, return | What you typed is not kept. You will return to the console start page: open this screen again and enter it again. | Nội dung bạn đã nhập không được giữ lại. Bạn sẽ quay về trang đầu của bảng điều khiển: mở lại màn hình này và nhập lại. |

The prototype's command dialog also says "Proposed rule, awaiting the owner"; the product copy drops that if Q-2 is accepted.

## 7. Accessibility (WCAG 2.2 AA)

### 7.1 Keyboard order and screen-reader text

| Case | Focus and order | Announced |
|---|---|---|
| Secret field | In form order. On the AI screen: model → API key → publish | Label "API key"; description "Configured · last rotated 2030-01-08 10:00 UTC. Leave blank to keep the current one. The stored value is never shown."; on error `aria-invalid` and the error text joins the description |
| Stale comparison | Focus moves to the heading → "Use the current values" → "Keep my values and review" → first form field | `role="alert"`; table caption "Your unsaved values compared with the current values"; row header is the field, cells are under "Yours (not saved)" and "Current on the server" |
| Session loss | Focus moves to "Your session ended" → "Sign in again". Navigation and data are removed, so nothing stale is reachable | `role="alert"` with the heading and body |
| Re-sign-in dialog | Focus starts on "Cancel" (the safe choice) → "Sign in again"; Escape closes and returns focus to the control whose command needed it | Dialog named by its title, described by its body |
| Destructive dialog | Focus starts on "Cancel", or on the token field where one is required; the destructive button is last | Title names the target; body states the effect |

Page order: skip link → side navigation → language → theme → sign out → content. At narrow width "Menu" replaces the side navigation.

### 7.2 Other rules

- One primary action per form. Destructive buttons use the destructive variant and a text label, never colour alone.
- Every state has a heading or text; badges carry words. Disabled "Restore AI" has a visible hint saying why.
- `role="status"` for loading, success and progress; `role="alert"` for refusal, expiry, stale and failure.
- 2.4.11 focus not obscured: no sticky header covers content. 2.5.8 target size: no control under 24 × 24 px in the render check; the components' own target is 44 px at coarse pointers.
- 3.3.7 redundant entry: a secret must be typed again after a refusal or conflict. This is the security exception, and the screen says why.
- 3.3.8 accessible authentication: sign-in is delegated to Google Workspace; the console asks for no puzzle and no typed code.
- No motion of its own; skeletons follow the shared component's reduced-motion rule.
- Not tested with a real screen reader. 13.12.1-T4.4 must do that on the built application.

## 8. Contrast

Calculated from [`tokens.css`](../../../apps/web/src/styles/tokens.css) with the functions in [`contrast.py`](../web/contrast.py). Text needs 4.5:1; non-text parts 3:1. All pairs the console adds or relies on pass.

| Foreground / background (`--eg-*`) | Use | Need | Light | Dark |
|---|---|---|---|---|
| `text` / `surface` | body, inputs, cells, outline button, dialog | 4.5 | 17.85 | 15.00 |
| `text` / `bg` | page headings | 4.5 | 17.06 | 16.07 |
| `text-muted` / `surface` | hints, fact labels, navigation | 4.5 | 7.58 | 7.96 |
| `text-muted` / `bg` | page lead, session line | 4.5 | 7.24 | 8.53 |
| `text-muted` / `surface-raised` | table header | 4.5 | 6.92 | 7.25 |
| `text-muted` / `neutral-bg` | disabled button and input | 4.5 | 6.74 | 6.49 |
| `text` / `neutral-bg` | ghost button hover | 4.5 | 15.87 | 12.23 |
| `accent` / `accent-soft` | current navigation item | 4.5 | 5.64 | 7.50 |
| `on-accent` / `accent` | primary button | 4.5 | 6.37 | 10.60 |
| `danger-bg` / `danger-fg` | destructive button | 4.5 | 6.10 | 7.85 |
| `danger-fg` / `surface` | field error | 4.5 | 6.88 | 10.41 |
| `danger-fg` / `danger-bg` | refusal banner, exhausted badge | 4.5 | 6.10 | 7.85 |
| `warning-fg` / `warning-bg` | stale and expiry banners, grant badge, banner hints | 4.5 | 6.01 | 7.99 |
| `success-fg` / `success-bg` | success banner | 4.5 | 6.52 | 7.70 |
| `info-fg` / `info-bg` | info banner, G2 badge | 4.5 | 5.64 | 7.50 |
| `neutral-fg` / `neutral-bg` | G1 badge | 4.5 | 6.74 | 8.35 |
| `pending-fg` / `pending-bg` | `later:` badge | 4.5 | 6.74 | 8.35 |
| `border-control` / `surface` | input and button border | 3.0 | 4.76 | 4.88 |
| `danger-fg` / `surface` | invalid input border | 3.0 | 6.88 | 10.41 |
| `focus` / `surface` | focus ring | 3.0 | 6.37 | 9.89 |
| `focus` / `bg` | focus ring on the page | 3.0 | 6.09 | 10.60 |
| `focus` / `warning-bg` | focus ring in a warning banner | 3.0 | 5.87 | 6.79 |
| `focus` / `success-bg` | focus ring in a success banner | 3.0 | 5.69 | 6.93 |
| `focus` / `danger-bg` | focus ring in a refusal banner | 3.0 | 5.65 | 7.46 |
| `pending-border` / `surface` | dashed `later:` border | 3.0 | 4.76 | 4.88 |
| `pending-border` / `bg` | dashed `later:` border on the page | 3.0 | 4.55 | 5.23 |

## 9. Render evidence

Headless Chromium (Playwright), `file://`, last run after the last prototype edit.

- 7 surface pages, 113 states, plus the index.
- 382 renders: each page's default state at 1440 and 390 × light and dark × en and vi (64); each of the 106 other states at 1440 light en, 390 light en and 390 dark vi (318).
- axe run on all 382 renders: 0 violations.
- 0 horizontal scroll at 390 px, 0 controls under 24 px, 0 duplicate ids, 0 secret inputs with a value.
- 4 findings, all on the index in Vietnamese: it lists the English `state` ids on purpose.
- Looked at by eye, as scaled contact sheets: the 56 default renders of the 7 surface pages (all 8 combinations) and each of the 113 states at 1440 light en; after the last fix, the 4 renders that changed (`05-plans` `assigned` and `published-starter`, 1440 and 390) again.

| Screenshot | Shows |
|---|---|
| [`01-refused-390.png`](shots/01-refused-390.png) | Sign-in refused, 390 px |
| [`02-settings-1440.png`](shots/02-settings-1440.png) | Current value, active revision, history |
| [`02-stale-1440.png`](shots/02-stale-1440.png) | Stale revision comparison |
| [`02-settings-390-dark-vi.png`](shots/02-settings-390-dark-vi.png) | Settings, 390 px, dark, Vietnamese |
| [`02-expired-1440.png`](shots/02-expired-1440.png) | Session loss |
| [`03-ai-1440-dark-vi.png`](shots/03-ai-1440-dark-vi.png) | AI settings, dark, Vietnamese |
| [`03-ai-invalid-390.png`](shots/03-ai-invalid-390.png) | Rejected secret and cap, 390 px |
| [`04-customer-1440.png`](shots/04-customer-1440.png) | Customer sign-in (G1) and mail (G2) |
| [`05-confirm-assign-390.png`](shots/05-confirm-assign-390.png) | Plan assignment confirmation |
| [`06-tenants-granted-1440.png`](shots/06-tenants-granted-1440.png) | Organization under an approved grant |
| [`06-confirm-delete-390.png`](shots/06-confirm-delete-390.png) | Deletion confirmation with one-time token |
| [`07-runner-1440.png`](shots/07-runner-1440.png) | Hosted runner limits and images |

## 10. Questions for the owner

| Id | Question | Recommended answer |
|---|---|---|
| Q-1 (OI-13-828) | How is an earlier revision restored? | "Copy these values into the form", then publish as a new revision against the current `If-Match`. History is never edited; a secret is never copied. **Approved, owner 2026-12-23.** |
| Q-2 (OI-13-823) | Which commands need a sign-in from the last 15 minutes, beyond secret writes? | Stop and restore AI, plan assignment, AI credit and organization deletion, enforced by the server. Keep idle 30 minutes and absolute 8 hours. **Approved, owner 2026-12-23.** The task that opens each action enforces it. |
| Q-3 (OI-13-824) | Which hostname and network exposure? | A dedicated hostname with no cookie scope shared with the customer origin, TLS at the operator ingress, plus an address allow-list at the pilot. **Approved, owner 2026-12-23.** The hostname and the allow-list are deployment work, not part of the console build. |
| Q-4 (OI-13-825) | How are operator accounts added and removed? | An audited command run by the owner; no console screen. The console therefore has no user management. **Approved, owner 2026-12-23.** |
| Q-5 | Is the actor shown as an id or as a name? | As an id (`…a001` in tables, the full id in details), matching OI-13-827: revision history holds a pseudonymous staff id and no personal data. **Approved, owner 2026-12-23.** |
| Q-6 | Are the G2 screens approved now or with their tasks? | Approve layout and states now; approve each G2 screen's data again when its API exists. **Approved, owner 2026-12-23.** |

Recorded elsewhere and drawn as their recommendations: OI-13-832, 833, 834, 835 (AI), 842, 843, 844 (sign-in and mail).

## 11. Open items

| Id | Item | Receiver |
|---|---|---|
| O-1 | Refusals at `auth/start` and `auth/callback` are JSON responses; the console has no page to receive them | 13.12.1-T4.2 |
| O-2 | Sign-in return allows only `/internal/operator/session` and `/internal/operator/`, so re-sign-in cannot return to the screen | 13.12.1-T4.2 |
| O-3 | The operator gate admits only session routes, registered settings publish and granted tenant reads; each planned action needs an explicit admission | the receiving task of each action |
| O-4 | Proposed route names in section 3 need confirming against `contracts/` | 13.12.3-T3.4, 13.12.4-T1.1, 13.12.4-T2.1, 13.12.4-T3.1, 13.12.5-T2.1, 13.12.5-T2.2, 13.12.6-T2.1 |
| O-5 | A 412 returns no values, so the console needs one more `GET` for the comparison; a failed re-read must show `error`, not an empty comparison | 13.12.1-T4.3 |
| O-6 | Real screen reader and zoom (200 %, 400 %) passes | 13.12.1-T4.4 |
