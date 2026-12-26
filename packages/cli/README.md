# @evidgate/cli

The `evidgate` command-line client (04.2.1–04.2.4). It exchanges a project ingest
token for a short-lived producer token, uploads a run manifest and renders a
CI recipe. The process-level contract — exit codes, configuration, token
sources, error codes and output rules — is
[`contracts/cli.md`](../../contracts/cli.md).

## Install

The package is not published yet (04.9.2-T1); until then run it from the
workspace build. Once published, pin the exact version:

```sh
npx --yes --package @evidgate/cli@<version> -- evidgate --help
```

## Contract schemas

The spool commands validate every envelope against the same JSON Schemas the
server uses, and the package cannot read `contracts/` at runtime: the texts are
embedded into `src/contracts.generated.ts` by `scripts/embed-contracts.mjs`
(`npm run embed:contracts -w @evidgate/cli`, also part of
`npm run build -w @evidgate/cli`, but not the root `npm run build`).
The committed module is generated and guarded by the parity test
`src/packagedSchemas.test.ts`. After editing `contracts/schemas` (or another
embedded contract directory), run `npm run build -w @evidgate/cli` to
regenerate it rather than editing the module.

## Configuration

- `EVIDGATE_API_URL` — the API root **without** `/v1` (the client appends it).
- `EVIDGATE_PROJECT` — the project slug the command acts on.
- `EVIDGATE_SPOOL_DIR` — the spool root `events send`, `runs finalize` and
  `artifacts upload` read (required by the two spool commands only; optional for
  the upload, which then has no resume state).
- `EVIDGATE_UPLOAD_DEADLINE` — one deadline for a whole `artifacts upload`, as
  seconds or with an `s`/`m`/`h` suffix; default 30 minutes, ceiling 24 hours.
- `EVIDGATE_API_TOKEN` — an `evg_` project API token, read from the environment
  only and used only by `generate` as a bearer; it is never exchanged and never
  accepted from a flag.

Both of the first two have `--api-url` / `--project` flag equivalents; an
explicit flag wins over the environment (`contracts/cli.md` §3).

## Artifacts upload

```sh
evidgate artifacts upload --run <run_id> --file test-results/trace.zip \
  --kind trace --execution-key <64-hex> [--producer shard-1] [--attempt 1]
```

One file per invocation. `--execution-key` is **required**: the 64-hex digest of
the planned execution the artifact belongs to (the manifest decides it, the CLI
cannot derive it). The file's real path must sit under `test-results/`,
`playwright-report/` or a `--dir` root — a root that is itself a symlink is
refused — and a kind's static cap is checked before the token exchange. The CLI
hashes the file, PUTs it to the presigned URL with exactly the signed headers,
then calls `complete` and verifies the byte count the server reports.

A rejected `complete` is terminal for that artifact row: a re-run replays
`complete` and is rejected again, so fix the cause and re-run with a changed file
(a new digest mints a new row) or delete
`<spool_dir>/<run_id>/<producer_id>/uploads/<identity>-<artifact_id>.json` to start over.
Nothing is retried on a deterministic 4xx; a 5xx, `408`, `429` or transport
failure is retried inside `EVIDGATE_UPLOAD_DEADLINE`, and an expired presigned URL
re-mints at most three times in total per invocation (each dead URL costs one
mint).

## Shard stop and `runs exec`

`evidgate run --shard-max-duration <duration>` and `evidgate manifests build
--shard-max-duration <duration>` accept whole seconds from 60 to 86400 (`<n>`,
`<n>s`, `<n>m`, `<n>h`) and emit `shard_plan.shard_max_duration`. While a shard
runs, the CLI polls the run's decision about every 10 s: a literal
`run_state: canceled` stops the child and exits **4** (sending nothing), and the
time limit writes `<spool_dir>/<run_id>/<producer>/stopped-by` (`shard_timeout`, 0600) before it stops the shard, sends the recorded results and exits **5** (a
failed marker write warns and still stops). With that marker on disk the reporter
omits a Playwright `interrupted` attempt's `test.finished`, so a stopped attempt
stays missing instead of becoming a failure. A failed poll, `5xx`, `429` or a lost
network never stops the run; a `401`/`403` stops polling with one stderr line.
Stopping sends SIGINT to the process group, then SIGKILL after 30 s; a further
user signal while only the stopped group's grace remains SIGKILLs it at once.

In CI that runs its own sharded command, wrap it:

```sh
evidgate runs exec --run <run_id> --shard <n> [--manifest <file>] -- <command> [args...]
```

