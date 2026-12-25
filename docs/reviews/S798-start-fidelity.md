# Onboarding, overview and catalog screens: fidelity against mockups 23-26 (09.10.1-T10)

Design: `docs/design/web-ui-v3/{23-onboarding-wizard,24-project-connection,25-test-catalog,26-mapping-resolution}.html`;
later owner decisions (#1414-#1419, #1579, #1582, #1589, #1603) win where they differ.
App screens: `apps/web/src/app/features/{onboarding,project,catalog}/`.

Screenshots are **local and not committed**, under `/Volumes/Project/evidgate-wt/s798-shots/`: `prototype/`
(mockups), `app/` (before, develop `55c174c65`), `app-after/` (after). Rendered with the fixtures build.

Classes: **match**; **fixed here**; **other feature** (open task id); **deviation** (decision id, PR, or the
contract or spec line that sets the limit); **tracked** (`T:S664` = the carried row "Mockup elements without behaviour, onboarding, catalog and authoring (S664)";
`T:S772` = "Mapping screen lacks prototype facts the contract does not serve (09.2.1-T8, S772)");
**added** (not in the mockup). No row is left "fixable now".

The `mapping` navigation entry (screen 26) now opens `catalog/mappings`; the old `mapping` address redirects
there with query and fragment, behind the same phase and permission guards. Defect D6 below is inside the carried
row "Shared run and retry components show three defects at 390 px or in dialogs (seen S772)".

## Screen 23: onboarding wizard

The mockup draws the G2 track as steps 4 to 8. App steps: 1 = mockup step4, 2 = step5, 3 = step6, 4 = step7, 5 = step8.

Evidence limits: rows marked `code-read` were not rendered. Classes citing "#1414-#1419" rely on the brief's list of later decisions; the individual PR texts were not re-read.

### Shell (all steps)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Heading "Project onboarding" + "project · mode" line | all | "Set up your project" + resume sentence; project name in the context line | deviation | #1414-#1419 copy | P:default | A:step1-created |
| Setup path switcher G1/G2 | all | absent | tracked | row "Mockup elements without behaviour, onboarding, catalog and authoring (S664)" | P:default | A:step1-created |
| Numbered step list with Saved / Resume here | all | top step navigator with Complete / Upcoming / Next required + Viewing | deviation | UI62 | P:default | A:step1-created |
| Side "Saved resources" panel | all | single ledger below the step, full width | deviation | UI62 | P:default | A:step1-created |
| Ledger table Resource / Reference / View | saved | "Created resources" table Resource / Confirmed value / Actions | match | | P:default | A:step1-created |
| Back / Next | all | Back / Next, disabled with reason; Skip for now on unfinished steps 3 and 4 | match | #1414-#1419; "Skip for now" is added | P:step4 | A:step1-empty |
| "Project overview" button | all | absent before; now a link below the ledger while setup is unfinished (`onboarding-project-overview`) | fixed here | unit `onboarding-shell.links.spec.ts` | P:step4 | N:step1-created |
| Resume keeps the step | reload | before: a reload jumped to the derived step; now `?step=N` when the viewed step differs | fixed here | brief AC5; `shell/step-address.ts`; e2e `onboarding-fit.spec.ts` (5 steps, en + vi) | P:default | e2e assertion; a screenshot cannot show a reload |
| Design review controls, fixture footnotes | all | absent | deviation | UI31 (no production mockup-review controls) | P:loading | - |

### Step 1, Create project (mockup step4)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Name / key form | empty | name + slug form with field hints | match | `POST /v1/orgs/{o}/projects` | P:empty | A:step1-empty |
| Duplicate / refused create | error | refusal on the form | match | e2e `a11y-keyboard-onboarding.spec.ts` | P:error | A:step1-name-taken |
| No permission to create | denied | submit disabled with reason | match | | P:permission | A:step1-no-create-grant |
| "The existing project can also collect CI evidence" + "Project created" | saved | "Project created" | match | | P:step4 | A:step1-created |
| Organization, Project name · key, Project ID | saved | before: name only; now Organisation, Project name · slug, Project ID | fixed here | `shell/created-project-facts.component.ts` | P:step4 | N:step1-created |
| Output language, Description, Audit request | saved | absent | tracked | row S664 "fixture-only ... sample details (23)"; not in the project read used here (code-read) | P:step4 | A:step1-created |

### Step 2, Connect repository and CI (mockup step5)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Choose a connection method, GitHub OIDC recommended" | default | "Where does your work come from?" (Jira, Linear, documents) + optional CI ingest token | deviation | #1414-#1419 | P:step5 | A:step2-project |
| Connection credentials table (CI binding + token) | saved | token credential table only | tracked | T:S664 (CI OIDC binding) | P:step5 | A:step2-token-used |
| Connection health table | saved | connection health panel | match | | P:step5 | A:step2-token-used |
| `export` / `evidgate ingest` commands | saved | CLI quickstart with placeholders, no credentials | match | #1414-#1419; e2e `onboarding-connection-health.spec.ts` | P:step5 | A:step2-project |
| Token view dialog (prefix, expiry, rotation state) | dialog | token dialog with prefix and metadata | match | e2e `onboarding-connect-ci.spec.ts` | P:dialog-view-token | A:step2-token-dialog |
| Binding / health view dialogs | dialog | no CI binding exists to view | tracked | T:S664 (CI binding and health dialogs) | P:dialog-view-binding, P:dialog-view-health | - |
| Show once on issue | issue | one-time reveal, Copy, Dismiss | match | e2e `onboarding-connect-ci.spec.ts` | P:dialog-view-token | A:step2-reveal |
| "Credential expired" | invalid | credential health marks unusable | match | | P:invalid | A:step2-unusable |
| "Connection callback failed" + request id | callback | no CI callback flow | tracked | T:S664 (connection-callback failure) | P:callback | - |
| (not drawn) rotate confirm, rotate conflict 409, rate limit 429 | write | confirm dialog, conflict and wait refusals | added | contract refusals of `rotateIngestToken` | - | A:step2-rotate-confirm, A:step2-rotate-conflict, A:step2-rotate-429 |
| (not drawn) no write grant / tokens forbidden / name invalid / closed section | states | reason text, retry, field error | added | | - | A:step2-no-write-grant, A:step2-tokens-forbidden, A:step2-name-invalid, A:step2-closed |

### Step 3, Sample run (mockup step6)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Run sample suite" (no run control drawn in the body) | waiting | commands only, no run button; watches the oldest run not canceled | match | #1579 (D-S772-Q1..Q3) | P:step6 | A:step3-waiting |
| Created / Queued / Running / Collecting notices | progress | sample status card with server state and a run state timeline | match | e2e `onboarding-sample-run.spec.ts` | P:created, P:queued, P:running, P:collecting | N:step3-created, N:step3-queued, N:step3-running, N:step3-collecting |
| "Sample run canceled ... Review sample run" | canceled | canceled notice; "open runs" link only when the Runs entry is open (hidden in this G1 build) | match | e2e `onboarding-sample-run-canceled.spec.ts`; `sample-run.component.html:64` | P:cancelled | N:step3-canceled |
| Attempt / result table, completeness, outcome | finished | attempts table with raw and normalised status, run state timeline | match | #1589, #1603 | P:step6 | N:step3-complete |
| Stored run decision | finished | "Latest live decision" shows the server answer only ("Not evaluated" in this fixture); nothing is computed in the client | match | plan 09.2.1 AC6 / FR-09-1; e2e `onboarding-a11y.spec.ts` | P:step6 | N:step3-complete |
| (not drawn) a check refused with 429 | 429 poll | before: generic "could not be checked"; now also "429 · Rate limited" and the served wait (or that none was named); "Check now" is described by it while the wait is open | fixed here | `sample-run.component.ts` `rateLimitWait`; unit `sample-run.component.spec.ts` | - | N:step3-poll-429, N:step3-check-429 (forced) |
| "Inspect run-1842" | finished | run link exists only when the Runs entry is open (`sample-run.component.html:96`); hidden in this G1 build | deviation | phase gate, `shell/nav/product-phase.ts` (CR-D-2) | P:step6 | N:step3-complete |

### Step 4, Compare original report (mockup step7)

`report-compare/**` is read-only for this slice.

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| First frozen revision, report id | default | report facts: time, producer, parser, received | match | #1582 | P:step7 | A:step4 |
| Original / normalized counts, raw digest | default | counts table; raw download gated by `artifact:read` | deviation | #1582 (counts match; raw download is gated by `artifact:read`) | P:step7 | A:step4 |
| Producer case identity / mapping table | default | not in report compare | other feature | mapping feature (report-compare owner); not changed here | P:step7 | A:step4 |
| "Comparison counts match" notice | matches | "Matches the report" | match | #1582 | P:matches | A:step4 |
| "Inspect comparison" | default | the comparison is shown on the step itself (`report-compare/**`, not this task) | deviation | #1582 | P:step7 | A:step4 |

### Step 5, Enable collection (mockup step8)

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| "Not gating yet" + policy preview (id, mode advisory) | confirm | advisory explanation and policy facts | match | e2e `onboarding-enable-collection.spec.ts` | P:step8 | A:step5-confirm |
| Required case / artifact line | confirm | absent | tracked | row S664 fixture-only details | P:step8 | A:step5-confirm |
| Confirm advisory-only activation | confirm | confirm button | match | | P:step8 | A:step5-confirm |
| "Ask your release approver", disabled Enable | permission | disabled with reason | match | | P:permission | A:step5-no-grant |
| "Project enabled and collecting, advisory only", audited activation | enabled | terminal panel with activation facts | match | | P:enabled | A:step5-enabled |
| Runs / Catalog links | enabled | built: `onboarding-open-runs` / `-catalog` render when those entries are open; both are G2 entries, so this G1 build hides them (a link would end on Not found) | fixed here | hidden until its phase opens; `shell/setup-links.ts`; `product-phase.ts` (CR-D-2); unit `onboarding-shell.links.spec.ts` only, not seen in a browser | P:enabled | N:step5-enabled (hidden) |
| Connection health link | enabled | health is step 2 of this wizard (stepper) | deviation | UI62 | P:enabled | A:step5-enabled |
| "Someone else changed this, reload" | conflict | invalid-transition refusal, re-read | match | e2e `onboarding-enable-collection.spec.ts` | P:conflict | A:step5-invalid-transition |
| (not drawn) enforcing already, read forbidden | states | notice / refusal | added | | - | A:step5-enforcing, A:step5-read-forbidden |

### Page states and dialogs

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Loading | loading | skeleton + "Loading project setup" | match | unit `onboarding-shell-loading.spec.ts` | P:loading | A:loading |
| No setup started | first visit | step 1 form | match | | P:empty | A:step1-empty |
| Filtered, "Clear filters" | filtered | the wizard has no filter | deviation | no filter parameter on any read the wizard makes (code-read) | P:filtered | - |
| Request failed + Retry + request id | error | before: retry only; now message, code, request id + one retry | fixed here | `shell/load-failure.ts`; unit `onboarding-shell.links.spec.ts` | P:error | A:runs-unavailable (before), N:load-429 |
| Not authorized | 403 | forbidden pattern | match | | P:denied | A:forbidden |
| Not found | 404 | not-found pattern | match | | P:missing | A:not-found |
| Sign in again | 401 | owned by the app shell re-authentication | deviation | UI42 (401 belongs to the shell re-authentication, `onboarding.store.ts`); code-read | P:expired | - |
| Too many requests, Retry-After 30 | 429 load | before: retry at once; now retry disabled for the named wait, sentence tied by `aria-describedby` | fixed here | unit + e2e `onboarding-fit.spec.ts` | P:limited | N:load-429 |
| Conflict on write 409/412 | write | step 2 rotate conflict, step 5 invalid transition | match | see steps 2 and 5 | P:conflict | A:step2-rotate-conflict |
| Ledger "View" dialogs: project, binding, sample run, frozen evidence | dialog | record view for project, sample run, evidence revision | match | binding view: T:S664; `onboarding-record-view.component.ts` | P:dialog-view-g2-1..4 | A:dialog-project, A:dialog-run, A:dialog-evidence |

### State x screen (screenshot state matrix)

Cells are shot names (`N:` after, otherwise before). `-` = the state does not exist on that screen; `gap` = no screenshot.

| State | Step 1 | Step 2 | Step 3 | Step 4 | Step 5 |
|---|---|---|---|---|---|
| loading (page) | loading | loading | loading | loading | N:step5-loading (activation read) |
| empty / first visit | step1-empty | step2-project | step3-waiting | N:step4-no-run | - |
| done | N:step1-created | step2-token-used | N:step3-complete | step4, N:step4-match | N:step5-enabled |
| blocked with reason | step1-empty (Next) | - | N:step3-waiting | N:step4-waiting | step5-no-grant, N:step5-narrow-desktop-required (390) |
| partial | - | step2-unusable | N:step3-running | N:step4-partial (count mismatch) | step5-confirm |
| unreadable report | - | - | - | N:step4-malformed | - |
| canceled run | - | - | N:step3-canceled | - | - |
| error with request id | N:load-429 (page) | step2-rotate-429 (the token-list 403 shows no request id) | N:step3-read-503 (page load) | N:step4-unavailable | step5-read-forbidden |
| 403 | forbidden | step2-tokens-forbidden | forbidden | forbidden, N:step4-forbidden (report read) | step5-read-forbidden |
| 403 on write | - | - | - (no write) | - (no write) | N:step5-write-forbidden (1440; no write at 390) |
| 404 | not-found | not-found | not-found | not-found | not-found |
| 409/412 on write | step1-name-taken | step2-rotate-conflict | - (no write) | - (no write) | step5-invalid-transition |
| 429 | N:load-429 (page) | step2-rotate-429 | N:step3-poll-429, N:step3-check-429 (forced) | N:step4-rate-limited | N:load-429 (page) |
| dialogs | dialog-project | step2-token-dialog, step2-rotate-confirm | dialog-run | dialog-evidence | dialog-evidence |

Shots added after the first pass are en light at 1440 and 390, in `app-after/`. Step 4 states are screenshots only; `report-compare/**` was not edited. `step3-poll-429` is forced: `page.route` rewrote the bundled `listRunAttempts` 503 fixture document to 429 before boot, then the sample-run fixture was told to fail; `step3-check-429` is the same refusal answering "Check now" on a finished run. The served wait is named once, without a countdown. At 390, step 5 offers no confirm (desktop-only writes), so a refused write cannot occur.

### Acceptance evidence

| Check | Where | Result |
|---|---|---|
| Contrast pairs | `python3 docs/design/web/contrast.py` | rc 0, 70/70 |
| axe light + dark, en + vi, steps 1-5, 1440 and 390 | `onboarding-fit.spec.ts` | pass |
| No sideways scroll, text >= 12px at 1440/900/768/390; copy +40 %; text 200 % | `onboarding-fit.spec.ts` | pass |
| Tab stops on screen and uncovered at 390 | `onboarding-fit.spec.ts` (en) | pass |
| Keyboard-only finish en + vi, focus on the new heading | `onboarding-fit.spec.ts` | pass |
| Reload keeps each of steps 1-5, en + vi | `onboarding-fit.spec.ts` | pass |
| No token value in commands, DOM outside the reveal, storage, console; refused copy is named | `onboarding-fit.spec.ts`, `onboarding-connect-ci.spec.ts` | pass |
| Unit specs `features/onboarding/**` | 54 files, 570 tests | pass |
| eslint (onboarding + onboarding e2e), i18n:check | rc 0 | pass |

### Changed assertions

| File | Old | New | Why |
|---|---|---|---|
| `onboarding-shell-stepper.spec.ts` (ledger link href) | `/vi/orgs/org-1/onboarding#onboarding-resources` | `...onboarding?step=1#onboarding-resources` | link keeps the viewed step |
| `onboarding-resume.spec.ts` (after create) | `search` `''` | `?step=2` | create opens step 2 while step 3 is derived |
| `onboarding-connect-ci.spec.ts` (3 reload cases) | step 3 after reload, `openConnectStep` | step 2, `openCiSection` | AC5 |
| `onboarding-connection-health.spec.ts` (2 reload cases) | step 3 after reload | step 2 | AC5 |

## Screen 24: project overview

Shot folders (`/Volumes/Project/evidgate-wt/s798-shots/`): `P/` = `prototype/`, `A/` = `app-after/`, `B/` = `app/` (base). "shell" = owned by shared shell, not this slice (no shot claim).

Rows cited:
- S664 = "Mockup elements without behaviour, onboarding, catalog and authoring (S664)" (names for 24: connection health, CI bindings, coverage, version history).
- S795 = "Mockup elements without behaviour, runs and evidence (S795)".

#### Elements

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Sidebar, nav count badges, topbar, org/project switchers | default | shared shell | deviation | shell-owned, as merged by #1415, #1416; no count is served | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Design review state controls | all | none | deviation | prototype-only (ui-rules UI31) | P/overview-default-1440.png | - |
| Breadcrumb | default | org > project > Overview | match | shell | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| H1 "Project overview" + project/org subtitle | default | same | match | S795 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| "As of" timestamp | default | none | tracked | S795 (overview as-of) | P/overview-default-1440.png | - |
| "Read-only on mobile" notice | mobile | none | deviation | #1414-#1419 (desktop-only writes); the overview has no write | P/overview-default-390.png | A/overview-setup-vi-dark-390.png |
| Unavailable-record panel | unavailable/404 | shell 404; `!project()` empty state | deviation | UI44 (route is project-scoped) | P/overview-unavailable-1440.png | harness gap (shell) |
| Project select + 3 options | default | shell project switcher | deviation | #1416; #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Connection badge "Connected · advisory" | default | policy mode in "Project setup"; no connection state served | tracked | S664 (connection health); mode part = added below | P/overview-default-1440.png | A/overview-policy-advisory-en-light-390.png |
| Two tabs | default | none (setup is its own route, linked) | tracked | S664 (connection health panel) | P/overview-default-1440.png | - |
| KPI "Linked automated" / "Uncovered" | default | none (`ManualCaseListResponse` has no totals) | tracked | S664 (coverage) | P/overview-default-1440.png | - |
| KPI "Authored cases" | default | "Manual cases" + drafts count | deviation | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| KPI "Checklist estimate" | default | checklist items on loaded roots | tracked | S795 (estimate) | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Authoring shortcut "Open feature tree" | default | Feature tree link | match | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Authoring shortcut "Create requirement" | default | "Generate tests" | deviation | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Authoring shortcut "Review changes" | default | "Pending changes" link | match | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Pending changes badges / "High priority" / note | default | count only | deviation | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Tenant AI credits: month balance, meter | default | meter: available / used of cap | match | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| "Organization opt-in" | default | none (only `estimateAuthoringGeneration` returns it) | tracked | no GET route; T:S664 (AI opt-in) | P/overview-default-1440.png | - |
| "Unavailable —" | unavailable | "Unavailable" text / error with retry | match | #1603 | P/overview-default-1440.png | A/overview-credit-error-en-light-1440.png |
| "Confirmed zero" | zero | served zero renders 0; no-account and unmetered own copy | match | #1603 | P/overview-default-1440.png | A/overview-credit-no-account-en-light-1440.png, A/overview-credit-unmetered-en-light-1440.png |
| Credit shared-across-projects note | default | note under meter | fixed here | mockup 24 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| "Usage details" | default | "Usage and AI credits" link | fixed here | quota nav entry | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| "AI settings" | default | "Project AI settings" link | fixed here | ai-settings nav entry | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Continue setup: "G1 progress", "Resume at", note | default | none | tracked | no route; T:S664 (G1 progress, resume-at) | P/overview-default-1440.png | - |
| "Resume onboarding" | default | "Open project setup" (opens step 2) | fixed here | onboarding route | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Health badge "Ingest received" | health | none (token `last_used_at` is not a successful ingest) | tracked | S664 (connection health) | P/overview-health-1440.png | - |
| Health badge "GitHub OIDC" | health | none (no GET for CI bindings) | tracked | S664 (CI bindings) | P/overview-health-1440.png | - |
| Health badge "ADVISORY" | health | "Current policy: Advisory / Gating / No policy activated" | fixed here | `GET /projects/{p}/policy-activation`; labels as policy screen (`settings.policy.advisory/gating`) | P/overview-health-1440.png | A/overview-policy-advisory-en-light-390.png, A/overview-policy-gating-en-light-390.png, A/overview-policy-none-en-light-390.png |
| Repository / Workflow / Branch / CI binding / Status | health | none | tracked | S664 (CI bindings) | P/overview-health-1440.png | - |
| Last successful ingest | health | none | tracked | S664 (connection health) | P/overview-health-1440.png | - |
| Current policy "pr-12 · advisory" | health | mode only; no revision number | fixed here | mode fixed here; revision number: T:S664 (version history) | P/overview-health-1440.png | A/overview-policy-advisory-en-light-390.png |
| Catalog revision | health | none (no suite-revision list route) | tracked | S664 (version history) | P/overview-health-1440.png | - |
| "Connection setup" button | health | "Open project setup" | fixed here | onboarding route | P/overview-health-1440.png | A/overview-setup-en-light-1440.png |
| "Test catalog" button | health | none (nav entry `catalog` phase G2) | other feature | G2 catalog nav | P/overview-health-1440.png | - |
| Pinned run: decision, completeness | default | recent runs table | match | #1603 | P/overview-default-1440.png | A/overview-setup-en-light-1440.png |
| Pinned run: outcome, snapshot revision | default | none | tracked | S795 | P/overview-default-1440.png | - |
| "View runs" | default | row view action | match | #1364; runs nav G2 | P/overview-default-1440.png | A/overview-run-dialog-en-light-1440.png |
| CLI quickstart snippet, note, Copy, copy status | health/health-copy | on onboarding step 2, reached by the setup link; setup hint says so | deviation | S795/onboarding owns the snippet | P/overview-health-copy-1440.png | A/overview-setup-en-light-1440.png |
| Credential metadata: name, prefix, expires, note | default/health | new widget (5 newest, status word + icon, no secret) | added | `GET /projects/{p}/ingest-tokens` | P/overview-health-1440.png | A/overview-tokens-en-light-1440.png |
| Credential "last rotated" | health | "Created" (no rotation time served) | deviation | contract has `created_at` only | P/overview-health-1440.png | A/overview-tokens-en-light-1440.png |
| Panel evidgate-e2e | project switch | same page for the selected project | tracked | S664 (connection health) | P/overview-project-evidgate-e2e-1440.png | - |
| Panel warehouse-integration | project switch | same page for the selected project | tracked | S664 (connection health) | P/overview-project-warehouse-integration-1440.png | - |

#### State matrix

Prototype states `P/overview-<state>-{1440,390}.png`.

| State | Live app | App shot |
|---|---|---|
| default / filled | all widgets | A/overview-filled-{en,vi}-{light,dark}-{1440,390}.png, A/overview-setup-{en,vi}-{light,dark}-{1440,900,768,390}.png |
| loading | per-widget skeletons; heading does not say "not the latest" (fixed) | A/overview-loading-en-light-1440.png |
| empty / first visit | empty patterns per widget; "No projects yet" does not exist (project route) | A/overview-empty-en-light-1440.png, A/overview-empty-en-dark-1440.png |
| error with request id | per-widget error + retry | A/overview-error-en-light-1440.png, A/overview-error-en-dark-1440.png |
| partial | failed runs source, others render | A/overview-partial-en-dark-1440.png |
| 403 / limited | widgets hidden without permission | A/overview-limited-en-light-1440.png, A/overview-tokens-forbidden-* |
| 404 | per-widget (credit, tokens); project 404 is shell | A/overview-credit-404-en-light-1440.png, A/overview-tokens-404-* |
| 429 | credit, policy | A/overview-credit-429-en-light-1440.png, A/overview-policy-429-en-light-390.png |
| credential states (list, empty) | new | A/overview-tokens-{en,vi}-light-{1440,390}.png, A/overview-tokens-empty-*, A/overview-tokens-en-dark-1440.png |
| policy states (advisory, gating, none, 429) | new | A/overview-policy-{advisory,gating,none,429}-en-light-390.png |
| long names / vi | wraps, no sideways scroll | A/overview-long-names-vi-light-390.png |
| dialogs: run, activity | open | A/overview-run-dialog-en-light-1440.png, A/overview-activity-dialog-en-light-1440.png |
| step done / step blocked | do not exist (no wizard on this screen) | - |
| no filter result | does not exist (no filter) | - |
| 409 / 412 / mapping conflict | do not exist (no write) | - |
| expired / tokenexpired (401) | session handled by shell; an expired token row reads "Expired" | A/overview-tokens-en-light-1440.png |
| revoked / rotated / never / missing / disabled / denied / binding / conflict (prototype connection variants) | token rows show Rotated/Revoked; binding and ingest variants have no route | tracked S664 |

## Screens 25-26: test catalog and mapping resolution

### 25 Test catalog

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
| --- | --- | --- | --- | --- | --- | --- |
| Title "Test catalog" | default | same | match | - | P catalog-default-{w} | A catalog-default-{w} |
| Header icon tile | default | shared header icon | added | UI31 shared page header | P catalog-default-{w} | A catalog-default-{w} |
| Subtitle "project · identities and uncovered cases" | default | status caption; project is in the shell breadcrumb | deviation | PR #1414-#1419 shell scope | P catalog-default-{w} | A catalog-default-{w} |
| "As of" timestamp | all | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| Project chip | default | shell switcher | deviation | PR #1414-#1419 | P catalog-default-{w} | A catalog-default-{w} |
| sr-27 and `case:read` chips | default | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| "Catalog results" switch: automated / uncovered manual cases | default, covered | header carries the status segment over loaded identities | tracked | T:S664 (`listCases` :6478 has no manual coverage) | P catalog-default-{w} | A catalog-default-{w} |
| Search box first | default | Search, Status, Framework order | fixed here | - | P catalog-default-{w} | A catalog-default-{w} |
| Platform, level, purpose, owner, manual-link filters | default | not shown | tracked | T:S664; `listCases` params :6478 | P catalog-default-{w} | A catalog-default-{w} |
| Status and framework filters | default | served filters | added | :6478 | P catalog-default-{w} | A catalog-default-{w} |
| Reset | default | "Clear filters", once (duplicate primary in empty state removed) | fixed here | one primary per view | P catalog-default-{w} | A catalog-no-match-{w} |
| Identity cell: ID, name, commit | default | ID, name, "Last seen commit" | fixed here | - | P catalog-default-{w} | A catalog-default-{w} |
| Revision id | default | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| Manual case column | default | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| Platform / level, purpose | default | framework column; other facts not served | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| Owner | default | same | match | - | P catalog-default-{w} | A catalog-default-{w} |
| Script status | default | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| Status pill, labels | default | served facts | added | - | P catalog-default-{w} | A catalog-default-{w} |
| "View" / "Edit owner" text buttons | default | row icon actions with names | deviation | commit 885ce0185 | P catalog-default-{w} | A catalog-default-{w} |
| Card actions at the end of the card | default 390 | actions last | fixed here | - | P catalog-default-390 | A catalog-default-390 |
| "4 results · Page 1 · 50 per page" and Previous/Next | default, partial | shared table pager | deviation | shared pager (PR #1337) | P catalog-default-{w} | A catalog-default-{w} |
| Read-only on narrow reason | default 390 | above the card | fixed here | desktop-only writes | P catalog-default-390 | A catalog-default-390 |
| "Immutable identities" card with "Open authoring", "Generated scripts" | default | not shown | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| "Project access" permission card | default | reasons shown where a control is missing | tracked | T:S664 | P catalog-default-{w} | A catalog-default-{w} |
| (none) Mapping resolution link | default | header link | added | PR #1579 | - | A catalog-default-{w} |
| (none) Contract note | default | note without "rename history" | added | - | - | A catalog-default-{w} |
| Dialog title = case name | view | same | fixed here | - | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Stable ID chip and fact | view | same | match | - | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| "Immutable revision" band; pinned revision, manual case, platform, level, purpose, script | view | not shown | tracked | T:S664 | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Rename history | view | list of previous path, new path, commit, time, served by `getCase` :6800 | fixed here | - | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Previous / current **name** columns | view | paths, not names | deviation | contract `CaseRenameDto` `from_path`/`to_path` :18930 | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| "Inspect mappings" | view | link to the mapping screen | fixed here | - | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Confirmed owner | view | owner fact (ID only when the email is unknown) | match | - | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Organization, project, path, annotation, language, labels, requirement, commits, times, version, open bugs | view | served facts | added | - | - | A catalog-view-dialog-{w} |
| Close, Edit owner | view | same; disabled with the reason beside it when the viewer cannot write; absent below 768 px | deviation | desktop-only writes (#1414-#1419) | P catalog-dialog-view-{w} | A catalog-view-dialog-{w} |
| Owner select, Cancel, save ("Preview owner assignment") | edit | select, Cancel, Save | match | - | P catalog-dialog-edit-{w} | A catalog-edit-dialog-{w} |
| (none) Discard confirmation | edit dirty | alert dialog | added | - | - | A catalog-discard-dialog-{w} |
| "Owner assignment saved" notice | step done | success notice naming case and new owner | fixed here | `updateCase` :6833 | P catalog-success-{w} | A catalog-write-saved-{w} |
| "Owner assignment refused" | 403 | refusal in the dialog with request id, previous owner restored | match | :6833 | P catalog-rejected-{w} | A catalog-write-403-{w} |
| "Someone else changed this — reload" with retained draft | 409 / 412 | refusal with Reload, previous owner restored | match | :6872, :6874 | P catalog-conflict-{w} | A catalog-write-409-{w}, catalog-write-412-{w} |
| Loading | loading | shared loading pattern | deviation | UI42 (shared state component) | P catalog-loading-{w} | A catalog-loading-{w} |
| No resources | empty / first visit | one empty state | match | - | P catalog-empty-{w} | A catalog-first-visit-empty-{w} |
| No matches | no result for filter | filtered empty state | match | - | P catalog-nomatch-{w} | A catalog-no-match-{w} |
| Request failed | error | error with request id and retry | match | - | P catalog-error-{w} | A catalog-unavailable-503-{w} |
| 403 / 404 | 403, 404 | shared forbidden / not found | deviation | UI42, UI44 (shared state component); :6507 | P catalog-denied-{w} | A catalog-forbidden-403-{w}, catalog-not-found-404-{w} |
| 401 session expired | expired | global sign-in handling | deviation | UI42 (shell auth handling) | P catalog-expired-{w} | A catalog-401-{w} (forced) |
| 429 | 429 | shared rate-limit state | match | :6511 | P catalog-limited-{w} | A catalog-rate-limited-429-{w} |
| All manual cases covered | covered | view does not exist | tracked | T:S664 | P catalog-covered-{w} | - |
| Authoring read revoked | revoked | no linked manual case is shown at all | tracked | T:S664 | P catalog-revoked-{w} | - |
| Long stable identity | long | wraps; +40% copy and 200% text asserted, no long-name fixture | match | - | P catalog-long-{w} | A catalog-default-{w} |
| New revision available | newrev | no revisions served | tracked | T:S664 | P catalog-newrev-{w} | - |
| Owner membership removed | removed | "Member details unavailable" with owner ID | match | - | P catalog-removed-{w} | A catalog-owner-removed-{w}, catalog-owner-removed-view-{w} (forced) |
| Large catalog | partial | keyset pages; the table is windowed beyond 200, the 390 px card list is not (see the note below) | match | `case-list.paging.spec.ts` | P catalog-large-{w} | A catalog-large-{w}, catalog-large-scrolled-{w} |

### 26 Mapping resolution

Reclassified from `docs/reviews/S772-mapping-resolution-fidelity.md` against this brief's classes.

| Mockup element | State | Live app | Class | Reference | Prototype shot | App shot |
| --- | --- | --- | --- | --- | --- | --- |
| Title | default | header with description | match | - | P mapping-default-{w} | A mapping-default-{w} |
| Subtitle `run · report · evidence` | default | plain description | tracked | T:S772 | P mapping-default-{w} | A mapping-default-{w} |
| KPI strip (unresolved, producer, report, frozen evidence) | default | not shown | tracked | T:S772 | P mapping-default-{w} | A mapping-default-{w} |
| Shell, breadcrumb, switchers | all | app shell | deviation | PR #1414-#1419 | P mapping-default-{w} | A mapping-default-{w} |
| Queue card and caption | default | "Imported identities" | match | - | P mapping-default-{w} | A mapping-default-{w} |
| State filter "All unresolved" / "Resolved history" | default, filtered | Unmapped / Conflicted / Decided | deviation | contract `listCaseImportMappings` state filter | P mapping-filtered-{w} | A mapping-default-{w} |
| Columns identity, state, suggestion, actions | default | same plus producer | match | - | P mapping-default-{w} | A mapping-default-{w} |
| Mapping id under name | default | suite and mapping id | match | - | P mapping-default-{w} | A mapping-default-{w} |
| Read-only sentence | readonly | same, under the list | match | - | P mapping-readonly-{w} | A mapping-blocked-no-write-dialog-{w} |
| Two candidate ids on a conflicted row | default | one suggestion or none | tracked | T:S772 | P mapping-default-{w} | A mapping-default-{w} |
| "View" text button | default | row icon action | deviation | commit 885ce0185 | P mapping-default-{w} | A mapping-default-{w} |
| Previous / Next | partial | shared pager | deviation | shared pager (PR #1337) | P mapping-default-{w} | A mapping-default-{w} |
| (none) Test catalog link, later-imports note, `?id=` marker, emptied-page state | default | present | added | S772 | - | A mapping-default-{w} |
| Dialog: facts, picker, decisions | step: view unmapped | same | match | - | P mapping-dialog-resolve0-{w} | A mapping-resolve-dialog-{w} |
| Dialog for conflicted row | view conflicted | nothing preselected | tracked | T:S772 | P mapping-dialog-view-map-63-{w} | A mapping-resolve-dialog-{w} |
| Dialog for mapped row | step done | read-only facts with case | match | - | P mapping-dialog-view-map-64-{w} | S772 `dialog-view` |
| Decision confirmation | bind / dismiss | bind sends once; dismiss asks in an alert dialog | deviation | 09.2.1-T8 task; confirmation only for destructive | P mapping-dialog-view-{w} | A mapping-dismiss-dialog-{w} |
| Title = identity, id beneath; header Close | dialog | task title, name beneath; footer Close and Escape | deviation | UI2 (shared dialog shell), #1579 | P mapping-dialog-view-{w} | A mapping-resolve-dialog-{w} |
| Producer / suite | dialog | separate facts | match | - | P mapping-dialog-view-{w} | A mapping-resolve-dialog-{w} |
| Original result, revision, run/report, digest, red note, report comparison link | dialog | first-seen run and time; later-imports note | tracked | T:S772 | P mapping-dialog-view-{w} | A mapping-resolve-dialog-{w} |
| Candidate cases with revision | picker | filterable loaded cases, "Load more", suggestion preselected | deviation | D-S772-Q3 | P mapping-dialog-resolve1-{w} | A mapping-resolve-dialog-{w} |
| "Resolve mapping" / "Dismiss mapping" | dialog | "Bind to case" / "Dismiss identity" | match | - | P mapping-dialog-resolve0-{w} | A mapping-resolve-dialog-{w} |
| (none) Desktop-required notice | dialog 390 | facts and Close only | added | narrow mutation policy | - | A mapping-resolve-dialog-narrow-390 |
| loading | loading | table skeleton | deviation | UI42 (shared state component) | P mapping-loading-{w} | A mapping-loading-{w} |
| empty / filtered + Clear | empty | per-filter empty states | match | - | P mapping-empty-{w} | A mapping-step-done-empty-{w} |
| error, denied, missing | error, 403, 404 | shared states with request id | deviation | UI42 (shared state components) | P mapping-error-{w} | A mapping-unavailable-503-{w}, mapping-forbidden-403-{w}, mapping-not-found-404-{w} |
| expired | 401 | global sign-in | deviation | UI42 (shell auth handling) | P mapping-expired-{w} | A mapping-401-{w} (forced) |
| limited | 429 | shared rate-limit state | match | - | P mapping-limited-{w} | A mapping-rate-limited-429-{w} |
| conflict (412 example) | 412 | does not exist | deviation | `resolveCaseImportMapping` :6746 declares 409 :6788, no 412 | P mapping-conflict-{w} | - |
| pending | submitting | buttons disabled, status line in footer | match | - | P mapping-pending-{w} | S772 `dialog-submitting` |
| unavail / pickerload / pickerempty / pickererror | picker states | all present | match | `mapping-resolution.spec.ts`, unit specs | P mapping-{unavail,pickerload,pickerempty,pickererror}-{w} | S772 `picker-*` |
| guard 409 | mapping conflict | refusal stays, list re-read, actions disabled | match | :6788 | P mapping-guard-{w} | A mapping-write-409-conflict-{w} |
| mapped | step done | "Decided" filter, read only | match | - | P mapping-mapped-{w} | S772 `list-decided` |
| long | long | truncated in table, wrapped in dialog | match | - | P mapping-long-{w} | S772 `long-names` |

### Open defect D6 (S772 proof)

Still open, minor, not fixed here. Seen in `A mapping-write-429-en-light-1440`: `app-retry-after` (`apps/web/src/app/shared/ui/conflict/retry-after.component.ts`) draws its own card inside the refusal banner, and its two sentences run together without punctuation ("Retry after: 60 s Retry available after the wait"). The component is shared and outside this slice; the fix is a flat/inline variant plus a full stop in that component.

### State matrix (S798 run)

Cells are `e2e/shell/catalog-fit.spec.ts` states, en/vi x light/dark x 1440/900/768/390 (dialog writes: 1440/900/768). 
| State | Catalog | Mapping |
| --- | --- | --- |
| loading | loading | loading |
| empty / first visit | first-visit-empty | step-done-empty |
| step done | write-saved | step-done-notice, mapped, decided-dialog |
| step blocked with reason | blocked-no-member-read, blocked-no-write | blocked-no-write-dialog, blocked-controls test |
| no result for filter | no-match | per-filter empty (mapping-resolution.spec.ts) |
| partial | keyset pages (catalog-owner-paging.spec.ts); a failed page 2 has no fixture variant (unit: case-list.paging.spec.ts) | paged, linked-row-missing |
| error with request id | unavailable-503, view-dialog-history-failed, record-unavailable | unavailable-503 |
| 403 | forbidden-403, write-403 | forbidden-403, write-403 |
| 404 | not-found-404 | not-found-404, write-404-gone |
| 409 | write-409 | write-409-conflict (mapping conflict) |
| 412 | write-412 | not in contract (:6746) |
| 422 | - | write-422 |
| 429 | rate-limited-429 | rate-limited-429, write-429 |
| 503 on write | - | write-503 |
| long names | +40% copy on default | long-names |
| archived | archived | mapped |
| dialogs | view-dialog, edit-dialog, discard-dialog | resolve-dialog, resolve-dialog-narrow (390), dismiss-dialog |

Captured after the matrix run, en light at 1440 and 390, outside `catalog-fit.spec.ts` (screenshots, not assertions):

- 401 session expired, catalog and mapping (`catalog-401`, `mapping-401`): forced with `page.route`, which rewrote the bundled 429 fixture document of `listCases` / `listCaseImportMappings` to 401. Both land on `/en/login` with "Your session expired. Sign in again to continue."
- Removed owner membership (`catalog-owner-removed`, `-view`): forced with `page.route`, which changed the owner's membership id in the `listMemberships` fixture. The row and the dialog show "Member details unavailable".
- 201 cases (`catalog-large`, `-scrolled`; `listCases=bulk` fixture): at 1440 the table is windowed (16 rows in the DOM at the top, 14 after scrolling to case 201). At 390 the card list is not windowed: 200 cards are in the DOM on the first page.

## States added by the review fix round

Shots in `s798-shots/app-after/`: `overview-policy-only-en-light-390` (policy line without setup), `overview-setup-step2-{en,vi}-light-1440` (setup link lands on step 2), `catalog-view-dialog-no-write-en-light-1440` (Edit owner disabled with reason), `onboarding-step3-wait-503-en-light-{1440,390}` (Check now wait reason).

## Angular pass (W1-W9, A1-A15)

W1-W9, A1, A4, A6-A12, A14 pass; A13 n/a (no `@defer` touched). A2: fixed (the viewed step is a `linkedSignal`, the effect only writes history). Not followed, with reason:

- A3: onboarding reads `?step` once from the document address, because the wizard rewrites it with `replaceState` (no navigation), so router query signals would be stale.
- A5: permission names are string literals, as in the rest of the app; no generated constants exist.
- A15: the overview repeats the token status and policy mode label/tone maps of `features/settings/**`; sharing them needs a `shared/**` change (carried row "Start screens leftovers (09.10.1-T10, S798)").

## UX pass (ui-ux-pro-max)

Script: `S=$HOME/.omp/plugins/cache/plugins/ui-ux-pro-max-skill___ui-ux-pro-max___2.15.0/.claude/skills/ui-ux-pro-max/scripts/search.py`, `-n 3`, no `--persist`.

- `python3 $S "disabled action reason aria-describedby" --domain ux -n 3`: Disabled States applied (native `disabled` or the focus-keeping `aria-disabled` pattern, reason tied by `aria-describedby`: Edit owner, Save owner, Bind, Dismiss, Check now). ARIA Labels already met.
- `python3 $S "rate limit retry error recovery" --domain ux -n 3`: Error Recovery and Error Messages applied (named wait, retry only when retryable, announced refusals). Error Placement already met by the forms.
- `python3 $S "responsive table to card list mobile" --domain ux -n 3`: Table Handling already met (card list at 390). Mobile First rejected: the project breakpoints and tokens are binding. Viewport Meta already met.
- `python3 $S "stepper resume progress navigation" --domain ux -n 3`: Progress Indicators already met; Keyboard Navigation proven by the keyboard specs; Sticky Navigation not applied (no fixed element added).
