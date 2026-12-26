# contracts/

Source of truth for wire formats: `openapi.yaml` (OpenAPI 3.1) and JSON Schemas
(00 §5.2). Consumed by C# DTO contract tests, the generated `packages/sdk` TS
client and the server-side JSON Schema validation (01.3.2).

## Layout

- `openapi.yaml` — OpenAPI 3.1 spec. Every 00 §9.3 endpoint row (V1 and
  V2-tagged) is a stub operation; `/internal/*` routes never appear here
  (00 §9.1). Servers mount under `/v1`.
- `schemas/*.vN.json` — versioned JSON Schema 2020-12 documents
  (`event-envelope.v1.json` per 00 §9.4).
- `adapter/*.vN.json` — adapter protocol v1 schemas (00 §10, 04 D6):
  `capability.v1.json` and `config.v1.json` (the run-create configuration
  document, T97).
- `adapter/operations/*.vN.json` — one schema per protocol operation
  (`discover`, `prepare`, `execute`, `collect`, `cleanup`); `execute` and
  `collect` reference the 00 §9.4 envelope by `$id` instead of copying it
  (04.7.1-T1.2). Negotiation rules: `adapter/README.md`.
- `manifest/*.vN.json` — `manifest.v1.json` is the
  `POST /v1/projects/{p}/manifests` request body (05.1.1-T1.1), referenced from
  `openapi.yaml` so the spec body and the schema file cannot drift.
- `examples/` — documents used by the conventions gate.
- `events/ordering.md` — the event ordering, restart and sequence-gap contract of
  `POST /v1/runs/{r}/events` (04.1.1-T4): arrival order is storage order, readers order by
  `(producer_id, sequence)`, gap detection is derived from `producer_slot.last_sequence`, and the
  first-event `queued → running` lock order. The envelope schema itself lives in
  `schemas/event-envelope.v1.json`.
- `evidence/artifact-kind-defaults.v1.json` — the static per-kind artifact
  defaults (media types + `max_bytes`, capture enabled) that apply only when a
  project has no `artifact_kind_policy` row, plus the 8 KiB cap on the
  `POST /v1/artifacts/upload-url` request body (00 §9.3, 06.1.2-T3, D-A9 /
  D-S46-Q1). A data file, not a schema: it sits outside `schemas/`,
  `adapter/` and `manifest/`, so neither runtime loader compiles it.
- `cli.md` — the `evidgate` CLI contract (04.2.1-T2, OI-04-06): exit-code
  registry, `EVIDGATE_*` configuration and precedence, token sources, stderr
  error codes and redaction rules. Owned across the 04.2.x stories.
- `permissions.json` — the single source of every `resource:action` string
  (00 §2, 02 D2): the platform permission catalogue plus the nine built-in roles
  and their grants. Migration 0010 seeds it into `public.permission` /
  `public.role` / `public.role_permission`, and
  `scripts/generate-permissions.py` renders the C# `Permissions` constants from
  it (`scripts/check-permissions-drift.sh` fails when either side lags).
- `permissions.schema.json` — the JSON Schema 2020-12 shape of that file.
  Deliberately NOT under `schemas/`, `adapter/` or `manifest/`: both runtime
  loaders compile every `*.json` under those three roots, and this is a build-time catalogue, not a
  request body. Validated by `tests/Contract.Tests/PermissionCatalogueTests.cs`.
- `rls-exceptions.txt` — the RLS exception list (02.6.1-T1.4): one
  `public.<table> <platform|catalogue|mechanism>` entry per table that is not
  org-scoped, with a `#` reason. The single source both the CI lint (02.6.1-T2)
  and the boot-time isolation self-check read — the latter embeds this file into
  `Evidgate.BuildingBlocks.Persistence` at build time, so a published process
  cannot start without it.
- `.spectral.yaml` (repo root) — lint ruleset; custom rules live in
  `scripts/spectral/`. Enforced by `scripts/check-contract-conventions.sh`.

## Addressing a schema from another schema

Every `*.json` under `schemas/`, `adapter/` (recursively) and `manifest/` is
loaded by both validators — server (`ContractSchemaSet`, Corvus) and CLI
(`loadContractSchemas`, Ajv 8) — and keyed by file name without `.json`
(`event-envelope.v1`, `execute.v1`, `manifest.v1`). A schema references a sibling
by its canonical URI — `urn:evidgate:contract:<key>` — never by a relative path:
`execute.v1.json` uses
`{"$ref": "urn:evidgate:contract:event-envelope.v1#/$defs/event"}`. Both runtimes
resolve those references from the loaded set only (file-system and HTTP
resolution are off), and two files that would share a key fail the load.

