# Generated scripts: fidelity against mockup 46

Design: `docs/design/web-ui-v3/46-generated-scripts.html`. The served contract of the generated-scripts and
testability operations sets the limit of what can be shown.

Screenshots are local and not committed, under `/Volumes/Project/evidgate-wt/s810-shots/`: `proto-{1440,390}-<state>.png`
(mockup), `app-{1440,390}-{en,vi}-{light,dark}.png` (list), `*-drawer.png` and `*-drawer-end.png` (script `a005`,
source shown), `state-<state>.png` (every state, 1440 en light) and `long-{list,steps}-<width>-<locale>-text200.png`
(100 rows, 200 steps, text doubled). The app is the fixtures build on `dev/generated-scripts/...`, which mounts the
product routes.

Classes: **match**; **other feature**; **deviation** (decision id below); **tracked** (carried row below); **added**
(live only). No row is left "fixable now". Copy and data differences are not listed. The code graph does not index
this worktree, so references come from file reads and grep.

## List, 1440 and 390

Prototype shots `proto-1440-default`, `proto-390-default`; app shots `app-1440-en-light`, `app-390-en-light`. The same
rows hold at both widths unless the row says otherwise.

| Mockup element                                                                                 | Live app                                                                                                       | Class         | Reference                                   |
| ---------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------- | ------------- | ------------------------------------------- |
| Shell: sidebar groups and counts, top bar search, bell, language switch, user name, breadcrumb | The live shell; breadcrumb is organization and project                                                         | other feature | shell (09.1.1)                              |
| Sidebar "Generated scripts", current                                                           | Not listed: the entry is phase G2 and only reads as open on the dev address                                    | tracked       | row A                                       |
| Page title "Generated scripts"                                                                 | H1 with the screen icon                                                                                        | match         | `list/script-list.page.html`                |
| Facts line "3 scripts · Playwright · Customer-side generation"                                 | Subtitle says what the scripts are and where generation runs; no script count                                  | deviation     | D-S810-8                                    |
| "As of" time and project codes                                                                 | Absent: no list time or project code is served here                                                            | deviation     | D-S810-8                                    |
| KPI "Testability 72/100, Measured"                                                             | Testability card: score, measured time, step counts; "No score yet" with the served reason; "Not measured yet" | match         | `list/script-testability.component.ts`      |
| KPIs "Active", "Unbound steps", "Flaky"                                                        | Absent: no project count is served                                                                             | deviation     | D-S810-2                                    |
| Panel "Script inventory" with help line                                                        | Same                                                                                                           | match         | `list/script-list.page.html`                |
| "Illustrative" badge                                                                           | Absent: prototype chrome                                                                                       | deviation     | D-S810-8                                    |
| Filter "Find script or case"                                                                   | Absent: no text search is served; a row's link-styled "Only this case" filters by case, with a removable chip   | deviation     | D-S810-1                                    |
| Filter "Script status"                                                                         | Same, kept in `?state=`                                                                                        | match         | `list/script-filters.component.ts`          |
| Filter "PR state"                                                                              | "Script revision" (approved or not), kept in `?revision=`                                                      | deviation     | D-S810-3                                    |
| Button "Reset"                                                                                 | Same, shown when a filter is set                                                                               | match         | same                                        |
| Column "Script" (short id)                                                                     | Script id as a link to its dialog, with environment key and unbound or lint note                               | match         | `list/script-list.page.html`                |
| Column "Manual case": code and version link, case title                                        | Code and version link; no title                                                                                | deviation     | D-S810-4                                    |
| Column "Automated identity"                                                                    | Not in the list: the list serves none; "Automated test case" is in the dialog                                  | deviation     | D-S810-9                                    |
| Column "Status"                                                                                | Same, words with icon and tone                                                                                 | match         | same                                        |
| Column "Stability / build" with "3/3" counts                                                   | Stability signal and the build it speaks of; no green count                                                    | deviation     | D-S810-5                                    |
| Column "Pull request" (number link, state)                                                     | Column "Script revision", with a chip reading "Approved" or "Not approved"                                     | deviation     | D-S810-3                                    |
| Column "Actions", "View" button                                                                | Eye icon button named after the case                                                                           | match         | shared row action                           |
| Sortable column headers                                                                        | Not sortable: the list serves one order and no sort parameter                                                  | deviation     | D-S810-8                                    |
| "3 of 3 scripts · no further cursor", Previous, Next                                           | Range shown, page size 20/50/100, Previous and Next; no total                                                  | deviation     | D-S810-8                                    |
| 390: horizontally scrolling table                                                              | Stacked records with a label per value, action last, in a region that scrolls on its own                       | match         | shared data table                           |
| Card "Customer-side generation": `evidgate generate` text                                      | Prerequisites, project id and the generate command                                                             | match         | `list/script-generation-panel.component.ts` |
| Card items "CI evidence", "Local evidence", each linking a named run                           | One sentence, no run link: only CI runs count; local runs are recorded                                         | deviation     | D-S810-11                                   |
| Card item "Repository delivery" (pull request)                                                 | Delivery through `evidgate scripts pull` and `verify`; no pull request                                         | deviation     | D-S810-3                                    |
| Card item "seed (Q3 open)": a missing seed halts generation                                    | "Seed (optional)" explains the `--seed` module; only an unreadable seed stops generation                       | deviation     | D-S810-12                                   |
| "Open test catalog" link                                                                       | Absent: the catalog entry is phase G2                                                                          | other feature | catalog screen                              |
| Footnote and "Design review controls"                                                          | Absent: prototype chrome                                                                                       | deviation     | D-S810-8                                    |
| (none)                                                                                         | Project testability, inventory and generation card keep their place in every list state                        | added         |                                             |

