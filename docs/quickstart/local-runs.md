# Local test runs as evidence

`evidgate run` runs your Playwright tests on your machine and delivers the results to Evidgate:
it builds the manifest of exactly the tests you selected, creates the run, runs the tests, sends
the events and attachments and finalizes the run.

Tiếng Việt: [local-runs.vi.md](local-runs.vi.md). Full command contract:
[`contracts/cli.md`](../../contracts/cli.md).

## Before you start

- Node.js 22 or newer, and `@playwright/test` **1.63.0 or newer** installed next to your
  Playwright config.
- The CLI and `@evidgate/playwright-reporter`. Neither package is published to a registry yet:
  build an Evidgate checkout (`npm ci && npm run build`), then in your project link the reporter
  with `npm link <checkout>/packages/adapter-playwright`. A linked reporter records the
  Playwright version of the checkout, so keep both on the same version.
- Every selected test carries its own `evidgate.id`. In the catalog this is the case's
  **Stable identity**, not its **Case ID**:

  ```ts
  test('signs in', { annotation: { type: 'evidgate.id', description: '<stable identity uuid>' } }, async () => {});
  ```

- The suite revision id and the environment revision id of what you test.
- These variables:

  | Variable | Meaning |
  | --- | --- |
  | `EVIDGATE_API_URL` | Server base URL (or `--api-url`). |
  | `EVIDGATE_PROJECT` | Project id (or `--project`). |
  | `EVIDGATE_SPOOL_DIR` | Directory that keeps results until the server has them. Required. |
  | `EVIDGATE_INGEST_TOKEN` | The token the run is delivered with. |
  | `EVIDGATE_TARGET_ENV` | Target environment name of the manifest; `default` when unset. |
  | `EVIDGATE_ATTACHMENT_DIRS` | Extra directories attachments may be uploaded from. |

## Run

```bash
evidgate run --suite-revision 11111111-1111-4111-8111-111111111111 --environment-revision-id 22222222-2222-4222-8222-222222222222
```

```bash
evidgate run --suite-revision 11111111-1111-4111-8111-111111111111 --environment-revision-id 22222222-2222-4222-8222-222222222222 --grep "signs in" --playwright-project chromium --config e2e/playwright.config.ts --json
```

| Flag | Meaning |
| --- | --- |
| `--suite-revision <uuid>` | Suite revision the tests belong to. Required. |
| `--environment-revision-id <uuid>` | Environment revision under test. Required. |
| `--grep <regex>` | Passed to Playwright unchanged. |
| `--script <uuid>` | Run the spec files that carry this script id. Repeatable. |
| `--playwright-project <name>` | Playwright's `--project`. (`--project` is the Evidgate project.) |
| `--config <path>` | Playwright config file or its directory. Default: the current directory. |
| `--shard-max-duration <duration>` | Optional shard time limit: whole seconds 60–86400, or `<n>s`/`<n>m`/`<n>h` (`1m` to `24h`). Written to the manifest as `shard_plan.shard_max_duration`. |
| `--json` | Print one JSON object; your reporters' output moves to stderr. |

A spec file is selected by `--script` when one of its first 20 lines is the marker:

```ts
// evidgate.script: 33333333-3333-4333-8333-333333333333
```

One marker per file, and one file per script id. All `--script` ids must match a file.

### A subset run is not a regression verdict

The manifest declares only the tests you selected, so the server judges only those. A narrow run
can pass while tests you left out fail. The output says `selected=N/M`, and adds `(subset)` (JSON:
`"subset": true`) when `N` is below the suite's `M`. Do not use such a run to sign off a release.

### Output and exit code

```text
evidgate: run <id> tests=3 passed=2 failed=1 events=21 duplicates=0 artifacts=1 origin=local selected=3/3
```

`resumed` before `run` means an earlier invocation started it. JSON keys: `run_id`, `tests`,
`passed`, `failed`, `events`, `duplicates`, `artifacts`, `origin`, `resumed`, `selected`,
`planned`, `subset`.

- Exit `0`: the results were delivered — **also when tests failed**. The exit code is not a test
  result.
- Exit `4`: the run was canceled on the server while your tests ran; they were stopped and
  nothing was sent.
