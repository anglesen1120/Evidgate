# Onboarding sample run: fidelity against prototype page 23, G2 step 3

App screen: `apps/web/src/app/features/onboarding/sample-run/`, inside the existing five-step wizard.

Screenshots are **local and not committed** (`.local/` is git-ignored):

- app: `.local/s772-fidelity/app/onboarding-<state>-<width>.png` (en, light; `-vi-dark` variants where named);
- prototype: `.local/s772-fidelity/prototype/23-onboarding-wizard-<state>-<width>.png`.

`{w}` stands for both `1440` and `390`. The app was rendered with the fixtures build. Each screenshot is the
whole page, except `attempt-detail`, which is the viewport.

Classes: **match**, **contract** (the API has no such data or filter), **system** (the shared app component or
shell wins), **deviation** (chosen here, with its decision id), **another feature**, **added** (not in
the prototype).

The decisions cited here are recorded at the end of
`plans/features/09-web-ui/09.2.1-onboarding-wizard-acceptance-a-new-tenant.md`.

## Page and shell

The shell rows belong to the wizard that was already there; step 3 did not change them.

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| Sidebar, top bar, organization and project switchers, breadcrumb | App shell | system | `onboarding-waiting-{w}` |
| Title "Project onboarding" | "Set up your project" | system | `onboarding-waiting-{w}` |
| Subtitle "storefront-web · Manual authoring and advisory collection" | Project, step being viewed and steps complete | system | `onboarding-waiting-{w}` |
| "Read-only on mobile" notice | Not shown; step 3 writes nothing | system | `onboarding-waiting-390` |
| "Setup path" select (G1, G2) | One five-step wizard | system | `onboarding-waiting-{w}` |
| Step list with "Saved" and "Resume here" | Stepper with "Complete", "Next required", "Viewing", "Upcoming" | system | `onboarding-waiting-{w}` |
| Step name "Run sample suite" | "Sample run" | system | `onboarding-waiting-{w}` |
| Footer "Back" and "Next" | "Back", "Skip for now", "Next" and a line saying why Next is closed | system | `onboarding-waiting-{w}` |
| (none) | Setup progress meter, "Created resources" link | added | `onboarding-waiting-{w}` |

## Step 3 panel (finished run)

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| Heading "Run sample suite" | Card "Sample run" with a status card titled by run state | system | `onboarding-missing-evidence-{w}` |
| Subtitle `run / evidence` | "Sample run ID" with a copy button and "Evidence revision" with its number; the revision id is in "Created resources" | match | `onboarding-missing-evidence-{w}` |
| "frozen at 09:47 UTC" | "Revision 2 · frozen at <date and time> UTC" from `GET /runs/{run_id}/evidence-revisions`, read only once the run is complete or incomplete; nothing is shown when the server has no revision | match | `onboarding-missing-evidence-{w}`, `onboarding-complete-{w}` |
| Attempt table: Attempt, Result | Shared attempts table: execution, raw and normalised status, duration, artifacts, actions | system | `onboarding-missing-evidence-{w}` |
| Case names "Checkout", "Dependent case" | Execution keys; an attempt carries a case id but no case title | contract | `onboarding-missing-evidence-{w}` |
| "Failed", "Passed on retry", "Blocked" | One row per attempt with its number and status | system | `onboarding-missing-evidence-{w}` |
| "Evidence completeness: incomplete" | "Run status: Incomplete" and "Collection incomplete" | match | `onboarding-missing-evidence-{w}` |
| "Test outcome: has_failures" | "Test outcome: Has failures" | match | `onboarding-missing-evidence-{w}` |
| "Stored run decision: FAIL" | "Stored run decision: FAIL" with its reasons and hashes | match | `onboarding-missing-evidence-{w}` |
| "Inspect run-1842" | No link in the production build: the runs screens are phase G2, so it would end on Not found. The run id and its copy button stay. A build that serves them shows "Open this run" | another feature (runs screens, G2) | `onboarding-missing-evidence-{w}` |
| (none) | Run state timeline | added | `onboarding-collecting-{w}` |
| (none) | Attempt detail dialog from the shared table | added | `onboarding-attempt-detail-{w}` |

