# Operator console (sign-in, settings and history): fidelity and state check

Reference: `docs/design/console/01-sign-in.html` and `02-settings.html` (approved 2026-12-23), with
`docs/design/console/README.md`. App: `npm run build:console`, served under the CSP template by
`apps/web/e2e/console/serve-console.mjs` with a mocked operator API. Both sides were rendered at 1440
and 390; no screenshots are committed. Data, names and dates are not compared.

Verdicts: **match**, **fixed** (drift corrected here), **deviation** (with what decides it),
**tracked** (with the receiving task).

## Elements

| Area            | Element                                                 | 1440                         | 390                          | Verdict                                                                                                                                                                                                  |
| --------------- | ------------------------------------------------------- | ---------------------------- | ---------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Shell           | Brand, language, theme, sign out                        | Drawn places                 | Drawn places                 | match                                                                                                                                                                                                    |
| Shell           | Skip link                                               | Shown on focus               | Shown on focus               | fixed: drew the browser's 1 px outline; now the customer shell's button link with a 2 px ring (UI50)                                                                                                     |
| Shell           | Focus ring on navigation links and "Menu"               | 2 px ring                    | 2 px ring                    | fixed: was the browser's 1 px outline (UI50)                                                                                                                                                             |
| Shell           | Focus on the main content after the skip link           | 2 px inner ring              | 2 px inner ring              | deviation: UI50, as the customer shell; console.css removes this outline                                                                                                                                 |
| Shell           | Side navigation with current marker                     | Rail                         | "Menu" disclosure            | match; rows are 44 px against 36 drawn (deviation: UI21 default rows)                                                                                                                                    |
| Shell           | AI, sign-in and mail, plans, tenants, runner entries    | Absent                       | Absent                       | tracked: 13.12.2 to 13.12.6, no screen exists yet                                                                                                                                                        |
| Shell           | Operator id, idle and session limits                    | Top bar                      | Stacked                      | match                                                                                                                                                                                                    |
| Sign-in         | Brand, title, account and two-step texts, Google button | Card                         | Card                         | fixed: button was 44 px tall at 1440 (UI45 compact desktop, 44 below 768)                                                                                                                                |
| Page head       | G1 badge                                                | Absent                       | Absent                       | deviation: S755 coordinator send-back, a delivery phase means nothing to an operator (the prototype still draws it)                                                                                      |
| Page head       | Lead text                                               | First sentence only          | First sentence only          | deviation: S755 coordinator send-back, the drawn second sentence is false (other settings groups exist on the server) and is roadmap talk                                                                |
| Page head       | Title and lead type                                     | 28 px, 14/24                 | 22 px, 14/24                 | deviation: UI45 title role; lead line height from the shared page header (`header-layout.css`)                                                                                                           |
| Page head       | Lead wrap                                               | One line                     | One line                     | match since the lead was shortened; the measure is the shared page header's 65ch (`header-layout.css`)                                                                                                   |
| Current         | Label, number input, range and no-secret hints, publish | Card                         | Card                         | fixed: input and button heights (UI45)                                                                                                                                                                   |
| Current         | Field error                                             | 14/20 with icon              | 14/20 with icon              | deviation: UI36 shared field feedback; drawn 12 px without an icon                                                                                                                                       |
| Current         | Error summary title                                     | 21 px on 20 px line          | 21 px on 20 px line          | tracked: carried row "Shared card heading, alert title and disabled button styles differ from UI45 and the console design (S755)"                                                                        |
| Revision        | Sequence, id, schema, actor, request id, time           | Fact list                    | Stacked                      | fixed: row gap and 12 px terms                                                                                                                                                                           |
| Revision        | Value weight and size                                   | 600, 14 px                   | 600, 14 px                   | fixed: weight 400 except sequence and schema; size is deviation: UI45 (drawn 12 px)                                                                                                                      |
| Revision        | Copy buttons under revision id and request id           | Present                      | Present                      | deviation: UI30 copyable identifiers                                                                                                                                                                     |
| Revision        | Time format                                             | Locale date, UTC             | Locale date, UTC             | deviation: UI40 and UI61                                                                                                                                                                                 |
| History         | Columns, View, "Showing N revisions", Load older        | Table                        | Labelled rows                | fixed: phone rows were twice the drawn height                                                                                                                                                            |
| History         | Card headings (history, current, active)                | 16/24                        | 16/24                        | tracked: carried row "Shared card heading, alert title and disabled button styles differ from UI45 and the console design (S755)"; drawn 18/26                                                           |
| History         | Row height                                              | 40 px                        | Labelled rows                | deviation: UI21 compact rows (drawn 56 px)                                                                                                                                                               |
| History         | Time cell type                                          | 14 px                        | 14 px                        | deviation: UI45 table type (drawn 12 px)                                                                                                                                                                 |
| History         | Load older with no older page                           | Muted text only, keeps focus | Muted text only, keeps focus | fixed: the native `disabled` dropped focus to the page; the dimming is tracked: carried row "Shared card heading, alert title and disabled button styles differ from UI45 and the console design (S755)" |
| Banners         | Heading and text inset                                  | 20 px                        | 20 px                        | fixed: an empty icon column added 8 px                                                                                                                                                                   |
| Buttons         | Conflict, retry and banner actions                      | 32 px                        | 44 px                        | fixed: were 44 px at 1440 (UI45)                                                                                                                                                                         |
| Buttons         | History View and Load older, revision Copy              | 28 px                        | 44 px                        | deviation: UI45 small desktop buttons (drawn 32 px)                                                                                                                                                      |
| Conflict        | Revision id, comparison table, two choices, note        | Table                        | Stacked per field            | fixed: an extra actor and time line is removed                                                                                                                                                           |
| Revision dialog | Title, nine facts, Close, Copy these values             | 560 px                       | Full screen                  | fixed: was 760 px; footer stacks on phones (deviation: UI38, shared dialog footer)                                                                                                                       |
| Revision dialog | Restore hint                                            | Short sentence               | Short sentence               | deviation: README Q-1 approved, the "proposal awaiting the owner" text no longer applies                                                                                                                 |
| Expiry dialog   | Title, text, Sign out, Stay signed in                   | 560 px                       | Full screen                  | fixed: was a narrow card at both widths                                                                                                                                                                  |
| Zoom 400%       | Dialog title and actions                                | Scroll with the body         | Scroll with the body         | fixed: the stuck footer covered the Copy button in a 225 px window                                                                                                                                       |
| Prototype       | "Prototype state" control, throttled example note       | Absent                       | Absent                       | deviation: not product content                                                                                                                                                                           |

