# contracts/cli.md — CLI contract registry

The `@evidgate/cli` (`evidgate`) contract: exit codes, configuration, token
sources, error codes and output rules. 00 §9.3 records the gate exit codes and
points here; the file is owned across the 04.2.x stories (04.2.1 §3/§5). Wire
formats stay in [openapi.yaml](openapi.yaml) and [schemas/](schemas/); this file
holds only the process-level contract.

## 1. Scope and ownership

- 04.2.1-T2 (M1) created the file: exit codes, configuration, token sources,
  error codes, output and redaction rules. This closes OI-04-06 in the
  [open-items register](../plans/open-items/02-catalog-ingest-runs-evidence.md).
- 04.2.1-T1 adds the auth-exchange section: `auth login`, the token cache
  location; its `binding_pending` / `binding_conflict` rows were retired by D-NO-GITHUB.
- 04.2.2-T1 adds `manifests upload` and §8 (the manifest upload, its published
  body cap and the 401 purge); 04.2.2-T2 adds `runs create` (§9).
- 04.2.3 adds §11: the spool format, its caps, `EVIDGATE_SPOOL_DIR` /
  `EVIDGATE_SPOOL_MAX_BYTES` / `EVIDGATE_SEND_DEADLINE`, the spool error family,
  and the `events send` and `runs finalize` commands.
- 04.2.4-T2 adds `quickstart` (§10); 04.2.4-T1 adds `artifacts upload` (§12) with
  its journal, its allowed-directory guard and the presigned-URL redaction rule.
- 04.9.1 adds `replay` and the replay exit codes 10–19 (04.9.1-T4).
- 07.6.1 adds `gate` and §13 (the exit codes, the body it refuses and the
  `--json` member order); 07.7.1 adds the advisory exit rule; 07.8.1 adds
  `gate --release --target`.
- 03.5.1 records `evidgate init`.
- 13.5.1-T1.5 adds §16: `generate` turns an approved manual test case into one
  Playwright spec against one approved environment, and adds the five local
  refusal codes `seed_unreadable`, `playwright_unavailable`, `origin_not_allowed`,
  `exploration_failed` and `locator_policy_violation` to §5.
- 13.5.1-T5.2 adds §18 (`scripts pull`, `scripts verify`); 13.5.1-T5.3 adds the
  `--origin` / `--scripts` flags of §9 and the pins of §15.
- `manifests build` adds §14: build a manifest from a suite revision's execution
  plan and a Playwright list report, before `manifests upload` sends it.
- 03.4.3-T1 adds §17: `catalog push` registers customer-owned tests and suites
  from CI and adds the local refusal codes `catalog_tree_refused` and
  `catalog_conflict`.
- 05.5.2-T4 adds the shard stop: exit codes 4/5, `runs exec` (§15.5),
  `--shard-max-duration` on `manifests build` and `run`, `stopped_by` on
  `runs finalize` (§11.7), and `shard_timeout` in the gate `missing` list (§13).

Command registry: a command is one `CommandDefinition` entry — `name`
(space-separated words, e.g. `config check`), `summary`, `requireToken`, an
optional `options` (node:util `parseArgs` option config, merged with the global
options for that command), an optional `positionals` usage string and an
optional `validateConfig(config)` pre-flight check. `main` calls
`validateConfig` right after `resolveConfig` and before the `--verbose` config
dump, so a command can refuse an unusable configuration without that dump
echoing the offending value (04.2.4-T2 `quickstart` project guard). The
dispatcher resolves the command by the longest registered name that prefixes the
positionals and passes the remaining positionals; `CommandContext` is
`{ config, io, env, values, positionals, deps, maskSecret }`. For `runs exec`
it also carries `commandArgv`: everything after a literal `--`, exactly as
typed, absent when `--` was not given. `deps` is the
transport/back-off seam `main` forwards from its optional 4th argument
(`ExchangeDeps`: `fetch`, `sleep`, plus the optional guard timer seams
`setTimer`, `clearTimer`, `pollIntervalMs`, `requestTimeoutMs`); `maskSecret`
writes a raw
`::add-mask::<value>` line to stdout, only for a registered secret without a
CR/LF (the redacting writer would otherwise turn the mask into `[REDACTED]`).
Adding a command is one registry entry, never a dispatcher edit. Help column
width is computed from the longest command name + 2.

## 2. Exit codes

Exit codes are the process exit status. Auth and configuration subcodes never
change the exit code; they appear only as the stderr `error.code` (§5).
`CliError` always exits `Error` (3) — it has no exit-code override, so a subcode
can never change the exit code. `CommandDefinition.run` and `main` return
`Promise<ProcessExitCode>`; `ExitCode` stays the closed union of the codes the
CLI chooses, and the only passthrough is `ChildExitCode`, a branded `number`
made with `childExitCode(n)` and returned only by `runs exec` (§15.5) for the
child's own exit status unchanged (0–255). Every other command returns a
registered `ExitCode` member. For `run` and `runs exec`, the stop codes 4 and 5
win over the child's own status. `128 + signal` is returned when a child was
killed by a signal and was not stopped by the guard.

| Code  | Name           | Meaning                                                             |
| ----- | -------------- | ------------------------------------------------------------------- |
| 0     | `Ok`           | success; `gate` PASS                                                |
| 1     | `Fail`         | `gate` FAIL (07.6.1)                                                |
| 2     | `Inconclusive` | `gate` INCONCLUSIVE, or still `pending` when `--wait` ends (07.6.1) |
| 3     | `Error`        | tool, usage, configuration, transport or auth error                 |
| 4     | `Canceled`     | the run was canceled while `run` or `runs exec` ran the shard       |
| 5     | `ShardTimeout` | the shard ran past its `shard_max_duration` time limit              |
| 10–19 | reserved       | replay (04.9.1-T4), `[OPEN]` — not emitted by any command yet       |

`gate` exits 2 only for `INCONCLUSIVE` or a run still `pending`: at the
deadline, or when the deadline itself cut the final request off before it
answered. The timer that ended the request decides that cut, not a clock
reading: it stays exit 2 when an earlier attempt in the same poll was retried
after a `5xx`/`429`, while a `401` refresh that outlives the wait exits 3
`request_failed`. A final poll the server answers `5xx`/`429` past the
bounded retries, or whose decision body breaks or is aborted after its headers,
is exit 3 even when an earlier poll answered `pending`; no such path may exit 0.

A `401` on a poll is answered by one refresh per token: the refresh is spent until
a replay with the refreshed token produces an accepted answer (a decision body,
pending or decided). A replayed `5xx`/`429`/transport failure says nothing about
the token and does not restore it, so a server alternating `401` and `503` mints
once for the whole wait. Each accepted answer restores the refresh, so a `--wait`
spanning several token lifetimes keeps going, while a `401` on the replay right
after a refresh still exits 3 with no further refresh.

The replay range is reserved, not defined: 04.9.1-T4 assigns one code each to a
refused grant, an engine-pin mismatch, a timeout and a partial upload, and
records them here. Until then no command emits 10–19.

## 3. Configuration

`resolveConfig(input)` reads three sources. Precedence is explicit `--flag` >
`EVIDGATE_*` env > built-in default (AC5: env wins over flag defaults).

| Field            | Env                        | Flag                   | Required | Validation                                                                  |
| ---------------- | -------------------------- | ---------------------- | -------- | --------------------------------------------------------------------------- |
| apiUrl           | `EVIDGATE_API_URL`         | `--api-url`            | yes      | absolute URL; no query or fragment; see the rules below                     |
| project          | `EVIDGATE_PROJECT`         | `--project`            | yes      | trimmed non-empty; no whitespace, no Unicode control or format characters   |
| env              | `EVIDGATE_ENV`             | —                      | no       | trimmed, lower-cased; see the rules below                                   |
| ingestToken      | `EVIDGATE_INGEST_TOKEN`    | —                      | no       |                                                                             |
| devToken         | `EVIDGATE_DEV_TOKEN`       | —                      | no       |                                                                             |
| apiToken         | `EVIDGATE_API_TOKEN`       | —                      | no       | an `evg_` project API token; env only, see the bullet below and §4          |
| cacheDir         | `EVIDGATE_CACHE_DIR`       | —                      | no       | absolute path; see the rules below                                          |
| verbose / json   | —                          | `--verbose` / `--json` | no       |                                                                             |
| spoolDir         | `EVIDGATE_SPOOL_DIR`       | —                      | §11 only | trimmed, absolute-resolved; a control character is `invalid_config`         |
| spoolMaxBytes    | `EVIDGATE_SPOOL_MAX_BYTES` | —                      | no       | positive decimal bytes ≤ 1 TiB; default 268435456 (256 MiB)                 |
| sendDeadlineMs   | `EVIDGATE_SEND_DEADLINE`   | —                      | no       | `<n>` seconds or `<n>s` / `<n>m` / `<n>h`; default 1800000 ms, ceiling 24 h |
| uploadDeadlineMs | `EVIDGATE_UPLOAD_DEADLINE` | —                      | §12 only | `<n>` seconds or `<n>s` / `<n>m` / `<n>h`; default 1800000 ms, ceiling 24 h |

- An empty-string env value counts as unset.
- Token values are never accepted from flags: argv is visible in `ps`.
- `EVIDGATE_API_TOKEN` (an `evg_<prefix>_<secret>` project API token) is read
  from the environment only. It is not a token source: it never counts toward
  the `missing_config` token-source entry, it is used only by a command that
  says so (`generate`, §16), and `resolveConfig` never reads it into
  `resolveTokenSource`. It is registered for redaction like the other tokens.
- `generate` takes its case id, environment key, seed path and output directory only
  from flags (`--case`, `--env`, `--seed`, `--out`); `--seed` and `--out` are not
  configuration fields and `resolveConfig` never reads them.
- `EVIDGATE_ENV`, after trim and lower-casing, must match
  `^[a-z0-9][a-z0-9._-]{0,31}$`. Otherwise exit 3 `invalid_config` with the
  message `invalid configuration: EVIDGATE_ENV: has an invalid value`; the
  value is never echoed.
- `EVIDGATE_PROJECT` / `--project` rejects any Unicode control (`\p{Cc}`) or
  format (`\p{Cf}`) character and any whitespace. The message is
  `invalid configuration: EVIDGATE_PROJECT (or --project): must not contain whitespace or control characters`
  and does not echo the value.
- `EVIDGATE_API_URL` / `--api-url` must be an absolute URL. The scheme is
  `https:`, or `http:` only for loopback hosts (`localhost`, `127.0.0.1`,
  `[::1]`). No userinfo. Every rejection exits 3 `invalid_config` with the
  message `invalid configuration: EVIDGATE_API_URL (or --api-url): <reason>`,
  where `<reason>` is one of: `must not contain a query or fragment` (any `?` or
  `#` in the raw value), `is not an absolute URL` (an unparseable value),
  `must not contain userinfo`, `http: is only allowed for loopback hosts
(localhost, 127.0.0.1, [::1])`, or `unsupported scheme '<scheme>' (expected
https:)`. The value is never echoed. The normalised value is
  `url.origin + url.pathname` with a trailing `/` removed.
- `EVIDGATE_API_URL` / `--api-url` is the API root **without** the version
  prefix. The openapi document declares `servers: - url: /v1`, so the CLI appends
  `/v1` to every API call (`POST /v1/ci/token`, `POST /v1/projects/{p}/manifests`).
  A value that already ends in `/v1` therefore yields `/v1/v1`; this is not
  validated against (there is no rule forbidding it), so pass the root.
- `EVIDGATE_CACHE_DIR` is used as-is; when unset the default is
  `%LOCALAPPDATA%\evidgate` on Windows, else `$XDG_CACHE_HOME/evidgate`, else
  `<home>/.cache/evidgate`. A relative `EVIDGATE_CACHE_DIR` is exit 3
  `invalid_config` naming the variable; the value is never echoed. A relative
  `XDG_CACHE_HOME` or `LOCALAPPDATA` is ignored and the next default is used
  (XDG Base Directory spec), never an error.
- `EVIDGATE_SPOOL_DIR` is required by the spool commands only (`events send`,
  `runs finalize` — §11), not by `resolveConfig`: it is `undefined` when unset,
  so every other command runs without it. A value is trimmed and
  absolute-resolved (a relative one is anchored at the process's current
  directory, the rule the reporter applies); a control or format character is
  exit 3 `invalid_config` naming the variable. The two spool commands refuse an
  unset value in their `validateConfig` pre-flight with exit 3 `missing_config`
  `missing configuration: EVIDGATE_SPOOL_DIR`, before the token work and before
  the `--verbose` dump (§1).
- `EVIDGATE_SPOOL_MAX_BYTES` caps one run's spool directory (§11). A positive
  decimal byte count, default `268435456` (256 MiB), at most `1099511627776`
  (1 TiB); zero, a fraction, a unit suffix, junk and a larger value are exit 3
  `invalid_config` naming the variable, never echoing the value.
- `EVIDGATE_SEND_DEADLINE` is one deadline for a whole `events send`, as a bare
  integer number of seconds or `<n>s`, `<n>m`, `<n>h`; default `1800000`
  (30 minutes), ceiling `86400000` (24 hours). Zero, a fraction, `1d` and a
  longer deadline are exit 3 `invalid_config` naming the variable.
- `EVIDGATE_UPLOAD_DEADLINE` is the same grammar, default and ceiling for one
  `artifacts upload` (§12.3): `1800000` ms unless set, at most `86400000` ms, and
  zero, a fraction, an unknown suffix or a longer value are exit 3
  `invalid_config` naming the variable, never echoing the value. It is resolved
  lazily too, by `artifacts upload` only (`resolveUploadDeadlineMs`, §12.3), so a
  malformed value never breaks another command.
- All three spool values are resolved lazily, by `events send` and `runs
finalize` only (`resolveSpoolSettings`, memoised on first use): a malformed
  `EVIDGATE_SPOOL_MAX_BYTES` or `EVIDGATE_SEND_DEADLINE` is `invalid_config` for
  those two commands and never breaks `runs create`, `auth login` or any other
  command that does not touch the spool. `EVIDGATE_UPLOAD_DEADLINE` is not one of
  them: it is `artifacts upload`'s own lazily resolved value (the bullet above),
  read by no other command.
- Missing required configuration is a `CliError` with exit 3 and code
  `missing_config`; the message lists every missing name at once, for example
  `missing configuration: EVIDGATE_API_URL (or --api-url), EVIDGATE_PROJECT (or --project)`.
  When a token is required and no source is set, the list also carries
  `a token source: EVIDGATE_INGEST_TOKEN or EVIDGATE_DEV_TOKEN`.

## 4. Token sources and order

`getToken()` resolves the bearer in this order: `EVIDGATE_INGEST_TOKEN` →
`EVIDGATE_DEV_TOKEN`. `EVIDGATE_API_TOKEN` is not in this order.

- `EVIDGATE_API_TOKEN` is never sent to `POST /v1/ci/token` and never sent as
  an ingest bearer, even when it is the only variable set (that is
  `missing_config`, §3). The cache key (§7) never includes it.
- The dev path is used only when no ingest source is set (AC8). After
  the guard below it is exchanged at `POST /v1/ci/token` exactly like an ingest
  token (one code path, the token cache included); the returned `ci_producer`
  token is the bearer and `getToken()` returns `{ token, source: 'dev' }`. The
  Api never accepts the raw dev token on a CI route (D-S177-Q1, amends AC8's
  earlier "no network call"). A failed dev exchange uses the ingest error codes
  and exit codes of this section.
- `[DECISION]` The dev token is exchanged only when `EVIDGATE_ENV` is exactly
  `dev` (after trim and lower-casing) **and** the API URL host is loopback
  (`localhost`, `127.0.0.1`, `[::1]`). The reason: the dev token is a real
  ingest token (the seed mints it) and the env label is self-declared, so the target must also be
  local. The env check runs first: `staging` or `prod` exits 3 with
  `dev_token_refused` (`EVIDGATE_DEV_TOKEN is refused when EVIDGATE_ENV=<env>`);
  unset or any other value exits 3 with `dev_token_refused` and the hint
  `set EVIDGATE_ENV=dev`. A non-loopback host exits 3 with `dev_token_refused`
  and the message `EVIDGATE_DEV_TOKEN is only sent to a loopback API URL` plus
  the hint `point EVIDGATE_API_URL at the local dev stack (http://127.0.0.1:8080)`.
  This is fail-closed and stricter than AC8's staging/prod minimum.
- An ingest source is exchanged at `POST /v1/ci/token` with the JSON body
  `{"ingest_token":"egt_…"}`. No provider bearer grant or binding challenge is
  accepted. The project is not sent: the server scopes the token
  to the credential's project (00 §9.1). The reply is
  `{token, expires_at, project_id, permission_set}`; a 2xx body without a
  non-empty `token`, an RFC 3339 `expires_at` and a UUID `project_id` is exit 3
  `exchange_failed` (the body is never echoed).
- No source at all is `missing_config` (§3).

## 5. Errors

`CliError { code: string; message: string; hint?: string; requestId?: string }`.
It always exits 3 (`ExitCode.Error`); the constructor takes no exit-code
override.

Every line the CLI writes to stderr starts with `evidgate: `, so no line can
start with `::` (a GitHub workflow command). Multi-line messages and `--verbose`
stacks are split and each line is prefixed. Values interpolated into an error
message (unknown command text, `parseArgs` messages, `EVIDGATE_ENV` in
`dev_token_refused`) have control and format characters escaped as `\uXXXX`, and
newlines never pass through. The escaped set is `\p{Cc}`, `\p{Cf}`, `\p{Zl}` and
`\p{Zp}`, so U+2028 and U+2029 (line and paragraph separators) are escaped too.

stderr line format:

- `evidgate: error <code>: <message>`
- `evidgate: hint: <hint>` when a hint is present
- `evidgate: request_id: <id>` when the server returned one
- `evidgate: detail: <detail>` once per server `error.details[]` entry, after the
  hint/request_id lines

Server-supplied text fields — the envelope `message`, `request_id` (from the body
or the `X-Request-Id` header fallback) and each detail `path`/`reason` — are
processed in one fixed order: (1) `redact()`, so a registered secret straddling
the cut can never leave a clear-text prefix; (2) cap to the first 200 Unicode
code points, never splitting a surrogate pair or an escape; (3) escape control
characters as above.

A `detail:` line is `index=<n> path=<p> reason=<r>`: `index=` is printed only when
the entry's `index` is a number, `path=` only when its `path` is a string, and
`reason=` only when its `reason` is a string. A detail whose `reason` is missing
or not a string makes the whole envelope unusable, so the reply falls back to the
command's fallback code (`request_failed` for the project-scoped commands
`manifests upload` and `runs create`) with no `detail:` lines (fail closed). At
most 50 `detail:` lines are printed; more collapse into one final
`evidgate: detail: (<k> more)` line. `detail:` lines are printed only by
project-scoped commands (`manifests upload`, `runs create`); the token exchange
(`auth login`, `getToken`) never prints them.

The CLI prints the server's own `path`/`reason` text, after redaction, capping and
escaping. That no submitted value is echoed, and that a parameter is named by
position (`#n`) rather than by value, is the server contract (05.1.1, openapi
`createManifest`), not a CLI guarantee.

