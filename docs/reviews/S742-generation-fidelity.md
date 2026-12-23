# Screen 43 (generation): fidelity and state check

Reference: `docs/design/web-ui/output/43-generation/evidgate-generation.html`, rendered in a browser
(source not read) and compared with `design/web/authoring-generation.md`. App: fixtures build of
`apps/web`, live measurement. No screenshots are committed.

Verdicts: **match**, **fixed** (changed in this pass), **deviation** (with the reason), **open**.

## Elements

| Area       | Reference element                                               | App                                                                     | Verdict                                                                                                                                                                                        |
| ---------- | --------------------------------------------------------------- | ----------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Header     | Title and description                                           | Same                                                                    | match                                                                                                                                                                                          |
| Header     | `G1 · Generation` phase badge                                   | None                                                                    | deviation: design-catalogue phase label; app page headers carry none. No decision recorded                                                                                                     |
| Header     | AI settings and Manual authoring buttons with icons             | Buttons had no icons                                                    | fixed (`navSliders`, `lucidePencil`)                                                                                                                                                           |
| Header     | Meta line: project, key, settings version, period, link         | Project name and settings-version link                                  | match on presentation (muted line with link). Open: `ProjectDto` has `slug` and `case_prefix`, which the reference shows and the app does not; the period is not in any read this screen makes |
| Banner     | "AI output stays unreviewed" alert, info icon, local-data badge | Alert without icon; title was an oversized `h2`                         | title fixed. Open, fixable now: the info icon is missing (`lucideInfo` exists in `hlm-icon`). The local-data badge is catalogue chrome                                                         |
| Navigation | Five-step summary stepper with sublabels, above the tabs        | Numbered tabs 1-5 only                                                  | deviation: design section 2 row 4 makes the navigator in-page tabs                                                                                                                             |
| Narrow     | Desktop-required notice, step select                            | Same (`app-desktop-required-notice`, `#generation-step`)                | match                                                                                                                                                                                          |
| Input      | Requirement card, textarea, character count                     | Same                                                                    | match                                                                                                                                                                                          |
| Input      | Feature node control                                            | Select had no placeholder                                               | fixed ("Select a feature node")                                                                                                                                                                |
| Input      | Attachment input, attachment card, extraction and scan states   | None                                                                    | deviation: a browser session cannot upload an intake document; not built                                                                                                                       |
| Input      | "Analyse requirement" with sparkle icon                         | No icon                                                                 | open: `hlm-icon` has no sparkle glyph; the only one is inside the shell                                                                                                                        |
| Input      | Scope card (project, settings, estimate, balance)               | Same; the `dl` held a `p` (axe `definition-list`)                       | fixed                                                                                                                                                                                          |
| Input      | Empty input: action disabled                                    | Enabled; submit shows a linked error summary                            | deviation: UI36 (authoritative submit validation)                                                                                                                                              |
| Input      | Role-profile selector, run note                                 | None                                                                    | deviation: platform seed profile is looked up; not built                                                                                                                                       |
| Estimate   | Cost, balance, cache reason                                     | Same                                                                    | match                                                                                                                                                                                          |
| Estimate   | Credit meter `12 / 2 000` with bar                              | Numbers only                                                            | deviation: the estimate supplies no cap, and the design forbids a guessed fill                                                                                                                 |
| Estimate   | "Before every AI action" card, usage warning and link           | Opt-in, grant and blocked sentences; usage link needs `usage:read`      | match                                                                                                                                                                                          |
| Estimate   | Confirmation dialog                                             | Cancel focused first, Escape returns to the opener                      | match                                                                                                                                                                                          |
| Progress   | Stage strip, state line, red Cancel                             | Four steps, state line, Cancel                                          | match (the design asks for a four-step strip and no percentage)                                                                                                                                |
| Review     | Amber review boundary with pending-changes link                 | Same                                                                    | match                                                                                                                                                                                          |
| Review     | Suggestion card with Comment, Merge, Split, Delete              | Card with "Queue changes" opening the shared checklist review tab       | deviation: reuses the existing queued-operation component                                                                                                                                      |
| Review     | Checkbox named after its suggestion                             | Checkbox had no accessible name (axe `button-name`)                     | fixed                                                                                                                                                                                          |
| Review     | Provenance                                                      | Raw refs with `id: null` and full hashes; no input hash                 | fixed: one labelled line per returned value, hash chips with copy, input hash row                                                                                                              |
| Review     | Role profile name                                               | Seed code                                                               | fixed: template profile name and version                                                                                                                                                       |
| Cases      | Green "approved, revision av-13" banner                         | Picker of applied items, then accept result with names and versions     | deviation: the generation response carries no authoring revision                                                                                                                               |
| Cases      | All-success and partial panels                                  | All-success only                                                        | deviation: the server validates output all-or-nothing                                                                                                                                          |
| Cases      | Preview table                                                   | Draft cards with precondition and paired steps, link to the case editor | deviation: same content, cards also serve 390 px. No decision recorded                                                                                                                         |

Not in the reference: run record (provenance block), per-draft priority warning, reload action after a 412.

## States and widths

Every row below had no page overflow and no axe violation after the fixes. Dark unless said.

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

360 px: input, review, cases, blocked, running, hostile (no overflow, no axe violation).
Input, estimate, progress, review and cases at 1440: light and dark, `vi` and `en`. `en` at 360:
input and review.
Focus rings: every focusable element in the input and review stages shows one.

## Open

- The shared `app-copyable-identifier` "Show full" button is 32 px high below 768 px with a fine
  pointer (44 px on coarse pointers).
- A reader opens the screen by URL, but the breadcrumb omits "Generate tests" (the nav entry needs
  `authoring:generate`).
- Attachment, extraction and partial-generation states are not built.