## Operation conventions

Every operation declares:

- `x-permission` — its 00 §9.3 permission (T51). The literal `none` is
  reserved for the routes that reach no tenant permission at all:
  `POST /v1/ci/token`, which must set `x-auth`
  naming the credential (`ingest_token`), `POST /v1/agents/token`
  (`x-auth: agent_assertion`), and the pre-tenant browser routes
  `GET /v1/auth/providers` (the configured sign-in providers, a closed list of
  names), `GET /v1/auth/oidc/{provider}/start` and `/callback` (00 §5.4.8, 02 §4.2),
  which take no credential at all and set `x-auth: anonymous` with
  `security: []`. 02.3.1-T2 extends the same pre-tenant browser surface with
  `POST /v1/auth/invite-token` (invite staging, `x-auth: anonymous`,
  `security: []`) and the explicit second-provider link
  (`POST /v1/auth/link/{provider}`, `GET`/`DELETE /v1/auth/link/pending`,
  `POST /v1/auth/link/confirm`): those four act only on the caller's own
  `__Host-evidgate_session` cookie, hold no catalogue permission and reach no
  tenant, so they are `none` with `x-auth: user_session` and
  `security: - sessionCookie: []` — which is also why the viewer and
  `ci_producer` deny matrices derive them as unpermissioned. 02.3.4 extends the
  same pre-tenant browser surface with the email magic-link pair
  (`POST /v1/auth/magic-link/request`, `POST /v1/auth/magic-link/verify`):
  anonymous with `x-auth: anonymous` and `security: []`, the first staging a
  short-lived `__Host-evidgate_magic` cookie and the second consuming the link
  token and issuing the ordinary session cookie pair. Self-service sign-up starts
  at `POST /v1/auth/sign-up` (`x-auth: anonymous`, `security: []`, XSRF-exempt):
  it writes only the pending-login cookie the shared callback reads. The email provider
  bounce/complaint webhook (`POST /v1/webhooks/email-provider`) is the one
  non-browser anonymous route: no session, no tenant, `x-auth: anonymous` with
  `security: []`, signed by the provider and verified over the raw body inside
  the handler. The literal
  `authenticated` is for signed-in members acting without a catalogue permission
  (`x-auth: user_session`). `GET` and `POST /v1/orgs` list the caller's organizations or
  create one before a tenant is selected. `GET /v1/me/permissions` is tenant-scoped:
  active membership is required, but it reads only the caller's own effective grants.
  The server side is the allowlisted `[AuthenticatedMember]` handler gate (`Architecture.Tests`).
- `x-version` — `v1` or `v2`, matching the 00 §9.3 V2 tag.

Shared `components/parameters` carry the 00 §9.1 conventions: `cursor` and
`limit` (default 50, max 200), `Idempotency-Key` (≤ 128 chars, 00 §7),
`If-Match` and `X-XSRF-TOKEN`. A route whose ordering or bound differs declares
its own parameter component and names it in its 00 §9.3 row: `RunAttemptCursor`,
`RunEvidenceRevisionCursor`, `PolicyRevisionCursor`, and for
`GET /v1/suite-revisions/{r}/execution-plan` `ExecutionPlanCursor` with
`ExecutionPlanLimit` (default 200, max 500, 04.2.2-T3); the shared `Limit`
stays 50/200 and `check-contract-conventions` pins that. Mutations must reference `Idempotency-Key`
unless listed in the exemption list (below); every cookie-authenticated
mutation references `X-XSRF-TOKEN`, while bearer-only routes (e.g. the V2
agent job routes) must not (T38). The server enforces that header host-wide
(02.3.2-T1: middleware in `ApiHost`, so a new mutating route is covered the
moment it is served): a cookie-authenticated `POST`/`PUT`/`PATCH`/`DELETE`
without a validating pair answers 403 `csrf_failed`, the `/v1/auth/link/*`
`POST` and `DELETE` routes included. `POST /v1/auth/invite-token` and the
anonymous magic-link pair (`POST /v1/auth/magic-link/request` and
`POST /v1/auth/magic-link/verify`) and `POST /v1/auth/sign-up` are the
exemptions, because they _set_ or consume their own cookie rather than
authenticating with a session cookie
(their mandatory `application/json` body is the defence). All
error responses reference
`components/schemas/ErrorEnvelope`; a 429 and a 503 always carry `Retry-After` — the route's own
value where it has one (`EVIDGATE__LOGIN__RETRYAFTERSECONDS` on the pre-tenant auth routes),
otherwise the envelope filter's default `60` (00 §9.2).

