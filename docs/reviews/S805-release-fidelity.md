# Release view: fidelity against mockup 21 (09.3.1-T10)

Design: `docs/design/web-ui-v3/21-release-view.html`; states and invariants: `docs/design/web/release-view.md`.
The contract of `GetRelease`, `GetReleaseDecision` and `ListReleases` sets the limit of what can be shown.

Screenshots are local and not committed, under `/Volumes/Project/evidgate-wt/s805-shots/`: `proto-{1440,390}-<state>.png`
(mockup), `app-{list,view}-{1440,390}-{en,vi}-{light,dark}.png`, `state-<state>.png` (every state, 1440 en light,
`*-390-text200` at 390 with text doubled) and `long100-*.png` (100 long-named components, release `s805-100-pass`). The
app is the fixtures build on `dev/releases/...`: `app-view-*` show the release `s805-partial`, `app-list-*` the
`listReleases=ok` variant.

Classes: **match**; **other feature**; **deviation** (decision id below); **tracked** (carried row below); **added**
(live only). No row is left "fixable now". Copy and data differences are not
listed. The code graph was not available for this worktree, so references come from file reads and grep.

## Release view, 1440 and 390

Prototype shots `proto-1440-default`, `proto-390-default`; app shots `app-view-1440-en-light`, `app-view-390-en-light`.
The same rows hold at both widths unless the row says otherwise.

| Mockup element | Live app | Class | Reference |
|---|---|---|---|
| Shell: sidebar groups and counts, top bar search, bell, language switch, user name, breadcrumb | The live shell; breadcrumb is organization and project | other feature | shell (09.1.1) |
| Sidebar "Release gates", current | Not listed: the releases entry is phase G2 and only reads as open on the dev address | tracked | row A |
| Page title "Release view" | H1 "Release view" with the screen icon | match | `release-view.page.html` |
| Subtitle "name · release id · decision id" | Subtitle is the release name; release id is in the facts, decision id in "Pinned policy" | deviation | D-S805-1 |
| Primary "Open evidence context" | Same; moves focus to the context card; absent when the card would hold nothing (pending, empty) | match | `release-view.page.html` |
| KPI "Release assessment" with the stored verdict | Card with the stored decision chip; "Not passing", "Not evaluated", "No access" or "Unavailable" where no pass may be drawn | match | `release-aggregate.component.ts` |
| KPI assessment caption "release id · decision id" | Absent: both ids are elsewhere on the page | deviation | D-S805-1 |
| KPI "Bound runs n / m" and its caption | Same; an empty release says "No components" | match | `release-summary.component.ts` |
| KPI "Evidence freshness 24 h" | Absent: no freshness policy or value is served | tracked | row B |
| KPI "Late-evidence window 15 min" | Absent: not served | tracked | row B |
| KPI tile icons | No icons | deviation | D-S805-2 |
| Button "Inspect release assessment" and dialog "Recorded release assessment" | No dialog: the stored reasons are on the page ("Recorded reasons", with their codes) | deviation | D-S805-3 |
| Matrix title and help line | Same | match | `release-binding-matrix.component.html` |
| "Filter component" select | Text filter over component key and label, kept in `?component=`, with "Showing n of m" and Clear | deviation | D-S805-4 |
| Column "Component", key as link | Key and label; the key is a link to its context entry only when there is one | match | same |
| Column "Recorded digest" with "Full digest not supplied." | "Recorded build": digest with full value and copy; a label-only component says "No build digest" and its label | match | same |
| Column "Bound run / evidence" (run id, evidence revision link) | Every bound run, linked to run detail at the counted revision; "Counted · Evidence revision n" | match | same |
| Evidence revision as its own link | Text beside the run link: no evidence-revision screen of its own | deviation | D-S805-5 |
| Column "Freshness" (Fresh, Predates build, No eligible run) | Absent: not served | tracked | row B |
| Column "Evidence completeness" per component | Absent: completeness is served for the release only, shown in its own KPI card | tracked | row C |
| Column "Outcome" per component | Absent: not served | tracked | row C |
| (component state) | "Component status": Evaluated, Missing, No build to match, with reason words and code | added | same |
| Column "Stored run decision" | Same, "None" when nothing was stored | match | same |
| 390: rows as stacked records | Stacked records with a label per value; the prototype's 390 rows overlap (`proto-390-default`) and were not copied | match | shared data table |
| Footer "not derived from these rows. Evaluated at …" | Same | match | same |
| Card "Evidence context", one entry per component with title and explanation | One entry per component that needs attention (reason, missing, label only), with its stored reason | deviation | D-S805-6 |
| Context entry freshness sentences and "run · ev-n" links | Absent: the sentences are not served; run links are in the matrix | tracked | row B |
| Card "Pinned policy": revision id and explanation | Policy revision, decision id, evaluated time and the not-rewritten note | match | `release-evidence-context.component.html` |
| Policy hash "ph-114a…a38e" | Absent: not served | tracked | row C |
| "Separate example: run-1842 · ev-3 · FAIL" | Absent: prototype illustration | deviation | D-S805-7 |
| Watermark "G4 reference · Illustrative fixture" and "Design review controls" | Absent: prototype chrome | deviation | D-S805-7 |
| (none) | "All releases" link; facts: state, version, created, created by, release id | added | contract fields |
| (none) | Notices: stored result not shown as a pass, not evaluated, missing component, stale digest, mixed policy revisions, label only | added | `release-summary.component.html` |
| (none) | Manual evidence list inside "Evidence context" when the decision carries it | added | contract `manual_inputs` |
| (none) | Manual-only decision (no component in the aggregate): rows read "Not part of this decision (manual evidence)"; a PASS needs a counted manual input (`state-manual`) | added | `release-model.ts` |