`-- <command>` is required and never goes through a shell; the child inherits your
environment as it is, including any Evidgate token set there (`EVIDGATE_INGEST_TOKEN`);
the reporter needs it. The CLI adds no token and never prints the command line,
arguments or environment values. `--manifest` must be the
exact manifest file the run was created with (the CLI reads it for the shard and
the limit; it cannot prove it matches the uploaded manifest). Without a limit
one stderr line says so. The exit code is the child's, `128 + signal`, or 4/5 on
a stop; a time limit writes the marker before its SIGINT. `runs exec` sends and
finalizes nothing: use `events send` and `runs finalize`; finalize reads the
`stopped-by` marker, or pass `--stopped-by shard_timeout`.

## Quickstart

`evidgate quickstart` renders a CI recipe for the project:

```sh
evidgate quickstart                    # GitHub Actions workflow to stdout
evidgate quickstart --format generic   # POSIX sh script to stdout
evidgate quickstart --write .github/workflows/evidgate.yml
```

`--format` is `github` (default) or `generic`; any other value exits 3.
`--write <path>` writes the template inside the current working directory
(creating parent directories, never overwriting an existing file) and prints
`wrote <path>`.

The rendered examples are committed and kept equal to the renderer by a test:

- [GitHub Actions workflow](../../docs/quickstart/github-actions.yml)
- [generic shell script](../../docs/quickstart/generic.sh)

For pytest (or any suite reporting through a JUnit XML file) follow
[pytest and JUnit XML](../../docs/quickstart/pytest-junit.md)
([Tiếng Việt](../../docs/quickstart/pytest-junit.vi.md)).

The GitHub template reads `EVIDGATE_INGEST_TOKEN` from the `evidgate-upload`
environment secret of the same name; that environment contains no other secrets.
`EVIDGATE_API_URL` and `EVIDGATE_EXECUTION` (the planned execution's 64-hex digest,
passed to `--execution-key`) are repository **variables**, not secrets. The
workflow grants nothing at the top level: the credential-free `test` job runs on
`pull_request`/`push`, and the `upload` job grants only `contents: read` and runs
on `workflow_dispatch` or a push to the default branch. `auth login` exchanges
the ingest token at `POST /v1/ci/token` for a producer token that goes only to the
0600 cache and is never printed. The generic template names only
`EVIDGATE_INGEST_TOKEN`, injected through the CI's masked secret store.
`runs create` records the commit and the digest of the build under test: replace
the GitHub template's build step with yours, and set `APP_DIGEST` for the generic
script, which refuses to run without it.

Current state: the pinned `@evidgate/cli@<version>` is not installable until
04.9.2-T1 publishes the package; every step in the templates is a real command —
`runs create` (04.2.2-T2), `events send` and `runs finalize` (04.2.3-T1/T2) and
`artifacts upload` (04.2.4-T1). The GitHub template keeps the manifest ids and the
run id as step outputs and passes them through step env; the generic one captures
the `--json` output in shell variables. `artifacts upload` sends one file per
invocation from `test-results/` or `playwright-report/` (or a `--dir` root) and
verifies the size and checksum the server reports at `complete`.

## Gate

`evidgate gate` reads one run's decision and turns it into the exit code a CI step
branches on:

```sh
evidgate gate --run <run_id>                 # one poll
evidgate gate --run <run_id> --wait 5m       # poll until the run decides
evidgate gate --run <run_id> --json          # one JSON object line on stdout
```

Only a literal `PASS` exits 0:

- `PASS` → 0;
- `FAIL` → 1;
- `INCONCLUSIVE` → 2;
- `status: pending` with `decision: null` → 2, both without `--wait` and when
  the wait runs out.

Everything else exits 3 with `evidgate: error <code>`: a transport failure, a
decision body that breaks or is aborted after its headers, a `401` that a
freshly minted token does not fix (one refresh per token, cleared only by an
accepted answer), a `403` or `404`, a `5xx`/`429` that still fails after the
bounded retries, a refused redirect, a decision body larger than 256 KiB, a
body that is not JSON, a body that is not an object, a body without a `status`
member, a `status` outside `pending`/`evaluated`, a body without a `decision`
member, any `decision` outside `PASS`/`FAIL`/`INCONCLUSIVE` (`"pass"`, `""`, a
number), `status: pending` carrying a decision, `status: evaluated` with
`decision: null`, a `missing` or `reasons` member that is neither `null` nor
a list of strings, a `missing` entry outside the closed nine codes of 00 §8.5
(`shard_timeout` is now one of them),
`status: pending` with any evaluation member other than `url` filled (a falsey
non-null value such as `missing: []`, `0`, `false` or `""` counts), and
`status: evaluated` with a `mode` other than `live`. A body whose `status` and
`decision` disagree is refused before the verdict is read, so a pending body can
never exit 0.

