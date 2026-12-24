# Operator console, mail settings, magic-link default and plans: fidelity and state check

Reference: `docs/design/console/04-customer-sign-in.html`, `05-plans.html` and
`docs/design/console/README.md`. App: `npm run build:console`, served under the CSP template by
`apps/web/e2e/console/serve-console.mjs` with a mocked operator API, and once against the real API
host (below). Screenshots are local and not committed. Data, names and dates are not compared.
Accepted S755 and S756 deviations still apply.

Verdicts: **match**, **deviation** (with what decides it), **added** (required by the server
contract or the prompt, not drawn), **out of scope** (G3 or another screen).

## Customer sign-in and mail (page 04, G2 sections)

| Prototype element or state       | App state                                                      | Verdict                                                                            |
| -------------------------------- | -------------------------------------------------------------- | ---------------------------------------------------------------------------------- |
| Title and lead                   | `default`                                                      | match, without the "example data" sentence                                         |
| Default for new organizations    | `default`                                                      | match                                                                              |
| Provider and sender              | `default`                                                      | match; value source and a publishing note are added                                |
| Send a test message              | `default`                                                      | match; "sent with the published settings, not with unsaved values" is added        |
| Mail not configured              | `empty`                                                        | match                                                                              |
| "Published" banner               | `mail-published`, `magic-published`                            | deviation: the heading names the group, as the page has several publish forms      |
| Test queued                      | `test-queued`, `test-stopped`                                  | match; stopped-checking wording and "Check now" are added                          |
| Test accepted                    | `test-accepted`                                                | match; never worded as delivered                                                   |
| Test failed or suppressed        | `test-failed`, `test-suppressed`                               | deviation: two headings                                                            |
| Sign in again                    | `reauth`, `reauth-server`, `test-reauth`                       | match (shared dialog)                                                              |
| Stale publish (drawn for Google) | `mail-stale`, `magic-stale`                                    | match: the same comparison on the new groups                                       |
| Invalid field (drawn for Google) | `mail-sender`, `mail-key`, `magic-refused`                     | match: the same error pattern on the new groups                                    |
| Loading, error, refused          | same names                                                     | match                                                                              |
| Session expired                  | `expired`                                                      | deviation: shared shell behaviour, the operator sign-in page with the same message |
| Not drawn                        | `test-stale`                                                   | added: the send was refused, the settings changed (412)                            |
| Not drawn                        | `test-no-recipient`, `test-mail-disabled`, `test-rate-limited` | added: server refusals; the rate refusal shows the wait                            |
| Phase badges and mockup notes    | not rendered                                                   | deviation: not product content                                                     |

## Plans and quotas (page 05)

| Prototype state                    | App state                                                                                                                         | Verdict                                                                                                                     |
| ---------------------------------- | --------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------- |
| default                            | `default` (organization picked)                                                                                                   | deviation: nothing preselected (each read is recorded); History button per row; "Plan name" field (server requires a label) |
| loading                            | `loading`                                                                                                                         | match                                                                                                                       |
| empty                              | `empty`                                                                                                                           | match; a missing limit reads "no limit"                                                                                     |
| error                              | `error`                                                                                                                           | deviation: shared load-failure view                                                                                         |
| success, published-starter         | `published`, `published-starter`                                                                                                  | match; the notice is removed once a plan is assigned                                                                        |
| invalid                            | `invalid`, `server-invalid`                                                                                                       | match; error summary and the server's field pointer                                                                         |
| stale, -current, -kept, -published | same names                                                                                                                        | match: the console's comparison pattern, revision numbers instead of revision ids                                           |
| refused                            | `refused`, `publish-refused`, `assign-refused`                                                                                    | deviation: the missing permission is not named                                                                              |
| expired                            | `expired`                                                                                                                         | deviation: shared shell behaviour                                                                                           |
| reauth-command                     | `reauth-command`                                                                                                                  | match (shared dialog)                                                                                                       |
| exhausted                          | `exhausted`                                                                                                                       | match: left shows 0                                                                                                         |
| confirm-assign                     | `confirm-assign`                                                                                                                  | match: full id, both revisions, used and new limit, left before and after per metric                                        |
| assigned                           | `assigned`                                                                                                                        | match                                                                                                                       |
| new-plan, published-new            | same names                                                                                                                        | match; the code has a format hint                                                                                           |
| no-grant, grant-expired            | same names                                                                                                                        | deviation: "Check again" instead of "Open Tenants and support" (13.12.5-T3)                                                 |
| Support-access badge (top bar)     | `default`, any state with an organization chosen                                                                                  | match; the badge shows date and time, not time only, as a grant can last 72 hours                                           |
| Not drawn                          | `grant-expired-sending`, `read-needs-sign-in`                                                                                     | added: the outcome of a command the grant end overtook; a read waiting for a recent sign-in                                 |
| approval, AI credit panel          | not built                                                                                                                         | out of scope: no AI-credit route                                                                                            |
| Runner minutes, G3 marks           | not built                                                                                                                         | out of scope                                                                                                                |
| Not drawn                          | `history`, `org-unpicked`, `own-cap`, `unassigned`, `current-chosen`, `publish-unconfirmed`, `assign-stale`, `assign-unconfirmed` | added                                                                                                                       |

Organization short ids show the last 12 characters (drawn: 4); the full id is shown under the
picker and in the confirm dialog. Committed results and the AI credit balance are not served and
read "not available".

## Real API host, one browser run

API host of this branch over PostgreSQL 18 with a fake mail provider, headless Chromium.

- Mail key that can only send: refused beside the key field, key field empty.
- Unverified sender: refused beside the sender field.
- Publish with a full-access key: "Configured"; the key is absent from the page, the URL and storage.
- Test send: "Accepted by the provider".
- Magic-link default turned off: published, still off after reload.
- New plan published, listed, history shows revision 1.
- Assignment to the granted organization: confirm dialog, then "Plan assigned" and the new limits.
- Publish with an aged sign-in: the "Sign in again" dialog, nothing sent.
- No console errors.
