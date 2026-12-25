# Runbook: HTML report viewer (content origin)

A test run's HTML report opens in the browser from a second origin that holds nothing of the application. The same
API process answers that origin, by host name, and answers nothing else on it. Design:
`plans/features/06-evidence-artifacts/06.3.3-isolated-viewer-origin.md`; threats: `docs/security/threat-model-v1.md`
TH-evidence-3, TH-evidence-7, TH-web-5.

## 1. Switch it on

No content origin means off: `download-url` answers `view_url: null` and no host serves reports.

1. Register a domain **separate from the application's** (not a subdomain of it). The start is refused when the
   content origin shares a registrable domain with `EVIDGATE__VIEWER__APPORIGIN`, `EVIDGATE__LOGIN__PUBLICBASEURL` or
   `EVIDGATE__OPERATOR__ORIGIN`. DNS and certificate of the real domain wait on O3 (cloud provider).
2. Point the name at the API's ingress with TLS. The proxy MUST forward the `Host` header unchanged.
3. Set on the API and the Worker:

   | Setting | Value |
   |---|---|
   | `EVIDGATE__VIEWER__CONTENTORIGIN` | `https://<content domain>` (origin only) |
   | `EVIDGATE__VIEWER__KEY` | secret store; 32 random bytes, base64 |
   | `EVIDGATE__VIEWER__APPORIGIN` | only when it differs from the login base URL's origin |

4. Restart. A wrong value stops the start and names the setting.

Limits (defaults): `MAXSTREAMS` 16 per process, `MAXSTREAMSPERORG` 4 per process, `STREAMTIMEOUTSECONDS` 300. Past a
limit the answer is `503` with `Retry-After`. Every request also spends the anonymous per-address budget
(`ingress-limits.md`).

## 2. Proxy and access logs

The address carries the viewer token in its query (`?t=`). The API keeps it out of its logs and traces; **the proxy
must too**: drop the query string from access logs for the content host, and do not cache it (`Cache-Control:
no-store` is sent).

## 3. What the viewer shows

- Only a `raw_report` artifact with media type `text/html` in state `ready` and not flagged by the secret scan. A
  flagged report has no `view_url` and the content host answers `404` for it; the download is unchanged.
- The page is **the stored file with a fixed prefix in front of it**: `<!DOCTYPE html>` and a small script that gives
  the sandboxed page an in-memory `localStorage` and `sessionStorage`, without which the Playwright report stays
  blank. The stored object and the download are byte-identical to what was uploaded. Nothing the page stores
  survives a reload.
- A UTF-16 file is answered `404` (the prefix would garble it). Other encodings are served as stored.
- Screenshots, videos and traces that a Playwright report keeps as separate files under `data/` are not shown: the
  page may load nothing from any address.
- The token lives 60 seconds and is **not** single use: within that time the same address opens the same report
  again. Reloading later needs a new `view_url`.

## 4. Refusals

Every refusal on the content host is a bare `404` (bad, expired or foreign token; unknown path; row changed or gone),
except `503` (stream limit or store failure) and `429` (address budget). A management path such as `/metrics` keeps
the application's enveloped `404` there, as on every public host. A store failure logs event 1260 with the exception
type only.

## 5. Residual risks

A sandboxed report can still navigate **its own tab or frame** to another address, a download link included (no CSP
directive prevents it). It can carry only what that page already holds: its own report and its own 60-second address.
It reaches no cookie, storage, application page or other organization.

In Playwright WebKit such a download link also **saves the file** the other address answers, although the policy omits
`allow-downloads`; Chrome and Firefox send the request and save nothing. So a hostile report may be able to put a file of
its choosing into a Safari user's downloads (Safari itself is not tested).

No CSP directive that the three engines enforce covers **WebRTC** either, so a hostile report can send the same content
out through a connection attempt to a STUN server. The bound is the same: its own report and its own address.

## 6. Checks

`apps/web`: `npx playwright test -c playwright.viewer.config.ts` (needs `npx playwright install firefox webkit` and a
system Chrome). The host's answer is pinned to the same fixture by `tests/Tenancy.IntegrationTests/ReportViewerTests`.
