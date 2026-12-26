# Release view: fidelity against mockup 21 (09.3.1-T10)

Design: `docs/design/web-ui-v3/21-release-view.html`; states and invariants: `docs/design/web/release-view.md`.
The contract of `GetRelease`, `GetReleaseDecision` and `ListReleases` sets the limit of what can be shown.

Screenshots are local and not committed, under `/Volumes/Project/evidgate-wt/s805-shots/`: `proto-{1440,390}-<state>.png`
(mockup), `app-{list,view}-{1440,390}-{en,vi}-{light,dark}.png`, `state-<state>.png` (every state, 1440 en light,
`*-390-text200` at 390 with text doubled) and `long100-*.png` (100 long-named components, release `s805-100-pass`). The
app is the fixtures build on `dev/releases/...`: `app-view-*` show the release `s805-partial`, `app-list-*` the
`listReleases=ok` variant.

The freshness rows have their own shots under `/Volumes/Project/evidgate-wt/s823-shots/`:
`release-states-{1440,390}-{en,vi}-{light,dark}.png` (release `s805-states`: every `evidence_state` and both window
answers in the matrix), `release-<state>-{1440,390}-en-light.png` with `<state>` one of `newer`, `not-evaluated`,
`canceled`, `predates`, `late-open`, `closed-current`, `pending`, `no-run`, `policies`, and the mockup states
`proto-{1440,390}-<state>.png`.

