# Mapping resolution: fidelity against prototype page 26

App screen: `apps/web/src/app/features/catalog/mappings/`.

Screenshots are **local and not committed** (`.local/` is git-ignored):

- app: `.local/s772-fidelity/app/mapping-<state>-<width>.png` (en, light; `-vi` and `-dark` variants where named);
- prototype: `.local/s772-fidelity/prototype/26-*.png`.

`{w}` stands for both `1440` and `390`. The app was rendered with the fixtures build. Loading, picker,
submitting, busy, unconfirmed and other-refusal states were forced through a temporary fixture override in a
throwaway checkout.

Classes: **match**, **contract** (the API has no such data or filter), **system** (the shared app component or
shell wins), **task** (the task allows the difference), **added** (not in the prototype).

The prototype facts the API does not serve are tracked by the carried row "Mapping screen lacks prototype facts
the contract does not serve". The picker filtering loaded pages only is decision D-S772-Q3
(`plans/features/09-web-ui/09.2.1-onboarding-wizard-acceptance-a-new-tenant.md`).

## Page

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| Title "Mapping resolution" | Page header with title and description | match | `list-unmapped-{w}` |
| Subtitle `run · report · evidence` | Plain description of the screen | contract | `list-unmapped-{w}` |
| KPI strip: unresolved, producer, report, frozen evidence | Not shown | contract | `list-unmapped-{w}` |
| Shell, breadcrumb, switchers | App shell | system | `list-unmapped-{w}` |
| "Mapping queue" card and table caption | "Imported identities" card and caption | match | `list-unmapped-{w}` |
| State filter with "All unresolved" and "Resolved history" | Unmapped (default) / Conflicted / Decided, kept in `?state=` | contract | `list-conflicted-{w}`, `list-decided-{w}` |
| Columns identity, state, suggested case, actions | Same, plus producer | match | `list-unmapped-{w}` |
| Mapping id under the name | Reported suite and mapping id under the name | match | `list-unmapped-{w}` |
| "Read-only: case:write is required to resolve or dismiss a mapping." | The same sentence under the list | match | `readonly-list-{w}` |
| Two candidate ids on a conflicted row | One suggested id, or "No suggested case" | contract | `list-conflicted-{w}` |
| "View" text button | Shared row icon action with a contextual name | system | `list-unmapped-{w}` |
| Previous / Next, "no further cursor" | Shared table pager | system | `page-first-{w}`, `page-next-{w}` |
| (none) | "Test catalog" link, later-imports note | added | `list-unmapped-{w}` |
| (none) | `?id=` row marker and link-not-on-page notice | added | `id-highlighted-{w}`, `id-not-on-page-{w}` |
| (none) | A later page emptied by decisions says "No identities on this page" | added | unit spec only, not captured |

## Dialog

| Prototype element | App | Class | Screenshot |
| --- | --- | --- | --- |
| View of an unmapped row (`26-dialog-view-{w}`) | Facts, picker and decisions | match | `dialog-preselected-{w}` |
| View of a conflicted row (`26-dialog-view-map-63-{w}`) | Same dialog, nothing preselected | contract | `dialog-conflicted-row-{w}` |
| View of a mapped row (`26-dialog-view-map-64-{w}`) | Read only facts with the bound case | match | `dialog-view-{w}` |
| Decision confirmation (`26-bind-{w}`) | "Bind to case" sends on one press; only "Dismiss identity" asks first, in an alert dialog with "Keep identity" focused | task | `dialog-dismiss-confirm-1440` |
| Title is the identity, id beneath | Task title, name beneath (two lines at most), id in the facts | system | `dialog-long-names-{w}` |
| Header and footer Close buttons | Footer Close and Escape | system | `dialog-view-{w}` |
| Producer / suite | Separate producer and suite facts | match | `dialog-preselected-{w}` |
| Original result, frozen revision, run / report, raw digest | First-seen run and recorded time only | contract | `dialog-preselected-{w}` |
| Red note on the original result | Note that a binding applies to later imports only | contract | `dialog-preselected-{w}` |
| "Open report comparison" link | Not shown | contract | `dialog-preselected-{w}` |
| "Test catalog" link in the dialog | "Test catalog" link under the facts | match | `dialog-preselected-{w}` |
| Candidate cases with revision | Filterable loaded cases (D-S772-Q3), "Load more", suggestion marked and preselected | contract | `picker-load-more-1440`, `picker-no-match-1440` |
| "Resolve mapping" / "Dismiss mapping" | "Bind to case" / "Dismiss identity" | match | `dialog-preselected-1440` |

## Prototype states

| Prototype state | App | Class | Screenshot |
| --- | --- | --- | --- |
| default | Unmapped queue | match | `list-unmapped-{w}` |
| loading | Shared table skeleton | system | `list-loading-{w}` |
| empty | One empty state per filter, none reads as a passing result | match | `empty-unmapped-{w}`, `empty-conflicted-{w}`, `empty-decided-{w}` |
| filtered + "Clear filters" | Per-filter empty state; "Clear filters" on the conflicted and decided ones returns to unmapped | match | `empty-conflicted-{w}`, `empty-decided-{w}` |
| readonly | Note under the list; in the dialog the decide controls are disabled with the reason | match | `readonly-list-{w}`, `dialog-readonly-1440` |
| error | Shared error state with retry | system | `load-error-{w}` |
| denied | Shared forbidden state | system | `forbidden-{w}` |
| missing | Shared not-found state | system | `not-found-{w}` |
| expired | Global sign-in handling | system | harness gap: not captured |
| limited | Shared rate-limit state | system | `rate-limited-{w}` |
| conflict (412 example) | Not applicable; the contract answers 409 | contract | `refusal-conflict-1440` |
| pending | Decision buttons and "Keep identity" disabled, status line in the dialog footer | match | `dialog-submitting-1440` |
| unavail (proposed case) | "The suggested case could not be read", nothing selected | match | `picker-suggestion-unavailable-1440` |
| pickerload | Loading line in the picker | match | `picker-loading-1440` |
| pickerempty | Empty text in the picker | match | `picker-empty-1440` |
| pickererror | Error with retry in the picker; no retry when the list is forbidden | match | `picker-error-1440`, `picker-forbidden-1440` |
| guard 409 | Refusal in the dialog, list read again, actions disabled | match | `refusal-conflict-1440` |
| mapped | "Decided" filter; a bound row opens read only | match | `list-decided-{w}`, `dialog-view-{w}` |
| long | Truncated in the table, wrapped in the dialog | match | `long-names-{w}`, `dialog-long-names-{w}` |

