# AI consent card: fidelity against mockup 44 (08.5.3-T6)

Design: `docs/design/web-ui-v3/44-ai-settings.html`, the consent card only.
App screen: `apps/web/src/app/features/authoring/ai-settings/ai-consent-card.component.*`.

Screenshots are **local and not committed** (`.local/` is git-ignored), under `.local/s838-fidelity/`:
prototype shots `proto-*.png`, app shots at the review head, and `app-after/` for the states fixed after review.
`P-off` = `proto-1440-Default.png`, `P-on` = `proto-1440-Alternative-AI-consent-on.png`,
`P-na` = `proto-1440-AI-consent-unavailable.png`, `P-390` = `proto-390.png`. Rendered with the fixtures build.

Classes: **match**; **fixed here** (the "App shot" shows the screen **before** the fix); **deviation**
(`D-card` = the owner-requested consent action replaces the mockup's read-only card, so the card has states
the mockup does not draw; narrow screens keep the read-only rule of UI57); **tracked** (`T:S838` = the carried
row "Two-person AI consent has no screen (08.5.3-T6)" in `docs/status-carried.md`). No row is left open.

| Mockup element | State | Width | Live app | Class | Prototype shot | App shot |
|---|---|---|---|---|---|---|
| Card place and title | all | 1440 | Right column, after "Version in use" | match | P-off | `d-en-light-ok-page.png` |
| Card stacked | all | 390 | Full width, stacked | match | P-390 | `m-vi-light-390-ok-page.png` |
| Status badge | all | 1440, 390 | Shared status pill, icon and text | match | P-off | `m-en-light-1440-ok.png` |
| "Inspect organization settings" link | all | 1440, 390 | Absent; actions are on the card | deviation (D-card) | P-off | `d-en-light-ok.png` |
| "Manual authoring remains available" | on | 1440 | Absent when AI is on | deviation (D-card) | P-on | `d-en-light-active.png` |
| Off | none (lone member) | 1440 | Offer with two boxes | fixed here (review finding 2, 8, 11) | P-off | `d-en-light-ok.png`, `m-en-dark-1440-ok.png`, `m-vi-light-1440-ok.png`, `m-vi-dark-1440-ok.png` |
| Off | none | 1024 | Same | fixed here (review finding 2, 8, 11) | P-off | `w-vi-1024-ok.png` |
| Off | none | 900 | Same | fixed here (review finding 2, 8, 11) | P-off | `w-vi-900-ok.png` |
| Off | none | 768 | Same | fixed here (review finding 2, 8, 11) | P-off | `w-vi-768-ok.png` |
| Off | none | 390 | Destination and "use a wider screen" | deviation (D-card, UI57) | P-390 | `m-en-light-390-ok.png`, `m-vi-light-390-ok.png` |
| Off | none | 320 | Same, no overflow | deviation (D-card, UI57) | P-390 | `w-vi-320-ok.png` |
| Off | own pending | 1440 | Offer approves it | deviation (D-card) | P-off | `d-en-light-pending-own.png` |
| Off | own pending | 390 | Wider-screen notice | deviation (D-card) | P-390 | `m-vi-light-390-pending-own.png` |
| Off | pending by another, lone member | 1440 | Asks for both boxes | fixed here (review finding 4) | P-off | `j-pending-other-sole.png` |
| Off | own pending, selected projects | 1440 | "for the organization" | fixed here (review finding 1) | P-off | `j-pending-own-projects.png` |
| Off | several members, none | 1440 | Two-person text | tracked (T:S838) | P-off | `d-en-light-several.png` |
| Off | several members, none | 390 | Two-person text | tracked (T:S838) | P-390 | `m-en-light-390-several.png` |
| Off | several members, pending | 1440 | Waiting for second administrator | tracked (T:S838) | P-off | `d-en-light-pending-own-several.png` |
| Off | several members, pending | 390 | Same | tracked (T:S838) | P-390 | `m-vi-light-390-pending-own-several.png` |
| Off | read permission only | 1440 | Member text | tracked (T:S838) | P-off | `d-en-light-ok-ai-settings-consent-read.png` |
| Off | no consent permission | 1440 | "Admins only" | deviation (D-card) | P-na | `d-en-light-ok-ai-settings-write.png` |
| Off | revoked | 1440 | "Consent was withdrawn" | deviation (D-card) | P-off | `d-en-light-revoked.png` |
| Off | revoked, several | 1440 | Same, two-person text | tracked (T:S838) | P-off | `d-en-light-revoked-several.png` |
| Off | rejected | 1440 | Ended line | deviation (D-card) | P-off | `d-en-light-rejected.png` |
| Off | expired | 1440 | Ended line | deviation (D-card) | P-off | `d-en-light-expired.png` |
| On | one member | 1440 | Facts list and Withdraw | deviation (D-card) | P-on | `d-en-light-active.png`, `m-en-dark-1440-active.png`, `m-vi-light-1440-active.png`, `m-vi-dark-1440-active.png` |
| On | one member | 390 | Facts, wider-screen notice | deviation (D-card, UI57) | P-390 | `m-en-light-390-active.png`, `m-vi-dark-390-active.png` |
| On | two members | 1440 | Facts | deviation (D-card) | P-on | `d-en-light-active-two.png` |
| On | two members | 390 | Facts | deviation (D-card) | P-390 | `m-vi-light-390-active-two.png` |
| On | this project excluded | 1440 | "AI is on" | fixed here (review finding 1) | P-on | `j-pending-own-projects-after.png` |
| On | read permission only | 1440 | Facts, no Withdraw | deviation (D-card) | P-on | `d-en-light-active-ai-settings-consent-read.png` |
| Unavailable | not configured | 1440 | "Not configured" | deviation (D-card) | P-na | `d-en-light-unconfigured.png` |
| Unavailable | load error | 1440 | Shared error panel inside the card | fixed here (review finding 14) | P-na | `d-en-light-error.png` |
| Unavailable | load error | 390 | Same | fixed here (review finding 14) | P-390 | `m-vi-light-390-error.png` |
| (none) | loading | 1440 | Shared skeleton | deviation (D-card) | — | `d-en-light-loading.png` |
| Off | long provider | 1440 | Wraps | match | P-off | `d-en-light-long.png` |
| Off | long provider | 390 | Wraps | match | P-390 | `m-vi-light-390-long.png` |
| (none) | boxes ticked and focus | 1440 | Visible ring; dark is fine | deviation (D-card) | — | `i-ticked-dark.png`, `i-focus-checkbox-light.png` |
| (none) | turning on | 1440 | Busy label | fixed here (review finding 12) | — | `i-submitting-en.png` |
| (none) | turned on | 1440 | Focus moves to the status | deviation (D-card) | P-on | `i-turned-on-en.png` |
| (none) | request failed, 403 and 503 | 1440 | Alert with Request ID | deviation (D-card) | — | `i2-fail-request-403-vi.png`, `i-fail-request-503-vi.png` |
| (none) | request failed, 429 | 1440 | Duplicate retry | fixed here (review finding 9) | — | `i-fail-request-429-en.png` |
| (none) | approval failed, 403, 409 and 429 | 1440 | No cause shown | fixed here (review finding 10) | — | `i2-fail-approve-409-vi.png`, `i-fail-approve-429-vi.png` |
| (none) | withdraw dialog | 1440 | Focus on reason | fixed here (review finding 5) | — | `dlg-en-light-1440-active.png`, `dlg-vi-dark-1440-active.png` |
| (none) | dialog, empty reason | 1440 | Inline error, focus on field | deviation (D-card) | — | `dlg-vi-dark-1440-active-invalid.png` |
| (none) | dialog submitting | 1440 | Both buttons disabled | deviation (D-card) | — | `dlg-submitting.png` |
| (none) | dialog failed, 503 and 429 | 1440 | No Request ID | fixed here (review finding 7) | — | `dlg-en-light-1440-fail-revoke-503-after.png` |
| (none) | dialog open, window narrowed | 390 | Confirm does nothing | fixed here (review finding 6) | — | `dlg-resized-390.png` |

## UX rule ids checked

- UI rules: UI15, UI21, UI24, UI33, UI37, UI39, UI40, UI43, UI45, UI57, UI58.
- ui-ux-pro-max access and touch: `color-contrast`, `focus-states`, `keyboard-nav`, `form-labels`,
  `heading-hierarchy`, `color-not-only`, `escape-routes`, `web-target-size`, `redundant-entry`,
  `touch-target-size`, `loading-buttons`.
- ui-ux-pro-max layout and type: `horizontal-scroll`, `long-token-wrapping`, `font-scale`, `primary-action`.
- ui-ux-pro-max forms and feedback: `submit-feedback`, `confirmation-dialogs`, `destructive-emphasis`,
  `disabled-states`, `error-feedback`, `error-clarity`, `error-recovery`, `aria-live-errors`,
  `error-placement`.

Open wording question for the owner (review finding 3): the card says "test content" and does not list the
categories that leave (guidance, case text, environment URL, page evidence).

Not checked: a real backend, a screen reader, reduced motion, forced colours, 200% zoom, Firefox, WebKit.
