# Run screens: fidelity against mockups 01, 03, 04, 05 and 07 (09.10.1-T4)

Design: `docs/design/web-ui-v3/{01-app-shell,03-run-list,04-run-detail,05-evidence-panel,07-report-comparison}.html`;
the later owner decisions of #1414-#1419 and the feature lanes merged after them win where they differ.

Screenshots are **local and not committed** (`.local/` is git-ignored), under `.local/s795-fidelity/`:
`prototype/` (mockups), `app/` (before, at `a9029a659`), `app-after/` (after). Rendered with the fixtures build.
A `fixed here` row's "Live app" and "App shot" cells describe the screen **before** the fix.

Classes: **match**; **fixed here**; **other feature** (task id); **deviation** (decision id, PR, or the contract or
spec line that sets the limit); **tracked** (the carried row "Mockup elements without behaviour, runs and evidence
(S795)" in `docs/status-carried.md`; receiver is the task id in the Reference cell while that task is open,
otherwise the G2 exit review); **added** (live only). No row is left "fixable now". Copy and data differences are
not listed. The code graph could not index this worktree, so references come from file reads and grep.

## Changes outside the lane's feature folders

| File | Change | Other screens using it |
|---|---|---|
| `shared/run/attempt-summary.ts`, `shared/ui/run/attempts/` | attempt id (short, with copy) under the attempt number; full value in the inspector | onboarding sample run |
| `shared/ui/run/timeline/run-timeline.component.html` | the canceled-run note stays inside its card (`w-auto`) | onboarding sample run |
| `apps/web/scripts/check-no-fixture-code.vocabulary.mjs` | `rerun_scope` value `failed_subset` is contract vocabulary (tested: still a leak under any other member) | production bundle gate |


## Project overview and report comparison (mockups 01, 07)

Mockups: `docs/design/web-ui-v3/01-app-shell.html` (content only; the shell is another lane) and
`07-report-comparison.html`. Mockup shots are in `.local/s795-fidelity/prototype/`, the app before this
change in `app/`, after it in `app-after/`. Code graph: not available for this worktree (daemon error,
main index stale), so references come from grep and file reads.

Reading of the two screens:
- Live overview is the dashboard of PR #1364 (with #1370, #1374); the metric strip without KPI icons is
  the later v4 commit `c462fc7c0`. Those decisions win over the mockup.
- Live comparison is step 4 of project onboarding, PR #1582 (`features/onboarding/report-compare`): a
  report selector, declared against observed counts, discrepancy codes with a count and a reason, the
  counted cases with Load more, and no PASS/FAIL.

### Project overview

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Page title "Workspace overview" | all | H1 "Project overview" with page icon | deviation | #1364; title is the screen's nav name | overview-default-1440 | overview-default-1440 |
| Subtitle with case count, function count, project | default | Subtitle "project · organization"; counts sit in the Authoring widget | deviation | #1364 | overview-default-1440 | overview-default-1440 |
| Header "Browse cases" (secondary, outline) | default | Was absent. Now an outline link to the feature tree when it is not already the primary action | fixed here | `overview.page.html` `data-dashboard-browse-cases` | overview-default-1440 | overview-filled-en-light-1440 |
| Header "Open test runs" (primary) | default | Primary action from the navigation: "View runs" when the runs entry is open, else onboarding | match | #1364; `ENTRY_ACTIVE` | overview-default-1440 | overview-default-1440 |
| "As of ... UTC" stamp | default | Absent: each widget is read by its own route; no page-wide snapshot time | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "support grant sg-41 expired on ..." history line | default | Absent: the banner shows an active grant only | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "Organization / project" line | default | Header subtitle and breadcrumb | match | `overview.page.ts` `context` | overview-default-1440 | overview-default-1440 |
| "Artifact storage · 82%" link and "Server warning" | default, quota | Shell quota badge shows warned and blocked metrics on every screen | match | `quota-badge.component.ts`, `shell.component.html` | overview-quota-1440 | overview-default-1440 |
| KPI "Test cases" | default | Authoring widget "Manual cases" | deviation | `c462fc7c0` (KPI strip is the run sample) | overview-default-1440 | overview-default-1440 |
| KPI "In drafting" | default | Was absent. Now "Draft manual cases" in the Authoring widget | fixed here | `overview.page.ts` `drafts` | overview-default-1440 | overview-filled-en-light-1440 |
| KPI "Awaiting review" | default | "Pending changes" count in the Authoring widget | deviation | #1364 | overview-default-1440 | overview-default-1440 |
| KPI "AI credits 1 240 / 2 000, month, not currency" | default | Was "AI credit balance is not available from this API". Now a meter with available, used and monthly ceiling from `getAiCredit` | fixed here | `overview.page.ts` `credit`; contract `AiCreditView` | overview-default-1440 | overview-filled-en-light-1440 |
| KPI tile icons | default | No KPI icons | deviation | `c462fc7c0` | overview-default-1440 | overview-default-1440 |
| "Recent activity" card, event list | default | "Organization activity" table with details dialog, at the end of the grid | deviation | #1364 | overview-default-1440 | overview-default-1440 |
| "Case history" link in the activity card | default | Absent: case history is a later-phase screen and the shared activity widget has no action slot | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| Workspace card: current test case (code, version, title, status) | default | Absent: the case list has no "current" or "updated" ordering | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| Current case author, reviewer, requirement version, source chip, hash | default | Absent: not in `ManualCaseListItemDto` | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "3 changes await review" + note + "Review pending changes" | default | Pending changes count; the review link is now in Authoring shortcuts | fixed here | `overview.page.html` `data-dashboard-shortcuts` | overview-default-1440 | overview-filled-en-light-1440 |
| "Requirement & version history" disclosure | default | Absent: per-case history, no dashboard read | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "Recent test cases" table (case, title, source, updated, status) | default | Absent: the list route serves no source or updated time and orders by code | tracked | carried row S795; G2 exit; `ManualCaseListResponse` | overview-default-1440 | overview-default-1440 |
| "Browse the function tree" link | default | "Feature tree" in Authoring shortcuts | fixed here | `overview.page.html` | overview-default-1440 | overview-filled-en-light-1440 |
| Execution snapshot: run id | default | Recent runs table and run dialog | deviation | #1364 | overview-default-1440 | overview-default-1440 |
| Execution snapshot: evidence revision "ev-3" | default | Absent: not in `RunSummary` | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| Execution snapshot: "Evidence completeness" | default | Was absent. Now a "Completeness" column and a dialog field; a missing value reads "Unavailable" | fixed here | `dashboard-runs.component.ts`; `RunSummary.completeness` | overview-default-1440 | overview-filled-en-light-1440 |
| Execution snapshot: "Test outcome" | default | Absent: not in `RunSummary` | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| Execution snapshot: "Stored run decision" | default | Decision column and dialog field, "Pending" when none | match | #1364 | overview-default-1440 | overview-default-1440 |
| Execution snapshot: explanation of the pinned revision | default | Absent: no reason text in `RunSummary`; run detail owns it | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "Inspect run evidence" link | default | Was absent. Now in the run dialog while the run screens are open | fixed here | `dashboard-runs.component.ts` `runLink`; `ENTRY_ACTIVE('runs')` | overview-default-1440 | overview-run-dialog-en-light-1440 |
| Authoring shortcuts: Function tree, Pending changes, Generate tests | default | Was absent. Now links to the entries the caller can open | fixed here | `overview.page.ts` `shortcuts` | overview-default-1440 | overview-filled-en-light-1440 |
| Authoring shortcuts: Test case editor | default | Absent: the editor needs a chosen case; reached from the feature tree | deviation | #1364 | overview-default-1440 | overview-filled-en-light-1440 |
| Authoring shortcuts: Import / export | default | Absent: no navigation entry serves it | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "Catalog generation estimate: 12 AI credits" | default | Absent: an estimate belongs to a chosen generation input | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| Function tree card with root and counts | default | Was absent. Now the loaded root nodes with their item counts | fixed here | `overview.page.html` `data-dashboard-tree` | overview-default-1440 | overview-filled-en-light-1440 |
| Function tree nested levels with expand and collapse | default | Absent here: the dashboard reads root nodes only; the feature tree screen owns levels | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "4 branches · 3 levels · updated" line | default | Absent: the tree route serves no totals or update time | tracked | carried row S795; G2 exit | overview-default-1440 | overview-default-1440 |
| "Open full tree" link | default | "Feature tree" in Authoring shortcuts | fixed here | `overview.page.html` | overview-default-1440 | overview-filled-en-light-1440 |
| "Illustrative workspace" footer | all | Absent: real data | deviation | ui-rules UI31 | overview-default-1440 | overview-default-1440 |
| "Design review controls" | all | Absent: prototype tooling | deviation | ui-rules UI31 | overview-default-1440 | overview-default-1440 |
| Loading card "Fetching the selected scope" | loading | Each widget shows its own loading pattern | deviation | #1364 | overview-loading-1440 | overview-loading-en-light-1440 |
| "No projects yet" + "Set up your first project" | empty | A project route needs a project; widgets state their own empty result | deviation | #1364; organization overview owns first project | overview-empty-1440 | overview-empty-en-light-1440 |
| "No functions match these filters" + Clear filters | nomatch | No filters on the overview | deviation | #1364 | overview-nomatch-1440 | not rendered: no filter exists |
| "Workspace could not load" + request id + Retry | error | Per-widget error with request id and Retry; one retry-all on the run strip | match | #1364 | overview-error-1440 | overview-error-en-light-1440 |
| "Not authorized", no protected records | 403 | A widget the caller cannot read is hidden; a server 403 hides it too; all hidden states "No dashboard data is available for your access" | match | `project-dashboard.store.ts`; #1364 | overview-403-1440 | overview-limited-en-light-1440 |
| "Not found" | 404 | Widget error pattern for a 404 source | match | shared error pattern | overview-404-1440 | overview-credit-404-en-light-1440 |
| "Your session expired" + sign in | 401 | Shell session handling | match | shell lane | overview-401-1440 | not rendered: shell-owned |
| "Too many requests", Retry-After, no automatic retry | 429 | Widget error pattern with retry wait | match | shared error pattern | overview-429-1440 | overview-credit-429-en-light-1440 |
| "Someone else changed this" dialog, keep draft / reload | 412 | No write on the overview | deviation | #1364 (read only) | overview-412-1440 | not rendered: no write exists |
| "Preferences saved" notice | saved | No write on the overview | deviation | #1364 | overview-saved-1440 | not rendered: no write exists |
| Quota exhausted / blocked line | quota | Shell quota badge | match | `quota-badge.component.ts` | overview-quota-1440 | not rendered: shell-owned |
| Data source unavailable notice | unavailable | Widget error pattern | match | shared error pattern | overview-unavailable-1440 | overview-credit-error-en-light-1440 |
| "Could not save your language preference" | locale | Shell language switch | match | shell lane | overview-locale-1440 | not rendered: shell-owned |
| "Sign in to continue" | anonymous, revoked | Shell session handling | match | shell lane | overview-anonymous-1440 | not rendered: shell-owned |
| Support access banner with grant end | support | Shell support banner | match | shell lane | overview-support-1440 | overview-default-1440 |
| (live only) KPI strip: recent runs, PASS, FAIL, INCONCLUSIVE, collecting | default | #1364 | added | #1364 | overview-default-1440 | overview-default-1440 |
| (live only) Decisions by day with table view | default | #1374 | added | #1374 | overview-default-1440 | overview-default-1440 |
| (live only) Needs attention: new FAILs, waivers, quarantine, incidents | default | #1364 | added | #1364 | overview-default-1440 | overview-default-1440 |
| (live only) Organization results quota and AI token meters | default | #1364 | added | #1364 | overview-default-1440 | overview-default-1440 |
| (live only) Run facts dialog and activity details dialog | dialog | #1364 | added | #1364, #1380 (icon row actions) | overview-default-1440 | overview-run-dialog-en-light-1440 |

