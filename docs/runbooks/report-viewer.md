# Runbook: report and trace viewers

A test run's HTML report and its Playwright traces open in the browser from origins that hold nothing of the
application. The same API process answers them, by host name, and answers nothing else there. Design:
`plans/features/06-evidence-artifacts/06.3.3-isolated-viewer-origin.md` and
`06.3.4-rendering-reports-and-traces.md`; threats: `docs/security/threat-model-v1.md` TH-evidence-3, TH-evidence-7,
TH-evidence-10, TH-web-5.

## 1. Switch reports on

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

### Switch traces on

No trace origin means off: `view_url` of a trace is null. Traces need reports switched on first.

1. Choose a base host on a domain separate from the application's (it may be the content origin's domain), for example
   `traces.<content domain>`. Point `*.<base host>` at the API's ingress with a **wildcard certificate**; the proxy
   forwards `Host` unchanged.
2. Set `EVIDGATE__VIEWER__TRACEORIGIN=https://<base host>` on the API and the Worker and restart.

Each trace opens on `https://<32 hex of its artifact id>.<base host>`, so two traces share no storage, cache or
Service Worker. In development `http://traces.localhost:<api port>` works: browsers resolve `*.localhost` to the
machine. The API image carries the viewer's files (the `traceViewer` folder of the pinned `playwright-core`, copied
at build time); a build without them refuses to start with a trace origin set.

The Service Worker the viewer's pages register is ours (`src/Evidgate.Api/Viewer/trace-sw.js`); it runs the packaged
one, served unchanged beside it as `sw.pinned.js`. Without a Service Worker the viewer draws nothing.

## 2. Proxy and access logs

The content address carries the viewer token in its query (`?t=`), and the trace viewer's address carries that whole
address in `?trace=`. The API keeps both out of its logs and traces; **the proxy must too**: drop the query string from
access logs for the content host and for `*.<trace base host>`, and do not cache them (`Cache-Control: no-store` is
sent).

## 3. What a report shows

- Only a `raw_report` artifact with media type `text/html` in state `ready` and not flagged by the secret scan. A
  flagged report has no `view_url` and the content host answers `404` for it; the download is unchanged.
- The page is **the stored file with a fixed prefix in front of it**: `<!DOCTYPE html>` and a small script that gives
  the sandboxed page an in-memory `localStorage` and `sessionStorage`, without which the Playwright report stays
  blank. The stored object and the download are byte-identical to what was uploaded. Nothing the page stores
  survives a reload.
- A UTF-16 file is answered `404` (the prefix would garble it). Other encodings are served as stored.
- Screenshots, videos and traces that a Playwright report keeps as separate files under `data/` are not shown inside
  the report: the page may load nothing from any address. A trace uploaded as its own artifact opens from the run page.
- The token lives 60 seconds and is **not** single use: within that time the same address opens the same report
  again. Reloading later needs a new `view_url`.

## 4. What a trace shows

- Only a `trace` artifact with media type `application/zip` in state `ready` and not flagged by the secret scan.
- The content host answers the stored zip unchanged, once per viewer load, to that viewer only
  (`Access-Control-Allow-Origin`, no credentials). The server never unzips it; the browser does.
- The address works for 60 seconds. Reloading the viewer later shows the viewer's own load error: open the trace
  again from the run page.
- **Links in the Attachments tab mostly show an error.** The packaged viewer answers one only when the browser names the
  page it came from: Chrome downloads a file by its `download` link; Firefox and WebKit, and in all three an image
  opened in a new tab, show `Sub-resource without a client`. Images still show in the tab; download the trace itself to
  get its files.
- **Video and sound inside a captured page do not load.** A snapshot draws images, style sheets, fonts and child
  frames as recorded; a `video`, `audio` or `source` element stays empty unless its address is `data:`.

## 5. Refusals

Every refusal on the content host is a bare `404` (bad, expired or foreign token; unknown path; row changed or gone),
except `503` (stream limit or store failure) and `429` (address budget). A management path such as `/metrics` keeps
the application's enveloped `404` there, as on every public host. A store failure logs event 1260 with the exception
type only. On a trace host name everything that is not a listed viewer file is the same bare `404`: another path or
method, another port, a trailing dot, or a label that is not 32 hex digits.

## 6. Residual risks

A sandboxed report can still navigate **its own tab or frame** to another address, a download link included (no CSP
directive prevents it). It can carry only what that page already holds: its own report and its own 60-second address.
It reaches no cookie, storage, application page or other organization.

In Playwright WebKit such a download link also **saves the file** the other address answers, although the policy omits
`allow-downloads`; Chrome and Firefox send the request and save nothing. So a hostile report may be able to put a file of
its choosing into a Safari user's downloads (Safari itself is not tested).

No CSP directive that the three engines enforce covers **WebRTC** either, so a hostile report can send the same content
out through a connection attempt to a STUN server. The bound is the same: its own report and its own address.

A trace is data that the viewer draws. A hostile one can draw anything **inside its own snapshot pane**, a form that
looks like a sign-in page included; the form cannot be sent and its scripts and handlers do not run. The snapshot loads
nothing from elsewhere. It can offer attachments under any name (§4). It cannot reach the application, the API, or
another trace's storage. The viewer's own panels turn web addresses from the trace (attachment names, the base URL)
into links that open a new tab without opener or referrer and leave the viewer when clicked.

`trace-sw.js` adds a second policy to every document drawn from a trace, beside the packaged one, so both apply. It
starts from `default-src 'none'`. Style sheets, images, fonts and the base address may be `http:` or `https:`, because a
snapshot keeps the recorded addresses and draws nothing of them otherwise; the browser asks the Service Worker for
them, which answers from the trace. Frames are the viewer's own, forms are refused, and media is `data:` only:
Firefox does not ask a Service Worker for a media file, so any other media address would reach the server it names.

It also drops a recorded `Link` header from every answer, which would have the browser connect to the host it names,
and answers each file of the trace with `sandbox; default-src 'none'`, so one opened as a document loads nothing
whatever type the trace gave it.

No content policy stops a navigation. The viewer's renderer and the packaged policy stop a recorded page from starting
one, but a reader can (a link of a snapshot opened in a new tab from the context menu), and it goes to the server the
trace author chose. The content token is in no request the viewer makes except the read of the content host, so that
server does not receive it: `trace-sw.js` keeps it in memory and gives a
snapshot an address with a random key in its place. At most the `Referer` names the viewer's host (hence the artifact
id), the snapshot's path and the trace's content address without its token. The artifact id gives no access: every
read needs a token from `download-url`.

## 7. Checks

`apps/web`: `npx playwright test -c playwright.viewer.config.ts` (needs `npx playwright install firefox webkit` and a
system Chrome). The hosts' answers are pinned to the same fixtures (`report-response.json`, `trace-response.json`) by
`tests/Tenancy.IntegrationTests/ReportViewerTests` and `tests/Hosts.IntegrationTests/ViewerContentHostTests`.
