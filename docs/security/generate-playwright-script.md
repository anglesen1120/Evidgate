# Generating a Playwright script locally: limits and guarantees

`evidgate generate` (contracts/cli.md §16) turns an approved manual test case into
one Playwright spec and registers it as a `draft`. The exploration and the binding
happen on the operator's machine; this page states what the CLI enforces and what
it cannot prove, so a reviewer does not read more into a green generation than
the code does.

## What runs where

1. The server resolves the case, the environment's base URL and allowed origins,
   the revision hash and the exploration caps. A refused case or environment stops
   the command before any browser starts, and no URL is ever accepted from a flag.
2. `@playwright/test` (>= 1.63) is resolved from the current working directory; the
   CLI never downloads a browser. A missing or older install is
   `playwright_unavailable`.
3. A headless Chromium opens the approved base URL, runs the optional `--seed`
   module once, and the binder evaluates each case step against the live page.
4. The emitter writes `<script_id>.spec.ts` under the real `--out` directory.
   The file name comes only from the script id, and the atomic replace swaps a
   symlink at that name instead of writing through it.
5. The spec and its step bindings are registered with one request carrying
   `Idempotency-Key` equal to the fingerprint of the script identity. When
   registration fails the file stays on disk, the command exits 3 with the
   server's error code, and nothing is retried.
6. Page evidence, when the server allows it, is uploaded under the registered
   script (next section). A failed upload changes neither the script nor the
   exit code.

## What page evidence is uploaded

A reviewer sees what the generator saw: for every distinct page state a step was
bound on, one masked outline (`a11y_snapshot`) with the step numbers, and, where
the project asks for it, a screenshot. Nothing else observed during exploration
leaves the machine: no DOM snapshot (`dom_snapshot` is not captured), cookie,
storage state, header or page address. Besides these files the server receives the
spec text, its content hash and one binding record per step
(`script-step-binding.v1.json`). The `--seed` file is read locally, never
uploaded, logged or embedded in the spec. Output prints ids, counts, closed
reasons and the file path.

**The server decides.** The generation context carries a closed `capture` object;
a server that sends none gets nothing. The CLI reads no project policy itself.

- **Outline.** Taken after the step's pre-action check, before its action, with
  the same builder and masker the Playwright adapter uses. It holds roles, a few
  states and names: no field value, selected option, address or free text. A name
  is also left out when it repeats a value a case step types or names as a secret
  (in an action the CLI cannot read, the text its quote marks pair up; an
  apostrophe or a typographic single quote can hide a value), a query or fragment value of
  an open frame, a cookie value or a field's value on that page, and secret-shaped
  text is redacted. A value shorter than three characters is not matched this way.
  On a page with frames the document says `element` scope.