The support-grant surface (02.8.1) is the one place a tenant admin reads and decides
operator access: `GET /v1/orgs/{o}/support-grants` (`support:read`) is a keyset page
whose `state` is derived as `requested`, `approved`, `revoked` or `expired`; an
authenticated caller who is not an active member of `{o}` is refused at tenant resolution
with `403 forbidden` (the same body for an unknown org, so the answer never discloses
which org ids exist), and `404 not_found` is answered only for a resolved tenant that
differs from `{o}`.
`POST /v1/support-grants/{g}/approve` and `/revoke` (`support:approve`) answer a bodyless
`200`. Approval takes its approver from the authenticated principal only — never from a
body or header — and refuses a principal who is not an active `tenant_admin` of the
grant's org with `403 approver_not_tenant_admin`, a grant that is no longer requested
with `409 grant_not_requested`, and self-approval with `422 approver_must_differ`; revoke
refuses an already revoked grant with `409 grant_already_revoked`. Both mutations keep
`Idempotency-Key`, so neither appears in the exemption list below: a missing or over-long
key is `400 request_invalid` and writes nothing, a key already used for a different grant
is `409 idempotency_conflict`, and a replay of the same request answers the stored `200`
with no second audit row. A decision that lost a race to a concurrent change is
`412 precondition_failed` and wrote nothing. On approval, a lock wait that deadlocked
or was cut short is the retryable `503 unavailable`, nothing written; either route also
answers that same retryable `503 unavailable` (with `Retry-After`) when the
organization's audit chain is busy.
The operator's request is not a `/v1` route and is not in this contract: a platform operator
files it with `POST /internal/operator/support-grants` on the operator origin (session cookie,
`Idempotency-Key`), and `operator_user_id` in a grant is that operator's `platform_operator` id.
`support:grant` stays in the permission catalogue.