## State by width

"Read only" means the state cannot exist below 768 px: the dialog there has no picker or decision buttons.

| State | 1440 | 390 |
| --- | --- | --- |
| Unmapped list, conflicted, decided, loading | `list-{unmapped,conflicted,decided,loading}-1440` | `list-{unmapped,conflicted,decided,loading}-390` |
| Empty per filter | `empty-{unmapped,conflicted,decided}-1440` | `empty-{unmapped,conflicted,decided}-390` |
| Load error, forbidden, not found, rate limited | `{load-error,forbidden,not-found,rate-limited}-1440` | `{load-error,forbidden,not-found,rate-limited}-390` |
| First and next page | `page-{first,next}-1440` | `page-{first,next}-390` |
| Linked row, link not on page | `id-{highlighted,not-on-page}-1440` | `id-{highlighted,not-on-page}-390` |
| Long and markup names | `long-names-1440`, `dialog-long-names-1440` | `long-names-390`, `dialog-long-names-390` |
| Viewer without `case:write` | `readonly-list-1440`, `dialog-readonly-1440` | `readonly-list-390`, `dialog-readonly-390` |
| Dialog: view, preselected, conflicted row, dismissed row | `dialog-{view,preselected,conflicted-row,dismissed-row}-1440` | `dialog-{view,preselected,conflicted-row,dismissed-row}-390` |
| Picker: loading, empty, error, load more, no match, suggestion unavailable | `picker-{loading,empty,error,load-more,no-match,suggestion-unavailable}-1440` | read only |
| Dismiss confirm, submitting | `dialog-{dismiss-confirm,submitting}-1440` | read only |
| Refusals: conflict, case not found, not found, forbidden, rate limited, unavailable, unconfirmed, other | `refusal-{conflict,case-not-found,not-found,forbidden,rate-limited,unavailable,unconfirmed,other}-1440` | read only |
| Success notices | `notice-{bound,dismissed}-1440` | read only |
| Vietnamese: list, dialog | `{list-unmapped,dialog-preselected}-vi-1440` | `{list-unmapped,dialog-preselected}-vi-390` |
| Dark: list, dialog | `{list-unmapped,dialog-preselected}-dark-1440` | `{list-unmapped,dialog-preselected}-dark-390` |

## Visual defects

Screenshots show the state after the fix for rows marked fixed.

| Id | Severity | Defect | Status | Screenshot |
| --- | --- | --- | --- | --- |
| D1 | major | "Sending the decision" was below the fold behind the sticky footer | fixed: the line is in the footer | `dialog-submitting-1440` |
| D2 | major | Picker said "Searching all 0 cases." above its load error and on the empty picker | fixed: no count without loaded cases | `picker-error-1440`, `picker-empty-1440` |
| D3 | major | After a forbidden refusal the decide controls stayed enabled | fixed: disabled, with the reason | `refusal-forbidden-1440` |
| D4 | minor | Record cards put "Actions" between State and Producer | fixed: actions end the card; the label and icon layout is the shared records layout | `list-unmapped-390` |
| D5 | minor | "Desktop required" showed on states with nothing to decide | fixed: the page shows it only with a decidable row | `forbidden-390`, `empty-unmapped-390` |
| D6 | minor | Busy refusals nest a second card inside the refusal; the shared retry copy lacks punctuation | open: shared retry component | `refusal-rate-limited-1440`, `refusal-unavailable-1440` |
| D7 | minor | A viewer without `case:write` sees the same "Resolve" row icon | kept, as the task asks; the list now says it is read only | `readonly-list-1440` |

Not captured again after the last changes: `dialog-readonly-390`, the long-name dialogs, the picker loading,
no-match and suggestion-unavailable shots, the other refusals, the notices and the Vietnamese and dark
dialogs. Those dialogs predate the "Test catalog" link. New sentences show in English in the `-vi` shots until
their translations are added.

## UX guidance checked

`skill://ui-ux-pro-max`, `scripts/search.py`:

| Command | Applied | Rejected |
| --- | --- | --- |
| `"destructive action confirmation dialog" --domain ux -n 3` | Confirmation Dialogs (alert dialog before dismissal); Confirmation Messages (success notice) | none |
| `"empty state filter reset" --domain ux -n 3` | Empty States (message with an action) | Stacking Context, Chip Collection Reflow: nothing of the kind here |
| `"focus loss after content update" --domain ux -n 3` | Focus States (focus stays visible in the picker) | Content Jumping: no late media or badge; Focus Appearance: AAA only |
| `"dialog focus management" --stack angular -n 3` | No database match; followed repository rule UI33 | none |
