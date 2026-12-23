# Operator console, AI settings: fidelity and state check

Reference: `docs/design/console/03-ai-settings.html` and `docs/design/console/README.md`. App:
`npm run build:console`, served under the CSP template by `apps/web/e2e/console/serve-console.mjs`
with a mocked operator API. Both sides were rendered at 1440 and 390; the app also in vi and en,
light and dark. Screenshots are local and not committed: `.local/s756-console-ai/prototype/` and
`.local/s756-console-ai/app/`, at the repository root. Data, names and dates are not compared.
Accepted S755 deviations (`S755-console-fidelity.md`) still apply.

Verdicts: **match**, **deviation** (with what decides it), **added** (required by the server contract,
the README or a coordinator decision, not drawn), **out of scope** (G2).

## Elements

| Area        | Element                                                    | 1440            | 390               | Verdict                                                                                                                                                          |
| ----------- | ---------------------------------------------------------- | --------------- | ----------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Shell       | Brand, session facts, language, theme, sign out, skip link | Drawn places    | "Menu" disclosure | match (shell unchanged)                                                                                                                                          |
| Shell       | Navigation entry "AI settings" with current marker         | Rail            | In "Menu"         | match                                                                                                                                                            |
| Shell       | Plans, tenants, runner entries                             | Absent          | Absent            | out of scope                                                                                                                                                     |
| Page head   | Title                                                      | 28 px           | 22 px             | match; size is UI45                                                                                                                                              |
| Page head   | G1 badge and "later:" marks, also on the switch panel      | Absent          | Absent            | deviation: S755                                                                                                                                                  |
| Page head   | Lead                                                       | Rewritten       | Rewritten         | deviation: the drawn text says the server has none of the data, which is false now; "applies to every organization" is kept                                      |
| Layout      | Provider and cap panels, then the switch panel             | Two columns     | One column        | match                                                                                                                                                            |
| Provider    | Panel heading                                              | 16/24           | 16/24             | match (shared Helm card title, tracked by S755)                                                                                                                  |
| Provider    | Provider fact                                              | Present         | Present           | match; the provider host the server reports is shown under it (added); "None installed" and offline adapter variants added                                       |
| Provider    | Revision fact                                              | Present         | Present           | match; "None yet" cannot happen: the first read stores revision 1                                                                                                |
| Provider    | One "Model" select                                         | Two selects     | Two selects       | deviation: the server has a small and a large model                                                                                                              |
| Provider    | Model hint                                                 | Under large     | Under large       | match without the open-item id                                                                                                                                   |
| Provider    | "Value in use: from ..." under each model and the cap      | Present         | Present           | added: the server names where the value in use comes from                                                                                                        |
| Provider    | API key label, status line, empty password input, hint     | Drawn order     | Drawn order       | match; "supplied by the deployment" and the hint for an absent key are added                                                                                     |
| Provider    | Publish button, end aligned                                | 32 px           | 44 px             | deviation: UI45 (drawn 44 px at both widths)                                                                                                                     |
| Cap         | Heading, label, number input, hint, Save cap               | Drawn order     | Drawn order       | match without the open-item id; the input takes whole numbers from 0                                                                                             |
| Cap         | Warning while AI calls are refused over the cap            | Present         | Present           | match for a cap of 0; the heading states the cause, "AI calls are refused: the cap is 0"                                                                         |
| Cap         | "No daily ceiling" information                             | Present         | Present           | added: the server reports no ceiling only while no paid provider is installed                                                                                    |
| Cap         | "You can lower the cap ..." note                           | Without billing | Without billing   | added: `permissions.can_raise_cap`                                                                                                                               |
| Switch      | Heading, platform mode, "unavailable" hint                 | Present         | Present           | match; "Never set" as drawn                                                                                                                                      |
| Switch      | "Set by" operator (last 4)                                 | Present         | Present           | added: `system_switch.set_by`; absent while never set                                                                                                            |
| Switch      | "Last changed" time                                        | Present         | Present           | added                                                                                                                                                            |
| Switch      | Stop AI (destructive) or Restore AI (primary)              | Present         | Present           | match; "This account may not stop or restore AI." added for a missing permission                                                                                 |
| Switch      | Disabled "Revision history" button and its hint            | Absent          | Absent            | deviation: the server keeps no switch history to list                                                                                                            |
| Revisions   | Active revision facts and history, models and cap          | Full width      | Labelled rows     | added: the 02 page composition, one block per settings group                                                                                                     |
| Stop dialog | Title, consequence, reason, hint, Cancel, Stop AI          | Centred         | Full width        | match; Cancel holds focus                                                                                                                                        |
| Restore     | Two modes, none preselected, hint, reason, buttons         | Centred         | Full width        | match; `enabled` is disabled with a reason when the server cannot enable (added)                                                                                 |
| Restore     | Reason label                                               | As stop dialog  | As stop dialog    | deviation: the length limit and the "do not paste keys" hint apply to both commands                                                                              |
| Consent     | Alertdialog before a publish that carries a key            | Centred         | Full width        | added: coordinator decision (UI33); Cancel holds focus, nothing is sent before confirm                                                                           |
| Cap dialog  | Alertdialog before a cap save that changes the value       | Centred         | Full width        | added: not drawn by the design; coordinator decision, the console cannot raise a cap again; names the old and new value, and for 0 that every AI call is refused |
| Prototype   | "Prototype state" control                                  | Absent          | Absent            | deviation: not product content                                                                                                                                   |