The healing AI opt-in surface (08.5.3-T3) is the org's two-person consent to send healing context to the
deployment's configured provider: `GET /v1/orgs/{o}/healing/optin-requests` (`healing:triage`) is a keyset
page on `(requested_at, id)` descending whose requested rows past their window show as `expired` without a
write; `POST /v1/orgs/{o}/healing/optin-requests` (`healing:configure`) requests a consent naming the
configured provider and a canonical scope (`{"all": true}` or 1..100 live project ids), conflicts with a live
request or active consent as `409 optin_already_requested`, and closes stale requests first;
`POST /v1/orgs/{o}/healing/optin-requests/{id}/approve` requires `test_data_only_acknowledged: true`,
refuses a self-approval with `403 approver_must_differ`, and answers `409 optin_not_requested` otherwise;
`POST …/{id}/reject` (any holder, including the requester's self-withdraw) and `POST …/{id}/revoke` require a
1..256 character reason storable in audit metadata (`422 optin_invalid` otherwise) and answer `409
optin_not_requested` or `409 optin_not_active`. All four mutations take `Idempotency-Key`; missing or
invalid domain values are `422 optin_invalid`, an unknown or other-tenant id is `404`, and the three close
bodies are closed schemas under `contracts/schemas/healing-optin-*.v1.json`.

The draft surface (03.6.1) is the editable file set a dry run and a pull request are made from:
`POST /v1/projects/{p}/drafts` and `GET /v1/projects/{p}/drafts` (`draft:write`, `case:read`),
plus `GET /v1/drafts/{d}` and `PATCH /v1/drafts/{d}` (`case:read`, `draft:write`). The two
un-nested routes evaluate their permission against the draft's own project, so a caller holding
`draft:write` in project A gets no access to a draft of project B in the same org; an unknown id,
another project's id and another tenant's id all answer the same `404 not_found`. The author is the
caller's active membership, never a body member (no active membership is `403 draft_author_required`).
Authentication and authorization run before field validation and before `If-Match` parsing on all four
routes. A body that is not JSON (400), over 256 KiB (413) or carries unstorable text (422) is answered by
the shared reader before the permission check, so those refusals are visible to an unpermitted caller.

The template registry (03.5.1) is read-only: `GET /v1/templates` is a keyset page on `(created_at, id)`
with optional `kind`, `platform`, `level` and `purpose` filters (03.1.4 AC3: a value outside the closed
catalogue is `422 request_invalid` naming the member), and `GET /v1/templates/{t}` answers one row with its
`conformance_rules`. Both require `case:read`. Active built-ins (`org_id IS NULL`) are visible to every member role, plus the
caller's own org rows; an inactive row, another org's row and an unknown id all answer the same `404 not_found`.

`ETag` is the quoted draft `version`. `PATCH` requires both `If-Match` and `Idempotency-Key`: a missing
or malformed `If-Match` is `422 request_invalid` with an `If-Match` detail (`required` when absent), a stale
one is `412 precondition_failed` with the current `version` in `error.details`, and a successful write
increments `version` by exactly one and returns its quoted value. Content changes are refused with `409
draft_state_conflict` unless the draft is in `draft`; the state machine is 00 §8.10. Invalid content is
`422 draft_invalid` with the field named in `error.details`; an unknown `status` filter is the same code,
while a malformed cursor or an out-of-range limit is `422 request_invalid`. Both request bodies are capped
at 256 KiB (`x-max-bytes`, answered as `413 payload_too_large` before the body is read): 1–200 files, `path`
and `body_ref` 1–512 characters, `path` relative with no backslash, parent segment or control character,
unique paths, `body_sha` `sha256:<64 hex>`, `base_commit` `^[0-9a-f]{7,64}$`, and a `provenance` object of
at most 4096 UTF-8 bytes. The list is a keyset page on `(created_at, id)` (`cursor`/`limit`, default 50, max 200) with an optional `status` filter.

The requirement input routes record a member's attachment before any intake exists: `GET
/v1/projects/{p}/authoring/inputs/upload-policy` (`authoring:generate`) answers the effective size and media-type limits
of the two requirement kinds; `POST /v1/projects/{p}/authoring/inputs/upload-url` (`authoring:generate`, signed-in
members) mints a run-less `requirement_document` or `requirement_image` artifact through the same kind policy,
checksum and staging-key path as the producer upload, cleans `file_name` as data only, and answers `429 quota_exceeded`
when the project's or organization's `artifact_gb_month` counter has no room; `POST
/v1/projects/{p}/authoring/inputs/{a}/complete` (`authoring:generate`, only the member who asked for the URL) commits
the verdict through the one shared completion writer, a repeated or concurrent call answers the stored outcome with no
second audit row, and a run-bound row or another member's upload is `404 artifact_not_found`; the read at `GET
/v1/projects/{p}/authoring/inputs/{a}` (`authoring:read`) answers the upload and scan state without content. The
producer upload routes refuse the two requirement kinds (`422 kind_unknown`).

The requirement intake pair (`POST /v1/projects/{p}/authoring/intakes`, `authoring:generate`, and `GET
/v1/projects/{p}/authoring/intakes/{i}`, `authoring:read`) records one input of a project's generation: inline
`text`, a `docx`/`pdf` artifact of kind `requirement_document`, or an `image` artifact of kind
`requirement_image`. The server validates the body against `schemas/authoring-generation-intake.v1.json` (the OpenAPI
`CreateIntakeRequest` union repeats its per-kind members for typed clients, and a contract test keeps the two equal):
closed per `kind`, capped at
1 MiB (`x-max-bytes`, `413 payload_too_large`), and deliberately silent on text length and declared sizes — the
command answers those as `422 request_invalid` with `details[].reason` `empty_input`, `size_limit_exceeded`,
`media_type_not_allowed` (for text also `invalid_text`, `secret_value_detected`), which a schema refusal could not
carry. A missing `Idempotency-Key` is `400`, a replay of the same key and body `200`, a second
intake of the same artifact `409 idempotency_conflict`, another tenant's or project's id `404`. The read answers
`state` (`received`, `extracting`, `ready`, `rejected`), `eta_class` (`short`, `long`) while it waits, the closed
`failure_code` of a rejected extraction, the hash and code-point count of the extracted text and the resolved `caps`
(snake_case; `extraction_timeout` is a `TimeSpan` string such as `00:00:20`) — never the extracted text. The two
artifact kinds also extend the artifact-kind enum (`CaptureOptionsView.kinds` now has ten rows).

The role profile surface (13.2.2-T3) is a project's custom, append-only style profiles and the
read-only platform catalogue they are cloned from: `GET`/`POST /v1/projects/{p}/role-profiles`
(`authoring:read`, `project:write`), `GET`/`PUT /v1/projects/{p}/role-profiles/{id}`, `GET
/v1/projects/{p}/role-profiles/{id}/versions` and `GET /v1/role-prompt-templates?locale=&output_kind=`
(`authoring:read`). The content document is `schemas/role-profile.v1.json` (closed, all five members
required: `name` 1..80, `description` 0..300, `style_instructions` 0..1500 code points, `language`
`vi`|`en`, unique non-empty `allowed_output_kinds`), and `content_hash` is `sha256:` over the RFC 8785
canonical form of `{"content": <document>, "retired": <bool>}`. `POST` takes exactly one of `content`
and `clone_seed` (`{id, seed_version}`, copying the template's `profile_defaults` into version 1); `PUT`
takes `content` and `retired`, requires `If-Match` (the head version in quotes; missing or malformed is
`422 request_invalid` on `If-Match`, stale is `412 precondition_failed` with the current version in
`error.details`, compared before the no-op decision) and `Idempotency-Key` (scoped to the profile id),
answers `201` with a new version's `Receipt` and `200` with the head's when content and `retired` are
unchanged. The version and profile reads carry `ETag: "<version_no>"`; an unknown id or version, another
project's or another tenant's profile are one `404 not_found`, and a credential scoped to a sibling
project is `403`. Validation failures are `422 request_invalid` with `details[].path` naming the member
(`/content/...`, `/clone_seed/...`, `/reason`, `/retired`, or a query/header parameter) and `reason` in
`required`, `invalid`, `too_long`, `invalid_text`, `secret_value_detected`, `not_allowed_value`,
`duplicate`, `profile_quota_exceeded` (20 custom profiles per project, an owner-configurable tenant
ceiling default 200). Bodies are capped at 32 KiB (`413 payload_too_large`); lock contention past 5 s
is `503 unavailable`. The catalogue never serves the prompt body.

`Idempotency-Key` exemptions (00-grounded, enforced by the spectral
`evg-mutation-idempotency` rule — keep this list, the function's
`IDEMPOTENCY_EXEMPT` map and the helper's `IDEM_EXEMPT` in sync):

- `POST /v1/orgs/{o}/service-identities` — the response carries the agent's private key once and is never
  replayed; a retried create makes a second identity the admin revokes. `DELETE /v1/service-identities/{s}` —
  revocation is a row state, so a repeat answers the same `204` and writes no second audit row.
  `POST /v1/agents/token` — each exchange spends one assertion id and mints a fresh token (02.5.1).
- `POST /v1/hosted-workers/token` — as the agent exchange: each success spends one assertion id and mints a
  fresh token for Evidgate's own hosted worker.
- `POST /v1/ci/token` — each exchange authenticates the project credential and mints a
  fresh token. The response contains a bearer secret and is never cached for replay.
- `POST /v1/projects/{p}/ingest-tokens`,
  `POST /v1/ingest-tokens/{t}/rotate`, `POST /v1/projects/{p}/api-tokens` — the response carries a one-time
  secret (an ingest token or an API token). The idempotency store persists
  response bodies, and a secret must never be stored in the clear (00 §5.7 S3), so
  these responses are never replayed and no key is honoured; a retried create makes
  a second secret the admin can revoke (02.4.2, 02.4.4).
- `POST /v1/projects/{p}/authoring/reports/{r}/shares` — the `201` carries the link's one-time token, so it is never
  replayed and no key is honoured; a retry issues a second link that can be revoked.
  `DELETE /v1/projects/{p}/authoring/reports/{r}/shares/{s}` — revocation is a row state: a repeat answers the same
  `204` and writes no second audit row (13.10.3).
- `POST /v1/dev/session` — Development-only route: it only sets the
  session cookies of one fixed development user, so a repeat replaces the caller's own session.
- `POST /v1/projects/{p}/case-registrations` — content idempotent: cases are keyed by `evidgate.id`,
  revisions by hash and suites by slug, so the same tree writes no catalog or audit row and a
  stored response (which would keep customer paths) is not needed.
- `POST /v1/runs/{r}/events` — per-event `event_id` dedupe is the arbiter; a
  batch-level key cannot cover per-event acks (00 §9.4).
- `POST /v1/drafts/{d}/pull-request` — idempotent by `(branch, commit)`
  (00 §9.3).
- `POST /v1/jobs/{j}/heartbeat` — naturally idempotent: the server extends
  only the current epoch (00 §9.3).
- `POST /v1/projects/{p}/policies` — the RFC 8785 content hash is the
  idempotency key: an identical body returns the stored revision (`200`), a
  different body is a new revision, never a conflict (07.1.1 §5).
- `PUT /v1/projects/{p}/retention` — naturally idempotent: the same body
  upserts the same two windows on `(org_id, project_id)`, so a replay creates
  no second row and cannot change the answer (06.4.1 §5).
- `PUT /v1/projects/{p}/artifact-kind-policy/{kind}` — the row is upserted on
  `(org_id, project_id, kind)`, so a replay stores the same five knobs and
  changes no answer; it is not a candidate for `Idempotency-Key` because the
  write is audited on every successful call — an identical repeated `PUT`
  writes another `artifact_kind_policy.set` row, recording the previous
  default it found. The same holds for the redaction rules the body may carry
  (06.2.2): a list replaces the kind's declared set, `[]` clears it and an
  omitted member leaves it untouched, so a replay stores the same set and the
  rules never accumulate.
- `PUT /v1/orgs/{o}/notification-preferences` — naturally idempotent under
  `If-Match`: the same body writes the same one value on `(org_id, category)`,
  a second save at the resulting version is a no-op, and a stale tag is `412`
  without writing a row (02.10.1).
- `POST /v1/projects/{p}/authoring/generations/estimate` — a read expressed as
  `POST` because it takes the create body: nothing is stored, held or sent, so a
  replay can change nothing (13.3.1).
- `POST /v1/projects/{p}/generated-scripts/context` — a read expressed as `POST`
  because it takes a body: it creates no resource; each successful call writes one
  read audit row (13.5.1).
- `POST /v1/projects/{p}/tracker-connections/{provider}/authorize` — no
  connection is created: the route draws a one-time consent `state` (only its
  SHA-256 is stored, bound to the caller, org and project for ten minutes) and
  answers the tracker URL; a retry mints a fresh state and nothing is bound
  until the callback consumes one (13.10.4).
- `POST /v1/projects/{p}/tracker-connections/{c}/write-consent`,
  `POST /v1/projects/{p}/tracker/issues/preview` — the first draws a one-time
  consent `state` like the connect route; the second is a read expressed as
  `POST` that stores nothing and calls no tracker (13.10.4).
- `POST /v1/projects/{p}/tracker-connections/{c}/import-preview`,
  `POST /v1/projects/{p}/tracker-connections/{c}/import` — the preview reads one
  provider page and stores nothing; the import upserts each issue on its
  provider id and appends a requirement version only when the normalized body
  hash changed, so a replay creates no second row or version (13.10.4).
  Both are `project:write`: the provider is read with the connecting admin's
  token. A Jira connection is bound to the first site it imports.
  A partial scan's `next_cursor` is opaque; a null cursor with a stop reason restarts from the first page. When too
  many children wait for a parent to fit a cursor, the reason is `parent_overflow`: narrow the filter or import the
  epics first. Either re-read is idempotent.
- `POST /v1/projects/{p}/tracker-connections/{c}/sync` — claims the connection's one
  running sync and writes the outbox task in the same transaction, answering 202
  with the status. A request while a run is queued or running (or its lease has not
  run out), or inside the wait a throttling provider asked for, queues nothing and
  answers the current status; an expired lease lets the
  next request claim again, so there is one run at a time per connection and the
  request repeats to one task. `GET` on the same path (`project:read`) reports the
  state, times, outcome and counts; no selection text and no token (13.10.4).
- `POST /v1/auth/invite-token`, `POST /v1/auth/link/{provider}` — no resource
  is created: the first validates the presented token and stages it in the
  short-lived `__Host-evidgate_invite` cookie, the second answers a state cookie
  and the provider's authorization URL (02.3.1-T2). A repeat rewrites the
  browser's own cookie and nothing else, so there is no body to replay and no
  key that could change the answer.
- `POST /v1/auth/sign-up` — no resource is created: the answer is a state cookie
  and Google's authorization URL, and a repeat replaces the browser's own pending
  state.
- `POST /v1/webhooks/email-provider` — the provider signs and replays each event
  under its own event id (`svix-id`): the same id and body is 204 with nothing
  changed and the same id with another body is 409 `idempotency_conflict`, so no
  client-supplied `Idempotency-Key` applies.
- `POST /v1/auth/magic-link/request`, `POST /v1/auth/magic-link/verify` — the
  request creates no resource in the response: it answers the same `202` and
  stages a short-lived `__Host-evidgate_magic` cookie, so a repeat rewrites only
  the browser's own cookie; the verify consumes the magic cookie and the token
  once, and a replay answers the same `401 token_invalid` without a second
  session (02.3.4).
- `DELETE /v1/auth/link/pending` — `DELETE` of the browser's own staging is
  idempotent by contract: `204` whether or not a staged link existed
  (02.3.1-T2 Q4).
- `POST /v1/auth/link/confirm` — one `__Host-evidgate_link` staging buys one
  confirmation and is deleted on every terminal outcome, so a replay cannot
  write a second identity; the store itself converges on `already_linked`
  (02.3.1-T2 Q4, AC6).
- `DELETE /v1/auth/sessions/{s}`, `POST /v1/auth/sessions/revoke-all`,
  `POST /v1/auth/users/{u}/sessions/revoke-all`, `POST /v1/auth/logout`,
  `DELETE /v1/api-tokens/{t}` — revocation is a row state: the first call sets
  `revoked_at`, a repeat of the delete answers the same `404 not_found` on the
  dead row (the API token's answers the same `204`), a repeat of either
  `revoke-all` the same `204` — and no second audit row, because nothing was
  revoked — and a replay of a logged-out cookie is `401 session_revoked` — so a
  key could change nothing the second time (02.3.2-T2.1 §5, AC4/AC8; 02.3.2-T3).
- `PATCH /v1/me` — the body sets one column (`preferred_locale`) to one of two
  values, so a replay would write the same state, and the `If-Match` version makes
  a retry that re-sends the already-applied version answer `412
precondition_failed` instead of applying twice (02.3.1-T3).
- `POST /v1/projects/{p}/webhook-endpoints` — the `201` carries the endpoint's signing secret, so like the other
  one-time-secret creates it is never replayed and no key is honoured; a retry registers a second endpoint or is
  refused `409 endpoint_url_taken`. `PATCH /v1/projects/{p}/webhook-endpoints/{e}` is guarded by `If-Match` (the
  endpoint `version`, also its `ETag`), so a replay of the applied version answers `412`.
  `DELETE /v1/projects/{p}/webhook-endpoints/{e}` — a soft delete (`state: deleted`, history kept): a repeat finds no
  live row, answers `404 not_found` and writes no second audit row (07.6.3).

- `DELETE /v1/projects/{p}/hosted-origins/{origin}` — removal sets `removed_at` and keeps the row: a repeat finds no
  live row, answers `404 not_found` and writes no second audit row, so a key could change nothing.

## Validation corpus (`fixtures/contracts/`, 01.3.2-T2)

The accept/reject vectors both runtime validators must agree on live in
`fixtures/contracts/` — see `fixtures/contracts/README.md` for the vector and
verdict-sidecar format. Parity is a gate: a vector the Corvus (xUnit) and Ajv
(Vitest) suites disagree on fails both builds.

## Versioning and deprecation (AC5)

- **Breaking change ⇒ new major**: a new `/vN` server block in
  `openapi.yaml` (paths stay unprefixed) or a new `*.vN.json` schema file.
  Additive changes (new optional fields, new operations) are minor and stay
  in the current version.
- JSON Schema files are immutable once referenced: bump the `*.vN.json`
  suffix and the `$id`, never edit a shipped version in place.
- An adapter `protocol.major` the server does not support is rejected (00
  §10); capability schema bumps therefore follow the protocol major.
- Deprecation is announced in-field before removal: mark the operation
  `deprecated: true` in the spec (or document the sunset note in its
  `description`) and announce the removal version; only then may it be
  removed in a later major.