| Code                                    | Exit | Meaning                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| --------------------------------------- | ---- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `usage`                                 | 3    | unknown command or flag, or a missing flag value; a one-line help pointer follows                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| `write_failed`                          | 3    | `quickstart --write`, `runs create --capture-config-out` or `generate --out` could not create or write the file (permissions, read-only filesystem, full disk, I/O); the message is fixed and never names the path                                                                                                                                                                                                                                                                                                                                                                                |
| `missing_config`                        | 3    | a required field or token source is unset; the message lists every missing name at once                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `invalid_config`                        | 3    | a value fails validation; the message names the variable and does not echo the value                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `dev_token_refused`                     | 3    | `EVIDGATE_DEV_TOKEN` set while `EVIDGATE_ENV` is not exactly `dev`, or the API URL host is not loopback                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `transport`                             | 3    | the exchange request failed at the network layer, timed out (30 s) or was refused a redirect                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `exchange_failed`                       | 3    | a non-2xx reply without a usable error envelope, or a 2xx body that fails validation; the body is never echoed                                                                                                                                                                                                                                                                                                                                                                                                                                                                                    |
| `token_cache_error`                     | 3    | `auth logout` could not delete the token cache; the message names the operation, never a token value. A cache **write** that fails is not this code: it is one stderr warning and the command continues (§7)                                                                                                                                                                                                                                                                                                                                                                                      |
| `manifest_target_env_invalid`           | 3    | a target environment name fails `^[a-z0-9][a-z0-9_-]{0,63}$`, or more than 32 targets are supplied; refused before the token is read                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `manifest_target_env_duplicate`         | 3    | a target environment name is repeated; refused before the token is read                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `manifest_environment_revision_invalid` | 3    | the environment revision id is not a UUID; refused before the token is read                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `manifest_shards_invalid`               | 3    | `--shards` is neither an integer from 1 to 256 nor `per-execution` (refused before the token is read), or the resolved count is above the execution count or 256 (refused after the plan read, before the output file is created, §14.2)                                                                                                                                                                                                                                                                                                                                                          |
| `manifest_unreadable`                   | 3    | the manifest file could not be read (missing, unreadable, not a regular file or empty); the message names the errno code, never the path or the content                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `manifest_too_large`                    | 3    | the manifest file is larger than the server's published manifest body cap (openapi `x-evidgate-limits.manifest_bytes`, 32 MiB by default); refused locally, before any request                                                                                                                                                                                                                                                                                                                                                                                                                    |
| `manifest_report_unreadable`            | 3    | the Playwright list report cannot be read as a bounded regular file; no token acquisition or API request                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `manifest_report_invalid`               | 3    | the Playwright list report has invalid JSON or an unsupported/malformed report shape                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `manifest_variant_invalid`              | 3    | local variant metadata or parameters cannot produce a valid canonical variant identity; refused while the report is parsed                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| `manifest_variant_unrepresentable`      | 3    | the variant identity is valid but its parameters cannot be carried in a manifest (keys must be lowercase, values strings only); refused after the plan is read, naming the test                                                                                                                                                                                                                                                                                                                                                                                                                   |
| `manifest_variant_unsupported`          | 3    | `manifests build --all-members` and the execution plan lists a member with parameters; no file is written (§14.6)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| `manifest_invalid`                      | 3    | the built document fails the packaged `manifest.v1` validation before any write (local guard; the same code coming from a server is still passed through verbatim, §8) ; also refused before the document is built when the exact size of its `planned_executions` array (members × target environments) is already over the 32 MiB `manifest.v1` cap (§14.4)                                                                                                                                                                                                                                     |
| `response_too_large`                    | 3    | a server answer, success or error, is larger than the response cap (§5.1); raised while the body is read, never retried; the message and hint name no URL, token or body byte                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `response_read_failed`                  | 3    | the body of a server answer ended or failed (abort, timeout, socket) before the end, on a 2xx answer or while the CLI reads it; never retried by the command's own call path (`callApi`) on a 2xx, with two deliberate exceptions: `events send` retries a cut 2xx acknowledgement as a transport failure under its send deadline (§11), and `gate` keeps its own decision reader, where a cut body is a retryable transient that ends as `request_failed` when the `--wait` runs out; the text names no URL, token or body byte; distinct from `response_too_large` and a complete non-JSON body |
| `request_too_large`                     | 3    | a request body is larger than the cap of its route (§5.2); refused: this request is not sent and is not retried; the message names the route template and the two numbers, never a body byte, path or token                                                                                                                                                                                                                                                                                                                                                                                       |
| `manifest_test_unmapped`                | 3    | a local test has no matching execution-plan member; no manifest is written                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| `manifest_test_ambiguous`               | 3    | a local test matches more than one execution-plan member; no manifest is written                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `manifest_test_duplicate`               | 3    | two local tests have the same `evidgate.id` and `variant_hash`; refused, never deduplicated                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `manifest_plan_invalid`                 | 3    | the execution plan is unusable: empty, a member or page is malformed, a page names another suite revision, a cursor repeats or a non-null cursor is empty, one case revision and variant is listed twice, the plan changed while it was read, a variant is not the one the plan lists, or the members are not a full case × variant matrix per target environment                                                                                                                                                                                                                                 |
| `manifest_input_too_large`              | 3    | a manifest-build input is over its cap: more than 10,000 tests in the report, more than 20 plan pages, or more than 10,000 plan members                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `manifest_plan_member_unexercised`      | 3    | at least one execution-plan member has no local test; at most 20 member identities are named, with a count of the remainder                                                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `manifest_output_exists`                | 3    | the manifest output path already exists, including a symlink; the command never overwrites it                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `manifest_output_unwritable`            | 3    | exclusive creation or writing of the manifest output failed; no credential or file content is echoed                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `request_failed`                        | 3    | a non-2xx reply from a project-scoped command (`manifests upload`, `runs create`) without a usable error envelope, or a 2xx body that fails validation; the body is never echoed                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `transport_failed`                      | 3    | an `events send` request failed at the network layer or before a reply (connection refused, the 30 s per-request timeout aborting it, a refused redirect); retried while the send deadline allows and reported only when the retries or the deadline are exhausted                                                                                                                                                                                                                                                                                                                                |
| `deadline_exceeded`                     | 3    | `events send` or `artifacts upload` would have to sleep past `EVIDGATE_SEND_DEADLINE` / `EVIDGATE_UPLOAD_DEADLINE`; nothing further is dispatched, and the message names the last error's code, status and `request_id` (plus the unsent batch range for a send)                                                                                                                                                                                                                                                                                                                                  |
| `ack_mismatch`                          | 3    | an events 200 whose acks are not one per event, in request order, for the same `event_id` and `accepted`/`duplicate`, or whose counts disagree, or whose body is not an object; nothing advances                                                                                                                                                                                                                                                                                                                                                                                                  |
| `invalid_spool_line`                    | 3    | a line handed to the CLI intake is not one JSON envelope with an advancing integer `sequence`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `invalid_spool_id`                      | 3    | a run or producer id is not a safe spool path segment, or resolves outside the spool root                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                         |
| `invalid_spool_max_bytes`               | 3    | a spool cap that is not a positive integer (`EVIDGATE_SPOOL_MAX_BYTES` parsing is `invalid_config`)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                               |
| `invalid_spool_input`                   | 3    | `events send --from` input is unreadable or malformed (blank line, invalid UTF-8, bad `sequence`/`producer_id`); see §11                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `envelope_invalid`                      | 3    | a line fails the Ajv envelope schema; the message names the line and adds one `detail:` per schema path                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `event_too_large`                       | 3    | one event cannot fit a 1 MiB batch on its own; the message names its `event_id` and `sequence`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                    |
| `spool_cap_exceeded`                    | 3    | the run directory would cross `EVIDGATE_SPOOL_MAX_BYTES`; nothing was written; names the run and the unsent range                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| `spool_corrupt`                         | 3    | a spool line or `cursor.json` that is neither a torn tail nor valid (an `acked_count` above `last_acked_sequence` included), or a line longer than the 32 MiB per-line guard; the message names the chunk and line                                                                                                                                                                                                                                                                                                                                                                                |
| `spool_missing`                         | 3    | no spool exists for that run and producer (never written, or purged)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `spool_locked`                          | 3    | a live process holds `spool.lock`, a live taker holds the `spool.lock.takeover` mutex while breaking a stale lock, or a live reporter holds `writer.lock` (§11.2, D-S56-Q8), for that producer directory; the message names its pid                                                                                                                                                                                                                                                                                                                                                               |
| `spool_unsafe_path`                     | 3    | a spool path is not a real, owned object — a symlink, another user's directory, or a non-file where a file belongs — or the lock could not be created (the filesystem cannot hard-link) or inspected (an I/O errno); hint: an owned, symlink-free spool on a filesystem with hard links                                                                                                                                                                                                                                                                                                           |
| `invalid_ack`                           | 3    | a cursor advance that is not a contiguous prefix already durable in the spool (internal guard)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                    |
| `unsent_events`                         | 3    | `runs finalize` refused: the spool still holds unacked events; the message names the run and the unsent range                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `upload_path_refused`                   | 3    | `artifacts upload --file` is empty, has a control character, is missing/unreadable, is not a regular file (symlink, FIFO, device, directory), changed between the allow-list check and the open, or its real path is outside the allowed roots; refused before any request (§12)                                                                                                                                                                                                                                                                                                                  |
| `sensitivity_unconfirmed`               | 3    | raised only by the uploader used as a library: it asked for a `sensitive` artifact and the `upload-url` answer does not say `sensitive`; nothing is uploaded (§12)                                                                                                                                                                                                                                                                                                                                                                                                                                |
| `upload_too_large`                      | 3    | the file is larger than the kind's static cap (`artifact-kind-defaults.v1.json`); refused before any request. A project policy cap is the server's 413 `payload_too_large`, surfaced verbatim (§12)                                                                                                                                                                                                                                                                                                                                                                                               |
| `upload_checksum_mismatch`              | 3    | the file changed between the hash pass and the streaming PUT (size or digest), so the upload was aborted: no `complete`, never retried; the message names the mismatch, never the bytes (§12)                                                                                                                                                                                                                                                                                                                                                                                                     |
| `upload_put_failed`                     | 3    | the object store refused the PUT (its XML/text body is never echoed), or the presigned URL expired and no renewal was left; retried only for 408/429/5xx/transport (§12)                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `artifact_rejected`                     | 3    | `complete` committed `state: rejected`: the message names the artifact id and the server's `failure_code`, with no retry. A re-run asks `complete` again (a rejection is replayable), so a re-run never reports `ready` for rejected bytes (§12)                                                                                                                                                                                                                                                                                                                                                  |
| `seed_unreadable`                       | 3    | `generate --seed` is missing, unreadable, not a regular file, larger than 256 KiB or does not export a default function; the message never carries seed text                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `playwright_unavailable`                | 3    | `generate` cannot resolve `@playwright/test` (>= 1.63) from the current working directory; the CLI never downloads a browser                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `origin_not_allowed`                    | 3    | `generate` refused a navigation, redirect, request, seed start or emitted URL outside the approved environment origin(s); nothing is written or registered                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| `exploration_failed`                    | 3    | the exploration session exceeded a cap, the seed threw at runtime, or the binder returned an unusable step set; nothing is written or registered                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `locator_policy_violation`              | 3    | `generate` bound or received a locator outside the policy (XPath, `nth`, positional CSS, selector-engine prefix) or a malformed binding, or the emitted script failed the lint; nothing is written or registered                                                                                                                                                                                                                                                                                                                                                                                  |
| `script_download_invalid`               | 3    | `scripts pull`: an answer is not a revision, its text does not match its hash or does not carry exactly its own marker line, or the script list does not parse; nothing is written (§18)                                                                                                                                                                                                                                                                                                                                                                                                          |
| `script_local_change`                   | 3    | `scripts pull` without `--force` would replace a file that holds neither the new nor the previously listed text, or is not a regular file; nothing is written (§18)                                                                                                                                                                                                                                                                                                                                                                                                                               |
| `script_list_invalid`                   | 3    | `evidgate-scripts.json` is missing where required, unreadable, too large or not the closed shape of §18                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| `script_changed`                        | 3    | a listed script file differs from its listed hash (§9, §15, §18)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `script_line_endings`                   | 3    | a listed script file differs only by CRLF line endings (§18)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `script_missing`                        | 3    | a listed script file is absent (§18)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `script_unlisted`                       | 3    | a script file of the directory carries a marker line and is not listed (§18)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `script_unreadable`                     | 3    | the script directory, or a script file the list does not name, cannot be read; only its name is printed (§18)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `script_limit`                          | 3    | more than 200 scripts to pull or selected to pin (§15, §18); a list file with more than 200 entries is `script_list_invalid`                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `catalog_tree_refused`                  | 3    | `catalog push` refused the local tree before any token or request: a selected file is unreadable, not valid UTF-8, holds a NUL or is over a cap; a sidecar or suite manifest is not valid YAML or lacks its `cases`/`suites` list; or the body would exceed 16 MiB (§17). The message names the escaped relative path, never an absolute path, file body or token                                                                                                                                                                                                                                 |
| `catalog_conflict`                      | 3    | `catalog push` received a 200 report with one or more case conflicts; the complete report is printed first, then the command exits 3 with this code. Other cases and suites in that request were still processed (§17)                                                                                                                                                                                                                                                                                                                                                                            |
| `internal_error`                        | 3    | an unexpected exception; the message is redacted, and the stack is printed only under `--verbose` (also redacted)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |

An uncaught exception, an unhandled rejection or a stdout/stderr `'error'`
(EPIPE) exits 3 `internal_error` — never 1. `bin.ts` routes its backstop through
the redacting io and writes one redacted `evidgate: error internal_error: …`
line (EPIPE on stdout exits 3 silently).

Any other server `error.code` that matches `^[a-z][a-z0-9_]{0,63}$` is echoed
verbatim as `error.code` (for example `token_invalid`,
`token_unknown`, `token_revoked`, `token_expired`,
`rate_limited`, `unavailable`, `manifest_invalid`); a code that
does not match becomes the command's fallback code (`exchange_failed` for the
exchange, `request_failed` for the project-scoped commands). `request_id` comes
from the body `error.request_id`, else the `X-Request-Id` header. A 429 from the
token exchange
(`POST /v1/ci/token`) is retried once after `Retry-After` (clamped to 0–60 s, default
1 s); `manifests upload` does not retry (§8). 401/403/409 are never retried. No
server subcode changes the exit code.

- `Retry-After` is delta-seconds (digits only) or an HTTP-date; a missing header
  or any other value is 1 s.
- A `transport` error prints a fixed message and never echoes the request URL or
  a credential.
- A 401/403 purge failure never hides the server code: the cache delete is
  best-effort and the original `ExchangeAuthError` propagates.
- The spool family (`invalid_spool_line`, `invalid_spool_id`,
  `invalid_spool_max_bytes`, `invalid_spool_input`, `envelope_invalid`,
  `event_too_large`, `spool_cap_exceeded`, `spool_corrupt`, `spool_missing`,
  `spool_locked`, `spool_unsafe_path`, `invalid_ack`, `unsent_events`) is raised
  by `events send` and `runs finalize` (§11) and exits 3 without a server call:
  each message names the
  run and, where it exists, the chunk/line or the unsent sequence range, and never
  a token. `spool.lock` and `cursor.json` hold no credential. `spool_locked`,
  `spool_missing` and `unsent_events` carry a hint (wait for the running process,
  run the reporter or `events send` first); none of them retries anything.
- `transport_failed`, `deadline_exceeded` and `ack_mismatch` come from the send
  path (§11.6), not from the spool: the first after the retry loop or the send
  deadline is exhausted, the second when the next wait would reach the deadline,
  the third when a 200's acks cannot be trusted. None of them advances the cursor,
  and none is a server `error.code`. `deadline_exceeded` is also the upload path's
  one synthetic failure (§12.3): `artifacts upload` raises it when the next wait
  would pass `EVIDGATE_UPLOAD_DEADLINE`, and it never mints a second artifact row.
- A server reply to `events send` or `runs finalize` keeps the §5 rule above: the
  `error.code` and `request_id` are printed verbatim (`producer_slot_taken`,
  `unknown_producer`, `manifest_invalid`, `idempotency_conflict`, …). Finalize
  never retries; `events send` retries only 429, 408, 5xx and transport failures
  (§11.6) and then exits 3.

### 5.1 Response size cap

Every API answer is read through one bounded read in the client transport
(`client.ts`, `boundedResponse.ts`). The body is consumed as a stream and the read
is aborted, and the connection body cancelled, once the count of **decoded** bytes
(after any `Content-Encoding`) passes the cap, so at most the cap plus one chunk is
ever pulled. `Content-Length` is only a fast path: an absent or false value does
not lift the cap. The cap applies to success and error bodies alike. An over-cap
answer ends the command with exit code `3` (§2: every tool, transport or auth
error is `3`) and `error.code` `response_too_large`; it is never retried by the
command's own call path (`callApi`). An answer whose
body fails or ends before it is read to the end is `response_read_failed`, not
`response_too_large` and not a JSON refusal. Two readers deliberately keep their
own policy over that rule: `events send` retries a cut 2xx acknowledgement as a
transport failure under its send deadline (§11), reported as `deadline_exceeded`
or `transport_failed` when the deadline is exhausted; and `gate` keeps its own
decision reader, where a cut decision body is a retryable transient that ends as
`request_failed` when the `--wait` runs out, while an answer the shared wrapper
already refused past its 1 MiB cap stays a fatal `response_too_large` there.

| Answer                                                                                             | Largest legitimate size          | Cap                                |
| -------------------------------------------------------------------------------------------------- | -------------------------------- | ---------------------------------- |
| Execution plan page (500 members × `case_id`, `annotation_id`, `variant_hash`, `case_revision_id`) | about 120 KiB                    | 1 MiB (the one default)            |
| Token exchange, manifest accepted, finalize, upload-url, errors                                    | small objects, well under 64 KiB | 1 MiB                              |
| Run create (201; with `--capture-config-out` carries the `config.v1` document)                     | up to 128 KiB                    | 1 MiB                              |
| Run decision (`gate`)                                                                              | under 256 KiB                    | 256 KiB (`gate` keeps its own cap) |
| Case registration report (`catalog push`: up to 5000 entries, 100 suites)                          | around 1 MiB                     | 8 MiB (`catalog push`)             |
| `gate` non-2xx body                                                                                | an error envelope                | 64 KiB, cut (`gate` keeps its own) |

`gate` keeps its own readers: a decision body over 256 KiB, or a non-2xx body
over 64 KiB, is handled by `gate` under its own rules (`request_failed`; an
error body is cut at the cap and the status keeps its normal retry policy). Only an answer that declares a length over
the 1 MiB cap, or streams past it, is `response_too_large` and fatal there too.
A status outside 200-599 is refused as `request_failed` and not retried. A
`Content-Length` on an encoded answer is ignored, because the cap counts
decoded bytes.

There is no environment variable for the cap. Request bodies are covered by §5.2.

### 5.2 Request body caps

