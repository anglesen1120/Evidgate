# Authoring screens: fidelity against mockups 40-45 (09.10.1-T9)

Design: `docs/design/web-ui-v3/40..45-*.html`; later merged owner decisions win where they differ.
App screens: `apps/web/src/app/features/authoring/` (tree, `editor/`, `pending-changes/`, `generation/`,
`ai-settings/`, `import-export/`). Mockups 46 and 47 moved to 13.5.1-T7 and 13.8.1-T3 (plan rows changed by
this PR): their screens do not exist yet.

Screenshots are **local and not committed**, under `/Volumes/Project/evidgate-wt/s800-shots/`:
`prototype/` (mockups), `app/` (before), `app-after/` (after, vi), `app-after-en/` (after, en). Fixtures build,
1440 and 390 unless a row says otherwise. Each section names its own short prefixes.

Classes: **match**; **fixed here**; **other feature** (task id); **deviation** (decision, PR or contract line);
**tracked** (carried row in `docs/status-carried.md` with its receiver). Live elements the mockup does not draw
are listed apart. No row is left "fixable now".

## Across the six screens

| Check | Proof |
|---|---|
| axe (contrast and target size included) light and dark, vi and en, 1280 and 320 | `apps/web/e2e/shell/authoring-fit.spec.ts` |
| No sideways document scroll, 1440/900/768/390, vi and en, longest strings, copy +40%, text 200% | same spec; per-screen specs |
| Status has icon and text | same spec; import and export show no status element when filled, so it proves nothing there |
| Sidebar order, breadcrumb and screen search come from the manifest (AC2) | `apps/web/src/app/shell/nav/nav-registry.spec.ts` (`Shell_SidebarOrder_FromManifest`), `shell/layout/shell-breadcrumbs.component.spec.ts`, `shell-search.component.spec.ts`, `e2e/shell/navigation.spec.ts`. No test covers "no page copies navigation markup" |
| Generation and AI settings show one consent snapshot | **open**: the ai-settings contract has no consent field; carried row S441. `e2e/shell/ai-settings.spec.ts` asserts AI settings states nothing the generation read could contradict |
| 412 on a case write keeps typed text beside the newer version; leaving with unsaved text asks once | `e2e/shell/authoring-editor.spec.ts` and the editor unit specs |
| Keyboard only, focus back to the opener | `authoring-tree-keyboard.spec.ts`, `authoring-editor-focus.spec.ts` |

## 40 Feature tree

