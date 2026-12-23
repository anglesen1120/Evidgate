# Screen 43 (generation): fidelity and state check

Reference: `docs/design/web-ui/output/43-generation/evidgate-generation.html`, rendered in a browser
(source not read) and compared with `design/web/authoring-generation.md`. App: fixtures build of
`apps/web`, live measurement. No screenshots are committed.

Verdicts: **match**, **fixed** (changed on this branch), **deviation** (with what decides it),
**tracked** (a row or task that receives it). "Diff row" is the carried row "Generation screen differs
from the reference page (S742)" in `docs/status-carried.md`.

## Elements

| Area       | Reference element                                             | App                                                                     | Verdict                                                                                                                   |
| ---------- | ------------------------------------------------------------- | ----------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------- |
| Header     | Title and description                                         | Same                                                                    | match                                                                                                                     |
| Header     | `G1 · Generation` phase badge                                 | None                                                                    | tracked: diff row                                                                                                         |
| Header     | AI settings and Manual authoring buttons with icons           | Buttons had no icons                                                    | fixed (`navSliders`, `lucidePencil`)                                                                                      |
| Header     | Meta line: project, key, settings version, period, link       | Project name and settings-version link                                  | tracked: diff row (the key is in `ProjectDto` as `slug` / `case_prefix`; the period is not in any read this screen makes) |
| Banner     | "AI output stays unreviewed" alert with info icon             | Alert had no icon; title was an oversized `h2`                          | fixed (title, `lucideInfo`)                                                                                               |
| Banner     | Local-data badge                                              | None                                                                    | deviation: design-catalogue chrome, not product content                                                                   |
| Navigation | Five-step summary stepper with sublabels, above the tabs      | Numbered tabs 1-5 only                                                  | deviation: design Regions row 4 makes the navigator in-page tabs                                                          |
| Narrow     | Desktop-required notice, step select                          | Same (`app-desktop-required-notice`, `#generation-step`)                | match                                                                                                                     |
| Input      | Requirement card, textarea, character count                   | Same                                                                    | match                                                                                                                     |
| Input      | Feature node control                                          | Select had no placeholder; a bidi title could reorder the shown ID      | fixed (placeholder; format characters shown escaped)                                                                      |
| Input      | Attachment input, attachment card, extraction and scan states | Attachment group in the requirement card                                | see Attachment below                                                                                                      |
| Input      | "Analyse requirement" with sparkle icon                       | No icon; `hlm-icon` has no sparkle glyph                                | tracked: diff row                                                                                                         |
| Input      | Scope card (project, settings, estimate, balance)             | Same; the `dl` held a `p` (axe `definition-list`)                       | fixed                                                                                                                     |
| Input      | Empty input: action disabled                                  | Enabled; submit shows a linked error summary                            | deviation: UI36 (authoritative submit validation)                                                                         |
| Input      | Role-profile selector, run note                               | Selector card with custom profiles, seeds and a platform default; optional run note | closed by 13.2.2-T6: rows in `S743-role-profile-fidelity.md`                                                              |
| Estimate   | Cost, balance, cache reason                                   | Same                                                                    | match                                                                                                                     |
| Estimate   | Credit meter `12 / 2 000` with bar                            | Numbers only                                                            | deviation: the estimate supplies no cap, and design Invariants forbid a guessed fill                                      |
| Estimate   | "Before every AI action" card, usage warning and link         | Opt-in, grant and blocked sentences; usage link needs `usage:read`      | match                                                                                                                     |
| Estimate   | Confirmation dialog                                           | Cancel focused first, Escape returns to the opener                      | match                                                                                                                     |
| Progress   | Stage strip, state line, red Cancel                           | Four steps, state line, Cancel                                          | match (the design asks for a four-step strip and no percentage)                                                           |
| Review     | Amber review boundary with pending-changes link               | Same                                                                    | match                                                                                                                     |
| Review     | Suggestion card with Comment, Merge, Split, Delete            | Card with "Queue changes" opening the shared checklist review tab       | deviation: design state 14 queues the operations to page 42; the queued-operation component is reused                     |
| Review     | Checkbox named after its suggestion                           | Checkbox had no accessible name (axe `button-name`)                     | fixed                                                                                                                     |
| Review     | Provenance                                                    | Raw refs with `id: null` and full hashes; no input hash                 | fixed: one labelled line per returned value, hash chips with copy, input hash row                                         |
| Review     | Role profile name                                             | Seed code                                                               | fixed: template profile name and version                                                                                  |
| Cases      | Green "approved, revision av-13" banner                       | Picker of applied items, then accept result with names and versions     | deviation: the generation response carries no authoring revision (contract wins over the mockup)                          |
| Cases      | All-success and partial panels                                | All-success only                                                        | tracked: carried row "Generation shows no partial result (S742)"                                                          |
| Cases      | Preview table                                                 | Draft cards with precondition and paired steps, link to the case editor | tracked: diff row                                                                                                         |