Every body the client sends is measured before the request is built into a
network call: the length of the wire body (the gzip bytes of an event batch that
travels compressed, the raw bytes otherwise; a buffer or typed array is counted
by its own length without a copy, a string by its UTF-8 length) must not exceed
the cap of its route, a value at or under the limit the server enforces for that
route: events 1 MiB, manifests 32 MiB, case registrations 16 MiB, run create
64 KiB, finalize 8 KiB, token exchange 4096 bytes, artifact upload-url 8 KiB.
`catalog push` also checks its serialized 16 MiB case-registration body against
the same cap during local discovery and reports the local refusal
`catalog_tree_refused` before reading a token; the generic `request_too_large`
guard stays as the backstop. Only a request with no body is
exempt: a present body of any length is measured, so an empty one is fine on a
capped route and refused on a route with no cap. A body over its cap, a body of
unmeasurable length, or a body on a route with no cap ends the command with exit
code `3` and `request_too_large` (the last two `request_failed`): this request is
not sent and it is not retried, though earlier requests of the same command (the
token exchange, earlier event batches) may already have been sent. The file-level
refusals `manifest_too_large`, `event_too_large` and `upload_too_large` keep
firing where they do. The presigned artifact PUT is streamed, counted against
the declared size, and aborted past it.

## 6. Output and redaction

- T78: the CLI never prints a bearer token. Token material exists only in the
  process environment, process memory, the `0600` cache file (04.2.1-T1) or
  `$GITHUB_ENV` behind `::add-mask::`.
- Every secret value read from env (`EVIDGATE_INGEST_TOKEN`, `EVIDGATE_DEV_TOKEN`,
  `EVIDGATE_API_TOKEN`)
  is registered with the redactor; every stderr and stdout write goes through a
  writer that replaces a registered value with `[REDACTED]`. `resolveConfig`
  registers them, and `main()` calls `resetSecrets()` then
  `registerEnvSecrets(env)` as its first statements, before any argument parsing.
- `registerSecret(value)` also registers the trimmed, JSON-string-escaped,
  control-character-escaped (`\uXXXX`, the form error messages print) and
  percent-encoded forms of the value when they differ and are non-empty. The
  encoded form is matched per escape with either hex case, so `qa/a:b` covers
  `qa%2Fa%3Ab` and `qa%2fa%3ab` alike; a separate lower-case spelling is not
  needed and no longer registered. The value, the trimmed and the JSON form are
  registered at any length (`x` is still a secret). Base64 forms (standard and
  url-safe, padded and unpadded) are registered only when the form is at least
  8 characters long, or when it carries a character outside `[A-Za-z0-9]`
  (padding or the url-safe `-`/`_`): the unpadded encoding of a one-character
  secret is two letters of ordinary text, and stripping `eA` from prose that
  never held a secret is worse than leaving an encoded one-character secret in
  place. `redact()` replaces longest-first, so a shorter secret cannot leave the
  tail of a longer one in clear text. `getToken()` registers the token it
  returns and `createApiClient(config, token)` registers `token`.
- Consumer obligation: the registry is process-global and reset per `main()`.
  Any token minted at runtime must go through `registerSecret` before it can
  reach any writer, otherwise T78 rests on "never print it" alone. The
  `ci_producer` token is registered in `auth/exchange.ts` before it is validated
  or returned, and again when the cache is read (`auth/tokenCache.ts`).
- Consumer obligation: `createApiClient(config, token)` returns a standalone
  client. SDK operations must be called with that client explicitly (the SDK
  default client has no base URL and no `Authorization`), so 04.2.2/04.2.3 never
  call an operation bare. The client's wrapper `fetch` always sets
  `redirect: 'error'` on the outgoing Request regardless of per-call options:
  redirects are always refused.
- `--verbose` prints the resolved configuration to stderr with secret fields
  shown as `[REDACTED]` (or `unset`).
- `config check` resolves the configuration (a token source is required) and
  runs `getToken()`, then prints
  `ok api_url=<u> project=<p> token_source=<dev|…>`; with `--json` it prints
  `{"ok":true,"api_url":…,"project":…,"token_source":…}`. It never prints a
  token. For either an ingest or dev source it runs the exchange and
  fills the token cache (§7). It takes no
  positionals; an extra positional is a `usage` error. It exists so AC5 and AC8
  are exercisable on the binary.
- `--help` / `-h` / `help` prints usage to stdout and exits 0; `--version`
  prints the package version and exits 0.

## 7. Auth exchange and token cache

The exchange and cache surface 04.2.1-T1 adds on top of §4.

Commands:

- `evidgate auth login [--json] [--github-env]` resolves the token source,
  exchanges it at `POST /v1/ci/token` (§4) and writes the `ci_producer` token to
  the cache. stdout prints `ok expires_at=<iso> project_id=<uuid>`; `--json`
  prints `{"ok":true,"expires_at":…,"project_id":…}`. The token is never printed
  (T78). With `--github-env` the token is appended to `$GITHUB_ENV` as an
  `EVIDGATE_CI_TOKEN` heredoc, after an `::add-mask::<token>` line on stdout;
  `--github-env` checks `$GITHUB_ENV` before any exchange, so an unset
  `$GITHUB_ENV` is exit 3 `missing_config` naming `GITHUB_ENV` with no network
  call. `[DECISION]` the variable name is `EVIDGATE_CI_TOKEN`. `[DECISION]` with
  `--json --github-env` the `::add-mask::` line is always the first stdout line,
  before the JSON line, so a consumer that parses the last line still reads the
  JSON.
- `EVIDGATE_API_TOKEN` is not an exchange credential: `auth login`,
  `auth logout` and the cache never read it, nothing is cached for it, and a
  `--github-env` write never carries it. Its value is redacted from every
  writer, error message, spool file and report like the other tokens (§6).
- `evidgate auth logout` deletes every cached entry for the resolved api_url +
  project, whatever credential minted it, so it still works once the exchange
  credential is unset. An absent cache is not an error.

Cache:

- Location: `EVIDGATE_CACHE_DIR` used as-is, else `%LOCALAPPDATA%\evidgate` on
  Windows, else `$XDG_CACHE_HOME/evidgate`, else `<home>/.cache/evidgate` (§3).
- File name: `ci-token.<destination>.<binding>.json`, both 64-hex SHA-256
  digests. `[DECISION]` destination = SHA-256 over a JSON array of a scheme
  version (`v2`), api_url and project; binding = SHA-256 over
  `[v2, source kind, credential value]`. A credential change selects a different
  file, the credential itself is never written, and a purge can find every entry
  of one destination by name alone without reading file contents. An ingest source
  binds the ingest token, and a dev source the same value it presents as ingest.
  Content stays exactly
  `{"token":…,"expires_at":…}`. A file named by the previous destination-only
  scheme is ignored on read and deleted by a purge.
- Mode `0600` in a `0700` directory; the directory is `chmod 0700` when it is
  owned by the user. A cache directory that is a symlink, is owned by another
  uid or is group/world-writable (POSIX) is never written into (the write warns
  and gives up, §7) and is treated as no cache on read. The write is atomic — a
  `0600` temp file in the same directory is renamed over the target, which
  replaces a symlink rather than following it; the cache file is opened with
  `O_NOFOLLOW`. After a successful write, the destination's entries bound to
  another credential are deleted (only the bound-name shape of that
  destination, in `cache_dir`, symlinks unlinked and never followed; a failure
  there never fails the write). Jobs that share one `cache_dir` and destination
  under different credentials evict each other's entry (one extra exchange), so
  give them separate cache directories.
- A file that is not a regular file, is group/world-readable or foreign-owned
  (POSIX), or does not parse is treated as absent — never trusted.
- Reuse: a cached token is reused while `exp - now > 60 s`; within the margin it
  is re-exchanged and the cache rewritten (AC3). An entry whose expiry is more
  than 65 min ahead is treated as stale (`maxTokenLifetimeMs = 65 min`: server
  tokens live at most 60 min, +5 min skew).
- Purge: a 401/403 from `/v1/ci/token` deletes the destination's cache entries
  before the error propagates (a delete failure is best-effort and never hides
  the server code); `auth logout` deletes every entry of the destination
  explicitly (04.2.1 §8 retention).
  A purge also removes a `.ci-token.<uuid>.tmp` file that a crashed write left in
  `cache_dir` (only that exact name shape; it holds a whole token at `0600` and
  its name carries no destination).
- `[DECISION]` (owner decision 2026-11-01 (chat), recorded by the coordinator)
  a cache write that fails for any cause — an unwritable directory, a read-only
  filesystem, or a directory refused as unsafe — prints ONE `evidgate: warning:`
  line on stderr, keeps the exchanged token in memory for this invocation and
  lets the command finish with its normal exit code. The line names the cache
  directory and the errno code, never a token and never a path below
  `cache_dir` (the entry name digests the destination and the credential). The
  unsafe-directory guard still refuses the write, and an untrusted entry is
  still ignored on read.
- `[DECISION]` a cache delete failure is still exit 3 `token_cache_error` whose
  message names the operation and never a token value (`auth logout` must not
  silently leave a token on disk).
- `[note]` worst-case time to failure is bounded at ~120 s: 30 s for the
  exchange + up to 60 s `Retry-After` + 30 s for the single retry.
- `[DECISION]` concurrent invocations with a stale cache each exchange once; the
  atomic rename keeps the file consistent, so no lock is taken.
- `[DECISION]` the cache is keyed by api URL + project + source credential, so a
  job whose credential changed exchanges instead of reusing a token minted from
  the old one; jobs presenting the same credential still share its entry, so
  jobs of the same OS user on the same runner still share it for that project
  (the scope is identical).
- A project-scoped command purges the destination's cache entries when the server
  answers 401 (best-effort — a delete failure never hides the server code, which
  still surfaces), so the next `getToken()` re-exchanges; a 403 keeps the entry,
  because a scope refusal does not invalidate the token. First implemented by
  `manifests upload` (§8); `runs create` (04.2.2-T2, §9), `events send` and
  `runs finalize` (04.2.3-T1/T2, §11) applied the same rule — for the spool
  commands a 401 also aborts the drain without retrying a batch.

## 8. Manifest upload

`evidgate manifests upload --file <path> [--json]` (04.2.2-T1) uploads one run
manifest to `POST /v1/projects/{p}/manifests` (openapi `createManifest`, 05.1.1
§5) and prints the stored `manifest_id` and its `manifest_hash`.

Order of operations (observable):

1. `--file` missing or empty is exit 3 `usage` (`missing required flag --file`),
   with no network call.
2. The file is read and capped BEFORE `getToken()`, so an unreadable or oversize
   file makes no request at all — not even the token exchange. The file is opened
   and `fstat`ed; a non-regular file, an open/read failure (the message names the
   errno code) and an empty file are exit 3 `manifest_unreadable`. At most
   `maxManifestBytes + 1` bytes are read — the size is never trusted from `stat`
   alone — and more than `maxManifestBytes` is exit 3 `manifest_too_large`
   (`the manifest file exceeds 33554432 bytes`).
3. `getToken()` (04.2.1) supplies the bearer, `createApiClient` builds the
   redirect-refusing client, and the generated `createManifest` operation is
   called with that client explicitly (§6). The body is the RAW file bytes — no
   JSON re-serialisation, because the server hashes the RFC 8785 canonical form
   and a round trip could lose number precision — sent as `application/json`
   with a 30 s timeout (`AbortSignal.timeout(30_000)`) and no retry. The
   `Idempotency-Key` the route requires (00 §9.1) is the SHA-256 hex of those
   same bytes, so a retry of one manifest replays the stored 201 instead of
   writing a second record.
4. A 2xx body must be `{ manifest_id: <uuid>, manifest_hash: sha256:<64 hex> }`;
   anything else is exit 3 `request_failed` and the body is never echoed.
5. A non-2xx reply maps through §5: the server's `error.code` when it is a safe
   identifier (else `request_failed`), the server's message redacted, capped at
   200 code points and escaped, `request_id` from the body else the
   `X-Request-Id` header (same treatment), and one `detail:` line per
   `error.details[]` entry — so a 422 `manifest_invalid` passes its per-item
   causes through. A non-2xx reply without a usable envelope is `request_failed`
   with `the manifest upload failed (HTTP <status>)`.
6. A 401 purges the cached CI token before the error propagates (§7); a 403 does
   not. A transport failure, a timeout or a refused redirect is exit 3
   `transport` with a fixed message.

Output:

- text: `manifest_id=<id> manifest_hash=<hash>` and nothing else on stdout.
- `--json`: exactly one line `{"manifest_id":"…","manifest_hash":"…"}`.

The cap is the server's documented limit for a manifest body: openapi
`createRun`'s `x-evidgate-limits.manifest_bytes` and the option behind it
(`IngestionLimits.DefaultMaxManifestBytes = 32 * 1024 * 1024`, lowerable per
deployment through `EVIDGATE__INGESTION__MAXMANIFESTBYTES`). The CLI refuses a
file larger than that default locally, so a deployment at the default never
sees the 413 for a file the CLI can open; a deployment that lowered the cap
answers 413 `payload_too_large` (detail path `manifest_bytes`) for a file the
CLI accepted locally, and the CLI prints that refusal as the server sent it.
The server still counts the bytes itself, so a client that bypasses the CLI is
refused too. The manifest content is never echoed, not even under `--verbose`.

## 9. Run create

`evidgate runs create --manifest-id <uuid> --manifest-hash <sha256:64hex>
[--release <name>] [--ci-ref <ref>] [--commit <sha>]
[--component <name>=<sha256:64hex> ...] [--idempotency-key <k>]
[--capture-config-out <path>] [--origin <ci|local>] [--scripts <dir>] [--json]`
(04.2.2-T2) creates one run for an already-uploaded manifest at
`POST /v1/projects/{p}/runs` (openapi `createRun`, 00 §9.3, 05.2.1) and prints the
`run_id`, the manifest hash and the returned state.

| Flag                             | Required | Sent as                                                    | Validation                                                                                                  |
| -------------------------------- | -------- | ---------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------- |
| `--manifest-id <uuid>`           | yes      | body `manifest_id`                                         | a UUID                                                                                                      |
| `--manifest-hash <sha256:64hex>` | yes      | not sent — the derived key and `manifest_hash` output only | `^sha256:[0-9a-f]{64}$`                                                                                     |
| `--release <name>`               | no       | body `release`                                             | trimmed, 1..128 code points                                                                                 |
| `--ci-ref <ref>`                 | no       | body `ref`                                                 | a full git ref (below)                                                                                      |
| `--commit <sha>`                 | no       | body `ref.head_sha`                                        | `^[0-9a-f]{40}([0-9a-f]{24})?$`                                                                             |
| `--component <name>=<digest>`    | no       | body `components`                                          | repeatable; see "Build identity" below                                                                      |
| `--idempotency-key <k>`          | no       | header `Idempotency-Key`                                   | 1..128 printable ASCII (0x21–0x7E)                                                                          |
| `--capture-config-out <path>`    | no       | not sent — validates and writes the 201 `config` member    | a non-empty path with no control character; replaced atomically, mode 0600                                  |
| `--origin <ci\|local>`           | no       | body `origin`                                              | `ci` or `local`                                                                                             |
| `--scripts <dir>`                | no       | body `script_revisions`                                    | needs `--origin`; the directory passes `scripts verify` (§18); omitted from the body when the list is empty |

`--scripts` pins **every** script of the directory's list, so the caller passes it only when the
job runs all of them. `origin` and the hashes are the caller's statement: the server checks that
each pin is an approved revision and stores it, and does not verify what ran.

The route requires an `Idempotency-Key` header (00 §9.1): the CLI sends its own
or a derived one (below), so a retried step replays the stored 201 instead of
creating a second run. `--policy`, `--suite` and `--env` are not defined flags:
the server pins the suite and environment from the manifest and the policy from
the project's active revision (`[DECISION]` D-S47-Q1, below).

Order of operations (observable):

1. Every flag is validated BEFORE `getToken()`, so a bad flag makes no request
   at all — not even the token exchange:
   - `--manifest-id` missing or not a UUID is exit 3 `usage`.
   - `--manifest-hash` missing or not `^sha256:[0-9a-f]{64}$` is exit 3 `usage`.
   - `--release`, after trim, must be 1..128 code points, else exit 3 `usage`; a
     name the server cannot resolve is 422 `release_unresolvable`, mapped as in
     step 4.
   - `--ci-ref` must be a full git ref (below), else exit 3 `usage` with the
     one-line help pointer.
   - `--commit` must be 40 or 64 lowercase hex characters, else exit 3 `usage`.
   - Each `--component` must be `<name>=sha256:<64 lowercase hex>` with a name
     matching `^[a-z0-9][a-z0-9_-]{0,63}$`; a repeated name, more than 100
     components, or a `components` object over 8192 bytes of JSON is exit 3
     `usage`. The message never echoes the value.
   - `--idempotency-key` must be 1..128 printable ASCII characters (0x21–0x7E,
     no whitespace or control), else exit 3 `usage`.
   - `--capture-config-out` must be a non-empty path with no control character,
     else exit 3 `usage`; the path is not touched until the 201 is accepted.
   - `--origin` other than `ci` or `local`, or `--scripts` without `--origin`, is
     exit 3 `usage`. The `--scripts` directory is then checked as `scripts verify`
     does (§18); a refusal exits 3 with its code before any request.
   - Every option except `--component` may be given only once: a repeated option
     (e.g. `--release` twice) is exit 3 `usage` with
     `--<flag> may be given only once`, before any request.
2. `getToken()` (04.2.1) supplies the bearer and `createApiClient` builds the
   redirect-refusing client; the generated `createRun` operation is called with
   that client explicitly (§6). The request carries `{p: <project>}`, the
   `Idempotency-Key` header and the body
   `{manifest_id, release?, ref?, components?, origin?, script_revisions?}` —
   absent members are omitted and `manifest_hash`, `purpose` and
   `replay_grant_id` are never sent. `--manifest-hash` feeds only the derived
   key and the output. The call has a 30 s timeout
   (`AbortSignal.timeout(30_000)`) and no retry.
3. A 201 body must be `{ run_id: <uuid>, state: <non-empty string> }` and its
   `state` must match `^[a-z][a-z0-9_]{0,31}$`; anything else is exit 3
   `request_failed` and the body is never echoed. The 201 may also carry a
   `config` member: the run's pinned `config.v1` capture configuration document
   (up to 128 KiB, still under the 1 MiB response cap, §5.1). The document is
   treated as data only: it is validated against the packaged `config.v1` schema
   and its `run_id` must equal the created `run_id`. Without
   `--capture-config-out` it is ignored. With `--capture-config-out` the run id
   and state are printed first, then the validated document is written to the
   path atomically (temp file mode 0600, fsync, rename); a missing, invalid or
   foreign-run `config` (or a write failure, `write_failed`) exits 3 AFTER the
   run id is printed, so the created run is never lost. A replayed create returns
   the stored document and writes it the same way. A run created before the
   document existed has none; no document is back-filled.
4. A non-2xx reply maps through §5: the server's `error.code` when it is a safe
   identifier (else `request_failed`), its message redacted, capped at 200 code
   points and escaped, `request_id` from the body else the `X-Request-Id`
   header, and one `detail:` line per `error.details[]` entry. A 409
   `idempotency_conflict` — the same key with a different body — is therefore
   `evidgate: error idempotency_conflict` and exits 3, and a 404 or 422
   (`manifest_invalid`, `release_unresolvable`, `execution_key_conflict`,
   `request_invalid`, …) passes its server code through. A non-2xx reply
   without a usable envelope is exit 3 `request_failed` with `the run create
failed (HTTP <status>)`.
5. A 401 purges the cached CI token before the error propagates (§7); a 403
   does not. A transport failure, a timeout or a refused redirect is exit 3
   `transport` with a fixed message.