### Report comparison (onboarding step 4)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Page title "Report comparison" | all | Step card "Compare reports" inside project setup | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| Subtitle: run, evidence revision, report, stored decision | default | Report facts and sample run ID; no decision on this step | deviation | #1582 ("No PASS/FAIL") | compare-default-1440 | compare-partial-1440 |
| "Back to run" | default | "Open the run" link while run screens are open | match | `report-compare.component.html` `runLink()` | compare-default-1440 | compare-partial-1440 |
| "Compare cases" primary | default | The case table is on the same page | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| "Illustrative data" line | all | Absent | deviation | ui-rules UI31 | compare-default-1440 | compare-partial-1440 |
| "Frozen report · time" | default | "Received" fact of the selected report | match | #1582 | compare-default-1440 | compare-partial-1440 |
| "Compare with previous period" | default | Absent: the comparison route serves one report | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| KPI "Original rows" | default | "Stated by the producer" column | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| KPI "Normalized rows" | default | "Counted by Evidgate" column | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| KPI "Discrepancies" | default | "Differences recorded" list, one count per code | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| KPI "Evidence revision" | default | Absent: not in `ReportComparisonResponse` | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Per-case comparison" heading and explanation | default | "Test cases Evidgate counted" and the note that the causing case is not stored | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| "Discrepancy filter" | default | Absent: per-case discrepancies are not served | tracked | carried row S795; G2 exit; `ReportComparisonCase.discrepancies` is empty in V1 | compare-default-1440 | compare-partial-1440 |
| Per case: original producer block with raw message | default | Test case and status in the report; no raw message | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| Per case: normalized block, mapping chips, candidates | default | "Times reported" and "Note" columns; no mapping state per case | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| Per case: "Open original attempt" | default | Absent: a case row carries no attempt id | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Inspect discrepancy" button and dialog | default | Absent: no per-case discrepancy is stored | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Resolve mapping" | default | "Resolve mappings" link while the catalog screens are open | match | `report-compare.component.html` `mappingsLink()` | compare-default-1440 | compare-partial-1440 |
| Pagination "rows per page", Previous, Next | default | Cases load with "Load more" | deviation | #1582 | compare-default-1440 | compare-partial-1440 |
| "Report identity": producer, raw artifact | default | Producer and parser facts, "Download the raw report" | match | #1582 | compare-default-1440 | compare-partial-1440 |
| "Report identity": digests, manifest, policy provenance | default | Absent: not served | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Digests ... neither required nor used as a verdict" note | default | Absent with the digests | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Stored run context" disclosure | default | Absent: the run screen owns the stored decision | tracked | carried row S795; G2 exit | compare-default-1440 | compare-partial-1440 |
| "Design review controls" | all | Absent | deviation | ui-rules UI31 | compare-default-1440 | compare-partial-1440 |
| Loading card | loading | Loading pattern | match | #1582 | compare-loading-1440 | compare-loading-en-light-1440 |
| "No source report ... not a passing result" | empty | Waiting state: no report received, the page checks by itself | match | #1582 | compare-empty-1440 | compare-empty-en-light-1440 |
| "No results match these filters" | filtered | No filter exists | tracked | carried row S795; G2 exit | compare-filtered-1440 | not rendered: no filter exists |
| "Could not load" + request id + Retry | error | Failure block with request id and Retry | match | `report-failure.component.ts` | compare-error-1440 | compare-unavailable-en-light-1440 |
| "Not authorized. No counts are disclosed" | 403 | Failure block, no counts | match | #1582 | compare-403-1440 | compare-forbidden-en-light-1440 |
| "Not found" | 404 | Failure block | match | #1582 | compare-404-1440 | compare-not-found-en-light-1440 |
| "Session expired" + sign in | 401 | Shell session handling | match | shell lane | compare-401-1440 | not rendered: shell-owned |
| "Too many requests" + Retry-After | 429 | Failure block with the wait | match | #1582 | compare-429-1440 | compare-rate-limited-en-light-1440 |
| "Someone else changed this" | 412 | No write on this step | deviation | #1582 (read only) | compare-412-1440 | not rendered: no write exists |
| "Raw artifact restricted" | restricted | Download disabled natively with its permission reason; a server refusal is shown | fixed here | `report-download.component.ts` (`disabled` added) | compare-restricted-1440 | compare-no-permission-en-light-1440 |
| "Viewer access expired" + refresh | expired | A signed address is asked for at each click, so there is nothing to expire on screen | deviation | #1582 | compare-expired-1440 | compare-download-refused-en-light-1440 |
| "Matches: no reported discrepancies" (not a release decision) | matches | Matching state in words | match | #1582 | compare-matches-1440 | compare-filled-en-light-1440 |
| "Same count, different content" | same | Differences listed by code even when counts agree | match | #1582 | compare-same-1440 | compare-partial-en-light-1440 |
| "409 Mapping resolved elsewhere" | 409 | No write on this step | deviation | #1582 | compare-409-1440 | not rendered: no write exists |
| "Reprocessed evidence ev-4" notice | reprocessed | A report read again states it in the selector | match | #1582 | compare-reprocessed-1440 | compare-many-en-light-1440 |
| (live only) Report selector and "Load older reports" | default | #1582 | added | #1582 | compare-default-1440 | compare-partial-1440 |
| (live only) "Report read in part", parse failure and unsupported states | partial, error | #1582 | added | #1582 | compare-default-1440 | compare-unsupported-en-light-1440 |
| (live only) Wizard step header, progress, Back / Skip / Next, created resources | all | Onboarding shell | added | #1582; onboarding shell | compare-default-1440 | compare-partial-1440 |

### Shell checks named by the task