## Saved resources

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| "Saved resources" side panel, "Resource ledger" table | "Created resources" table below the step | system | `onboarding-complete-{w}` |
| Columns Resource, Reference, Actions | Resource, Confirmed value, Actions | system | `onboarding-complete-{w}` |
| Project, Sample run, Frozen evidence rows | Project, Sample run ID, Evidence revision ID | match | `onboarding-complete-{w}` |
| Binding row | Not shown; the CI binding step was removed from the wizard | contract | `onboarding-complete-{w}` |
| "View" button per row | Same button | match | `onboarding-complete-{w}` |
| Resource "View" dialogs | Shell dialogs, unchanged by step 3; not captured | system | not captured |
| "Resume at the first incomplete resource…" | "Resume from server-confirmed resources…" | system | `onboarding-complete-{w}` |
| "Project overview" button | Not shown | system | `onboarding-complete-{w}` |

"Design review controls" is a prototype tool and is not part of the screen.

## Waiting for a run (not in the prototype)

The prototype has no state before a run exists.

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| A trigger that starts the sample run | No button; the step says it does not start a run and waits | deviation, D-S772-Q1 | `onboarding-waiting-{w}` |
| (none) | "Before you run" list and the run commands. The line about the suite composition page address shows only where that screen is served (phase G4) | added | `onboarding-waiting-{w}` |
| (none) | Copy button with copied and copy-failed messages | added | `onboarding-commands-copied-{w}`, `onboarding-commands-copy-failed-{w}` |

## Prototype states

| Prototype state | App | Class | Screenshot |
| --- | --- | --- | --- |
| default (incomplete, has failures, FAIL) | Same facts from the server | match | `onboarding-missing-evidence-{w}` |
| created, queued, running, collecting: title, "Pending evaluation" text, disabled "Next" | Title and message per state, run id, "Next" closed, decision "Not evaluated" | match | `onboarding-{created,queued,running,collecting}-{w}` |
| The same states replace the whole page with one panel | The wizard stays; timeline and attempts show under the status card | system | `onboarding-running-{w}` |
| cancelled: "Sample run canceled", "does not complete this step" | Back to waiting with a "Run canceled" note; Next stays closed; the next run that is not canceled is followed (D-S772-Q2) | match | `onboarding-canceled-{w}` |
| cancelled: "Retry deliberately", "Review sample run" button | Run commands again; no retry button. "Open Runs" shows only where the runs screens are served | deviation, D-S772-Q1 | `onboarding-canceled-{w}` |
| loading | Shared loading pattern "Loading the sample run" | system | `onboarding-loading-{w}` |
| error: "Request failed", "Retry", request id | Shared error pattern with retry and request id | system | `onboarding-load-error-{w}` |
| denied | Shared forbidden pattern | system | `onboarding-forbidden-{w}` |
| missing | Shared not-found pattern | system | `onboarding-not-found-{w}` |
| expired: "Sign in again" | App-wide sign-in handling | system | harness gap |
| limited: "Too many requests", "Retry-After" | Shared error pattern | system | harness gap |
| empty: "No setup started" | Belongs to the first wizard step | another feature | not captured |
| filtered: "No results match these filters" | Step 3 has no filter | system | not applicable |
| conflict, permission, enabled | Policy and activation step | another feature | not captured |
| callback, invalid | Repository and CI connection step | another feature | not captured |
| matches | Report comparison step | another feature | not captured |

## App states with no prototype counterpart

| App state | What it shows | Screenshot |
| --- | --- | --- |
| Complete, all passed | "Collection complete" and the server decision PASS; Next open | `onboarding-complete-{w}` |
| Complete with a FAIL decision | "Collection complete" and FAIL (`missing_shard`) | `onboarding-complete-failures-{w}` |
| Finished, no decision yet | The status card says so and that Next is open without one; it points at no decision. "Check now" below | `onboarding-complete-no-decision-{w}`, `onboarding-incomplete-{w}` |
| A requested check under way | The button reads "Checking…", is busy and keeps focus; announced politely | `onboarding-checking-now-{w}` |
| A requested check answered, still no decision | "Checked. There is still no decision.", shown and announced | `onboarding-checked-no-decision-{w}` |
| Stopped after 15 minutes | "This page stopped checking by itself" and "Check now" | `onboarding-stopped-checking-{w}` |
| A later read failed | Note with the request id over the last answer | `onboarding-poll-error-{w}` |