Identity (`--ci-ref`, `--commit`, `--component`): flags are the only identity
input — the CLI never reads `GITHUB_*` or any other CI environment variable —
and one full git ref maps to the request's `ref` member:

- `refs/heads/<name>` → `{kind: "branch", name: "<name>"}`.
- `refs/tags/<name>` → `{kind: "tag", name: "<name>"}`.
- `refs/pull/<N>/merge` with `N` a safe integer ≥ 1 (≤ 9007199254740991) →
  `{kind: "pull_request", name: "<N>/merge", pr_number: <N>}`; `name` is built
  from `N`'s decimal digits (`<N>/merge`), and a larger `N` is exit 3 `usage`.
- `<name>` must be 1..255 code points. Any other value — unprefixed, empty,
  another `refs/` namespace or a malformed PR ref — is exit 3 `usage` with the
  help pointer, before any token work.

A `ref` in the body marks the run `unverified_ref=true` server side: the ref is
recorded as declared by the producer and is never verified.

Build identity (`--commit`, `--component`):

- `--commit <sha>` is sent as `ref.head_sha`, beside the `--ci-ref` members, or
  as the only member of `ref` without `--ci-ref`. Pass the commit whose files the
  tested build was made from. On GitHub Actions, `GITHUB_SHA` of a
  `pull_request` event is the merge commit of the pull request into its base, not
  the head commit: pass it only when the job built that merge commit, else pass
  the commit the job checked out.
- `--component <name>=<digest>` names one build artifact the tests ran against
  and its content digest. It is sent as `components`, an object
  `{"<name>": "sha256:…"}`; flag order changes neither the bytes nor the derived
  key. The names are those of the release
  component set: a release binds the run only when every release component has
  the same digest here (extra run components are ignored).
- Script stability (§18) needs both, on a run created with `--origin ci` (a run
  without it has origin `unknown` and is excluded as `origin_not_ci`): a pinned
  `ci` run without a commit or without components is excluded as
  `build_incomplete`, and runs count as one build only when commit, environment
  revision and components are equal.
- The CLI computes no digest; the job states what its own build step produced.

Derived key (AC4): when `--idempotency-key` is omitted the CLI derives the key
as the lowercase SHA-256 hex of the UTF-8 JSON encoding of this five-element
array, in this fixed order:

`["evidgate.run-key.v1", <manifestHash>, <manifestId>, <release ?? null>, <ciRef ?? null>]`

- an absent `--release` or `--ci-ref` is JSON `null` — never omitted and never
  an empty string; `release` is the trimmed flag value and `ciRef` is the raw
  validated `--ci-ref` string;
- the result is 64 hex characters, well inside the ≤ 128 cap;
- a JSON array is unambiguous — no separator can collide with a value — and
  every value the CLI sends in the body feeds the key, so a different body
  never reuses a key; the key is stable across invocations and process
  restarts;
- with `--origin`, two elements are appended: the origin, then the pins as
  `[[<script_id>, <content_hash>], …]` in script id order (`[]` without `--scripts`);
- with `--commit` or `--component`, one last element is appended:
  `{"commit": <sha ?? null>, "components": [[<name>, <digest>], …]}` in name
  order (`[]` without `--component`);
- without `--origin`, `--commit` and `--component` the pre-image and the request
  body are byte-identical to earlier versions;
- three CI runs of one build need three different `--idempotency-key` values, or they are one
  run;
- `deriveRunIdempotencyKey(input)` is exported from the command module, so a
  unit test pins the format.

Output:

- text: `run_id=<id> manifest_hash=<hash> state=<state>` and nothing else on
  stdout.
- `--json`: exactly one line `{"run_id":"…","manifest_hash":"…","state":"…"}`,
  in that key order.
- `manifest_hash` is the validated `--manifest-hash` flag value. The
  `Idempotency-Key`, the bearer token and any server body outside the mapped
  error are never printed, and the command adds no output of its own under
  `--verbose`.

Exit codes: `0` on success; `3` for a usage, configuration, transport, auth or
server error. The command emits no other code.

`[DECISION]` (D-S47-Q1, coordinator, 2026-10-14) `--manifest-id` is required in
addition to `--manifest-hash`: the server resolves the manifest by id, and the
hash is only the derived key's input and an echoed value.

`[DECISION]` (D-S47-Q1) the flag set is the table above; the
`--policy`, `--suite` and `--env` flags and a `--manifest-hash` request member
are dropped, because `CreateRunRequest` has no such member
(`additionalProperties: false`) and the server pins the suite and environment
from the manifest and the policy from the project's active revision (07.1.1-T4).

`[DECISION]` (D-S47-Q1) the derived key is the SHA-256 of the JSON array above,
not of a concatenated string.

## 10. Quickstart

`evidgate quickstart [--format github|generic] [--write <path>]` (04.2.4-T2)
renders a CI recipe for the project to stdout, or writes it to a file. It is a
local template command: no network call, no token read, no cache read. It still
resolves configuration like every other command (§3), so `EVIDGATE_API_URL` (or
`--api-url`) and `EVIDGATE_PROJECT` (or `--project`) are required; a missing one
fails with the usual configuration error.

Options:

- `--format <github|generic>` — default `github`; any other value exits 3
  `usage` with `--format must be github or generic`.
- `--write <path>` — write the rendered template to `<path>` instead of stdout.

Project guard: the resolved project must match
`^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$`. A value that does not match exits 3
`invalid_config` with `invalid configuration: EVIDGATE_PROJECT (or --project):
not renderable in a CI template`. The guard runs as the command's
`validateConfig` pre-flight check (§1), before `main`'s `--verbose` config dump,
so the value is never echoed — not even under `--verbose` — and a project name
carrying YAML, a GitHub `${{ }}` expression or shell metacharacters cannot reach
the rendered file.

Pinned version: both templates pin the exact `version` from
`packages/cli/package.json` (`@evidgate/cli@<version>`), never a range and never
`latest`. `readCliVersion()` is shared between `main.ts` and the command, so the
pin follows the package automatically.

GitHub template (`--format github`, YAML):

- top-level `permissions: {}` — the workflow grants nothing; each job elevates
  for itself (11.6.1-T2, the fork-safe shape of
  `fixtures/ci-recipes/github-fork-safe.yml`);
- `on: push` (branches `main`), `pull_request` and `workflow_dispatch`;
- two jobs on `ubuntu-24.04`: a credential-free `test` job on
  `pull_request`/`push` with `permissions: { contents: read }`, and an `upload`
  job that runs only on `workflow_dispatch` or a push to the default branch,
  inside the environment `evidgate-upload`, with
  `permissions: { contents: read }`; the `upload` job carries
  `env` `EVIDGATE_API_URL: ${{ vars.EVIDGATE_API_URL }}`; only its `auth login`
  step carries `EVIDGATE_INGEST_TOKEN: ${{ secrets.EVIDGATE_INGEST_TOKEN }}` in its
  own `env`. The ingest token is an environment secret in `evidgate-upload`; that
  environment contains no other secrets. On the artifact step, `EVIDGATE_EXECUTION: ${{ vars.EVIDGATE_EXECUTION }}`
  is the planned execution's 64-hex digest. API URL and execution are repository
  configuration variables, not secrets; `EVIDGATE_PROJECT: "<project>"` is rendered literal;
- steps: `actions/checkout` (with `persist-credentials: false`) and
  `actions/setup-node` pinned by commit SHA (the same SHAs as the repo
  `ci.yml`), `node-version: "22"`, then a build step (id `build`, marked as the
  part to replace) that runs `set -euo pipefail`, refuses a missing or empty
  `dist`, and writes the masked `app_digest=sha256:<64 hex>` of its files to
  `$GITHUB_OUTPUT`, then
  `npx --yes --package @evidgate/cli@<version> -- evidgate auth login` (the
  project ingest token is exchanged at `POST /v1/ci/token`; the producer token
  goes only to the 0600 cache, never printed),
  `npx … -- evidgate manifests upload --file evidgate-manifest.json --json`
  (its `manifest_id`/`manifest_hash` are captured into `$MANIFEST_ID` and
  `$MANIFEST_HASH`) and `npx … -- evidgate runs create --manifest-id
"$MANIFEST_ID" --manifest-hash "$MANIFEST_HASH" --ci-ref "$GITHUB_REF"
--commit "$GITHUB_SHA" --component app="$APP_DIGEST" --origin ci --json`
  (04.2.2-T2, §9, "Build identity"; the step id is `run` and it writes the masked
  `run_id` to `$GITHUB_OUTPUT` for the spool steps), then the suite step (id
  `suite`, `npm test` as the command to replace) with `EVIDGATE_RUN_ID`,
  `EVIDGATE_SPOOL_DIR` and `EVIDGATE_TARGET_ENV: default` for the reporter, then
  the two spool steps of §11 —
  `npx … -- evidgate events send --run "$RUN_ID"` and
  `npx … -- evidgate runs finalize --run "$RUN_ID" --producer shard-1 --shard 1
--manifest-hash "$MANIFEST_HASH"` — with
  `EVIDGATE_SPOOL_DIR: ${{ github.workspace }}/.evidgate-spool` in both, the
  directory the reporter writes. The spool and upload steps run whenever the suite
  step ran, also after it failed;
- every step is a real command, never a fake one: `runs create` (04.2.2-T2), the
  two spool commands (04.2.3-T1/T2) and `artifacts upload` (04.2.4-T1), which
  runs twice in the template — a trace and the HTML report, each with
  `--execution-key "$EVIDGATE_EXECUTION"` — because one invocation ships one
  file (§12);
- a commented `manifests build … --environment-revision-id <uuid>` line: a
  manifest without an environment revision makes `runs create` fail with
  `unknown_environment_revision`, and only an administrator creates the revision
  (`POST /v1/projects/{p}/environments/{e}/revisions`, `environment:write`).

The only `secrets.` reference is the environment-scoped ingest token; no literal
token or secret value appears in the template.

Generic template (`--format generic`, POSIX `sh`): `#!/bin/sh` with `set -eu`.
[DECISION] Generic CI renders a shell script, not YAML: V1 CI integration is
GitHub Actions, and other CIs are per-project configuration (00 §1, 2026-10-02).
The script expects `EVIDGATE_API_URL` from the CI's non-secret variables, guards
it with `: "${EVIDGATE_API_URL:?…}"` and then `export`s it, so the pinned `npx`
steps inherit it, and renders `EVIDGATE_PROJECT='<project>'`. It refuses to start
without `APP_DIGEST` (`: "${APP_DIGEST:?…}"`, the digest of the build the tests
run against). The credential is
named only:
`EVIDGATE_INGEST_TOKEN` injected by the CI's masked secret store — a
project-scoped, revocable, rotatable ingest token created with an
expiry (02.4.2), never committed and never echoed. It then runs the same pinned
`npx` lines for `auth login`, `manifests upload` and `runs create` — with
`--commit` (the checked-out `HEAD`), `--component app="$APP_DIGEST"` and
`--origin ci`, without
`--ci-ref`, which needs the GitHub ref; a comment shows the form for a CI that
has one — then exports
`EVIDGATE_SPOOL_DIR="${EVIDGATE_SPOOL_DIR:-$PWD/.evidgate-spool}"` so the
reporter and the CLI share one directory, runs the suite with `EVIDGATE_RUN_ID`
and `EVIDGATE_TARGET_ENV=default`, and runs the two spool steps of §11. A failing
suite does not stop the script; it exits with the suite's status after the
uploads. `artifacts upload` is a real step here too (04.2.4-T1), as in the GitHub
template.

A project whose tests report through a JUnit XML file (pytest) follows
[docs/quickstart/pytest-junit.md](../docs/quickstart/pytest-junit.md)
([Tiếng Việt](../docs/quickstart/pytest-junit.vi.md)); no template renders that
flow.

`--write <path>`:

- containment is decided only by comparing `realpath` of the nearest existing
  parent of the target against `realpath(cwd)`: the target must be that
  directory or sit under it, decided with `path.relative` so the check is also
  correct when the cwd is `/`. A `..` escape or a symlinked parent that points
  outside exits 3 `usage`; an absolute path that reaches the cwd through a
  symlink alias (macOS `/tmp` → `/private/tmp`) is accepted;
- missing parent directories inside cwd are created (`mkdir -p`);
- the file is created at the realpath'd target with flag `wx` (exclusive — an
  existing file exits 3 `usage` `file exists`) and mode `0o644`;
- every filesystem failure is mapped to a fixed message that never carries the
  Node error text or an absolute path: a path-shape errno (`ENOENT`, `ENOTDIR`,
  `EISDIR`, `EEXIST`) exits 3 `usage` (`cannot write --write path: not a
directory`, `cannot write --write path: no such directory`, `cannot write
--write path: is a directory`, `file exists`); any other failure (`EACCES`,
  `EPERM`, `EROFS`, `ENOSPC`, `EIO`, …) exits 3 `write_failed` (`cannot write
--write path`);
- a write that fails after the exclusive create closes the handle and removes
  the file it created, so a retry does not hit `file exists`;
- after the file is created its `realpath` is re-checked against `realpath(cwd)`
  and removed with `usage` `--write path escapes the working directory` if it
  escaped. Residual race: a local actor with write access inside the cwd could
  swap a parent directory for a symlink between the containment check and the
  create; the post-create re-check is what catches it;
- stdout prints `wrote <relative path>` (relative to `realpath(cwd)`), with
  control and format characters escaped as `\uXXXX` (§5) so a filename cannot
  forge a log line.

Without `--write`, the template goes to stdout and nothing else is printed.

Exit codes: `0` on success; `3` for a usage error (`--format`, `--write`), an
invalid configuration (the project guard) or any other error. The command emits
no other code.

## 11. Spool, `events send` and `runs finalize`

04.2.3-T1/T2 (2026-10-23): the customer-side queue between the reporter (04.3)
and `POST /v1/runs/{r}/events`, and the two commands that drain it. The spool is
plain files under `EVIDGATE_SPOOL_DIR`, so a CLI crash, a lost ACK or a
10-minute outage loses nothing: the next run resumes at the first unacked
sequence (04.2.3 §2 AC1/AC2, A9/A10).

### 11.1 On-disk layout

Layout decision D-S54-Q1: the CLI adopts the merged reporter's layout verbatim
(`packages/adapter-playwright/src/spool.ts`), so one directory is written by the
reporter and read by the CLI with no translation layer:

```
$EVIDGATE_SPOOL_DIR/<run_id>/<producer_id>/
  000001.jsonl      # append-only: one 00 §9.4 envelope per line, \n terminated
  000002.jsonl      # next chunk; rotated at 1 MiB or 1000 lines (D2)
  shards.json       # reporter-owned: { producer_id, shard_index?, shard_total?,
                    #   sequence_next, last_restart_at? }; legacy checkpoint.json
                    #   is read as a fallback
  writer.lock       # reporter-owned exclusive writer lock ({ pid, started_at }),
                    #   present while a reporter writes
  cursor.json       # CLI-owned ack cursor (fields below)
  spool.lock        # exclusive CLI lock, present only while a command holds it
  spool.lock.takeover # transient CLI takeover mutex ({ pid, started_at }), present
                    #   while one process breaks a stale spool.lock; a crashed
                    #   taker's mutex stays until another takeover reclaims it
  uploads/          # 0700: one `<identity>-<artifact_id>.json` upload journal per artifact (§12)
```

A takeover also renames the lock it breaks, and the dead mutex of a taker that
crashed, to unique `.stale` quarantine names
(`spool.lock.<pid>.<uuid>.stale`, `takeover.<uuid>.stale`) for a few syscalls,
so such a name may briefly appear in a producer directory: the takeover removes
it, and a holder's release deletes any `spool.lock.*.stale` name that still
carries its own lock inode (§11.2).

- `<run_id>` and `<producer_id>` are single path segments (§5
  `invalid_spool_id`): `[A-Za-z0-9._-]`, not `.`/`..`, at most 128 characters,
  and the resolved path must stay inside `EVIDGATE_SPOOL_DIR`. There is no
  `<org_hash>` level and no `journal.seq` file: the run id already scopes the
  tree (D-S54-Q1). [DECISION] (D-S54-Q1) Decided A by the coordinator (owner
  rule 2026-10-23, recommended option); recorded for owner phase review as
  D-S54-Q1, non-blocking.
- `shards.json` is the reporter's own sequence record and replaces the
  per-flush `checkpoint.json` rewrite (D-S56-Q1). Its fields are
  `producer_id`, optional `shard_index`/`shard_total`, `sequence_next` and
  optional `last_restart_at`; it is written atomically (temp file, fsync,
  rename, directory fsync) at chunk rotation, at close and when a restart is
  detected — never per callback flush. A stale or torn copy is therefore
  normal, never a corrupt spool. The CLI neither writes nor reads it: the
  CLI's own progress is `cursor.json`. A `checkpoint.json` left by an older
  writer (`{ producer_id, next_sequence }`) is read as a fallback when
  `shards.json` is absent and is never written again.
  [DECISION] (D-S56-Q1) Decided A by the coordinator (owner rule 2026-10-23,
  recommended option); recorded for owner phase review as D-S56-Q1,
  non-blocking.
- Crash resume is `max(shards.json.sequence_next, last chunk sequence + 1)`, so
  `sequence_next` is a FLOOR, not the resume point (D-S56-Q9): the only sequence
  refusal the server makes is reuse (`422 sequence_reused`,
  contracts/events/ordering.md §1), while a hole is accepted (§3), so a sparse
  record can delay a sequence but can never lose one. The reporter itself never
  writes a record ahead of the chunks (`playwright-mapping.md` "## shards"); a
  floor that is ahead of them anyway (a legacy or hand-edited file) leaves a
  hole that `events send` refuses loudly as `spool_corrupt` (§11, exit 3) rather
  than sending around it. A value that is not a safe integer is dropped on read
  rather than trusted. [DECISION] (D-S56-Q9) Decided
  A by the coordinator (owner rule 2026-10-23, recommended option); recorded for
  owner phase review as D-S56-Q9, non-blocking.
- Directories are created `0700`, every spool file is `0600`, and a symlinked or
  foreign-owned run/producer directory or chunk file is refused with exit 3
  `spool_unsafe_path` rather than followed.
- `cursor.json` holds `producer_id`, `next_unacked_sequence`,
  `last_acked_sequence`, `acked_count` and `updated_at`, with
  `last_acked_sequence = next_unacked_sequence - 1`; a missing file means
  "nothing acked yet" (`1`/`0`/`0`). It is replaced atomically — tmp file, fsync,
  rename, directory fsync — and every chunk the cursor claims is durable before
  it may advance: each chunk is fsynced once by this process (a fresh process
  syncs every chunk on its first ack) and the highest chunk — the only one a
  writer may still append to — on every ack, then the directory, so a send costs
  O(chunks) syncs in total rather than O(batches × chunks) and a crash can lose
  an ack but never acknowledge an undurable line.

### 11.2 Chunk retention and the two writer locks

D-S54-Q2: an acked chunk is **never** deleted before a finalize succeeds, so a
restarted reporter's chunk scan can never see a consumed chunk name vanish and
reuse it; the whole producer directory is removed at once after a successful
finalize (§11.7). Rotation always moves to `highest + 1`.

There are two locks, and neither replaces the other.