- Sidebar order from the manifest: `apps/web/src/app/shell/nav/nav-registry.spec.ts`
  `Shell_SidebarOrder_FromManifest` (also `nav-phase-map.spec.ts`).
- Breadcrumbs from the registered entries: `apps/web/src/app/shell/layout/shell-breadcrumbs.component.spec.ts`
  `uses the registered parent and detail label, never the raw case id or query`,
  `does not disclose an unavailable contextual parent`.
- Search / command palette from the manifest (`NAV_ENTRIES`): `apps/web/src/app/shell/layout/palette-source.spec.ts`
  (also `shell-search.component.spec.ts`).

All of these ran green on this tree.

### State matrix

Proof spec: `apps/web/e2e/shell/runs-fit-overview-compare.spec.ts`. Names are files in `app-after/`.
The page states (filled, empty, error, limited and credit states of the overview; every comparison
state except loading) ran at desktop/light/en with axe (colour contrast on), the status-in-words
probe, the overflow check and the secret probe, and ran the overflow check at 1440, 900, 768 and 390
in vi and en, as shipped, with copy 40 % longer and with text at 200 %. The filled state of each
screen ran axe and the status probe in all 8 combinations; dark theme is covered for the filled
state only. Loading shots carry no axe, overflow or secret check; dialogs ran axe only; the longest
names ran the overflow check only, on the overview at 390 px in vi.

The status-in-words probe skips the trend's bar segments: they are hidden from assistive technology,
each carries a pattern beside its colour (asserted), and the legend and table name the counts.

#### Project overview

| State | Screenshot or reason |
|---|---|
| filled (8 combinations) | `overview-filled-{en,vi}-{light,dark}-{1440,390}` |
| loading | `overview-loading-en-light-1440` |
| polling, late evidence | not rendered: the overview does not poll |
| empty | `overview-empty-en-light-1440` |
| no result for a filter | not rendered: the overview has no filter |
| partial (one source fails, the rest stay) | `overview-credit-error-en-light-1440` |
| error with request id | `overview-error-en-light-1440` |
| 403 / nothing readable | `overview-limited-en-light-1440` |
| 404 | `overview-credit-404-en-light-1440` |
| 429 | `overview-credit-429-en-light-1440` |
| no AI credit account / unmetered | `overview-credit-no-account-en-light-1440`, `overview-credit-unmetered-en-light-1440` |
| 409 on an action, 412 | not rendered: no write exists |
| canceled | not rendered: the dashboard fixture has no canceled run |
| run dialog, activity dialog | `overview-run-dialog-en-light-1440`, `overview-activity-dialog-en-light-1440` |
| longest names | `overview-long-names-vi-light-390` |
| 401, quota, locale error, anonymous, revoked | not rendered: shell-owned |

#### Report comparison

| State | Screenshot or reason |
|---|---|
| filled, counts match (8 combinations) | `compare-filled-{en,vi}-{light,dark}-{1440,390}` |
| loading | `compare-loading-en-light-1440` |
| polling, late evidence (no report yet, the page checks itself) | `compare-empty-en-light-1440` |
| empty | `compare-empty-en-light-1440` |
| no result for a filter | not rendered: the step has no filter |
| partial | `compare-partial-en-light-1440` |
| error with request id | `compare-unavailable-en-light-1440` |
| 403 | `compare-forbidden-en-light-1440` |
| download not permitted (disabled with reason) | `compare-no-permission-en-light-1440` |
| download refused by the server | `compare-download-refused-en-light-1440` |
| 404 | `compare-not-found-en-light-1440` |
| 429 | `compare-rate-limited-en-light-1440` |
| unparsed / unsupported report | `compare-malformed-en-light-1440`, `compare-unsupported-en-light-1440` |
| many reports / many cases / hostile text | `compare-many-en-light-1440`, `compare-large-en-light-1440`, `compare-hostile-en-light-1440` |
| 409 on an action, 412 | not rendered: no write exists on this step |
| canceled | not rendered: the step has no canceled branch and no fixture |
| dialogs | none on this step |
| 401 | not rendered: shell-owned |

### Missing evidence never reads as PASS

No "PASS" word, no success tone and no success icon:

- Overview: `overview.page.spec.ts` `never shows missing evidence as PASS and labels completeness and
  decision apart` (absent, incomplete, and the unknown literals `unparsed` and `expired`). The screen
  shows decision, state and completeness; it has no outcome field.
- Comparison: `report-compare.component.spec.ts` `never reads %s as a passing result` (no report,
  waiting run, unparsed, unsupported, partial, count not stated, unknown `expired` status, matching
  counts). The screen shows no run decision, run outcome or completeness field; it shows
  how each report was read and the status each case has in the report.
- Run list: `run-list-evidence.spec.ts` `never reads %s evidence as a pass`, and `keeps run state,
  completeness and decision as separately labelled columns` (no outcome column).
- Run detail: `run-header.component.spec.ts` `never reads $name as a pass` (the three labelled facts).
- Evidence panel: `evidence-honesty.spec.ts` `keeps %s evidence off any pass, beside a newer passing
  decision`.

### Replaced assertions

| Spec | Old assertion | New assertion |
|---|---|---|
| `e2e/shell/project-dashboard.spec.ts` | the usage widget has 1 meter | the usage widget has 2 meters (results quota and AI credits) and `[data-dashboard-credit] meter` is exactly 1 |

## Run list (mockup 03)

Mockup `docs/design/web-ui-v3/03-run-list.html`. Prototype shots are in `prototype/`, before shots in `app/`, after shots in `app-after/` (all under `.local/s795-fidelity/`). `P` = `prototype/03-`, `B` = `app/list-` (`B create-*` = `app/create-*`), `A` = `app-after/run-list-`; `{w}` = 1440 and 390; `A` names end `-en-light-1440.png` unless stated.

Not inventoried: the shared shell around the page (sidebar, navigation groups and counts, top bar, switchers, search, theme, notifications, language, user menu). Only the breadcrumb has a row. The shell is common to every screen and outside this slice's files.