## State by width

| State | 1440 | 390 |
| --- | --- | --- |
| Loading | `onboarding-loading-1440` | `onboarding-loading-390` |
| Waiting and commands | `onboarding-waiting-1440` | `onboarding-waiting-390` |
| Commands copied | `onboarding-commands-copied-1440` | `onboarding-commands-copied-390` |
| Copy failed | `onboarding-commands-copy-failed-1440` | `onboarding-commands-copy-failed-390` |
| Created | `onboarding-created-1440` | `onboarding-created-390` |
| Queued | `onboarding-queued-1440` | `onboarding-queued-390` |
| Running | `onboarding-running-1440` | `onboarding-running-390` |
| Collecting | `onboarding-collecting-1440` | `onboarding-collecting-390` |
| Complete | `onboarding-complete-1440` | `onboarding-complete-390` |
| Complete with a FAIL decision | `onboarding-complete-failures-1440` | `onboarding-complete-failures-390` |
| Complete, no decision yet | `onboarding-complete-no-decision-1440` | `onboarding-complete-no-decision-390` |
| Incomplete, missing evidence | `onboarding-missing-evidence-1440` | `onboarding-missing-evidence-390` |
| Incomplete, no decision yet | `onboarding-incomplete-1440` | `onboarding-incomplete-390` |
| Attempt detail | `onboarding-attempt-detail-1440` | `onboarding-attempt-detail-390` |
| Canceled | `onboarding-canceled-1440` | `onboarding-canceled-390` |
| Stopped checking | `onboarding-stopped-checking-1440` | `onboarding-stopped-checking-390` |
| Check under way | `onboarding-checking-now-1440` | `onboarding-checking-now-390` |
| Checked, still no decision | `onboarding-checked-no-decision-1440` | `onboarding-checked-no-decision-390` |
| Poll error | `onboarding-poll-error-1440` | `onboarding-poll-error-390` |
| First-load error | `onboarding-load-error-1440` | `onboarding-load-error-390` |
| Forbidden | `onboarding-forbidden-1440` | `onboarding-forbidden-390` |
| Not found | `onboarding-not-found-1440` | `onboarding-not-found-390` |
| Vietnamese, dark: waiting | `onboarding-waiting-vi-dark-1440` | `onboarding-waiting-vi-dark-390` |
| Vietnamese, dark: complete | `onboarding-complete-vi-dark-1440` | `onboarding-complete-vi-dark-390` |

## Harness gaps (not verified live)

The fixtures build cannot reach these, so none of them counts as passed here:

- session expired (401) and rate limited (429);
- a second page of attempts, with its "Only the first attempts are shown" line;
- a build that serves the runs or suite screens: the fixtures build serves neither, as production, so the
  run links and the suite page line are covered by the component spec only;
- a failed decision or attempts read with its retry, a decision being updated, an ignored shadow decision,
  events after cancel;
- a failed evidence revision read (note with request id and "Check now"; covered by the store spec);
- a FAIL decision caused by failed tests alone (the only FAIL fixture is `missing_shard`);
- the resource "View" dialogs (not captured).

The first-load error text speaks of "the attempts service" because the fixture reuses that error body.

## Accessibility and layout

axe ran on the 20 states of the "State by width" table (all rows except the two Vietnamese ones), in light
and dark at both widths: 80 scans, no violations, and no accepted exception exists in the repository. The dark
scans of waiting and complete used the Vietnamese bundle. No scan found horizontal page overflow.

Those 80 scans ran before the evidence revision line and the table wrapping fix. After both, the browser spec
scans the waiting and incomplete states (the latter with the revision line) in English and Vietnamese, light
and dark, with no violations. The screenshots were retaken, and for each full-page one a check found no page
overflow and no resource table header or button word split across lines.