The **CLI lock** serialises CLI processes: `events send` and `runs finalize` hold
`<producer_dir>/spool.lock` — a `0600` record `{ pid, started_at }` created
atomically by hard-linking a fully written temp file (the `link` is the winner
decision, so the path is never observable empty or torn), containing those two
fields and nothing else — while they read, ack or purge. Because the record is
hard-linked into place, the spool directory must live on a filesystem that
supports hard links; where it does not (`EPERM`, `ENOTSUP`, `EOPNOTSUPP`, `EXDEV`
or `ENOSYS`), the lock is refused with exit 3 `spool_unsafe_path` and an actionable
hint instead of proceeding unlocked. A second
CLI process gets exit 3 `spool_locked` naming the live pid.

A stale lock — one whose pid is dead on this host, or an entry that cannot be a
lock — is taken over only while holding `<producer_dir>/spool.lock.takeover`, a
transient mutex with the same `0600` hard-linked `{ pid, started_at }` record.
The contender links the mutex first; when a live taker already holds it, the
second contender exits 3 `spool_locked` naming that taker's pid instead of
queueing, because a takeover lasts a few syscalls. Under the mutex it re-reads
`spool.lock`. A live record there — a successor that linked its own lock
meanwhile — stays at the path and is exit 3 `spool_locked` naming it; any other
record it did not observe, or none at all, makes the acquisition link
`spool.lock` again. Only the stale record it observed — dead or unreadable — is
renamed to a unique `spool.lock.<pid>.<uuid>.stale` quarantine, and what was
actually moved is read back: the observed stale record is deleted, while any
other record is put back at the path with a `link` that fails when a newer lock
already owns it, and the quarantine name is removed either way. The mutex is
released only while it still carries the contender's own inode; the dead mutex
of a taker that died is reclaimed by renaming it to a unique
`takeover.<uuid>.stale` quarantine, verifying the moved record is that dead one,
and deleting it — or putting it back when it is not. A takeover that did not win
the lock links `spool.lock` again, up to 3 attempts in total. Deleting a lock
therefore requires the moved file to be verified as the stale record the taker
observed, and reclaiming a dead mutex requires the same check; the window both
paths leave open is the one the code names — a crashed taker, two simultaneous
reclaimers, a third publisher, and a contender linking into another reclaim's
restore gap — which the post-rename verification narrows but does not close.
Only "there is nothing to read" (`ENOENT`, `ELOOP`, `ENXIO`) or a
file that cannot be a lock — non-regular, over 1 KiB, or unparseable — counts as a
dead holder, after one re-read following a short pause; the file is opened
`O_NOFOLLOW|O_NONBLOCK`, so a planted symlink, FIFO or device is neither followed
nor blocking. Any other errno (`EACCES`, `EIO`, `EMFILE`, `ENFILE`, …) means the
filesystem could not be inspected: that is exit 3 `spool_unsafe_path` and **no**
takeover, so a live lock can never be broken by a read failure. [DECISION] (D-S54-Q2) Decided A
by the coordinator (owner rule 2026-10-23, recommended option); recorded for
owner phase review as D-S54-Q2, non-blocking.

The **reporter lock** catches the writer the CLI lock cannot see (D-S56-Q8): the
reporter appends chunks without `spool.lock`, so it holds its own
`<producer_dir>/writer.lock` — the same `{ pid, started_at }` record, `0600`,
hard-linked into place — for the whole life of a writer. Every CLI command that
reads, acks, finalizes or deletes chunks (`events send`'s intake append and its
drain, and `runs finalize`) takes `spool.lock` first and then inspects
`writer.lock`:

- a live pid is exit 3 `spool_locked` naming that pid, with the hint "the reporter
  is still writing this producer". Nothing is sent, acked or purged, the command
  never waits and never takes the lock over;
- a pid dead on this host is ignored, and the lock file is left exactly where it
  is: the reporter's next start performs the verified rename-aside takeover, so
  the CLI can never delete a live successor's lock;
- a file that cannot be a lock — symlink, FIFO, device, over 1 KiB, unparseable,
  or `ENOENT`/`ELOOP`/`ENXIO` — counts as absent after one re-read;
- any other errno is exit 3 `spool_unsafe_path` with no takeover, so a lock the
  CLI could not inspect never becomes a purge of a live spool.

`runs finalize` re-checks `writer.lock` immediately before its recursive purge:
if a reporter started writing while the finalize request was in flight, the run
is still finalized but the producer directory is kept and announced as a warning.
The upload journal (`uploads/<identity>-<artifact_id>.json`, §12) is deliberately excluded
from this check: it only needs `spool.lock`, so a running test run never blocks
an artifact upload. [DECISION] (D-S56-Q8) Decided A by the coordinator (owner
rule 2026-10-23, recommended option); recorded for owner phase review as
D-S56-Q8, non-blocking.

### 11.3 Torn writes

D-S54-Q3: the reporter's lines carry no checksum, so a line is trusted when it
(1) ends with `\n`, (2) parses as JSON, (3) passes the Ajv envelope schema the
server checks with (T42), and (4) carries the next contiguous `sequence`. A
final line without its newline is a torn write: the reader ignores it, and only
the CLI truncates it away — when the CLI itself is the appender. A bad line
anywhere else is exit 3 `spool_corrupt` naming the chunk file and line number,
never silently skipped. One size rule rides on the same check: a single line
longer than the 32 MiB per-line guard (`maxSpoolLineBytes`, the same bound the
`--from` intake enforces) cannot be a line this CLI or a writer following this
contract produced, so it is exit 3 `spool_corrupt` naming the chunk and line
rather than buffered whole — the reader never grows its buffer past that bound. A
torn or stale `shards.json` is not a torn write in this sense: it is the
reporter's own record, written atomically and never read by the CLI (§11.1, D-S56-Q1).
[DECISION] (D-S54-Q3) Decided A by the coordinator
(owner rule 2026-10-23, recommended option); recorded for owner phase review as
D-S54-Q3, non-blocking.

### 11.4 Size cap

`EVIDGATE_SPOOL_MAX_BYTES` (default `268435456`, 256 MiB) caps one run directory
— the summed size of every file under `<spool_dir>/<run_id>`, all producers
included. The cap is enforced before an `events send --from` intake writes
anything, and it is reported when `events send` finds the run directory already
over it: exit 3 `spool_cap_exceeded` naming the run, the unsent sequence range and
the cap — never a silent drop (AC3). Raising the variable is the documented
remedy. The reporter enforces the same cap on its own side, before the first byte
of each batch, with the same error (`spool_cap_exceeded`, all-or-nothing), so the
limit is a write-time refusal on both sides rather than a CLI pre-flight only.

The intake is capped on the input side too: the reader stops as soon as the
running byte total would cross what is left (`cap` minus the run directory's
current bytes) and raises `spool_cap_exceeded`, so neither a multi-GB `--from`
file nor an endless stdin stream is ever held in memory. One `--from` line is
additionally bounded by the spool reader's own 32 MiB cap (`maxSpoolLineBytes`),
measured in UTF-8 bytes rather than UTF-16 code units, and refused as
`invalid_spool_input` instead of buffered — so an intake can never spool a line the
reader would reject as `spool_corrupt`. The cap is checked
against **every** producer's lines before the first append, so one intake call is
all-or-nothing across producers: a refused call leaves the spool byte-identical,
and re-running the same file cannot collide with a half-applied prefix.

### 11.5 Environment

| Variable                   | Default    | Effect                                                  |
| -------------------------- | ---------- | ------------------------------------------------------- |
| `EVIDGATE_SPOOL_DIR`       | none       | spool root; required by both commands, `missing_config` |
| `EVIDGATE_SPOOL_MAX_BYTES` | 268435456  | per-run directory cap (§11.4)                           |
| `EVIDGATE_SEND_DEADLINE`   | 1800000 ms | one deadline for a whole send (§11.6)                   |

The parsing rules are in §3; each refuses a bad value with `invalid_config`
naming the variable and never echoing it, and only `events send` and `runs
finalize` resolve them (lazily, §3), so a malformed value cannot break a command
that does not use the spool.

### 11.6 `evidgate events send`

`evidgate events send --run <uuid> [--producer <p>] [--from <file|->] [--json]`
(04.2.3-T1) drains unacked envelopes to `POST /v1/runs/{r}/events` (openapi
`postRunEvents`, 00 §9.3/§9.4).

- `--run` is required (a UUID). `--producer` restricts the command to one
  producer directory; without it every producer of the run is drained in sorted
  order. `--from <file|->` imports envelopes into the spool first (one JSON
  object per line, `-` is stdin) — the only CLI intake, and the only place the
  size cap refuses a write.
- Batching: at most **500 events** and **1 MiB** of raw `{"events":[…]}` body per
  request (AC4). `Content-Encoding: gzip` is applied only when compression saves
  more than 1 KiB **and** the raw body is at most 19× the compressed size, so a
  body the server's 20:1 expansion cap would refuse as `batch_too_large` is sent
  raw instead; otherwise the raw body is sent. One event that cannot fit a 1 MiB
  batch on its own fails the file with exit 3 `event_too_large` naming its
  `event_id` and `sequence`.
- `Idempotency-Key` per batch: `batch:` + lowercase SHA-256 hex of the UTF-8
  JSON array `[version, run_id, producer_id, [[sequence, event_id], …]]`, so the
  key is stable across process restarts and a different batch never reuses it; a
  retry resends the **same bytes with the same key** (belt and braces over the
  server's `event_id` dedupe). Well inside the 128-character cap.
- Concurrency: at most **4 batches in flight** per run.
- Retry: only 429, 408, 5xx and transport failures, with exponential backoff
  (base 500 ms, doubling, capped at 30 s) and full jitter. A server
  `Retry-After` (delta-seconds or HTTP-date) is honoured but never shorter than
  that attempt's jittered backoff — the longer of the two is the wait, so
  `Retry-After: 0` or a past date cannot spin. One deadline
  (`EVIDGATE_SEND_DEADLINE`) bounds the whole send: a wait that would reach the
  deadline fails `deadline_exceeded` instead of sleeping, and a transport failure
  that outlives the retries carries `transport_failed`. An envelope that says
  `retryable: false` is not retried.
- Fail fast, never retried: 401 (the cached CI token is purged, §7), 403
  `producer_slot_taken`, 409, 413 `batch_too_large`, 422 `unknown_producer` /
  `unknown_execution_key` / `sequence_reused` and every other 4xx — exit 3 with
  the server's `error.code` and `request_id` verbatim (T9). On the first fatal
  failure no new batch is dispatched and the ones in flight are awaited, so the
  cursor only advances over acknowledged batches; a batch that has not started
  retries nothing once a sibling failed (it stops instead of waiting out a
  backoff that can no longer deliver). The message names the run, the producer
  and the **full** unsent range as it stands after the send settled
  (`unsentRange()` — from the first unacked sequence to the last durable one),
  not just the failing batch's range. The cursor is not rolled back:
  nothing is marked `failed` on disk, and a later explicit rerun re-sends from
  the first unacked sequence (D-S54-Q4).
- A `duplicate` ack counts as delivered; `accepted` and `duplicate` are summed
  per batch and reported. Every 200 is verified before anything advances: one
  ack per event, in request order, naming the same `event_id` (case-insensitive
  GUID) with status `accepted` or `duplicate`, and body counts that match the
  acks — anything else is exit 3 `ack_mismatch` and the cursor stays put. A
  crash or a lost ACK resumes from
  `cursor.json`'s `next_unacked_sequence` — no event is skipped, and a resend
  keeps its identity (AC2). The command **never deletes spool data**; it only
  advances the cursor.
- Output: text mode, one line per producer that had work —
  `evidgate: sent run=<id> producer=<p> batches=<N> accepted=<A> duplicate=<D>`
  — and `evidgate: nothing to send run=<id>` when nothing was unacked. `--json`
  prints exactly one object:
  `{"run_id":…,"producers":[{"producer_id":…,"batches":N,"accepted":A,"duplicates":D}],"batches":N,"accepted":A,"duplicates":D}`
  (an empty `producers` array and zero totals when nothing was sent). No token
  is ever printed or written to the spool.

Exit codes: `0` when every producer is drained (including "nothing to send");
`3` for a usage, configuration, spool, transport or server error. The command
emits no other code.

### 11.7 `evidgate runs finalize`

`evidgate runs finalize --run <uuid> --producer <p> --shard <1..256>
--manifest-hash <sha256:64hex> [--keep-spool] [--stopped-by shard_timeout] [--json]`
(04.2.3-T2) declares one
producer slot done at `POST /v1/runs/{r}/finalize` (openapi `finalizeRun`,
00 §9.3, 05.3.2-T1) and prints the accepted state.

- Flags: every one is validated **before** `getToken()`, so a bad flag makes no
  request at all — not even the token exchange. Each option may be given once
  (§9 step 1); a repetition is exit 3 `usage`. `--producer` matches the openapi
  `^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$`, `--shard` the slot's own 1-based
  manifest index (1..256, no sign, no leading zero), `--manifest-hash` the
  server's `sha256:` + 64 lowercase hex form.
- `last_sequence` and `count` are **read from the spool, never from flags**:
  `cursor.json`'s `last_acked_sequence` and `acked_count`, under `spool.lock`
  (D-S54-Q2). Finalize never declares a sequence the server has not
  acknowledged: a spool that still holds unacked events is exit 3
  `unsent_events` naming the run and the unsent range (D7), a missing
  producer directory is exit 3 `spool_missing` — the command never creates one —
  and a cursor whose `acked_count` exceeds `last_acked_sequence` is exit 3
  `spool_corrupt` naming the file, never a declaration sent to the server.
- `--stopped-by` accepts only `shard_timeout` (a repetition or any other word is
  `usage`). When absent, finalize reads the producer's `stopped-by` marker
  `<spool_dir>/<run>/<producer>/stopped-by` under the producer lock (§15.5)
  and treats a trimmed `shard_timeout` as the value; an explicit flag wins. A
  marker with any other content is `spool_corrupt`. The purge after a 202
  removes the marker with the producer directory.
- The request body is exactly `{producer_id, shard, last_sequence, count,
manifest_hash}` (`additionalProperties: false`), with `stopped_by:
shard_timeout` added only when it applies. `Idempotency-Key` is the lowercase
  SHA-256 hex of the UTF-8 JSON array `['evidgate.finalize-key.v1', run_id,
producer_id, shard, last_sequence, count, manifest_hash]`, with `stopped_by`
  appended as the last element only when present — so every key derived
  without it is unchanged and stable across restarts, different whenever any
  value differs, 64 hex characters, exported as `deriveFinalizeIdempotencyKey`
  so a unit test pins it. One POST with a 30 s timeout.
- 202 (no body) prints `evidgate: finalized run=<id> producer=<p> shard=<n>
last_sequence=<L> count=<C>; reconcile accepted (asynchronous)`, or under
  `--json` one line
  `{"run_id":…,"producer_id":…,"shard":…,"last_sequence":…,"count":…,"manifest_hash":…,"state":"reconcile_accepted"}`,
  in that key order. Reconciliation is asynchronous server-side.
- After a 202 the producer directory is purged whole unless `--keep-spool` is
  given (a runner keeps nothing, a local investigation can keep the evidence).
  Immediately before the recursive removal the run and producer directories are
  re-checked as real, owned, non-symlink directories, so a directory swapped for
  a symlink is refused with `spool_unsafe_path` and the link's target is never
  deleted. Any purge failure after the 202 — that refusal included — is a stderr
  warning (`evidgate: warning: … (errno …)`, naming no path) and still exits 0:
  the run is finalized, the leftover spool is only local disk.
- A 403 `producer_slot_taken`, a 422 `unknown_producer` or `manifest_invalid`, a
  409 (`project_deleting`, `idempotency_conflict`) and a 413 `payload_too_large`
  exit 3 with the server `error.code` + `request_id` verbatim and **no retry**:
  exactly one request is made. The hint says the command is idempotent — the server
  arbitrates on the slot's closed marker, not on the key, so a repeat with a
  fresh key is the same no-op 202 — and re-running after fixing the cause is
  safe. A 401 purges the cached CI token (§7); a 403/422 keeps it.

Exit codes: `0` on a 202; `3` for a usage, configuration, spool, transport or
server error. The command emits no other code. A repeated finalize never
changes `stopped_by`: the server keeps the value stored by the first close.

### 11.8 Retention and the abandoned-spool sweep

The only automatic deletion is the purge after a successful finalize
(`--keep-spool` opts out). A spool is **never** deleted while it holds unacked
events, and no CLI command sweeps the spool root: an abandoned
`<spool_dir>/<run_id>` is the customer's to delete (a CI runner disappears with
it; a self-hosted runner is swept by the operator). [INFERENCE] The TTL sweep
itself is not built by 04.2.3 — it is a documented operator action, and a
scheduled sweep lands with the docs site (04.9.2-T1) if it is wanted. The spool
may hold test names and `ext` payloads (04.2.3 §8), so a leftover directory is
sensitive local data and a purge failure is reported, never hidden.

## 12. Artifacts upload

`evidgate artifacts upload` ships one file to evidence storage (04.2.4 §5, §6, §8):

```sh
evidgate artifacts upload --run <run_id> --file <path> --kind <kind>
  [--producer <slot>] --execution-key <sha256>
  [--attempt <n>] [--media-type <type>] [--dir <root>]...
  [--capture-config <path>] [--json]
```

- `--run` is the openapi `RunId` (UUID); `--file` is one file (one artifact per
  invocation); `--kind` is the closed server list (T20): `trace`, `video`,
  `screenshot`, `raw_report`, `dom_snapshot`, `a11y_snapshot`, `patch`,
  `ui_hierarchy`.
- `--capture-config <path>` is the run's pinned `config.v1` document (a bounded
  read of at most 128 KiB / 131072 bytes; it must be a regular file, not empty
  or oversize). The document must pass the packaged `config.v1`
  schema and its `run_id` must equal `--run`; an unreadable, invalid or
  foreign-run file is exit 3 `usage` before any token, request or artifact file
  open (fail closed). Only each kind's `capture_enabled` flag is read: a kind
  with `capture_enabled: false` is skipped before any token, request or artifact
  file open, with exit 0 and either
  `kind=<kind> state=skipped reason=capture_disabled file=<name>` or, under
  `--json`, `{ "file", "kind", "state": "skipped", "reason": "capture_disabled" }`.
  Other kinds upload unchanged. The CLI applies no redaction and never compiles
  `name_pattern` into a pattern. The upload-url route still refuses a kind
  disabled at that moment; a document-disabled kind stays skipped here even if
  re-enabled since, and an already issued upload URL stays valid.
- `--producer` is the manifest slot id of T54 (`shard-<index>`); it defaults to
  `shard-1`, the unsharded slot, and a sharded job passes its own `--producer`.
  The charset is the producer guard of every producer command
  (`^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$`).
- `--execution-key` is required: the 64-lowercase-hex digest of the planned
  execution the artifact belongs to. The CLI cannot derive it — only the
  manifest knows which execution produced the file — so guessing one would
  attach the artifact to the wrong execution server-side.
- `--attempt` is the execution attempt (`1` when absent), `--media-type` overrides
  the kind's static default, `--dir` adds an allowed root (repeatable).