- **Screenshot.** Only when the project has **its own** capture row enabling
  `screenshot` (the kind's default does not count), at most 10 per run, with
  every form field covered by Playwright's `mask`. The server refuses a
  screenshot upload without that row.
- **What the masking does not catch.** A secret the page shows that has no
  recognisable shape and matches nothing listed above (what the seed script typed,
  kept in web storage or sent as a header is not collected, nor is a value from a
  field or address of an earlier page, from the path of an address or from a
  fragment's route path such as `#/invite/<code>`); a hidden input's value repeated in another
  element's name; a field whose value equals its own label (the label is kept);
  typed content in a `contenteditable` element that has no `textbox` role. A
  screenshot covers the fields Playwright can reach (not those inside a closed
  shadow root) and nothing else: every other pixel of the page, personal data
  included, is in the picture, and the secret scan reads the file's bytes, so it
  finds nothing drawn in it.
- **Access.** Both kinds are stored as `sensitive`. A file is served only after
  completion and secret scan, only through `download-url`, and only with
  `artifact:read_sensitive`; the list (`authoring:read`) shows such a caller no
  way to open it. A script keeps at most 20 files; storage quota, retention,
  deletion and the orphan sweeps treat them like any artifact.
- **Failure.** Capture that fails or does not fit its small share of the session
  counts as `capture_unavailable` for that page. An upload that is refused, over
  quota, over the file limit or too slow is counted under a closed reason. The
  script stays registered and the command exits 0.

## The destructive-word rule

A step that names an action which changes or spends something real is checked
for its target, but **the exploration never clicks it**: a missed click costs a
retry, a wrong one costs data. The words live in `packages/cli/src/generate/destructive.ts` and
match whole words, case-insensitively, after NFC normalisation:

- English: delete/delete(s)/deleted/deleting, remove/remove(s)/removed/removing,
  pay/pays/paying/paid, payment(s), purchase(s)/purchased/purchasing,
  buy/buys/buying/bought, send/sends/sending/sent, transfer(s)/transferred/transferring,
  refund(s)/refunded/refunding, "submit order(s)" (with an optional article or
  possessive between the verb and the noun).
- Vietnamese: xóa/xoá, thanh toán, mua, gửi, chuyển tiền, hoàn tiền, hủy/huỷ, and
  the same words without tone marks (xoa, thanh toan, mua, gui, chuyen tien,
  hoan tien, huy).

The list is a word list, not a classifier: a destructive action described in
other words, a typo, another language or an icon-only button is not caught.

**The generated spec is not covered by this rule.** A flagged step with no
expected result is recorded `bound`, and the spec **clicks it when you run it**,
because running the case means performing it. A flagged step with an expected
result is `unbound` (nothing was clicked, so the result could not be checked)
and the spec fails there. Later steps that need the element the click would have
produced are `element_not_reached`. Read a spec before running it against data
you care about.

## Writing steps the rules can read

Names are matched from the step's words. A name that contains a sentence word
such as `display` or `page` is read only when it is quoted: write
`Type "Ada" into the "Display name" field`. A step the rules cannot read is
`unbound` with `no_candidate`.

## What the origin guard enforces

The exploration browser is guarded at the request level, not only at navigation:

- A local forward proxy sits in front of Chromium (launched with the proxy's
  `<-loopback>` bypass removed), so CONNECT tunnels and absolute-form HTTP
  requests — subresources, `fetch`/XHR, iframes, popups, WebSockets,
  service-worker traffic and every redirect hop — are checked against the
  approved **host and port** before a connection is made.
- The address **class** (public, private or loopback) is fixed at session start.
  Every connection resolves the host again and dials only addresses of that
  class, so a later DNS answer cannot move to another class. It can move to
  another address of the same class: the addresses themselves are not pinned.
- Context-level routing checks the full origin, **scheme included**, and refuses
  `data:`, `blob:`, `file:` and `javascript:` navigations, off-origin requests
  and WebSocket URLs before the network stack sees them. Redirect hops reach
  only the proxy, so their scheme is not checked.
- A refusal surfaces as `origin_not_allowed`; the message names no host, path or
  address.

## What the origin guard cannot prove

- **Not a sandbox.** The `--seed` module is imported into the CLI's own Node
  process and runs with the operator's privileges. It can read local files or open
  its own network connections; the guard only covers traffic that goes through the
  Chromium instance it launched.
- **Not a trust decision about the approved origin.** An origin approved in the
  environment revision is allowed to serve whatever it serves, including content
  that redirects within the same origin, embeds third-party content it proxies
  itself, or changes after approval. The guard enforces the origin boundary, not
  the origin's behaviour.
- **Not a browser-isolation guarantee.** It relies on the resolved
  `@playwright/test` and its Chromium being unmodified and on the browser
  honouring its proxy and routing hooks. A tampered browser, a browser bug, an
  OS-level proxy bypass or another process on the machine is outside its reach.
- **Not a data-loss boundary.** It bounds what the exploration browser can reach
  and how much it visits (pages, steps, wall clock, DOM bytes), but it does not
  make a safe-looking action on the approved origin harmless.
- **Not evidence of correctness.** A bound step records that a target existed,
  was unique, visible and enabled at exploration time; it does not prove the
  generated spec passes, which is what running it under `npx playwright test`
  answers.

## Emitted code policy

The emitted spec imports only `@playwright/test`, configures `baseURL`, wraps
each case step in `test.step`, and prints every untrusted string (title, step
text, accessible name, locator value, URL) only through `JSON.stringify` with
line/paragraph separators and lone surrogates escaped. No comment, timestamp or
random id is emitted. An `unbound` step throws
`evidgate: step N is unbound (<reason>)` at its own position — never `skip`,
`fixme` or a soft assertion — so later steps do not run and the spec is red. The
locator policy forbids XPath, `nth()`, positional CSS, selector-engine prefixes
and `force: true`.

Before the spec is written or registered, `@evidgate/healing-validator` parses it
(never runs it) and refuses anything outside the shape the emitter prints, as well
as `skip`/`fixme`, `force: true`, swallowed errors, mocked responses, disabled
network checks and unbounded retry. A refusal writes and sends nothing. This
checks the text on the caller's machine only: the server does not lint, and a
client that skips this step can register any text it likes. The same holds for
page evidence: the server checks a file's size, checksum, type and owner and scans
it, but it cannot prove the client masked it.

The rule grammar the binder uses to classify a step's action and expected text
lives in `packages/cli/src/generate/stepTokens.ts` and
`packages/cli/src/generate/stepRules.ts`; `packages/cli/src/generate/binding.ts`
matches the parsed target against the explored page. A change to the grammar is
a change to those modules and their tests.