Shot paths are under `/Volumes/Project/evidgate-wt/s800-shots/`. "p:" = `prototype/40-<name>-{1440,390}.png`, "a:" = `app-after/tree-<name>-{1440,390}.png`. BEFORE shots: `app/tree-<name>-{1440,390}.png`. Code refs are under `apps/web/src/app/features/authoring/`.

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell: sidebar, top bar, scope switchers, breadcrumb | all | app shell | other feature (09.10.1 shell tasks; not this slice) | shell/** | p:default | a:default |
| Title "Feature tree" + subtitle | default | page header with icon tile and description; mockup 40 has no tile | deviation (tile from the v3 re-skin on develop, commit 300c9dbbf, PR #1337; kept) | authoring.page.html:1-35 | p:default | a:default |
| Subtitle counts "12 checklist items · 38 manual cases" | default | not shown | tracked (S664 "Mockup elements without behaviour, onboarding, catalog and authoring"; no inventory count is served; receiver: the plan task adding it) | - | p:default | a:default |
| "As of ... · project keys · ais-3" line | default | not shown | tracked (same S664 row; no as-of/AI-settings field in the tree read) | - | p:default | a:default |
| "Generate tests" | default | link, plus Refresh, Reports, Manual runs, Start run | match / added | authoring.page.html:36-90 | p:default | a:default |
| "Import / export" | default | primary link | match | authoring.page.html:91-101 | p:default | a:default |
| "New test case" | default, empty | no create route in web | tracked (S664 row; create-case screen/route missing) | - | p:default, p:empty | a:default, a:empty |
| Joined KPI strip with icon tile per cell, 2x2 at 390 | default | one card, 1px dividers, icon tile, label, number, scope; 2-up below the 4xl container | fixed here | authoring.page.html:103-137, authoring.page.ts | p:default | a:selected, a:leaf, a:default |
| KPI "Checklist items" (project) | default | "Direct checklist items" of the selected node | deviation (only per-node `item_count` is served, NodeDto) | authoring.page.ts | p:default | a:selected |
| KPI "Manual cases" (all categories) | default | "Manual cases"/"Loaded cases" loaded in scope | deviation (list is keyset paged, no total) | authoring.page.ts | p:default | a:default |
| KPI "Category cases" | category/leaf | shown for category scope | match | authoring.page.ts | p:category | a:leaf |
| KPI "Pending review" link | default | not shown | tracked ("Authoring design [OPEN] gaps, list endpoints (S433, #898)", OI-13-503 `pending_change_count`; receivers 13.1.1-T2/T5) | - | p:default | a:default |
| Hierarchy card + title + level caption | default | card, title, help hint, caption | match | authoring.page.html:138-160 | p:default | a:default |
| Module/feature/category tree with disclosure and guide line | default | nodes with disclosure, neutral guide line, "Current scope" + left bar on selection, also in the accessible name (#1391 compact rows + info dialog) | fixed here (guide line colour) | authoring-tree-pane.component.css | p:default | a:selected |
| Checklist and case levels inside the tree, checklist codes | default | tree shows nodes only | tracked (S664 row; `listAuthoringTree` returns nodes only, `ChecklistItemDto` has no code; more than half a day) | - | p:default | a:selected |
| Long node title wraps | default | wraps to two lines, then clamps; the full title is in the node details dialog | deviation (#1391 compact rows) | authoring-tree-pane.component.css | p:default | a:selected |
| Manual cases card + scope path | default | card, title, breadcrumb path with node info | match | authoring.page.html:209-252 | p:default | a:leaf |
| "Filter cases" disclosure | default | open disclosure | match | authoring-case-table.component.html:38-45 | p:default | a:default |
| Filter order Priority, Status, Source, Coverage, Owner | default | same order (Owner label reads "Creator") | fixed here | authoring-case-table.component.ts:206-241 | p:default | a:default |
| Selects 36px desktop | default | 36px (44px below 768 and coarse pointer) | fixed here | authoring-case-table.component.css | p:default | a:default, a:filter-open |
| Reset | default | "Apply filters" + "Reset"; 36px desktop, 44px below 768 and on coarse pointer | match / added (Apply) | authoring-case-table.component.html:160-175, authoring-case-table.component.css; e2e `authoring-tree-fit.spec.ts` | p:default | a:default |
| Table caption + columns selection, Manual case, Priority/status, Coverage, Actions | default | same | match | authoring-case-rows.component.html | p:default | a:default |
| Case link "CODE · vN" | default | code + revision chip on the key line | fixed here | authoring-case-rows.component.html:88-92 | p:default | a:selected |
| "Approved · vN" previous link | default | not shown | tracked (S664 "previous-approved link") | - | p:default | a:default |
| "Checklist parent" column | default | not shown; id is in the identifiers dialog | tracked (S664 row; list row has `checklist_item_id` only, no code) | - | p:default | a:dlg-ids |
| "Source / owner" column | default | not shown | tracked (S664 row; not in `ManualCaseListItemDto`) | - | p:default | a:default |
| "Awaiting review" status | default | draft / approved / retired | deviation (contract: list `state` enum) | contracts/openapi.yaml | p:default | a:default |
| Priority/status with words | default | icon + text pills; the longest word ("Đã ngừng sử dụng") is no longer elided | fixed here | authoring-case-rows.component.css; e2e `authoring-tree-fit.spec.ts` | p:default | a:leaf |
| Coverage text | default | icon + text, link count | match | same | p:default | a:default |
| "View" button | default | eye row action with accessible name (#1380) | deviation (#1380) | authoring-case-rows.component.html:133-136 | p:default | a:default |
| "Select visible rows · N selected" below table | default | selection toolbar above the table (#1402) | deviation (#1402) | authoring-case-rows.component.html:1-48 | p:default | a:rows-selected |
| Coverage footnote | default | help behind info icons (#1392, #1395) | deviation (#1392/#1395) | - | p:default | a:default |
| Export selected (implied by selection) | rows selected | `aria-disabled` with reason | deviation (#1402, UI26 exception; OI-13-502, same S433 row) | authoring-case-rows.component.html:36-48 | p:default | a:rows-selected |
| Stacked records at 390 | default | stacked records below 768; code and coverage lines wrap at enlarged text | fixed here | authoring-case-rows.component.html | p:default | a:default (390) |
| "Read-only on a narrow screen." note | 390 | note beside the unavailable control | deviation (UI26 reason beside control) | authoring-case-rows.component.html:50 | p:default | a:default (390) |
| Loading block "Loading the feature tree and manual cases" | loading | per-region loading (tree, table) | match | authoring.page.html:179-201 | p:loading, p:tree-loading | a:loading |
| Empty "No checklist items yet" + New test case | empty | project empty pattern, Import/export action | match; New test case tracked above | authoring.page.html:259-268 | p:empty | a:empty |
| No match + Clear filters | no-match | same | match | authoring-case-table.component.html:238-260 | p:no-match | a:no-match |
| Tree error with retry and request id | tree-error | error pattern with request id, retry | match | authoring.page.html:170-201 | p:tree-error, p:error | a:tree-error |
| Table loading / table error | table-* | same | match | authoring-case-table.component.html:212-260 | p:table-loading, p:table-error | a:table-loading, a:table-error |
| 401 sign-in | 401 | shell redirects to sign-in | match | core/http/api-gateway.ts:225 | p:401 | a:session-expired |
| 403 banner over kept data | 403 | access denied, data hidden, sentence why cases are not shown | fixed here (empty card had no reason); hiding data: deviation (UI44, server denial) | authoring.page.html:253-257 | p:403 | a:403 |
| 404 | 404 | not-found pattern, same withheld sentence | fixed here / deviation (same) | same | p:404 | a:404 |
| 429 with wait | 429 | retry-after | match | authoring.page.html:179-201 | p:429 | a:429 |
| 412 "changed elsewhere" | 412 | not possible: the tree performs no write | deviation (no write operation on this screen) | authoring-data.service.ts | p:412 | - |
| Category with no cases | category | "This category has no cases yet" | match | authoring-case-table.component.html | p:category | a:category |
| Read-only role | read | no write actions | match | authoring.page.html:36-101 | p:read | a:read |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| lifecycle count strip (wraps instead of clipping at 390), checklist item ID filter, title search, List help, order line, Refresh | default | lifecycle count strip (wraps instead of clipping at 390), checklist item ID filter, title search, List help, order line, Refresh | authoring-case-table.component.html:1-36,100-181 | a:default |
| copy code, identifiers dialog, pager, page size | default | copy code, identifiers dialog, pager, page size | authoring-case-rows / case-table | a:default, a:dlg-ids |


### Shots
- State shots are under `app-after/`; `states/` is unused. Selection is desktop only, so `rows-selected` has a 1440 shot only.

### States

| State | Result | Shots (`app-after/tree-…`) |
|---|---|---|
| loading | tree and table loading | loading, child-loading, table-loading |
| empty | project empty; empty branch | empty, child-empty, category |
| filter no result | empty pattern + clear | no-match |
| partial list | cursor "load more", capped notices | more-roots, partial-cases, partial-tree, bulk |
| stale after failed refresh | retained data + stale notice | stale |
| unsaved changes | n/a: read-only screen, no form draft | - |
| error with request id | tree, branch, table | tree-error, child-error, table-error |
| 401 | sign-in | session-expired |
| 403 | tree and table | 403, table-403 |
| 404 | tree | 404 |
| 409 / 412 on write | n/a: no write on this screen | - |
| 429 / unavailable retry | retry-after | 429, table-retry-after |
| AI off, no credit, generation queued/running/failed/refused | n/a: belongs to the generation screen; this screen only links to it | - |
| import row errors | n/a: import screen | - |
| dialog: node details | focus returns (row and breadcrumb) | dlg-node |
| dialog: case identifiers | focus returns | dlg-ids |
| popovers: hints, filter select | Escape returns focus to trigger | hint, filter-open |

### Proofs
- 200% text, 40% longer copy and longest strings at 1440/900/768/390, vi and en, no control cut off: `e2e/shell/authoring-fit.spec.ts` "feature tree".
- No sideways document scroll, vi and en, 1440/900/768/390, nine states: `e2e/shell/authoring-tree-fit.spec.ts`.
- Status is icon + text, no status word or lifecycle count cut off (1440/900/390), and the selected node's accessible name carries "Current scope": same spec.
- Keyboard only, vi and en, focus back to the opener: `e2e/shell/authoring-tree-keyboard.spec.ts`.
- Unavailable export with reason: existing `authoring-tree` specs and unit toolbar spec (`aria-disabled`, #1402 exception to "natively disabled").

### Left out
| Element | Reason | Receiver |
|---|---|---|
| New test case | no create route in web | S664 carried row |
| Subtitle counts, "As of" line | not served | S664 carried row |
| Pending review KPI | `pending_change_count` not served (OI-13-503) | 13.1.1-T2/T5 |
| Selected export | OI-13-502 | 13.1.1-T2/T5 |
| Checklist/case tree levels, checklist parent column | tree read returns nodes only; no checklist code | S664 carried row |
| Source/owner column, previous Approved link | not in list DTO | S664 carried row |

### UX search
Run with `skill://ui-ux-pro-max` `scripts/search.py`, `-n 3`:

| Command | Applied / rejected |
|---|---|
| `"disabled control reason" --stack angular` | The one project-stack search of this fix round (shared with the pending slice): no match for the concern. Rejected |
| `"touch target size" --domain ux` | Applied "Touch Target Size" with the project's 44px touch token below 768 and on coarse pointer (stricter than the WCAG 2.2 AA 24px minimum in the same result); "Touch Spacing" already holds (8px+ gap between Apply and Reset) |

### Replaced assertions
- `e2e/shell/authoring-tree.spec.ts` "filter guidance remains accessible at 390px": Tab to the Coverage hint now starts at `#authoring-case-source` (was `#authoring-case-state`), because the filter order now follows the mockup. Same assertion, same strength.

### Shared changes wanted
- Promote the settings KPI strip (`app-settings-page-counts`) to `shared/ui` with an icon input. Users: every settings tab page using it, plus this screen's local strip. Not done: cross-feature import is forbidden and `shared/**` is not editable in this lane.

## 41 Case editor

Folders: mockup shots `/Volumes/Project/evidgate-wt/s800-shots/prototype/41-<state>-<1440|390>.png` (P:), app shots `/Volumes/Project/evidgate-wt/s800-shots/app-after/editor-<state>-<1440|390>.png` (A:), old app `/Volumes/Project/evidgate-wt/s800-shots/app/`. App shots are vi, from the fixtures build of this worktree; the same states exist in en under `app-after-en/` (recaptured after the fix round).

### Inventory (every row holds at 1440 and 390 unless said)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Heading "Test case editor" + "project · Manual case authoring" | all | case title; code + version line; breadcrumb names the page | match | header shows the record (data) | P:default | A:default |
| Feature tree button | header | link, also the Back link | fixed here | editor.page.html `data-editor-tree-link` | P:default | A:default |
| Pending changes button | header | link | fixed here | `data-editor-pending-link` | P:default | A:default |
| "As of … / Minh Trần" meta strip | all | none | deviation | specimen data of the static mockup, no contract | P:default | A:default |
| Assigned reviewer | header | none | tracked | carried "Mockup elements without behaviour, onboarding, catalog and authoring (S664)" | P:default | A:default |
| Four strip cards, two by two at 390 | strip | two columns from a 20rem strip, four from 45rem; no copy leaves its cell at +40% text or 200% text size. Card icon above its label under a 45rem strip, beside it in the four-column row | fixed here | editor-record-summary.component.ts; e2e "record strip is two by two" | P:default-390 | A:default-390 |
| Manual case card: id | strip | code, copy | match | | P:default | A:default |
| "Approved · v4" link | strip | none | tracked | same carried row (previous-approved link) | P:default | A:default |
| Version card + "Immutable case revision" | strip | "Current revision: n" + approved-only note | match | role written out | P:default | A:default |
| Authoring status + "Not an execution result" | strip | status pill (icon + word) + note | deviation | UI14 / AC3: status is icon and word, not large text | P:default | A:default |
| Checklist card: id, node path | strip | item title, node path, id copy | fixed here | editor-context.ts, editor-record-summary.component.ts | P:default | A:default |
| Tabs Editor / Checklist review / Timeline | all | line tabs | fixed here | editor.page.html | P:default | A:default |
| "Case content" + human-edits sentence | editor | same | fixed here (padding) | | P:default | A:default |
| Title, Preconditions | editor | full width, one above the other, then Priority; fields with counters | fixed here | editor.page.html | P:default | A:default |
| (none) Description | editor | full width, after the steps (keeps the mockup's order and keeps step 1 on the first 1440x900 screen) | deviation | contract `ManualCaseDetailDto.description` | P:default | A:default |
| Priority | editor | label above select | fixed here | | P:default | A:default |
| "Paired steps" heading | editor | "Steps · action and expected result" | fixed here | | P:default | A:default |
| Step n: Action, Expected, Test data | editor | same; test data is a textarea | deviation | contract allows 2000 chars | P:default | A:default |
| Add step | editor | full width | fixed here | | P:default | A:default |
| Version reason | editor | optional textarea, counter | deviation | contract: optional, 500 chars | P:default | A:default |
| Save new version | editor | under the reason, end of form | fixed here | editor-save-bar.component.ts | P:default | A:default |
| Authoring record: checklist parent + tree link | aside | same | fixed here | | P:default | A:default |
| Provenance (author, source, time) | aside | source · change kind, time, author membership id; says unavailable when the newest history row is another version | fixed here | `listAuthoringVersions limit=1`; names not in contract | P:default | A:default (A:write-412-kept shows fallback) |
| AI assistance panel: AI-generated, awaiting review, suggested step, model line, estimate, Rebuild, Translate | editor | none | tracked | same carried row (AI assist/credit controls) | P:default | A:default |
| Narrow: editable form at 390 | 390 | desktop-required notice + read-only values | deviation | UI37, NarrowMutationPolicy | P:default-390 | A:default-390 |
| Narrow: field order | 390 | title, preconditions, priority, steps, then description and version reason | fixed here | editor-readonly-values.component.ts; e2e "record strip is two by two" | P:default-390 | A:read-only-390 |
| "Immutable versions" list (cards) | timeline | data table, newest first; rows: source, kind, time, ids, reason | deviation | UI10 | P:tab-timeline, P:history | A:timeline |
| (none) revision role | timeline | "Current" mark on the current row | fixed here | AC3; e2e "revision roles are written out" | - | A:timeline |
| Diff "v4 · Expected result / v5 …" | timeline | field diff of two chosen versions | match | | P:tab-timeline | A:timeline-compare |
| Restore vN as new version | timeline | in version detail | match | | P:history | A:timeline-detail |
| Restore dialog: title, sentence, reason required, Cancel, Restore | dialog | same | match | | P:dlg-restore | A:restore-dialog |
| Checklist review: item, pending edits, current/proposed split, "Queue checklist change" | tab | restyled review component | fixed here | restyled with the queue; rows in "Inventory: editor checklist review tab" of section 42 | P:tab-checklist, P:queued | A:checklist |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| (none) Move up / down / Remove | editor | three buttons; focus follows the step | keyboard reorder | A:default |
| (none) Case id, Last updated | aside | rows |  | A:default |
| (none) Open bugs block | below | list, link/unlink | existing feature | A:default |


### States

| State (mockup name) | App | Shot A: |
|---|---|---|
| default / long | yes; long strings wrap | default, long-strings |
| loading | yes (heading and loading line) | loading (`fixture.latency=2000`) |
| empty "No case selected" | N/A: route needs a case id | - |
| history filter no-result / empty | yes | timeline-no-match, timeline-empty |
| partial list | history pages by cursor ("Showing 1–3") | timeline |
| dirty | yes, "kept only in this tab" | dirty |
| validation / required | yes, errors linked to fields | validation, required-empty |
| submitting / saved | yes | saving, saved |
| error with request id | yes | write-503, load-error, timeline-error |
| 403 / 404 load | yes | forbidden, not-found |
| 401 | app-shell session handling, not editor | - |
| 403 / 409 on write | draft kept; the refusal stays while the user types, until the next save or "Dismiss message"; request id shown when served (a line under the panel for 403) | write-403, write-403-kept, write-409, write-409-kept, restore-403 |
| 429 on write | draft kept; save retries after the served wait | write-429 |
| 412 | compare dialog, then a standing "Not saved: newer version" note with a button to reopen | write-412, write-412-kept |
| read-only or retired | yes; priority, move up/down, remove and add are disabled and point to the visible reason with `aria-describedby` | read-only |
| reloaded | dialog's reload action | write-412 |
| restored | yes | restored |
| new-case / created | no create form on this route (`createManualCase` exists; not this screen) → other feature, owner to name the task | - |
| AI off / no credit / gateway / invalid output / pending-ai / queued AI | no AI panel → tracked (carried row above) | - |
| other-submitted "Save request preview" | mockup-only artefact | - |
| scope could not be restored after "Keep editing" | notice with Retry (`data-editor-scope-lost`) | no shot: fixtures cannot make resolveScope fail |
| leave dialog | alertdialog, Cancel focused | leave-dialog |
| link-a-bug picker / unlink dialog | existing component, unchanged; focus returns to "Link a bug" / the row's Unlink | e2e `authoring-editor-focus.spec.ts` |

### Prove
- No sideways scroll: e2e at 1440/900/768/390, vi and en (default and timeline views); capture report: none in any captured state (1440 and 390).
- Status not colour alone: asserted (word + icon; "Current" is text).
- 403 / 409 kept while typing, gone after Dismiss or a retry, focus to Save: `authoring-editor.spec.ts` (vi and en).
- A save re-reads provenance only; the parent item title and node path are not fetched again: `editor.page.spec.ts`.
- Focus returns, asserted: leave dialog (link, project switcher), 412 dialog (Save button, Compare button); restore dialog after Escape and after Cancel, link-a-bug picker after Escape, unlink dialog after Keep (`authoring-editor-focus.spec.ts`, vi and en).
- Keyboard: Tab from the title visits every enabled field and button of the form in reading order (title, preconditions, priority, steps, description, reason) up to Save (`authoring-editor-focus.spec.ts`, vi and en; disabled Move up/down are passed over). Step add/move/remove, leave dialog and 412 compare are driven by keys.
- Leave asks exactly once: tree link, browser Back, project switcher, organization switcher; Keep keeps text and restores scope; Discard leaves.
- 412 keeps typed text and shows the newer version beside it.
- Disabled with reason: move up/down at the ends are natively disabled with no sentence beside (position explains; the helper line under Add step names them). Read-only, retired and narrow have a visible sentence; in the read-only and retired form the disabled controls point to it.

### Left out
AI assistance panel, previous-approved link, assigned reviewer (carried row S664); create-case form; person names in provenance (contract has membership ids only).

### Replaced assertions
- editor.page.spec.ts: history "not called" → called once with `{limit:1}` (provenance); test renamed.
- editor-review-tab.spec.ts (unit, two places): same.
- authoring-editor.spec.ts: 412 expects ETag "4" and opened version 3 (stale fixture now starts behind); leave dialog is `alertdialog`; history snapshot ignores the moving "Current" mark.
- editor-review-tab.spec.ts (e2e): pending-queue link scoped to `app-checklist-review-tab` (header now has one too).
- fixture-authoring-editor.spec.ts: row count 15 → 20; stale ETags "3" → "4".
- authoring-editor-focus.spec.ts: the same full Tab sequence with `case-description` moved from second to just before `case-reason`.

### Shared changes wanted
- None required. Optional: `app-status-pill` cannot hide its dimension label, too wide for narrow table columns (used plain text instead).
- Optional: the shared forbidden panel of `app-request-state` shows no request id (the editor adds its own line).

### UX search
Run in the installed `skill://ui-ux-pro-max` folder.
- `python3 scripts/search.py "form error disabled aria describedby" --stack angular -n 4`: "Display validation errors clearly" already met; FormArray and interceptor rows rejected (signal store with template-driven forms, no HTTP work here).
- `python3 scripts/search.py "form submit error message persist" --domain ux -n 3`: Submit Feedback and Error Messages applied (the refusal stays and is announced by the existing status/alert region); IME row rejected (not this surface).
- `python3 scripts/search.py "disabled state explanation" --domain ux -n 3`: Disabled States applied, with the reason tied by `aria-describedby`; Active State and Deep Linking rejected.
- `python3 scripts/search.py "responsive grid mobile text zoom" --domain ux -n 3`: Text Reflow and Spacing applied (asserted at 390, +40% copy, 200% text); Mobile First and Viewport Meta unchanged.
- `python3 scripts/search.py "multi column form fields mobile" --domain ux -n 3`: labels and required marks already met; no layout rule applies.
- `python3 scripts/search.py "content jumping reload after save" --domain ux -n 3`: Content Jumping applied (title and path no longer reload on save); Truncation and Placeholder rows rejected.

## 42 Pending changes

Shot paths are relative to `/Volumes/Project/evidgate-wt/s800-shots/`: `p:` = `prototype/42-…png`, `a:` = `app-after/pending-…png` (the live app now, vi), `en:` = the same name under `app-after-en/`, `before:` = `app/pending-…png` (before this task).
`both` = the `-1440.png` and `-390.png` pair. Fidelity is presentation only; text, names, numbers and dates are not compared.
Carried row below = "Mockup elements without behaviour, onboarding, catalog and authoring (S664)" (`docs/status-carried.md`).

### Inventory: queue page

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell: sidebar, top bar, scope switchers, breadcrumb | all | shared app shell | other feature | 09.10.1 shell tasks; not in this slice's files | p:default both | a:default both |
| Title; no icon tile beside it | all | clock tile beside the title | fixed here | heading is shared `app-page-header` alone | p:default both | a:default both |
| Subtitle "project · Atomic authoring batch" | all | loaded and selected counts | fixed here | counts stay in KPI and toolbar | p:default both | a:default both |
| "Feature tree" outline link, no glyph | all | chevron-left glyph | fixed here | | p:default-1440 | a:default-1440 |
| "Apply as one version" primary | filled | present | match | one primary | p:default-1440 | a:default-1440 |
| Apply shown disabled with reason | empty | button removed | fixed here | unavailable = `disabled` + reason | p:empty-1440 | a:empty-1440 |
| Apply shown disabled with reason | loading, error | button removed | fixed here | same rule; e2e `authoring-pending-fit.spec.ts` | p:error-1440 | a:loading-1440, a:error-1440 |
| No reason text for an Apply that is not offered | loading, error at 390 | desktop-only notice; no Apply | fixed here | reason hidden with the button; e2e `authoring-pending-fit.spec.ts` | p:error-390 | a:loading-390 |
| Apply hidden on narrow | 390 | hidden | match | desktop-only write | p:default-390 | a:default-390 |
| Desktop-required notice | 390 | shared notice | match | | p:default-390 | a:default-390 |
| Context line "As of … · illustrative data" | all | absent | deviation | UI53 (no illustrative data) | p:default-1440 | a:default-1440 |
| Status banners sit above the KPI strip | stale, refused, 429, conflict, applying | below the KPI strip | fixed here | e2e `authoring-pending-fit.spec.ts` | p:429-1440, p:saved-1440 | a:rate-limited-1440, a:stale-1440, a:conflict-closed-1440 |
| KPI "Pending operations" | filled | "Loaded records" | match | server pages by cursor, no total | p:default both | a:default both |
| KPI "Base version av-12" | filled | absent | tracked | carried row; no queue base-version route. Task 13.1.2 follow-up | p:default-1440 | a:default-1440 |
| KPI "Checklist priority" | filled | absent | tracked | carried row; a queue has many targets | p:default-1440 | a:default-1440 |
| KPI "Script changes 0" | filled | absent | tracked | carried row; no script-change count route | p:default-1440 | a:default-1440 |
| KPI strip fills each row | 390 | third card leaves a grey empty cell | fixed here | | p:default-390 | a:default-390 |
| Card "Queued operations" + description | filled | card + header | match | | p:default-1440 | a:default-1440 |
| Toolbar band: "Select all" checkbox, "n of m selected", "Review selection" | filled | two buttons "Select all" / "Clear selection" in the header | fixed here | tri-state shared `hlm-checkbox` | p:default both | a:default both |
| Select checkboxes disabled below 768 | 390 | select-all and row checkboxes disabled, selection stays checked; a line says a screen of at least 768 pixels is needed (Apply is not offered there) | fixed here | mockup 42 disables them below 768; desktop-only write; `pending-changes.page.spec.ts` narrow resize, e2e `authoring-pending-fit.spec.ts` | p:default-390 | a:default-390 |
| Columns Select, Change, Status, Summary, Actions | filled | Select, Operation, State, Change reason, Actions | match | shared data table | p:default-1440 | a:default-1440 |
| Change cell: type + second line | filled | type + target title | match | | p:default-1440 | a:default-1440 |
| "Authored by <name>" | filled | absent | tracked | contract has `author_membership_id` only; id is in Change details. Needs member names on the change DTO (13.1.2 follow-up) | p:default-1440 | a:default-1440 |
| Status pill: icon + text | filled | shared pill, tone icon + text | match | WCAG 1.4.1 | p:default-1440 | a:default-1440 |
| Status pill glyph is a clock | filled | tone glyph (circle) | tracked (carried row "Shared components limit four authoring mockup details (S800)") | `shared/ui/chips/status-pill.component.ts` has no icon input (Shared changes wanted) | p:default-1440 | a:default-1440 |
| "View" text button per row | filled | eye icon button with accessible name | deviation | UI27, PR #1407 shared row action | p:default-1440 | a:default-1440 |
| Count line and pager | filled | present; the pager is inset from the card edge like the count line | fixed here | pager range from PR #1400; e2e `authoring-pending-fit.spec.ts` | p:default-1440 | a:default both |
| Stacked rows as label: value | 390 | shared stacked table (label above value) | tracked (carried row "Shared components limit four authoring mockup details (S800)") | `shared/ui/data-table` stacked layout | p:default-390 | a:default-390 |
| Narrow "Read-only" note | 390 | desktop-required notice | match | | p:default-390 | a:default-390 |
| "Batch review" card below the queue | filled | same | match | | p:default both | a:default both |
| "Partial batches are not supported" | filled | any selection can be applied | deviation | `applyAuthoringChanges` takes exact `change_ids` | p:default-1440 | a:default-1440 |
| "Version reason" full-width textarea | filled | textarea capped at 65ch | fixed here | | p:default-1440 | a:default-1440 |
| "Request metadata" disclosure | filled | same | match | | p:default-1440 | a:default-1440 |
| "The confirmation lists every target and repeats this reason" | filled | reason hint behind the info button | deviation | PR #1392 advisory hints behind the info icon | p:default-1440 | a:default-1440 |
| Blocked reason beside Apply | blocked, stale | inside the batch card, far below the button | fixed here | reason beside the disabled control | p:invalid-merge-1440 | a:stale-1440 |
| "Last applied version" note | filled | absent | fixed here | `listAuthoringVersions` (`batch_id`, `reason`, `created_at`); when the one page read holds a single batch and more follow, it says the previous version is not listed (`last-applied-version.component.spec.ts`) | p:default-1440 | a:default-1440 |
| Last applied: "av-12", author name | filled | not shown | tracked | versions have no queue sequence and only a membership id (13.1.1 follow-up) | p:default-1440 | a:default-1440 |
| Receipt banner near the top + feature tree link | applied | receipt at the page bottom, no link | fixed here | | p:saved-1440 | a:receipt-1440 |
| Empty card: title + "no empty version" sentence | empty | shared empty state | match | | p:empty both | a:empty both |
| KPI and last version under the empty card | empty | not shown | tracked (carried row "Shared components limit four authoring mockup details (S800)") | shared `app-request-state` empty replaces content | p:empty-1440 | a:empty-1440 |
| Error card "could not be loaded" + Retry + request id | error | shared request state | match | | p:error both | a:error both |
| 403 card | forbidden | shared forbidden pattern | match | | p:403 both | a:forbidden both |
| 404: no Apply, no "wait for the queue" sentence | not found | Apply and its reason were shown beside "Not found" | fixed here | same as 403; e2e `authoring-pending-fit.spec.ts` | p:403-1440 | a:not-found both |
| 401 card | session expired | app session handling | other feature | shell/session (01-07) | p:401-1440 | n/a (no page state) |
| 429 banner with wait and Retry | rate limited | shared retry-after | match | | p:429-1440 | a:rate-limited-1440 |
| Conflict dialog | 412 | shared conflict dialog | match | | p:412-1440, p:dialog-conflict-1440 | a:conflict-1440 |
| "Review conflict" after closing it | 412, dialog closed | banner with Reload only | fixed here | e2e `authoring-pending-fit.spec.ts` | p:412-1440 | a:conflict-closed-1440 |
| "Queued now → After 0 pending" bar in apply dialog | confirm | absent | deviation | cursor queue has no total | p:dialog-bulk-1440 | a:apply-consent-1440 |
| Numbered "operation · target — consequence" list | confirm | cards per change without numbers | fixed here | exact change ids are kept | p:dialog-bulk-1440 | a:apply-consent-1440 |
| "Only authoring content changes …" note | confirm | absent | fixed here | e2e `authoring-pending-fit.spec.ts` (note is below the fold of the dialog) | p:dialog-bulk-1440 | a:apply-consent-1440 |
| "If-Match" row in the dialog | confirm | absent | deviation | ETag is read just before apply (13.1.2 §5) | p:dialog-bulk-1440 | a:apply-consent-1440 |
| Red apply button for merge/split/delete batches | confirm | red for any non-comment batch | match | destructive style only for destructive changes | p:dialog-bulk-1440 | a:apply-consent-1440 |
| Change dialog title = target item + id chip | view | title "Change details", subject = operation; target title first in the body | deviation | PR #1360 shared dialog pattern, asserted by `checklist-review-tab.context.spec.ts` | p:dialog-view both | a:view-merge-1440 |
| Change dialog order: status, apply checks, preview, reason, facts | view | facts first, preview last | fixed here | | p:dialog-view-merge both | a:view-merge-1440 |
| Status chip "Queued · not applied" | view | "Queued" | fixed here | rejected or waiting changes read as not applied | p:dialog-view-1440 | a:view-merge-1440 |
| Before/after values, impacts, affected-case links | view | preview lines + "impact unavailable" | tracked | carried row; change DTO carries no before values or impact | p:dialog-view-merge both | a:view-merge-1440 |
| "Open case timeline" link | view | absent | tracked | change DTO has a checklist target, no case id | p:dialog-view-1440 | a:view-merge-1440 |
| Refused change reads as never applied | refused apply | row pill "Refused" + reason | match | asserted by test added here | p:invalid-merge-1440 | a:refused-1440 |
| Generated / proposal / manual case review rows | G2-G4 | absent | other feature | later phase, `ACTIVE_PHASE` unchanged | p:phase-G4-1440, p:dialog-view-proposal-1440 | a:default-1440 |
| Duplicate submit message | duplicate | idempotent replay returns the same receipt | deviation | 13.1.2 §5 Idempotency-Key | p:duplicate-1440 | a:receipt-1440 |
| "Design review controls" | all | absent | deviation | prototype-only (UI53) | p:default-1440 | a:default-1440 |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| KPI "Selected", "Blocked" | filled | present | contract selection/block data | a:default-1440 |
| Row "⋯" discard menu | filled | present | contract discard route | a:default-1440 |
| (not in the mockup) Info alert "One atomic batch, exact reviewed selection" | filled | present in the batch card | `applyAuthoringChanges` takes exact `change_ids`: unchosen changes stay queued; Apply neither publishes nor approves | a:default both |
| (not in the mockup) "Selected changes: N" in the batch card | filled | present above the version reason | the card is where "Review selection" lands, away from the toolbar count | a:default both |


### Inventory: editor checklist review tab (`41-test-case-editor.html`, tab "Checklist review")

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| One card with a ruled header | filled | loose header and separate cards | fixed here | | prototype/41-review-tab both | a:review-tab both |
| Heading + "item code · priority" | filled | heading + server filter note, "Parent item priority: Not provided" | tracked | no single-checklist-item read route (13.1.1 follow-up) | prototype/41-review-tab-1440 | a:review-tab-1440 |
| Item title | filled | parent item id | tracked | same missing route | prototype/41-review-tab-1440 | a:review-tab-1440 |
| Related case link | filled | "Related cases: Not provided" | fixed here | `listManualCases?item_id=`; loading says so, and "No live cases" is never claimed while a later page is unread (`checklist-review-tab.context.spec.ts`) | prototype/41-review-tab-1440 | a:review-tab-1440 |
| Raised blocks for edits and preview | filled | pending changes table + view dialog | match | shared data table | prototype/41-review-tab-1440 | a:review-tab-1440 |
| "Queued change target, not a related case" sentence | filled | absent | deviation | illustrative text (UI53) | prototype/41-review-tab-1440 | a:review-tab-1440 |
| "Pending changes" link | filled | "Review the project pending queue" link | match | | prototype/41-review-tab-1440 | a:review-tab-1440 |
| One primary "Queue checklist change" | filled | four outline buttons, no primary | fixed here | comment is the form submit, so it is the primary | prototype/41-review-tab-1440 | a:review-tab-1440 |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| Comment and reason fields, merge/split/delete | filled | present | contract change types | a:review-tab-1440 |


### States

Shots `app-after/pending-<name>-<width>.png` (vi), `app-after-en/` (en). "fit" = `e2e/shell/authoring-pending-fit.spec.ts`.

| State | How reached | Shot (name, widths) / test |
|---|---|---|
| Queue filled | default | default 1440, 390 |
| Loading, Apply disabled + reason | `fixture.latency=2000` | loading 1440, 390; fit |
| Error with request id, Apply disabled + reason | `listAuthoringChanges=unavailable` | error 1440, 390; fit |
| Forbidden | `listAuthoringChanges=forbidden` | forbidden 1440, 390 |
| Not found (no Apply) | `listAuthoringChanges=not_found` | not-found 1440, 390; fit |
| Empty, Apply disabled + reason | `listAuthoringChanges=empty` | empty 1440, 390 (Apply hidden at 390) |
| Narrow: selection locked with reason | 390 | default 390; fit |
| Stale selection | `listAuthoringChanges=selection` | stale 1440, 390 |
| Long / hostile strings | `listAuthoringChanges=hostile` | long 1440, 390; long-view 1440, 390 |
| Nothing selected | header checkbox | no-selection 1440 (selection is locked at 390) |
| Change dialogs | View | view-comment, view-delete, view-merge, view-split |
| Apply consent, scope note | Apply | apply-consent 1440; fit |
| Receipt | confirm apply | receipt 1440 |
| Refused, never applied | `applyAuthoringChanges=refused` | refused 1440 |
| Conflict, and reopen after closing | `applyAuthoringChanges=stale` | conflict 1440, conflict-closed 1440 (Apply is not offered at 390); fit |
| 429 | `applyAuthoringChanges=rate_limited` | rate-limited 1440 |
| Write refused | `applyAuthoringChanges=forbidden` | apply-forbidden 1440 |
| Session without `authoring:write` | `listPermissions=authoring-editor-read` (or `limited`): the route needs write access, so the forbidden pattern shows | read-only 1440, 390 |
| Discard consent | row menu | discard-consent 1440 |
| Latest version failed | `listAuthoringVersions=unavailable` | versions-failed 1440; fit |
| Review tab | case editor, 2nd tab | review-tab, review-readonly 1440, 390 |
| Merge / split / delete dialogs | review tab | merge-dialog, split-dialog, delete-consent 1440 |
| Queued, validation, duplicate, quota | review tab | queued, review-errors, queue-duplicate, queue-quota 1440 |

Gap: a 403 on discard or on queueing has no fixture variant, so no shot; the 403 write path is shown and tested through apply (`pending-changes.page.spec.ts` "403 write refusal").

### Left out

Every `tracked`, `deviation` and `other feature` row above. No server route or contract was added.

### UX search

Run with `skill://ui-ux-pro-max` `scripts/search.py`, `-n 3`:

| Command | Applied / rejected |
|---|---|
| `"disabled control reason" --stack angular` | No match for the concern (form validation and control flow rows). Rejected; the domain query below answers it |
| `"disabled state reason" --domain ux` | Applied "Disabled States": narrow checkboxes use the shared disabled styling (`not-allowed` cursor on the box, default on the "Select all" label), plus a visible reason bound by `aria-describedby`. "Active State", "Deep Linking": not the concern |
| `"loading indicator async" --domain ux` | Applied "Loading States": related cases say they are loading (a text line, not a skeleton: one short value in a facts list). "Loading Buttons", "Focus States": unchanged by this fix |
| `"empty state truncated list" --domain ux` | Applied "Empty States" in reverse: no empty claim while pages are unread; an unlisted previous version is stated. Other two rows are navigation, rejected |

### Replaced assertions

| Spec | Before | After |
|---|---|---|
| `checklist-review-tab.context.spec.ts` | related cases read "Not provided" | live cases linked, retired left out; a failed read says so |
| `pending-changes.page.spec.ts` empty queue | only no apply call | Apply disabled and its reason shown (plus no call) |
| `pending-changes.page.spec.ts`, `authoring-pending.spec.ts` | `[data-pending-clear-selection]` | `[data-pending-select-all]` checkbox |
| `authoring-pending.spec.ts` merge source | `…0001` "Pay by card" | `…0002` (the case itself now sits on `…0001`) |

### Shared changes wanted

- `shared/ui/chips/status-pill.component.ts`: an icon input, so "Queued" can use the mockup's clock glyph.
- `shared/ui/data-table`: stacked "label: value" row layout at 390.
- `shared` request state: keep page content (KPI, latest version) around an empty card.

## 43 Test generation

Paths are relative to `/Volumes/Project/evidgate-wt/s800-shots/`. `P/` = `prototype/43-`, `A/` = `app-after/generation-` (after), `B/` = `app/generation-` (before). `P/` and `B/` also have `-390`.

Verified on rendered after-shots: 65 states at 1440/900/768/390, vi in `app-after/` and en in `app-after-en/` (same file names). Case rows are also shot at 1280. The cancel dialog shot is viewport-only at 1440/900/768 (a full-page capture drops it; no cancel below 768). `generation-dialog-cancel-390.png` shows the page without the action, as intended. Sticky header or skip link drawn mid-page in full-page shots is a capture artifact.

Proof: `authoring-generation*` e2e green in the 134/134 run; generation, ai-settings, import-export unit specs 475/475. After the fix round: the three unit folders 475/475; `ai-settings`, `authoring-generation*`, `authoring-import-export` fixtures e2e 136 passed with one new history assertion corrected and rerun green; shots recaptured vi and en.

### Inventory

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Page icon tile | all | accent icon tile beside the title, the same tile as AI settings | fixed here | e2e "the title tile, the figure icons and the input card rules are drawn" | P/tab-input-1440.png | A/input-empty-1440.png, A/input-empty-390.png |
| Tile glyph `i-branch` | all | `sparkle`, the glyph of this screen's nav entry | deviation | the shell icon set has no branch glyph; `shell/nav/nav-registry.ts` `generation` | P/tab-input-1440.png | A/input-empty-1440.png |
| Title, description | all | same | match | | P/tab-input-1440.png | A/input-empty-1440.png |
| Header actions AI settings, Manual authoring | all | same two links | match | | P/tab-input-1440.png | A/input-empty-1440.png |
| Meta line: project, key | all | name, `slug / case_prefix`, settings version link | fixed here | ProjectDto | P/tab-input-1440.png | A/input-empty-1440.png |
| Meta line: period / "as of" date | all | absent | deviation | no contract serves a page "as of"; the month is on the balance cell | P/tab-input-1440.png | A/input-empty-1440.png |
| KPI strip: credit balance with ceiling and month | all | strip cell (usage:read), else figure of the last credit check | fixed here | getAiCredit; e2e "a usage reader sees the balance with its monthly ceiling" (session `listPermissions=authoring-usage-read`); separator stays with the figure when the line wraps at 390 | P/tab-input-1440.png | A/usage-read-1440.png, A/usage-read-390.png; fallback A/input-empty-1440.png |
| KPI strip edge | all | one card edge above and below (was doubled) | fixed here | e2e "the summary card draws one edge above and below its figures" | P/tab-input-1440.png | A/input-empty-1440.png |
| KPI strip: checklist estimate, test-case estimate, settings version | all | three cells; "Not estimated" before a check | fixed here | estimate + AI settings reads | P/tab-input-1440.png | A/estimate-ready-1440.png |
| KPI cell icons | all | one icon tile per figure: grid, queue, run, sliders; first accented | fixed here | local strip in `generation-summary.component.ts`; same e2e | P/tab-input-1440.png | A/input-empty-1440.png, A/input-empty-390.png |
| Rule under the Requirement and Attachment card headers | input | rule drawn on both | fixed here | same e2e | P/tab-input-1440.png | A/input-empty-1440.png |
| Rule under the other step card headers | estimate, progress, cases, blocked | rule drawn on role profile, estimate, progress, checklist picker and blocked cards | fixed here | `border-b border-border` on each `hlmCardHeader`; no own assertion, shots only | P/tab-estimate-1440.png | A/estimate-ready-1440.png, A/progress-running-1440.png, A/blocked-ai-off-1440.png, A/cases-picker-1440.png |
| Step tabs | <768 | a "Step" select instead of the tab strip | deviation | 13.4.1-T4 (commit 812a02aa2, on develop); narrow select for tabs as in `docs/design/web/authoring-editor.md` region 4 and `authoring-import-export.md` region 3. `authoring-generation.md` itself does not name it | P/tab-input-1440.png (`-390`) | A/input-empty-390.png |
| Stage navigation as white tiles | all | shared line tabs | deviation | 13.4.1 design Regions row 4; S742 review | P/tab-input-1440.png | A/input-empty-1440.png |
| Requirement card: title, help, textarea, count | input | same | match | | P/tab-input-1440.png | A/input-filled-1440.png |
| Feature node select | input | same | match | | P/tab-input-1440.png | A/input-filled-1440.png |
| Attachment as its own side card | input | right column card "Attachment" | fixed here | carried row S742 | P/tab-input-1440.png | A/attachment-ready-1440.png |
| "No attachment" + disabled Remove | input empty | same, Remove disabled and described by the line | fixed here | | P/tab-input-1440.png | A/input-empty-1440.png |
| Scan/sensitivity note | input | note in the card | fixed here | | P/tab-input-1440.png | A/input-empty-1440.png |
| Primary "Review credit estimate" | input | "Analyse requirement" | match | | P/tab-input-1440.png | A/input-filled-1440.png |
| Disabled action while empty | empty | enabled; submit shows error summary | deviation | UI36 | P/state-empty-1440.png | A/input-errors-1440.png |
| Read-only requirement text | reader / narrow | muted read-only field | fixed here | | P/state-403-1440.png | A/input-denied-1440.png |
| Organization consent line above the form | input | consent shown with the estimate (facts) | deviation | `opt_in` is served only by estimateAuthoringGeneration | P/tab-input-1440.png | A/estimate-ready-1440.png |
| Estimate card: heading, help, "not currency" line | estimate | same | fixed here | | P/tab-estimate-1440.png | A/estimate-ready-1440.png |
| Two tinted blocks: estimate, balance | estimate, confirm | two blocks, stacked when narrow | fixed here | | P/tab-estimate-1440.png | A/estimate-ready-1440.png |
| Back before primary | estimate | outline Back, then Generate, Manual authoring | fixed here | | P/tab-estimate-1440.png | A/estimate-ready-1440.png |
| Extra "Explicit confirmation is required" alert (not in mockup) | estimate | removed | fixed here | duplicated the card description | P/tab-estimate-1440.png | A/estimate-ready-1440.png |
| Confirm dialog: title, blocks, facts, Cancel/Generate | confirm | same | match | | P/dialog-gen-check-1440.png | A/dialog-confirm-1440.png |
| Confirm dialog for cases | confirm | same component | match | | P/dialog-gen-cases-1440.png | A/dialog-confirm-cases-1440.png |
| Blocked: alert + disabled Generate | AI off, no credit, cap | card, warning icon, facts, disabled generate with reason | fixed here | | P/state-opt-off-1440.png | A/blocked-ai-off-1440.png |
| Page-level state alert above tabs | blocked states | alert inside the stage card | deviation | state belongs to the step that asked (13.4.1 design states) | P/state-exhausted-1440.png | A/blocked-no-credit-1440.png |
| Credit meter | estimate | none | deviation | 13.4.1: no meter without a served cap for the action (S742 review) | P/state-balance-1440.png | A/blocked-cap-1440.png |
| Progress: step rows with state | progress | stacked tinted rows, icon + word | fixed here | 09.10.1 AC3 | P/tab-progress-1440.png | A/progress-running-1440.png |
| Progress: step count/labels | progress | 4 server stages | deviation | server `progress.stage` (S742 review) | P/tab-progress-1440.png | A/progress-running-1440.png |
| Cancel generation, full-width outline | progress | same | fixed here | | P/tab-progress-1440.png | A/progress-running-1440.png |
| Cancel dialog | progress | same | match | | P/dialog-cancel-gen-1440.png | A/dialog-cancel-1440.png |
| Empty progress text + way back | progress none | same | match | | P/tab-progress-1440.png | A/progress-none-1440.png |
| Outcome alert with icon | failed, refused, canceled | icon + sentence + codes | fixed here | | P/state-schema-1440.png | A/run-failed-schema-1440.png |
| Queued state opens pending-changes page | queued checklist op | stays on review; link to pending changes | deviation | design state 14 | P/dialog-queue-change-1440.png | A/review-queue-1440.png |
| Draft card: code/title, marks, priority, description | review | same; priority label aligned with its chip | fixed here | | P/tab-review-1440.png | A/review-ready-1440.png |
| Card subtitle "suggestion · model" and provenance line per card | review | one run record for the run | deviation | design state 14 | P/tab-review-1440.png | A/review-ready-1440.png |
| "Comment, merge, split or delete" button | review | one button per card with that label | fixed here | carried row S742 | P/tab-review-1440.png | A/review-ready-1440.png |
| "Review pending changes" per card | review | one link in the boundary alert | deviation | 09.10.1 AC7 one primary per view | P/tab-review-1440.png | A/review-ready-1440.png |
| Raw settings source `default` | run record | "Platform default template" / "Saved project settings" | fixed here | `AiSettingsSources`; fixtures corrected to `default_template` | P/tab-review-1440.png | A/review-ready-1440.png |
| Test-case generation card first | cases | picker card before the previews | fixed here | | P/tab-cases-1440.png | A/cases-drafts-1440.png |
| Dense case rows: code link, title, precondition, action -> expected | cases | one row per case: three columns from 1280, identity on its own line 768-1279, stacked below 768; no mark cut | fixed here | brief: dense table at 1280; e2e "dense case rows at 1280px/768px cut no mark" | P/tab-cases-1440.png | A/cases-drafts-1280.png, A/cases-drafts-900.png |
| "Reviewed and applied · av-13" | cases | picker of applied items | deviation | applied revision is not served (S742 review, contract) | P/tab-cases-1440.png | A/cases-picker-1440.png |
| Per-case progress, retry-case dialog, partial results | partial | absent | tracked | carried row "Generation shows no partial result (S742)": server settles a run whole | P/state-partial-1440.png, P/dialog-retry-case-1440.png | A/run-failed-error-1440.png |
| G1/phase badge, sparkle on primary | all | none in v3 primary; no badge | match | | P/tab-input-1440.png | A/input-empty-1440.png |
| Generation from requirements, rebuild, translate | - | not built | other feature | 13.4.3 / 13.6 (outside this screen) | - | - |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| "AI output stays unreviewed" banner (not in mockup) | all | kept; title only below 768 | 13.4.1 AC notice; description stays for screen readers | A/input-empty-390.png |
| Desktop-required notice (narrow) | <768 | shown | desktop-only writes | A/input-empty-390.png |
| File limits, chooser, replace/remove | input | in the card | design states 1-6, Regions row 5 | A/attachment-ready-1440.png |
| Role profile + run note block | estimate | above the card | 13.2.2 | A/estimate-ready-1440.png |
| Selection checkboxes + accept bar (not in mockup) | review, cases | shown | 13.4.1 accept | A/review-ready-1440.png |


### States

| State | How | Shot |
|---|---|---|
| loading (tree) | `getAuthoringTree=loading` | A/input-loading-1440.png |
| loading (run) | `run=…10ff&getAuthoringGeneration=loading` | A/run-loading-1440.png |
| empty | no input; progress-none; review-none; cases empty picker | A/input-empty-1440.png, A/progress-none-1440.png, A/review-none-1440.png, A/cases-empty-picker-1440.png |
| no result for filter | n/a: the screen has no filter | - |
| partial list | picker `data-incomplete`; partial generation results not built (tracked) | A/cases-picker-1440.png |
| unsaved changes | leave question while a file uploads | A/dialog-leave-1440.png |
| error with request id | `getAuthoringGeneration=unavailable` / `rate-limited` | A/run-503, run-429 |
| 403 | run read, accept, cancel, item list, generate permission | A/run-403-1440.png, A/review-403-1440.png, A/progress-cancel-403-1440.png, A/cases-403-1440.png, A/input-denied-1440.png |
| 404 | `getAuthoringGeneration=not-found` | A/run-404-1440.png |
| 409 on write | accept not-draft; idempotency conflict | A/review-409, create-idempotency |
| 412 on write | accept-conflict, Reload | A/review-412-1440.png |
| 429 | create refused (quota), run read rate-limited | A/create-refused, run-429 |
| AI off | `estimateAuthoringGeneration=opt-in-off` | A/blocked-ai-off-1440.png |
| no credit / cap | `credits-exhausted`, `cap-blocked` | A/blocked-no-credit, blocked-cap |
| queued / running / validating | `run=…1001 / 1002 / 100c` | A/progress-queued, -running, -validating |
| failed | `run=…1003 / 1012 / 100d` | A/run-failed-schema, -error, -timeout |
| refused | `run=…1004 / 1010 / 100f / 100e`; create refusals | A/run-refused-*, create-refused |
| canceled | `run=…1006` | A/run-canceled-1440.png |
| import row errors | n/a: import screen | - |
| dialog: confirm | | A/dialog-confirm, dialog-confirm-cases |
| dialog: cancel run | viewport shot | A/dialog-cancel-1440.png, -900, -768; focus return e2e "closing the cancel question returns focus to its button" |
| dialog: remove file | | A/dialog-remove |
| dialog: leave while uploading | | A/dialog-leave |
| dialog: queue change | n/a as a dialog: inline pending-changes panel (design state 14) | A/review-queue |
| dialog: retry case | n/a: partial results not built | - |
| dark | | A/*-dark-1440.png |

### Left out

- "As of" date, consent line before any credit check: no read serves them.
- Partial results, per-case progress, retry one case: tracked row "Generation shows no partial result (S742)".
- Applied checklist revision on the cases card: not served.
- Credit meter, five-stage progress strip, stage tiles, per-card provenance: deviations above.
- Requirements-based generation, rebuild, translate screens: not this task.
- Shared `Show full` height below 768: shared component (below).

### Carried row result

S742 rows (`docs/status-carried.md`).

| Point | Result | Proof or reason |
|---|---|---|
| Generation shows no partial result | left | server settles a run whole; owner decides |
| Rebuild and translate have no screen | left | not this task |
| Estimate cannot tell a spend cap from used-up credit | left | needs a contract signal |
| Draft test cases are cards, not the preview table | closed | e2e "dense case rows at 1280px cut no mark"; A/cases-drafts-1280.png |
| No project key | closed | A/input-empty-1440.png (shot) |
| Priority label styling | closed | A/review-ready-1440.png (shot) |
| Read-only requirement box styling | closed | A/input-denied-1440.png (shot) |
| Raw `default` settings source in the run record | closed | A/cases-drafts-1440.png (shot: template name) |
| One "Queue changes" button | closed | mockup 43 draws one button per card, "Comment, merge, split or delete", not four; the screen matches; A/review-ready-1440.png (shot) |
| Attachment inside the requirement card, scanning note missing | closed | e2e `authoring-generation-attachment` "attachment scanning"; A/attachment-scanning-1440.png |
| No `G1` phase badge | left | v3 has no phase badge |
| Meta line omits the period | left | no read serves "as of"; the month is on the credit cell |
| "Show full" is 32px below 768 | left | shared component |
| Two banners push the stage down at 390 | left | both required (AI notice, desktop-only writes); A/input-empty-390.png |
| No sparkle on Analyse | match | v3 primary buttons carry none |
| Heavy heading on the empty estimate tab | left | heading kept; A/estimate-none-1440.png |

### Replaced assertions

None. Three page specs gained an `AiCreditDataService` stub (new injection); no assertion changed.

### Shared changes wanted

- `shared/ui/values/copyable-identifier.component.ts`: "Show full" uses `size="sm"` (32px) below 768; wants the touch height. Used by: AI settings history and version card, authoring node details, editor record summary and timeline, generation run record, import history table and import panel, manual run header and other screens that use `app-copyable-identifier` (grep the selector).
- `shared/ui/dashboard/dashboard-kpi.component.ts`: optional per-metric icon (mockup KPI cells). Used by: project overview. Generation now draws its own strip.
- `ui/tabs` line variant: mockup 43 draws the active step as a tile. Used by every tabbed screen.

### UX search

Script: `S=/Users/mapmap/.omp/plugins/cache/plugins/ui-ux-pro-max-skill___ui-ux-pro-max___2.15.0/.claude/skills/ui-ux-pro-max/scripts/search.py`

| Command | Result | Applied or rejected |
|---|---|---|
| `python3 $S "card header spacing hierarchy" --stack angular -n 3` | content projection, CSS properties, HTTP interceptors | rejected: off topic; retried below |
| `python3 $S "host class binding template styling" --stack angular -n 2` | `:host` for host styles; template bindings over DOM writes | applied: the strip keeps its host class and uses bindings, no DOM writes |
| `python3 $S "visual hierarchy section heading" --domain ux -n 3` | sequential headings; heading balance; hover states | applied: heading levels unchanged, the header rule only separates heading from fields |
| `python3 $S "decorative icon aria hidden" --domain ux -n 2` | overflow hidden; names for icon-only buttons | applied: title and figure tiles are `aria-hidden`, their text names them; overflow row rejected (the card clips only its 1px grid edge) |

## 44 AI settings

Shot paths are under `/Volumes/Project/evidgate-wt/s800-shots/`. `P:` = `prototype/44-`, `B:` = `app/ai-settings-` (before), `A:` = `app-after/ai-settings-` (after, fixtures build, vi). `{w}` = 1440 and 390.

### Inventory (written before the first edit)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Shell: brand, nav, scope switchers, search, theme, account | all | shared shell | match | shared shell, not this screen | P:default-{w} | A:default-{w} |
| Breadcrumb | all | breadcrumb with Settings parent | match | 09.10.1 AC2 manifest | P:default-1440 | A:default-1440 |
| H1 "Project AI settings" | all | H1 "AI settings" | match | text only | P:default-{w} | A:default-{w} |
| Subtitle "Project guidance · consent is separate" | all | page description | match | text only | P:default-{w} | A:default-{w} |
| "As of <time>" | all | not shown | tracked | S664 "Mockup elements without behaviour, onboarding, catalog and authoring": no as-of instant is served | P:default-1440 | A:default-1440 |
| Scope line: project, key, id | all | project name and case prefix | match | data differs only | P:default-1440 | A:default-1440 |
| "Back to project settings" link | all | breadcrumb "Settings" link | deviation | 09.10.1 AC2 (breadcrumb parent is the back path) | P:default-1440 | A:default-1440 |
| Tabs Settings / Version history | all | same tabs | match | UI shared tabs | P:default-{w} | A:default-{w} |
| "Read-only on a narrow screen" note | 390 | desktop-required notice | match | shared `app-desktop-required-notice` | P:default-390 | A:default-390 |
| Same three field cards, read-only, on a phone | 390 | "Read-only settings draft" heading, then one card per group (context, guidance, priority) with a header rule; fields stay a `dl`; output languages read as localized names, not codes | fixed here | writes are desktop-only, 13.4.1-T5.1; e2e "theme, keyboard, template Cancel and narrow read-only" | P:default-390 | A:default-390 |
| "Save a version" card on a phone, Save disabled | 390 | no card and no empty heading | deviation | saving is desktop only (`docs/design/web/authoring-ai-settings.md` 360px, UI24); same e2e. The empty heading was fixed here | P:default-390 | A:default-390 |
| "Draft templates" card on a phone, button disabled | 390 | "Built-in templates" card, one natively disabled button per template, reason "Replacing the draft needs a wider screen." tied by `aria-describedby` | fixed here | same e2e; the design doc bans the action on a phone, not the card | P:default-390 | A:default-390 |
| "Save new version" disabled until there is a change and a reason | default | enabled; an unchanged save answers "No changes" | deviation | same design doc: reason optional, 200 canonical no-op; UI36 validates at submit | P:default-1440 | A:default-1440 |
| Card "Project context" + visible description | default | heading + hint button | deviation | `docs/engineering/ui-rules.md` "Use `app-field-hint` ... for optional instructions" | P:default-1440 | A:default-1440 |
| Description textarea + counter | default | textarea + counter `n / 1000` | match | contract limit shown | P:default-{w} | A:default-{w} |
| Environment URL single-line input | default, long | resizable one-row textarea | fixed here | `<input>` | P:long-1440 | B/A:long-1440 |
| Output languages checkboxes | default | checkboxes | match | | P:default-1440 | A:default-1440 |
| "Independent of interface language." | default | missing | fixed here | visible scope caption, linked to the fieldset | P:default-1440 | B/A:default-1440 |
| Card "Generation guidance" + visible description | default | heading + hint button | deviation | ui-rules `app-field-hint` | P:default-1440 | A:default-1440 |
| Four guidance textareas, 2 columns, counters | default | same | match | | P:default-{w} | A:default-{w} |
| Card "Priority criteria" + description | default | heading only | fixed here | hint button (ui-rules `app-field-hint`), linked to the four fields | P:default-1440 | B/A:default-1440 |
| Four severity textareas, 2 columns | default | same, with limits | match | contract has a 250 limit per criterion | P:default-1440 | A:default-1440 |
| Card "Save a version", single-line reason | default | resizable one-row textarea | fixed here | `<input>` | P:default-1440 | B/A:default-1440 |
| Footer rule, Save button at the end | default | button at the start | fixed here | `justify-end` | P:default-1440 | B/A:default-1440 |
| Aside 1.8fr/.85fr, stacks at <=1050 | all | same grid | match | | P:default-1440 | A:default-1440 |
| "Version in use": label/value rows (current, author, saved at) | default | "Current version: n" sentence, stacked caption/value | fixed here | fact rows with rules | P:default-1440 | B/A:default-1440 |
| Author shown as a person's name | default | membership id, copyable | tracked | ai-settings contract serves `author_membership_id` only; no name route for this reader. Receiver 13.2.1 owner | P:default-1440 | A:default-1440 |
| Provenance note under the facts | default | missing | fixed here | `GenerationCacheKey.AiSettingsContentHash`, `ai_settings_use` | P:default-1440 | B/A:default-1440 |
| "Organization AI consent" card | default | same card | match | | P:default-{w} | A:default-{w} |
| Consent badge (On/Off) value | default, on, unknown | "AI consent unavailable" | tracked | "AI settings consent and version restore unavailable (S441, #910)", receiver 13.2.1 owner then 13.4.1-T5.1. `listHealingOptIns` needs `healing:triage` and would mean re-deriving the server's `opt_in` rule in the client | P:default-1440, P:on-1440, P:unknown-1440 | A:default-1440 |
| Consent badge presentation | default | plain heading | fixed here | badge with icon + text; vi label shortened to "Chưa rõ chấp thuận AI" so the 24ch pill does not clip | P:default-1440 | B/A:default-1440 |
| "Read-only here ... never enables consent" | default | same statement | match | text only | P:default-1440 | A:default-1440 |
| "Inspect organization settings" link | default | missing | tracked | no organization screen shows AI consent, so the link would not show what it promises; same S441 row | P:default-1440 | A:default-1440 |
| "Draft templates" card | default | "Built-in templates" card | match | | P:default-1440 | A:default-1440 |
| "Preview the four affected fields before replacing" | default | missing | fixed here | helper text (the served template replaces the whole document) | P:default-1440 | B/A:default-1440 |
| One "Preview template" button + language select in the dialog | default | one button per served template | deviation | 13.2.1 `ai-settings/templates` lists code/locale/version; 13.4.1-T5.1 | P:dialog-template-1440 | A:default-1440 |
| Template dialog: title, header Close | dialog | no header Close | fixed here | default close button of the dialog primitive | P:dialog-template-1440 | B/A:dialog-template-1440 |
| Template dialog: the four replaced fields as facts | dialog | before/after of every field | deviation | template `settings` is a full `AiSettingsDocument`; 13.4.1-T5.1 preview | P:dialog-template-1440 | A:dialog-template-1440 |
| Template dialog: "unsaved edits will be replaced" | dialog | missing | fixed here | shown when the draft is dirty | P:dialog-template-1440 | A:dialog-template-dirty-1440 |
| Template dialog: Cancel + Replace draft fields | dialog | Cancel + Replace draft | match | | P:dialog-template-1440 | A:dialog-template-1440 |
| History card: title + "Read-only snapshots..." | history | title + order subtitle | match | text only | P:history-1440 | A:history-1440 |
| History tab has no aside | history | aside repeated under the table | fixed here | aside hidden on the history tab | P:history-{w} | B/A:history-{w} |
| "ais-2 was in force on 21 Oct..." narrative | history | missing | tracked | S664 row; no route states which version was in force on a date | P:history-1440 | A:history-1440 |
| Table columns Version, Recorded at, Author, Actions | history | Version, Reason, Author, Saved at, Comparison, Inspection | fixed here | order now Version, Reason, Saved at, Author | P:history-1440 | B/A:history-1440 |
| Author cell is short | history | full id with "Show full" / "Copy" text buttons | fixed here | compact copyable identifier | P:history-1440 | B/A:history-1440 |
| Table caption | history | visible caption | match | UI25 | P:history-1440 | A:history-1440 |
| Row "View" button | history | row icon action with name "View version n" | deviation | PR #1380 row icon actions | P:history-1440 | A:history-1440 |
| "2 versions · Newest first" | history | shared pager | deviation | UI26 shared pager | P:history-1440 | A:history-1440 |
| Always-visible "Writing style ais-2 -> ais-3" diff | history | diff after choosing two versions | deviation | 13.4.1-T5.1: compare reads both snapshots | P:history-1440 | A:compare-1440 |
| Version dialog: title, id chip, Close x2, facts | dialog-view | title, "Version n" subject, field grid, provenance, snapshot, Close | deviation | PR #1360 field grid; dialog subject slot | P:dialog-view-{w} | A:dialog-view-{w} |
| "No AI settings yet" notice | empty | only a sentence in the aside card | fixed here | notice above the tabs for `version_no` 0 | P:empty-{w} | B/A:empty-{w} |
| Loading panel | loading | shared request state | match | UI42 | P:loading-{w} | A:loading-{w} |
| "Page could not be loaded" + Retry | error | shared request state with request id | match | UI42 | P:error-{w} | A:unavailable-{w} |
| 403 panel | 403 | shared forbidden pattern | match | UI42 | P:403-{w} | A:forbidden-{w} |
| 404 panel | 404 | shared not-found pattern | match | UI42 (unit/e2e only; no fixture variant) | P:404-{w} | stated gap |
| 401 session expired panel | 401 | app-level sign-in redirect | other feature | shell auth (02.3) | P:401-1440 | n/a |
| 429 panel | 429 | shared rate-limited state + retry-after | match | UI42; no fixture variant answers 429 (unit spec covers it); 503 with Retry-After shows the same hold | P:429-1440 | stated gap; A:save-unavailable-1440 |
| "Unsaved draft" notice | dirty | plain sentence | fixed here | icon + text notice beside Save | P:dirty-1440 | B/A:dirty-1440 |
| "Read-only version" (no write grant) | readonly | read-only fields + reason beside disabled Save | match | UI36 | P:readonly-1440 | A:readonly-1440 |
| "Saving new version" | saving | status line text | fixed here | icon + text; button disabled, form `aria-busy` | P:saving-1440 | A:saving-1440 |
| "Saved" notice | saved | status line text | fixed here | icon + text | P:saved-1440 | B/A:saved-1440 |
| "Save failed, draft retained" | save-error | plain sentence + request state | fixed here | icon + text notice | P:save-error-1440 | B/A:save-unavailable-1440 |
| Conflict 412 notice with Reload button | conflict | dialog only; after "keep editing" no way back without saving again | fixed here | "Review conflict" action reopens the dialog | P:conflict-1440 | B/A:conflict-dismissed-1440 |
| "Reload saved guidance?" dialog | conflict | shared conflict dialog (local vs server per field) | deviation | UI42 shared conflict pattern | P:dialog-reload-1440 | A:conflict-1440 |
| "Character limit exceeded" | invalid | field error + summary | match | UI36 | P:invalid-1440 | A:invalid-1440 |
| "Illustrative project data" footer, review controls | all | none | deviation | prototype chrome, not product | P:default-1440 | n/a |
| Template buttons with no write grant | readonly | disabled with no reason beside | fixed here | reason "Replacing the draft requires project:write." | P:readonly-1440 | A:readonly-1440 |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| No icon beside the title | all | accent icon tile beside H1 | the same header tile as the other authoring screens (authoring, reports, requirements) | A:default-1440 |
| (none) | all | "Role profiles" button | 13.2.2-T6, PR #1552 | A:default-1440 |
| (none) | all | counts: languages, templates, versions on page | #1337 re-skin, `data-guidance-counts` | A:default-1440 |
| (none) | history | Reason and Comparison columns | 13.4.1-T5.1 compare; UI density | A:history-1440 |
| (none) | history | reason filter | UI "filter this page" | A:history-1440 |


### States
Shots are `A:` (after) unless said. Rendered from a fixtures build.

| State | Shot / evidence |
|---|---|
| loading | A:loading-{w} (shows the request-state "Loading") |
| empty (version 0) | A:empty-{w}; unit `ai-settings.states.spec.ts` |
| empty history | A:empty-history-1440 |
| no filter result | unit `ai-settings.page.spec.ts` "distinguishes an empty version history from a filter with no matches"; no shot |
| partial list (cursor page) | unit `ai-settings.page.spec.ts` paging specs; shared pager; no shot |
| unsaved changes | A:dirty-1440; e2e status test |
| saving / saved | A:saving-1440, A:saved-1440 |
| error with request id | A:unavailable-{w} |
| 403 | A:forbidden-{w} |
| 404 | stated gap: no fixture variant for the head read (shared not-found pattern) |
| 409 | stated gap: the save operation answers 412, not 409 |
| 412 on write | A:conflict-1440, A:conflict-dismissed-1440; e2e |
| 422 | A:validation-1440; e2e |
| 429 | stated gap for a shot (no fixture variant); unit spec `rate_limited` |
| 503 on write with Retry-After | A:save-unavailable-1440; e2e |
| AI off / no credit / generation states | N/A: the ai-settings contract serves no consent or credit; generation screen owns them |
| import row errors | N/A: not this screen |
| dialog: template | A:dialog-template-1440, A:dialog-template-dirty-1440 |
| dialog: version view | A:dialog-view-{w} |
| dialog: conflict | A:conflict-1440 |
| long strings | A:long-1440, A:long-390; e2e sideways-scroll test |
| read-only grant | A:readonly-{w} |

### Carried row result

| Row | Result | Proof or reason |
|---|---|---|
| Header description squeezed beside the project facts at 390 (found in this pass) | closed | e2e "the header description owns the row at 390"; A:default-390 |
| S441 consent and version restore unavailable | left | ai-settings contract has no consent field and no restore route |
| 09.10.1 "one consent snapshot" (noted on the S441 row) | left | same missing contract field |
| S441 eager resources and per-keystroke counting | left | performance follow-up, not a fidelity item |
| S664 elements without behaviour on screen 44 ("as of") | left | no contract serves it |

### Proof (e2e `apps/web/e2e/shell/ai-settings.spec.ts`, green en+vi)
- No sideways document scroll at 1440/900/768/390, both tabs, long values.
- Consent, unsaved, saved and refused states carry an icon and words.
- Focus returns to the opener after the template dialog (Escape, Cancel, Close, Replace) and the version dialog; after the conflict dialog it goes to "Review conflict" (Save is disabled while saving, so there is no opener).
- Disabled Save and template buttons have a reason beside them.
- One-fixture consent test: `ai-settings.states.spec.ts` renders generation facts from `authoring-generation-opt-in-off-estimate` (shows Off) and asserts AI settings claims no contrary state.

### Left out
- "As of" time, "in force on" narrative (S664); consent On/Off value and organization-settings link (S441, #910); author display name (13.2.1).

### Replaced assertions
- None removed or weakened. No geometry assertion changed. The narrow e2e gained the group-card count and the absent save group.

### Shared changes wanted
- `ai-settings` read needs a consent field so this screen and generation show the same answer.
- A route resolving `author_membership_id` to a name for this reader.
- `app-status-pill` clips labels over 24ch with no way to wrap.
- `app-conflict-dialog` has no restore-focus target input; this page sets focus itself.

### UX search

Script: `S=/Users/mapmap/.omp/plugins/cache/plugins/ui-ux-pro-max-skill___ui-ux-pro-max___2.15.0/.claude/skills/ui-ux-pro-max/scripts/search.py`

| Command | Result | Applied or rejected |
|---|---|---|
| `python3 $S "host class binding template styling" --stack angular -n 2` | `:host` for host styles; template bindings over DOM writes | applied: template only, no DOM writes |
| `python3 $S "empty section heading read only" --domain ux -n 3` | no blank empty screens; colour only; line length | applied: the save group with nothing to read is not drawn |
| `python3 $S "disabled submit button explanation" --domain ux -n 3` | back button; make disabled states clear; submit feedback | applied: Save stays enabled and reports its outcome (UI36); disabled-state row already met for the read-only grant; back button rejected (not this finding) |
| `python3 $S "visual hierarchy section heading" --domain ux -n 3` | sequential headings; heading balance; hover states | applied: h2 for the draft, h3 per card; hover row rejected (nothing interactive) |

## 45 Import and export

Shots are relative to `/Volumes/Project/evidgate-wt/s800-shots/`. Prototype `prototype/45-*`, before `app/import-export-*`, after `A:` = `app-after/import-export-` (vi; en under `app-after-en/`), fixtures build, verified rendered. Sticky header drawn mid-page in full-page shots is a capture artifact.
Design = `docs/design/web/authoring-import-export.md`. Carried = `docs/status-carried.md` row "S664".

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Page title + description, full width | all, 390 | `app-page-header`; title no longer squeezed by buttons | fixed here | carried row "Import and export header unreadable at 390 px (S723)"; e2e "header stays readable at 390" | prototype/45-default-390.png | A:default-390.png |
| No icon tile beside title | all | folder tile removed | fixed here | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| Project facts on the header right (name, prefix) | all | facts in header action slot | fixed here | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| "As of" time beside facts | all | absent | tracked | S664; no route serves it; receiver: task adding the read | prototype/45-default-1440.png | A:default-1440.png |
| Tabs Import / Export | all | line tabs | match | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| "Back to feature tree" link on the tab row | all | link style on the tab row (also "View requirements") | fixed here | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| Source file card header with project badge | all | badge `name · prefix` | fixed here | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| "Local file" label + outline "Choose file" inside the card | all, desktop | moved from header into card | fixed here | UI31 | prototype/45-default-1440.png | A:default-1440.png |
| Filename note ("File received") | picked | one muted row: name + format | fixed here | UI32 | prototype/45-valid-1440.png | A:picked-1440.png |
| "No file selected yet" notice | no file | inline feedback | match | Design:74 | prototype/45-no-file-1440.png | A:default-1440.png |
| Preview rows card with empty text before a file | no file | absent until a file is picked | deviation | Design:74 | prototype/45-no-file-1440.png | A:default-1440.png |
| Preview table: 7 merged columns | previewed | 13 contract columns + identity + status; long identity text is clipped in its column and the table scrolls in its card | deviation | Design:150 (B7); shared data table | prototype/45-valid-1440.png | A:previewed-1440.png |
| Preview pager inset from card edge | previewed | pager padded | fixed here | UI26 | prototype/45-valid-1440.png | A:previewed-1440.png |
| Validated scope card on the right, Import disabled with reason | picked | shown from file pick, disabled + reason | fixed here | brief (disabled with reason) | prototype/45-valid-1440.png | A:picked-1440.png |
| Validated scope card before any file | no file | absent | deviation | Design:74 | prototype/45-no-file-1440.png | A:default-1440.png |
| Version reason textarea | all | absent | deviation | Design:146 (B3); no request member | prototype/45-valid-1440.png | A:previewed-1440.png |
| "Import new version" confirm dialog | previewed | explicit "Confirm import" button in the scope card; no second dialog | deviation | Design:64 (the only dialog is download) | prototype/45-dialog-confirm-import-1440.png | A:previewed-1440.png |
| Outcome totals | previewed | create/update/restore/unchanged | match | Design:83 | prototype/45-valid-1440.png | A:previewed-1440.png |
| Mixed valid / invalid totals | row errors | reported problems only, no totals | deviation | Design:153 (B10) | prototype/45-mixed-1440.png | A:row-errors-1440.png |
| Row-error summary + cell errors | row errors | summary + per-cell text; long codes wrap inside narrow cells | match | Design:78; shared data table | prototype/45-validation-1440.png | A:row-errors-1440.png |
| Version history in the right column | picked | moved from full width under scope card | fixed here | UI31 | prototype/45-valid-1440.png | A:picked-1440.png |
| History before a file is picked | no file | absent | deviation | Design:74 | prototype/45-no-file-1440.png | A:default-1440.png |
| History columns Version / Recorded at / Author / View | picked | same plus Entity; source, change, reason moved to the dialog | fixed here | UI31 | prototype/45-valid-1440.png | A:previewed-1440.png |
| History as a 4-column table | picked | stacked records in the narrow right column | tracked (carried row "Shared components limit four authoring mockup details (S800)") | shared `app-data-table` narrow layout | prototype/45-valid-1440.png | A:previewed-1440.png |
| Order within a history entry: version first, action last | stacked records | Version, Entity, Created at, Author, Actions (was Entity first, action before the version) | fixed here | column priorities; e2e "a stacked history record leads with its version and keeps identifiers compact" | prototype/45-valid-1440.png | A:previewed-1440.png, A:previewed-390.png |
| Short identifiers in history | stacked records | compact identifier with expand and copy icons, as AI settings history | fixed here | same e2e | prototype/45-valid-1440.png | A:previewed-1440.png, A:previewed-390.png |
| "Authoring versions" named once | picked | card title only; the table caption reads "Read-only version history" | fixed here | `import-export.page.spec.ts` caption assertion | prototype/45-valid-1440.png | A:previewed-1440.png |
| Version number shown whole | picked, dialog | chip reads `r<n>`; its repeated label clipped the number | fixed here | e2e "a history entry shows its whole version number at 1440px/390px" | prototype/45-valid-1440.png | A:picked-1440.png, A:version-dialog-390.png |
| Version details dialog | dialog | lg record dialog, focus returns to opener | match | unit "views a loaded version in one labelled dialog" | prototype/45-dialog-view-version-1440.png | A:version-dialog-1440.png |
| Success notice + history row | success | success feedback with icon + batch id | match | e2e "stated with an icon and words" | prototype/45-success-1440.png | A:success-1440.png |
| Export scope: Format then Scope | export | same order | fixed here | UI32 | prototype/45-export-default-1440.png | A:export-1440.png |
| Scope select shows a name | export | showed raw `project`, now "Whole project" | fixed here | unit "names the chosen scope" | prototype/45-export-default-1440.png | A:export-1440.png |
| Facts: project / prefix, exact scope | export | fact rows under the selects | fixed here | UI32 | prototype/45-export-default-1440.png | A:export-1440.png |
| Source version fact | export | absent | deviation | Design:148 (B5) | prototype/45-export-default-1440.png | A:export-1440.png |
| "Change selection in feature tree" + selected/filtered scope | export | two disabled buttons with reason | tracked | S664 selection/filter export; OI-13-502 (Design:143) | prototype/45-export-default-1440.png | A:export-1440.png |
| Field preview "Supplied example" column, JSON details | export | field name + meaning | tracked | S664 sample JSON | prototype/45-export-default-1440.png | A:export-1440.png |
| Manifest download aside | export | summary card + "Download export" | tracked | S664 manifest-only download | prototype/45-export-default-1440.png | A:export-1440.png |
| Confirm export is a compact dialog at 390 | dialog, 390 | compact confirm (`size` removed) | fixed here | carried row "Other confirm-like dialogs stay full-screen below 600px (S689)", export part; #1431 | prototype/45-dialog-confirm-export-390.png | A:export-confirm-390.png |
| (mockup draws it full-screen at 390) | dialog, 390 | compact | deviation | S689 / #1431 | prototype/45-dialog-confirm-export-390.png | A:export-confirm-390.png |
| Dialog facts: format / prefix | dialog | prefix row added | fixed here | AC12 | prototype/45-dialog-confirm-export-1440.png | A:export-confirm-1440.png |

Live elements the mockup does not draw, kept:

| Live element | State | Live app | Reference | App shot |
|---|---|---|---|---|
| Format select | all | select beside Choose file | 13.4.1-T5.3 (format choice) | A:default-1440.png |
| Preview button | picked | "Preview without importing" | AC12 (dry run before confirm) | A:picked-1440.png |
| Entity column | picked | kept: version numbers are per entity | Design:40 | A:picked-1440.png |
| Include nodes/items/cases | export | checkboxes | `include` query of `exportAuthoring` | A:export-1440.png |


### States

| State | Answer |
|---|---|
| loading | nothing on this screen loads before a file is picked: `loading` shows the resting page; preview busy `preview-busy` |
| empty | no file: `default`; no history: `history-empty` (new fixture `authoring-import-history-empty`); empty export scope: `export-node-empty` |
| no result for filter | n/a: no filter on this screen |
| partial list | history and preview pagers (`previewed`); >100 refusal details stated as unverified (Design:78) |
| unsaved changes | n/a: nothing is edited; a picked file is not a draft |
| error with request id | `unavailable`, `history-error` |
| 403 | `forbidden`, `export-forbidden`; read-only `read-only`; no read `no-read` |
| 404 | n/a here: foreign project is the scope guard's page |
| 409 / 412 on write | 409 `conflict`; 412 n/a (no `If-Match` on import) |
| 429 | `rate-limited`, `export-rate-limited` |
| AI off / no credit / generation states | n/a: no AI call on this screen |
| import with row errors | `row-errors`, `duplicate`, `header-refused` |
| dialogs | `version-dialog`, `export-confirm`; focus return asserted (unit, e2e) |

Note: the `export-downloaded` shot shows `export_response_invalid`: the capture takes the default CSV format while the fixture answers JSON. Fixture limit; the e2e downloads JSON and XLSX successfully.

### Carried row result

| Row | Result | Proof or reason |
|---|---|---|
| S723 header unreadable at 390 | closed | e2e "the header stays readable at 390 and nothing scrolls sideways (en/vi)"; A:default-390.png |
| S689 export confirm full-screen below 600 (export part) | closed | e2e "the export confirmation stays a compact dialog below 600px and returns focus"; A:export-confirm-390.png |
| S689 the three Members dialogs | left | not this screen |
| S664 elements without behaviour on screen 45 (version reason, selection/filter export, sample JSON, manifest-only download) | left | no contract serves them |

### Left out

- "As of" time, source version, sample values, JSON details, manifest-only download, selection/filter export, version reason: no contract serves them (rows above).
- Members dialogs: not touched.

### Replaced assertions

- `import-export.page.spec.ts`: `header [data-choose-import-file]` -> `[aria-labelledby="import-intake-title"] [data-choose-import-file]` (button moved into the source card).
- `import-export.page.spec.ts`: history text `toContain('import')` -> `toContain('feature_node')` (constant source column moved to the details dialog).
- `import-export.page.spec.ts`: history caption `IMPEX_COPY.history` -> `IMPEX_COPY.historyCaption` (the caption no longer repeats the card title).

### Shared changes wanted

- `app-data-table`: preview identity text is clipped with no way to read it in place, and long row-error codes break mid-word in narrow cells.
- `app-revision-chip`: a long field label clips the revision number; this screen now passes an empty label.

### UX search

Script: `S=/Users/mapmap/.omp/plugins/cache/plugins/ui-ux-pro-max-skill___ui-ux-pro-max___2.15.0/.claude/skills/ui-ux-pro-max/scripts/search.py`

| Command | Result | Applied or rejected |
|---|---|---|
| `python3 $S "host class binding template styling" --stack angular -n 2` | `:host` for host styles; template bindings over DOM writes | applied: inputs bound in the template, no DOM writes |
| `python3 $S "table responsive mobile stacked" --domain ux -n 3` | card layout or scroll on mobile; mobile first; viewport meta | applied: stacked records lead with the version; other two rows already met by the shell |
| `python3 $S "truncate long identifier copy" --domain ux -n 3` | ellipsis with expand; line length; wrap long tokens | applied: compact identifier with expand and copy; line length rejected (not this finding) |
| `python3 $S "table caption heading duplicate" --domain ux -n 3` | table handling; heading hierarchy; heading clarity | applied: caption names the table, card heading names the section |

## UX pass (ui-ux-pro-max, priorities 1-9, review of the six screens at `49d871ab2`)

The per-screen search commands and the applied or rejected rows are in each section's "UX search".

| Priority category | Checked on | Result | Finding and outcome |
|---|---|---|---|
| 1 Accessibility | Keyboard Tab on the six screens at 1440; four dialogs (apply, change view, template, node details) | Sampled stops show a focus ring, none covered; dialogs take focus, close on Escape and return it. Contrast and axe: `authoring-fit.spec.ts` | none |
| 2 Touch and interaction | Six screens at 390 with touch | Tree filter buttons were 36px; no other control under 44px in default states | fixed (44px below 768 and on touch) |
| 3 Performance | Not measured | Not checked | none |
| 4 Style and icons | Main states against mockups 40-45 | Generation KPI icons, header icon tile and card header rules were missing | fixed |
| 5 Layout and responsive | Main states at 1440 and 390 | Editor summary stacked at 390; import history record order | fixed |
| 6 Typography and colour | Light/dark, vi/en captures of the main states | Shared title roles and tokens; empty read-only AI settings group | fixed |
| 7 Animation | Captures ran with reduced motion only | Not checked | none |
| 8 Forms and feedback | Pending empty and error, AI settings reader, generation attachment | Unavailable controls point to a reason | none |
| 9 Navigation | Breadcrumbs, back links, dialogs, generation stages | Consistent; tab deep links not checked | narrow "Step" select recorded in section 43 |
