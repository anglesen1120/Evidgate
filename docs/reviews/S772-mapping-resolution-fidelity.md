# Mapping resolution: fidelity against prototype page 26

App screen: `apps/web/src/app/features/catalog/mappings/`. Prototype renders: page 26, all states, 1440 and 390.
The app was rendered with the fixtures build at 390, 768 and 1440 px, light and dark, vi and en.
Classes: **match**, **contract** (the API has no such data or filter), **system** (the shared app component or
shell wins), **deviation** (chosen here, needs an owner decision id).

## Page

| Prototype element | App | Class |
| --- | --- | --- |
| Title "Mapping resolution" | Page header with title and description | match |
| Subtitle `run · report · evidence` | Plain description of the screen | contract |
| KPI strip: unresolved count, producer, report, frozen evidence | Not shown | contract |
| Shell, breadcrumb, switchers | App shell | system |
| "Mapping queue" card and table caption | "Imported identities" card and caption | match |
| State filter "All unresolved / Unmapped / Conflicted / Resolved history" | Unmapped (default) / Conflicted / Decided, kept in `?state=` | contract (one state per read) |
| Columns identity, state, suggested case, actions | Same, plus producer | match; producer moved from the KPI strip |
| Mapping id under the name | Reported suite under the name; id in the dialog | deviation |
| Two candidate ids on a conflicted row | One suggested id, or "No suggested case" | contract |
| "View" text button | Shared row icon action with a contextual name | system |
| Previous / Next, "no further cursor" | Shared table pager | system |
| (none) | "Test catalog" link, later-imports note, linked-row pill, link-not-on-page notice | added |

## Dialog

| Prototype element | App | Class |
| --- | --- | --- |
| Title is the identity, id beneath | Task title, name beneath (two lines at most), id in the facts | system |
| Header and footer Close buttons | Footer Close and Escape | system |
| Producer / suite | Separate producer and suite facts | match |
| Original result, frozen revision, run / report, raw digest | First-seen run and recorded time only | contract |
| Red note on the original result | Note that a binding applies to later imports only | contract (no result in the response) |
| "Open report comparison" link | Not shown | contract |
| "Test catalog" link in the dialog | On the page, not in the dialog | deviation |
| Candidate cases with revision | Filterable list of the project's loaded cases, "Load more", suggestion marked and preselected | contract |
| "Dismiss mapping" then "Cancel / Confirm preview" | "Dismiss identity", then "Keep identity" or a destructive confirm | match |
| "Resolve mapping" | "Bind to case" | match |

## States

| Prototype state | App | Class |
| --- | --- | --- |
| loading, error + retry, denied, missing, limited | Shared request states | system |
| empty | One empty state per filter, none reads as a passing result | match |
| filtered + "Clear filters" | Covered by the per-filter empty state; the select is the way back | deviation |
| expired | Global sign-in handling | system |
| conflict (412 example) | Not applicable; the contract answers 409 | contract |
| guard 409 | Refusal in the dialog, list read again, actions disabled | match |
| pending | Buttons busy and disabled, status line | match |
| unavail (proposed case) | "The suggested case could not be read", nothing selected | match |
| pickerload, pickerempty, pickererror | Same three in the case picker | match |
| mapped (server history) | "Decided" filter; a bound row opens read only | match |
| long names | Truncated in the table, wrapped in the dialog | match |
| 390 px | Records layout, read only with the desktop-required notice | system |
