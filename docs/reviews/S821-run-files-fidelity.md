# Run files card: fidelity against the artifact region of mockup 05 (06.3.4-T2)

Live: the "Files" card on the Evidence tab of run detail (`app-run-files`), and the same list for one attempt in the
attempt inspector. Fixtures build.

Two mockups draw this region, and both are inventoried:

- **v3**: `docs/design/web-ui-v3/05-evidence-panel.html`, the adopted v3 design (09.10.1): a list of artifacts
  with a filter and a detail pane.
- **matrix**: `docs/design/web-ui/output/05-evidence-panel/evidgate-run-detail.html`, the file the UI53 route
  matrix names: a table "Artifacts in revision ev-3".

**Screen reference from now on: the table layout of the Files card** (decision **D821**: COORDINATOR-DECISION 821,
read route and files table; `plans/00-overview.md` §15 row 2026-12-26 "Playwright trace viewer and the files of a
run", with the `GET /v1/runs/{r}/artifacts` row of §9.3). A later change is compared with this table and the
shots below, not with the master-detail of v3.

Screenshots are local and not committed, under `/Volumes/Project/evidgate-wt/s821-shots/`. Mockup shots:
`mock-{1440,390}-artifacts-*` and `mock-{1440,390}-state-*` (v3), `mock-old-*` (matrix). App shots: `card-*` and
`inspector-ok-*`; `{w}` stands for 1440 and 390.

Classes: **match** (same element and state presentation; wording and data are not compared); **deviation** (decision
id or the contract line that sets the limit); **other feature** (task id); **tracked** (already in the carried row
"Mockup elements without behaviour, runs and evidence (S795)" of `docs/status-carried.md`; receiver is the task id);
**added** (live only). No row is left "fixable now".

## Region, header and list

| Mockup element | Mockup | State | Live app | Class | Reference | Mockup shot | App shot |
|---|---|---|---|---|---|---|---|
| Card title "Artifacts" / "Artifacts in revision ev-3" | v3, matrix | default | "Files": every file of the run, whatever revision is pinned | deviation | D821: the route lists a run's files, not a revision's | mock-{w}-artifacts-shot, mock-old-{w}-artifacts | card-ok-{w}-light-en |
| Count badge "6" | v3 | default | No total; the pager states the shown range | deviation | §9.3: keyset page, no total | mock-{w}-artifacts-shot | card-ok-{w}-light-en, card-paged-{w}-light-en |
| Availability description under the title | matrix | default | No general sentence; each row without an action says why | deviation | D821: reason per row (`unavailable_reason`) | mock-old-{w}-artifacts | card-unavailable-{w}-light-en |
| "Artifact viewer" header link | matrix | default | Absent: no artifact viewer screen yet | tracked | 09.4.1-T5 (mockup 11) | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| "Availability" label and filter select (34 px, 44 px at 390) | v3 | default, filtered | Absent: the route takes no state filter | tracked | 09.4.1-T5 | mock-{w}-artifacts-filter-ready | card-ok-{w}-light-en |
| Place of the region: above "Missing evidence" | v3 | default | Last card of the Evidence tab, below the producer ledger | deviation | D821: run-wide files follow the revision-scoped content | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Radio rows with one selected, detail pane beside (below at 390) | v3 | default | One table, one row per file; stacked records below 768 px or when it does not fit | deviation | D821: table is the reference | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Table with visually named columns | matrix | default | Table with hidden caption "Stored files" | match | | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| Columns Artifact, State, Access | matrix | default | File, State, Access | match | | mock-old-1440-artifacts | card-ok-1440-light-en |
| Column "Size / checksum": size | v3, matrix | default | "Size" column; "Withheld" without the sensitive permission | match | | mock-old-1440-artifacts | card-ok-1440-light-en, card-no-right-{w}-light-en |
| Checksum | v3, matrix | default | Absent | deviation | §9.3: the list carries no checksum | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| Name ("Checkout screenshot") | v3, matrix | default | Kind ("Screenshot") | deviation | §9.3: the list carries no file name | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Artifact id | v3, matrix | default | Short id with copy and full-value buttons | match | | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| Media type | v3, matrix | default | Under the kind | match | | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| State badge "Ready" | v3, matrix | ready | Pill with icon "Ready" | match | | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| State badge "Upload pending" | v3, matrix | pending upload | "Waiting for upload" | match | | mock-{w}-artifacts-trace | card-unavailable-{w}-light-en |
| State badge "Scan pending" | v3, matrix | scan pending | "Being checked" (`uploaded`) | match | code-read: `run-files.copy.ts` `STATES` | mock-{w}-artifacts-scan | code-read, not rendered |
| State badge "Rejected" | v3 | rejected | "Rejected" | match | | mock-{w}-artifacts-report | card-unavailable-{w}-light-en |
| State badge "Pending deletion" | v3 | pending delete | "Being deleted" | match | code-read: `STATES.pending_delete` | mock-{w}-artifacts-video | code-read, not rendered |
| State badge "Restricted" | v3, matrix | sensitive, no right | "Sensitive" pill on the file, state stays "Ready", buttons off with the reason | deviation | §9.3: `sensitivity` and `content_gated` are not artifact states | mock-{w}-artifacts-dom | card-no-right-{w}-light-en |
| Footer "Only ready artifacts have viewer access." | v3 | default | Absent; a row that cannot be opened says why | deviation | D821: reason per row | mock-{w}-artifacts-shot | card-unavailable-{w}-light-en |

## Detail pane and row actions

| Mockup element | Mockup | State | Live app | Class | Reference | Mockup shot | App shot |
|---|---|---|---|---|---|---|---|
| Eyebrow "Artifact detail · ev-3", title, status badge | v3 | default | The row's File and State cells | deviation | D821: no detail pane | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Facts: artifact id, media type, size, wire state | v3 | default | Row cells; state in words | match | | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Fact: checksum | v3 | default | Absent | deviation | §9.3: no checksum | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Fact: revision | v3 | default | Attempt column (execution key, attempt number) | deviation | §9.3: files carry an execution and attempt, not a revision | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Capture provenance note | v3 | ready | Absent: no capture time in the row | tracked | 09.4.1-T5 | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Note "Upload is not finalized. No preview or download" | v3, matrix | pending upload | "Not available until the upload is finished and checked.", no buttons | match | | mock-{w}-artifacts-trace | card-unavailable-{w}-light-en |
| Note "artifact:read_sensitive required. No content fetched" | v3, matrix | restricted | Permission sentence in Access, linked to both buttons, which are natively disabled and drawn muted | match | | mock-{w}-artifacts-dom | card-no-right-{w}-light-{en,vi} |
| Note "security scan is pending. No viewer link" / "No viewer action" | v3, matrix | scan pending | The `not_ready` sentence, no buttons | match | code-read: `REASONS.not_ready` | mock-{w}-artifacts-scan | code-read, not rendered |
| Note "Checksum mismatch. Not evidence-ready" | v3 | rejected | "The upload checks rejected this file." | match | | mock-{w}-artifacts-report | card-unavailable-{w}-light-en |
| Note "Retention period reached. Metadata retained; no viewer or download" | v3, matrix | pending delete, deleted | "This file has been deleted.", metadata kept, no buttons | match | | mock-{w}-artifacts-video | card-unavailable-{w}-light-en |
| "Open isolated viewer": primary button in the pane footer (32 px, 44 px at 390) | v3 | ready | "Open trace" / "Open report", small outline row button (28 px, 44 px at 390 and coarse pointers) | deviation | D821: a row action, so not the view's primary button | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| "Open isolated viewer": small secondary button in Access | matrix | ready | Same variant and place | match | | mock-old-{w}-artifacts | card-ok-{w}-light-en |
| Viewer for screenshot and video | v3, matrix | ready | No open button; Download only | tracked | 09.4.1-T5 | mock-{w}-artifacts-shot | card-ok-{w}-light-en |
| Stacked layout at 390 | v3, matrix | default | Stacked records: File, State, Access, Attempt, Size; no sideways scroll | match | | mock-390-artifacts-shot, mock-old-390-artifacts | card-ok-390-light-{en,vi} |

## Page states of the mockups, as they apply to this region

| Mockup element | Mockup | State | Live app | Class | Reference | Mockup shot | App shot |
|---|---|---|---|---|---|---|---|
| Loading title, line and skeleton | v3, matrix | loading | Table skeleton "Loading files" inside the card | match | | mock-{w}-state-loading | card-loading-1440-light-en |
| "No artifacts in this revision" / "no evidence records" | v3, matrix | no-artifacts, empty | "No files stored"; the text says new files show when the view is opened again (the card does not poll) | match | | mock-{w}-state-no-artifacts, mock-old-{w}-state-empty | card-empty-{w}-light-{en,vi} |
| "No results match these filters" + Clear | v3, matrix | filtered, no-match | No filter | tracked | 09.4.1-T5 | mock-{w}-state-filtered | card-ok-{w}-light-en |
| Load error with request id and Retry | v3, matrix | error | Error pattern with code, request id and Retry | match | | mock-{w}-state-error | card-list-error-1440-light-en |
| "Not authorized" | v3, matrix | 403 | Shared forbidden pattern inside the card, heading one level below the card's | match | | mock-{w}-state-403 | card-list-forbidden-{w}-light-en |
| "Not found" | v3, matrix | 404 | The run detail page shows not found before the card exists | match | | mock-{w}-state-404 | not rendered here (run detail page) |
| "Session expired" + Sign in | v3, matrix | 401 | Session layer redirects | deviation | #1321: sign-in is global | mock-{w}-state-401 | not rendered |
| "Too many requests", retry after | v3, matrix | 429 | Error pattern with Retry off until the wait ends | match | code-read: `run-files.store.ts`, `run-files.component.html` `retryDisabled` | mock-{w}-state-429 | code-read, not rendered |
| Linked edit conflict | v3, matrix | 412 | The card has no write | deviation | no `If-Match` operation here | mock-old-{w}-state-412 | not rendered |
| "Video deleted" | v3 | deleted | State "Deleted" and the reason on the file's row, not a page state | deviation | D821: reason per row | mock-{w}-state-deleted | card-unavailable-{w}-light-en |
| Earliest, historical, complete, collecting, pending, reasons, after, profile, link states | v3 | those | They change the revision content above the card; the list stays the run's | deviation | D821: run-wide list | evidence panel rows of `S795-runs-fidelity.md` | card-ok-{w}-light-en |

## Live only

| Element | State | Class | Reference | App shot |
|---|---|---|---|---|
| Attempt column; "Not tied to an attempt" | default | added | §9.3 `execution_key`, `attempt_no` | card-ok-{w}-light-en |
| Download button on every ready file | default | added | §9.3 `download-url` | card-ok-{w}-light-en |
| Reason "Withheld because the secret scan flagged this file", no buttons | flagged | added | §9.3 `unavailable_reason` | card-unavailable-{w}-light-en |
| Pressed button reads "Preparing…", both row buttons off and muted | pending | added | UI43 | card-preparing-{w}-{light,dark}-{en,vi} |
| Refusal on the row: compact error without the page icon and title size | refused | added | shared error pattern, `compact` | card-refused-{w}-light-{en,vi} |
| The same with Retry | 503 | added | | card-unavailable503-{w}-light-{en,vi} |
| "Cannot be opened in the browser" notice | no viewer address | added | §9.3 `view_url` null | card-no-view-{w}-light-{en,vi} |
| "Browser blocked the new tab" notice | blocked | added | | card-blocked-1440-light-en |
| Pager with page size | paged | added | §9.3 keyset | card-paged-{w}-light-en |
| Files of one attempt in the inspector, stacked, no Attempt column | default | added | §9.3 attempt filter | inspector-ok-{w}-{light,dark}-{en,vi} |