## States

| State (prototype)        | 1440      | 390       | Note                                                                                         |
| ------------------------ | --------- | --------- | -------------------------------------------------------------------------------------------- |
| sign-in default          | match     | match     |                                                                                              |
| sign-in loading          | deviation | deviation | UI42: shared loading pattern (heading-size "Redirecting…", one bar)                          |
| sign-in refused          | match     | match     |                                                                                              |
| sign-in attempt          | match     | match     |                                                                                              |
| sign-in unavailable      | match     | match     |                                                                                              |
| sign-in throttled        | match     | match     | Wait comes from `Retry-After`                                                                |
| sign-in closed           | match     | match     |                                                                                              |
| sign-in signed-out       | match     | match     |                                                                                              |
| sign-in expired          | fixed     | fixed     | Text is now the README §6 session-loss sentence, longer than page 01 draws                   |
| settings default         | match     | match     | Element rows above                                                                           |
| settings loading         | deviation | deviation | UI42: shared loading pattern                                                                 |
| settings empty           | match     | match     |                                                                                              |
| settings error           | match     | match     |                                                                                              |
| settings success         | match     | match     |                                                                                              |
| settings invalid         | deviation | deviation | UI36: linked error summary above the field, plus the drawn field error                       |
| settings stale           | fixed     | fixed     |                                                                                              |
| settings stale-current   | match     | match     | Publish stays off until a value changes (README §5.3)                                        |
| settings stale-kept      | match     | match     |                                                                                              |
| settings stale-published | match     | match     |                                                                                              |
| settings refused         | match     | match     |                                                                                              |
| settings expired         | deviation | deviation | README §5.2 clears data and navigation: the app shows the sign-in page, not the screen frame |
| settings expiring        | fixed     | fixed     |                                                                                              |
| settings revision        | fixed     | fixed     |                                                                                              |
| settings copied          | match     | match     |                                                                                              |

States the prototype does not draw, driven and checked the same way; each uses the drawn banner,
field-error or table patterns (README §4 and §5.1): expiring with a failed "Stay signed in", failed
sign-out, publishing, publish answered 422 (field and check), 428, 429, 503, 403 `csrf_failed`, 403,
and a lost response, history with an older page, failed history read. The blank page during the first
session check has no drawn state.

## Checks behind the verdicts

`npx playwright test -c playwright.console.config.ts`, every state above:

- 1440 and 390, light and dark, `vi` and `en`: axe (`e2e/a11y/axe-config.ts`), no sideways overflow,
  no console error or CSP violation, every control named, no untranslated English on `vi`.
- 720x450 and 360x225 (200% and 400% of 1440x900): every control and text reachable.
- Keyboard: skip link, narrow menu, history paging, revision dialog, copy, expiry dialog, both
  conflict choices.

`ui-ux-pro-max` ids covered by these checks: `color-contrast`, `aria-labels`, `horizontal-scroll`
(axe and measurements); `keyboard-nav`, `skip-links`, `focus-states`, `escape-routes` (keyboard
specs); `form-labels`, `error-feedback` (states and unit tests). Other categories were not assessed.

Not proven by a script: what a real screen reader announces (README open item O-6), and browser zoom
itself, which is stood in for by the two small viewports.