- Exit `5`: the shard ran past its `shard_max_duration` time limit; the tests were stopped and
  what was already recorded was sent, finalized with `stopped_by: shard_timeout`.
- Exit `3`: the command refused or could not deliver; stderr has `evidgate: error <code>: …`.

A local run sends no commit ref and no release. The run is created with `origin: local` and, for
approved scripts (below), with the id and hash of each one that ran. Both are your statement: the
server stores them and does not verify what ran on your machine.

## Approved scripts

Pull the project's approved Playwright scripts into a directory, with a project API token that
holds `authoring:read`:

```bash
EVIDGATE_API_TOKEN=... evidgate scripts pull --out e2e/approved
```

It writes `<script_id>.spec.ts` for each approved script and the list `evidgate-scripts.json`
(script id, file name, content hash). Nothing is written when any download fails its checks. A
file you changed is not overwritten without `--force`; no file is ever deleted, and scripts that
are no longer approved are dropped from the list and printed. `--script <uuid>` (repeatable) pulls
only those and keeps the other entries. One directory holds at most 200 scripts. `--out` must be
an existing directory, not a symlink.

Keep Git from converting line endings, or the hashes stop matching on Windows: put this line in
`.gitattributes` in that directory.

```text
*.spec.ts text eol=lf
```

Check the directory before you use it, for example in CI (no token and no network call; the URL
and project settings are still read):

```bash
evidgate scripts verify --dir e2e/approved
```

It passes, or names each file that is changed, has converted line endings, is missing, or carries
a script marker without being listed.

`evidgate run` judges each selected spec file against the list in the same directory:

- listed and equal: the run records its id and hash;
- listed and changed: refused with `script_changed` or `script_line_endings` before Playwright
  starts;
- not listed but carrying a marker line (a draft you are working on): it runs, is not recorded,
  and one line on stderr says so.

For a CI run you create yourself, `runs create` takes the same statement:

```bash
evidgate runs create --manifest-id <uuid> --manifest-hash sha256:<hex> --origin ci --scripts e2e/approved --idempotency-key "$CI_JOB_ID"
```

`--scripts` needs `--origin` and pins **every** script of the list, after the same checks as
`scripts verify`; pass it only when the job runs all of them. Give each CI job its own
`--idempotency-key`, or runs of the same manifest are one run.

## What the test process can see

Your tests run with a short list of variables: `PATH`, `HOME`, `USERPROFILE`, `LANG`, `LC_ALL`,
`TMPDIR`, `PLAYWRIGHT_BROWSERS_PATH`, `DISPLAY`, `WAYLAND_DISPLAY`, the Windows system variables,
and the `EVIDGATE_*` values the reporter needs. **No Evidgate token is in it**, and none of your
other variables either; no token is sent to the tests over IPC. This is not a sandbox: the tests run
under your account and can read your files, including the token cache, and the environment of the
`evidgate run` process, so run only tests you trust. Set what your tests need in the Playwright
config (`webServer.env`, or `process.env` assignments there).

Your own reporters, `testDir`, `webServer` and relative paths work as with `npx playwright test`.
Sharded configs and custom reporter `producer_id`/`run_id` options are not supported.

## Screenshots, videos and traces

Capture follows **your Playwright config**, not the run's capture settings. Kinds the run disables
are still recorded on your disk but are not uploaded; the command prints which. Nothing is
redacted from your source or from captured files. To record nothing, switch capture off:

```ts
export default defineConfig({ use: { screenshot: 'off', video: 'off', trace: 'off' } });
```

## Interrupted runs

Results are written to the spool before they are sent. After Ctrl-C, a crash, a lost network or a
server error, **run the same command again**: it reaches the same run, sends what was recorded and
does not run the tests twice. If nothing was recorded yet, the tests run for that run.

- With recorded results waiting, a different selection (other flags) is refused with
  `run_mismatch`. With nothing recorded, it starts a new run and the server's deadline closes the
  old one.
- If global setup or the web server fails, nothing is recorded: fix it and run the same command
  again.
 - To abandon an unfinished run, delete the `pointer.json` named in the error. The server closes the
   abandoned run when its deadline passes.
 - One `evidgate run` at a time per server and project.

## Cancel and shard time limit