App elements the reference lacks: run record (deviation: design state 14 asks for provenance),
per-draft priority warning (deviation: 13.3.1-AC11 flags an unmatched priority, carried as
`priority_flagged`), reload after a 412 (deviation: design Invariants ask for an explicit reload).

## Cosmetic drift and known limits

| Item                                                                              | Verdict                                                   |
| --------------------------------------------------------------------------------- | --------------------------------------------------------- |
| "Priority:" label on draft cards is larger than the status pills and sits lower   | tracked: diff row                                         |
| Read-only requirement box looks editable and keeps the text cursor                | tracked: diff row                                         |
| AI settings source in the run record is raw `default`; the profile source is labelled | tracked: diff row                                         |
| Estimate tab without input shows the heavy "AI generation cannot proceed" heading | tracked: diff row                                         |
| At 390 px the two stacked banners push the stage far down                         | tracked: diff row                                         |
| Shared "Show full" button is 32 px high below 768 px with a fine pointer          | tracked: diff row (44 px on coarse pointers)              |
| A reader opens the screen by URL, but the breadcrumb omits "Generate tests"       | deviation: the nav entry is gated on `authoring:generate` |

## States and widths

First pass, dark unless said. A cell marked yes had no page overflow and no axe violation after its
fixes. "Not reachable" cells were not rendered at that width; nothing is claimed for them.

| State                                                                   | 1440 | 390                       |
| ----------------------------------------------------------------------- | ---- | ------------------------- |
| Empty input, validation errors                                          | yes  | input only                |
| Opt-in off, credits exhausted, estimate unavailable, cache-hit estimate | yes  | not reachable (read-only) |
| Gateway unavailable (create refused)                                    | yes  | not reachable             |
| Queued, running                                                         | yes  | yes                       |
| Schema invalid, blocked, canceled, unknown code, error                  | yes  | yes, except error         |
| Timeout, budget, leak, no opt-in, cache-hit run                         | yes  | yes                       |
| Review pending, accepted, cases ready                                   | yes  | yes (no accept actions)   |
| 412 on accept                                                           | yes  | not reachable             |
| Reader (`authoring:read` only)                                          | yes  | yes                       |
| Hostile text, hostile cases                                             | yes  | yes                       |

At 360 px only input, review, cases, blocked, running and hostile were checked. Input, estimate,
progress, review and cases at 1440: light and dark, `vi` and `en`. `en` at 360: input and review.

Independent review pass (head `a473a0ff0`): 201 captures with 0 axe violations (WCAG 2.0 to 2.2 AA
tags) and 0 page overflow. 1440 light `vi` covered 88 states. 1440 light `en` and dark `vi` / `en`
covered a 14-state subset. At 390, light and dark, `vi` and `en`: input (empty, filled), estimate
(reached by narrowing a desktop window), progress, review, cases, two outcomes, the authoring entry,
hostile review and cases. Loading, submitting and 401 were not captured.

Both passes ran before the review fixes. Those fixes (the info icon included) are covered by unit
tests and were not re-rendered.

## Attachment

Reference: `docs/design/web-ui-v3/43-generation.html`, rendered in a browser at 1440 and 390 in each
`#fixture` state. App: fixtures build, `apps/web/e2e/shell/authoring-generation-attachment.spec.ts`.
"Design" is `docs/design/web/authoring-generation.md`; its numbers are rows of the States table.
The reference's state panels sit above the page and are static specimens (design Open points); the
app reports each state inside the attachment group.

