# Operator console, tenants and support: fidelity and state check

Reference: `docs/design/console/06-tenants.html` and `docs/design/console/README.md`. App:
`npm run build:console`, served under the CSP template by
`apps/web/e2e/console/serve-console.mjs` with a mocked operator API
(`apps/web/e2e/console/tenants.spec.ts`). Both were rendered at 1440 and 390. Screenshots are local
and not committed. Data, names and dates are not compared. Accepted S755 and S756 deviations still
apply.

Verdicts: **match**, **deviation** (with what decides it), **added** (required by the server
contract or the task, not drawn), **not built** (another task or gate).

## States

| Prototype state                         | App state                                                               | Verdict                                                                                                                                                                 |
| --------------------------------------- | ----------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| default                                 | `tenants-default`                                                       | match; open-by-id field, billing:write scope and the request lead are added                                                                                             |
| loading                                 | `tenants-loading`                                                       | match (shared loading pattern); the request form and my requests keep their own loading                                                                                 |
| empty                                   | `tenants-empty`                                                         | match; no table, paging footer or "No organization selected"; the request form and my requests stay                                                                     |
| error                                   | `tenants-error`                                                         | deviation: shared load-failure view inside the directory card; the rest of the screen stays                                                                             |
| success                                 | `tenants-success`                                                       | match; the notice holds focus, gives the request's deadline and has "Check again", until decided                                                                        |
| invalid                                 | `tenants-invalid`, `tenants-incomplete`                                 | deviation: shared error summary and field feedback (S755); the typed reason is kept                                                                                     |
| refused                                 | `tenants-refused`                                                       | match; the usage card with its own "Request usage access" is added                                                                                                      |
| pending                                 | `tenants-pending`                                                       | match for the waiting notice; added: the organization heading, the usage card with "Request usage access", "Check again"; the console checks by itself for five minutes |
| granted                                 | `tenants-granted`, `tenants-granted-usage`                              | match for projects and usage; see the element table                                                                                                                     |
| granted-read                            | `tenants-granted-read`                                                  | match                                                                                                                                                                   |
| grant-expired                           | `tenants-grant-expired`                                                 | match; organization data is cleared and the heading takes focus                                                                                                         |
| expired                                 | `tenants-expired`                                                       | deviation: shared shell behaviour, the operator sign-in page with the same message                                                                                      |
| reauth-command                          | none                                                                    | not built: no command on this screen needs a recent sign-in                                                                                                             |
| confirm-delete                          | none                                                                    | not built: organization deletion (13.12.5) is not built; no button, scope or card                                                                                       |
| delete-queued, -running, -done, -failed | none                                                                    | not built: the same                                                                                                                                                     |
| Not drawn                               | `tenants-too-many`, `tenants-usage-unavailable`, `tenants-relinquished` | added: server refusals, a failed usage read and the give-back answer                                                                                                    |

## Elements