While `evidgate run` executes your tests, it polls `GET /v1/runs/{id}/decision` about every 10 s.
A literal `run_state: canceled` stops the Playwright process (SIGINT, then SIGKILL after 30 s),
closes the upload broker, sends nothing more, deletes the pointer and exits `4`. A failed poll,
`5xx`, `429` or a lost network never stops the run; a `401`/`403` stops polling after one stderr
line.

With `--shard-max-duration` (or `shard_max_duration` in a manifest for `runs exec` below), the
same guard stops the process after the limit, writes `<spool_dir>/<run_id>/shard-1/stopped-by`
(`shard_timeout`, mode 0600), sends the recorded results, finalizes with `stopped_by:
shard_timeout`, and exits `5`. The watchdog runs independently of the poll, so an unreachable
server cannot disable the limit. Without a time limit only the cancel poll runs.

### Running a shard yourself in CI (`runs exec`)

When your CI runs its own sharded command instead of `evidgate run`, wrap it with `runs exec`.
Use the exact manifest file you gave `manifests upload` and created the run with — the CLI reads
that file for the shard list and limit but cannot prove it matches the uploaded manifest or the
run's server-side statement; keeping both from one build is your job.

```bash
evidgate runs exec --run "$run_id" --shard 1 --manifest evidgate-manifest.json -- npx playwright test --shard=1/4
```

The child inherits your environment as it is, including any Evidgate token set there
(`EVIDGATE_INGEST_TOKEN`; the reporter needs it), plus `EVIDGATE_RUN_ID`, and there is no shell.
The CLI adds no token and never prints the command line, its arguments or environment values.
Without a manifest (or
one without `shard_max_duration`) exactly one stderr line says no time limit applies. Exit codes
are the child's own, or `128 + signal`; `4` when canceled and `5` on timeout, after writing
`<spool_dir>/<run_id>/shard-<n>/stopped-by`. `runs exec` does not send or finalize: run
`events send` and then `runs finalize` afterwards; finalize reads the marker, or an explicit
`--stopped-by shard_timeout` supplies it:

```bash
evidgate runs finalize --run "$run_id" --producer shard-1 --shard 1 --manifest-hash "$manifest_hash" --stopped-by shard_timeout
```

## Refusal codes