`--wait` takes the same grammar as `EVIDGATE_SEND_DEADLINE`: bare seconds or an
`s`/`m`/`h` suffix, greater than zero and at most 24 hours; anything else exits 3
before any request. It polls with an exponential backoff and full jitter (1 s
floor, 10 s cap) and honours `Retry-After` on `429`/`503` up to the same 60 s
ceiling the rest of the client uses, so a server-named wait can be longer than
the backoff cap. Neither ever sleeps past the deadline, and the last poll starts
on it, so a decision that lands in the final moment still counts. Without
`--wait` the command makes one poll; the poll's own request may be replayed (up
to 3 attempts) for a retryable answer.

A server that answers only after the deadline cannot decide the run: no request is
granted more time than the wait has left, its abort is a transport failure, and the
command exits 3 — never 0. A token refresh keeps the same deadline, so a slow
refresh cannot buy the replay a fresh window. The last poll is the exception: it
starts on the deadline with the 1 ms minimum budget, so a decision that is already
waiting there still counts. When that last request is instead cut off before it
answers, the abort is not a verdict and a run that answered pending earlier exits 2.
Which timer ended the request decides that, not a clock reading: it stays
exit 2 when an earlier attempt in the same poll was retried after a `5xx`/`429`,
while a `401` refresh that outlives the wait is exit 3 `request_failed`.
Every other way a wait can end after a pending answer exits 3, never 2: a final
poll the server answers `5xx`/`429` past the bounded retries, a decision body that
breaks or is aborted after its headers, and a token refresh that outlives the wait.

Human mode prints `gate: <DECISION> (run <run_id>)` and one `  - <reason>` line per
reason; a pending or timed-out run explains itself on stderr as
`evidgate: gate: run <run_id> …`. Server text is
redacted, control characters are escaped, each reason line is capped at 200
characters, and at most 50 reasons are printed (the rest collapse into one
`… (k more)` line), so one response cannot flood a CI log. A `reasons: null`
body prints the verdict line and no reason line.

`--json` prints exactly one object line on stdout: the five keys the gate has
always printed, in that order, then the members the widened `Decision` body adds,
as the server sent them (redacted, and control or line-separator characters
escaped, like every other printed value):

```json
{
  "decision": "PASS",
  "completeness": "complete",
  "evaluation_id": "0192f0e2-3f4a-7c8d-9e0f-1a2b3c4d5e6f",
  "mode": "live",
  "url": "https://evidgate.example/projects/p1/runs/r1",
  "status": "evaluated",
  "evidence_revision": 4,
  "outcome": "all_passed",
  "missing": null,
  "reasons": ["all suites passed"],
  "policy_hash": "sha256:…",
  "manifest_hash": "sha256:…",
  "evaluator_version": "1.2.3"
}
```

`missing` is `null` (never `[]`) and every evaluation-derived member is `null`
while `status` is `pending`; `status` is always one of `pending`/`evaluated`.
`evidence_revision` prints only when the server sends an integer, so a fractional
or numeric-string value prints `null` and is never rounded. Nothing is derived
from the API URL and no value is guessed. The run id must be a UUID; any other
value exits 3 before a token exchange.

## Generate

`evidgate generate` turns an approved manual test case into one Playwright spec
against one approved environment, from the caller's machine:

```sh
evidgate generate --case <manual_test_case_id> --env <environment_key> \
  --out ./generated [--seed ./seed.ts] [--json]
```

It sends `EVIDGATE_API_TOKEN` as a bearer, resolves the case, environment base
URL, allowed origins, revision hash and exploration caps on the server before
any browser starts, resolves `@playwright/test` from the current directory,
explores the environment headlessly with an origin allowlist, binds each step
and writes `<script_id>.spec.ts` under the real `--out` directory. The spec is
then registered as a `draft` with an `Idempotency-Key` derived from the script
identity; when registration fails the file stays on disk, the command exits 3
with the server's error code, and nothing is retried.

A step that cannot be bound still generates: the emitted script throws
`evidgate: step N is unbound (<reason>)` at that step, so the spec is red and
later steps do not run; the command still exits 0 and `--json` reports `bound`,
`unbound` and `not_applicable`. No page evidence is captured or uploaded, and
no step text, locator value, URL path or token is printed. `--json` prints one
object with `script_id`, `state`, `content_hash`, `file`, `bound`, `unbound`
and `not_applicable` only.

Local refusals use `seed_unreadable`, `playwright_unavailable`,
`origin_not_allowed`, `exploration_failed` and `locator_policy_violation`
(exit 3); server refusals exit 3 with the server's error code and any `detail:`
lines. The
[`generate` guide](../../docs/security/generate-playwright-script.md) lists the
destructive-word rule, what the origin guard cannot prove and the rule grammar
behind binding. The full CLI contract is
[`contracts/cli.md`](../../contracts/cli.md) §16.