| Prototype element                                         | App                                                                                              | Verdict                                                                                             |
| --------------------------------------------------------- | ------------------------------------------------------------------------------------------------ | --------------------------------------------------------------------------------------------------- |
| Title and lead                                            | same                                                                                             | match                                                                                               |
| Phase badges, "later" marks, mockup notes                 | not rendered                                                                                     | deviation: not product content                                                                      |
| Directory: id, status, Open, "Paged by cursor", Next page | same, with a copy action under each id; at 390 the rows are cards labelled "Id" and "Status"     | match; copy is the shared identifier component (S755, UI30); no footer while the directory is empty |
| Previous page                                             | shown after the first page                                                                       | added                                                                                               |
| Open by id                                                | field and button above the table                                                                 | added: the directory has no name search; the answer never tells a missing id apart                  |
| "No organization selected"                                | same; absent while the directory is empty                                                        | match                                                                                               |
| Organization heading, short id of four                    | last twelve characters, then the whole id with copy                                              | deviation: ids share long prefixes and suffixes; the same short form as the plans screen            |
| Support access badge and top bar badge                    | same, locale time; the top bar shows seconds, the page badge does not                            | deviation: each uses its shared time format (UI45); same instant                                    |
| Projects covered by the grant                             | name and status                                                                                  | match                                                                                               |
| Organization-wide usage                                   | metric, used, limit, plan ceiling, warning; period as text                                       | match; the server's metric names                                                                    |
| Period selector (disabled, later)                         | absent                                                                                           | deviation: the server reads the current period only; a disabled control is not shipped              |
| Organization deletion card                                | absent                                                                                           | not built: 13.12.5 organization deletion                                                            |
| Scope `tenant_deletion`                                   | absent                                                                                           | not built: the server refuses it                                                                    |
| Scope `billing:write`                                     | checkbox                                                                                         | added: the server accepts it and the plans screen needs the grant                                   |
| Project ids, reason, expiry, File request                 | same; project ids show only for a scope that names projects                                      | match; `usage:read` alone names no project                                                          |
| My requests: id, scopes, state, until / filed             | same; the id opens the organization; "Check again" in the header                                 | match; link and button added                                                                        |
| Relinquish (pending: Withdraw)                            | same, no confirmation dialog, enabled; "Withdrawing…" / "Relinquishing…" while it is sent        | match: both call the relinquish route; no sign-in age rule                                          |
| Not drawn: "Check again"                                  | "Checking…" while it reads, then "Checked at" with the time                                      | added: an answer that changes nothing is still announced                                            |
| Not drawn: the console stopped checking                   | shown only while a request is still waiting                                                      | added                                                                                               |
| Not drawn: an unconfirmed request                         | asks to press "File request" again without changing it; a refused resend keeps the same key      | added: the request is not filed twice                                                               |
| Not drawn: an answer after the form started over          | the request reaches my requests; the form and another organization's screen are left alone       | added                                                                                               |
| Not drawn: a panel the account may not read               | "Back to settings" in the usage, projects and requests panels                                    | added: the shared load-failure view                                                                 |
| Not drawn: arriving from the Plans screen                 | `billing:write` ticked; focus on the organization heading, or on the form heading with none open | added: the scope travels as navigation state, not in the address                                    |

## Widths, themes, languages

Every state in the table: 1440 and 390, light, en and vi, axe clean. `tenants-default`,
`tenants-granted`, `tenants-pending` and `tenants-invalid` also dark at both widths. Every state: no
sideways overflow and nothing unreachable at the 200% and 400% zoom equivalents.

Full-page screenshots taken while the page is scrolled show the off-screen skip link over the page;
it is a fixed element and this is how the capture draws it.

## Data shown, owner review

Nothing below is stored, put in the address beyond `/tenants/:orgId`, or logged by the console.
All routes are under `/internal/operator`.

| On-screen field                                                                         | Route                                                     |
| --------------------------------------------------------------------------------------- | --------------------------------------------------------- |
| Organization id, status (directory)                                                     | `GET /orgs`                                               |
| Metric name, used, limit, "plan ceiling", warned or blocked date, "Unavailable", period | `GET /orgs/{org}/usage` (approved `usage:read` only)      |
| Project name, status                                                                    | `GET /orgs/{org}/projects` (approved `project:read` only) |
| Request: organization id (short), scopes, state, deadline or filing time                | `GET /support-grants/mine`                                |
| "Support access until" (page and top bar)                                               | `GET /support-grants/mine`                                |
| Filed notice: the request's deadline                                                    | `POST /support-grants`                                    |
| State after Withdraw or Relinquish                                                      | `POST /support-grants/{id}/relinquish`                    |
| Request id on a refusal                                                                 | error envelope of the route that refused                  |

The grant's reason, the approver and the project ids of a request are received by
`GET /support-grants/mine` and not shown. Project ids come back only as the names above.