## Script dialog, 1440 and 390

Prototype shots `proto-{1440,390}-drawer-0042`, `-0043`, `-0051` (and `-end`); app shots `app-{1440,390}-en-light-drawer`
and `-drawer-end`.

| Mockup element                                                            | Live app                                                                                                   | Class     | Reference                              |
| ------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------- | --------- | -------------------------------------- |
| Title `gs-id`                                                             | "Generated script" with case code and version; the script id is a fact below                               | deviation | D-S810-14                              |
| Close button, top                                                         | One Close, in the footer; Escape also closes and focus returns to the row                                  | deviation | D-S810-10                              |
| Close button, footer                                                      | Same                                                                                                       | match     | `detail/script-dialog.component.html`  |
| Case title and status badge                                               | Status with lint result as facts; no case title                                                            | deviation | D-S810-4                               |
| Fact "Approved manual case"                                               | "Manual case" link                                                                                         | match     | same                                   |
| Fact "Automated test_case"                                                | "Automated test case", "Not linked" when none                                                              | match     | same                                   |
| Fact "Annotation evidgate.id"                                             | Absent: not served                                                                                         | deviation | D-S810-9                               |
| Fact "Run / evidence" link                                                | Each counted or ignored run is a row of the attempts table, linked when runs are open                      | match     | `detail/script-stability.component.ts` |
| Fact "Supplied stability"                                                 | "Stability" section: signal, what it means, build                                                          | match     | same                                   |
| Fact "PR state"                                                           | "Script revision" section: approved or not, hash, time, lint labelled "Revision lint", pull commands       | deviation | D-S810-3                               |
| Section "Bindings by step": step, binding, reason                         | Same, with the script's own bound, unbound and not-applicable counts; a value that does not apply reads "None" | match     | `detail/script-steps.component.ts`     |
| Step action text                                                          | Absent: step text is not stored with the script; the dialog says so                                        | deviation | D-S810-7                               |
| "Locator-policy lint" explanation                                         | Same rules, plus that no per-step finding is provided                                                      | match     | same                                   |
| Per-step lint table (step, rule, result, explanation)                     | One result for the script; the locator, its source and pre-action check are in the steps table             | deviation | D-S810-6                               |
| "Original stability attempts and retries": attempt, build, status, detail | Attempt, result, reason, build, declared origin, finished time, run; a missing attempt or build reads "Not reported"  | match     | `detail/script-stability.component.ts` |
| Note "PR delivery is separate from stability"                             | Absent with the pull request                                                                               | deviation | D-S810-3                               |
| Primary "Open PR #n"                                                      | Primary "Approve" (after the source is shown), with Check stability, Activate, Retire as the script allows | deviation | D-S810-3                               |
| 390: full-height drawer                                                   | Full-screen dialog; footer actions in two columns                                                          | match     | same                                   |
| (none)                                                                    | "Project testability" card (score, measured time, or why there is none)                                    | added     | `list/script-testability.component.ts` |
| (none)                                                                    | Environment, script id, created, activated and retired facts                                               | added     | contract fields                        |
| (none)                                                                    | "Source": loaded on request, text and hash; a changed script shows a warning with "Reload script"          | added     | `detail/script-source.component.ts`    |
| (none)                                                                    | Approve and retire confirmations; outcome banner with request id and "Reload script"                       | added     | `detail/script-outcome.component.ts`   |

## Mockup states

