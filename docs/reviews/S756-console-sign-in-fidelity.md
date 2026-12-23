# Operator console, customer sign-in: fidelity and state check

Reference: `docs/design/console/04-customer-sign-in.html` (only the G1 OpenID Connect part) and
`docs/design/console/README.md`. App: `npm run build:console`, served under the CSP template by
`apps/web/e2e/console/serve-console.mjs` with a mocked operator API. Both sides were rendered at 1440
and 390; the app also in vi and en, light and dark. No screenshots are committed. Data, names and
dates are not compared. Accepted S755 deviations (`S755-console-fidelity.md`) still apply.

Verdicts: **match**, **deviation** (with what decides it), **added** (required by the server contract
or the README, not drawn), **out of scope** (G2).

## Elements

| Area        | Element                                                    | 1440              | 390               | Verdict                                                                                                   |
| ----------- | ---------------------------------------------------------- | ----------------- | ----------------- | --------------------------------------------------------------------------------------------------------- |
| Shell       | Brand, session facts, language, theme, sign out, skip link | Drawn places      | "Menu" disclosure | match (shell unchanged)                                                                                   |
| Shell       | Navigation entry with current marker                       | Rail              | In "Menu"         | match; label "Customer sign-in": mail is G2                                                               |
| Shell       | Plans, tenants, runner entries                             | Absent            | Absent            | out of scope                                                                                              |
| Page head   | Title                                                      | 28 px             | 22 px             | deviation: "and mail" dropped until the G2 mail panels exist; size is UI45 (drawn 22 px)                  |
| Page head   | Lead                                                       | First sentence    | First sentence    | deviation: the drawn second sentence says the server has no data, which is false now                      |
| Section     | "OpenID Connect sign-in" heading                           | 18/26             | 18/26             | match (600 weight against 700: shared heading style)                                                      |
| Section     | G1 badge and "later:" marks                                | Absent            | Absent            | deviation: S755                                                                                           |
| Section     | Disabled "Revision history" button and its hint            | Absent            | Absent            | deviation: replaced by the real history of each provider, which the prototype leaves undrawn              |
| Cards       | Two provider cards with headings                           | Two columns       | One column        | match; card heading 16/24 against 14 drawn (shared Helm card title, tracked by S755)                      |
| Cards       | Client ID label and input                                  | 36 px, 14 px      | 36 px, 14 px      | match; 2 px under the drawn 38 px (shared input)                                                          |
| Cards       | "Value in use: from ..." line                              | Present           | Present           | added: the server names where the value in use comes from                                                 |
| Cards       | Secret label, status line, empty password input, hint      | Drawn order       | Drawn order       | match; "supplied by the deployment" and the required-first-save hint are added from the contract          |
| Cards       | "Revision N is active."                                    | Present           | Present           | match; the "Proposed (OI-13-842)" sentence is absent: a proposal is not product copy                      |
| Cards       | First-save note                                            | When unconfigured | When unconfigured | match                                                                                                     |
| Cards       | Publish button, end aligned                                | 32 px             | 44 px             | deviation: UI45 (drawn 44 px at both widths); label 13 px against 14 (shared button)                      |
| Consent     | Alertdialog before every publish that carries a secret     | Centred           | Full width        | added: coordinator decision (UI33); Cancel holds focus, nothing is sent before confirm                    |
| Revisions   | Active revision facts and history table per provider       | Full width        | Labelled rows     | added: the 02 page composition, one block per provider under its own heading                              |
| Revisions   | "Secret changed: ..." under a history entry                | Present           | Present           | added                                                                                                     |
| Mail        | Email sign-in link default, sender, mail key, test send    | Absent            | Absent            | out of scope                                                                                              |
| Prototype   | "Prototype state" control                                  | Absent            | Absent            | deviation: not product content                                                                            |

## States

| State (prototype)   | 1440      | 390       | Note                                                                                              |
| ------------------- | --------- | --------- | ------------------------------------------------------------------------------------------------- |
| default             | match     | match     |                                                                                                   |
| loading             | deviation | deviation | UI42 shared loading pattern                                                                       |
| empty               | match     | match     | "Not configured", both values asked for                                                           |
| error               | match     | match     | Shared load-failure view; one failed provider keeps the other card usable (added)                 |
| success (Google)    | match     | match     | Banner heading takes focus                                                                        |
| success-entra       | match     | match     |                                                                                                   |
| invalid             | match     | match     | Error summary (UI36) and field error on the secret                                                |
| stale               | match     | match     | Panel names the provider group; the typed secret is discarded and said so                         |
| stale-current       | match     | match     | The field keeps saying why it is empty                                                            |
| stale-kept          | match     | match     |                                                                                                   |
| stale-published     | match     | match     |                                                                                                   |
| refused             | match     | match     |                                                                                                   |
| expired             | match     | match     |                                                                                                   |
| reauth              | match     | match     | README 5.5: asked at the click, before consent; focus on Cancel; signing in returns to the start |
| success-other, mail | n/a       | n/a       | out of scope                                                                                      |

States the prototype does not draw, covered by `e2e/console/sign-in-states.ts`: first save without the
secret, client ID refused in the browser, `not_verified`, `validation_timeout`, `secret_unavailable`,
unanswered publish, refused publish, publishing, one card failing to load, revision dialog, consent,
and a `sign_in_required` answer from the server after consent.

## UX checklist notes (`ui-ux-pro-max`; the approved prototype and project rules win)

| Rule                  | Note                                                                                                |
| --------------------- | --------------------------------------------------------------------------------------------------- |
| `password-toggle`     | No show/hide control: none is drawn and the secret is write-only. Proposal for the owner if wanted. |
| `readable-font-size`  | Inputs are 14 px at 390 (project type scale, UI45).                                                 |
| `required-indicators` | A hint states the first-save requirement instead of a mark on the label, as drawn.                  |
| `confirmation-dialogs`| Page 04 draws no dialog; UI33 names rotation, so every publish that carries a secret is confirmed.  |

Opening any dialog empties every secret field on the screen (README 5.4), so confirming one provider
also discards a half-typed secret on the other card.