## Links to later-phase screens

`ENTRY_ACTIVE` (`shell/nav/entry-active.ts`) answers with the same predicate as the sidebar and the
route guard. Checked every link and every screen named in the onboarding templates and copy:

| Place | Screen | Phase | Result |
| --- | --- | --- | --- |
| Step 3: "Open this run", "Open Runs", the more-attempts line | Runs | G2 | Hidden while not served; the line has a variant that names no screen |
| Step 4 panel: "Open Runs" and two texts saying "open Runs" | Runs | G2 | Hidden while not served; texts have plain variants |
| Step 3: suite composition page sentence | Suites | G4 | Its own message, shown only when served |
| Step 2: "Connect …", "Open Integrations", "Integrations page" | Trackers | G1 | Kept |
| Step 5: "Open project" | Overview | G1 | Kept |
| Step 1: move to the wizard of the new project | Onboarding | G1 | Kept |
| "Created resources" link and its "View" dialogs | Same page | G1 | Kept |
| "stable identity" and "case ID" in "Before you run" | Names data, no screen or link | n/a | Kept |

## UX best-practice lens (ui-ux-pro-max)

Commands, with `$S` the `scripts/search.py` of `skill://ui-ux-pro-max` (version 2.15.0):

```sh
python3 $S "loading button feedback" --domain ux -n 3
python3 $S "status message screen reader announcement" --domain ux -n 3
python3 $S "empty pending state helpful message" --domain ux -n 3
python3 $S "table mobile overflow wrap" --domain ux -n 3
python3 $S "focus management content removed" --domain ux -n 3
python3 $S "touch target size" --domain ux -n 3
python3 $S "signals async loading state" --stack angular -n 3
python3 $S "accessibility aria live" --stack angular -n 3
python3 $S "announce aria attributes template" --stack angular -n 3
```

| Guideline returned | Verdict | On this step |
| --- | --- | --- |
| Loading Indicators: accessible busy status, keep layout and focus | applied | "Check now" stays in place, reads "Checking…", has `aria-busy` and `aria-disabled` |
| Submit Feedback: loading, then an outcome | applied | A requested check ends in a shown and announced outcome |
| Screen Reader: content makes sense read aloud | applied | One polite status line carries the state and the check outcome |
| Empty States: a helpful message and an action | applied | No decision yet: what is missing, that Next is open, and "Check now" |
| Loading States: skeletons or spinners for async work | rejected for the button | The shared loading pattern covers the first load; a repeat check keeps the last answer on screen |
| Table Handling: horizontal scroll or cards | rejected | The three "Created resources" columns fit at 390 px by wrapping between words |
| Target Size (Minimum), Touch Target Size | applied | Actions use `--eg-control-touch` |
| Touch Spacing: at least 8 px | applied | Card actions are spaced with `--eg-space-3` |
| Angular: signals for local and shared state | applied | The check state is a field of the signal store |
| Focus management query | no relevant result | Project rule instead: a removed control hands focus to the step |
| Angular accessibility queries (both) | no database match | Project precedent: `role="status"` line, as elsewhere in the app |

The other rows returned (error summary, back button, active navigation, deep linking, z-index, focus
appearance AAA, mobile keyboards, hidden overflow, state in services) do not concern this change.

## Visual defects

| Id | Severity | Defect | Screenshot |
| --- | --- | --- | --- |
| D1 | fixed | "Created resources" broke words inside headers and names at 390 px ("Resou/rce", "Proje/ct"). Headers now wrap between words; ids still wrap anywhere | `onboarding-complete-390`, `onboarding-complete-vi-dark-390` |
| D2 | minor, left as is | The "Created" step of the run timeline reads "Time unavailable". The run detail page shows the same text: it passes the same data to the shared timeline, which never gives that step a time | `onboarding-created-{w}` |
| D3 | minor | At 390 px the attempts stack as tall cards, so "Next" sits far below the decision (page height 5836 px when complete) | `onboarding-complete-390` |
