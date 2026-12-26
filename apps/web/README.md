# @evidgate/web

The Evidgate Angular 22.2 single-page app (`plans/09-web-ui.md`, 00 §5.2): standalone components
with `ChangeDetectionStrategy.OnPush`, zoneless change detection, no `NgModule`. Story 09.1.1-T1
replaced the 01.1.1-T3 placeholder in this workspace with the real application project; today it
renders the shell placeholder heading of `src/app/app.html`, and the shell, guards and screens
land in 09.1.1-T4 and 09.2.1+.

## Running it

Run from the repository root (npm workspaces) or from `apps/web`:

| Command                             | What it does                                                                                                 |
| ----------------------------------- | ------------------------------------------------------------------------------------------------------------ |
| `npm run start -w apps/web`         | `ng serve` — the dev server with the `development` configuration (no optimization, source maps, vi locale)   |
| `npm run build -w apps/web`         | the customer bundle and its gates, then the operator console and the check that neither holds the other      |
| `npm run build:console -w apps/web` | `ng build console` into `projects/console/dist/browser/<locale>/`, then the CSP template the API serves      |
| `npm run test -w apps/web`          | `ng test --watch=false`, then `node --test scripts/` for the node scripts' own specs; writes `test-results/` |
| `npm run i18n:extract -w apps/web`  | `ng extract-i18n` — regenerates `apps/web/src/locale/messages.xlf` from the templates                        |
| `npm run i18n:check -w apps/web`    | `node scripts/check-i18n-keys.mjs` — fails when a message is missing from a locale catalog                   |
| `npm run e2e -w apps/web`           | `npm run build && playwright test` — builds, then runs E2E against the built bundle ([E2E](#e2e-playwright)) |

Build output and reports are git-ignored: `apps/web/dist/`, `apps/web/.angular/` (build cache),
`apps/web/test-results/` (JUnit XML, traces) and `apps/web/playwright-report/`.

### Unit tests

Component specs run through the Angular builder (`angular.json` target `test`,
`@angular/build:unit-test`) with the **Vitest** runner, the **jsdom** environment and a zoneless
TestBed (`src/zoneless.spec.ts` guards the zoneless setup). The builder's `junit` reporter writes
`apps/web/test-results/junit.xml` for the Evidgate dogfooding of 01.10.1-T1.1 (T48).

`apps/web` is **not** a project of the root `vitest.config.ts` any more: a root `npx vitest run`
collects only `packages/*`, because running the Angular specs outside the builder would skip its
TestBed and jsdom wiring. `npm run test --workspaces` still reaches them through the script above.

### Build budgets (00 §5.6 W7)

W7 allows **300 kB gzip** for the initial JS and **150 kB gzip** for any lazy chunk. Two gates
enforce it, and only one of them is `angular.json`:

- `apps/web/scripts/check-bundle-budget.mjs` is the W7 gate. It gzips the emitted scripts, takes
  the initial set from the `<script>`/`modulepreload` tags of each locale's `index.html`, and
  fails the build on a breach. Chained after `ng build` by `npm run build -w apps/web`.
- The `budgets` block of `angular.json` is a **raw-size backstop**, not the gzip numbers of W7:
  the installed `@angular/build` compares `budgets` against on-disk asset bytes and never gzips,
  so it cannot express W7 as written (the AC1 wording gap). Its thresholds sit at 3× the gzip
  targets (initial 900 kB error / 600 kB warning, `anyScript` 450/300 kB, component style
  12/6 kB), which still makes AC1's threshold test — lowering a budget below the current output
  size fails the build — hold for that backstop.

The production build is localized ([i18n](#i18n)), so its output is one bundle per locale —
`dist/browser/en/` and `dist/browser/vi/`, each with its own `index.html` and chunks — and the
gzip gate measures **every** locale on its own against the same two W7 limits, prefixing each
row with the locale. A dist that holds `index.html` directly (a build without `localize`) is
checked as the single layout it is.

The production configuration also sets `optimization.styles.inlineCritical=false` (scripts and
style minification stay on), so no locale's `index.html` carries an inline `<script>` or
`<style>` and the bundle can be served under a strict CSP without `unsafe-inline`
([App-origin CSP and Trusted Types](#app-origin-csp-and-trusted-types-0911-t10)).

`@evidgate/sdk` is the workspace link `"*"` and is consumed through [Data access](#data-access-0911-t3)
below — nothing in this app calls it outside `src/app/core`.

### Zoneless change detection

`src/app/app.config.ts` provides zoneless change detection and `zone.js` is not a dependency.
ADR-0008 (`docs/adr/0008-web-integration-fit.md`, 09.1.1-T2) confirmed zoneless as stable for this
app (00 §5.6 W3 is ✅); its fallbacks are recorded there rather than silently in code. The same ADR
settled the API integration shape described in [Data access](#data-access-0911-t3).

## App-origin CSP and Trusted Types (09.1.1-T10)

The app origin serves a nonce CSP with Trusted Types (AC7; ADR-0008 rule 4 as amended on 2026-10-24,
D-S66-Q1; 00 §5.6 W6). One policy source feeds the preview server, the E2E suite and, later, the
production edge of 10.2.1-T1.4 — nothing hand-copies a policy string:

| File                          | Role                                                                                                                                                |
| ----------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------- |
| `scripts/app-origin-csp.json` | The policy: directives, the `__CSP_NONCE__` placeholder name and the `{nonce}` marker                                                               |
| `scripts/csp.mjs`             | `buildCsp`, `buildSecurityHeaders`, `injectNonce`, `generateNonce`/`isValidNonce` (a 16-byte base64 nonce), `parseConnectSrc`, `assertStrictPolicy` |
| `scripts/csp.test.mjs`        | Unit tests for the above, run by `npm run test -w apps/web`                                                                                         |
| `e2e/static-server.mjs`       | The preview server: header and nonce on every response, locale pages injected                                                                       |
| `e2e/csp.spec.ts`             | The Playwright AC7 proof, run on both locales                                                                                                       |

The policy itself — `trusted-types` is `angular` only, so the `angular#unsafe-bypass` entry of the
ADR-0008 spike is deliberately not shipped and a `bypassSecurityTrust*` value is refused when it
reaches a DOM sink:

| Directive                   | Value                                 | What it does                                                                |
| --------------------------- | ------------------------------------- | --------------------------------------------------------------------------- |
| `default-src`               | `'none'`                              | nothing loads unless a directive below allows it                            |
| `script-src`                | `'self'`                              | bundled scripts only; no inline script, no `unsafe-inline` or `unsafe-eval` |
| `style-src`                 | `'self'` `'nonce-<nonce>'`            | component CSS is a runtime `<style>` element carrying the response nonce    |
| `connect-src`               | `'self'` + `EVIDGATE_WEB_CONNECT_SRC` | `/v1` calls plus the declared telemetry origins                             |
| `img-src`                   | `'self'` `data:`                      | bundled images and inline `data:` URIs                                      |
| `font-src`                  | `'self'`                              | bundled fonts only                                                          |
| `base-uri`                  | `'self'`                              | an injected `<base>` cannot move the origin                                 |
| `form-action`               | `'self'`                              | a form never posts anywhere else                                            |
| `frame-ancestors`           | `'none'`                              | the app is never framed                                                     |
| `object-src`                | `'none'`                              | no plugin or embedded object content                                        |
| `require-trusted-types-for` | `'script'`                            | DOM script sinks accept Trusted Types only                                  |
| `trusted-types`             | `angular`                             | the only policy name the app may create — no `angular#unsafe-bypass`        |

**No script nonce.** `script-src` is `'self'` alone: the application builder copies the nonce onto
its own `<script>` tags (`nonce="__CSP_NONCE__"` in the emitted `index.html`), but with no
`'nonce-…'` source in `script-src` those attributes are inert — the scripts load because they are
same-origin, not because of the nonce — so they are never a reason to add the nonce to
`script-src`: `assertStrictPolicy` compares that directive whole against `'self'` and rejects a
policy whose nonce appears anywhere but `style-src`.

**`EVIDGATE_WEB_CONNECT_SRC`** is the one environment input: a space- or comma-separated list of
`https:`/`wss:` origins appended to `connect-src` (`parseConnectSrc` validates each one — a bare
origin with an optional port 1–65535 — and fails closed on anything else; empty or unset adds
nothing). It is **empty by default**, and `scripts/app-origin-csp.json` keeps `connect-src 'self'`
with **no collector origin committed**: the deploy sets this variable to the origin of the
`evidgate-otlp-endpoint` meta tag it injects ([Telemetry](#telemetry-0911-t91-t92)), and the collector
origin itself is owned by 10.3.1-T2, still open. A collector, object store or IdP origin a later
task talks to stays unreachable until it is declared here.

Some screens talk to object storage from the browser: requirement upload and manual-run file upload
send a presigned `PUT`, and the generated script's page files are read with a presigned `GET`
(**Show outline**, **Show screenshot**). Each needs the storage origin in this variable and bucket
CORS for the web origin with that method. Without them an upload fails; a script's page file is not
shown, and its **Download** still works.

**Nonce rules.** The server generates a fresh 16-byte base64 nonce per response and writes it into
both the header and every `__CSP_NONCE__` occurrence of the served locale `index.html`, so `/en/` and
`/vi/` each get their own nonce on each request — no shared, cached or build-time value. The header
goes on **every** response, pages and assets alike, including the `/` redirect and the
400/403/404/405/500 paths, because an error page served unprotected is the page an attacker can often
steer. HTML is `cache-control: no-store`, so a nonce is never reused from a cache, and an asset
body never receives a nonce (its response still carries the policy header, whose fresh nonce
that body does not use). The production edge repeats exactly this contract
(`e2e/static-server.mjs` is its reference): it consumes the JSON, never edits a built JS/CSS file,
and its acceptance check is `csp.spec.ts` run against the edge preview.

**Trusted Types ban.** Because the policy lists `angular` only, a `bypassSecurityTrust*` value is
refused when it reaches a DOM sink: the app-origin policy has no `angular#unsafe-bypass` policy that
could hand the sink a value, so the refusal happens at the sink, not as a throw from the call. The
lint rule `evidgate/no-bypass-security-trust` (`lint/rules/no-bypass-security-trust.cjs`) reports
the same mistake earlier, where the author still sees the line: under `src/` every use of
`DomSanitizer.bypassSecurityTrust{Html,Style,Script,Url,ResourceUrl}` is reported — a plain or
optional-chained member access or call; a computed member name that is constant, i.e. a string
literal, a template literal or a `+` chain of those; a bare identifier call; a destructuring,
computed key included; an import of the name, aliased or not; and any other constant that spells one
of the five exactly, wherever it appears — a key held in a `const`,
`Reflect.get(sanitizer, 'bypassSecurityTrustHtml')`, and the inner literal of
``sanitizer[`${'bypassSecurityTrustHtml'}`]``, because a template literal with expressions is not
folded and its inner literals are reported instead. A bypass call written inside an inline
`template:` string is template source rather than AST, so the rule scans that property's value and
reports it once per property; a `templateUrl` file is outside its scope, because the Angular
template rules that run over `.html` do not look for a bypass call. A name assembled only at run time (`'bypassSecurity'.concat('TrustHtml')`, `[...].join('')`, a template literal with a runtime part) is not detectable: lint is defence in depth, and the Trusted Types refusal at the DOM sink is the backstop. The same holds for an inline `template:` string that is a template literal with `${}` expressions (the rule only scans a constant string) and for an optional call (`sanitizer.bypassSecurityTrustHtml?.(x)` in an inline template, because the scan looks for the name followed by `(`). The rule's single allow-list is
a directory named exactly `artifact-viewer-bridge` at any depth below `apps/web/src/app`: the segment
must match exactly (an `artifact-viewer-bridge-notes.ts` file or a `not-artifact-viewer-bridge/`
directory stays reportable), `..` is resolved before the check so a path cannot leave the bridge, and
a path outside `apps/web/src/app/` is never exempt. The allow-list is a lint exemption only, not a
policy grant: whether the bridge may itself render is the isolated viewer origin's own policy
question (06.3.3 / 09.4.1-T5, open there). Bind the text with interpolation or `[innerText]` instead.

**Style attributes.** `style-src` has no `unsafe-inline`, so a static `style="…"` attribute in a
template is blocked by the browser: the declaration is dropped and a `securitypolicyviolation` is
reported. Write a class in the component stylesheet or a binding such as `[style.width.px]` (CSSOM
writes are allowed) — the same rule the `style-tokens` lint applies to component styles. Read a
nonce from the IDL property (`style.nonce`), never `getAttribute('nonce')`, which returns `""` by
design.

```sh
npm run e2e -w apps/web    # builds first, then runs Playwright incl. e2e/csp.spec.ts
npm run test -w apps/web   # unit tests incl. scripts/csp.test.mjs
```

## Lint blind spots (09.7.1-T1, extended 09.7.1-T2 and 09.7.1-T3 / F16)

`evidgate/no-secret-field-in-store` (`lint/rules/no-secret-field-in-store.cjs`) fails a
Settings-feature file that names a secret-shaped field in a store: an object-literal key of the
literal handed to `withState`/`patchState`/`signalState` — nested objects included, and including
the literal a state factory or updater returns (`withState(() => ({ token: '' }))`,
`patchState(store, (s) => ({ ...s, token: '' }))`, a block body's top-level `return`, and a
`signal({ … })` wrapping it — never an argument of `signalStore` itself or a payload inside
another closure), a member of an `interface`/`type` named `…State`/`…Store` or of `withState<{…}>`,
a field, private field, accessor, getter or constructor parameter property of a `…Store`, `…Flow` or `…Track` class, a
member read in a template — the constant inline `template:` string **and** the `.html` file a
constant, relative `templateUrl:` names, which the rule resolves against the component's own
directory and reads with `node:fs` (never fetched, never over 256 KiB) — such as
`{{ store.token() }}` or `[value]="x.signing_secret"`. Since F16 it also reports a BARE identifier
read in a template expression, inline or in the `templateUrl` file: `{{ token }}`,
`[value]="signingSecret"`, `@if (password)`, `@case (credential)`, `@defer (when password)`, the
right-hand side of `@let label = signingSecret;`, `@for (row of pendingToken; track …)` — whose `of`
may be wrapped onto the next line — and `*ngIf="secretValue"`, while the root of an object access
(`token.prefix` — its members are what is checked), a template reference (`#token`), an object key
(`{ token: true }`, `[ngClass]="{ token: active }"`), a quoted string, the identifier a `let`/`as`
clause of a `*` microsyntax declares (`*ngFor="let token of tokens"`), an `@for` declaration
variable and HTML text outside a binding stay legal. Two shapes a `:` does not excuse: a ternary
BRANCH is a read (`{{ ok ? token : '' }}`, `[title]="a ? secret : b"`), because a name in front of a
`:` is a key only when the last non-blank character before it opens an object member (`{` or `,`)
with no `?` awaiting its `:`; and a string that is the DIRECT subscript of a member access names
the member, so `store['token']()` and `row["signing_secret"]` are reported while every other string
stays masked. A loop variable named like a value (`*ngFor="let token of tokens"`) is skipped where
it is DECLARED and still reported where the body READS it (`{{ token }}`), so rename the variable.
It finally reports a one-time RESULT type held in state (`secretCarryingType`):
`IssuedInvite`, `RotationResult`, `IngestTokenCreatedResponse` and
`InviteIssuedView` in a `/(Store|Flow|Track)$/` class field, accessor or constructor parameter property
(at any depth, so `Signal<IssuedInvite | null>` is caught), in a `signal`/`computed`/`withState`
type argument, or in a `…State`/`…Store` member — while a method that RETURNS one
(`async rotate(): Promise<RotationResult | null>` in `secrets.store.ts`, `invite()` in
`members.store.ts`) is the sanctioned shape, because a one-time value is a return value and never
state (plan 09.7.1 §8 S3, AC3).
The header of the rule file is the name table it matches (`token`, `secret`, `signing_secret`,
`private_key`, `apiKey`, `ingestToken`, `rawTokenValue`, …) and the metadata names it must let
through (`token_prefix`, `tokenPrefix`, `secretRef`, `rotationState`, `last4`, `hasToken`, …). A
name is split on word boundaries only, so a neutral word that merely contains a secret word stays
legal — `tokenizer`, `secretary`, `passwordless`, and `passwordLess`, which splits to `password` +
`less` with no value word behind it, describe a mode rather than a value. Its blind spots are
deliberate — lint is defence in depth, not the only defence:

- a template built at run time is not scanned: `template:` must be a constant string (a template
  literal with `${}` is not folded) and `templateUrl:` must be a constant, RELATIVE path — an
  absolute path, `http(s)`/`data:` URL and a computed URL are skipped, a missing file is skipped
  silently, and a file over 256 KiB is not read at all;
- a QUOTED string is masked before the bare read, backticks included: a `${token}` interpolation
  inside a template literal in a binding is blanked with it, so that read is not reported. Only the
  direct subscript of a member access (`store['token']`) is unmasked — a run-time key
  (`row[key]`, `store[this.field]`) still has no name in the source to match;
- the RESULT-type check covers exactly three positions plus an ANNOTATED field: a
  `signal`/`computed`/`withState` type argument, a `…State`/`…Store` member and a `/(Store|Flow|Track)$/` class
  field, accessor or constructor parameter property. `signal(x as IssuedInvite)`,
  `linkedSignal(...)`, `model(...)`, a `BehaviorSubject` or `resource` field without the result type
  in its annotation, and an unannotated field (`readonly last = make()`) are not seen;
- the scan is bounded per template: a binding expression is read only up to 4 000 characters and a
  template contributes at most 4 096 expressions, so a violation past either bound is not seen.
  A `templateUrl` file past the 256 KiB cap is skipped SILENTLY (no message says the template went
  unscanned) and the resolved path is not confined to the component's own directory — a
  `templateUrl: '../shared/x.html'` is read from wherever it resolves. The `track` clause of an
  `@for`, the `; as alias` clause of an `@if` and the `let`/`as` declaration of a `*` microsyntax
  are not scanned either — only the iterated expression, the condition, the `when` clause of a
  `@defer` and the binding value are, and a `@placeholder`/`@loading`/`@error` block carries no
  header to scan at all. A loop variable named like a value is skipped only where it is declared,
  so reading it in the body still fails lint;
- a component field named like a value is still not store state: a `SecretsPanel` field named
  `token` is reported only where a template READS it (the bare-read check above) or where its type
  is a one-time result type, and a component (non-`…Store`) class field annotated with one of
  those types is not reported — the state positions are the store class, the
  `signal`/`computed`/`withState` generic and the `…State`/`…Store` member. A result type reached
  through an alias (`type Issued = IssuedInvite`) is caught only where its own name is written;
- a member read assembled at run time (`row[key]`, `store[this.field]`) has no name in the source
  to match, and a secret word with a metadata suffix (`tokenCount`, `tokenExpiresAt`,
  `passwordHash`, `hasToken`) is not reported: the rule stays narrow enough that nobody switches
  it off;
- a secret word in the middle of a name is reported only when a VALUE word follows it
  (`rawTokenValue`, `signingSecretText`); `rawTokenMaterial` and `nextTokenRefreshAt` are not, and
  the second one should not be — it names when the token refreshes. A presence word in front of
  the secret word excuses it in every position (`hasTokenValue`);
- the split is bounded: a name longer than 128 characters is examined as its first and last 64, so
  a secret word buried between the two windows of a 150-character identifier is not seen. The cap
  is what keeps the walk linear, and no real field name reaches it;
- a state factory is walked only when the state is a concise body or a top-level `return` of the
  factory itself: `withState(() => make())` and `if (x) return { token: '' }` inside a factory are
  not, and a field-level `readonly state = signal({ token: '' })` in a `…Store` class is checked
  as a field name (`state`, neutral) only — the literal inside it is read when a state call hands
  it over;
- a top-level `const token = signal('')` is not store state and is not reported. The rule's two
  exemptions — a `*.spec.ts` file and the one-time reveal component (a `reveal/` directory, or
  `reveal` as a whole word of the file name) — are its own allow-list, reviewed with the rule.

The bypass rule's own blind spots are listed in the CSP section above.

## Data access (09.1.1-T3)

One SDK client, one gateway, no wire types. `src/app/core/http/api-client.ts` builds the single
`@evidgate/sdk` client on top of Angular `HttpClient` (ADR-0008 shape A):

- **Client.** `createClient(createConfig({ baseUrl: '/v1', credentials: 'same-origin', fetch: createHttpClientFetch(inject(HttpClient)) }))`,
  provided as the `API_CLIENT` token by `provideApi()`. `provideApi()` also installs
  `provideHttpClient(withInterceptors([requestIdInterceptor, idempotencyInterceptor]), withXsrfConfiguration({ cookieName: 'XSRF-TOKEN', headerName: 'X-XSRF-TOKEN' }))`,
  and `app.config.ts` adds it to the app providers. The API must stay on the page origin under
  `/v1` (ADR-0008 rule 1): a foreign origin or a non-`/v1` path never receives an API header.
- **Gateway.** `ApiGateway.call((client) => listRuns({ client, path: { p } }))` resolves the SDK's
  2xx body with the operation's own inferred type and throws `ApiRequestError` for anything else —
  a 00 §9.2 envelope mapped to a typed `ApiError` (`not_found`, `csrf_failed`,
  `idempotency_conflict`, `precondition_failed` + `details`, `validation`, `rate_limited` +
  `retryAfterSeconds`, `unavailable`, …) or `kind: 'network'` for a transport failure. A 2xx
  without a body (a `202`/`204` operation) resolves the SDK's empty-data value, never
  `undefined`; an aborted call re-throws the original `AbortError` unchanged, never an
  `ApiRequestError`. A feature screen never calls an SDK operation directly: it injects a data
  service.
- **Intent.** A mutation's `Idempotency-Key` belongs to one user action: mint
  `createIntent()` when the button is pressed and pass the same `Intent` to every retry of that
  action (`service.create(projectId, body, intent)`); a new action mints a new intent. A key is
  never shared across actions. `src/app/core/data/runs-data.service.ts` is the reference data
  service every feature service copies.
- **Boundary** (AC3, `no-http-outside-core`): UI and feature code outside `src/app/core/http` and
  `src/app/core/data` may import from `@evidgate/sdk` only types (an `import type`) and the
  `isErrorEnvelope` guard — calling an operation or the default `client` there is a lint error,
  because that would bypass `HttpClient`, the interceptors, XSRF and `ApiGateway`.
- **Header duties** (00 §5.6 W5): `X-Request-Id` + `traceparent` on every `/v1` request
  (`requestIdInterceptor`); `Idempotency-Key` from the caller's intent, with the interceptor only
  _filling_ a missing key on POST/PUT/PATCH/DELETE — it never adds one to GET/HEAD/OPTIONS and
  leaves a caller-supplied header untouched (`idempotencyInterceptor`); `X-XSRF-TOKEN` from the
  readable `XSRF-TOKEN` cookie, added by Angular's own interceptor on same-origin mutations only
  (T38). Angular registers its XSRF interceptor ahead of the two app interceptors; only
  same-origin `/v1` mutations carry the cookie header either way.
- **No envelope, no invented kind.** A non-2xx response without a 00 §9.2 envelope keeps code
  `envelope_missing` and reads the status only as far as it is unambiguous on its own: 401
  `unauthenticated`, 403 `forbidden` (a `csrf_failed` needs the envelope's code), 404 `not_found`,
  413 `payload_too_large`, 429 `rate_limited`, 502/503/504 `unavailable`; 429/502/503/504 stay
  retryable, and every other status (`304`, an unlisted 4xx, `500`) stays `unexpected`. The body
  is never read for meaning: a listed status keeps its kind when a proxy answers with an HTML
  page, and no mapped message quotes that body. `Retry-After` is read on 429/503 only —
  delta-seconds, or an RFC 9110 HTTP-date whose zone is the literal `GMT` (no asctime or ISO
  form) — clamped to 24 h, with a date already past counting as 0 (`error-mapper.ts`).
- **Contract smoke.** `src/app/core/http/contract-smoke.spec.ts` re-derives the consumed
  operations from `contracts/openapi.yaml` on every run, so the recorded fixture
  `src/app/core/http/testing/openapi-operations.fixture.json` cannot drift silently, and then
  drives each recorded operation through the real stack (SDK function → gateway → adapter →
  `HttpClient`) to assert the method and `/v1` URL on the wire. Re-record after a contract or SDK
  change, from the repository root:

  ```sh
  node apps/web/scripts/record-openapi-fixture.mjs           # rewrite the fixture
  node apps/web/scripts/record-openapi-fixture.mjs --check   # diff summary, exit 1 on drift
  ```

  The recorder reads `contracts/openapi.yaml` with the root `yaml` devDependency. A new operation
  is added in three places: the recorder's `RECORDED_OPERATION_IDS`, the smoke's
  `OPERATION_DRIVERS`, and the re-recorded fixture.

## Fixture backend (09.1.1-T12.1)

`npm run start:fixtures -w apps/web` (`ng serve --configuration fixtures`) serves the app with **no
API**: an Angular `HttpBackend` in `src/app/core/dev-fixtures/fixture-backend.ts` answers every SDK
call from the fixture corpus `fixtures/web-api/<name>/` (01.6.1-T3 shape: `input.json` +
`meta.json`, synthetic data only).

- **Placement.** It replaces `HttpBackend` — the last link of `HttpClient`'s chain — not an
  interceptor, so a fixture answer still passes the `X-Request-Id`/`traceparent` and
  `Idempotency-Key` interceptors, the blob adapter of `http-client-fetch.ts` and `ApiGateway`'s
  error mapper. A 403 or a 412 fixture raises the same typed `ApiRequestError` a real server would,
  which is what makes it usable for state review. Every answer carries
  `X-Evidgate-Fixture: <fixture name>`, so the network panel names the corpus directory that
  answered.
- **Requests → fixtures.** `fixture-routes.ts` is the closed list of servable operations (the
  `operationId`s of `contracts/openapi.yaml` with their method and `/v1`-relative path template);
  `fixture-catalog.ts` imports each `input.json` with an explicit `import`, so the bundle carries
  the corpus itself and nothing is generated. A request that matches no route, or an operation whose
  selected variant no document carries, is `501` with a 00 §9.2 `fixture_not_found` envelope — never
  a plausible empty page.
- **Toggles.** Loading and error states come from a variant or a delay, set by a review-only state
  switcher that injects `FixtureToggles` or from the page URL
  (`?fixture.variant.<operationId>=<variant>`, `?fixture.latency=<ms>`):

  ```ts
  inject(FixtureToggles).setVariant('listRuns', 'forbidden'); // the 403 fixture
  inject(FixtureToggles).setLatency('listRuns', 800); // a slow answer; '*' for every operation
  ```

  A latency is a whole, non-negative number of milliseconds clamped to 600 000, by the same rule
  from the URL and from `setLatency`; a value that is not one (`abc`, `-5`, `1e3`, `1.5`, empty) is
  ignored. `'*'` is a wildcard for latency only: the backend asks for the matched route's operation
  id, so `fixture.variant.*=x` is stored but never consulted and changes no answer — unlike
  `setLatency('*', …)`, which delays every operation.
  Today the corpus carries `ok` for every servable operation, `forbidden` for `listRuns` and
  `precondition_failed` for `updateProject`; an unknown variant is the 501 above. A fixture's own
  `latency_ms` applies when no toggle overrides it.

- **Dev-only, and checked.** `app.config.ts` provides `provideDevBackend()` from
  `dev-backend.ts`, which is an empty provider set — that is what a production build contains. The
  `fixtures` configuration in `angular.json` replaces that file with `dev-backend.fixtures.ts`
  (→ `provideFixtureBackend()`) through `fileReplacements`, so no production module imports the
  fixture backend, catalog or routes. `npm run build -w apps/web` runs
  `node scripts/check-no-fixture-code.mjs` after the bundle-budget gate: it greps `dist/browser` for
  the backend's marker strings and for every ≥ 12-character string value in
  `fixtures/web-api/*/input.json`, and fails closed when the corpus or the build output is missing.
- **Contract check.** `src/app/core/dev-fixtures/fixture-contract.spec.ts` (09.1.1-T12.2) validates
  every fixture body against `contracts/openapi.yaml` with the `@evidgate/cli` Ajv validator inside
  `npm run test -w apps/web`, so a fixture that lost a required member fails the suite.

## Telemetry (09.1.1-T9.1, T9.2)

OpenTelemetry web traces for route changes and API calls, plus the three Web Vitals, with **one
trace id end to end**: a navigation → its API calls → the `traceparent` the ASP.NET API continues.
Everything lives in `src/app/core/telemetry/`; nothing it emits is user-visible, so no i18n ids.
`provideTelemetry()` in `app.config.ts` installs the error handler and a **non-blocking** app
initializer that starts the facade.

- **Lazy chunk.** Only the facade and its bootstrap/HTTP wiring are in the initial bundle
  (`telemetry.service.ts`, `provide-telemetry.ts`, the `TelemetryErrorHandler` of
  `error-reporter.ts` and the `telemetryInterceptor` of `trace.interceptor.ts`); `telemetry-sdk.ts`
  dynamically imports `@opentelemetry/*` and `web-vitals` after bootstrap, so the SDK and the
  vitals library form a chunk of their own, held to the W7 150 kB gzip lazy limit rather than the
  300 kB initial one. Until that chunk resolves, or if it fails (one `console.warn`, then stay
  disabled), every facade call is a no-op: telemetry loss never breaks the app, and `start()` is
  idempotent.
- **Configuration** is three `<meta>` tags of `index.html`, read once at boot
  (`telemetry-config.ts`, exposed as `TELEMETRY_CONFIG`). This story does not edit `index.html`:
  the hosting edge injects all three (hand-over below).

  | Meta name                         | Accepted value                                                                                                       | Anything else                              |
  | --------------------------------- | -------------------------------------------------------------------------------------------------------------------- | ------------------------------------------ |
  | `evidgate-otlp-endpoint`          | absolute `https:` OTLP/HTTP traces URL — no `http:`, not even on loopback; no userinfo, no query string, no fragment | treated as unset: the exporter is disabled |
  | `evidgate-telemetry-sample-ratio` | number in `[0, 1]`                                                                                                   | sampling ratio `1`                         |
  | `evidgate-service-version`        | short token matching `/^[0-9A-Za-z.+-]{1,32}$/`, e.g. `1.2.3`; a path, a URL or free text does not count             | attribute absent: no `service.version`     |

  An unset endpoint disables the exporter — **no network call is ever made** — while tracing,
  span creation and `traceparent` propagation still run against a no-op exporter. A ratio decides
  how much of the traffic is exported, never whether the app traces locally. An unset or malformed
  `evidgate-service-version` is not repaired and not exported: the resource simply has no
  `service.version`, so a deployment typo cannot put a path or a URL on the resource.

- **Privacy opt-out.** The visit's own signals are read **once**, in the `TELEMETRY_OPT_OUT`
  factory of `telemetry-config.ts`, before the chunk is requested; nothing is persisted and there
  is no UI. Any one of Do-Not-Track `1` (or the legacy `yes`), `msDoNotTrack` `1`/`yes`, or Global
  Privacy Control `true` means the same thing: no chunk, no span, no exporter, no telemetry
  `traceparent` and no request — the app is otherwise untouched. A flag flipped after load has no
  effect until the next visit, because an opt-out is a decision about a visit and not a live
  switch. The `X-Request-Id`/`traceparent` pair T3 stamps on every same-origin `/v1` request
  (`request-id.interceptor.ts`) is not telemetry and is still sent.

- **CSP pairing.** `scripts/app-origin-csp.json` stays `connect-src 'self'` — no collector origin
  is committed — so the deploy must set **`EVIDGATE_WEB_CONNECT_SRC`** to the **origin of the
  `evidgate-otlp-endpoint`** value it injects: one URL, one origin, so
  `https://otlp.example.com/v1/traces` pairs with `https://otlp.example.com` (`parseConnectSrc`
  takes bare `https:`/`wss:` origins only). If the origin is missing, the browser blocks the
  export as a `connect-src` violation; the app listens for that `securitypolicyviolation`
  (**trusted** events only — a page-constructed one is ignored) and disables the exporter (one
  `console.warn`), while tracing and `traceparent` keep working. The
  same rule from the hosting side is in [`infra/README.md`](../../infra/README.md) and
  [`docs/runbooks/environments.md`](../../docs/runbooks/environments.md); the collector origin
  itself is owned by 10.3.1-T2 [OPEN].

- **CORS pairing.** The collector is cross-origin and the browser exporter POSTs
  `Content-Type: application/json`, so the collector (or the edge in front of it) must answer the
  `OPTIONS` preflight and send `Access-Control-Allow-Origin` for the app origin plus
  `Access-Control-Allow-Headers: content-type`. Without them the browser blocks every export and
  the app has no signal for it (it only detects CSP violations): the loss is silent. Owners:
  10.2.1-T1.4 (edge) and 10.3.1-T2 (collector) [OPEN].

- **Sampling.** `ParentBasedSampler` with a root `TraceIdRatioBasedSampler(sampleRatio)`: every
  route change opens a **new root trace**, so the ratio is applied per navigation, and the
  `api.request`, `client.error` and `client.event` spans each follow their route trace's decision
  (a child of an unsampled parent is dropped) — the audit-cap `client.event` included, so at
  `sampleRatio < 1` that event can be dropped. The decision travels in the `traceparent` flag byte
  (`01` sampled, `00` not).
- **What is exported** — five fixed span names and one named event, never a URL in a span name, no metrics SDK:

  | Span           | Started by                                                                                                                                                                                                | Attributes (allowlisted keys only)                                                                                                                                                 |
  | -------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
  | `route.change` | `NavigationStart`, or the replay of a landing navigation that ended before the chunk loaded (backdated, left open while it was in flight); ended by the paired `NavigationEnd`/`Cancel`/`Skipped`/`Error` | `evidgate.route` template, `evidgate.outcome` (`ok`/`cancelled`/`error`)                                                                                                           |
  | `api.request`  | `telemetryInterceptor`, one per same-origin `/v1` request                                                                                                                                                 | `http.request.method`, `http.route` template, `http.response.status_code`, `evidgate.request_id` (UUID only), `evidgate.api.error_*`, `evidgate.api.retryable`, `evidgate.outcome` |
  | `client.error` | `TelemetryErrorHandler` (Angular) and the `error`/`unhandledrejection` listeners                                                                                                                          | `evidgate.error.source`, `error.type`, status/api error keys, `evidgate.request_id`, current `evidgate.route` — no message attribute at all                                        |
  | `web_vital`    | LCP/INP/CLS flush                                                                                                                                                                                         | `web_vital.name`, `web_vital.value`, `web_vital.rating`, `web_vital.navigation_type`, `evidgate.route`                                                                             |

  The fifth name and the only span event this app writes belong together:
  `TelemetryService.reportEvent` records `client.event` — a **zero-duration** span attributed to
  the current `evidgate.route` (plus `evidgate.locale`) — carrying exactly one span event, and the
  only event name the exporter admits is `audit.export_capped` (the audit CSV export hit its
  10,000-row cap, 09.1.1-T9.2). It is raised by `AuditStore`
  (`src/app/features/settings/audit/audit.store.ts`) through `TelemetryService.reportEvent`, once
  per capped export. `reportEvent` is a **no-op until the lazy telemetry chunk has resolved** — it
  records into the runtime the chunk installs, so a cap hit before that (or when the visit opted
  out, or after a failed load) leaves no span rather than a buffered one. The event itself has
  **no attribute**: the name is the whole payload, so no row count, org id or filter value leaves
  the page. Any other event name is content and is dropped.

  The closed key set is `attribute-allowlist.ts` (`ALLOWED_ATTRIBUTE_KEYS` /
  `ALLOWED_RESOURCE_KEYS`); anything outside it is dropped at export, not merely unset. Fields
  such as `evidgate.locale` (`en`/`vi`) and `evidgate.request_id` are only kept in their strict
  shape. A `client.error` span is a classification and ids — source, type, route template,
  status/kind/code/retryable and the request id — and **never message text**, not even a scrubbed
  line (D-S69-Q2; the plan's privacy row is "ids only"). `ErrorReport` has no message field, the
  Angular handler transmits only the error's constructor name, and the window listeners read
  `event.error`/`event.reason`, never `event.message`.

- **First navigation.** The chunk can arrive after the landing navigation has already ended, and
  the router never replays `events`. So `provideTelemetry()`'s initializer starts the facade and
  installs the global error listeners, `start()` subscribes to `Router.events` and registers the
  visibility and CSP hooks — all **before** the dynamic import resolves — and the facade records
  that first navigation while loading, then replays it once the runtime exists
  (`telemetry.service.ts`, `recordWhileLoading` / `replayPendingNavigation`). The replayed
  `route.change` keeps the navigation's **original start and end timestamps** and the route
  template of the matched tree, so the landing page's
  `api.request`, `client.error` and `web_vital` spans continue that same trace instead of starting
  a second one or falling back to `/unknown`. A navigation still in flight when the chunk arrives
  opens its span then and is closed by its own `NavigationEnd`; a later navigation seen while the
  chunk is still loading replaces the recorded one — one slot, no queue.

- **Scrub policy.** One layer, not two, and no regular-expression text scrubber anywhere in the
  telemetry path — a property of the design, not a gap. A span _name_ is admitted only when it is
  one of the fixed constants of `telemetry-names.ts` (`SPAN_NAMES`) and an event only when its name
  is in `EVENT_NAMES` (one name: `audit.export_capped`), so a name that carries content is dropped
  rather than rewritten (`scrubbing-exporter.ts`); D-S69-Q2 removed `error.message`, so no attribute carries free text at
  all; what remains is a closed set of structured values, which is what `scrub.ts` filters: an
  allowlist of keys (`ALLOWED_ATTRIBUTE_KEYS`, anything else dropped by key) and one rule per
  key — a method token, a status range, a route _template_ (`:param`, `**`, a version prefix, or
  a plain lowercase word stays, anything else becomes `:id`; a value carrying `?`/`#` or longer
  than 300 characters is dropped), an enum (`evidgate.locale` `en`/`vi`, `evidgate.outcome`
  `ok`/`cancelled`/`error`, `error.type` identifier-shaped), a boolean, a finite number.
  `status.message` and span links are dropped while the status code stays; the instrumentation scope
  is reduced to this app's one scope name plus its version with no `schemaUrl`; resource attributes
  are filtered with `ALLOWED_RESOURCE_KEYS`. A URL never enters an attribute in the first place —
  the API path is templated by `api-path-template.ts` before it is recorded.
- **Residual risk, by construction.** The ids in a route path are recognised by shape, so a slug
  made of plain words keeps those words (`/projects/acme-corp/runs`): a static route word and a slug
  look alike, and concrete literals are the router's business (`route-template.ts`). **The text
  layer was retired by D-S69-Q2** — it had no production caller once `error.message` left the
  allowlist; the hardened `scrubText` and its ReDoS bounds live in git history at
  `42ef1da..1791502`, and a future free-text attribute would have to be restored from there.

- **Route and API templates.** `route-template.ts` concatenates the router's `routeConfig.path`
  chain and never reads a parameter _value_; `api-path-template.ts` reduces a URL to `/v1/...`
  keeping only static segments from a hand-maintained set (`/v1/projects/:id/runs`), everything
  else becoming `:id`. A spec derives that set from
  `core/http/testing/openapi-operations.fixture.json` and fails when a static segment is missing.
- **`traceparent`.** `telemetryInterceptor` is **first** in `provideApi()`'s
  `withInterceptors([...])` (`core/http/api-client.ts`): it opens the `api.request` span and sets
  the header from the span's W3C context, only when the request carries none. A request the caller
  already stamped with its own `traceparent` passes through untouched with no span (its ids are the
  ones on the wire, so a span here would be a trace nothing joins); so does one made before the
  telemetry chunk loaded, before the route template is even computed.
  `requestIdInterceptor` never overwrites a caller-set `traceparent`, so the span's ids are the
  ones on the wire and the API continues the same trace. With telemetry unloaded nothing is set
  and the T3 random `traceparent` is used unchanged. Only same-origin `/v1` requests are touched
  (`isApiRequestUrl`, [Data access](#data-access-0911-t3)).
- **Error reporting.** `TelemetryErrorHandler` wraps Angular's default handler (console output is
  unchanged) and shares one rate limit with the global listeners: **10 reports per rolling 60 s**,
  extra reports dropped silently, never queued. The budget is only spent while the facade has a
  loaded runtime: a report raised while the chunk is loading (or after a load failure) cannot be
  exported, so it is not counted and the first ten exportable reports still pass. An
  `ApiRequestError` reports `source: 'api'` with status/kind/code/retryable/request id only, never
  its message.
- **Vitals.** LCP is registered **without** `reportAllChanges`: `web-vitals` finalises it on the
  first input or when the page is hidden, and the facade emits it once per page (`lcpFlushed`) —
  never an early candidate. INP and CLS are registered with `reportAllChanges: true` and are
  **page-cumulative**: a `web_vital` span attributed to route B carries the shifts and interactions
  accumulated since page load, not only route B's own, because that is what those metrics mean. A
  metric is emitted only when it changed since the last flush, as one `web_vital` span attributed to
  the route current at flush time. Flush points: the next `NavigationStart` (the route being left —
  vitals go first, before the new route opens its trace), the tab turning hidden
  (`visibilitychange`), `pagehide`, and `shutdown()`. The page-leave paths are followed by an
  explicit `TelemetryRuntime.forceFlush`, because `BatchSpanProcessor`'s own page-leave listeners
  were registered before any span of this app existed.
- **Browser proof.** `e2e/telemetry.spec.ts` serves the production bundle from a spec-owned
  `e2e/static-server.mjs` on a free port of its own — each case decides the policy, so
  `playwright.config.ts` and `scripts/app-origin-csp.json` stay untouched — injects the deploy
  `<meta>` tags into the document it serves (original headers, CSP and nonce preserved) and
  intercepts `POST https://otlp.e2e.evidgate.test/v1/traces`, decoding the OTLP JSON. It asserts a
  `route.change` export and a `web_vital` one whose LCP was finalised by a **real** click
  (`web-vitals` ignores synthetic events), the resource's `service.name`/`service.version`, the
  closed span-name and attribute-key sets, and that no attribute value carries a query, a fragment,
  a URL or a UUID outside `evidgate.request_id`. Then the edges: a server started **without**
  `EVIDGATE_WEB_CONNECT_SRC` answers `connect-src 'self'`, the browser refuses the export and the
  page still renders with no page error; each opt-out signal produces zero collector requests and
  never loads the chunk, with a control page of the same build exporting in the same window; and a
  document with no endpoint tag emits nothing.
- **Deploy hand-over — 09.1.1-T10 and 10.2.1-T1.4.** The static hosting edge must (a) inject all
  three `<meta>` tags per deployment, the endpoint being an absolute `https:` URL, and (b) set
  `EVIDGATE_WEB_CONNECT_SRC` to that endpoint's origin when it emits the app-origin CSP — the
  committed policy keeps `connect-src 'self'` and no origin is committed to it (the pairing bullet
  above). No wildcard and no `unsafe-*` anywhere: a wrong or missing origin only stops the export,
  while a too-wide `connect-src` would weaken the CSP for every request. Opt-out needs nothing from
  the edge: 09.1.1-T9.2 decides it in the browser, from the visit's own signals, before any chunk
  is requested. What is still open is the collector — its origin, its CORS answer and its retention,
  owned by 10.3.1-T2 [OPEN] — and the edge that injects the tags and extends `connect-src`, owned by
  10.2.1-T1.4 [OPEN].

## i18n

Angular's built-in i18n (`@angular/localize` 22.2.3, ADR-0002; spiked at 22.2.0 in ADR-0008 row f) is the only translation
mechanism in this app. `angular.json` → `projects.web.i18n` declares `sourceLocale: "en"` and one
translation, `vi`:

| File                         | Role                                                       |
| ---------------------------- | ---------------------------------------------------------- |
| `src/locale/messages.xlf`    | Source catalog — generated by `ng extract-i18n`, committed |
| `src/locale/messages.vi.xlf` | Vietnamese translation — hand-maintained                   |

Conventions:

- every message has an explicit custom id `@@<area>.<name>` (today `@@app.title`). The id is the
  contract: rewording the English text must not orphan a translation, and the checks below match
  ids, not text;
- template text is marked in place — `<h1 i18n="@@app.title">Evidgate</h1>` — and ESLint fails a
  visible template string without such a marker (`@angular-eslint/template/i18n`, custom ids
  required);
- TypeScript uses the tagged form `` $localize`:@@area.name:text` ``; ESLint fails the call form
  `$localize(...)`, which carries no id, and a tagged message without an `@@id`;
- `@angular/localize/init` is configured as a build **polyfill** (`angular.json` build
  `options.polyfills`), never imported from the sources: templates with `i18n` attributes compile
  to `$localize` calls in every profile, translated or not (ADR-0008 rule 5). The unit-test
  builder inherits the build target's polyfills and additionally injects
  `@angular/localize/init` into its TestBed init file, so `ng test` needs no polyfill of its own;
- `i18nMissingTranslation: "error"`: a `trans-unit` missing from `messages.vi.xlf` fails
  `ng build` instead of shipping English text to a Vietnamese user.

Locales: **vi is the product's default language, en is the source locale.** The production
configuration localizes both (`"localize": ["en", "vi"]` → `dist/browser/en/` and
`dist/browser/vi/`), the development configuration serves `vi` only (`"localize": ["vi"]`), and
the E2E static server redirects `/` to `/vi/` ([E2E](#e2e-playwright)). Each locale bundle is held
to the W7 gzip budget on its own (see _Build budgets_ above).

Adding a message: mark it with a new id, run `npm run i18n:extract -w apps/web` to regenerate
`src/locale/messages.xlf`, add the `<target>` to `src/locale/messages.vi.xlf`, then
`npm run i18n:check -w apps/web` — it exits 1 while any locale is missing an id, has an empty
`<target>`, or drops a placeholder the source message has.

## Design reference — Web UI v2 (S50)

The screens this app implements are mocked up as static HTML in [`docs/design/web-ui/output/`](../../docs/design/web-ui/output/). Open `index.html` there for the page list, `00-components/` for the component gallery, and [`NAV.md`](../../docs/design/web-ui/output/NAV.md) for every page with its CR-D-2 phase (G1–G4). How the pages were generated and reviewed is in [`RUNS.md`](../../docs/design/web-ui/output/RUNS.md). The mockups are a reference, not code to copy: owner approval of the CR-D-2 screens (gate B2 in [`prompts-crd2/00-README.md`](../../docs/design/web-ui/prompts-crd2/00-README.md)) and the 09.1.1-T11 design tasks still come before feature screens.

What the mockups fix, and where it lands in this app:

| Mockup                                             | Content                                                                                                                                                                                                                          | Target in `apps/web`                                                  |
| -------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| `assets/evidgate.css`, `@layer tokens`             | `--eg-*` custom properties: colour roles (surface, text, border, accent, success/danger/warning/info/neutral fg+bg), type scale 12–28 px, weights, spacing, radius; dark values under `[data-theme="dark"]`                      | `src/styles/tokens.css` (09.1.1-T11.2)                                |
| `assets/evidgate.css`, `@layer layout, components` | Shell (`eg-shell`, `eg-topbar`, `eg-nav`), and components such as `eg-btn`, `eg-badge`, `eg-table`, `eg-toolbar`, `eg-dialog`, `eg-drawer`, `eg-tabs`, `eg-state`, `eg-banner`, `eg-tree`, `eg-editor`, `eg-diff`, `eg-timeline` | Shared components of 09.1.1-T7/T8 and the state sheet of 09.1.1-T11.4 |
| Nav breakpoints in `assets/evidgate.js`            | Sidebar expanded at ≥ 1280 px, icon rail at 768–1279 px, drawer below 768 px                                                                                                                                                     | Layout rules of 09.1.1-T11.3                                          |
| Nav registry in `assets/evidgate.js`               | One list of routes with label (vi + en), group, phase and parent; the sidebar is generated from it and hides routes of a later phase                                                                                             | Route table and menu config, one source for both                      |
| Locale and theme toggles                           | vi default, en; light and dark; the choice is persisted (`evidgate-locale`, `evidgate-theme`)                                                                                                                                    | i18n setup and the theme toggle of 09.1.1-T11.2                       |
| State switch on each page                          | default, loading, empty, error, 403, 412 where the page saves, and page-specific states, shown in place                                                                                                                          | The state each component and screen must render                       |

Rules the mockups keep and the app keeps too: completeness, outcome and decision are separate fields; a missing or pending result never renders as PASS; healing is proposed as a PR and never applied from the UI; controls in one row share a height, action labels do not wrap, and nothing scrolls sideways at 360 px.

## E2E (Playwright)

`playwright.config.ts` is the web E2E workspace: one `chromium` project, `retries: 2` when `CI`
is set (0 locally), `forbidOnly` on CI, `trace: 'retain-on-failure'`,
`screenshot: 'only-on-failure'`, and three reporters — `list`, `html` (into
`apps/web/playwright-report/`) and `junit` (into `apps/web/test-results/e2e-junit.xml`, read by the
01.10.1-T1.1 dogfooding).

The suite runs against the **built** application, never `ng serve`: the `webServer` block starts
`e2e/static-server.mjs`, a dependency-free Node http server over `apps/web/dist/browser`, with
correct content types for the emitted assets, no directory listing, and a traversal guard so no
request can read outside `dist/browser`. That dist is localized ([i18n](#i18n)), so the server
routes on the first path segment: `/` answers a 302 to `/vi/` (the default language), `/en/…` and
`/vi/…` resolve inside that locale's directory with SPA fallback to that locale's `index.html`,
and a first segment that is no locale directory is an ordinary SPA path answered by the default
locale's page — the root of a localized build holds no page of its own. A dist whose root holds
`index.html` (a build without `localize`) is served as that single layout, with no redirect. The
server picks an **ephemeral** high port (chosen once per run in `playwright.config.ts` and passed
on through `EVIDGATE_WEB_E2E_PORT`, so parallel worktrees never share 4200/8080/8765 or a fixed
4173), and it exits with a "run `npm run build -w apps/web`" message when the dist holds neither
a locale directory nor `index.html` — a stale dist is a loud failure, not a silent fallback to
some other page.

```sh
npm run e2e -w apps/web   # builds first (`npm run build`), then runs Playwright
npx playwright test       # inside apps/web: skips the build, needs an existing dist/browser
```

Locally the first run needs the pinned browser build once:

```sh
npx playwright install chromium
```

Specs: `e2e/smoke.spec.ts` (AC2 — the built bundle bootstraps at `/`, which redirects to `/vi/`
and renders `<html lang="vi">`, and at `/en/` which renders `lang="en"`: page title ending in `Evidgate`,
the app shell (`app-root app-shell`) with a non-empty page heading — the production bundle has no
fixture backend, so the bootstrap reads fail and the shell shows its `/unavailable` page — and no
page or console errors during load), `e2e/static-server*.spec.ts` (locale routing, SPA fallback,
and the traversal, symlink and bad-request guards of the server itself), and
`e2e/telemetry.spec.ts` (09.1.1-T9.2 — the production bundle's telemetry emission, the CSP pairing
and the privacy opt-out, each case served by a server it starts itself; see
[Telemetry](#telemetry-0911-t91-t92)).

### Shell suite on the fixtures build (09.1.1-T4)

`e2e/shell/*.spec.ts` is the shell's real-browser suite: navigation by permission, guard redirects,
the 404 that never confirms a foreign resource, keyboard and drawer focus, the scope switcher, the
theme choice, session states, axe with `color-contrast` on the shell, the 403/404 patterns and the
dev-only `/dev/ui-gallery`, and the T7/T8 real-browser checks (360px overflow, sticky table,
popover top layer, conflict dialog) and `adversarial.spec.ts` (URL tampering, `returnUrl`, cross-org ids, boot failures). It needs the dev fixture backend, so it runs against a
`fixtures` build, not the production bundle:

```sh
npm run e2e:fixtures -w apps/web   # playwright.fixtures.config.ts: builds dist/fixtures, serves it
                                   # on an ephemeral port with e2e/static-server.mjs
```

`playwright.config.ts` ignores `e2e/shell/**`, so `npm run e2e` stays the production smoke. The
fixtures suite is not a `verify.sh` stage or a CI job (STATUS §6 "Shell e2e suite is not in CI").

Vitest owns `src/**/*.spec.ts` through the Angular builder and never collects these `*.spec.ts`
files: the root `vitest.config.ts` lists only `packages/*` as projects, so `npx vitest run` stays
E2E-free.

Helm keyboard focus uses the shared unlayered `:focus-visible` rule in
`src/styles/spartan-base.css`, so layered `outline-none` utilities cannot suppress it.
The outline reuses `--eg-focus`, `--eg-focus-width` and `--eg-focus-offset` in both themes;
the checkbox selector targets its inner focusable control rather than its display-only host.
Keep this real outline even when a recipe also renders a box-shadow ring.
`spartan-theme.spec.ts` guards the rule and its cascade position; onboarding keyboard e2e
checks the focused element's computed outline.

## CI hooks for 01.7.1-T1

Consumed by 01.7.1-T1.3 (`ci.yml`, job wired **non-blocking** — `continue-on-error: true` — until
09 has screens). No workflow file lives in this workspace.

- **Job:** `e2e`, `runs-on: ubuntu-24.04` (pinned per 01.7.1-T1: `ubuntu-latest` moves to
  Ubuntu 26 on 2026-10-19 — matches the .NET jobs' pin), independent of the .NET jobs, 20-minute
  timeout. Steps: checkout → Node from `.nvmrc` (26) with npm cache → `npm ci --ignore-scripts` →
  `npx playwright install --with-deps chromium` → `npm run e2e -w apps/web`.
  Keep the browser cache step before the install so a cache hit makes `install` a no-op.
- **Build before the test run:** the job runs only `npm run e2e -w apps/web`, and that script is
  `npm run build && playwright test`, so `ci.yml` needs no separate build step. `npm run build`
  inside the workspace is `ng build` plus the W7 budget gate, so the E2E job also proves the
  bundle is inside budget. `playwright.config.ts` deliberately does not build, so a bundle
  missing from `dist/browser` stays a loud failure instead of a hidden rebuild.
- **Browser cache:** the default cache directory on Linux is `~/.cache/ms-playwright`; set
  `PLAYWRIGHT_BROWSERS_PATH: ~/.cache/ms-playwright` on the job so the path is explicit.

  ```yaml
  - uses: actions/cache@v4
    with:
      path: ~/.cache/ms-playwright
      key: playwright-${{ runner.os }}-chromium-${{ hashFiles('package-lock.json') }}
      restore-keys: playwright-${{ runner.os }}-chromium-
  ```

  The lock-file hash pins the cache to the `@playwright/test` version, so bumping the runner
  invalidates it exactly. `chromium` is the only browser installed, so the key names it.

- **Artifacts on failure:** the `list` + `html` reporters and `trace: 'retain-on-failure'` write
  into `apps/web/playwright-report/` and `apps/web/test-results/` (both git-ignored). Upload both
  with `if: failure()`, `retention-days: 14` (01.7.1 §8), artifact name `playwright-report`; the
  `.zip` traces in `test-results/` open in `npx playwright show-trace`. The `junit` reporter writes
  `apps/web/test-results/e2e-junit.xml` beside them, the E2E counterpart of the unit-test JUnit
  XML that the dogfooding of 01.10.1-T1.1 consumes.
- **Retries:** 2 on CI (`process.env.CI`), 0 locally; `forbidOnly` is set on CI so a committed
  `test.only` fails the job instead of silently shrinking the suite.