### Run list page

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Breadcrumb "Quality workspace / Test runs" | all | shell breadcrumb "org > project" | deviation | #1321 app shell | P default-{w} | B default-{w} |
| Page title "Test runs" (copy ignored) | all | one `h1` "Runs" | match | UI31 | P default-{w} | A default |
| Icon chip beside the title (not in mockup) | all | shared page-header icon | added | UI31 shared header | - | A default |
| Subtitle "project · Local and CI executions" | default | no subtitle | deviation | #1409 (subtitle removed, pinned by `run-list.page.spec.ts`) | P default-{w} | A default |
| Context line "project · KEY / Local & CI execution evidence" | default | none; the shell switchers name the project | deviation | #1409 | P default-{w} | A default |
| "As of <time>" stamp | default | not shown | tracked | 09.3.1-T1: no `as_of` on `RunPage` | P default-1440 | B default-1440 |
| "Compare reports" button | default | not shown | deviation | 09.3.1 plan route table: comparison is per run report (`runs/:runId/reports/:reportId/compare`), no list target | P default-1440 | B default-1440 |
| "Create run" button | default | "Create run" | match | 09.3.1-T7 | P default-1440 | A default |
| Read-only notice at 390 | 390 | "Use a wider screen to create a run." | match | #1418 | P default-390 | B default-390 |
| KPI strip, one joined row, 2x2 at 390 | default | joined strip, 2x2 at 390 | match | #1409 | P default-{w} | B default-{w} |
| KPI icon chips | default | no icons | deviation | #1409 quiet metric strip | P default-{w} | A default |
| KPI "Executions" + "3 CI · 1 local" | default | "Runs on this page" + "Showing N"; CI/local split not served | tracked | 09.3.1-T1: no run source on `RunSummary` | P default-1440 | A default |
| KPI "Collecting" | default | "Collecting" | match | #1409 | P default-1440 | A default |
| KPI "With failures" (stored outcomes) | default | "Stored FAIL decisions"; outcome not on `RunSummary` | deviation | contract `RunSummary`; #1409 | P default-1440 | A default |
| KPI "Subset reruns" | default | "Labeled reruns" counted `rerun_label`, which the server always sends null; now counts `rerun_scope = failed_subset` | fixed here | `RunSummary.rerun_scope` (#1569) | P default-{w} | B default-{w}; A default |
| Register title "Run register" (copy ignored) | default | "Project runs" | match | UI31 | P default-1440 | A default |
| Register description | default | heading only | deviation | #1409 | P default-1440 | A default |
| "Rerun latest" button | default | not shown | other feature | 09.3.1-T7 (T7.3 rerun dialog) | P action-rerun-latest-1440 | B default-1440 |
| Filter "Source" | default | not shown | tracked | 09.3.1-T1: no source query or field | P default-1440 | A filters |
| Filter "Execution state" | default | "State" in the Filters popover | match | #1417, 09.3.1 AC9 | P default-1440 | A filters |
| Filter "Completeness" | default | none before; `completeness` is a served query | fixed here | 09.3.1 AC9, `listRuns` | P default-1440 | B filters-{w}; A filters |
| Filter "Stored run decision" | default | "Decision" | match | #1417 | P default-1440 | A filters |
| Filter "Rerun scope" (Full / Failed subset) | default | only the page-local "Run scope"; `rerun_scope` is a served query | fixed here | 09.3.1 AC9, `listRuns` | P default-1440 | B filters-{w}; A filters |
| Filters inline in the register, "Reset" | default | toolbar: Filters button, popover, "Clear filters" | deviation | #1417 compact filter toolbar | P default-1440 | A filters |
| Table caption "Execution, frozen evidence, outcome and stored decision" | default | accessible caption, not visible | deviation | #1408 | P default-1440 | B default-1440 |
| Column "Run / UTC": id and time | default | ref or time, short id, copy, UTC time | match | #1408, UI33 | P default-{w} | A default |
| Run cell: CI / Local source | default | not shown | tracked | 09.3.1-T1: no run source on `RunSummary` | P default-1440 | A default |
| Column order State, Completeness, Decision | default | Decision, State, Evidence | deviation | #1408 (decision first) | P default-1440 | A default |
| Column "Execution state" | default | "State", icon + word | match | #1408 | P default-{w} | A default |
| Evidence revision "ev-N" under the state | default | not shown | tracked | 09.3.1-T1: no evidence revision on `RunSummary` | P default-1440 | A default |
| Column "Completeness" badge | default | "Evidence" badge, dot + word | match | #1408 | P default-{w} | A default |
| Column "Test outcome" | default | not shown | tracked | 09.3.1-T1: no outcome on `RunSummary` | P default-1440 | A default |
| Column "Stored run decision" badge | default | "Decision" chip; no decision says so in words | match | #1408, UI14 | P default-{w} | A default |
| Column "Rerun scope": Full / Failed subset | default | a rerun said only "Derived run"; now "Full rerun" / "Failed subset" from `rerun_scope` | fixed here | `RunSummary.rerun_scope` | P default-1440 | B default-1440; A default |
| Rerun scope: "↳ parent run" | default | none before; now "↳ short id" (full id for screen readers), plain text as in the mockup | fixed here | `RunSummary.parent_run_id` | P default-1440 | A default |
| Column "Recent outcomes" sparkline / "No history" | default | not shown | tracked | 09.3.1-T1: no history on `RunSummary` | P default-1440 | A default |
| Row "View" button | default | eye icon button "View", opens a details dialog with Close; the run ref link opens the run | deviation | #1380 | P default-1440 | A default, A inspect |
| Row "More" menu: Rerun | default | not shown | other feature | 09.3.1-T7 (T7.3) | P default-1440 | A default |
| Row "More" menu: Reprocess report | default | not shown | other feature | 09.3.1-T7 (T7.4) | P default-1440 | A default |
| Row "More" menu: Request cancellation | default | cancel is on run detail | deviation | #1380 (list row action is View) | P default-1440 | A default |
| Footer "N shown · cursor · per page", Previous / Next | default | shared cursor pager "Showing 1–5" | deviation | UI26 shared pager | P default-1440 | A default |
| Mini chart legend note | default | not shown | tracked | 09.3.1-T1: belongs to the sparkline row | P default-1440 | B default-1440 |
| "Review fixtures only" note, "Design review controls" | all | not shown | deviation | prototype-only, `docs/design/web-ui-v3/README.md` | P default-1440 | B default-1440 |
| Ref-name search, quick chips All / FAIL / pending | default | shown | added | #1417 | - | A default |
| Unverified ref warning icon, copy run id button | default | shown | added | #1409, UI33 | - | A default |
| "Open the run for evidence completeness." hint | default | shown when a row has no completeness | added | #1408 | - | A default |
| Loading block "Loading run evidence" | loading | table skeleton and pager feedback | match | UI8 | P loading-{w} | B loading-1440; A loading |
| Empty "No runs yet" + help | empty | "No runs recorded" + help | match | UI8 | P empty-{w} | B empty-{w}; A empty |
| "Create run" in the empty block | empty | none before | fixed here | UI8 empty action | P empty-{w} | B empty-{w}; A empty |
| "Active filters: …" line | no match | applied count on Filters button, pressed chips | deviation | #1417 | P nomatch-{w} | A nomatch |
| "No results match these filters" + "Clear filters" | no match | same, plus page-local variant | match | UI8 | P nomatch-{w} | B nomatch-{w}; A nomatch |
| Error block: message, request id, Retry | error | 503 card with code, request id, Retry | match | UI8 | P error-{w} | B error-{w}; A error |
| "Not authorized" | 403 | shared forbidden pattern | match | UI8 | P 403-{w} | B 403-{w}; A 403 |
| "Not found" | 404 | shared not-found pattern | match | UI8 | P 404-{w} | A 404 |
| "Too many requests" + Retry-After | 429 | shared retry-after | match | UI8 | P 429-{w} | A 429 |
| "Your session expired" | 401 | sign-in page with "Your session expired. Sign in again to continue." | deviation | core session handling owns 401 (redirect, not an inline block) | P 401-{w} | A 401 |
| Linked edit conflict "Unsaved draft retained" | 412 | list has no If-Match write | deviation | contract: `createRun` has no ETag | P 412-{w} | not rendered: no such write |
| Read-only access notice | viewer | "Create run" disabled with its reason | match | 09.3.1-T7 | P viewer-{w} | B viewer-{w}; A viewer |
| Source unavailable / unlinked / prior / original source banners | source states | not shown | tracked | 09.3.1-T1: no script or source facts on `RunSummary` | P source-{w}, unlinked-{w}, prior-{w}, original-{w} | not rendered: no data |
| Accepted cancel receipt (202) | accepted | cancel is on run detail | deviation | #1380 | P accepted-{w} | not rendered: other screen |

### Create run dialog

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Header icon chip + project eyebrow | open | shared dialog header: title + description | deviation | UI7 shared dialog | P action-create-run-1440 | B create-open-1440 |
| Title "Create run" | open | "Create run" | match | UI7 | P action-create-run-1440 | A create-open |
| Lead text | open | description line | match | UI7 | P action-create-run-1440 | A create-open |
| "Environment" select | open | environment comes from the manifest | deviation | contract `createRun` (manifest_id) | P action-create-run-1440 | A create-open |
| "Run source" select | open | not in the request | deviation | contract `createRun` | P action-create-run-1440 | A create-open |
| Pinned suite / manifest text | open | "Manifest ID" input | deviation | contract `createRun` | P action-create-run-1440 | A create-open |
| Back / Confirm footer | open | Cancel / Create run | match | UI7 | P action-create-run-1440 | A create-open |
| Release ID, purpose, ref identity, components | open | shown | added | contract `createRun`, 09.3.1-T7 | - | B create-ref-1440 |
| Submitting | submitting | busy primary button | match | UI9 | P submitting-{w} | B create-submitting-1440; A create-submitting |
| "Created run receipt" | success | dialog closes and the new run opens | deviation | 09.3.1-T7 | P success-{w} | A create-accepted |
| Idempotency conflict (409) | 409 | alert in the dialog | match | 09.3.1-T7 | P 409-{w} | B create-409-1440; A create-409 |
| Interrupted response, "Retry same intent" | retry | "Run was not confirmed" alert, same intent key on resubmit (shown under the 429 answer) | match | 09.3.1-T7 | P retry-{w} | A create-429 |

#### State matrix

| State | After screenshots |
|---|---|
| Filled (en/vi, light/dark, 1440/390) | `default-{en,vi}-{light,dark}-{1440,390}` |
| Filters popover open (same 8 combinations) | `filters-{en,vi}-{light,dark}-{1440,390}` |
| Loading | `loading` |
| Empty project (writer: Create run in the block) | `empty` |
| Read-only grant (button disabled with reason) | `viewer` |
| No result for a server filter | `nomatch` |
| No result on this page for the page-local scope | `nomatch-page` |
| Server filters applied | `applied-filters`, `state-filtered` (canceled) |
| Partial evidence and canceled run | rows of `default` |
| 503 with request id | `error` |
| 401 | `401` |
| 403 | `403` |
| 404 | `404` |
| 429 with Retry-After and request id | `429` |
| Row details dialog | `inspect` |
| Create dialog open, ref identity open | `create-open`, `create-ref` |
| Create submitting, accepted | `create-submitting`, `create-accepted` |
| Create 409, 403, 404, 413, 422, 429 | `create-409`, `create-403`, `create-404`, `create-413`, `create-422`, `create-429` |
| Text copy +40 % | `longer-copy-{en,vi}-light-{1440,900,768,390}` |
| Text 200 % | `text-200-{en,vi}-light-{1440,900,768,390}` |
| Polling | not rendered: the list does not poll; it reads on navigation, filter, page turn and Retry |
| 412 | not rendered: the list and `createRun` have no `If-Match` write |
| Late evidence | not rendered: `RunSummary` has no late-evidence fact (run detail owns it) |

Every name is prefixed `app-after/run-list-`; names without a suffix end `-en-light-1440.png`.

#### Carried row "Runs list evidence badge clips at vi 1280 px"

No longer happens: the compact label for a missing value is now "Chưa có", not "Chưa có thông tin". `runs-fit-run-list.spec.ts` asserts that no evidence badge is cut or leaves its cell at vi 1280 px. The row can be closed.

## Run detail (mockup 04)

Mockup `docs/design/web-ui-v3/04-run-detail.html`. Screen: `apps/web/src/app/features/runs/detail/` (the Evidence
tab's own content and the producer table are the evidence slice) and `features/runs/actions/cancel/`.

Screenshots are local, under `.local/s795-fidelity/`: `P` = `prototype/04-`, `B` = `app/rd-` (before), `A` =
`app-after/run-detail-` (`-en-light-1440.png` unless a suffix is written); `{w}` = 1440 and 390. A `fixed here`
row's "Live app" and "App shot" cells describe the screen before the fix; the after shot is in `app-after/`.

Classes: **match**; **fixed here**; **other feature** (open task id); **deviation** (decision id, PR, or the
contract line that sets the limit); **tracked** (receiving task id; carried row "Mockup elements without
behaviour, runs and evidence (S795)"); **added** (live only). No row is left "fixable now". Copy and data
differences are not listed. Rerun and reprocess on the web screens belong to 09.3.1-T7 (carried row "No rerun control on the web run screen").

### Shared shell (owned by the app shell, not by this screen)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Sidebar groups, entries and active marker | default | manifest sidebar; only released, permitted entries | deviation | #1321 app shell (09.10.1-T2) | P default-{w} | B attempts-{w}; A filled |
| Sidebar count badges | default | none | deviation | #1321 app shell (09.10.1-T2) | P default-1440 | A filled |
| Top bar: project selectors, search, theme, account | default | present | match | 09.10.1-T2 | P default-{w} | A filled |
| Top bar: notifications, "VI" toggle, user name | default | locale and name sit in the account menu; no notifications | deviation | 09.10.1-T2 (#1321; notifications slot omitted by design) | P default-1440 | A filled |
| Breadcrumb "workspace / Run detail · run · revision" | all | "org > project > Runs > run id" | deviation | #1321 app shell | P default-{w} | A filled |

### Run detail: page head

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Title "Run detail" with icon chip | all | same | match | UI31 | P default-{w} | A filled |
| Subtitle "run · environment · date" | default | "Purpose · Version N"; id, ref and commit are in the header card | deviation | #1417 verdict header | P default-{w} | A filled |
| "Run actions" button | default | "Cancel run" in the header card (collecting runs only) | other feature | 09.3.1-T7 for rerun and reprocess; #1408 (Cancel hidden on terminal runs) | P default-{w} | A collecting |
| "Inspect evidence" primary button | default | Evidence tab; "View evidence" in the incomplete notice | deviation | #1417 | P default-{w} | A filled, A incomplete |
| Line "Illustrative data · As of <time> · project" | all | no page-wide snapshot time; project is in the shell | tracked | 09.10.1-T5 | P default-{w} | A filled |
| Anchor tabs "Evidence" and "Decision" | default | four URL tabs: Attempts, Evidence, Live decision, Context | deviation | #1417 | P default-{w} | A filled |
| (live only) "Back to runs" | all | present | added | #1417 | - | A filled |

### Run detail: verdict header

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Four large summary cards | default | one compact header card with four labelled facts | deviation | #1417, #1415 | P default-{w} | A filled |
| "Evidence completeness" with value | default | label, icon, badge | match | #1415 compact chips | P default-{w} | A filled |
| Completeness explanation "shard did not finalize" | incomplete | missing-reason count and incomplete notice with "View evidence" | match | #1417 | P default-{w} | A incomplete |
| "Test outcome" with value and reason line | default | label and outcome pill, "Unavailable" without an evaluation; reasons are on Live decision | match | #1417 | P default-{w} | A filled, A decision-fail |
| "Stored run decision" with value | default | label and chip; "Pending" or "Unavailable" in words | match | UI14, #1415 | P default-{w} | A filled, A decision-fail |
| "Stored evaluation · policy" line | default | evaluation id and policy hash are on Live decision | deviation | #1417 | P default-{w} | A decision-fail |
| "Evidence revision" number and frozen time | default | "Latest loaded freeze: N · time" and copyable id | match | #1417 | P default-{w} | A filled |
| (live only) run id, run state, ref, commit, pull request | all | header card rows | added | #1417 | - | A filled, A long-strings |
| (live only) "Selected evidence revision" when pinned older | decision-fail | shown | added | #1417 | - | A decision-fail |

### Run detail: attempts

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Attempts by execution" card title | default | "Attempts" | match | #1417 | P default-{w} | A filled |
| Card corner revision "ev-3" | default | revision is in the header card | deviation | #1417 (attempts are not revision-scoped, `listRunAttempts`) | P default-1440 | A filled |
| Column "Execution / attempt" with original/retry note | default | execution key with copy and "Attempt N"; retry chain in the inspector | match | #1417, 09.3.1-T4 | P default-{w} | A filled, A attempt-inspector |
| Attempt id under the execution | default | short id and copy button under "Attempt N", full value in the inspector; nothing when the row has no id (shared change: `shared/run/attempt-summary.ts`, `shared/ui/run/attempts`, also in the onboarding sample run) | fixed here | `RunAttemptSummary.attempt_id` (contract); proof `attempts-table.presentation.spec.ts` | P default-1440 | B attempts-1440; A filled, sample-run-attempt-id-{w} |
| Column "Raw status" | default | same | match | 09.3.1-T4 | P default-{w} | A filled |
| Raw failure message and request id | default | not served on the attempt | other feature | 09.4.1-T2 | P default-1440 | A filled |
| Column "Normalized" chip | default | "Normalised status", icon and word | match | 09.3.1-T4, UI14 | P default-{w} | A filled |
| Column "Duration" | default | same | match | 09.3.1-T4 | P default-{w} | A filled |
| Column "Assertion / links": message | default | not served (`Attempt` has no message) | other feature | 09.4.1-T2 | P default-1440 | A filled |
| Column "Assertion / links": case and script links | default | not shown; `case_id` alone gives no code or title | tracked | 09.4.1-T4 (case history; no open task names the link) | P default-1440 | A filled |
| Note "Flaky: a successful retry does not erase attempt 1" | default | both attempts stay as rows; no flaky label | other feature | 09.3.1-T8 | P default-{w} | A filled |
| Empty "No attempts in this run" | empty | "No attempts recorded" | match | #1417 | P empty-{w} | A attempts-empty |
| (live only) server-order line and healing-candidate line | default | shown | added | 09.3.1-T4 | - | A filled |
| (live only) status counts above the table | default | shown | added | #1417 | - | A filled |
| (live only) "Artifacts" count and row "Inspect" button | default | shown | added | #1380 icon row actions | - | A filled |
| (live only) attempt inspector dialog | dialog | execution, attempt, raw and normalised status, retry chain | added | #1417 | - | A attempt-inspector |
| (live only) paging line and pager | default | shown | added | UI register pattern | - | A filled |
| (live only) attempts read error with request id and Retry | error | shown inside the tab | added | UI error states | - | A attempts-unavailable |

### Run detail: producers, timeline, original failure

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Producer overview" table and note | default | on the Evidence tab (columns classified row by row in evidence.md) | deviation | #1417 | P default-{w} | A filled; tab content in evidence.md |
| "Run timeline" card in a right rail | default | "Run state timeline" card on the Context tab | deviation | #1417 | P default-{w} | A context-history |
| Timeline date and zone | default | each step carries its own time | match | 09.3.1-T2 | P default-1440 | A context-history |
| Timeline state steps | default | Queued, Running, Collecting, Complete or other terminal | match | 09.3.1-T2 | P default-{w} | A context-history |
| Timeline artifact and retry events | default | not in the run history | tracked | 09.4.1-T4 | P default-1440 | A context-history |
| "Original failure" callout | default | not served | other feature | 09.4.1-T2 | P default-{w} | A filled |
| "Inspect original attempt" link | default | row "Inspect" opens the attempt | deviation | #1380 | P default-{w} | A attempt-inspector |
| "Missing shard" link | default | missing reasons link from the Evidence tab | deviation | #1417 | P default-{w} | A incomplete |
| (live only) "History unavailable" line | default | shown when the run has no history | added | 09.3.1-T2 | - | A late-evidence |
| (live only) after-cancel note inside the timeline card | canceled | the note stuck 15px past the card at 1440 and 390; now inside it (`shared/ui/run/timeline`, also used by the onboarding sample run) | fixed here | card layout; proof `runs-fit-run-detail.spec.ts` | - | B canceled-context-{w}; A late-evidence |

### Run detail: context tab

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Execution context" card | default | same | match | #1408 | P default-{w} | A context-releases |
| Environment | default | environment and revision | match | 09.3.1-T2 | P default-{w} | A context-releases |
| Source "CI · provider" | default | not on the run | tracked | 09.10.1-T5 | P default-1440 | A context-releases |
| Infrastructure "Customer-managed" | default | not on the run | tracked | 09.10.1-T5 | P default-1440 | A context-releases |
| Manifest / suite, Policy, Evaluator | default | "Manifest summary" and "Additional execution context" disclosures; evaluator on Live decision | match | #1408 manifest field grid | P default-{w} | A context-releases |
| Release | default | "Release" card with chooser, name, state, version, bound run | match | 09.3.1-T2 | P default-{w} | A context-releases |
| Release component digests | default | component table with digest and environment revision | match | 09.3.1-T2 | P default-{w} | A context-release |
| "Bound-step metadata" table and capture note | default | no route serves it for a run | other feature | 09.4.1-T2 (step events) | P default-{w} | A context-releases |
| (live only) run version and purpose | default | shown | added | #1408 | - | A context-releases |

### Run detail: evidence workbench strip

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Pinned · revision" chip and newer-revision text | default | revision selector and newer-revision notice on the Evidence tab | deviation | #1417 | P default-{w} | A filled; tab content in evidence.md |
| "Inspect artifacts and producers" link | default | Evidence tab | deviation | #1417 | P default-{w} | A filled |
| "Stored decision and waivers" link | default | Live decision tab | deviation | #1417 | P default-{w} | A decision-fail |
| "Compare producer report" link | default | no link from run detail | tracked | 09.4.1-T4 (rerun comparison) | P default-{w} | A filled |

### Page states of the mockup state selector

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Loading run detail" | loading | loading pattern | match | UI loading pattern | P loading-{w} | B loading-{w}; A loading |
| "Could not load", request id, Retry | error | 503 state with request id and retry | match | UI error states | P error-{w} | A error-503 |
| "Session expired / Sign in" | 401 | redirect to the sign-in screen | deviation | #1321 sign-in (session is global) | P 401-{w} | A error-401 |
| "Not authorized" | 403 | same | match | UI error states | P 403-{w} | B 403-{w}; A error-403 |
| "Not found" | 404 | same | match | UI error states | P 404-{w} | B 404-{w}; A error-404 |
| "Too many requests", retry after | 429 | 429 state with request id and countdown | match | UI error states | P 429-{w} | A error-429 |
| "Someone else changed this — reload" | 412 | not possible: no write here takes `If-Match` | deviation | contract `cancelRun` (no `If-Match`) | P 412-{w} | A filled |
| "No attempts" | empty | see attempts | match | #1417 | P empty-{w} | A attempts-empty |
| "Filtered" | filtered | no filter on attempts | deviation | contract `listRunAttempts` (no filter parameter) | P filtered-{w} | A filled |
| "Collecting · pending evaluation" | collecting | state "Collecting", decision "Pending" | match | UI14 | P collecting-{w} | B collecting-{w}; A collecting |
| "A newer revision exists", inspect | historical | pinned revision shown; newer-revision notice on Evidence | match | #1417, 09.3.1-T3 | P historical-{w} | A decision-fail |
| "Canceled · terminal", late events | canceled | "Canceled" and the after-cancel note on Context | match | 09.3.1-T6 | P canceled-{w} | B canceled-{w}; A canceled, A late-evidence |
| "Stale epoch" | stale | producer table marks stale epochs | match | 09.3.1-T6 (Evidence tab) | P stale-{w} | A filled; tab content in evidence.md |
| "Normalized status examples" | statuses | raw and normalised columns | match | 09.3.1-T4 | P statuses-{w} | A filled |
| "No release bound" | no-release | same | match | 09.3.1-T2 | P no-release-{w} | B null-evidence-{w}; A context-no-release |
| "Approved by waiver" banner | waiver | `Decision` carries no waiver | other feature | 09.3.1-T9 | P waiver-{w} | A decision-fail, A filled |
| "Waiver expired" banner | expired | same | other feature | 09.3.1-T9 | P expired-{w} | A decision-fail, A filled |
| "Waiver revoked" banner | revoked | same | other feature | 09.3.1-T9 | P revoked-{w} | A decision-fail, A filled |
| "Quarantined case" | quarantine | not on the attempt | other feature | 09.3.1-T9 | P quarantine-{w} | A decision-fail, A filled |
| "Quarantine refused" | refused | no quarantine action | other feature | 09.3.1-T11 | P refused-{w} | A decision-fail, A filled |
| "Shadow candidate comparison" | healing | not on run detail | other feature | 09.5.1-T3 | P healing-{w} | A decision-fail, A filled |
| "Trace not ready" | missing-artifact | artifact states on the Evidence tab; viewer is separate | other feature | 09.4.1-T5 | P missing-artifact-{w} | A decision-fail, A filled |
| "No prior green profile" | no-profile | not on run detail | other feature | 09.5.1-T3 | P no-profile-{w} | A decision-fail, A filled |
| "Profile capture unavailable" | capture | not on run detail | other feature | 09.4.1-T5 | P capture-{w} | A decision-fail, A filled |
| "Case or script link unavailable" | links | no case or script links | tracked | 09.4.1-T4 (case history; no open task names the link) | P links-{w} | A filled |
| "Historical case revision" | historical-case | not on run detail | other feature | 09.4.1-T4 | P historical-case-{w} | A decision-fail, A filled |
| "Submitting request" with disabled control | submitting | dialog confirm natively disabled | match | 09.3.1-T7 | P submitting-{w} | A cancel-submitting |
| "Request recorded" | recorded | "202 · Cancel request recorded" with state polling; the dialog closes itself, so no "Return to run" button | match | 09.3.1-T7 | P recorded-{w} | A cancel-polling, A cancel-canceled |

### Dialogs

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Confirm run action" title and run id | dialog | "Request run cancellation?" and copyable run id | match | 09.3.1-T7 | P dialog-cancel-{w} | B cancel-dialog-{w}; A cancel-dialog |
| "Action" select (cancel, rerun, reprocess) | dialog | one command: cancel | other feature | 09.3.1-T7 | P dialog-cancel-{w} | A cancel-dialog |
| Rerun option and dialog | dialog | no rerun | other feature | 09.3.1-T7 | P dialog-rerun-{w} | A cancel-dialog |
| Reprocess option and dialog | dialog | no reprocess | other feature | 09.3.1-T7 | P dialog-reprocess-{w} | A cancel-dialog |
| Consequence text | dialog | dialog description | match | 09.3.1-T7 | P dialog-cancel-{w} | A cancel-dialog |
| "Back" and confirm buttons | dialog | "Keep run" and destructive "Record cancel request" | match | UI33 | P dialog-cancel-{w} | A cancel-dialog |
| (live only) optional reason with limit and error | dialog | present | added | contract `CancelRunRequest` | - | A cancel-dialog-invalid |
| (live only) 403, 409 and 429 refusals kept in the dialog | refused | shown; confirm stays disabled | added | 09.3.1-T7 | - | A cancel-forbidden, A cancel-conflict, A cancel-rate-limited |
| (live only) reason beside an unavailable "Cancel run" | no permission | the trigger was `aria-disabled` only; now natively `disabled` with the reason | fixed here | UI rule: unavailable is natively disabled | - | B no-cancel-permission-{w}; A no-cancel-permission |

#### State matrix

| State | Screenshots |
|---|---|
| loading | A loading |
| filled | A filled in en/vi, light/dark, 1440/390 (`filled-{locale}-{theme}-{width}`) |
| polling | A cancel-polling, A cancel-canceled |
| collecting | A collecting |
| empty | A attempts-empty |
| no result for a filter | not rendered: the screen has no filter |
| partial | A incomplete, A no-evidence, A attempts-unavailable |
| error with request id | A error-503, A attempts-unavailable |
| 401 | A error-401 |
| 403 | A error-403, A cancel-forbidden |
| 404 | A error-404 |
| 409 on an action | A cancel-conflict |
| 412 | not rendered: the screen has no write that takes `If-Match` |
| 429 | A error-429, A cancel-rate-limited |
| no permission | A no-cancel-permission |
| late evidence | A late-evidence |
| canceled | A canceled, A late-evidence |
| decision pending, fail, pass, shadow, unavailable | A decision-pending, -fail, -pass, -shadow, -unavailable |
| release: one, several, none, refused | A context-release, context-releases, context-no-release, context-release-refused |
| history | A context-history |
| long strings, copy +40%, text 200% | A long-strings; A {attempts,decision,context,history}-{longer,200}-{en,vi}-light-390 |
| dialogs | A cancel-dialog, cancel-dialog-invalid, cancel-submitting, attempt-inspector |

One geometry assertion changed (`run-attempts-target-size.spec.ts`): the attempt-id control sits on its own line below the attempt number, so it asserts `top >= numberBottom - 1` with that line as its reference row; the execution-key control keeps `bottom <= numberTop + 1`. Every size and overlap check is unchanged.

## Evidence panel and producer ledger (mockup 05)

Mockup: `docs/design/web-ui-v3/05-evidence-panel.html`. Live: run detail, Evidence tab, fixtures build.
Shot folders (under `.local/s795-fidelity/`): `P/` = `prototype/`, `B/` = `app/` (before), `A/` = `app-after/`.
Short names: `P/default` = `prototype/05-default-1440.png` (and `-390.png`).
Carried row for every `tracked` row: "Mockup elements without behaviour, runs and evidence (S795)".
The contract gaps behind the artifact, producer and revision facts are already named by `docs/status-carried.md` row "Evidence/decision/settings surfaces (UI review #10-#12)".

### Page shell and run summary (the run-detail page owns these)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Title "Evidence panel" with icon and `run · revision · kind` line | default | Run detail header, then the "Evidence" card title with folder icon | deviation | PR #1417: evidence is a URL-synced tab of run detail, no second page | P/default | B/05-default |
| "Run detail" button | default | Already on run detail | deviation | PR #1417 | P/default | B/05-default |
| "Compare report" button | default | Not on run detail | deviation | PR #1582: comparison is a step of project setup that links to the run, not a run-level screen | P/default | B/05-default |
| "Illustrative data · As of" line | default | Evidence revision time in the header | deviation | prototype-only label; PR #1417 header | P/default | B/05-default |
| Tabs Evidence / Decision | default | Tabs Attempts / Evidence / Live decision / Context | deviation | PR #1417 | P/default | B/05-default |
| Summary card: Evidence completeness + reason line | default | Header fact "Evidence completeness" with badge and missing count | deviation | PR #1417 sticky verdict header | P/default | B/05-fail-missing |
| Summary card: Test outcome | default | Header fact "Test outcome" (own label) | deviation | PR #1417 | P/default | B/05-default |
| Summary card: Stored run decision | default | Header fact "Stored run decision" (own label) | deviation | PR #1417 | P/default | B/05-default |
| Summary card: Frozen revision `ev-3` + time | default | Header fact "Evidence revision" and card subtitle "Selected evidence revision: N · time" | deviation | PR #1417 | P/default | B/05-default |

### Evidence region

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Evidence revision" label + select | default | Label, pin hint, select | match | | P/default | A/05-evidence-missing-en-light-1440 |
| Select option of a newer revision `ev-4 · complete` | default | All loaded revisions, newest first | match | | P/default | A/05-evidence-revision-list-open-en-light-1440 |
| Link "Missing reasons" beside the select | default | Was absent; now an in-page link that focuses the section | fixed here | `evidence-panel.component.html` `data-section-link` | P/default | B/05-fail-missing → A/05-evidence-missing-en-light-1440 |
| Link "Producer records" beside the select | default | Was absent; now an in-page link to the producer ledger | fixed here | same | P/default | B/05-default → A/05-evidence-pending-en-light-1440 |
| (live only) Pin hint button | all | Explains that the view stays pinned | added | DESIGN-evidence-panel §3 | | A/05-evidence-pin-help-open-en-light-1440 |
| (live only) "Load older revisions" | paged | Keyset walk | added | contract `listEvidenceRevisions` cursor | | A/05-evidence-older-not-loaded-en-light-1440 |

### Artifacts list and artifact detail

`GET /v1/runs/{r}/artifacts` lists a run's files (not a revision's), and the Files card at the end of the Evidence tab shows them as a table. Every element and state is classed in `S821-run-files-fidelity.md`; D821 below is its decision (D821, 00 §15 row 2026-12-26 "Playwright trace viewer and the files of a run"). The shots in this table are from before the card.

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Artifacts" card title + count badge | default | "Files" card; no total, the pager states the range | deviation | D821; keyset page | P/default | B/05-default |
| "Availability" filter | default, filtered | Absent: the route takes no filter | tracked | 09.4.1-T5 | P/default, P/filtered | B/05-default |
| Artifact rows: radio, name, id, status chip (Ready, Upload pending, Restricted, Scan pending, Rejected, Pending deletion) | default | Table rows: kind, id, state pill; no name or radio; a sensitive file has a pill and a reason, not a "Restricted" state | deviation | D821 | P/default | B/05-default |
| "Only ready artifacts have viewer access." | default | A reason on each row that offers no action | deviation | D821 | P/default | B/05-default |
| Artifact detail: eyebrow, title, status | default | The row's cells; no detail pane | deviation | D821 | P/default | B/05-default |
| Facts: artifact id, media type, size, checksum, wire state, revision | default | Id, media type, size, state; no checksum; attempt instead of revision | deviation | D821 | P/default | B/05-default |
| Capture provenance note | default | Absent | tracked | 09.4.1-T5 | P/default | B/05-default |
| "Open isolated viewer" button | default | "Open trace" / "Open report" row button; screenshot and video viewer absent | tracked | 09.4.1-T5 (evidence viewer spec 09.8.1-T3.2) | P/default | B/05-default |

### Missing evidence

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Card title | default | "Missing evidence reasons" | match | | P/default | A/05-evidence-missing-en-light-1440 |
| Count badge "3 records" | default | Count badge (number) | match | | P/default | A/05-evidence-missing-en-light-1440 |
| Rows divided by rules, no tile background | default | Was grey tiles; now divided rows | fixed here | `evidence-panel.component.html` | P/default | B/05-fail-missing → A/05-evidence-all-reasons-en-light-1440 |
| Reason code in mono | default | Code in mono | match | | P/default | A/05-evidence-all-reasons-en-light-1440 |
| Detail line under the code (`shard-3`, counts) | default | Explanation of the code, "Target details unavailable" | deviation | contract `EvidenceRevision.missing` is codes only; DESIGN-evidence-panel: a code alone names no target | P/default | A/05-evidence-missing-en-light-1440 |
| "Inspect" link per row | default | Absent for a code without a confirmed target | tracked | 09.4.1-T4 | P/default | A/05-evidence-missing-en-light-1440 |
| (live only) Copy button per code | all | Was on its own line; now beside the code | added | PR #1380 icon row actions | | B/05-fail-missing → A/05-evidence-all-reasons-en-light-1440 |

### Frozen revision facts

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Card title "Frozen revision" | default | No separate card: the revision and its time are the panel subtitle | deviation | PR #1417: other revision facts moved to the header and Context tab | P/default | A/05-evidence-pending-en-light-1440 |
| Revision hash | default | Absent | tracked | 09.4.1-T4 (not in `EvidenceRevision`) | P/default | A/05-evidence-pending-en-light-1440 |
| Frozen at | default | "Selected evidence revision: N · time" | match | | P/default | A/05-evidence-pending-en-light-1440 |
| Manifest / suite | default | Context tab | deviation | PR #1417 | P/default | A/05-evidence-pending-en-light-1440 |
| Policy | default | Context tab | deviation | PR #1417 | P/default | A/05-evidence-pending-en-light-1440 |
| Component digest | default | Context tab release panel | deviation | PR #1417 | P/default | A/05-evidence-pending-en-light-1440 |
| Newer revision "not pinned" | default, historical | Note "A newer revision exists" + "View latest revision" | match | | P/default, P/historical | A/05-evidence-historical-en-light-1440 |
| (live only) "Live evaluation reference" card | all | Evaluation id or "No live evaluation recorded" | added | contract `EvidenceRevision.evaluation_id` | | A/05-evidence-pending-en-light-1440 |

### Producer ledger

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Card title "Producer ledger" | default | "Producers" | match | | P/default | A/05-evidence-missing-en-light-1440 |
| Card subtitle "Frozen producer records" | default | No subtitle | deviation | contract: producer slots come from `getRun`, not from a frozen `EvidenceRevision`, so "Frozen" would be untrue | P/default | A/05-evidence-missing-en-light-1440 |
| Column Slot / identity | default | "Producer slot" (producer id) | match | | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Binding | default | "Bound identity state" | match | | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Finalized | default | "Finalize status" | match | | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Last sequence | default | "Last sequence" | match | | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Reported / accepted / expected | default | "Count / expected" + Mismatch chip | deviation | contract `RunProducerSlot` serves `count` and `expected` only | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Epoch | default | Absent; stale-epoch events shown | deviation | contract `RunProducerSlot` serves `stale_epoch_events`, no epoch number | P/default | A/05-evidence-slot-states-en-light-1440 |
| Column Late / after_cancel | default, after | "Informational events" + run-level after-cancel chip | match | | P/default, P/after | A/05-evidence-late-events-en-light-1440 |
| Unfilled values "—" | default | Words ("Not provided", empty-status pill) | match | | P/default | A/05-evidence-long-producers-en-light-1440 |
| Stacked layout at 390 | default | Stacked rows | match | PR #1326 | P/default-390 | A/05-evidence-missing-en-light-390 |
| (live only) Copy button per slot | all | Copy producer id | added | PR #1380 | | A/05-evidence-slot-states-en-light-1440 |
| (live only) Pager | many | 200 rows per page | added | 09.3.1-T6 | | A/05-evidence-many-producers-page-2-en-light-1440 |
| (live only) Event note | all | States what each count means | added | contract `after_cancel_events` | | A/05-evidence-missing-en-light-1440 |

### Disclosures under the ledger

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Original attempts and run timeline" | default | Attempts and Context tabs | deviation | PR #1417 | P/default | B/05-default |
| "Green profile and step metadata" | default | Absent | tracked | 13.6.1-T2 | P/default | B/05-default |
| "Execution context" | default | Context tab | deviation | PR #1417 | P/default | B/05-default |

### Prototype states

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Loading evidence panel" + line | loading | Loading pattern "Loading evidence revisions" | match | | P/loading | A/05-evidence-loading-en-light-1440 |
| "No evidence records … not a passing result" | empty | "No frozen evidence revision yet … No evidence verdict is inferred." | match | | P/empty | A/05-evidence-empty-en-light-1440 |
| "No results match these filters" + Clear | filtered | The files card has no filter | tracked | 09.4.1-T5 | P/filtered | B/05-default |
| Error title, request id, Retry | error | Error pattern with request id and retry | match | | P/error | A/05-evidence-error-503-en-light-1440 |
| "Not authorized" | 403 | "Not authorized" pattern (the first load read "Something went wrong" before) | fixed here | `evidence-panel.first-load.spec.ts` | P/403 | A/05-evidence-forbidden-403-en-light-1440 |
| "Not found" | 404 | "Not found" pattern (the first load read "Something went wrong" before) | fixed here | `evidence-panel.first-load.spec.ts` | P/404 | A/05-evidence-not-found-404-en-light-1440 |
| "Session expired" + Sign in | 401 | Handled by the session layer, not by this screen | deviation | the sign-in redirect is the app shell's | P/401 | not rendered |
| "Too many requests" + Retry-After | 429 | Rate-limit panel with the server wait, Retry held until then (the first load had no wait before) | fixed here | `evidence-panel.first-load.spec.ts` | P/429 | A/05-evidence-rate-limited-429-en-light-1440, A/05-evidence-older-429-en-light-1440 |
| "Someone else changed this" (linked policy edit) | 412 | This screen has no write | deviation | no mutating operation on the evidence tab | P/412 | not rendered |
| "Collecting snapshot ev-1" + Return | earliest | Only frozen revisions are listed; revision 1 is a normal pin | deviation | contract `listEvidenceRevisions` returns frozen revisions | P/earliest | A/05-evidence-historical-en-light-1440 |
| Historical revision note + "View ev-3" | historical | Newer-revision note + "View latest revision" | match | | P/historical | A/05-evidence-historical-en-light-1440 |
| "Complete frozen revision" | complete | No missing card; completeness in the header | match | | P/complete | A/05-evidence-pending-en-light-1440 |
| "No frozen evidence yet", Collecting chip | collecting | Empty notice; "Collecting" state chip in the header | match | | P/collecting | A/05-evidence-collecting-en-light-1440 |
| "Pending evaluation", Pending chip | pending | "No live evaluation recorded"; Pending chip in the header | match | | P/pending | A/05-evidence-pending-en-light-1440 |
| Additional missing reasons | reasons | All eight codes, each with its explanation | match | | P/reasons | A/05-evidence-all-reasons-en-light-1440 |
| "Late / after cancel" | after | Informational events + after-cancel chip | match | | P/after | A/05-evidence-late-events-en-light-1440 |
| "No artifacts in this revision" | no-artifacts | Files card "No files stored" (run-wide) | deviation | D821 | P/no-artifacts | B/05-default |
| "Video deleted" | deleted | "Deleted" state and reason on the file's row | deviation | D821 | P/deleted | B/05-default |
| "No prior green profile" | no-profile | No profile facts | tracked | 13.6.1-T2 | P/no-profile | B/05-default |
| "Profile capture unavailable" | capture | No profile facts | tracked | 13.6.1-T2 | P/capture | B/05-default |
| "Case or script link unavailable" | links | No links from this tab | tracked | 09.4.1-T5 | P/links | B/05-default |
| "Historical case revision" | historical-case | Case history is not on run detail | other feature | 09.4.1-T4 | P/historical-case | not rendered |

#### State matrix

| State | Screenshots |
|---|---|
| filled, partial: missing evidence | `A/05-evidence-missing-{en,vi}-{light,dark}-{1440,390}` (8) |
| pending / complete | `A/05-evidence-pending-en-light-1440` |
| historical pin | `A/05-evidence-historical-en-light-1440` |
| all eight reasons | `A/05-evidence-all-reasons-en-light-1440` |
| pin not on a loaded page | `A/05-evidence-older-not-loaded-en-light-1440` |
| older page loaded / loading / 429 | `A/05-evidence-older-{loaded,loading,429}-en-light-1440` |
| pin unavailable | `A/05-evidence-pin-unavailable-en-light-1440` |
| empty, collecting | `A/05-evidence-{empty,collecting}-en-light-1440` |
| loading | `A/05-evidence-loading-en-light-1440` |
| 503, 403, 404, 429 | `A/05-evidence-{error-503,forbidden-403,not-found-404,rate-limited-429}-en-light-1440` |
| slot states, late events, canceled, no producers, long ids, page 2 | `A/05-evidence-{slot-states,late-events,canceled,no-producers,long-producers,many-producers-page-2}-en-light-1440` |
| revision list open, pin hint open (every overlay) | `A/05-evidence-{revision-list-open,pin-help-open}-en-light-1440` |
| 40% longer copy, 200% text | `A/05-evidence-{missing,all-reasons,long-producers,slot-states,older-429,empty}-{40,200}pct-{en,vi}-light-390` |
| 401 | not rendered: the session layer redirects before this screen |
| 409, 412 | not rendered: the screen has no write |
| polling | not rendered: no evidence read polls; the run store reads once per load |
| artifact states (no artifacts, deleted, viewer) | Files card: shots listed in `S821-run-files-fidelity.md`; filtered: the card has no filter |
| full-value dialog | not rendered: the screen shows no truncated identifier with a dialog |

#### Changed keyboard-walk assertions

| Spec | Old assertion | New assertion |
|---|---|---|
| `run-detail-producers.spec.ts` | Shift+Tab from the first producer copy lands on the revision select | Lands on the "Producers" jump link, then on the revision select |
| `a11y-keyboard-runs.spec.ts` | Tab from the revision select enters the producer ledger | Tab reaches the "Producers" jump link first, then the ledger |
| `a11y-keyboard-runs.spec.ts` | Clear is pressed right after Apply | Waits for Apply's read to settle (Clear ignores a press while busy), then asserts the same stops |
| `run-detail-evidence.spec.ts`, `run-layout-focus.spec.ts` | A retryable 503 on the first revision read shows the error pattern | Shows the refusal window with the server wait, as the decision region does |
| `run-list-clarity.spec.ts` | The rerun label reads `failed_subset` | Reads the fixture's new label `subset:smoke` (`failed_subset` is now the scope, not a label) |

## UX pass (skill ui-ux-pro-max, priorities 1-9)

One review on the built fixtures screens; findings are fixed or in the carried rows named above.

| # | Category | Result | Evidence |
|---|---|---|---|
| 1 | Accessibility | pass | `runs-fit-*` axe and contrast specs; every status has text plus icon or marker |
| 2 | Touch and interaction | pass | filter selects, Apply and tabs are 44 px at 390; submitting states disable and say so |
| 3 | Performance | not measured | loading skeletons present; layout shift not measured |
| 4 | Style | pass | one card, table and icon set across the five screens |
| 5 | Layout and responsive | pass | tables become records at 390; filter panel reachable from 320x568 to 1440x900 |
| 6 | Typography and colour | fixed | overview credit amounts now use the locale's separators |
| 7 | Animation | not checked | no animation added |
| 8 | Forms and feedback | fixed | evidence first-load 403, 404 and 429 now name the refusal and the wait |
| 9 | Navigation | pass | breadcrumbs, back link and active tab |
