# Screen 43 (generation): fidelity and state check

Reference: `docs/design/web-ui/output/43-generation/evidgate-generation.html`, rendered in a browser
(source not read) and compared with `design/web/authoring-generation.md`. App: fixtures build of
`apps/web`, live measurement. No screenshots are committed.

Verdicts: **match**, **fixed** (changed on this branch), **deviation** (with what decides it),
**tracked** (a row or task that receives it). "Diff row" is the carried row "Generation screen differs
from the reference page (S742)" in `docs/status-carried.md`.

## Elements

| Area       | Reference element                                               | App                                                                     | Verdict                                                                                                                                                |
| ---------- | --------------------------------------------------------------- | ----------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Header     | Title and description                                           | Same                                                                    | match                                                                                                                                                  |
| Header     | `G1 · Generation` phase badge                                   | None                                                                    | tracked: diff row                                                                                                                                      |
| Header     | AI settings and Manual authoring buttons with icons             | Buttons had no icons                                                    | fixed (`navSliders`, `lucidePencil`)                                                                                                                   |
| Header     | Meta line: project, key, settings version, period, link         | Project name and settings-version link                                  | tracked: diff row (the key is in `ProjectDto` as `slug` / `case_prefix`; the period is not in any read this screen makes)                              |
| Banner     | "AI output stays unreviewed" alert with info icon               | Alert had no icon; title was an oversized `h2`                          | fixed (title, `lucideInfo`)                                                                                                                            |
| Banner     | Local-data badge                                                | None                                                                    | deviation: design-catalogue chrome, not product content                                                                                                |
| Navigation | Five-step summary stepper with sublabels, above the tabs        | Numbered tabs 1-5 only                                                  | deviation: design Regions row 4 makes the navigator in-page tabs                                                                                       |
| Narrow     | Desktop-required notice, step select                            | Same (`app-desktop-required-notice`, `#generation-step`)                | match                                                                                                                                                  |
| Input      | Requirement card, textarea, character count                     | Same                                                                    | match                                                                                                                                                  |
| Input      | Feature node control                                            | Select had no placeholder; a bidi title could reorder the shown ID      | fixed (placeholder; format characters shown escaped)                                                                                                   |
| Input      | Attachment input, attachment card, extraction and scan states   | None                                                                    | tracked: carried row "Generation screen has no attachment input (S742)"                                                                                |
| Input      | "Analyse requirement" with sparkle icon                         | No icon; `hlm-icon` has no sparkle glyph                                | tracked: diff row                                                                                                                                      |
| Input      | Scope card (project, settings, estimate, balance)               | Same; the `dl` held a `p` (axe `definition-list`)                       | fixed                                                                                                                                                  |
| Input      | Empty input: action disabled                                    | Enabled; submit shows a linked error summary                            | deviation: UI36 (authoritative submit validation)                                                                                                      |
| Input      | Role-profile selector, run note                                 | None; the platform `qa` seed profile is looked up                       | tracked: 13.2.2-T6 (selector delta named in the design header)                                                                                         |
| Estimate   | Cost, balance, cache reason                                     | Same                                                                    | match                                                                                                                                                  |
| Estimate   | Credit meter `12 / 2 000` with bar                              | Numbers only                                                            | deviation: the estimate supplies no cap, and design Invariants forbid a guessed fill                                                                   |
| Estimate   | "Before every AI action" card, usage warning and link           | Opt-in, grant and blocked sentences; usage link needs `usage:read`      | match                                                                                                                                                  |
| Estimate   | Confirmation dialog                                             | Cancel focused first, Escape returns to the opener                      | match                                                                                                                                                  |
| Progress   | Stage strip, state line, red Cancel                             | Four steps, state line, Cancel                                          | match (the design asks for a four-step strip and no percentage)                                                                                        |
| Review     | Amber review boundary with pending-changes link                 | Same                                                                    | match                                                                                                                                                  |
| Review     | Suggestion card with Comment, Merge, Split, Delete              | Card with "Queue changes" opening the shared checklist review tab       | deviation: design state 14 queues the operations to page 42; the queued-operation component is reused                                                  |
| Review     | Checkbox named after its suggestion                             | Checkbox had no accessible name (axe `button-name`)                     | fixed                                                                                                                                                  |
| Review     | Provenance                                                      | Raw refs with `id: null` and full hashes; no input hash                 | fixed: one labelled line per returned value, hash chips with copy, input hash row                                                                      |
| Review     | Role profile name                                               | Seed code                                                               | fixed: template profile name and version                                                                                                               |
| Cases      | Green "approved, revision av-13" banner                         | Picker of applied items, then accept result with names and versions     | deviation: the generation response carries no authoring revision (contract wins over the mockup)                                                       |
| Cases      | All-success and partial panels                                  | All-success only                                                        | tracked: carried row "Generation shows no partial result (S742)"                                                                                       |
| Cases      | Preview table                                                   | Draft cards with precondition and paired steps, link to the case editor | tracked: diff row                                                                                                                                      |

App elements the reference lacks: run record (deviation: design state 14 asks for provenance),
per-draft priority warning (deviation: 13.3.1-AC11 flags an unmatched priority, carried as
`priority_flagged`), reload after a 412 (deviation: design Invariants ask for an explicit reload).

## Cosmetic drift and known limits

| Item                                                                              | Verdict                                                  |
| --------------------------------------------------------------------------------- | -------------------------------------------------------- |
| "Priority:" label on draft cards is larger than the status pills and sits lower   | tracked: diff row                                        |
| Read-only requirement box looks editable and keeps the text cursor                | tracked: diff row                                        |
| Run record shows raw `default` / `seed` source values, "ID" unavailable next to 0 | tracked: diff row                                        |
| Estimate tab without input shows the heavy "AI generation cannot proceed" heading | tracked: diff row                                        |
| At 390 px the two stacked banners push the stage far down                         | tracked: diff row                                        |
| Shared "Show full" button is 32 px high below 768 px with a fine pointer          | tracked: diff row (44 px on coarse pointers)             |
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