Classes: **match**; **other feature**; **deviation** (decision id below); **tracked** (carried row below); **added**
(live only). No row is left "fixable now". Copy and data differences are not
listed. References come from file reads and grep.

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
| KPI "Evidence freshness 24 h", "Policy window · pr-12" | Age of the oldest evidence the decision used, with its exact time; no limit (`release-states-*`) | deviation | D-S805-12 |
| KPI "Late-evidence window 15 min", "Supplied by policy" | "Open" until the latest served `late_until`, or "Closed" when none is served (`release-late-open-*`, `release-closed-current-*`) | deviation | D-S805-13 |
| KPI tile icons | No icons | deviation | D-S805-2 |
| Button "Inspect release assessment" and dialog "Recorded release assessment" | No dialog: the stored reasons are on the page ("Recorded reasons", with their codes) | deviation | D-S805-3 |
| Matrix title and help line | Same | match | `release-binding-matrix.component.html` |
| "Filter component" select | Text filter over component key and label, kept in `?component=`, with "Showing n of m" and Clear | deviation | D-S805-4 |
| Column "Component", key as link | Key and label; the key is a link to its context entry only when there is one | match | same |
| Column "Recorded digest" with "Full digest not supplied." | "Recorded build": digest with full value and copy; a label-only component says "No build digest" and its label | match | same |
| Column "Bound run / evidence" (run id, evidence revision link) | Every bound run, linked to run detail at the counted revision; "Counted · Evidence revision n" | match | same |
| Evidence revision as its own link | Text beside the run link: no evidence-revision screen of its own | deviation | D-S805-5 |
| Column "Freshness" (Fresh, Predates build, No eligible run) | Same column: Current, Newer evidence, Not evaluated yet, Run canceled, Predates build, No eligible run, with the time the evidence was frozen (`release-states-*`) | match | `release-binding-matrix.component.html` |
| Column "Evidence completeness" per component | Same, "None" when no evaluation is used (`release-states-*`) | match | same |
| Column "Outcome" per component | Same (`release-states-*`) | match | same |
| (component state) | "Component status": Evaluated, Missing, No build to match, with reason words and code | added | same |
| Column "Stored run decision" | Same, "None" when nothing was stored; a stored PASS on evidence that is not current reads "Stored PASS · Evidence not current" instead of the pass chip (`release-states-*`) | deviation | D-S805-14 |
| 390: rows as stacked records | Stacked records with a label per value (also wherever the eight columns do not fit, 1280 included); the prototype's 390 rows overlap (`proto-390-default`) and were not copied | match | shared data table |
| Footer "not derived from these rows. Evaluated at …" | Same | match | same |
| Card "Evidence context", one entry per component with title and explanation | One entry per component that needs attention (reason, missing, label only), with its stored reason | deviation | D-S805-6 |
| Context entry freshness sentences and "run · ev-n" links | One sentence per state that is not current, the late-results time when the window is open, and the "run · ev-n" link (`release-states-*`) | match | `release-evidence-context.component.html` |
| Card "Pinned policy": revision id and explanation | Policy revision, decision id, evaluated time and the not-rewritten note | match | `release-evidence-context.component.html` |
| Policy hash "ph-114a…a38e" | "Policy hash" in the card; one per component when they differ (`release-states-*`, `release-policies-*`) | match | same |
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
| (none) | Predates build (`release-predates-*`), open window (`release-late-open-*`) | added | |
| pending | `state-pending` | match | |
| partial (one component's read failed, request id, Retry) | There is no per-component read; a failed decision read keeps every component and shows request id and Retry (`state-decision-503`, `state-decision-429`) | deviation | D-S805-10 |
| long (digests expanded, "Full digest not supplied") | The full digest is served: "Show full" and copy on each row; no such notice | deviation | D-S805-11 |
| failure (separate run-evaluation card) | Run evaluation belongs to the run screens (mockup 06) | other feature | mockup 06 |
| 412 conflict | Absent: the screen only reads | deviation | D-S805-8 |
| early ("Available in G4") | Absent: the screen is gated by the navigation phase | deviation | D-S805-8 |
| newer | "Evidence not current" notice, the Freshness word and the context sentence (`release-newer-*`, `release-not-evaluated-*`) | deviation | D-S805-15 |
| canceled | The same notice and words for a canceled run (`release-canceled-*`) | deviation | D-S805-15 |
| expired ("Late-evidence window closed") | No expiry exists: the tile says "Closed" (`release-closed-current-*`) | deviation | D-S805-12, D-S805-13 |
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
| D-S805-12 | No maximum evidence age exists, in a policy or in the product: freshness is a fact (age and time), never a limit, and nothing is "expired". |
| D-S805-13 | A release serves when each run stops accepting late results, not a window length; the browser compares no time with now to close it, and "Closed" is said on the tile, without a banner. |
| D-S805-14 | A pass chip on old evidence would read as a current pass. The stored decision is unchanged and named as stored. |
| D-S805-15 | One notice with a count covers every state that is not current; which component and why is in the Freshness column and the context card, not in a banner per state. |

## Run detail notice (no mockup state)

When the run's decision response names a newer frozen revision than the one it covers, the run page shows one notice
under the header, on every tab: "Newer evidence revision N is not evaluated yet; this decision covers revision M."
(**added**; `run-newer-evidence-*`, without it `run-evaluated-pass-*`). The pin banner on the evidence panel states a
different fact and stays.

## Carried rows

Registered in `docs/status-carried.md` by these titles.

| Row | Title | Elements |
|---|---|---|
| A | Release gates navigation entry stays closed until phase G2 (S805) | sidebar entry; the run-detail release link follows the same gate |

## Checks

- `e2e/shell/releases.spec.ts`: every state, 100 components at 1440/900/768/390 in en and vi with every computed font
  size and line height doubled (no page scroll), axe light and dark, keyboard list → release → bound run → back with
  focus kept, and Back from a release to page 2 of the list. Every evidence state, the window open and closed, the
  matrix unclipped at 1440 and 1280, and keyboard reach of the context run links and policy hashes.
- `e2e/shell/run-detail-newer-evidence.spec.ts`: the notice once on every tab in en and vi, light and dark, with axe;
  no notice without a newer revision; 390 with text doubled.
- The table renders as stacked records at 768 and 390 and wherever its columns do not fit.
