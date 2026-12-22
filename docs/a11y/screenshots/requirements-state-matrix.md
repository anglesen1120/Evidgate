# Requirements workspace: rendered state matrix

Build: `22e1e60d3c` fixtures build; the rows for N6, N9, N10, N11 and F26 were re-observed on `0c17f3396a`, and N12 and N13 (Chromium and WebKit) on `0c17f3396a` with their uncommitted fixes. Variants per state ("all 12"): 1440/1024/768 × light/dark × en/vi. "pass" = state reached and measured (no page or tree horizontal scroll, no unnamed dialog or select, no raw wire value) and no finding recorded for it; images were inspected by sample, not all 2076. Sample images: `requirements-*.jpg`.

| state | how reached | variants captured | result |
|---|---|---|---|
| list / default | list | all 12 | pass |
| list / loading | list · listRequirements=loading | all 12 | pass |
| list / empty | list · listRequirements=empty | all 12 | N7: tree and list repeat the same block |
| list / error | list · listRequirements=error | all 12 | N7: tree and list repeat the same block; N5: "1 sYou" no space |
| list / forbidden-api | list · listRequirements=forbidden | all 12 | N7: tree and list repeat the same block |
| list / not-found | list · listRequirements=not-found | all 12 | N7: tree and list repeat the same block |
| list / no-permission | list · listPermissions=settings-no-tab | all 12 | pass |
| list / read-only | list · listPermissions=limited | all 12 | pass |
| list / filtered-match | list · type "card" in search | all 12 | pass |
| list / filtered-empty | list · type "zzzz" in search | all 12 | pass |
| list / kind-select-open | list · open Kind select | all 12 | pass |
| list / row-hover | list · hover a row link | all 12 | pass |
| list / row-link-focus | list · keyboard focus a row link | all 12 | pass |
| list / view-button-focus | list · keyboard focus View | all 12 | pass |
| list / view-button-hover | list · hover View | all 12 | pass |
| list / search-focus | list · keyboard focus search | all 12 | pass |
| list / primary-hover | list · hover New requirement | all 12 | pass |
| list / primary-focus | list · keyboard focus New requirement | all 12 | pass |
| list / primary-active | list · press New requirement | all 12 | pass |
| list / refresh-stale | detail · save or revisit tab so the re-read fails | all 12 | pass |
| list / long-title | list · listRequirements=long-vi | all 12 | pass |
| list / same-title | list · listRequirements=same-title-different-ids | all 12 | pass |
| list / page-2 | list · press next page | all 12 | pass |
| view-dialog / ready | list · list, press View | all 12 | pass |
| view-dialog / loading | list · getRequirement=loading · list, press View | all 12 | pass |
| view-dialog / error | list · getRequirement=error · list, press View | all 12 | N5: "1 sYou" no space |
| view-dialog / not-found | list · getRequirement=not-found · list, press View | all 12 | pass |
| view-dialog / html-looking-text | list · getRequirement=html-looking-text · list, press View | all 12 | pass |
| view-dialog / 20k-body | list · getRequirement=20k-unicode · list, press View | all 12 | pass |
| tree / loading | list · listRequirements=loading | all 12 | pass |
| tree / empty | list · listRequirements=empty | all 12 | N7: tree and list repeat the same block |
| tree / error | list · listRequirements=error | all 12 | N7: tree and list repeat the same block; N5: "1 sYou" no space |
| tree / selected | detail · open a detail route | all 12 | pass |
| tree / focus-visible | list · keyboard focus and ArrowDown | all 12 | pass |
| tree / hover | list · hover a tree row | all 12 | pass |
| tree / collapsed | list · ArrowLeft on first row | all 12 | pass |
| tree / parent-outside-window | list · listRequirements=parent-outside-window | all 12 | pass |
| tree / load-more | list · listRequirements=page-2 · keyboard focus Load more | all 12 | pass |
| tree / long-title | list · listRequirements=long-vi | all 12 | pass |
| tree / expanded | list · press disclosure | all 12 | pass |
| tree / selected-child | detail · deep link a child | all 12 | pass |
| tree / forbidden | list · listRequirements=forbidden | all 12 | N7: tree and list repeat the same block |
| tree / not-found | list · listRequirements=not-found | all 12 | N7: tree and list repeat the same block |
| new / default | /new | all 12 | pass |
| new / child-of-selected | /new?parent=<id> | all 12 | pass |
| new / kind-select-open | /new · open Kind select | all 12 | pass |
| new / hint-open | /new · press field hint | all 12 | pass |
| new / title-focus | /new · keyboard focus Title | all 12 | pass |
| new / save-hover | /new · hover Save | all 12 | pass |
| new / save-focus | /new · keyboard focus Save | all 12 | pass |
| new / client-validation | /new · Save empty form | all 12 | pass |
| new / ref-pattern-error | /new · Save a bad external reference | all 12 | pass |
| new / server-validation-title | /new · createRequirement=validation-title · Save | all 12 | pass |
| new / server-validation-ref | /new · createRequirement=validation-ref · Save | all 12 | pass |
| new / parent-cycle | /new · createRequirement=parent-cycle · Save | all 12 | pass |
| new / body-too-large | /new · createRequirement=body-too-large · Save | all 12 | pass |
| new / retry-after | /new · createRequirement=retry-after · Save | all 12 | N5: "1 sYou" no space |
| new / forbidden-save | /new · createRequirement=forbidden · Save | all 12 | pass |
| new / saving | /new · latency=4000 · Save, slow response | all 12 | pass |
| new / success | /new · Save valid form | all 12 | pass |
| new / read-only | /new · listPermissions=limited | all 12 | pass |
| new / title-blur-empty | /new · Tab out of empty Title | all 12 | pass |
| new / parent-chooser-open | /new · open Parent chooser | all 12 | axe scrollable-region-focusable (shared select) |
| new / dirty-leave | /new · edit, press Requirements link | all 12 | pass |
| new / dirty-leave-kept | /new · leave dialog, Keep editing | all 12 | pass |
| new / dirty-leave-discarded | /new · leave dialog, Discard | all 12 | pass |
| editor / default | detail | all 12 | pass |
| editor / loading | detail · getRequirement=loading | all 12 | pass |
| editor / error | detail · getRequirement=error | all 12 | N5: "1 sYou" no space |
| editor / forbidden | detail · getRequirement=forbidden | all 12 | pass |
| editor / not-found | detail · getRequirement=not-found | all 12 | pass |
| editor / read-only | detail · listPermissions=limited | all 12 | pass |
| editor / removed | detail · getRequirement=removed | all 12 | pass |
| editor / html-looking-text | detail · getRequirement=html-looking-text | all 12 | pass |
| editor / 20k-body | detail · getRequirement=20k-unicode | all 12 | pass |
| editor / tab-focus | detail · keyboard focus tabs | all 12 | pass |
| editor / dirty | detail · edit Title | all 12 | pass |
| editor / dirty-tab-switch | detail · edit, open History tab | all 12 | pass |
| editor / dirty-leave-tree | detail · edit, pick another tree row | all 12 | pass |
| editor / kind-select-open | detail · open Kind select | all 12 | pass |
| editor / saving | detail · latency=4000 · Save, slow response | all 12 | pass |
| editor / saved | detail · edit, Save | all 12 | N8: "Saved as version N" is above the viewport |
| editor / validation | detail · clear Title, Save | all 12 | pass |
| editor / server-validation-title | detail · updateRequirement=validation-title · Save | all 12 | pass |
| editor / parent-cycle | detail · updateRequirement=parent-cycle · Save | all 12 | pass |
| editor / save-forbidden | detail · updateRequirement=forbidden · edit, Save | all 12 | pass |
| editor / save-retry-after | detail · updateRequirement=retry-after · edit, Save | all 12 | N5: "1 sYou" no space |
| conflict / open | detail · updateRequirement=precondition-failed · edit, Save | all 12 | F27 residual: actions use two rows |
| conflict / view-latest | detail · updateRequirement=precondition-failed · conflict, View latest | all 12 | F27 residual: actions use two rows |
| conflict / confirm-replace | detail · updateRequirement=precondition-failed · conflict, Replace | all 12 | F27 residual: actions use two rows |
| conflict / kept-editing | detail · updateRequirement=precondition-failed · conflict, Keep editing | all 12 | pass |
| history / default | detail ?panel=history | all 12 | F15 partial: stacked records at 1440 |
| history / loading | detail · latency=3000 | all 12 | pass |
| history / three-versions-restored | detail ?panel=history · listRequirementVersions=three-versions-restored-v1 | all 12 | F15 partial: stacked records at 1440 |
| history / source-author-reason | detail ?panel=history · listRequirementVersions=source-author-reason | all 12 | F15 partial: stacked records at 1440 |
| history / null-author-reason | detail ?panel=history · listRequirementVersions=null-author-reason | all 12 | F15 partial: stacked records at 1440 |
| history / byte-limited | detail ?panel=history · listRequirementVersions=byte-limited-page · open panel | all 12 | F15 partial: stacked records at 1440 |
| history / load-more | detail ?panel=history · listRequirementVersions=history-page-2 · keyboard focus Load more | all 12 | F15 partial: stacked records at 1440 |
| history / load-more-error | detail ?panel=history · listRequirementVersions=partial-error · press next page | all 12 | F15 partial: stacked records at 1440 |
| history / error | detail ?panel=history · listRequirementVersions=error | all 12 | N5: "1 sYou" no space |
| history / forbidden | detail ?panel=history · listRequirementVersions=forbidden | all 12 | pass |
| history / not-found | detail ?panel=history · listRequirementVersions=not-found | all 12 | pass |
| history / read-only | detail ?panel=history · listPermissions=limited · open panel | all 12 | F15 partial: stacked records at 1440 |
| history / view-action-focus | detail ?panel=history · keyboard focus View | all 12 | F15 partial: stacked records at 1440 |
| version-dialog / ready | detail ?panel=history · history, press View | all 12 | pass |
| version-dialog / read-only | detail ?panel=history · listPermissions=limited · history, press View | all 12 | pass |
| restore-dialog / open | detail ?panel=history · View v1, Restore | all 12 | pass |
| restore-dialog / blank-reason | detail ?panel=history · View v1, Restore with empty reason | all 12 | pass |
| restore-dialog / server-reason-required | detail ?panel=history · restoreRequirement=restore-reason-required · View v1, Restore with reason | all 12 | pass |
| restore-dialog / conflict-412 | detail ?panel=history · restoreRequirement=restore-412 · View v1, Restore with reason | all 12 | pass |
| restore-dialog / failed | detail ?panel=history · restoreRequirement=not-found · View v1, Restore with reason | all 12 | pass |
| restore-dialog / restoring | detail ?panel=history · latency=3000 · View v1, Restore, slow response | all 12 | pass |
| restore-dialog / success | detail ?panel=history · Restore with reason | all 12 | pass |
| links / default-stale-pin | detail ?panel=links | all 12 | N4: "Actions" header wraps |
| links / loading | detail ?panel=links · getRequirementCoverage=loading | all 12 | pass |
| links / unlinked | detail ?panel=links · getRequirementCoverage=unlinked | all 12 | pass |
| links / item-without-cases | detail ?panel=links · getRequirementCoverage=item-without-cases | all 12 | N4: "Actions" header wraps |
| links / direct-only | detail ?panel=links · getRequirementCoverage=direct-only | all 12 | N4: "Actions" header wraps |
| links / both-deduped | detail ?panel=links · getRequirementCoverage=both-deduped | all 12 | N4: "Actions" header wraps |
| links / two-old-pins | detail ?panel=links · getRequirementCoverage=two-old-pins | all 12 | N4: "Actions" header wraps |
| links / targets-truncated | detail ?panel=links · getRequirementCoverage=targets-truncated | all 12 | N4: "Actions" header wraps |
| links / case-page-2 | detail ?panel=links · getRequirementCoverage=case-page-2 · press next cases | all 12 | N4: "Actions" header wraps |
| links / error | detail ?panel=links · getRequirementCoverage=error | all 12 | N5: "1 sYou" no space |
| links / forbidden | detail ?panel=links · getRequirementCoverage=forbidden | all 12 | pass |
| links / not-found | detail ?panel=links · getRequirementCoverage=not-found | all 12 | pass |
| links / unknown-shape | detail ?panel=links · getRequirementCoverage=unknown-result-shape | all 12 | pass |
| links / read-only | detail ?panel=links · listPermissions=limited | all 12 | pass |
| links / stale-only | detail ?panel=links · check Stale only | all 12 | N4: "Actions" header wraps |
| links / refresh-stale | detail ?panel=links · getRequirementCoverage=refresh-error-retained · save or revisit tab so the re-read fails | all 12 | N4: "Actions" header wraps |
| links / action-focus | detail ?panel=links · keyboard focus target View | all 12 | N4: "Actions" header wraps |
| links / action-hover | detail ?panel=links · hover target View | all 12 | N4: "Actions" header wraps |
| target-dialog / current | detail ?panel=links · View a current target | all 12 | pass |
| target-dialog / stale | detail ?panel=links · View a stale target | all 12 | pass |
| unlink-confirm / open | detail ?panel=links · press Unlink | all 12 | pass |
| unlink-confirm / success | detail ?panel=links · confirm Unlink | all 12 | pass |
| unlink-confirm / not-found | detail ?panel=links · deleteRequirementLink=unlink-not-found · confirm Unlink | all 12 | pass |
| case-dialog / ready | detail ?panel=links · press View case | all 12 | pass |
| link-dialog / default | detail ?panel=links · press Add link | all 12 | pass |
| link-dialog / loading | detail ?panel=links · latency=3000 · press Add link | all 12 | pass |
| link-dialog / search-empty | detail ?panel=links · search "zzzz" | all 12 | pass |
| link-dialog / selected | detail ?panel=links · pick a target | all 12 | pass |
| link-dialog / list-error | detail ?panel=links · listChecklistItems=error · open Add link | all 12 | pass |
| link-dialog / items-empty | detail ?panel=links · listChecklistItems=empty · open Add link | all 12 | pass |
| link-dialog / case-kind | detail ?panel=links · choose Manual test case | all 12 | pass |
| link-dialog / hint-open | detail ?panel=links · press search hint | all 12 | pass |
| link-dialog / review-current | detail ?panel=links · createRequirementLink=head-moved-412 · 412, Review current | all 12 | pass |
| link-dialog / candidate-focus | detail ?panel=links · keyboard focus a target | all 12 | pass |
| link-dialog / already-linked | detail ?panel=links · createRequirementLink=already-current-unchanged · pick, Link | all 12 | pass |
| link-dialog / old-pin-409 | detail ?panel=links · createRequirementLink=old-pin-409 · pick, Link | all 12 | pass |
| link-dialog / head-moved-412 | detail ?panel=links · createRequirementLink=head-moved-412 · pick, Link | all 12 | pass |
| link-dialog / target-invalid | detail ?panel=links · createRequirementLink=target-invalid · pick, Link | all 12 | pass |
| link-dialog / success | detail ?panel=links · pick an unlinked item, Link | all 12 | pass: role=status "Link added." written after the dialog closed; focus on Add link |
| coverage / default-mixed | detail ?panel=coverage | all 12 | pass |
| coverage / loading | detail ?panel=coverage · getRequirementCoverage=loading | all 12 | pass |
| coverage / unlinked | detail ?panel=coverage · getRequirementCoverage=unlinked | all 12 | pass |
| coverage / item-without-cases | detail ?panel=coverage · getRequirementCoverage=item-without-cases | all 12 | pass |
| coverage / draft-approved-auto | detail ?panel=coverage · getRequirementCoverage=item-only-draft-approved-auto · open panel | all 12 | pass |
| coverage / two-old-pins | detail ?panel=coverage · getRequirementCoverage=two-old-pins | all 12 | pass |
| coverage / targets-truncated | detail ?panel=coverage · getRequirementCoverage=targets-truncated | all 12 | pass |
| coverage / error | detail ?panel=coverage · getRequirementCoverage=error | all 12 | N5: "1 sYou" no space |
| coverage / forbidden | detail ?panel=coverage · getRequirementCoverage=forbidden | all 12 | pass |
| coverage / not-found | detail ?panel=coverage · getRequirementCoverage=not-found | all 12 | pass |
| coverage / unknown-shape | detail ?panel=coverage · getRequirementCoverage=unknown-result-shape | all 12 | pass |
| coverage / refresh-stale | detail ?panel=coverage · getRequirementCoverage=refresh-error-retained · save or revisit tab so the re-read fails | all 12 | pass |
| coverage / read-only | detail ?panel=coverage · listPermissions=limited | all 12 | pass |
| import / idle | list · list, press Import | all 12 | pass |
| import / help-open | list · press requirements help | all 12 | pass |
| import / format-open | list · open Format select | all 12 | pass |
| import / md-chosen | list · choose .md file | all 12 | pass: Markdown notice, no local table |
| import / mismatch-csv-as-markdown | list · choose CSV, pick Markdown, Preview | all 12 | pass: one alert, focused |
| import / preview | list · choose .md, Preview | all 12 | pass: focus on the preview region, clear of the sticky bar (N12 fixed) |
| import / success | list · preview, Confirm | all 12 | pass: focus on the success region, clear of the sticky bar (N12 fixed); confirm hint names requirements |
| import / returned | list · press View requirements | all 12 | pass |
| editor / retention-cap | no fixture variant | 0/12 | harness gap |
| tree / load-more-error | no fixture variant | 0/12 | harness gap |
| history / empty | no fixture variant | 0/12 | harness gap |
| history / refresh-stale | no fixture variant | 0/12 | harness gap |
| editor / permission lost while the form is open | session cannot change mid-run | 0/12 | harness gap |

Open on every route (not repeated per row): F23 (no "Browse requirements" disclosure at 1024/768; at 768 the tree is stacked above the content), F19 residual (some shared icon/copy/retry controls are 24-32px at 768).
Fixed: F26 (section links) and N13 (list title links) use the link token.
Dialog and menu states are viewport captures; other states are full-page captures (the sticky header can appear mid-image).