- There is no `--sensitivity` flag. Sensitivity is the project's policy row, and a
  policy that refuses the kind is the server's verbatim error.
  [DECISION] (D-S56-Q7) Decided A by the coordinator (owner rule 2026-10-23,
  recommended option); recorded for owner phase review as D-S56-Q7, non-blocking.
  The body's optional `sensitivity` (raise-only, the single value `sensitive`) is
  sent only by a program that uses the uploader as a library (`evidgate-agent`). The
  `201` answers the stored value; such a caller sends the bytes only when the answer
  says `sensitive` (a server that does not know the member ignores it), otherwise
  `sensitivity_unconfirmed` and no `PUT`.
- `--json` prints one line:
  `{ "file", "artifact_id", "state", "bytes", "scan_state" }`. Without it the
  line is `artifact_id=<uuid> state=<state> bytes=<n> file=<name>`; `file` is the
  base name, control characters escaped.

The call sequence is the openapi one: `POST /v1/artifacts/upload-url` with body
`{run_id, producer_id, execution_key, attempt_no, kind, media_type, bytes,
sha256}` (`sha256` is `sha256:<64 lowercase hex>`), the PUT to the returned
`upload_url` with exactly the signed `required_headers`, then
`POST /v1/artifacts/{a}/complete` with its own `Idempotency-Key`.

No 2xx body is trusted before it is checked against `contracts/openapi.yaml`:
the `201` needs a UUID `artifact_id` (the same strict check the journal uses),
a non-empty `object_key`, a `upload_url`, a `required_headers` map of strings
and a parseable `expires_at`; the `complete` body needs the documented `state`
and, when ready, a `bytes` count. Anything else is `request_failed` (a
`bad_response`): it names the member, never a value, and no half-read URL is ever
PUT to.

### 12.1 The `upload-url` `Idempotency-Key`

`sha256` of a **length-prefixed** UTF-8 concatenation, one field per member, in
this order: `run_id`, `producer_id`, `execution_key`, `attempt_no` (decimal
`String(n)`), `kind`, `file_sha256` (`sha256:<hex>`), then `sensitivity` (only
when the body carries one, so every other key is unchanged), then `mint_no`
(decimal) — the last one only when it is not `0`. Each field is written as
`<byteLength>:<value>` (`byteLength` of the UTF-8 bytes, then `:`), which makes
the pre-image unambiguous: `ab|c` and `a|bc` cannot collide, and the appended
mint cannot be confused with a longer last field. Without the prefix the six
fields would also be a valid seven-field encoding.

The digest is 64 hex characters, inside the route's 128-character cap, and is
identical across process restarts: a retried or resumed upload replays the
stored `201` (T11/T92) instead of minting a second artifact row. `mint_no`
counts the `upload-url` mints for one upload identity inside the run's journal:
`0` is the AC1 key, `n > 0` is a deterministic renewal after an expired
presigned URL, so the dead row is never replayed. The identity is the six-key
`upload-url` body, so a different execution, kind or attempt is a different key
and therefore a different server row; a changed `--media-type` is the one
exception — it keeps the key (it is not a key field) and changes the body, so the
server answers its own `409 idempotency_conflict`, which surfaces verbatim and is
never retried. Either way the CLI starts again at mint `0` instead of resuming
the other record.

`complete` uses the same shape as `runs finalize`: the lowercase-hex SHA-256 of
the UTF-8 JSON array `["evidgate.artifact-complete-key.v1", artifact_id,
file_sha256, size]`.

### 12.2 The presigned PUT

- `Content-Length` and `x-amz-checksum-sha256` are required in the signed headers
  (T18 signs both). A response that signs neither, a length that disagrees with
  the `fstat` size, or a checksum that disagrees with the local digest is
  `request_failed` before the PUT: nothing is uploaded. So is a signed header the
  client must never send — `authorization`, `cookie`, `set-cookie`, `host`,
  `proxy-authorization`, `proxy-*`, `transfer-encoding`, `connection` — and one
  the transport owns, where `fetch` would throw a `TypeError` the retry loop
  would read as a transport failure: `expect`, `te`, `trailer`, `upgrade`,
  `keep-alive`, `content-encoding` (all case-insensitive). A signed header name
  that is not an RFC 9110 token, or a value carrying a character `fetch` refuses
  (CR, LF, NUL, ESC or any other byte outside tab / printable ASCII / Latin-1), is
  refused the same way (`request_failed`, never retried). Every refusal names the
  header — or, for a name that is not a token, the rule — and never its value, and
  nothing is sent.
- The bytes are read in two passes with O(1) memory: pass 1 hashes the **open
  descriptor** (the guard `fstat`ed inode) in 64 KiB chunks; pass 2 streams a
  **re-opened descriptor** for the PUT while re-hashing every chunk. That is the
  "one reading pass each / never buffer the whole file" rule of §8: the signed
  checksum header must exist before the PUT, so one pass cannot both produce it
  and send it.
- The descriptor pass 1 read stays open until the PUT is over, and every PUT
  attempt re-opens the file through the same guard: `O_NOFOLLOW|O_NONBLOCK`, then
  `fstat` with `dev`/`ino`/`size` compared against the pinned descriptor. A file
  replaced, symlinked over or resized between the passes is
  `upload_path_refused` (never retried, never completed), so the uploaded bytes are
  always the bytes that were hashed.
- If the digest or the byte count changes between the passes the upload aborts
  (`upload_checksum_mismatch`), the store object stays uncompleted under
  `pending/` and expires by lifecycle, and `complete` is never called.
- The bearer token never goes to the object store; the signature in the URL is
  the only credential there.
- The PUT has no 30 s per-request timeout (that cap belongs to the two JSON
  calls, §12.3). It is bounded by the remaining upload deadline only, plus an idle
  timeout that resets on every body chunk (60 s): a trace that takes minutes to
  send succeeds, and a connection that stops moving is aborted and retried instead
  of eating the rest of the deadline. The idle timeout covers the **sending** of
  the body; once the last chunk is out it is cleared, and the wait for the store's
  answer is bounded by the deadline alone — a store that takes longer than 60 s to
  verify a large object is not a stall and is not re-PUT from byte 0. A `ready`
  `complete` must also report exactly the local byte count; `bytes` `null`,
  missing or different is `request_failed`, never defaulted to the local size.

### 12.3 Retry, expiry and verbatim refusals

One policy for all three calls, shared with `events send` (`sender.ts`:
`backoffDelay`, `retryAfter`, `attemptSignal`, `isRetryable`):

- retried: `408`, `429` (the longer of `Retry-After` and the jittered backoff),
  every `5xx`, and transport failures (including the 30 s per-request timeout and
  the PUT's idle timeout). The 30 s cap applies to `upload-url` and `complete`
  only; the PUT is bounded by the remaining deadline plus its 60 s idle timeout
  (§12.2), because a multi-GB trace legitimately takes longer to send;
- never retried: `401` (the cached token is purged, best-effort, and the server
  code surfaces with the `evidgate auth login` hint), `403`/`409`/`412`/`422`,
  `413`, and a checksum mismatch;
- a `complete` `409` is terminal for that row, and that is deliberate: the route
  answers `200` when an already-ready artifact's `complete` is replayed, so a
  `409` is a real state conflict (a different row, a closed run) rather than a
  replay the CLI could wait out. Re-running the same command therefore reports the
  same server code and never mutates the row;
- one deadline for the whole upload: `EVIDGATE_UPLOAD_DEADLINE` (same grammar as
  `EVIDGATE_SEND_DEADLINE`: bare seconds or an `s`/`m`/`h` suffix, default `30m`,
  ceiling `24h`, a bad value is `invalid_config`). A wait that would pass the
  deadline is `deadline_exceeded` and names the last error's code, HTTP status
  and `request_id` — never the URL, the file or the bearer;
- a PUT `403`/`404`/`410` means the presigned URL is dead (T18: a `pending/`
  object lives 24 h, a URL about 15 min). The row cannot be re-signed, so the CLI
  requests a fresh `upload-url` with the next `mint_no`, at most three mints per
  invocation; the abandoned row expires under `pending/` and the run's
  `upload-url` count still yields at most one _completed_ artifact per file.

### 12.4 Allowed directories

The file's **realpath** must sit under a root, and both sides are resolved with
`realpath`, so `..` and a symlink planted inside a root cannot escape it:

- the default roots, relative to the working directory: `test-results/` and
  `playwright-report/`;
- every `--dir <root>`, added to the defaults.

Only a root's **final** component is inspected: a root that is itself a symlink is
refused (`upload_path_refused`, `the upload root <name> is a symlink`) before any
file is looked at, because `realpath` would otherwise adopt its target wholesale —
a repo-planted `test-results -> $HOME` would authorise the whole home directory.
Naming the real directory with `--dir` is the fix. Ancestor aliases still resolve
normally (macOS `/var` → `/private/var`, `/tmp` → `/private/tmp`), and a root that
does not exist is skipped rather than refused (it can contain no file).

The file is then opened with `O_NOFOLLOW|O_NONBLOCK`, `fstat`ed, and its
`dev`/`ino` are compared with the resolved path, so a swap between the check and
the open is refused, not followed. A non-regular file (FIFO, device, directory),
an empty file, a file owned by another user and a file over the kind's static cap
are refused before any request — not even the token exchange runs. The caps are
the server's (`contracts/evidence/artifact-kind-defaults.v1.json`): trace 100
MiB, video 200 MiB, screenshot 10 MiB, raw_report 256 MiB, a11y_snapshot 256
KiB, patch 64 KiB (the server refuses every `patch` upload); a kind without a
static default (`dom_snapshot`, `ui_hierarchy`) has no
client-side cap, so an over-cap file there is the server's 413.

The media type comes from the kind's static default matched on the extension
(`trace` `.zip`, `video` `.mp4`, `screenshot` `.png`/`.jpg`/`.jpeg`,
`raw_report` `.xml`/`.json`/`.html`/`.htm`/`.zip`); any other pair needs
`--media-type`, because the CLI cannot know the project's policy and does not
guess a type the server would refuse.

### 12.5 Journal and resume

With `EVIDGATE_SPOOL_DIR` set, one record per upload is written to
`<spool_dir>/<run_id>/<producer_id>/uploads/<identity>-<artifact_id>.json`
(§11.1), where `<identity>` is the first 16 hex of a SHA-256 over the
length-prefixed upload identity — every value the `upload-url` body is built from:

```json
{
  "artifact_id": "…",
  "file_sha256": "sha256:…",
  "size": 0,
  "kind": "trace",
  "execution_key": "…",
  "attempt_no": 1,
  "media_type": "application/zip",
  "put_done": false,
  "complete_done": false,
  "mint_no": 0
}
```

- Writes are tmp + fsync + rename + directory fsync under the producer's
  `spool.lock`, so two CLI processes never interleave; the directory is `0700`
  and a record `0600`. A symlinked `uploads/`, a planted symlink for a record and
  a record that does not parse are `spool_unsafe_path` / `spool_corrupt`.
- A busy `spool.lock` is **waited for**, not failed: `events send` holds the same
  lock for its whole run, so a journal write retries with bounded backoff until
  the upload deadline (a caller may shorten the wait; with no deadline at all it
  stops after 10 s) and re-raises the last `spool_locked` only when that wait is
  spent. The two updates after a transfer are the exception: `put_done` (after the
  PUT) and `complete_done` (after `complete`) are **best-effort** and wait at most
  a short budget (2 s) for the lock before swallowing `spool_locked` — the bytes
  are already in the store, and waiting out the deadline would leave `complete`
  with nothing. The pre-PUT `write` that records the minted row keeps the full
  deadline budget, because that record is what makes a restart resume instead of
  re-mint. A lost `complete_done` costs one repeat of the idempotent `complete`; a
  lost `put_done` costs a re-PUT of the same bytes — or a fresh mint when the
  presigned URL has expired — and never a second artifact.
- The record never carries the presigned URL, a token or a header value: those
  are bearer credentials and the journal survives the process (§6).
- Resume: the highest `mint_no` whose record matches the identity on **every**
  field (`file_sha256`, `size`, `kind`, `execution_key`, `attempt_no`,
  `media_type`) is the row to continue. A record for another execution, kind,
  attempt or media type is never resumed and never lends its `mint_no`: the
  command calls `upload-url` at mint `0` again — a new server row for the first
  three (they are key fields), and the server's `409 idempotency_conflict` for a
  changed `--media-type`, which the CLI reports verbatim. The name being digest-derived means a lookup reads the
  directory once and parses only its own candidates; a record written by an older
  CLI (a legacy `<artifact_id>.json` name, or one without the identity fields) is
  ignored rather than parsed, so it can neither crash a resume nor claim a mint.
- `put_done` means the bytes are in the store, so a restart calls only
  `complete`; `complete_done` means the artifact is committed `ready`, so a re-run
  answers from the journal with no request at all. A rejected `complete` leaves
  `complete_done` false, so a re-run asks the server again instead of reporting a
  rejected artifact as ready — and it asks about the _same_ row, so it is rejected
  again. The error's hint says so: the row stays rejected, fix the cause and
  re-run (a changed file has a new digest and mints a new row), or delete the
  record — `<spool_dir>/<run_id>/<producer_id>/uploads/<identity>-<artifact_id>.json`,
  or the whole `uploads/` directory — to start over.
  `put_done` is kept on a rejection because the bytes were stored successfully;
  only `complete` refused them.
- Without `EVIDGATE_SPOOL_DIR` the upload works exactly the same and has no
  resume state: a crash re-mints, and the deterministic key still keeps the
  server-side row count at one per file (T11/T92).
- `runs finalize` purges the whole producer directory after a successful
  finalize (§11.8), which removes `uploads/` with it; nothing else deletes a
  journal. A completed journal record is cheap (a few hundred bytes) and stays
  until that purge.

### 12.6 Output and redaction

- stdout carries only the artifact id, the state, the byte count and the base
  name; stderr carries the server's `error.code`, `request_id` and hint per §5.
- No presigned URL, signature header or bearer is ever written — not to stdout,
  not to stderr, not to the journal. Beyond the registered-secret rule (§6), a
  server message is passed through a URL rule: every `http(s)` URL with a query
  string loses the query (`…?[REDACTED]`), because a presigned URL IS a bearer
  credential and its signature travels there under whatever parameter name the
  provider uses; userinfo (`user:pw@`) is removed from any authority — any
  `scheme://`, a scheme-relative `//` and the percent-encoded spelling
  (`https%3A%2F%2Fuser%3Apass%40host`, `%2f%2f`, `%3a`, `%40`). The scan is one
  pass, never a rescan of a run it already consumed, so a megabyte of
  `%2f%2f`-shaped hostile text costs the same per byte as clean text. What it
  reads:

  - The userinfo ends at the last `@` before the first `/`, so a password may
    hold an `@`.
  - Once the run has its `:`, only `/`, `\`, CR, LF and a tab end it: a `'`,
    `"`, `?` or `#` is a password character (`postgres://svc:pa'ss@db/x`,
    `pa#ss`, `pa?ss` are real passwords) until a `@` closes the userinfo.
  - A raw space is a password character too (`user:one two three@host`), but
    prose uses that shape, so a run holding a space is stripped only when the
    text before the `:` holds no `.`, is not `localhost`, does not start a space
    right after the `:` and is not a port followed by words. So
    `Read https://docs.test: contact@example.com`,
    `http://localhost:3000, foo@bar` and `https://host:8080 and user@mail` stay
    readable. Residue: prose shaped `host:1 2 admin@corp.test` (a dotless name, a
    digit, then words) is stripped, because it is indistinguishable from a
    numeric password with a space.
  - A run without a space must not read as a host and port either, so
    `https://example.test:8080/users@corp.test` keeps its text.
  - The run is capped at 4096 characters, far above any token or JWT, and the
    bound keeps the scan linear.

  The `http(s)` query-or-fragment rule is unchanged.

- Server text that reaches a message is echoed only in a safe shape. A rejected
  `complete` names the artifact id and its `failure_code` when that is a plain
  token (`[A-Za-z0-9_.-]{1,64}`); any other value — an escape sequence, a newline
  that would forge a line, an over-long string — is replaced by the stable marker
  `invalid_failure_code`, so stderr and any `--json` copy of the message carry no
  server-controlled control characters. A signed header whose name is not an HTTP
  token is refused with a fixed message that does not echo it; a valid token
  longer than 64 characters is reported as `same`; a header value is never
  echoed (§12.2).

[DECISION] (D-S56-Q2) Decided A by the coordinator (owner rule 2026-10-23,
recommended option); recorded for owner phase review as D-S56-Q2, non-blocking:
`--execution-key` is a required flag rather than derived, because only the
manifest knows the planned execution and a wrong value would attach the artifact
to another execution server-side.
[DECISION] (D-S56-Q3) Same wording, non-blocking: `--producer` defaults to the
T54 unsharded slot `shard-1`; a sharded job must pass `--producer shard-<n>`.
[DECISION] (D-S56-Q4) Same wording, non-blocking: the `upload-url` key appends
`mint_no` only when it is not `0`, so the AC1 key is exactly the plan's
`sha256(run_id ‖ producer_id ‖ execution_key ‖ attempt_no ‖ kind ‖ file_sha256)`
and a renewal cannot replay a dead row.
[DECISION] (D-S56-Q5) Same wording, non-blocking: any query string is redacted,
the whole query rather than a named parameter list (see §12.6).
[DECISION] (D-S56-Q6) Same wording, non-blocking: a rejected `complete` does not
set `complete_done`, so a re-run re-asks the server (a rejection is replayable)
instead of answering `ready` from a record that cannot tell rejection from
success; the hint tells the operator the row stays rejected and names the journal
record to delete to start over (§12.5).

## 13. Gate

`evidgate gate --run <uuid> [--wait <n>[smh]] [--json]` (07.6.1) reads
`GET /v1/runs/{r}/decision` and turns the body into the process exit code a CI
step branches on. The response is the `Decision` schema of 00 §9.3 — one body for
an evaluated run and for one with no live evaluation row — read through the
generated SDK type, so the CLI never probes a member it cannot see:

- `PASS` exits 0, `FAIL` exits 1, `INCONCLUSIVE` exits 2 and `status: pending`
  (with `decision: null`) exits 2 after the wait ends; every other answer is exit
  3 (§2). Only a literal `PASS` may exit 0.
- The body is refused (exit 3 `request_failed`, no retry) when `status` is
  missing or outside `pending`/`evaluated`, when `decision` is missing or neither
  `null` nor one of the three upper-case verdicts, when `status: pending` carries
  a decision, or when `status: evaluated` carries `decision: null`. A refused
  status or decision value is server text and is never echoed; the message names
  the member only. The check runs before the verdict is read, so a pending body
  cannot read as a pass.
- A verdict is not final once the run holds newer evidence. A body whose
  `newer_evidence_revision` is a number (a frozen revision above the evaluated
  one, for example after late results) is read as `status: pending`: `--wait`
  keeps polling and ends with exit 2, never 0, whatever verdict the body carries.
  Without `--wait` it exits 2 at once. The `--json` line then has the pending
  shape plus a last key `newer_evidence_revision`, and stderr names the
  revision. An absent or `null` member (an older server) changes nothing; any
  other shape, or the member on a pending body, is exit 3.
- Three more shapes are refused the same way (exit 3, the value never echoed),
  because each one promises something the body does not carry:
  - a `missing` entry outside the closed nine codes of 00 §8.5 — `missing_shard`,
    `count_mismatch`, `artifact_missing`, `build_mismatch`, `unknown_status`,
    `setup_error`, `stale_epoch`, `missing_result`, `shard_timeout`;
  - `status: pending` with any evaluation-derived member non-null:
    `evaluation_id`, `evidence_revision`, `completeness`, `outcome`, `missing`,
    `reasons`, `policy_hash`, `manifest_hash`, `evaluator_version` or `mode`.
    `url` is the only member a pending body may fill, and a falsey non-null value
    counts: `missing: []`, `reasons: []`, `0`, `false` and `""` are all refusals;
  - `status: evaluated` with a `mode` that is neither `live` nor `null`; only a
    live evaluation row may be read as a verdict.
- Human mode prints `gate: <DECISION> (run <run_id>)` and one indented reason
  line per entry of `reasons`; `reasons: null` prints no reason line. A pending
  or timed-out run explains itself on stderr (`§6` redaction, control-character
  escaping, the 200-code-point and 50-line caps apply).
- Reasons are printed as the server's closed codes, not localised. `shard_timeout`
  in `missing` means the server recorded that a shard ran past its time limit.
  `suite_not_covered`
  means the run did not plan every required case and variant of its suite while the policy demands the whole suite (exit 2).
- `--json` prints exactly one object line on stdout. The five keys the gate has
  always printed come first, in their original order — `decision`,
  `completeness`, `evaluation_id`, `mode`, `url` — then the members the widened
  body adds: `status`, `evidence_revision`, `outcome`, `missing`, `reasons`,
  `policy_hash`, `manifest_hash`, `evaluator_version`. Every value is printed as
  the server sent it, except that a string member, and each entry of `missing`
  and `reasons`, is redacted (§6) before it is encoded. A scalar member the
  server does not send as its declared type prints `null`, never a derived
  value — `evidence_revision` only when it is an integer, so a fractional or
  numeric-string value prints `null` and is never rounded — and a `missing` or
  `reasons` that is neither `null` nor a list of strings makes the body
  unreadable (exit 3), like every other refused body.
  `missing` stays `null` (never `[]`) and every evaluation-derived member is
  `null` while `status` is `pending`. A consumer of the five-key line keeps
  parsing it; the added keys are the only difference.
- The release route (`GET /v1/releases/{id}/decision`, `ReleaseDecision`) keeps
  its own shape and is not read by this command.

## 14. Manifest build

Build a local [manifest.v1](manifest/manifest.v1.json) file from the catalog's
execution plan and a Playwright list report, then pass that file to
`manifests upload` (§8). Building does not upload a manifest or create a run.

```text
evidgate manifests build --suite-revision <uuid> (--playwright-list <file> | --all-members) --out <file> [--target-env <name> ...] [--environment-revision-id <uuid>] [--shards <N|per-execution>] [--shard-max-duration <duration>] [--producer-kind <word>] [--json]
```

| Flag                               | Required | Meaning                                                                                                                                                                                                                                  |
| ---------------------------------- | -------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `--suite-revision <uuid>`          | yes      | Suite revision whose complete execution plan must be exercised; a value that is not a UUID is a `usage` error.                                                                                                                           |
| `--playwright-list <file>`         | one of   | Bounded JSON report produced by Playwright list mode; not a test-results report or an identity sidecar.                                                                                                                                  |
| `--all-members`                    | one of   | Plan every member of the suite revision's execution plan, without a local test list (§14.6). Exactly one of this and `--playwright-list`; both, neither or a repeated `--all-members` is a `usage` error.                                |
| `--producer-kind <word>`           | no       | Written as `producer_hint` on every shard; the server picks the parser of a raw report from it (`pytest-junitxml` for pytest `--junitxml`). Must match `^[a-z][a-z0-9-]{0,63}$`, else `usage` before any request.                        |
| `--out <file>`                     | yes      | New manifest file to create; an existing file or symlink is refused.                                                                                                                                                                     |
| `--target-env <name>`              | no       | Repeatable, at most 32 unique names matching `^[a-z0-9][a-z0-9_-]{0,63}$`; defaults to one `default` target. Duplicates are refused.                                                                                                     |
| `--environment-revision-id <uuid>` | no       | Optional UUID, normalized to lowercase and emitted as `environment_revision_id`; omitted by default.                                                                                                                                     |
| `--shards <N\|per-execution>`      | no       | Integer from 1 to 256, or one shard per execution; defaults to 1. The resolved count must not exceed 256 or the execution count.                                                                                                         |
| `--shard-max-duration <duration>`  | no       | Shard time limit as `<n>` seconds or `<n>[s\|m\|h]`, whole seconds from 60 to 86400 (`1m` to `24h`). Any other value is `shard_max_duration_invalid` before any request. Emitted as `shard_plan.shard_max_duration`; omitted by default. |
| `--json`                           | no       | The global JSON mode: print the one-line success object instead of the text summary; the manifest file itself is unchanged.                                                                                                              |

Global API/project configuration and token sources remain those of §3–§4.
The command requires a token (`requireToken: true`) with `suite:plan_read`.

### 14.1 Local checks before authentication

The command validates its flags and reads and parses the list report **before**
calling `getToken`. Every flag problem is refused before the token is read,
except a resolved shard count exceeding the execution count (or the 256-shard
cap for `per-execution`): this one post-token flag refusal needs the plan read
and occurs before the output file is created. A missing flag, unreadable report,
invalid JSON, unsupported report shape, invalid local variant metadata or a
repeated case-and-variant therefore causes no token exchange and no execution-plan
request. The report is read as a bounded file whose containment root is the report's own directory:
the reader resolves the entry name under that root's realpath and refuses a
report that resolves outside it, so a symlink whose target stays inside the
directory is followed. A report over
10,000 tests is refused with `manifest_input_too_large` at this stage.

The identity input is the existing Playwright list mapping, including the
selected project's `metadata.evidgate.params` when present. It is not a
filename/title-only guess and it does not introduce a second identity source:
`normalizeVariant` resolves each test's variant hash while the report is parsed.
Invalid report input is `manifest_report_invalid`; unreadable input is
`manifest_report_unreadable`; invalid variant metadata is
`manifest_variant_invalid`. Two tests that resolve to the same `evidgate.id` and
`variant_hash` are `manifest_test_duplicate`: the report is refused, never
deduplicated, so one execution can never be claimed by two results. All failures
exit 3, including flag/configuration errors and authentication, transport,
mapping, schema and output failures.

### 14.2 Execution-plan walk and server errors

After local validation, the generated SDK operation
`getSuiteRevisionExecutionPlan` reads
`GET /v1/suite-revisions/{r}/execution-plan` through the shared API-call helper
with the GET replay-safe policy. Every request uses `limit=500`; subsequent
requests pass the preceding page's `next_cursor`. A null cursor ends the walk.

The complete walk is bounded to 20 pages and 10,000 members. A continuation
requiring a twenty-first page or a member count above 10,000 is refused with
`manifest_input_too_large`, not silently truncated. A page above the route's
500-member limit is `manifest_plan_invalid` (see below) and is refused before
any of its members is mapped.

The command refuses the entire plan with `manifest_plan_invalid` when:

- the plan has no members (a manifest that runs nothing must not claim a
  revision);
- a continuation cursor repeats, or a non-null `next_cursor` is empty;
- a page has no `members` list, lists more than 500 members, or its
  `suite_revision_id` is missing or differs from `--suite-revision`;
- the page's `next_cursor` is neither `null` nor a string;
- a member is not an object, its `case_id` or `annotation_id` is not canonical lowercase,
  `variant_hash` is not `sha256:` followed by 64 lowercase hexadecimal
  characters, or `case_revision_id` is not a lowercase UUID;
- one `case_revision_id` and `variant_hash` pair is listed twice;
- a member's variant is not the one the local test resolves to, or a member
  has no matched test by the time executions are built (the plan changed while
  it was read);
- the members are not a full case × variant product: the execution count must
  equal distinct case revisions × distinct variants × target environments,
  because no manifest can describe a partial matrix (the upload would otherwise
  reject it as `matrix_not_covered`).

No partial plan is mapped or written. Once the complete plan is known, the
resolved shard count is checked: a count above the execution count, or above 256
for `per-execution`, is `manifest_shards_invalid`. That is the only flag refusal
that needs the plan read; it still precedes output creation. A 401 deletes the
cached token best-effort, then reports the original server error. A 403 keeps the
token, preserves the server problem, and adds the hint `this token lacks
suite:plan_read; re-mint it (tokens minted before that permission existed lack
it)`: the permission arrived with migration 0111, so tokens minted before it
lack the scope while the cached copy is otherwise still valid. A 404 or 5xx also
preserves the server problem body through the normal §5 redaction/error-envelope
handling, rather than replacing it with a mapping error. An unusable server
envelope uses the §5 fallback `request_failed`, whose message names the HTTP
status only; network, timeout and refused-redirect failures use `transport`.
These failures exit 3 and do not print a stack trace, a request URL or a token.

### 14.3 Complete, one-to-one mapping

The command builds the execution plan directly from the paged plan read and
passes it to the existing `mapTestsToMembers` mapping; there is no separate
manifest-build matching algorithm. A test's `evidgate.id` is matched against the
plan member's `annotation_id`, never its `case_id` (the server's internal id).
Both directions must be complete before output is created:

- A local test with no plan member is `manifest_test_unmapped`.
- A local test matching multiple plan members is `manifest_test_ambiguous`.
- A plan member without a local test is
  `manifest_plan_member_unexercised`. Diagnostics name at most 20 members as
  `annotation=… variant=…` and count the remainder; they never echo an unbounded
  member list.
- Two local tests resolving to the same `evidgate.id` and `variant_hash` were
  already refused as `manifest_test_duplicate` in §14.1, before the plan was
  read.
- A variant that resolves but holds parameters a manifest cannot carry is
  `manifest_variant_unrepresentable`: manifest parameters need lowercase keys
  and string values only. The refusal names the test and gives that hint.

Each refusal exits 3. The command cannot produce a success manifest by dropping
an unmapped test, ignoring an unexercised member, choosing an ambiguous member
or silently merging duplicate tests.

### 14.4 Emitted file and output

Before the document is built, the exact UTF-8 size of its `planned_executions`
array (every member × every target environment) is computed; a size over the
32 MiB (`33554432` byte) `x-max-bytes` is refused as `manifest_invalid` and no
file is created. The estimate is a lower bound of the document, so it never
refuses a manifest the schema check accepts; the check after serialisation stays
as the backstop.

The manifest is validated with the existing packaged `manifest.v1` validator
against [manifest.v1.json](manifest/manifest.v1.json) **before** writing; a
document that fails it is `manifest_invalid` and no file is created. Its minimal
shape contains:

- `schema_version: 1` and the requested `suite_revision_id`;
- `planned_executions`, one entry per plan member × target environment, in plan
  order and then target argument order, with that member's `case_revision_id`,
  the matched local test's `variant.params` and the `target_env`. `required` is
  omitted, so the schema default `true` applies;
- `matrix.case_revision_ids` in first-appearance plan order, `matrix.variants`
  de-duplicated by canonical parameters, and `matrix.target_envs` holding the
  requested targets;
- `shard_plan.shards` partitioning all `E = plan members × target environments`
  executions into `N` contiguous ranges, with inclusive `from_index` and
  exclusive `to_index`. Each range has `floor(E / N)` entries, and the first
  `E mod N` shards have one extra. `per-execution` resolves `N` to `E`; a count
  above `E` or 256 is refused before output creation;
- `shard_plan.shard_max_duration` (whole seconds, 60..86400) only when
  `--shard-max-duration` is given; the key follows `shards`. Without the flag
  the document and its bytes are unchanged from before the flag existed;
- `env_needs.target_envs` with one `{ target_env }` entry per requested target
  and no secret references;
- `environment_revision_id` only when supplied, normalized to lowercase. A run
  cannot be created from a manifest without it (§9, `unknown_environment_revision`);
- `shard_plan.shards[].producer_hint` only when `--producer-kind` is given.

Defaults are unchanged: one target named `default`, one shard named `shard-1`
spanning all executions, and no `environment_revision_id`. Targets are planning
labels, not discovered or provisioned deployment environments. Shards are named
`shard-1`, `shard-2`, and so on. Variant parameters come from the matching
project's `metadata.evidgate.params` when available; the unparameterized variant
uses `{}`. The builder does not invent an environment revision or infer secrets.