## States

Paths: `prototype/<state>-<width>.png` and `app/ai-<state>-<width>.png`.

| State (prototype) | 1440      | 390       | Note                                                                                                            |
| ----------------- | --------- | --------- | --------------------------------------------------------------------------------------------------------------- |
| default           | match     | match     |                                                                                                                 |
| loading           | deviation | deviation | UI42 shared loading pattern                                                                                     |
| empty             | match     | match     | Models show the deployment's values; a paid provider with no configured ceiling is a cap of 0; mode "Never set" |
| error             | match     | match     | Shared load-failure view; a failed cap or model read keeps the other panel usable (added)                       |
| success           | match     | match     | Banner heading takes focus                                                                                      |
| success-cap       | deviation | deviation | Banner sits in the cap column and names the new cap                                                             |
| invalid           | match     | match     | Error summary (UI36) and field error                                                                            |
| stale             | match     | match     | Comparison panel; the typed key is discarded and said so; nothing is sent again                                 |
| stale-current     | match     | match     |                                                                                                                 |
| stale-kept        | match     | match     |                                                                                                                 |
| stale-published   | match     | match     |                                                                                                                 |
| refused           | deviation | deviation | In the cap column, so the other panels stay plainly usable; Save cap stays enabled because lowering works       |
| expired           | match     | match     | Sign-in page                                                                                                    |
| reauth            | match     | match     | Asked at the click, before any consent; focus on Cancel, returned to Publish                                    |
| reauth-command    | match     | match     | Same for stop and restore; focus returns to the switch button                                                   |
| stopped           | match     | match     | Banner names the operator and the reason on separate lines; the panel adds the time                             |
| shadow            | match     | match     |                                                                                                                 |
| confirm-disable   | match     | match     |                                                                                                                 |
| confirm-restore   | match     | match     |                                                                                                                 |

States the prototype does not draw, covered by `e2e/console/ai-states.ts`: consent, cap confirmation, no model catalog
(models read-only, key still publishable), no paid provider (no daily
ceiling), applied model outside the catalog, restore that cannot
enable, stopped by command, restored, switch changed before the command, unanswered switch command.

## Not provided by the server

| Drawn or implied                     | What `GET /internal/operator/ai` gives | Shown instead                          |
| ------------------------------------ | -------------------------------------- | -------------------------------------- |
| Revision history of the switch       | No history                             | Nothing                                |
| Today's spend (not drawn on page 03) | No spend figure                        | The hint that a new cap does not reset |

## Behaviour checked (`e2e/console/ai.spec.ts`)

Consent cancel and Escape send nothing; so do those of the cap dialog, which hands focus back to Save cap; a typed key is absent from the markup, input values, address
and browser storage once the field is taken; after a 412 the key is empty and nothing is sent again; a
refused cap raise leaves the other panels usable; a stale restore does not enable; an old sign-in asks
for a new one before any consent or command dialog.

## UX checklist notes (`ui-ux-pro-max`; the approved prototype and project rules win)

| Rule                   | Note                                                                                                                     |
| ---------------------- | ------------------------------------------------------------------------------------------------------------------------ |
| `confirmation-dialogs` | A new key, a new cap, stopping and restoring are confirmed; a model change alone is not.                                 |
| `password-toggle`      | No show/hide control: none is drawn and the key is write-only.                                                           |
| `readable-font-size`   | Inputs are 14 px at 390 (project type scale, UI45).                                                                      |
| `number-formatting`    | The cap is typed and read as integer micro-units, as drawn; grouping or a currency reading would need an owner decision. |