## Mockup states

| Prototype state (`proto-1440-<state>`) | Live app | Class | Reference |
|---|---|---|---|
| loading | Loading pattern (`state-loading`) | match | |
| empty ("Unbound release · no components") | Empty matrix that says it is not a pass (`state-empty-components`) | match | |
| no-match (Clear filters) | Filter no-match state with Clear (component spec) | match | |
| 401 (Sign in) | App-wide redirect to sign in (`state-401`) | match | |
| 403 | Release read names `run:read` (`state-403-release`); decision read names `decision:read` and keeps the components (`state-403-decision`) | match | |
| 404 | Shared not-found pattern (`state-404`) | match | |
| 429 (Retry) | Shared error pattern with Retry-After and request id (`state-429`, `state-decision-429`) | match | |
| error (503, request id) | Same (`state-503`, `state-decision-503`) | match | |
| missing | `state-partial`, `state-missing-*`; a missing component never draws a pass chip | match | |
| stale digest | `state-stale` | match | |
| pending | `state-pending` | match | |
| partial (one component's read failed, request id, Retry) | There is no per-component read; a failed decision read keeps every component and shows request id and Retry (`state-decision-503`, `state-decision-429`) | deviation | D-S805-10 |
| long (digests expanded, "Full digest not supplied") | The full digest is served: "Show full" and copy on each row; no such notice | deviation | D-S805-11 |
| failure (separate run-evaluation card) | Run evaluation belongs to the run screens (mockup 06) | other feature | mockup 06 |
| 412 conflict | Absent: the screen only reads | deviation | D-S805-8 |
| early ("Available in G4") | Absent: the screen is gated by the navigation phase | deviation | D-S805-8 |
| newer, canceled, expired | Absent: no newer-revision, run-canceled or expiry fact is served on a release | tracked | row B |
| restricted | Covered by the decision 403 state | deviation | D-S805-9 |
| waived | Absent: waivers are a later feature | other feature | release waivers |
| (none) | stored FAIL, label only, mixed policy, several bound runs, manual only (`state-fail`, `state-label-only`, `state-mixed`, `state-multirun`, `state-manual`); 100 long-named components (`long100-*`) | added | |

## Release list (no mockup)

Mockup 21 has no list page; the whole screen is **added**, on the run-list pattern (`state-list-*`,
`app-list-*`): name (link), state, components, created, stored decision, completeness, cursor pager.
`decision_status: null` reads "No access", never "Not evaluated".

## Deviations

| Id | Decision |
|---|---|
| D-S805-1 | Ids sit where they are labelled (facts, policy card); the subtitle and KPI captions carry no id string. |
| D-S805-2 | KPI cards follow the live cards without tile icons (`c462fc7c0`). |
| D-S805-3 | Reasons are inline instead of behind a dialog: the same text, one step less. |
| D-S805-4 | A text filter instead of a select: a release holds up to hundreds of components. |
| D-S805-5 | The evidence revision opens through the run link (`?evidence_revision=`). |
| D-S805-6 | Context lists only components that need attention; a healthy component has nothing stored to explain. |
| D-S805-7 | Prototype illustration and chrome are not product UI. |
| D-S805-8 | The screen has no write (no 412) and no "early" placeholder. |
| D-S805-9 | A restricted reader sees the 403 states; there is no partially redacted release. |
| D-S805-10 | The release and its decision are each read whole, so a partial failure is the decision read failing. |
| D-S805-11 | Digests are served in full, so there is nothing to announce as not supplied. |

## Carried rows

Registered in `docs/status-carried.md` by these titles.

| Row | Title | Elements |
|---|---|---|
| A | Release gates navigation entry stays closed until phase G2 (S805) | sidebar entry; the run-detail release link follows the same gate |
| B | Release evidence freshness, late window and newer/expired facts not served (S805) | two KPIs, Freshness column, context sentences, newer/canceled/expired states |
| C | Release decision serves no per-component completeness, outcome or policy hash (S805) | two columns, policy hash |

## Checks

- `e2e/shell/releases.spec.ts`: every state, 100 components at 1440/900/768/390 in en and vi with every computed font
  size and line height doubled (no page scroll), axe light and dark, keyboard list → release → bound run → back with
  focus kept, and Back from a release to page 2 of the list.
- At 768 and 390 the table renders as stacked records; where it keeps columns and they do not fit (200 % text at
  1440 and 900) it scrolls inside its own container.