| Reference element (state)                                               | App                                                                             | Verdict                                                                                    |
| ----------------------------------------------------------------------- | ------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------ |
| "Attachment" card beside the form; below it at 390                      | A labelled group between the requirement text and the feature node              | tracked: diff row (the side column holds Scope)                                            |
| Label and native file input (desktop)                                   | "Choose file" / "Replace file" buttons over a hidden input                      | match: a button opens the picker and the chosen name is shown                              |
| Helper line naming DOCX, PDF, PNG, JPEG and "no file is uploaded"       | Hint plus the types and size caps the server returns                            | deviation: design state 2 (server cap) and Regions row 5 (supported types from the server) |
| "No attachment" panel and card (no-file, empty)                         | Hint, limits and "Choose file" in the group                                     | deviation: design state 1 (the input stage explains what to supply; no separate panel)     |
| File name in the card                                                   | Name, type and size                                                             | match                                                                                      |
| Scan and extraction line (default, extraction)                          | One status sentence                                                             | match                                                                                      |
| "Scanning and sensitivity are separate…" note                           | None                                                                            | tracked: diff row                                                                          |
| "Remove attachment" outline button, full width                          | "Remove file" was a ghost button                                                | fixed (outline); its width follows the card placement tracked above                        |
| "Remove this attachment?" dialog: name, what stays, Cancel focused, red | No confirmation                                                                 | fixed (same order; Keep file focused, Escape returns to the opener)                        |
| "Unsupported attachment" panel                                          | Error sentence and the supplied type inside the group                           | deviation: design state 3; the reference panels are static specimens (design Open points)  |
| "Attachment rejected for size" panel                                    | Error sentence with the server cap; Analyse reports a linked field error        | deviation: design state 2 (server cap and linked field error, the latter added here)       |
| "Scanning" panel                                                        | Status sentence and "Cancel upload"; Analyse reports the file is not ready      | deviation: design state 4                                                                  |
| "Scan-rejected attachment" panel with "Remove rejected attachment"      | Error sentence, "Remove file" and "Replace file"; Analyse reports a field error | deviation: design state 5 (remove or replace only)                                         |
| "Extraction failure" panel                                              | Sentence and `failure_code` in the group, announced                             | deviation: design state 6                                                                  |
| "File cap unavailable" panel                                            | A failed policy read offers a retry; no file can be chosen (unit test)          | deviation: design Regions row 5 (caps come from the server)                                |
| Card scan line "Scan pending" / "Rejected · not extracted"              | Status or error sentence in the group                                           | match                                                                                      |
| 390: card facts stay; no file input, no Remove                          | Facts and status stay; no choose, replace, remove or retry                      | match: design Responsive and accessibility (narrow is read-only)                           |

App elements the reference lacks, because it uploads no file: progress bar with bytes sent, "Cancel
upload", "Try again", "Upload the file again", the server code or storage status, the server's
retry-after wait, the image-reference recording and the question before leaving during an upload
(deviation: design states 2 and 4 require a real upload: "reject before upload", then a scan).

Fixed after the review of the first build: refusals are read from the error code; a wait the server
asks for is shown instead of an inert "Try again"; a slow scan is a warning, not an error; the group
takes the app focus ring and is described by its field error; cancel, removal, extraction failure and
a failed image record are announced; byte counts have plurals.

States rendered at 1440 light and, without the dialogs, at 390, in `vi` and `en`, with no axe
violation and no page overflow: empty, oversized, unsupported type, uploading, upload refused and
blocked, quota, denied, kind disabled, rate limited, storage unavailable, scanning, rejected,
extraction failed, image reference, document ready; the remove and leave questions.

Harness gap, not rendered in a browser: the policy loading, failed or all kinds off; an empty file;
preparing, confirming and cancelling; a stalled transfer; a slow scan; a failed image record; an
image recorded under another feature node; dark theme. Unit tests drive the empty file, the stalled
transfer, the slow scan and the image record retry; nothing is claimed for the rest.

UX rules (`ui-ux-pro-max`) checked: `color-contrast`, `horizontal-scroll` (axe and overflow above);
`focus-states`, `keyboard-nav`, `escape-routes`, `confirmation-dialogs` (keyboard tests);
`aria-live-errors`, `error-placement`, `error-recovery`, `loading-states`, `destructive-emphasis`,
`color-not-only`, `number-formatting` (unit tests and code-read).

## UX rules applied

`ui-ux-pro-max` rule ids checked against the evidence above; other categories were not assessed.

- `color-contrast`, `form-labels`, `horizontal-scroll`: the axe and overflow results of the review
  pass.
- `keyboard-nav`, `focus-states`, `escape-routes`, `confirmation-dialogs`: keyboard walk at 1440;
  both dialogs start on the safe button, trap focus, close on Escape and return focus.
- `long-token-wrapping`: hostile markup, URLs and very long words wrap without breaking the layout.
- `icon-context`: the added icons are hidden from the accessibility tree and sit beside visible text
  (code-read).
- `color-not-only`: each progress step carries a text state (code-read).
- `loading-buttons`, `error-recovery`: Cancel is disabled while in flight and during a server
  `Retry-After`; a failed read offers a retry (unit tests).
- `touch-target-size`: one miss at 390, the "Show full" button (tracked above).