The manifest bytes are compact JSON with a single trailing newline and a fixed
key order: the same complete plan, report and options produce identical bytes.
No timestamp, random id, token or credential is added. Creation is exclusive,
with a requested mode of 0600 (subject to the platform's permission model); an
existing output is `manifest_output_exists`, including an existing symlink. The
command never follows an output symlink or overwrites an existing manifest.
Other output creation/write failures are `manifest_output_unwritable`. A
partial `--out` created by this run is removed when the write fails (best
effort: an entry that replaced it before the identity check is left untouched;
a swap between the check and the unlink cannot be excluded, Node has no
unlink-by-identity call).

Success exits 0. Text mode prints one line:

```text
manifest=<out> executions=<n> suite_revision_id=<id>
```

`--json` prints one compact object line plus a trailing newline, with the path,
execution count and suite revision id:

```json
{
  "manifest": "evidgate-manifest.json",
  "executions": 2,
  "suite_revision_id": "11111111-1111-4111-8111-111111111111"
}
```

Neither output mode prints a credential. Errors follow §5 and the global
redaction rules; `--json` does not turn a failure into a success object.

### 14.5 Examples and boundaries

For a project whose Playwright configuration supplies the existing Evidgate
identity metadata, enumerate first, build into a new path, then upload:

```sh
npx playwright test --list --reporter=json > playwright-list.json
evidgate manifests build \
  --suite-revision 11111111-1111-4111-8111-111111111111 \
  --target-env default --shards per-execution \
  --playwright-list playwright-list.json --out evidgate-manifest.json
evidgate manifests upload --file evidgate-manifest.json --json
```

Use a new output path for another build; the command has no overwrite flag and
no Playwright-project selection flag: the report itself is already scoped to the
project that produced it. Sidecar identity sources are not supported.
Removing or replacing the Pilot-0 script builder is also outside this command's
scope. The Pilot-0 live build/upload path has **not been exercised against a real
server**; these examples do not claim that live validation.

### 14.6 Every member (`--all-members`)

For a suite whose tests are not listed by Playwright (their results arrive as a
report file, for example pytest `--junitxml`), `--all-members` plans every member
of the execution plan:

```sh
evidgate manifests build --suite-revision <uuid> --all-members \
  --producer-kind pytest-junitxml --environment-revision-id <uuid> \
  --out evidgate-manifest.json --json
```

The plan is read and bounded as in §14.2, and the manifest is built, sharded,
sized, validated and written as in §14.4. §14.1's report checks and §14.3 do not
apply: there is no local list. Differences:

- Each member is planned with empty parameters. A member whose `variant_hash` is
  not that of the empty variant `{}` refuses the whole build as
  `manifest_variant_unsupported` (at most 20 are named as
  `annotation=… variant=…`, the rest counted), after the plan read and before any
  file is created: a parameterized plan needs `--playwright-list`.
- **No local check is possible.** Nothing here proves that a test exists for a
  member. A member that has no result when the run is reconciled is missing
  evidence: the run is incomplete and the decision is never PASS.
- A report result is matched to a planned execution by the test's name, so a
  manifest with more than one target environment makes every name ambiguous and
  no result maps. Use one `--target-env` with a report.

A raw report upload needs one planned `--execution-key` (§12) although the file
covers many tests. In this mode only, the output names keys for it: for each
shard, the `execution_key` of every planned execution, in plan order. The key
states which shard (and which report file) the upload belongs to; the results
inside are matched by their own tests' `evidgate.id`.

One key is one report file: give each file of a shard its own key, and upload a
corrected copy of a file with that file's key. Two different files under one key
would read as a file and its correction, so a good second file could hide an
unreadable first one. A shard therefore takes at most as many report files as it
has planned executions.

Text mode adds one line per shard after the summary line, with the shard's first
key:

```text
report_execution_key shard=shard-1 execution_key=<64hex>
```

`--json` adds a `report_keys` member after `suite_revision_id`:

```json
{
  "manifest": "evidgate-manifest.json",
  "executions": 2,
  "suite_revision_id": "11111111-1111-4111-8111-111111111111",
  "report_keys": [{ "shard_id": "shard-1", "execution_keys": ["<64hex>", "<64hex>"] }]
}
```

## 15. Local run

Run the developer's Playwright tests and deliver them as one run. The command composes §14
(manifest of the selected tests only), §8 (upload), §9 (create), §11 (spool, send, finalize) and
§12 (attachments); it adds no route. User guide:
[`docs/quickstart/local-runs.md`](../docs/quickstart/local-runs.md).

```text
evidgate run --suite-revision <uuid> --environment-revision-id <uuid> [--grep <regex>] [--script <uuid>]... [--playwright-project <name>] [--config <path>] [--shard-max-duration <duration>] [--json]
```

`EVIDGATE_SPOOL_DIR` is required. The command requires a token (`requireToken: true`).
`--shard-max-duration <duration>` (`<n>` seconds or `<n>[s|m|h]`, 60..86400, else
`shard_max_duration_invalid` before any request) sets `shard_plan.shard_max_duration`
on the run's own manifest (now always one shard, `shard-1`). Its value is part of
the selection digest, so a resumed invocation with another limit is `run_mismatch`.

### 15.1 A subset run is not a regression verdict

The manifest declares only the selected tests, and reconciliation and evaluation count only
declared executions. A run narrower than its suite can therefore be decided `PASS`. Text output
always states `selected=N/M`, with `(subset)` when `N < M`; `--json` carries `selected`,
`planned` and `subset`. Such a result must not be read as a regression verdict. The command sends
no `release` and no `ref`.

The create request carries `origin: local` and, when a selected spec file is listed in the
`evidgate-scripts.json` beside it (§18), `script_revisions`. A file is matched to a list entry by
its name and by its marker id:

- listed and equal: pinned;
- listed and different: `script_changed` or `script_line_endings` before any request;
- not listed but carrying a marker: it runs unpinned and stderr names it once
  (`evidgate: <file> is not an approved script; it runs without a pin`), so a draft can be run;
- more than 200 pins: `script_limit`.

The pins are recomputed immediately before the Playwright process starts; a difference is
`script_changed` and no test runs. A file that the tests themselves import or generate is not
covered, and `origin` and the hashes remain the caller's statement.

### 15.2 Test process and attachments

- The test process receives an allow-listed environment and no token, there or over IPC. `--add-reporter` keeps
  the developer's reporters; it needs `@playwright/test` 1.63.0 or newer, checked before any
  request by the installed reporter in a process with that same environment. Arguments are passed
  as an array, never through a shell. The tests run under the developer's account, so this is not
  a sandbox: a test can still read that account's files and processes.
  `evidgate-agent` sets `EVIDGATE_ATTACHMENT_DELEGATE=spool` instead: its test container holds no
  credential and no channel, so the reporter writes one request per attachment (protocol
  `evidgate.attachment-request.v1`, at most 16 KiB) under `<spool>/attachment-requests/` with a
  placeholder artifact id, and the agent uploads the file after the tests and replaces the id.
- The reporter spools events; attachments are requested from the parent over the Node IPC channel
  (`EVIDGATE_ATTACHMENT_DELEGATE`, set only by this command). The parent treats every message as
  untrusted: closed schema, bounded size and count, the allowed directories of §12.4, and no token
  or presigned URL in a reply. Kinds the run disables are not uploaded; capture itself follows the
  Playwright config.

### 15.3 State, resume and exit code

- One pointer file per server and project under the spool directory (mode `0600`, written atomically) holds the manifest, the idempotency key, `origin`, the pins and a digest
  of the selection flags, written before the create request. The same command after an
  interruption reaches the same run; recorded results are sent without running the tests again. A
  command with a different selection is refused with `run_mismatch` while such results exist.
  With nothing recorded, other pins (or a pointer written before pins existed) start a new run,
  so a key is never reused with another body. `run_closed` removes the pointer.
- Results are test events. A spool that holds only run notes (a failed global setup or web server,
  or an interruption before the first test) is discarded, and the tests run again.
- Exit `0` once the results are delivered, **including when tests failed**; exit `3` on every
  refusal, with `evidgate: error <code>: …` on stderr. The user guide lists the codes.
- The same guard as `runs exec` (§15.5) runs for the whole Playwright process. A
  literal `run_state: canceled` stops the tests (SIGINT, then SIGKILL after 30 s),
  closes the upload broker, sends nothing more, deletes the pointer and exits `4`.
  When the configured `shard_max_duration` elapses first, `stopped-by`
  (`shard_timeout`) is written to the `shard-1` producer directory before the stop
  signal (a failed write warns on stderr and still stops the shard), then the tests are
  stopped. With that marker on disk, the reporter appends no `test.finished` for a
  Playwright `interrupted` attempt, so the stopped attempt is missing rather than a
  confirmed failure; the recorded results are still sent and finalized with
  `stopped_by: shard_timeout`, stderr says
  `evidgate: the shard ran past its time limit; recorded results were sent`, and the
  command exits `5`. Without `--shard-max-duration` only the cancel poll runs and no
  time limit applies.

### 15.4 Output

```text
evidgate: run <id> tests=<n> passed=<p> failed=<f> events=<e> duplicates=<d> artifacts=<a> origin=local selected=<N>/<M> [(subset)]
```

The line starts `evidgate: resumed run` when an earlier invocation created the run. `--json`
prints `run_id`, `tests`, `passed`, `failed`, `events`, `duplicates`, `artifacts`, `origin`,
`resumed`, `selected`, `planned` and `subset`; the developer's reporters then write to stderr.

### 15.5 `evidgate runs exec`

```text
evidgate runs exec --run <uuid> --shard <1..256> [--manifest <file>] -- <command> [args...]
```

Runs one shard's own command (for example `npx playwright test --shard=1/4`) in CI
under the run's cancel poll and, when given, the shard time limit. It needs a
token (`requireToken: true`) to poll. The child inherits the caller's environment
as it is, including any Evidgate token set there (`EVIDGATE_INGEST_TOKEN`; the
reporter needs it), plus `EVIDGATE_RUN_ID`; the CLI adds no token and never
prints the command line, its arguments or any environment value. There is no
shell: `<command>` is spawned directly with the arguments after `--` as typed.

- The flags are `--run`, `--shard` and optional `--manifest`; each may appear
  once. A literal `--` and a non-empty command after it are required, and no
  positional may appear before `--`. A bad UUID, shard, missing or repeated flag
  or missing command is exit 3 `usage`; every manifest and limit refusal below
  also happens **before** the child starts.
- `--manifest <file>` is read with the §8 bounded reader and validated against
  the packaged `manifest.v1` schema: unreadable/oversized files keep
  `manifest_unreadable`/`manifest_too_large`, a schema failure is
  `manifest_invalid` (details name schema paths, never the file's content), a
  `--shard <n>` outside `1..shard_plan.shards.length` is
  `manifest_shard_missing` (the server's producer `shard-<n>` is the n-th shard
  by position; a manifest's own `shard_id` may be any id), and
  `shard_plan.shard_max_duration` is checked by the same 60..86400 rule
  (`shard_max_duration_invalid`). The file must be the exact manifest the run
  was created with; the CLI reads it as given and cannot prove it matches the
  uploaded manifest or the run's server-side statement — that stays the
  caller's responsibility.
- Without a time limit (no `--manifest`, or one without
  `shard_max_duration`) it prints exactly one stderr line,
  `evidgate: no time limit applies to this shard (cancel poll only)`, and runs
  under the cancel poll only. `--manifest` with a limit requires
  `EVIDGATE_SPOOL_DIR` (or the configured spool directory) because the timeout
  marker needs it: a missing one is `missing_config`, refused before the child
  starts. The child's stdin is closed (it is never inherited from the CLI's
  input).
- The guard polls `GET /v1/runs/{r}/decision` about every 10 s (±20% jitter,
  15 s request timeout). Only a literal `run_state: canceled` stops the child
  (exit `4`). A `401`/`403` from the poll — or from the token mint behind it —
  stops polling after one fixed stderr notice; other failures — non-2xx,
  `5xx`, `429`, invalid bodies, timeouts, network errors — are retried with
  capped exponential backoff and never stop the command, and any non-OK answer
  carrying `Retry-After` is honoured up to 60 s. The watchdog is independent of poll
  answers: after the configured limit the shard is stopped even when the
  server is unreachable.
- Stopping sends SIGINT to the child's process group on POSIX and, after a
  30 s grace measured from that signal, SIGKILL to the group; on Windows,
  `taskkill /F /T /PID`. For a time limit the `stopped-by` marker is written
  and awaited before SIGINT is sent; a failed write warns and the stop still runs.
  A child that ignores SIGINT and its grandchildren are gone after the grace; when the
  direct child exits first during a stop, the group keeps the rest of that grace
  and is killed once it is empty or the grace ends, or at once with SIGKILL when a
  further user SIGINT/SIGTERM/SIGHUP arrives. A child that exits at the same moment
  is not a timeout: the guard stops only while the child is still running.
- Exit codes: `4` when canceled (stderr: `evidgate: the run was canceled; the
shard was stopped`); `5` on the time limit, after writing the marker
  `<spool_dir>/<run_id>/shard-<n>/stopped-by` (mode 0600, atomic, content
  `shard_timeout`, written before the stop signal; stderr: `evidgate: the shard ran past
its time limit and was stopped`, a write failure is a warning and still exits `5`);
  otherwise the child's own exit code unchanged, or `128 + signal` when the child died
  from a signal. `runs exec` never sends events, uploads or finalizes; the marker is
  read by `runs finalize` (§11.7) or `--stopped-by shard_timeout` supplies it.

## 16. Generate

`evidgate generate --case <uuid> --env <key> [--seed <path>] --out <dir> [--json]`
(13.5.1-T1.5) turns an approved manual test case into one Playwright spec
against one approved environment. It never accepts a URL: the server resolves
the case, the environment's base URL, allowed origins, revision hash and the
exploration caps before any browser starts, and everything after that stays on
the caller's machine.

- **Credential.** The command sends the project API token (`EVIDGATE_API_TOKEN`)
  as a bearer and exchanges no ingest token, so `requireToken` is false and a
  missing `EVIDGATE_API_TOKEN` is the existing `missing_config` error.
- **Flow.** `POST /v1/projects/{p}/generated-scripts/context` (once, `policy:
none`) → resolve `@playwright/test` from the current working directory
  (`playwright_unavailable` when it is absent or older than 1.63) → explore the
  environment in a headless browser (a `--seed <path>` file runs first, so a
  read or import failure is `seed_unreadable`, a failure while it runs is
  `exploration_failed`) → bind each case step → emit
  the spec → write `<script_id>.spec.ts` under the real `--out` directory →
  register it with `POST /v1/projects/{p}/generated-scripts` (`policy: none`,
  exactly one request) with `Idempotency-Key` equal to the fingerprint of the
  emitted script identity.
- A server refusal of the context route (or of registration) stops before any
  browser starts (context route) and exits 3 with the server's `error.code` and
  any `detail:` lines; registration is never retried.
- **Output.** `--json` prints exactly one object line with the seven members
  `script_id`, `state`, `content_hash`, `file`, `bound`, `unbound`,
  `not_applicable`. Human mode prints the same members as `key=value` and one
  line saying no page evidence is captured or uploaded. No step text, locator
  value, URL path or token appears in any output; the `--seed` file is never
  uploaded, logged or embedded.
- **Unbound steps.** A step the binder cannot bind still generates: the emitted
  script throws `evidgate: step N is unbound (<reason>)` at that step's
  position (no `skip`/`fixme`, never a soft assertion, so later steps do not run
  and the script is red), the server registers the script and keeps it
  `draft`, and the command still exits 0; the counts say how many steps are
  bound, unbound or not applicable.
- **Write and register.** The file is written atomically with mode 0600 to
  `<realpath(--out)>/<script_id>.spec.ts`; the file name comes only from the
  script id, and the atomic replace swaps a symlink at that name instead of
  writing through it. When registration fails, the file stays on disk, the
  command exits 3 with the server's `error.code`, and nothing is retried.
- **Locator policy.** The emitter refuses (exit 3 `locator_policy_violation`)
  any CSS selector that is XPath, a `>>` chain, carries a selector-engine
  prefix (`text=`, `role=`, `xpath=`, …) or is positional (`:nth-*`,
  `:first*`, `:last*`, `:eq(`…); a step URL that is neither empty nor a
  single-slash relative path is refused `origin_not_allowed`.
- **Lint before write.** The emitted text is linted by
  `@evidgate/healing-validator` before anything is written or registered. A
  finding, or a lint that cannot run, exits 3 `locator_policy_violation`: no
  file, no registration request, and one `detail:` line per finding (up to 20)
  as `rule=<id> reason=<code> line=<n> column=<n> [step=<n>]`, never script text.
  The rule ids are in
  [`healing/validation-reasons.json`](healing/validation-reasons.json); a
  registered script carries `lint_state: passed` as the client's claim, which the
  server does not verify. The `Idempotency-Key` does not cover that member, so
  registering the same script again within the key's life with a CLI that did
  not send it gets `409 idempotency_conflict`.
- The guide in
  [`docs/security/generate-playwright-script.md`](../docs/security/generate-playwright-script.md)
  lists the destructive-word rule, what the origin guard cannot prove and the
  emitted-code policy.

## 17. Catalog push

`evidgate catalog push [--root <dir>] [--commit <sha>] [--dry-run] [--json]`
registers customer-owned tests and suites from their own CI as one content-
idempotent `POST /v1/projects/{p}/case-registrations` request. The working tree
never leaves CI except through the selected text files below; Evidgate has no
access to the repository.

- **Flags and commit.** `--root` defaults to the current directory; `--commit`
  is a single 7–64 lowercase hex SHA, else `GITHUB_SHA`, else `CI_COMMIT_SHA`
  (an empty or invalid non-empty value is refused `usage`). `--commit` is not
  required with `--dry-run`; a real push without a resolvable commit is a
  `usage` error before any token or request. Push commits in order (oldest
  first): the server does not today reject an older commit applied after a
  newer one. Repeated `--root`/`--commit` or unknown flags are `usage`.
- **Credential and scopes.** `requireToken` is false so `--dry-run` can run
  without any token source; a real push calls `getToken()` after local
  discovery and sends its bearer. The token needs `case:write`, plus
  `suite:write` when a root suite manifest is sent. A token that opted in to
  these scopes also reaches the other case and suite write routes of its own
  project (edit a case, its requirement reference, import mappings, create a
  suite or a suite revision); each of them checks the token's project.
  A 401 purges the cached token best-effort before the server error is printed; the server's closed
  `error.code` (403 `forbidden`, 404 `not_found`, 409 `invalid_transition`,
  413 `payload_too_large`, 422 `request_invalid` / `empty_tree` /
  `incomplete_tree` / `cross_project_member`, 503 `unavailable`) passes through.
  The request carries no `Idempotency-Key`; the route is content-idempotent and
  follows the shared `replay-safe` call policy.
- **Selected files.** Only these leave CI, in deterministic ordinal path order
  with `/` separators: every file in the tree whose extension is one of `.ts`,
  `.tsx`, `.js`, `.jsx`, `.mjs`, `.cjs`, `.mts`, `.cts` or `.py` and whose text
  contains `evidgate.id`; every file named `evidgate.cases.yaml` at any depth;
  every file a sidecar's `cases[].file` names (relative to that sidecar's
  directory, any extension, and it must exist in the tree); and the root
  `evidgate.suites.yaml` text, sent as the request's `suites_manifest` rather
  than a `files[]` entry (if a sidecar explicitly lists it, the sidecar rule
  also includes it). Other source kinds are sent only through a sidecar, as
  whole hashed files.
- **Walk and ignore rules.** The walk starts at `--root` and follows no
  symlink, wherever it points; a sidecar that names a linked file is refused.
  It skips `.git` and `node_modules` entries. A `.gitignore` in each walked directory adds rules
  scoped to that directory and overrides its parents: comments and blank lines,
  `!` negation, trailing `/` for directory-only rules, leading `/` anchoring,
  `*`, `?`, `**`, backslash escapes and simple `[...]` classes are supported;
  a POSIX class (`[[:digit:]]`), an escape inside a class, a class opening with
  `]` or a trailing lone backslash refuses the tree. An ignored directory is
  not entered, so a negation inside it is never read. `.gitignore` files
  themselves are not selected unless a sidecar lists them.
- **Local caps and refusals.** Before any token is read, a selected file is
  refused with exit 3 `catalog_tree_refused` if it is unreadable, not valid
  UTF-8, contains NUL, or exceeds its cap: content 2,097,152 characters; a
  sidecar 1,048,576 characters; the suite manifest 1,048,576 characters;
  paths 1–1024 characters with no empty, `.` or `..` segment, backslash,
  leading/trailing slash or control/format character. A push may carry at most
  5000 files; the suite manifest may declare at most 100 suites, 5000 members
  per suite and 20,000 edges per suite. The serialized body must be at most
  16,777,216 bytes. A sidecar or suite manifest that is not valid YAML or
  lacks its `cases`/`suites` list, a sidecar naming a missing/outside file, or
  an over-cap tree is refused locally; every refusal
  names only the relative path (control characters escaped), never an absolute
  path, file body or token. `.gitignore` rules are not a confidentiality
  boundary; CI should also scope the checkout.
- **`--dry-run`.** Selects the same tree locally, needs no token, opens no
  connection, and exits 0. Human output is
  `dry_run files=<n> bytes=<b> suites=<s>`, then one `file <path> bytes=<n>`
  line per selected body file, then `suites_manifest evidgate.suites.yaml
bytes=<n>` when present and `suite <slug>` per declared suite. `bytes` is
  the UTF-8 byte total of the selected files plus the suite manifest. `--json`
  prints one object:
  `{"dry_run":true,"files":[{"path":…,"bytes":…}],"bytes":…,"suites":[…]}`
  with `"suites_manifest":{"path":"evidgate.suites.yaml","bytes":…}` when
  present. No file content is printed.
- **Report and exit.** A real push prints human counts
  (`registered=… renamed=… unchanged=… conflicts=… warnings=… missing=…
reactivated=… revisions=… suites=…`), where `unchanged` means the case
  identity is unchanged and `revisions` counts new content, so a changed test
  adds to both; one `warning`/`conflict <path>
result=<result> code=<code> message=<message>` line for each notable entry,
  and one `suite <slug> <result> revision_no=<n> suite_id=<id>
suite_revision_id=<id>` line plus `suite_warning <slug> <warning>` lines;
  server text is redacted, capped and control-escaped. `--json` prints the
  validated server report exactly once. A 200 report with `cases.conflicts > 0`
  prints the report first, then exits 3 with `catalog_conflict`; a warning
  still exits 0. An unusable 200 report is exit 3 `request_failed`; a response
  over 8 MiB is `response_too_large` (§5.1). Every failure exits 3, never 1 or
  2, with `evidgate: error <closed code>:` on stderr. Help (`--help`) names
  commit order and the `case:write` / `suite:write` scopes in the command
  summary.

## 18. Scripts pull and verify

`evidgate scripts pull --out <dir> [--script <uuid>]... [--force] [--json]`
`evidgate scripts verify --dir <dir> [--json]`

(13.5.1-T5.2) delivers the approved Playwright scripts of a project and checks a delivered
directory. User guide: [`docs/quickstart/local-runs.md`](../docs/quickstart/local-runs.md).

### 18.1 The list file

`evidgate-scripts.json` sits beside the scripts and is closed: unknown members are refused.

```json
{
  "version": 1,
  "scripts": [
    {
      "script_id": "22222222-2222-4222-8222-222222222222",
      "file": "22222222-2222-4222-8222-222222222222.spec.ts",
      "content_hash": "sha256:<64 lowercase hex>"
    }
  ]
}
```

`file` is always `<script_id>.spec.ts`, so an entry cannot name a path. Entries are sorted by
script id, one per script, at most 200; there is no timestamp, so the same set gives the same
bytes. A file that is larger than 64 KiB or does not have this shape is `script_list_invalid`.

### 18.2 `scripts pull`

- **Credential.** `EVIDGATE_API_TOKEN` (a project API token with `authoring:read`);
  `EVIDGATE_PROJECT` must be a UUID. Missing token: `missing_config`.
- **Reads.** Without `--script`, the script list filtered to `revision_state=approved`
  (`listGeneratedScripts`), skipping retired scripts; then `getGeneratedScriptRevision`
  (`GET /v1/projects/{p}/generated-scripts/{s}/revision`) per script. Every request is a GET.
  A server refusal keeps its `error.code` and names the script id.
- **Checks.** `--out` must be an existing directory and not a symlink (`write_failed`), and an
  existing list must parse, before any request. Each answer must carry a hash equal to the
  SHA-256 of its text, the script's own marker on the first line and no second marker
  (`script_download_invalid`). All downloads pass before anything is written.
- **Writes.** A file that already holds the approved text is left untouched. A file holding the
  previously listed text is replaced. Anything else at that name is `script_local_change` unless
  `--force`. Files are replaced atomically, the list last. No file is ever deleted.
- **List.** Without `--script` the list becomes exactly the approved set; dropped entries are
  printed and their files kept. With `--script` the named entries are merged into the list.
  More than 200 is `script_limit`.
- **Output.** `no_longer_approved file=<name>` per dropped entry, then
  `pulled=<n> written=<n> unchanged=<n> no_longer_approved=<k>`; `--json` prints
  `{"pulled":n,"written":n,"unchanged":n,"no_longer_approved":["<file>"]}`. No script text,
  hash, token or directory path is printed.

### 18.3 `scripts verify`

Local only: no token and no request (the configuration of §3 is still resolved). The list must
exist. Every listed file is compared with its hash, and every other script file directly in the
directory (not in its subdirectories) whose first 20 lines carry a marker is reported. A script that
is no longer approved keeps its file after `scripts pull`: delete or move it. Output is `verified=<n>` (`--json`
`{"verified":n}`). A failure exits 3 with the first problem's code and one `detail:` line per
problem:

| Code                  | Meaning                                         |
| --------------------- | ----------------------------------------------- |
| `script_changed`      | a listed file differs, or cannot be read        |
| `script_line_endings` | a listed file differs only by CRLF line endings |
| `script_missing`      | a listed file is absent                         |
| `script_unlisted`     | a file carries a marker and is not listed       |
| `script_unreadable`   | the directory or an unlisted file is unreadable |

The list only shows that a directory matches what was pulled. It is not signed: whoever can edit
the files can edit the list, and the server's check of the pinned hash (§9, §15) is the one that
counts.
