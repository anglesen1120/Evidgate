# Settings screens: fidelity against mockups 27-33 (09.10.1-T11)

Design: `docs/design/web-ui-v3/27..33-*.html`; the later owner decisions of #1414-#1419 win where they differ.
App screens: `apps/web/src/app/features/settings/{members,secrets,policy,quota-retention,audit,security}/` and
`apps/web/src/app/features/usage/` (mockup 31 covers the usage page too).

Screenshots are **local and not committed** (`.local/` is git-ignored), under `.local/s789-fidelity/`:
`prototype/` (mockups), `app/` (before), `app-after/` (after). `{w}` is 1440 and 390. Rendered with the fixtures
build. A `fixed here` row's "Live app" and "App shot" cells describe the screen **before** the fix; the
after-shot is in `app-after/`.

Classes: **match**; **fixed here**; **other feature** (open task id); **deviation** (decision id, PR, or the
contract or spec line that sets the limit); **tracked** (`T:S663` = the carried row "Mockup elements without
behaviour, settings and availability (S663)" in `docs/status-carried.md`); **added** (not in the mockup).
No row is left "fixable now".

## Screens 27-29: shell, members and roles, secret references

`P/` = `.local/s789-fidelity/prototype/`, `A/` = `.local/s789-fidelity/app/` (before, at `12f52c035`), `{w}` = 1440 and 390.

### 27 settings shell

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Sidebar, top bar, breadcrumb | default | One Settings entry, org/project selectors, one breadcrumb row | deviation | #1415, #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| Page head "Settings" + subtitle + icon | default | `sr-only` page header; the routed section shows the visible title | deviation | commit 470be48c3; #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| "As of" timestamp | default | none | tracked | T:S663; (#1334 "timestamp") | P/27-default-{w}.png | A/shell-default-{w}.png |
| Support grant banner + "Inspect grant" | default | none | tracked | T:S663; "grant history" | P/27-default-{w}.png | A/shell-default-{w}.png |
| "Settings scope" + "Organization" selects | default | top-bar org and project selectors | deviation | #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| Chips "Permission-scoped sections", "Quota · server-declared" | default | line "Organization settings <org> <permission>" | deviation | #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| Destination tabs (flat) | default | grouped tabs; only permitted, released tabs; 390 scrolls in the strip as the mockup does | deviation | #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| Destination preview card + "Open destination" | default | tab renders the destination itself | deviation | #1416; #1334 "separate destination preview" | P/27-default-{w}.png | A/shell-default-{w}.png |
| "Related settings" links (AI opt-in, Support access) | default | none; destinations are the tabs | deviation | #1416 | P/27-default-{w}.png | A/shell-default-{w}.png |
| Organization scope line with permission code | default | present | match | settings-shell.page.html | P/28-default-{w}.png | A/shell-default-{w}.png |
| Loading block | loading | blank page while the session and permissions load (no skeleton, no `main`) | tracked | T:S663; 09.10.1-T2 (app shell, `core/`, not this lane) | P/27-loading-{w}.png | A/shell-loading-{w}.png |
| "No accessible settings sections" | none | "No settings destinations" card | match |  | P/27-none-{w}.png | A/shell-no-tab-{w}.png |
| Empty / filtered | empty, filtered | shell has no list or search | deviation | #1416 (tabs, no destination list) | P/27-empty-{w}.png, P/27-filtered-{w}.png | A/shell-no-tab-{w}.png |
| Request failed + Retry + request id | error | "Workspace unavailable" + Try again, no request id | tracked | T:S663; 09.10.1-T2 (app shell) | P/27-error-{w}.png | A/shell-error-{w}.png |
| Not authorized | denied | same generic "Workspace unavailable" for a 403 on permissions | tracked | T:S663; 09.10.1-T2 | P/27-denied-{w}.png | A/shell-403-{w}.png |
| Rate limited, Retry-After 30s | limited | same generic panel, no wait shown | tracked | T:S663; 09.10.1-T2 | P/27-limited-{w}.png | A/shell-429-{w}.png |
| Not found | missing | Not found | match |  | P/27-missing-{w}.png | A/shell-404-org-{w}.png |
| Sign in again | expired | redirects to sign-in | match |  | P/27-expired-{w}.png | A/shell-401-{w}.png |
| Conflict / refreshed | conflict, refreshed | shell has no write | deviation | #1416 (navigation only) | P/27-conflict-{w}.png, P/27-refreshed-{w}.png | A/shell-default-{w}.png |
| Role/phase variants filter destinations | g1, viewer, v2, support-off | tabs filtered by permission and phase | match | settings-tabs.ts | P/27-g1-{w}.png, P/27-viewer-{w}.png, P/27-v2-{w}.png, P/27-support-off-{w}.png | A/shell-readonly-{w}.png, A/shell-audit-only-{w}.png, A/shell-usage-read-{w}.png |
| Project settings scope | project | project settings are reached from the top-bar project scope, not this shell | deviation | #1416 | P/27-project-{w}.png | A/shell-index-redirect-{w}.png |

### 28 members and roles

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Header icon + title + "N active · M pending" | default | same, "On this page:" prefix | match |  | P/28-admin-default-{w}.png | A/members-default-{w}.png |
| "Invite member" primary (desktop) | default | same | match | #1418 (hidden <768) | P/28-admin-default-1440.png | A/members-default-1440.png |
| Tabs under header | default | grouped tabs above header | deviation | #1416 | P/28-default-{w}.png | A/members-default-{w}.png |
| "Read-only · permission required" note | readonly | read-only line | match |  | P/28-default-{w}.png | A/members-readonly-{w}.png |
| "Use a desktop to make changes" | 390 | "Use a wider screen to invite, edit or remove members" | match | #1418 | P/28-default-390.png | A/members-default-390.png |
| "Administrative preview · name" | default | none (prototype role switch) | deviation | #1334 | P/28-admin-default-1440.png | A/members-default-1440.png |
| "As of" | default | none | tracked | T:S663; "timestamp"; 02.1.2-T1 | P/28-default-{w}.png | A/members-default-{w}.png |
| KPI Active / Pending / Org admins | default | three cards with page scope hints | match | #1414 (KPI layout) | P/28-default-{w}.png | A/members-default-{w}.png |
| KPI "Projects · scoped assignments" | default | none | tracked | T:S663; "project assignments"; 02.1.2-T1 | P/28-default-{w}.png | A/members-default-{w}.png |
| Card "Members and invitations" | default | same title + "Oldest first" + "On this page N" | match |  | P/28-default-{w}.png | A/members-default-{w}.png |
| Filter chips All / Active / Invitation pending with counts | default | none | fixed here | **M1** add chips over the loaded page (`listMemberships` has no status param), state the page scope | P/28-default-{w}.png | B/members-default-{w}.png |
| "Find a member" search | default | none | fixed here | **M1** add search over the loaded page (email) | P/28-default-{w}.png | B/members-default-{w}.png |
| "No results match" + Clear filters | filtered | none | fixed here | **M1** filtered-empty state with Clear filters | P/28-filtered-{w}.png | B/members-default-{w}.png |
| Columns Member, Status, Organization roles, Actions | default | Member, Organization roles, Status, Actions (390 cards: Member, Status, Actions, Roles) | fixed here | **M2** reorder to mockup order | P/28-default-{w}.png | B/members-default-{w}.png |
| Identity: icon, email, name | default | icon, email, "Created <date>" | tracked | T:S663; "display names" (`MembershipView` has none); 02.1.2-T1 | P/28-default-{w}.png | A/members-default-{w}.png |
| Status badge icon + text | default | icon + text pill | match | AC3 | P/28-default-{w}.png | A/members-default-{w}.png |
| Role codes | default | role badges | match |  | P/28-default-{w}.png | A/members-default-{w}.png |
| Row buttons View / Edit roles | default | icon View + "…" menu (edit, resend, cancel, remove) | deviation | PR #1380 (icon row actions, commit 885ce0185) | P/28-admin-default-1440.png | A/members-actions-menu-active-1440.png |
| Pager "Showing a–b of n · 50 per page", Previous/Next | default | shared data-table pager | match | shared/ui | P/28-default-{w}.png | A/members-paged-{w}.png |
| Aside "Access safeguards" (last-admin note, pending note, "Compare roles") | default | none | fixed here | **M3** add aside with button that moves focus to the matrix (static copy) | P/28-default-{w}.png | B/members-default-{w}.png |
| "Per-project role matrix" (member x project) | default | organization-wide matrix member x role (memberships are org-level) | tracked | T:S663; "project assignments"; 02.1.2-T1 | P/28-default-{w}.png | A/members-default-{w}.png |
| Matrix fits the card | default | sideways scroll: en 1220>1166 at 1440, >790 at 900, >658 at 768; vi 1279 | fixed here | **M4** wrap role headers so 1440 fits; use the stacked view until the card is wide enough (AC6) | P/28-default-{w}.png | B/members-default-{w}.png |
| "Illustrative data" footer | default | none | deviation | #1334 (prototype chrome) | P/28-default-{w}.png | A/members-default-{w}.png |
| Loading | loading | table skeleton + progress | match |  | P/28-loading-{w}.png | A/members-loading-{w}.png |
| Empty | empty | "No members yet" | match |  | P/28-empty-{w}.png | A/members-empty-{w}.png |
| Error + Retry + request id | error | 503 panel, code, request id, Retry-After | match |  | P/28-error-{w}.png | A/members-error-{w}.png |
| Not authorized | denied, 403 | Not authorized panel | match |  | P/28-403-{w}.png, P/28-denied-{w}.png | A/members-403-{w}.png |
| Not authorized: no Invite | 403, 404 | "Invite member" stays enabled and opens the full dialog | fixed here | **M10** disable it with the reason beside it when the list read is refused (AC7) | P/28-403-{w}.png | B/members-403-1440.png |
| Not found | 404 | Not found panel | match |  | P/28-404-{w}.png | A/members-404-{w}.png |
| 401 sign in | 401 | app sign-in redirect | match |  | P/28-401-{w}.png | A/shell-401-{w}.png |
| 429 too many requests | 429 | panel with Retry-After, request id | match |  | P/28-429-{w}.png | A/members-429-{w}.png |
| 412 "changed by another writer" | 412 | not reachable | deviation | the membership writes this screen calls declare no 412 (contracts/openapi.yaml:4180-4238, 4326-4361, 4444-4490); only updateMembership does (4317), which the screen does not call | P/28-412-{w}.png | A/members-default-{w}.png; R/members-dlg-remove-412.png (stubbed) |
| Long content | long | email truncated in list, full in dialogs; no page overflow | match |  | P/28-long-{w}.png | A/members-long-{w}.png |
| Write pending | pending | submit disabled "Sending…" | match |  | P/28-pending-{w}.png | A/members-invite-pending-1440.png |
| State banners accepted / expired / revoked / removed / saved | accepted, expired, revoked, removed, saved | list refreshes, status pill; resend/cancel 409 in dialog | match |  | P/28-accepted-{w}.png, P/28-expired-{w}.png, P/28-revoked-{w}.png, P/28-removed-{w}.png, P/28-saved-{w}.png | A/members-remove-done-1440.png |
| Delivery unavailable / draft banners | unavailable, draft | dialog error with retry; no saved draft | match |  | P/28-unavailable-{w}.png, P/28-draft-{w}.png | A/members-invite-503-1440.png |
| View dialog: title, email, status pill | view | "Member": email, status text, created, roles | fixed here | **M5** email + status pill in the header | P/28-dlg-view-{w}.png | B/members-view-dialog-{w}.png, B/members-view-pending-dialog-{w}.png |
| View: Membership (organization, member id, roles) | view | roles only | fixed here | **M5** add organization name and member id | P/28-dlg-view-1440.png | B/members-view-dialog-1440.png |
| View: display name, project scope | view | none | tracked | T:S663; "display names", "project assignments"; 02.1.2-T1 | P/28-dlg-view-1440.png | A/members-view-dialog-1440.png |
| View: effective permissions | view | none | fixed here | **M5** list from the member's roles (`listPermissions` + role preview already loaded) | P/28-dlg-view-1440.png | B/members-view-dialog-1440.png |
| View footer Edit roles / Remove member | view | Close only | fixed here | **M5** add both (membership:write, desktop) | P/28-dlg-view-1440.png | B/members-view-dialog-1440.png |
| More-roles dialog (+N) | long | role list + Close | added | member-list.component.ts | P/28-long-1440.png | A/members-more-roles-dialog-{w}.png |
| Invite: email, role, access preview | invite | email, multi-role checkboxes, permission preview | match | contract takes several roles | P/28-dlg-invite-1440.png | A/members-invite-dialog-1440.png, A/members-invite-filled-1440.png |
| Invite: project scope checkboxes | invite | none | tracked | T:S663; "project assignments"; 02.1.2-T1 | P/28-dlg-invite-1440.png | A/members-invite-dialog-1440.png |
| "Preview invitation" then confirm step | invite confirm | single step; preview is inline | deviation | AC7 (confirmation only for destructive actions), 09.7.1-T2.2 | P/28-dlg-invite-confirm-1440.png | A/members-invite-filled-1440.png |
| Invite validation | invite | error summary + field error | match |  | P/28-dlg-invite-1440.png | A/members-invite-validation-1440.png |
| Token receipt / replay | invite | one-time reveal; replay notice | added | 09.7.1-T2 | P/28-dlg-invite-confirm-1440.png | A/members-invite-reveal-1440.png, A/members-invite-replay-1440.png |
| Invite refusals 409/403 | invite | message + code, **no request id** | fixed here | **M11** show request id on 403/409 errors in invite, edit, remove, resend, cancel dialogs | P/28-error-1440.png | B/members-invite-409-1440.png, B/members-invite-403-1440.png |
| Invite refusals 429/503 | invite | message + code shown twice (alert and retry panel) | fixed here | **M12** show them once | P/28-429-1440.png | B/members-invite-429-1440.png, B/members-invite-503-1440.png |
| Edit roles: member, role checkboxes, Save disabled when unchanged | edit | same | match |  | P/28-dlg-edit-1440.png | A/members-edit-dialog-1440.png |
| Edit: "Role change: a → b" line | edit | none, so a disabled Save has no reason beside it | fixed here | **M8** change summary, "No change" as the reason (AC7) | P/28-dlg-edit-1440.png | B/members-edit-changed-1440.png |
| Confirm before removing assigned roles (destructive) | role-removal | Save revokes at once | fixed here | **M7** confirm step when the save revokes a role (AC7) | P/28-dlg-role-removal-1440.png | B/members-edit-changed-1440.png |
| "Discard unsaved changes?" | discard | Cancel/Escape drop changes silently | fixed here | **M9** discard guard on the edit dialog | P/28-dlg-discard-1440.png | B/members-edit-changed-1440.png |
| Edit refusals | edit | last-admin hint and applied/not-applied lists; 403; 429 | added | 09.7.1-T2 | P/28-dlg-edit-1440.png | A/members-edit-409-last-admin-1440.png, A/members-edit-403-1440.png, A/members-edit-429-1440.png |
| Remove member: member, roles, note, destructive button | decline/remove | email + note only | fixed here | **M13** list the member's current roles and status | P/28-dlg-decline-1440.png | B/members-remove-dialog-1440.png |
| Remove: project scope | remove | none | tracked | T:S663; "project assignments"; 02.1.2-T1 | P/28-dlg-decline-1440.png | A/members-remove-dialog-1440.png |
| Last-admin guard dialog | guard | server 409 `last_admin` shown verbatim in the remove dialog | deviation | 09.7.1-T2 AC2 (server decides) | P/28-guard-{w}.png, P/28-dlg-guard-1440.png | A/members-remove-409-last-admin-1440.png, A/members-remove-429-1440.png |
| Resend / cancel invitation dialogs | pending row | confirm, reveal, 409 | added | 02.1.2-T2 | P/28-admin-default-1440.png | A/members-resend-dialog-1440.png, A/members-resend-reveal-1440.png, A/members-resend-409-1440.png, A/members-cancel-invite-dialog-1440.png, A/members-cancel-invite-409-1440.png, A/members-actions-menu-pending-1440.png |
| 390 matrix "Show all roles" | 390 | toggle | added | role-matrix.component.ts | P/28-default-390.png | A/members-matrix-full-390.png |

### 29 secret references

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Header icon, title, "project · n references" | default | same | match |  | P/29-admin-default-{w}.png | A/secrets-default-{w}.png |
| "Binding resolution scope" select | default | "Project" select | match | copy only | P/29-default-{w}.png | A/secrets-project-select-{w}.png |
| `ingest_token:read` chip | default | the shell's permission chip supplies it on the product tab; the dev address has no shell (secrets tab under the shell: not rendered, G2) | deviation | #1416 (the chip belongs to the shell) | P/29-default-{w}.png | A/shell-default-{w}.png; R/shell-main-en-light-1440.png |
| Project settings tabs | default | organization settings tabs | deviation | #1416 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Read-only note / "Use a desktop" | readonly, 390 | "Read-only access" / desktop-required notice | match | #1418 | P/29-default-{w}.png | A/secrets-readonly-{w}.png, A/secrets-default-390.png |
| "As of" | default | none | tracked | T:S663; "timestamp"; 02.4.2-T1 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| KPI strip (four, 2x2 at 390) | default | four cards, one per row at 390 (~4 screens tall before the list) | fixed here | **X3** reuse `app-settings-page-counts` (as members): two per row at 390 | P/29-default-390.png | B/secrets-default-390.png |
| KPI "Active bindings" | default | "Active" references | tracked | T:S663; "binding attribution"; 02.4.1-T2 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| KPI "Expires soon · server reminders" | default | derived from `expires_at` (14 days) + row chip | match | S663 "expiry reminders" (served by `listIngestTokens.expires_at`, already built) | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Project-wide totals | default | page totals, labelled | tracked | T:S663; "project totals" (no count operation); 02.4.2-T1 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Card "Secret references" | default | "Reference directory" + page-scope note | match |  | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Chips All / Expires soon / Expired | default | All / Active / Rotated / Revoked / Expired | fixed here | **X1** add "Expires soon" chip (same rule as the KPI) | P/29-default-{w}.png | B/secrets-default-{w}.png |
| Chips fit at 390 | 390 | chip group scrolls sideways (en 412>332, vi 533>332) | fixed here | **X4** wrap the chips (AC6) | P/29-default-390.png | B/secrets-default-390.png |
| "Find a reference" | default | "Search name or prefix" | match |  | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Columns Reference (icon + "Ingest token reference"), Token prefix, Rotation state, Actions | default | Reference (name + prefix), Rotation state, Actions | fixed here | **X2** separate Token prefix column, icon tile and subline | P/29-default-{w}.png | B/secrets-default-{w}.png |
| Status pill icon + text | default | icon + text | match | AC3 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Row "View" button | default | icon View + icon Rotate | deviation | PR #1380 (commit 885ce0185) | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Pager | default | shared pager **plus** a second "Showing n of m on this page"; filtered shows "0 of 6" beside "1–6" | fixed here | **X10** one count line | P/29-default-{w}.png | B/secrets-paged-{w}.png, B/secrets-filtered-{w}.png |
| "CI bindings" table + binding dialog | default, binding | none | tracked | T:S663; 02.4.1-T2 (no ci-binding operation in the contract) | P/29-default-{w}.png, P/29-dlg-binding-{w}.png | A/secrets-default-{w}.png |
| "Rotation lifecycle" 3 steps | default | none | fixed here | **X7** static three-step panel below the list | P/29-default-{w}.png | B/secrets-default-{w}.png |
| "Illustrative data" footer | default | none | deviation | #1334 | P/29-default-{w}.png | A/secrets-default-{w}.png |
| Loading | loading | skeleton + progress | match |  | P/29-loading-{w}.png | A/secrets-loading-{w}.png |
| Empty | empty | "No secret references" | match |  | P/29-empty-{w}.png | A/secrets-empty-{w}.png, A/secrets-default-corpus-{w}.png |
| Filtered + Clear filters | filtered | same | match |  | P/29-filtered-{w}.png | A/secrets-filtered-{w}.png |
| Error + Retry + request id | error | 503 panel with request id | match |  | P/29-error-{w}.png | A/secrets-error-{w}.png |
| Not authorized / Not found | denied, 403, 404 | red server-message alert **above** the panel saying the same; no request id | tracked | T:S663 (to be added to the carried row); X8 not applied: the alert carries the server message verbatim (secrets.page.spec.ts); the request id was added inside it | P/29-403-{w}.png, P/29-404-{w}.png, P/29-denied-{w}.png | B/secrets-403-{w}.png, B/secrets-404-{w}.png; R/secrets-403.png, R/secrets-404.png |
| 429 | 429 | alert + panel (same message twice) | tracked | T:S663 (to be added to the carried row); X8 not applied: the alert carries the server message verbatim (secrets.page.spec.ts); the request id was added inside it | P/29-429-{w}.png | B/secrets-429-{w}.png; R/secrets-429.png |
| 401 | 401 | sign-in redirect | match |  | P/29-401-{w}.png | A/shell-401-{w}.png |
| Long content | long | name truncated, full in dialog; no page overflow | match |  | P/29-long-{w}.png | A/secrets-long-{w}.png |
| 412 | 412 | not reachable | deviation | rotateIngestToken declares no 412 (contracts/openapi.yaml:5575-5607) | P/29-412-{w}.png | A/secrets-default-{w}.png; R/secrets-rotate-412.png (stubbed) |
| State banners rotated / revoked / expired | rotated, revoked, expired | row status pills; "Rotation recorded" line | match |  | P/29-rotated-{w}.png, P/29-revoked-{w}.png, P/29-expired-{w}.png | A/secrets-default-{w}.png, A/secrets-rotate-reveal-1440.png |
| Unavailable / lost response | unavailable, lost | alert + "may have been applied, reload" + Reload | match |  | P/29-unavailable-{w}.png, P/29-lost-{w}.png | A/secrets-rotate-503-1440.png |
| Draft / copy / clipboard banners | draft, copy, clipboard | no draft; copy and copy-failure live in the reveal | match |  | P/29-draft-{w}.png, P/29-copy-{w}.png, P/29-clipboard-{w}.png | A/secrets-rotate-reveal-1440.png |
| Pending | pending | rotate buttons disabled | match |  | P/29-pending-{w}.png | A/secrets-rotate-pending-1440.png |
| View: "Secret reference details", name, status pill | view | title = name; state as a field, "Expired" neutral here but danger in the list | fixed here | **X5** header with name + pill, same tone as list | P/29-dlg-view-{w}.png | B/secrets-inspect-dialog-{w}.png |
| View: metadata grid + "Metadata only" note | view | scope, prefix, state, expires, overlap, last used, created + note | match |  | P/29-dlg-view-{w}.png | A/secrets-inspect-dialog-{w}.png |
| View: "Last rotated", "Metadata attribution" | view | none | tracked | T:S663; "binding attribution" (#1334 "last-rotated"); 02.4.2-T1 | P/29-dlg-view-{w}.png | A/secrets-inspect-dialog-{w}.png |
| View: "Rotate credential" | view | Close only | fixed here | **X5** footer action (active, ingest_token:write, desktop) | P/29-dlg-view-1440.png | B/secrets-inspect-dialog-1440.png |
| View: "Copy prefix" | view | none | fixed here | **X5** clipboard copy of `prefix` | P/29-dlg-view-{w}.png | B/secrets-inspect-dialog-{w}.png |
| View: "Audit events" link | view | none | fixed here | **X5** link `settings/audit?object_type=ingest_token` with audit:read; per-reference filtering is not served (02.7.1-T3) | P/29-dlg-view-{w}.png | B/secrets-inspect-dialog-{w}.png |
| Rotate confirm: metadata grid + warning note | rotate | single-column list, no state/expiry, plain warning text | fixed here | **X6** two-column grid with state and expiry; warning as a note panel | P/29-dlg-rotate-1440.png | B/secrets-rotate-confirm-dialog-1440.png |
| Rotate confirm: "Downstream CI is ready" checkbox | rotate | none | fixed here | client-only consent gating the destructive confirm (secrets.rotation-confirmation.spec.ts) | P/29-dlg-rotate-1440.png | B/secrets-rotate-confirm-dialog-1440.png, B/secrets-rotate-confirm-consented-1440.png |
| Rotate confirm: Cancel / destructive Rotate | rotate | same, focus on Cancel | match |  | P/29-dlg-rotate-1440.png | A/secrets-rotate-confirm-dialog-1440.png |
| Receipt "Copy once" | receipt | one-time reveal, Copy, Dismiss, overlap time | match |  | P/29-dlg-receipt-1440.png | A/secrets-rotate-reveal-1440.png |
| Rotate refusals 403/404/409/503 | rotate | page-top alert with message + code, **no request id** | fixed here | **X9** add request id | P/29-error-1440.png | B/secrets-rotate-403-1440.png, B/secrets-rotate-404-1440.png, B/secrets-rotate-409-1440.png, B/secrets-rotate-503-1440.png; R/secrets-rotate-403.png, -404.png, -503.png |
| Rotate 429 | rotate | retry panel; row Rotate disabled with no reason on the control | fixed here | **X11** tie disabled buttons to the wait text (AC7) | P/29-429-1440.png | B/secrets-rotate-429-1440.png; R/secrets-rotate-429.png |

### State matrix
| State | Shell (27) | Members (28) | Secrets (29) |
|---|---|---|---|
| loading | A/shell-loading-{w}.png | A/members-loading-{w}.png | A/secrets-loading-{w}.png |
| empty | A/shell-no-tab-{w}.png | A/members-empty-{w}.png | A/secrets-empty-{w}.png |
| error with request id | A/shell-error-{w}.png (**no request id**, app shell) | A/members-error-{w}.png | A/secrets-error-{w}.png |
| 403 | A/shell-403-{w}.png | A/members-403-{w}.png (no request id, shared panel) | A/secrets-403-{w}.png (no request id) |
| 404 | A/shell-404-org-{w}.png | A/members-404-{w}.png (no request id) | A/secrets-404-{w}.png (no request id) |
| 412 | not rendered: no write | R/members-dlg-remove-412 (stubbed; removeMember declares none) | R/secrets-rotate-412 (stubbed; no 412 declared) |
| 429 | A/shell-429-{w}.png | A/members-429-{w}.png | A/secrets-429-{w}.png |
| dialogs | none | view, view-pending, more-roles, invite (filled, validation, reveal, replay, 403, 409, 429, 503, pending), edit (changed, 403, 409, 429), remove (409, 429, done), resend (reveal, 409), cancel (409) | inspect, rotate confirm, reveal, pending, 403, 404, 409, 429, 503 |

Not rendered: write dialogs at 390 (unreachable by design, #1418: actions are hidden below 768); the second page of members and of secrets; secrets under the product settings shell (G2). The shared-panel 403/404 request id is owned by `shared/ui`.

## Screens 30-31: release policy, usage and AI credits

"Live app" and `A/` cells describe the app before the fixes; `B/` and `R/` shots are after them; the Class column is the state after.

**Path prefixes** (under `.local/s789-fidelity/`): `P/` = `prototype/`, `A/` = `app/` (before), `B/` = `app-after/` (after the fixes). `{w}` = `-1440` and `-390` (`.png`). App paths under `W/` = `apps/web/src/app/features/`.

`R/` (all screens) = `.local/s789-fidelity/review/` (`.png`): the review renders at `1fe247994`, 1440, light, en (before the review fixes). "Stubbed" means the answer was forced by the harness; "not rendered" means no browser render backs that cell.

**Surfaces.** 30 = `W/settings/policy/` (G4, dev route `/dev/settings-policy/orgs/:org`). 31 is split over two live surfaces: **U** = `/orgs/:org/usage` (`W/usage/`, getAiCredit) and **Q** = settings tab `quota-retention` (`W/settings/quota-retention/`, getUsageSummary, get/setRetentionPolicy).

`AUC` = approved `docs/design/web/authoring-usage-credits.md` (lines 46-57, 133-139).

### A. Mockup 30: policy

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell, sidebar, breadcrumb | default | shared shell | deviation | #1415, #1416 (shell owner) | P/30-default{w} | A/policy-default{w} |
| Title "Release policy" + icon tile | default | same | match |  | P/30-default{w} | A/policy-default{w} |
| Subtitle (project · suite · quarantine set) | default | loaded count · head number | match | data only | P/30-default{w} | A/policy-default{w} |
| "Review waivers" button | default | absent | other feature | 09.3.1-T11 (T11.1) | P/30-default{w} | A/policy-default{w} |
| "Publish new revision" primary | write | "Publish revision", one primary | match | policy.page.html:35 | P/30-write{w} | A/policy-default{w} |
| Publish for read-only user | readonly | control absent | deviation | 09.7.1 AC1 (absent without grant) | P/30-readonly{w} | A/policy-readonly{w} |
| Publish while unavailable | loading, list error, no revision | natively disabled, **no reason** | **fixed here** | AC7; policy.page.html:36; F1; B/policy-list-error{w}, B/policy-no-revision{w} | n/a | A/policy-list-error{w}, A/policy-no-revision{w} |
| Read-access note line, design controls | default | absent | deviation | #1334 (prototype review chrome, not product UI) | P/30-default{w} | A/policy-default{w} |
| Context line "Project settings · … · As of" | default | org name only | deviation | the policy contract serves no as-of field (contracts/openapi.yaml:18230-18310) | P/30-default{w} | A/policy-default{w} |
| KPI strip container (one attached bordered strip) | default | three separate cards, stacked at 390 | **fixed here** | #1334 re-skin cards; #1414 stacking; one attached strip, settings-page-counts; B/policy-default{w}; KPI identifiers legible at 390 (settings-policy.layout.spec.ts) | P/30-default{w} | A/policy-default{w} |
| KPI Active revision | default | id + expand/copy | match |  | P/30-default{w} | A/policy-default{w} |
| KPI Proposed revision | default | absent | tracked | T:S663; (proposed) | P/30-default{w} | A/policy-default{w} |
| KPI Changed fields | default | absent | tracked | T:S663; (changed KPIs) | P/30-default{w} | A/policy-default{w} |
| KPI Activation mode | default/enforcing | same card | match | enforcing driven | P/30-enforcing{w} | A/policy-default{w}, A/policy-enforcing{w} |
| KPI Activation mode: pending | pending | not representable | deviation | activation `mode` is `advisory` or `enforcing` only (contracts/openapi.yaml:18264, 18285) | P/30-pending{w} | not rendered: no such value |
| KPI Activation mode: unavailable | unavailable | activation read failed: the Active revision and Activation mode cards are dropped; the Activation tab says the details could not be read | fixed here | both cards stay and read "Unavailable" (policy.page.ts, policy.page.spec.ts); B/policy-activation-503-1440.png | P/30-unavailable{w} | R/policy-activation-503.png |
| KPI Head revision | default | extra card | added | contract head_revision_id | n/a | A/policy-default{w} |
| Revision ID open form, "Loaded · head" | default | present | added | 09.7.1 | n/a | A/policy-default{w} |
| Desktop-required notice | 390 | present | added | #1418; policy.page.html:29 | n/a | A/policy-default-390.png |
| Card "Policy revisions / Published snapshots · Read-only" | default | "Revision history / Oldest first" | match | copy | P/30-default{w} | A/policy-default{w} |
| Table columns Revision, Status, Hash, Actions | default | Revision+hash, state, created, actions; records at 390 | match |  | P/30-default{w} | A/policy-default{w} |
| Publication date · author sub-line | default | created time column; author only as an id in the view dialog | deviation | contract serves `created_by` id, no display name | P/30-default{w} | A/policy-default{w} |
| Status chip (filled) | Active/Retired | icon + text | deviation | AC3 shared status component, #1415 | P/30-default{w} | A/policy-default{w} |
| Hash "Unavailable" | retired rows | real hashes | match | data only | P/30-default{w} | A/policy-default{w} |
| Row "View" text button | default | eye icon button | deviation | PR #1380 row-action convention | P/30-default{w} | A/policy-default{w} |
| Pager "Showing 1–3 of 3" | default | "Showing 1–3" | match | shared pager, no total in contract | P/30-default{w} | A/policy-default{w} |
| "Newest revision first" | default | "Oldest first" | deviation | openapi listPolicyRevisions ascending (2826-2840) | P/30-default{w} | A/policy-default{w} |
| Tabs Values / Compare / Activation | default | Compare / Activation only; values only in dialog | **fixed here** | policy.page.html:249-286; F2; B/policy-default{w} | P/30-default{w} | A/policy-default{w} |
| Values: required suite, critical case, quarantine ref | Values | only via view dialog | **fixed here** | revision-detail.component.html; F2; B/policy-default{w} | P/30-default{w} | A/policy-view-dialog{w} |
| "Linked run and evidence" link | Values | absent | tracked | T:S663; (waiver/run links) | P/30-default{w} | A/policy-view-dialog{w} |
| "Validate draft" + validation messages | Values, validation | absent | tracked | T:S663; (draft validation); no op | P/30-validation{w} | n/a |
| Compare table | Compare tab | field/before/after, extra base+target selects | match | revision-diff.component.ts; selects added | P/30-tab-compare{w} | A/policy-default{w} |
| Compare field names at 390 | Compare | **break mid-word** (`collection_ti/meout_minutes`) | **fixed here** | AC6; revision-diff.component.ts; F3; B/policy-compare-390.png, B/policy-compare-vi-390.png | P/30-tab-compare-390.png | A/policy-default-390.png |
| Activation mode + server-declared text | Activation | mode, active, head ids | match | policy-summary.component.ts | P/30-tab-activation{w} | A/policy-activation{w} |
| "Advisory mode · evaluated but not enforcing. Publishing never rewrites prior decisions." | Activation | absent | **fixed here** | mockup html:99; F4; B/policy-activation{w}, B/policy-activation-vi{w} | P/30-tab-activation{w} | A/policy-activation{w} |
| "Quarantined cases" card: title, search, table, lifecycle chip | default | absent | other feature | 09.3.1-T11 (T11.2) | P/30-default{w} | A/policy-default{w} |
| Quarantine footnote (non-critical only, 422) | default | only as publish 422 | other feature | 09.3.1-T11 | P/30-default{w} | A/policy-publish-422-critical-1440.png |
| Disclosure "Policy access and immutability" | default | absent (immutability line only in view dialog) | **fixed here** | mockup html:118-119; F5; B/policy-access-open{w} | P/30-default{w} | A/policy-default{w} |
| View dialog "Policy revision details": compact label/value ledger, Close | dialog | xl dialog, large stacked JSON blocks and reference tables | **fixed here** | revision-detail.component.html:17-147; F6; B/policy-view-dialog{w}, B/policy-view-dialog-vi{w} | P/30-dialog-view{w} | A/policy-view-dialog{w} |
| Publish dialog: title, If-Match / new revision ledger | dialog | title + JSON editor + byte counter; **no base revision line** | **fixed here** | publish-dialog.component.ts; F7; B/policy-publish-dialog-1440.png, B/policy-publish-dialog-vi-1440.png | P/30-dialog-publish-1440.png | A/policy-publish-dialog-1440.png |
| Publish dialog: proposed-change summary (old → new) | dialog | absent | tracked | T:S663; (proposed) | P/30-dialog-publish-1440.png | A/policy-publish-dialog-1440.png |
| Publish dialog: consent checkbox before Confirm | dialog | absent | **fixed here** | publish-dialog.component.ts; F7; B/policy-publish-dialog-1440.png, B/policy-publish-dialog-vi-1440.png | P/30-dialog-publish-1440.png | A/policy-publish-dialog-1440.png |
| Publish dialog at 390 | dialog | not offered | deviation | #1418 | P/30-dialog-publish-390.png | A/policy-default-390.png |
| Submitting | submitting | disabled controls | match | store.publishing() | P/30-submitting{w} | R/policy-publish-submitting.png |
| Success "Revision published" | success | status line + reload | match |  | P/30-success{w} | A/policy-published-1440.png |
| Unchanged publish | n/a | app message | added | 200 unchanged | n/a | A/policy-publish-unchanged-1440.png |
| 412 "Someone else changed this — reload" + Reload | 412/stale/reloaded | shared app-conflict-dialog | match | shared app-conflict-dialog: Close, Keep editing, Reload current; publish-dialog.conflict.spec.ts | P/30-412{w}, P/30-stale{w}, P/30-reloaded{w} | A/policy-publish-412-1440.png; R/policy-publish-412-footer.png (stubbed) |
| 422 unknown field / critical case | unknown/critical | inline in dialog | **fixed here** | publish-dialog.component.ts:108-117; match; request id fixed here (F8; B/policy-publish-422-unknown-1440.png) | P/30-unknown{w}, P/30-critical{w} | A/policy-publish-422-unknown-1440.png, A/policy-publish-422-critical-1440.png |
| Publish server error with request id | error | code + message, **no request id** | **fixed here** | publish-dialog.component.ts:108; F8; B/policy-publish-error-1440.png | P/30-error{w} | A/policy-publish-error-1440.png; R/policy-publish-503.png |
| List error: request id + Retry | error | code, message, details, Retry; **no request id** | **fixed here** | policy.page.html:164-186; F8; B/policy-list-error{w} | P/30-error{w} | A/policy-list-error{w}; R/policy-error.png |
| Activation/head 429 "Retry-After: 30 s · req" | 429 | code, message, waiting text; **no request id, no seconds** | **fixed here** | policy-summary.component.ts:118-146; F8; B/policy-activation-429{w} | P/30-429{w} | A/policy-activation-429{w}; R/policy-activation-429.png |
| Loading | loading | table skeleton "Loading revisions…" | match |  | P/30-loading{w} | A/policy-loading{w} |
| Empty "No policies yet" | empty | "No revisions available." | match | revision-list.component.ts:124-127 | P/30-empty{w} | R/head-policy-empty-rev.png, R/policy-empty.png |
| "No results match" (quarantine search) | nomatch | n/a | other feature | 09.3.1-T11 | P/30-nomatch{w} | n/a |
| Long case name | long | n/a | other feature | 09.3.1-T11 | P/30-long{w} | n/a |

### B. Mockup 31: usage and AI credits (surface Q or U per row)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell, settings tabs list | default | grouped horizontal tabs | deviation | #1416 (shell owner); inner scroll of tab strip at 390 is that pattern | P/31-default{w} | A/quota-default{w} |
| Title "Usage and AI credits" + icon tile | default | Q: icon + title. U: **no icon tile** | **fixed here** | usage-credits.page.html:1; Q match; U fixed here (F9; B/usage-default{w}, B/usage-default-vi{w}; usage-credits.page.spec.ts) | P/31-default{w} | A/quota-default{w}, A/usage-default{w} |
| Same title on two tabs | default | Q tab is "Quota & retention" but heading and breadcrumb say "Usage and AI credits", equal to the U tab | match | quota-panel.component.ts:159; copy; F10 not taken per the assignment | P/31-default{w} | A/quota-default{w} |
| Subtitle org · project · UTC | default | period · counter count (Q); description (U) | match | copy | P/31-default{w} | A/quota-default{w}, A/usage-default{w} |
| "Refresh usage" button | default | U: present. Q: **absent** | **fixed here** | quota-panel.component.html:6-33; U match; Q fixed here (F11; B/quota-default{w}) | P/31-default{w} | A/usage-default{w}, A/quota-default{w} |
| "Review deletion impact" header primary | default | "Save retention" opens the review | deviation | split surfaces, AUC line 54 | P/31-default{w} | A/quota-default{w} |
| Read-only note "needs project:write" | readonly | Q: forbidden note, no Save | match | retention-form.component.html:39 | P/31-default{w} | A/quota-read-only{w} |
| Context line "… grants · As of" | default | shell org + usage:read | deviation | no as-of field (AUC 33, 136) | P/31-default{w} | A/quota-default{w} |
| KPI strip container | default | Q: separate cards | **fixed here** | #1334, #1414; one attached strip, settings-page-counts; B/quota-default{w}, B/quota-blocked-vi{w} | P/31-default{w} | A/quota-default{w} |
| KPI Tenant AI balance | default/zerobal/nullbal | U: balance card (available, held, spent, ceiling, period) | deviation | 13.4.1-T7.2, AUC 50; placement | P/31-default{w}, P/31-zerobal{w}, P/31-nullbal{w} | A/usage-default{w}, A/usage-zero{w}, A/usage-no-account{w} |
| KPI Artifact storage / Egress bytes (with limit, null) | default | Q: "Daily storage counters" Stored/Egress "Unavailable" | tracked | T:S663; no tenant read op; no carried row (06.5.2 rollup has none) | P/31-default{w} | A/quota-default{w} |
| KPI Daily ingest events + other counters with limit | default | Q: data-driven metric cards with meter | match | getUsageSummary | P/31-default{w} | A/quota-default{w} |
| "Δ unavailable, no prior snapshot" | default | absent | tracked | T:S663; no prior-period data (AUC 134) | P/31-default{w} | A/quota-default{w} |
| Counter unavailable ("—", "not inferred") | nullbal | "Unavailable" + reason | match |  | P/31-nullbal{w} | A/quota-unavailable-metric{w} |
| Blocked: card message "Uploads blocked by quota" | blocked | pill icon+text on card and state table | match | AC3 ok | P/31-blocked{w} | A/quota-blocked{w} |
| "Usage by action" panel title | default | U: captioned table | match | AUC 52 | P/31-default{w} | A/usage-default{w} |
| Period and usage-context selects, "rows filtered" note | default/nomatch | absent | deviation | OI-13-504, AUC 37 | P/31-default{w}, P/31-nomatch{w} | A/usage-default{w} |
| Column chart "Credits by UTC period" + "View as records" | default | absent | deviation | AUC 52, 135 | P/31-default{w} | A/usage-default{w} |
| Donut "Credits by action" + legend | default | absent (table rows) | deviation | AUC 135 | P/31-default{w} | A/usage-default{w} |
| "Ranked project usage" bar + share | default | "Usage by project" table | deviation | AUC 50, 135 | P/31-default{w} | A/usage-default{w} |
| Records columns Action, Credits, calls | default | Action, Credits, Calls | match | AUC 52 | P/31-default{w} | A/usage-default{w} |
| Records columns Recorded, Source; "View" per row; record dialogs ck/tc/tr/sm/lf | dialog | absent | deviation | AUC 38, 137 | P/31-dialog-view{w}, P/31-dialog-view-tc{w}, P/31-dialog-view-tr{w}, P/31-dialog-view-sm{w}, P/31-dialog-view-lf{w} | A/usage-default{w} |
| Footnote "period totals … As of" | default | calls explanation line | match | as-of: no field | P/31-default{w} | A/usage-default{w} |
| "Tenant credit balance" ledger: limit, shared note | default | ceiling + org-wide note | match |  | P/31-default{w} | A/usage-default{w} |
| Checklist estimate, balance as-of | default | absent | deviation | AUC 33, 39 | P/31-default{w} | A/usage-default{w} |
| "Retention window / Project settings · name" card | default | Q: "Project retention" card with project select | match |  | P/31-default{w} | A/quota-default{w} |
| Current retention | default | artifact and metadata days | match |  | P/31-default{w} | A/quota-default{w} |
| Proposed window select | default | two number inputs + Save | deviation | contract takes two integer windows (09.7.1-T5) | P/31-default{w} | A/quota-default{w} |
| Affected artifacts / eligible storage / earliest affected | default/impactnone/stale | absent | tracked | T:S663; (artifact preview); no preview op | P/31-default{w}, P/31-impactnone{w}, P/31-stale{w} | A/quota-default{w} |
| "Links may become unavailable sooner" note | default | card description | match |  | P/31-default{w} | A/quota-default{w} |
| "Server-declared quota state" + warned_at/blocked_at | default | "Recorded quota state" table + view dialog | match |  | P/31-default{w} | A/quota-default{w}, A/quota-view-dialog{w} |
| State table pill and "Actions" header | 390 | vi pill **truncated** ("Chưa ghi nhận cảnh …"); en header **breaks mid-word** "Action/s" | **fixed here** | AC6, AC3; quota-panel.component.html:220-265; F12; B/quota-default-vi-390.png, B/quota-blocked-vi-390.png, B/quota-default-390.png | P/31-default-390.png | A/quota-default-vi-390.png, A/quota-default-390.png |
| Disclosure "Illustrative generation estimates" | default | absent | deviation | AUC 39 | P/31-default{w} | A/usage-default{w} |
| Disclosure "Source records" | default | absent | deviation | AUC 38 | P/31-default{w} | A/usage-default{w} |
| Per-project breakdown | per-project | Q: "<metric> by project" table + view dialog + pager | added | getUsageSummary projects | n/a | A/quota-per-project{w}, A/quota-view-dialog-project{w} |
| Per-project "Unavailable" limit | per-project | **wraps mid-word** "Unavai/lable" at 900 and 1440 | **fixed here** | AC6; root `wrap-anywhere`, quota-panel.component.html:2; F13; B/quota-per-project{w}, B/quota-per-project-vi{w} | n/a | A/quota-per-project-1440.png |
| Pager with no projects | default | orphan **"Showing 0–0"** under KPI cards | **fixed here** | quota-panel.component.html:182-191; F14; B/quota-default{w} | n/a | A/quota-default{w} |
| Per-project pager inset (31, on Quota and retention) | per-project, 1440 and 390, en/vi | pager text sat flush on the card edge (x 248 / 12); now inset 16 px like the members list. Members (28) and secrets (29) pagers were already inset | fixed here | settings-pager-inset.spec.ts | n/a | AA quota-{en,vi}-light-{w}.png |
| Deletion impact dialog: title names project | dialog | generic "Review deletion impact" | **fixed here** | retention-form.component.html:174-230; F15; B/quota-retention-confirm-1440.png, B/quota-retention-confirm-vi-1440.png, B/quota-retention-confirm-ticked-1440.png | P/31-dialog-impact-1440.png | A/quota-retention-confirm-1440.png |
| Dialog: current → proposed ledger | dialog | present | match |  | P/31-dialog-impact-1440.png | A/quota-retention-confirm-1440.png |
| Dialog: affected rows | dialog | absent | tracked | T:S663; (artifact preview) | P/31-dialog-impact-1440.png | A/quota-retention-confirm-1440.png |
| Dialog: consent checkbox, Save disabled until ticked | dialog | absent | **fixed here** | AC7; F15; B/quota-retention-confirm-1440.png, B/quota-retention-confirm-vi-1440.png, B/quota-retention-confirm-ticked-1440.png | P/31-dialog-impact-1440.png | A/quota-retention-confirm-1440.png |
| Dialog at 390 | dialog | writes desktop-only | deviation | #1418 (mockup 390 also shows no dialog) | P/31-dialog-impact-390.png | A/quota-default-390.png |
| Submitting "Saving retention" | submitting | disabled controls | match | retention.store | P/31-submitting{w} | R/quota-save-submitting.png |
| Success "Retention saved" | success | success feedback | match | retention-form.component.html:159 | P/31-success{w} | A/quota-retention-saved-1440.png |
| Invalid value | n/a | value 0 opens the destructive confirm, no client check | **fixed here** | AC7; F16; B/quota-retention-invalid-1440.png | n/a | A/quota-retention-invalid-1440.png |
| Save error "Request req-ret-503", value retained | saveerror | message, **no request id** | **fixed here** | retention-form.component.html:152-166, retention.store.ts; F17; B/quota-retention-save-422-1440.png | P/31-saveerror{w} | A/quota-retention-save-error-1440.png, A/quota-retention-save-422-1440.png; R/quota-save-503.png |
| Write 403 with request id | 403 | message, **no request id** | **fixed here** | same; F17; B/quota-retention-save-422-1440.png (same note component; 403 asserted in specs, not re-shot) | P/31-403{w} | A/quota-retention-save-403-1440.png; R/quota-save-403.png |
| Write 404 | 404 | "project was not found" | **fixed here** | match; request id fixed here (F17; B/quota-retention-save-422-1440.png (same note component)) | P/31-404{w} | A/quota-retention-save-404-1440.png; R/quota-save-404.png |
| Write 429 Retry-After + request id | 429 | message, **no seconds, no request id** | **fixed here** | F17; B/quota-retention-save-422-1440.png (same note component; not re-shot, and no retention spec drives a 429 write: the shared Retry-After line is asserted only in the quota panel spec) | P/31-429{w} | A/quota-retention-save-429-1440.png; R/quota-save-429.png |
| 412 linked edit conflict | 412 | 409 project_deleting only | deviation | setRetentionPolicy declares no 412 (contracts/openapi.yaml:3637-3728); 409 project_deleting is the only conflict; owner question of task file §3 still open | P/31-412{w}, P/31-reloaded{w} | A/quota-retention-save-409-1440.png; R/quota-save-412.png (stubbed) |
| Retention read 403/404/429 | read errors | message, no request id | **fixed here** | retention.store.ts; F17; B/quota-retention-error{w} | P/31-403{w}, P/31-404{w}, P/31-429{w} | A/quota-retention-403{w}, -404{w}, -429{w}, -error{w}; R/quota-retention-read-403.png, -404.png, -429.png, -503.png |
| Usage summary error: request id + Retry | error/tableerror | Q: "failed" + Retry, **no request id**; U: code + request id + Retry | **fixed here** | quota-panel.component.html:127-134, quota.store.ts; Q fixed here (F17; B/quota-error{w}); U match | P/31-error{w}, P/31-tableerror{w} | A/quota-error{w}, A/usage-error{w}; R/quota-error.png, R/usage-error.png |
| Usage 429 | 429 | U: retry-after + code + request id | match | shared app-request-state | P/31-429{w} | A/usage-429{w}; R/usage-429.png |
| Usage 401/403/404 |  | U: 403 → /forbidden, 404 shared not-found (no request id, anti-enumeration); Q: shared panel | match | U; Q 403/404 driven; 401 not rendered for Q | P/31-401{w}, P/31-403{w}, P/31-404{w} | A/usage-403{w}, A/usage-404{w}; R/quota-403.png, R/quota-404.png |
| Loading | loading | Q and U skeleton/loading pattern | match |  | P/31-loading{w} | A/quota-loading{w}, A/usage-loading{w} |
| Empty period "balance retained" | empty/usageonly | U: empty tables, balance kept; Q: empty note | match |  | P/31-empty{w}, P/31-usageonly{w} | A/usage-empty{w}, A/quota-empty{w} |
| AI generation off (opt-out) | optout | U: no-grant/no-account copy | match | nearest state | P/31-optout{w} | A/usage-no-grant{w}, A/usage-unmetered{w} |
| Missing count | missingcount | "Unavailable", not inferred | match | usage-credits.page.html | P/31-missingcount{w} | R/usage-missing-count.png, R/usage-missing-action-list.png (fixture answer patched) |
| Stale / refreshed snapshot | staleusage/refreshed | U: stale warning after a failed refresh (503 with wait, 500 with Retry); a later good read clears it | match | usage-credits.page.html | P/31-staleusage{w}, P/31-refreshed{w} | R/usage-stale-503.png, R/usage-stale-500.png, R/usage-refreshed.png (second read failed by stub) |
| Retention only | retentiononly | Q retention card stands alone | match |  | P/31-retentiononly{w} | A/quota-default{w} |
| Long values | long | wraps | **fixed here** | F12, F13; `runner_minutes` still breaks mid-word at 390, as on base | P/31-long{w} | A/quota-per-project{w} |
| Phase 1 / admin variants | phase1/2, admin | phase gating of routes | match | ACTIVE_PHASE unchanged | P/31-phase1{w}, P/31-phase2{w}, P/31-admin{w} | A/quota-default{w} |

### C. State matrix

| State | 30 policy | 31 Q (quota/retention) | 31 U (usage) |
|---|---|---|---|
| default | A/policy-default{w} | A/quota-default{w} | A/usage-default{w} |
| loading | A/policy-loading{w} | A/quota-loading{w} | A/usage-loading{w} |
| empty | R/policy-empty, R/head-policy-empty-rev | A/quota-empty{w} | A/usage-empty{w} |
| error + request id | list R/policy-error, publish R/policy-publish-503 | A/quota-error{w}, A/quota-retention-error{w} | A/usage-error{w} |
| 403 | activation R/policy-activation-403; list R/policy-403; publish R/policy-publish-403 | retention read R/quota-retention-read-403, save R/quota-save-403; usage summary R/quota-403 | A/usage-403{w} |
| 404 | activation R/policy-activation-404, head A/policy-head-404{w}; list R/policy-404; publish R/policy-publish-404 | retention read R/quota-retention-read-404, save R/quota-save-404; usage summary R/quota-404 | A/usage-404{w} |
| 412 | R/policy-publish-412-footer (stubbed) | no retention 412 in the contract (openapi.yaml:3637-3728) | no write |
| 429 | activation R/policy-activation-429; list R/policy-429; publish R/policy-publish-429 | retention read R/quota-retention-read-429, save R/quota-save-429; usage summary R/quota-429 | A/usage-429{w} |
| dialogs | view A/policy-view-dialog{w}; publish -1440 (#1418) | view A/quota-view-dialog{w}, -project{w}; confirm -1440 (#1418) | none |
| 401 | not rendered | not rendered | not rendered |

Note: `policy-revision-error{w}` and `policy-seed-error-1440` were also driven; the seed error shows nothing (body served from the loaded revision).

## Screens 32-33: audit log, security events

`P32` = `.local/s789-fidelity/prototype/32-audit-log-`, `P33` = `.local/s789-fidelity/prototype/33-security-events-`, `A` = `.local/s789-fidelity/app/` (before), `AA` = `.local/s789-fidelity/app-after/` (after, final build). `{w}` = 1440 and 390.
App routes: audit `/orgs/{o}/settings/audit` (G1). Security `/dev/settings-security-events/orgs/{o}?fixture.variant.listPermissions=settings-admin` (G2; the tab route is "Not found" in this build, so **not rendered: settings shell/tabs around screen 33**).
Errors 401/403/404/429/500/503, hanging loads and export failures are network stubs injected into the in-bundle fixture `respond()` (`.local/s789-fidelity/scripts/audsec/lib.mjs`). No fixture file changed.
### Screen 32: audit log

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell: sidebar, top bar, breadcrumb, scope switchers | default | v3 shell | deviation | brief; #1415/#1416 | P32default-{w}.png | AA audit-default-{w}.png |
| Settings tabs | default | grouped tabs | deviation | brief; #1416 | P32default-{w}.png | AA audit-default-{w}.png |
| Header icon tile + h1 | default | same | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| Header facts line | default | org + loaded/support counts | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| "Security events" secondary action | default | fixed (A1): add header link, shown only when the security-events tab is available (`isSettingsTabAvailable`; absent in G1) | fixed here | settings-tabs.ts:122-129 | P32default-{w}.png | AA audit-default-{w}.png |
| "Export filtered CSV" primary | default | "Export CSV" primary | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| Header without actions on failed load | 403/404/429/error | fixed (A2): do not offer export while the list load failed (at least 403/404: hide, or native `disabled` + reason) | fixed here | AC7 | P32403-{w}.png | AA audit-403-{w}.png, AA audit-404-{w}.png |
| Export scope caption | default | fixed (A3): one caption line with org name, no UUID; keep applied filters visible | fixed here | - | P32default-{w}.png | AA audit-default-{w}.png |
| Support-history caption; "org · permission · As of" line | default | org + permission in settings header; rest absent | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| KPI strip (one joined card, dividers) | default | fixed (A4): joined strip (keep same pattern as other settings screens) | fixed here | components-v3.css:74-77 | P32default-{w}.png | AA audit-default-{w}.png |
| KPI strip 2x2 at 390 | default | fixed (A5): 2 columns at 390 | fixed here | audit.page.html:39 | P32default-390.png | AA audit-default-390.png |
| KPI Recorded / Support / Export bound | default | same three | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| KPI Scope = project; project-scoped export (carried "project export (32)") | default | fixed (A6): `listAudit` serves `project_id` today (< 1/2 day): project select in Filters fed by the session project list, URL param, scope caption + KPI value, hint that only project-tagged actions since the tag match; client export walks `listAudit`, so it is scoped too (`exportAudit` ignores `project_id`, unused) | fixed here | types.gen.ts:12833-12835; audit-data.service.ts:14-16 | P32default-{w}.png | AA audit-default-{w}.png |
| "Administrative activity" title + subtitle | default | title; no subtitle (scope is A3) | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| "Newest first" badge | default | status pill with icon | match | ui-rules.md:5 | P32default-{w}.png | AA audit-default-{w}.png |
| Inline filters Actor/Action/Object/From/To + Clear | default | compact toolbar + Filters popover | deviation | brief; #1417 | P32default-{w}.png | AA audit-filters-open-{w}.png |
| Actor text filter, date-only range | default | actor type select, datetime | deviation | listAudit takes `actor_type` and instants (contracts/openapi.yaml:6022-6069) | P32default-{w}.png | AA audit-filters-open-{w}.png |
| (app) Filters popover box | filters open | was: panel height is capped, `overflow: visible`: content spills out (390x900 by 22px; 390x667 and 1440x600 much more; top off-screen) | fixed here | measured: 390x667 panel bottom 335, Apply bottom 473 | - | AA filter-audit-{1440x600,1440x900,390x667}-{en,vi}.png, AA audit-filters-open-{w}.png |
| Table: actor name + role | default | actor type pill + id (name/role not served) | tracked | T:S663; 02.7.1-T3 (read API); AuditEntryDto types.gen.ts:2318 | P32default-{w}.png | AA audit-default-{w}.png |
| "Support access" badge | default | warning pill, icon + text | match | AC3 | P32default-{w}.png | AA audit-support-{w}.png |
| "Grant sg-41" link (row) | default | fixed (A8): link to Support access tab, only when that tab is available (dialog link too) | fixed here | settings-tabs.ts:130-137 | P32default-{w}.png | AA audit-support-{w}.png |
| Action column in mono | default | fixed (A9): raw action codes in `font-mono` | fixed here | - | P32default-{w}.png | AA audit-default-{w}.png |
| Object, Time UTC columns | default | same | match | - | P32default-{w}.png | AA audit-default-{w}.png |
| Request ID column | default | fixed (A10): add column (`request_id`, copyable identifier) | fixed here | types.gen.ts:2328 | P32default-{w}.png | AA audit-default-{w}.png |
| Detail "View" button | default | eye icon row action | deviation | ui-rules.md:42; UI63 | P32default-{w}.png | AA audit-default-{w}.png |
| (app) visible "Audit activity" caption | default | fixed (A11): caption `sr-only` (as security table) | fixed here | - | P32default-{w}.png | AA audit-default-{w}.png |
| Footer count, Previous/Next | default, paged | shared pager | deviation | ui-rules.md:40; UI26 | P32default-{w}.png | AA audit-paged-{w}.png |
| Footer pager inset | default, 1440 and 390, en/vi | pager text sat flush on the card edge (x 249 / 13); now inset 16 px (`px-4 py-3`) like the members list. Members (28) and secrets (29) pagers were already inset | fixed here | settings-pager-inset.spec.ts | P32default-{w}.png | AA audit-{en,vi}-light-{w}.png |
| "Recent changes" rail | default | fixed (A12): side rail of newest loaded rows (action, actor, time), stacks below on narrow | fixed here | ui-rules.md:97 | P32default-{w}.png | AA audit-default-{w}.png |
| "Chain integrity" panel, result, scope, time | default/verified/running/failed | absent (no SDK operation) | tracked | T:S663; ("chain verification"); receiver 11.5.2-T3; sdk.gen.ts: no verify op | P32default-{w}.png, P32verified/running/failed-{w}.png | AA audit-default-{w}.png |
| Footnote on excluded metadata / audited exports | default | fixed (A13): add footnote (en+vi). Omit "Exports are audited": the client export reads `listAudit`, not the audited `exportAudit` | fixed here | audit-data.service.ts:14-16 | P32default-{w}.png | AA audit-default-{w}.png |
| "Use a desktop to make changes", no export | 390 | export shown | deviation | brief; #1418 (export is a read) | P32default-390.png | AA audit-default-390.png |
| Stacked rows | 390 | shared stacked records | match | ui-rules.md:5 | P32default-390.png | AA audit-default-390.png |
| Detail dialog: two-column label/value rows, footer Close | dialog view, audit-ret/heal/partial/long/pol | fixed (A14): aligned label/value rows with dividers, compact copy, footer Close | fixed here | UI39 ui-rules.md:67 | P32dialog-view-{w}.png, P32dialog-audit-{ret,heal,partial,long,pol}-{w}.png | AA audit-dialog-view-{w}.png, AA audit-dialog-long-{w}.png |
| Dialog Role row | dialog | not served | tracked | T:S663; 02.7.1-T3; AuditEntryDto | P32dialog-view-{w}.png | AA audit-dialog-view-{w}.png |
| Dialog "Revision / scope metadata" | dialog | before/after hash shown; metadata values not shown (needs a client key allowlist) | tracked | T:S663; audit-taxonomy.md:76; audit-table.component.spec (only the support grant key is printed) | P32dialog-view-{w}.png | AA audit-dialog-view-{w}.png |
| Dialog support note | dialog support | fixed (A16): one note box, grant id once | fixed here | - | P32dialog-view-{w}.png | AA audit-dialog-support-{w}.png |
| "Inspect support grant" link | dialog support | fixed (A8): (same) | fixed here | - | P32dialog-view-{w}.png | AA audit-dialog-support-{w}.png |
| "Export filtered CSV?" confirm dialog, required audit reason | dialog csv | direct export with inline scope | deviation | 09.7.1-T6 (direct bounded export); exportAudit takes no reason (contracts/openapi.yaml:6072) | P32dialog-csv-1440.png (mockup has no 390) | AA audit-exporting-{w}.png |
| Exporting / exported notes | exporting, exported | fixed (A17): note banner like the capped one | fixed here | - | P32exporting-{w}.png, P32exported-{w}.png | AA audit-exporting-{w}.png, AA audit-exported-{w}.png |
| Capped note | capped | banner | match | - | P32capped-{w}.png | AA audit-capped-{w}.png |
| CSV failed note | csvfail | fixed (A18): shared error state (request id, Retry-After, normal-width button) | fixed here | - | P32csvfail-{w}.png | AA audit-export-failed-{w}.png |
| (app) paging error | - | fixed (A19): same as A18 | fixed here | - | - | AA audit-paging-error-{w}.png |
| Error panel with request id, Retry | error | 500: shared panel with request id | match | - | P32error-{w}.png | AA audit-error-500-{w}.png |
| One error panel | 503/429 | fixed (A20): remove the extra alert (`audit.page.html` `hlmAlert` block) | fixed here | - | P32429-{w}.png | AA audit-429-{w}.png, AA audit-error-503-{w}.png |
| Not authorized / Not found | 403/404 | fixed (A20): (same): leaks what request-state hides for 403/404 | fixed here | request-state.component.spec.ts:163-195 | P32403-{w}.png, P32404-{w}.png | AA audit-403-{w}.png, AA audit-404-{w}.png |
| Request id on 403/404 | 403/404 | none | deviation | 00 §9.2 anti-enumeration (one undifferentiated 403/404); request-state.component.spec.ts:163-195 | P32403-{w}.png | AA audit-403-{w}.png |
| "Sign in again" panel | 401 | redirect to login "session expired" | deviation | 02.3.2-T1.1 (401 codes); contracts/openapi.yaml:6058 | P32401-{w}.png | AA audit-401-{w}.png |
| Loading panel | loading | shared table skeleton | match | shared loading pattern | P32loading-{w}.png | AA audit-loading-{w}.png |
| Empty, no match | empty, nomatch | same, Clear filters | match | - | P32empty-{w}.png, P32nomatch-{w}.png | AA audit-empty-{w}.png, AA audit-nomatch-{w}.png |
| Version-conflict banner | 412 | not reachable | deviation | read-only screen; listAudit declares no 412 (contracts/openapi.yaml:6022-6069) | P32412-{w}.png | not rendered: no write |
| Historical-support banners | expired, revoked | absent | tracked | T:S663; 09.7.1-T10 (needs `listSupportGrants`, G2 `support:read`); settings-tabs.ts:130-137 | P32expired-{w}.png, P32revoked-{w}.png | not rendered: feature absent |
| Partial / long / approval rows | partial, long, approval | same table, truncation/wrap | match | - | P32partial-{w}.png, P32long-{w}.png, P32approval-{w}.png | AA audit-long-{w}.png |
| (app) unapplied-filters hint, range error | - | present, export disabled with reason | added | AC7 | - | AA audit-unapplied-{w}.png, AA audit-422-range-{w}.png |

### Screen 33: security events

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Header icon, h1, facts line | default | same | match | - | P33default-{w}.png | AA security-default-{w}.png |
| "Audit log" secondary | default | fixed (S1): header link, only when audit tab available | fixed here | settings-tabs.ts | P33default-{w}.png | AA security-default-{w}.png |
| "Inspect newest event" primary | default | fixed (S2): header primary opening the first row's dialog; disabled with reason when no rows | fixed here | AC7 | P33default-{w}.png | AA security-default-{w}.png |
| (app) "Apply filters" primary | default | fixed (S3): outline (else two primaries after S2) | fixed here | AC7 | - | AA security-default-{w}.png |
| Settings tabs, captions | default | dev route has none | deviation | #1416 (grouped tabs) | P33default-{w}.png | not rendered: G2 harness, the dev route has no settings shell |
| KPI joined strip | default | fixed (S4): joined strip (as A4) | fixed here | components-v3.css:74-77 | P33default-{w}.png | AA security-default-{w}.png |
| KPI 2x2 at 390, 4 values | default | same; "Critical" instead of "High" | match | - | P33default-390.png | AA security-default-390.png |
| "Recent activity" + Newest first | default | same | match | - | P33default-{w}.png | AA security-default-{w}.png |
| Panel subtitle (scope) | default | fixed (S5): put as heading subtitle | fixed here | - | P33default-{w}.png | AA security-default-{w}.png |
| "Event or principal" search (carried "principal search (33)") | default | absent; `listSecurityEvents` takes cursor, limit, project_id, type, severity, from, to only | tracked | T:S663; ListSecurityEventsData | P33default-{w}.png | AA security-default-{w}.png |
| (app) Project id input | default | UUID text field | added | contract filter (listSecurityEvents project id) | - | AA security-default-{w}.png |
| Event type select | default | same | match | - | P33default-{w}.png | AA security-default-{w}.png |
| Severity select | default | fixed (S6): select inside the filter row | fixed here | - | P33default-{w}.png | AA security-severity-{w}.png |
| One filter row, Clear at end | default | fixed (S7): one wrapping row | fixed here | - | P33default-{w}.png | AA security-default-{w}.png |
| From/To (date) | default | datetime-local | match | - | P33default-{w}.png | AA security-default-{w}.png |
| Event column "label + id · type" | default | fixed (S8): add type to the secondary line | fixed here | - | P33default-{w}.png | AA security-default-{w}.png |
| Event label fully readable | 900, vi | fixed (S9): wrap the label | fixed here | AC6 | - | AA security-vi-light-900.png |
| Severity badge | default | pill icon + text | match | AC3 | P33default-{w}.png | AA security-default-{w}.png |
| Principal | default | fixed (S10): localize actor kind (reuse audit actor labels), en+vi; also in dialog | fixed here | AC6 | P33default-{w}.png | AA security-vi-light-1440.png |
| Time UTC | default | same | match | - | P33default-{w}.png | AA security-default-{w}.png |
| Request ID | default | fixed (S11): copyable identifier; drop `max-w-[12ch]` when stacked | fixed here | security-events-table.component.ts:69-78 | P33default-{w}.png | AA security-default-{w}.png |
| "View" button | default | eye icon | deviation | ui-rules.md:42; UI63 | P33default-{w}.png | AA security-default-{w}.png |
| Footer, Previous/Next | default, page 2 | shared pager | deviation | ui-rules.md:40; UI26 | P33default-{w}.png | AA security-page-2-{w}.png |
| Footer pager inset | default, 1440 and 390, en/vi | pager text and buttons sat flush on the card edges (text x 249 / 13); now inset 16 px (`px-4 py-3`) like the members list. Members (28) and secrets (29) pagers were already inset | fixed here | settings-pager-inset.spec.ts | P33default-{w}.png | AA security-{en,vi}-light-{w}.png |
| "Safe event data" panel + Read only | default | same (+ V1 injection note: added) | match | - | P33default-{w}.png | AA security-default-{w}.png |
| Stacked rows | 390 | shared stacked records | match | ui-rules.md:5 | P33default-390.png | AA security-default-390.png |
| Dialog: two-column rows, footer Close | dialog view, security-auth/probe/long | fixed (S12): as A14 | fixed here | UI39 | P33dialog-view-{w}.png, P33dialog-security-{auth,probe,long}-{w}.png | AA security-dialog-view-{w}.png |
| Dialog Reason / metadata rows | dialog | fixed (S13): render `details` as labelled rows | fixed here | - | P33dialog-security-auth-{w}.png | AA security-dialog-view-{w}.png |
| Dialog Project, Request, Type, Principal, Time, Severity | dialog | same (severity/time in header) | match | - | P33dialog-view-{w}.png | AA security-dialog-view-{w}.png |
| Dialog Scope, Expires | dialog support | not supplied by endpoint (said in dialog) | tracked | T:S663; 09.7.1-T10 (`listSupportGrants`, G2) | P33dialog-view-{w}.png | AA security-dialog-support-{w}.png |
| "View grant activity in audit log" | dialog support | missing; `listAudit` has no grant filter | tracked | T:S663; ListAuditData has no grant filter | P33dialog-view-{w}.png | AA security-dialog-support-{w}.png |
| "Inspect grant sg-41" | dialog support | fixed (S14): link to Support access tab when available | fixed here | settings-tabs.ts:130-137 | P33dialog-view-{w}.png | AA security-dialog-support-{w}.png |
| "Event detail unavailable" dialog + banner | detail-off, unavailable | the state exists in code; paging and filtering close the dialog first, so it could not be produced | tracked | T:S663 (to be added to the carried row); record-view.ts | P33dialog-detail-off-{w}.png, P33unavailable-{w}.png | not rendered |
| Loading, empty, no match | loading, empty, nomatch | shared patterns | match | - | P33loading/empty/nomatch-{w}.png | AA security-loading-{w}.png, security-empty-{w}.png, security-nomatch-{w}.png |
| Error + request id; 429 | error, 429 | one panel, request id, Retry-After | match | - | P33error-{w}.png, P33429-{w}.png | AA security-error-500-{w}.png, AA security-error-503-{w}.png, AA security-429-{w}.png |
| 403/404 | 403/404 | generic panel, no request id | deviation | 00 §9.2 anti-enumeration (one undifferentiated 403/404); request-state.component.spec.ts:163-195 | P33403-{w}.png, P33404-{w}.png | AA security-403-{w}.png, AA security-404-{w}.png, AA security-403-guard-{w}.png |
| 401 panel | 401 | login redirect | deviation | 02.3.2-T1.1 (401 codes); contracts/openapi.yaml:6292 | P33401-{w}.png | AA security-401-{w}.png |
| 412 banner | 412 | - | deviation | read-only screen; listSecurityEvents declares no 412 (contracts/openapi.yaml:6246-6303) | P33412-{w}.png | not rendered: no write |
| Range error | 422 | error summary + field errors | match | - | P33422-{w}.png | AA security-422-range-{w}.png |
| Restricted-records banner | restricted | absent | tracked | T:S663; 11.5.1-T5 (no contract field); SecurityEventItem | P33restricted-{w}.png | not rendered: no contract |
| V2 catalog banner | v2 | V1 only | other feature | 11.4.1-T2 / V2 phase; 09.7.1 AC9 | P33v2-{w}.png | not rendered: V2 phase |
| Expired-support banner | expired | absent | tracked | T:S663; 09.7.1-T10 | P33expired-{w}.png | not rendered: feature absent |
| Success note, long values | success, long | no toast; long ids shown in dialog | match | - | P33success-{w}.png, P33long-{w}.png | AA security-default-{w}.png |
| (app) stale page + next-page error | - | rows kept, error with request id | added | - | - | AA security-stale-error-{w}.png |

### State matrix

| State | Audit | Security |
|---|---|---|
| loading | AA audit-loading-{w}.png | AA security-loading-{w}.png |
| empty / no match | AA audit-empty-{w}.png / AA audit-nomatch-{w}.png | AA security-empty-{w}.png / AA security-nomatch-{w}.png |
| error with request id | AA audit-error-500-{w}.png, AA audit-error-503-{w}.png | AA security-error-500-{w}.png, AA security-error-503-{w}.png |
| 401 | AA audit-401-{w}.png | AA security-401-{w}.png |
| 403 (response / missing grant) | AA audit-403-{w}.png / AA audit-403-guard-{w}.png | AA security-403-{w}.png / AA security-403-guard-{w}.png |
| 404 | AA audit-404-{w}.png | AA security-404-{w}.png |
| 412 | not rendered: no write on this screen | not rendered: no write on this screen |
| 429 | AA audit-429-{w}.png | AA security-429-{w}.png |
| 422 range | AA audit-422-range-{w}.png | AA security-422-range-{w}.png |
| detail dialog (normal / support / long) | A audit-dialog-view / dialog-support / dialog-long-{w}.png | A security-dialog-view / dialog-support-{w}.png |
| filters | AA audit-filters-open-{w}.png, AA audit-unapplied-{w}.png | AA security-severity-{w}.png |
| export running/done/capped/failed | A audit-exporting/exported/capped/export-failed-{w}.png | n/a |
| paging / paging error | AA audit-paged-{w}.png / AA audit-paging-error-{w}.png | AA security-page-2-{w}.png / AA security-stale-error-{w}.png |
| 200-page cap | n/a | not rendered: needs 200 cursor pages; not in mockup |

## UX pass (ui-ux-pro-max, changed screens)

Run at `1fe247994` on the renders above; exceptions found there were fixed afterwards (specs named, after-shots in
`B/`). Rule ids are from its quick reference.

| Category | Rules checked | Found, then fixed | Still open |
|---|---|---|---|
| 1 Accessibility | color-contrast, focus-states, keyboard-nav, aria-labels, heading-hierarchy, color-not-only, escape-routes | focus return to an email-link opener (member-list.component.spec.ts) | none |
| 2 Touch | touch-target-size, loading-buttons, error-feedback | none | target size not measured (no touch emulation) |
| 3 Performance | content-jumping | none | none |
| 4 Style, icons | consistency, icon-style-consistent, primary-action, state-clarity | usage title icon tile (usage-credits.page.spec.ts) | none |
| 5 Layout, responsive | horizontal-scroll, content-priority, compact-label-overflow, visual-hierarchy | policy KPI identifiers at 390, quota counters wrap four per row (settings-quota.strip.spec.ts), secrets status pill (vi, 768), security Request id column, members card order at 390 | secrets desktop notice flush to the edge at 390 (also on base) |
| 6 Typography, colour | truncation-strategy, long-token-wrapping, color-dark-mode | audit identifiers and Action column, security type line (security stacks at 900; audit time wraps below 72rem) | `runner_minutes` breaks mid-word at 390 (also on base) |
| 7 Motion | reduced-motion, layout-shift-avoid | none | not measured; no new motion |
| 8 Forms, feedback | disabled-states, aria-live-errors, confirmation-dialogs, error-recovery, empty-states | consent reason text, rotate request id inside `role="alert"`, role-removal confirm not passable by Retry | none |
| 9 Navigation | nav-state-active, breadcrumb-web, modal-escape, state-preservation | project link no longer loads the whole organization first | none |

## Replaced geometry assertions (`git diff 440ede36c -- apps/web/e2e`)

| Spec | Old assertion | New assertion |
|---|---|---|
| `settings-layout.spec.ts` | role columns at intrinsic width at 1440, 1024 and 768; record layout at 390 only | intrinsic width and no region scroll on the wide container; labelled records, no region or page scroll at 1024, 768 and 390 |
| `settings-policy.layout.spec.ts` | view dialog up to 1024px wide, 1/2/3 field columns; 2 tabs | up to 760px, one column at every width; 3 tabs (Values added) |
| `settings-policy.layout.spec.ts` | none | added: KPI identifier head and tail at least 48px at 390 |
| `settings-audit.spec.ts` | visible caption as wide as the table | caption is the table's accessible name only (the card header titles it) |
| `settings-audit.spec.ts` | first Tab stop is the request Copy | actor, object, request Copy, then Support access; full Tab ring stays in the dialog (focus order, not geometry) |
| `settings-policy.summary.spec.ts` | waiting Retry is `aria-disabled` and keeps focus | natively disabled and described by the wait text (behaviour, not geometry) |
| `settings-fit.spec.ts`, `filter-popover.spec.ts`, `settings-quota.strip.spec.ts` | new files | nothing replaced |

Other changed specs (`conflict-dialog`, `settings-members*`, `settings-policy.spec`, `settings-retention`, `settings-secrets*`) add consent
or confirm steps and shared helpers; they replace no geometry assertion.

## Not rendered in a browser

- The "Security events" and support-grant links point at G2 tabs that this build does not ship: unit tests only.
- Secrets (29), policy (30) and security events (33) render on their G2 or G4 development routes, without the
  settings shell and tabs.
- Audit and security 412, restricted, v2 and expired banners, the "event detail unavailable" dialog, the 200-page
  cap, and 401 on screens 30-31.
- Write dialogs and write errors at 390: writes are desktop-only (#1418).