| Mockup state                    | Live app                                                                                                                                                                                | Class     | Reference                    |
| ------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------- | ---------------------------- |
| default                         | `app-*`                                                                                                                                                                                 | match     |                              |
| loading                         | `state-loading`                                                                                                                                                                         | match     | shared data table            |
| empty                           | `state-empty`                                                                                                                                                                           | match     |                              |
| no match                        | `state-no-match`                                                                                                                                                                        | match     |                              |
| error                           | `state-503` with error code, wait and request id                                                                                                                                        | deviation | D-S810-10                    |
| 401                             | `state-401`: the app's sign-in-again handling                                                                                                                                           | deviation | D-S810-10                    |
| 403                             | `state-403` names `authoring:read`                                                                                                                                                      | deviation | D-S810-10                    |
| 404                             | `state-404`                                                                                                                                                                             | deviation | D-S810-10                    |
| 429                             | `state-429`                                                                                                                                                                             | deviation | D-S810-10                    |
| 412 "script changed"            | `state-412`: nothing written, script and source stay, reload                                                                                                                            | match     |                              |
| mixed builds                    | `state-mixed-builds`                                                                                                                                                                    | match     |                              |
| lint rejected                   | `state-lint-failed`; no per-step explanation                                                                                                                                            | deviation | D-S810-6                     |
| lint unavailable                | `state-lint-unavailable`: missing lint is not a pass                                                                                                                                    | match     |                              |
| generation halted, missing seed | Generation runs on the customer side and reports nothing here; the card explains the seed                                                                                               | deviation | D-S810-13                    |
| score unavailable               | `state-score-null`, `state-never-measured` (list and `-dialog`)                                                                                                                         | match     |                              |
| closed PR                       | Absent with the pull request                                                                                                                                                            | deviation | D-S810-3                     |
| (none)                          | `state-draft-unbound`, `state-active-one-build`, `state-flaky`, `state-retired`, `state-no-approved-revision`, `state-approved-revision`, `state-409-approve-*`, `state-409-activate-*` | added     | contract states and refusals |

## Deviations

| Id        | Decision                                                                                                                                           |
| --------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| D-S810-1  | No free-text search: the list serves none. Filtering by case is offered from a row and shown as a chip.                                            |
| D-S810-2  | The Active, Unbound steps and Flaky KPIs are left out: no project count is served and a page must not be summed into one.                          |
| D-S810-3  | Everything about pull requests (column, filter, link, note, primary action, closed state) is replaced by the script revision and the pull command. |
| D-S810-4  | The manual case title is not served: the case is named by code and version.                                                                        |
| D-S810-5  | No "3/3 green" count: the served signal and its build are shown; the browser computes no verdict.                                                  |
| D-S810-6  | No per-step lint findings: the script has one lint result.                                                                                         |
| D-S810-7  | No step text: it is not stored with the script.                                                                                                    |
| D-S810-8  | No totals, "As of", sorting or prototype chrome: none is served or part of the product.                                                            |
| D-S810-9  | The automated test case appears only in the dialog, and the `evidgate.id` annotation is left out.                                                  |
| D-S810-10 | Errors, not-found and sign-in use the shared components and dialog conventions; a 403 names the real permission.                                   |
| D-S810-11 | The evidence items link no run: the card serves the whole project and states the rule. A script's own runs are in its attempts table.              |
| D-S810-12 | The seed is optional, as `evidgate generate` takes `--seed`: the mockup's halt on a missing seed and its open supplier question are not repeated.  |
| D-S810-13 | No "generation halted" state: generation runs on the customer side and the server is told nothing of a run that halted. The card explains the seed. |
| D-S810-14 | The dialog is titled by case code and version, not the script id: the served id is a UUID, too long for a title, and is shown in full as a fact.   |

## Carried rows

To be registered in `docs/status-carried.md` by these titles.

| Row | Title                                                                                  | Elements                    |
| --- | -------------------------------------------------------------------------------------- | --------------------------- |
| A   | Generated scripts navigation entry stays closed until phase G2 (S810)                  | sidebar entry, catalog link |
| B   | Generated scripts serve no case title, text search, project counts or list time (S810) | D-S810-1, 2, 4, 8           |
| C   | Generated scripts serve no step text, per-step lint findings or green count (S810)     | D-S810-5, 6, 7              |
| D   | Generated scripts serve no pull request state or annotation id (S810)                  | D-S810-3, 9                 |

## Checks

- `e2e/shell/generated-scripts.spec.ts`: every state above, 100 rows and 200 steps at 1440/900/768/390 in en and vi
  with every computed font size and line height doubled. Doubled text turns the tables into stacked records, whose
  new elements are doubled too, each from its normal size; the record labels are asserted at twice their size. Rows
  and steps scroll in their own regions, the page does not scroll sideways and nothing is clipped in the dialog.
- The same spec runs axe light and dark on list, dialog and both confirmations, keyboard list → open → read source →
  approve → close with focus back on the row, and filters through reload, Back and Forward.
