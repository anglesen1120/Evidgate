# Role profiles (generation selector, run note, provenance, profile screens): fidelity and state check

Reference: pages `docs/design/web-ui/output/43-generation` and `44-ai-settings` draw no role-profile
selector, run note, pinned-profile line, profile list, editor or history, so no row below is matched
against a drawn element. Each row names the design section that decides it. "Settings design" is
`docs/design/web/authoring-ai-settings.md`; "Generation design" is
`docs/design/web/authoring-generation.md`. App: fixtures build of `apps/web`. No screenshots are
committed.

Verdicts: **match** (follows the deciding section), **deviation** (with what decides it). A
"proposed default" is a decision of this task that the owner has yet to review.

## Elements

| Area           | Element                                                        | App, 1440                                                          | App, 390                                        | Deciding source and verdict                                                                                                            |
| -------------- | -------------------------------------------------------------- | ------------------------------------------------------------------ | ----------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------- |
| Selector       | Place                                                          | "How the generator writes" card in the estimate stage              | Same, disabled                                  | match: Generation design, Role-profile selector; Settings design, Regions row 7 (selector stays in the generation flow)                |
| Selector       | Choices: custom profiles, then platform seeds, with version    | Name, version and source in each option; seeds also name language  | Same, disabled                                  | match: Generation design, Role-profile selector                                                                                        |
| Selector       | "Platform default prompt" choice                               | Preselected; no `role_profile_ref` is sent                         | Same                                            | deviation from "required before any AI action": the server field is optional; proposed default, never a silently picked seed           |
| Selector       | Retired or removed choice                                      | Stays visible, marked, blocks the estimate; no substitute          | Same                                            | match: Generation design, Role-profile selector                                                                                        |
| Selector       | Loading, empty, unreadable, error, newer version, manage link  | Inline in the card                                                 | Same                                            | match: Generation design, selector states                                                                                              |
| Selector       | Refusal of the chosen profile                                  | Field error and blocked stage; no "remove it before sending" line  | Not reachable (read-only)                       | match: Generation design (each reason is an explained field error)                                                                     |
| Run note       | Optional field with code-point counter, 500 limit              | Disabled until a profile is chosen, with the reason                | Read-only                                       | match: Generation design, Role-profile selector; Responsive notes                                                                      |
| Run note       | Retention                                                      | Not in URL or storage; cleared when the run is accepted            | n/a                                             | deviation: none drawn; proposed default                                                                                                |
| Estimate       | Changed profile or note after an estimate                      | A new estimate and confirmation are required                       | n/a                                             | match: Generation design, preflight (the request is what was confirmed)                                                                |
| Provenance     | Pinned profile in the estimate facts and the run record | Facts: name, version, source. Record: ID, version, source, content hash | Same, stacked                                   | match: Generation design, Invariants ("Provenance is server-pinned and read-only"); Open points, last selector row                     |
| AI settings    | "Role profiles" link                                           | One link to the sibling destination                                | Same                                            | match: Settings design, v2 pages and Regions row 7                                                                                     |
| List           | Back link, title, "New profile"                                | Primary button in the header; disabled with a reason for a reader  | No "New profile"; desktop-required notice       | match: Settings design, Regions row 7; states ("create/clone/save disabled without `project:write`"); Generation design, Responsive    |
| List           | Custom profiles with status, keyset pager, empty state         | Table with pager                                                   | Stacked rows                                    | match: Settings design, Regions row 7 and Role-profile delta states                                                                    |
| List           | Read-only platform templates with Clone                        | Cards; a refusal names the refused template above the cards        | Cards without Clone                             | match: Settings design, Regions row 7 (A3: never edit a seed body)                                                                     |
| Editor         | Field order                                                    | Name, description, language, kinds, instructions, save reason      | Read-only facts instead of the form             | match: Settings design, Regions row 7; narrow read-only follows Settings design, Responsive notes                                      |
| Editor         | Required marks, counters, error summary                        | Note plus "(required)" on name, language and kinds                 | n/a (no form)                                   | match: `docs/engineering/ui-rules.md` UI34 (required-field note and marker); Settings design, count and limit rules                                          |
| Editor         | Status of a retired profile                                    | "Retired" badge beside the title and in "Current version"          | Same                                            | match: Settings design, retirement states                                                                                              |
| Editor         | Reader without `project:write`                                 | Reason at the top of the form; fields read-only, Save disabled     | Read-only facts                                 | match: Settings design, Shared request states ("keeps the form readable and Save explained-disabled")                                  |
| Editor         | "Current version" card and Retire / Reactivate                 | Version facts and one outline button                               | Facts only                                      | match: Settings design, Regions row 7 (explicit confirmation)                                                                          |
| Editor         | Form layout                                                    | One column                                                         | One column                                      | deviation: none drawn; follows the AI settings form                                                                                    |
| History        | Newest-first versions, view one, compare two                   | Table with View, Select and Compare; the selection is outlined     | Stacked rows                                    | match: Settings design, Regions rows 5 and 7                                                                                           |
| Dialogs        | Retire, reactivate                                             | Cancel focused; focus returns to the button                        | Not offered (read-only)                         | match: Settings design, Regions row 7                                                                                                  |
| Dialogs        | Leave with unsaved text (also on project or organization switch) | Stay keeps the draft and the project it was opened in              | Same when a draft was kept from a wider window  | match: Settings design, Shared request states (the in-memory draft is retained)                                                        |
| Dialogs        | 412 conflict                                                   | Shared conflict dialog; draft kept, explicit reload, status notice | Not reachable (read-only)                       | match: Settings design, Role-profile delta states (412 with explicit Reload)                                                           |
| Dialogs        | Empty body between header and footer dividers                  | Present in the three confirm dialogs                               | Present                                         | tracked: carried row "Confirm dialogs without a body draw two dividers (S743)"                                                                           |

No base prompt, model, schema, permission or consent control exists on any of these screens
(Settings design, Regions row 7).

## States and widths

Independent UI review at `012e36e4a`: 8 combinations of width (1440, 390), theme and language on the
main screens, no axe violation (WCAG 2.2 AA tags), no overflow at 320, no control under 24 px at 1440
or 44 px at 390. `e2e/shell/role-profiles*.spec.ts` run axe and the overflow check at both widths on
the states they reach.

Changed after that review: rendered again at 1440 light `en`: retired badge, required marks and
error summary, history selection. Covered by unit tests only, not rendered again: language field
invalid style, the reader's notice position, the refused-clone line, the conflict notice role, the
generation blocked sentence for a profile refusal.

## UX rules applied

`ui-ux-pro-max` ids checked against the evidence above; other categories were not assessed:
`color-contrast`, `horizontal-scroll`, `touch-target-size` (axe and measurements);
`keyboard-nav`, `focus-states`, `escape-routes`, `confirmation-dialogs` (keyboard tests);
`form-labels`, `error-placement`, `error-recovery`, `color-not-only` (unit tests and the review).