| Code | Meaning | What to do |
| --- | --- | --- |
| `usage` | Unknown, repeated or malformed flag. | Check the flags above. |
| `missing_config` | A required variable or token is not set. | Set what the message names. |
| `invalid_config` | A value is invalid, the Playwright config cannot be listed, sets `shard`, or the reporter records under another producer id. | Fix what the message names. |
| `shard_max_duration_invalid` | `--shard-max-duration` (or the manifest's `shard_max_duration`) is not whole seconds from 60 to 86400. | Pass e.g. `30m` or `2h`. |
| `dev_token_refused` | A development token was used outside development. | Use `EVIDGATE_INGEST_TOKEN`. |
| `exchange_failed` | The token could not be exchanged. | Check the token and the project. |
| `token_cache_error` | The token cache could not be used. | Check the cache directory permissions. |
| `transport` | The server could not be reached. | Check the URL and network, then retry. |
| `transport_failed` | Sending events failed after retries. | Run the same command again. |
| `deadline_exceeded` | Sending took longer than `EVIDGATE_SEND_DEADLINE`. | Run again, or raise the limit. |
| `send_stopped` | Sending was stopped. | Run the same command again. |
| `request_failed` | The server refused a request without its own code. | Read the message and request id. |
| `request_too_large` | A request is above the size limit. | Select fewer tests. |
| `response_read_failed` | An answer could not be read. | Run the same command again. |
| `response_too_large` | An answer is above the size limit. | Check the URL points at Evidgate. |
| `ack_mismatch` | The server's acknowledgement does not match what was sent. | Run again; report it if it repeats. |
| `invalid_ack` | The server's acknowledgement is malformed. | Run again; report it if it repeats. |
| `config_missing` | No Playwright config found. | Run next to the config or pass `--config`. |
| `playwright_missing` | Playwright or the reporter is missing, or Playwright is older than 1.63.0. | Install or upgrade. |
| `script_not_selected` | No test matches, a script id matches no file, or markers are ambiguous. | Fix `--grep`, `--script` or the marker. |
| `script_changed` | A listed script differs from its approved text. | Restore the file, or pull again with `--force`. |
| `script_line_endings` | A listed script differs only by CRLF line endings. | Add the `.gitattributes` line above and check the file out again. |
| `script_missing` | A listed script file is not there. | Pull again. |
| `script_unlisted` | A file carries a script marker and is not in the list (`scripts verify`, `--scripts`). | Move a draft elsewhere or pull the approved script. Delete the file of a script that is no longer approved. |
| `script_unreadable` | The script directory, or a script file not in the list, cannot be read. | Check the permissions of the directory and its files. |
| `script_list_invalid` | `evidgate-scripts.json` is missing or damaged. | Delete it and pull again. |
| `script_limit` | More than 200 scripts. | Use `--script`, or narrow the selection. |
| `script_download_invalid` | A downloaded script failed its checks; nothing was written. | Pull again; report it if it repeats. |
| `script_local_change` | `scripts pull` would overwrite a file you changed. | Move it aside, or use `--force`. |
| `manifest_invalid_local` | The selected tests cannot form a manifest, for example a test without `evidgate.id`. | Fix what the message names. |
| `manifest_plan_invalid` | The suite's execution plan is unusable. | Check the suite revision. |
| `manifest_invalid` | The server refused the manifest. | Read the message. |
| `manifest_too_large` | The manifest is above the size limit. | Select fewer tests. |
| `run_not_created` | The server's answer to the run creation was unusable. | Run again; report it if it repeats. |
| `run_mismatch` | The unfinished run has results of another selection, or the server answered with another or closed run. | Run with the same flags, or delete the pointer named in the message. |
| `interrupted` | You stopped the run, or the test process was killed. | Run the same command again. |
| `spool_missing` | No test result was recorded, for example global setup or the web server failed. | Fix the Playwright error above and run again. |
| `spool_corrupt` | A spool file is damaged. | Delete the spool of that run, then run again. |
| `spool_locked` | Another command is using the spool. | Wait for it to finish. |
| `spool_unsafe_path` | The spool directory is not safe to write. | Use a directory only you can write. |
| `spool_cap_exceeded` | The spool is full. | Raise `EVIDGATE_SPOOL_MAX_BYTES` or clean it. |
| `invalid_spool_id` | A run or producer id in the spool is malformed. | Delete the spool of that run. |
| `invalid_spool_input` | A value could not be written to the spool. | Report it. |
| `invalid_spool_line` | A spooled line is malformed. | Delete the spool of that run. |
| `invalid_spool_max_bytes` | `EVIDGATE_SPOOL_MAX_BYTES` is not a number of bytes. | Fix the variable. |
| `envelope_invalid` | A recorded event does not match the event schema. | Check reporter and CLI versions. |
| `event_too_large` | One event is above the size limit. | Shorten the test output. |
| `write_failed` | A local file could not be written. | Check disk space and permissions. |
| `unsent_events` | Events are still unsent, so the run is not finalized. | Run the same command again. |
| `run_closed` | The server already closed the run. The pointer is removed. | Run again to start a new run. |
| `unknown_execution_key` | An event names a test the manifest does not declare. The spool is kept. | Check `EVIDGATE_TARGET_ENV` and the reporter options. |
| `internal_error` | An unexpected error in the CLI. | Report it with `--verbose` output. |

Any other code is the server's own, printed unchanged.

### Attachment warnings

These do not change the exit code; the run is delivered without that attachment.

| Code | Meaning |
| --- | --- |
| `capture_disabled` | The run disables this kind. |
| `attachment_limit` | Too many attachments in one run. |
| `upload_path_refused` | The file is outside the allowed directories. |
| `upload_too_large` | The file is above the size limit. |
| `upload_checksum_mismatch` | The file changed while it was uploaded. |
| `upload_put_failed` | The upload to storage failed. |
| `upload_failed` | The upload failed. |
| `upload_aborted` | The run stopped before the upload finished. |
| `upload_refused` | The request named another run or producer. |
| `artifact_rejected` | The server rejected the file. |
| `attachment_upload_failed` | An attachment was not delivered; the message names the reason. |
