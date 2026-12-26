# Load stack: measuring the event ingest path on a Linux host

Scripts that bring up PostgreSQL 18, SeaweedFS, the published Api and the published Worker on one
Linux machine, seed synthetic tenants, record what the machine and the database do during a burst,
and check afterwards that every accepted event is stored once and every result is counted.
Everything here is a measurement aid: it changes no production code and no durability setting
(no `fsync`, `synchronous_commit`, WAL or memory knob is touched), and it lowers no limit.

Nothing in this directory has been run yet. Section "Not verified until it runs on the host"
lists what the first run has to confirm.

## What the stack is

| Part                        | How it starts                                                                                                                                                                                                                                 | Differs from the production images                                                                                                                                                                                                                                                  |
| --------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| PostgreSQL 18.6 + SeaweedFS | `infra/compose.dev.yml` plus `compose.pgss.yml` (container names `evidgate-dev-postgres`, `evidgate-dev-seaweedfs`)                                                                                                                           | postgres preloads `pg_stat_statements` with `compute_query_id=on` and `pg_stat_statements.track=all`: the only change. Defaults otherwise: `max_connections=100`, `shared_buffers=128MB`, no container memory limit                                                                 |
| Roles, migrations           | `scripts/dev/db-init.sh`, seed skipped                                                                                                                                                                                                        | none                                                                                                                                                                                                                                                                                |
| Api, Worker                 | `dotnet <dll>` from `dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishReadyToRun=true`, restore `--locked-mode` (the recipe of `infra/docker/Dockerfile.{api,worker}`); the parse child is published beside the Worker | `ASPNETCORE_ENVIRONMENT=Development` (from `.env.dev`; outside Development the Api refuses to start without a trusted-proxy stance, `src/Evidgate.Api/Forwarding/TrustedProxyOptionsValidator.cs:35`). Whatever else Development changes is not measured. No container memory limit |
| Web app                     | not started                                                                                                                                                                                                                                   |                                                                                                                                                                                                                                                                                     |

GC: both hosts are Server GC, concurrent, because `Directory.Build.props:26` sets
`ServerGarbageCollection=true` and neither Dockerfile sets a `DOTNET_gc*` variable
(`infra/docker/Dockerfile.api`, `Dockerfile.worker`). `up.sh` sets none either. Only
`infra/review/compose.review.yml:44` (`DOTNET_gcServer: '0'`) and `:395` (`DOTNET_GCHeapHardLimit`)
do, and those are review-stack settings that are not copied. `config.sh` prints the effective mode
from the published `runtimeconfig.json`, the process environment and the process's real GC threads.

## Files

| File                          | Purpose                                                                                                                                                                                  |
| ----------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `up.sh`, `down.sh`            | start and stop; `up.sh --reset` gives a clean database, `--observability` adds the trace store                                                                                           |
| `config.sh`                   | effective configuration (host, GC mode, PostgreSQL settings, Npgsql connection strings with passwords redacted, container limits, overrides); `up.sh` saves it as `effective-config.txt` |
| `measure.sh`, `window.sh`     | one measured burst with everything recorded around it; the whole session the report quotes (stack, seed, 3 bursts, one burst per tenant alone, refusals, carried reads, traced burst)    |
| `seed.sh`, `seed-limits.sql`  | synthetic tenants, tokens (mode 0600 file), `fixture.json`, quota counters                                                                                                               |
| `sample.sh`, `sampler.mjs`    | one-second sampler: `samples.csv` and `samples.jsonl`                                                                                                                                    |
| `stats.sh`, `stats-dump.sql`  | reset and dump of `pg_stat_statements` and database, WAL, I/O, checkpointer counters                                                                                                     |
| `spans-report.mjs`            | insert versus advisory-lock-wait split from Npgsql spans (traced run only)                                                                                                               |
| `verify.sh`                   | drain wait and per-run accounting; exit 1 on a lost or doubled event                                                                                                                     |
| `row-size.sh`, `row-size.sql` | bytes per event and per result, per table and per index                                                                                                                                  |
| `node26.sh`                   | Node 26 for the generator and CLI builds and runs, without changing the host's Node                                                                                                      |
| `common.sh`                   | shared by the above, sourced (reuses `scripts/dev/lib.sh`)                                                                                                                               |

Run directory: `LOAD_RUN_DIR`, default `<checkout>/.local/load` (published binaries in `app/`,
`pids/`, `logs/`, `fixture.json`, `tokens.env`, `effective-config.txt`). Put results in
`$LOAD_RUN_DIR/results/<run>/`.

## Command sequence

Preconditions on the host (the LAN machine is shared and busy): check that no other
stack or lane holds it (`.holders` and `docker ps`), that ports 5432, 8333, 8080, 8081 and 8082 are
free, and that a Node, the .NET 10 SDK, `docker`, `jq` and `curl` are installed. `up.sh` refuses
to touch containers named `evidgate-dev-*` that another stack created, and refuses on a held port.

The repository requires Node 26 (`.npmrc` sets `engine-strict`, `engines` is `>=26 <27`) and the
host's installed Node is 24, so the generator and the CLI it reuses are installed, built and run
through `node26.sh`. It uses an unpacked Node 26 (`LOAD_NODE_DIR`, default
`~/.local/node-26.13.0`, which exists on the LAN host) and otherwise the pinned `node:26` image
of `infra/docker/Dockerfile.api` on the host network. Nothing is installed or changed on the host.
The harness's own `.mjs` scripts run on the host's Node.

```bash
# 0. Copy the worktree (from the Mac). No .git needed; node_modules and bin/obj are rebuilt there.
rsync -a --delete --exclude .git --exclude node_modules --exclude bin --exclude obj --exclude .local \
  --exclude dist --exclude "*.tsbuildinfo" ./ taocon@192.168.100.32:~/evidgate-load/

# 1. On the host: generator build (once per copy).
cd ~/evidgate-load
scripts/load/stack/node26.sh npm ci
scripts/load/stack/node26.sh npm run build -w @evidgate/load-generator   # also builds packages/cli, sdk, variant

# 2. Stack and tenants (fresh database). The generator speaks plain http to loopback hosts only,
#    so it runs on the same machine as the Api.
export LOAD_RUN_DIR="$PWD/.local/load" LOAD_SOURCE_REV=<sha of the copied commit>
scripts/load/stack/up.sh --reset                           # prints the effective configuration path
scripts/load/stack/seed.sh                                 # 2 burst tenants (4 and 1 producers) + 1 quota tenant
set -a; . "$LOAD_RUN_DIR/tokens.env"; set +a               # EVIDGATE_LOAD_TOKEN_<k>, never echoed

# 3. One measurement.
R="$LOAD_RUN_DIR/results/run1"; mkdir -p "$R"
scripts/load/stack/row-size.sh snapshot "$R/size-before.csv"
scripts/load/stack/stats.sh reset
scripts/load/stack/sample.sh start "$R/sampler"
scripts/load/stack/node26.sh node scripts/load/dist/main.js burst --host 127.0.0.1:8080 --synthetic-tenant \
  --fixture "$LOAD_RUN_DIR/fixture.json" --events 50000 --window 60s --output "$R/result.json"
scripts/load/stack/verify.sh "$R/result.json"              # waits for the drain; exit 0/1/2
scripts/load/stack/sample.sh stop
scripts/load/stack/stats.sh dump "$R/stats"
scripts/load/stack/row-size.sh snapshot "$R/size-after.csv"
scripts/load/stack/row-size.sh report "$R/size-before.csv" "$R/size-after.csv" >"$R/row-size.csv"

# 4. The 429 refusal case (quota tenant), after the burst has been verified.
scripts/load/stack/node26.sh node scripts/load/dist/main.js refusals --host 127.0.0.1:8080 --synthetic-tenant \
  --fixture "$LOAD_RUN_DIR/fixture.json" --output "$R/refusals.json"

# 5. Span split, from a separate traced run (see below), then tear down.
scripts/load/stack/down.sh --volumes                       # --volumes deletes the data; omit to keep it
```

A second burst on the same database needs `up.sh --reset` and `seed.sh` again: the event,
result and size figures accumulate, and the quota counters have been consumed.
`seed.sh` is the slow step (three Debug builds of the Migrator, one per tenant). Re-running it
keeps tenants already in the fixture; a tenant that has a token in the database but not in
`tokens.env` needs `up.sh --reset` (the secret is shown once).

Knobs: `LOAD_EXTRA_ENV="KEY=VALUE ..."` (deployment-style Api/Worker settings, printed in
`effective-config.txt`), `LOAD_PUBLISH=plain` (publish without ReadyToRun if the runtime pack cannot
be restored on the host; this loses image parity), `seed.sh --burst-producers 4,1` and `--quota-limit`.
`EVIDGATE_UP_READY_TIMEOUT_SECONDS` (300) bounds the wait for readiness.

## Fixture and tenants

`fixture.json` follows the generator contract. Burst tenant 1 has several producers, so its runs'
rows are contended by its own producers; tenant 2 has one, so it is free. The quota tenant has a
results counter with `used = quota_limit` (default 1000), so its next batch is refused with
429 `quota_exceeded` (`UsageQuotaGateSql.cs:72`: `used + quantity > limit`). Burst tenants carry
org and project counters with a limit of 100,000,000 so the quota gate runs its real
`for update` row-lock path; a scope with no counter row would skip it. Counters are written as the
superuser (`seed-limits.sql`): the application role cannot lower a limit by design. The assigned-plan
route needs a support grant and is not used.

Each tenant is seeded by the Migrator's own `seed-dev --with-token` with the seed sources patched
in the host copy only (the id group and slugs), then restored byte for byte by a trap; no
production file changes in the repository. The seed also activates the sample policy
(`required_suites: ["dev-seed-smoke"]`, advisory mode). A policy is required: without an active one a
run pins no policy revision, its evaluation fails, and the task retries until it dead-letters.

## What a burst of 50,000 events can run into (server limits, defaults, none disabled)

| Limit                                      | Value                                               | Where                                                                                                         | Effect on 50,000 events / 60 s                                                                                                              |
| ------------------------------------------ | --------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------- |
| Events per batch                           | 500                                                 | `Modules/Evidgate.Modules.Ingestion/Domain/Events/EventBatchParser.cs:33`                                     | 100 batches is the minimum                                                                                                                  |
| Batch body                                 | 1 MiB                                               | `.../Endpoints/IngestionEndpoints.cs:48`                                                                      | refuses 413 if events are large                                                                                                             |
| Ingest POSTs per token per window          | 120 / 60 s                                          | `.../Application/IngestionRateLimits.cs:22` (env `EVIDGATE__INGESTION__RATELIMIT__PERMITLIMIT`, window `:37`) | 429 `rate_limited` before the body is read (`IngestionEndpoints.cs:228`); a token is the `jti` of one exchange (`TryRatePartition`, `:369`) |
| Ingest POSTs per project per window        | 480 / 60 s                                          | `IngestionRateLimits.cs:30`                                                                                   | at batch size 500, 100 POSTs fit; batch size 100 would send 500 and be refused. Per process, fixed window                                   |
| Distinct partitions                        | 10,000                                              | `IngestionRateLimits.cs:45`                                                                                   | not reached                                                                                                                                 |
| Token exchange                             | 30 / 60 s per IP and token prefix                   | `Modules/Evidgate.Modules.Identity/Options/RateLimitOptions.cs:56`                                            | one exchange per producer; 4 + 1 producers fit                                                                                              |
| Exchanged token lifetime                   | 60 min                                              | `.../Options/CiAuthOptions.cs:34`                                                                             | a run longer than an hour re-exchanges                                                                                                      |
| Ingress reads (the verify and status GETs) | 6000 / 60 s per org                                 | `src/Evidgate.Api/Ingress/IngressOptions.cs:33`                                                               | not reached; event POSTs are not charged here                                                                                               |
| Slow client floor                          | 240 B/s, keep-alive 130 s                           | `IngressOptions.cs:27`, `:24`                                                                                 | not reached on loopback                                                                                                                     |
| Manifest                                   | 32 MiB, 150,000 executions                          | `Modules/Evidgate.Modules.Ingestion.Contracts/IngestionLimits.cs:21`, `:24`                                   | manifests per run stay below this                                                                                                           |
| Results quota                              | per org / project counter, plan ceiling             | `Modules/Evidgate.Modules.Usage/Infrastructure/Persistence/UsageQuotaGateSql.cs:72`                           | burst tenants: 100,000,000; quota tenant: used up                                                                                           |
| Audit lock wait                            | `lock_timeout` 2 s                                  | `src/BuildingBlocks/Persistence/Audit/AuditTrail.cs:263`                                                      | an audited command that waits longer than 2 s fails; an ordinary event batch does not take this lock (see below)                            |
| Task queue                                 | poll 1 s, batch 50, 1 per queue, dispatch batch 200 | `src/BuildingBlocks/Persistence/Tasks/TasksOptions.cs:18`, `:22`, `:63`, `:71`                                | the drain time after the burst is bounded by these                                                                                          |
| Parse concurrency                          | one parse slot per Worker                           | `.../TasksOptions.cs:63` (`DefaultQueueConcurrency`)                                                          | only report parsing, not the event path                                                                                                     |

`LOAD_EXTRA_ENV` can set deployment-style values such as the two rate limits above; any such value
has to be named in the report that quotes the figure.

Npgsql pool: no connection string sets a pool size, timeout or multiplexing key
(`.env.dev.template:44`, `:47`, `:53`, `:58`, `:64`, `:69`; the data sources add only a name,
`src/BuildingBlocks/Persistence/PersistenceExtensions.cs:86`, `Tasks/TaskWorkerDataSource.cs:75`),
so the Npgsql driver defaults apply (documented: Maximum Pool Size 100 per data source per process,
Command Timeout 30 s). The Api holds up to three data sources and the Worker three, against
PostgreSQL's `max_connections` of 100, so the sampler records connections per role next to that
ceiling. Container memory limits: none for the dev postgres and seaweedfs
(`infra/compose.dev.yml`; only the observability profile has `mem_limit`, `:99`, `:120`, `:145`,
`:162`). The review stack's postgres is `max_connections=50`, 512 MB (`infra/review/compose.review.yml:184`,
`:185`) and its Api 640 MB (`:401`); `infra/prod` and `infra/staging` state none of these, so there is
no production figure here to match.

## What the capture records

- `samples.csv` (one row per second; `samples.jsonl` holds the same plus the full PostgreSQL
  activity by role, state and wait event): host load, memory available, `/proc/pressure/io`;
  Api and Worker RSS, threads, CPU % (Worker parse children's RSS separately); postgres and seaweedfs
  container memory (cgroup); connections in total, active, idle in transaction, waiting on `Lock`,
  `LWLock`, `IO`, `Client`, and per role against `max_connections`; task backlog and dead letters,
  undispatched outbox rows; cumulative rows inserted into `event`, `case_attempt`, `evaluation`;
  and, from the Api's management `/metrics` (port 8082), the thread-pool and GC series.
  Runtime series are read only from the Api; the Worker has no scrape endpoint, so the Worker's
  threads and RSS come from `/proc` alone. `runtime-metric-names.txt` lists the series that
  existed. The sampler's own cost is one extra superuser session and a `/metrics` read per second.
- `stats.sh dump`:
  - `classes.csv` reports the event batch insert (`event_batch_insert`), the per-org audit advisory
    lock (`audit_advisory_lock`), the other advisory locks (queue, schedule, plan-usage shared), the
    quota gate and the rest, each with calls, mean, max and total time. `statements.csv` has every
    statement with its text, and `database.csv`, `wal.csv`, `checkpointer.csv`, `io.csv` the counters.
    `pg_stat_statements` timing includes lock waiting, so the audit lock statement's mean and max are
    the wait for that lock.
  - An ordinary event batch does not take the per-org audit lock: it suppresses audit entries
    (`Modules/Evidgate.Modules.Ingestion/Application/IngestEventBatch.Commit.cs:205`) and
    `AuditTrail.FlushAsync` returns early without entries. The lock is taken by audited commands:
    `run.create` (`CreateRunCommandHandler.cs:53`), finalize
    (`FinalizeShardCommandHandler.cs:69`), cancel/rerun, the reconcile finisher, and the first-batch
    capability registration (`IngestEventBatch.Commit.cs:175`). Expect the lock statement in the
    run-create and finalize phases, not per event batch; the dump shows how often it actually ran.
  - Contended versus free per org: `pg_stat_statements` has no organisation dimension (the org is a
    parameter). `audit_per_org.csv` gives the audit rows and their rate per org and action; set that
    against the fixture's `producers` per tenant and the sampler's `Lock` waits. For a clean split,
    run the burst once against the one-producer tenant alone and once against the contended one.
- Npgsql spans are emitted: the Api registers `AddSource("Npgsql")`
  (`src/BuildingBlocks/Observability/Correlation/EvidgateCorrelationExtensions.cs:134`) with a sampler
  that defaults to ratio 1.0, exported over OTLP only when `EVIDGATE__TELEMETRY__OTLPENDPOINT` is set.
  Bring up the trace store with `up.sh --reset --observability`, rerun the seed and a (separate, traced)
  burst, wait a few seconds for the collector to flush, then:
  `node scripts/load/stack/spans-report.mjs --start <burst start ISO> --end <ISO> --out spans.json`.
  It prints p50/p95/p99/max for insert, audit lock, quota gate and attempt-write spans per span and
  per request, plus the span names and tag keys found. Tracing perturbs the run it watches: do not use
  the traced run for the headline throughput number. No metric was added.
- `row-size.csv` per table and index: bytes grown, rows inserted, bytes per event and per result and
  the table's share of the growth. Sizes are allocated pages, so fill factor and dead tuples are in them.

## verify.sh

Waits (three consecutive reads) for: no queued, retrying or active task that is due, no undispatched
outbox row, and for every run in `result.json` the run in `complete` or `incomplete` with a live
evaluation of its latest evidence revision. Prints the drain time after `endedAt` (wall clock and the
last task's finish). Then, per run, requires accepted events (generator) = planned events = `event`
rows = distinct `(producer_id, sequence)` = distinct `event_id`, the `event_batch` receipts summing to
the event rows, and `case_attempt` rows (distinct execution and attempt) = `plannedResults`. Exit 0
passed, 1 a check failed (lost or doubled event, dead-lettered task, missing row), 2 not drained within
`--timeout-seconds` (900).

## Known duplication

`up.sh` re-implements a few helpers that live inside `scripts/dev/up.sh` and cannot be sourced
without running its main body (which builds and serves the web app): port checks, the Api/Worker
start and the readiness wait, the publish step. Everything that can be shared is: `lib.sh`,
`lib-bucket.sh`, `observability.sh`, `db-init.sh`, `secret-placeholders.mjs`. Moving the up.sh helpers
into `lib.sh` would remove the copy; that edit was out of this change's scope.

## Not verified until it runs on the host

No script here has been executed against PostgreSQL, Docker or a published Api; the Mac only ran
`bash -n`, `shellcheck`, `node --check`, and the row-size awk and `spans-report.mjs` against made-up
inputs. The first run has to confirm:

- `dotnet restore --locked-mode -p:PublishReadyToRun=true` and the ReadyToRun publish work on the host
  (runtime pack download); otherwise `LOAD_PUBLISH=plain`.
- The patched seed runs three times and prints the `EVIDGATE_DEV_TOKEN=` line and the two
  `manifest inputs` lines in the format `seed.sh` parses (read from `DevSeedToken.cs`, `DevSeedCatalog.cs:90`,
  `DevSeedEnvironment.cs:137`, not executed).
- `pg_stat_statements` loads (preload, own schema `pgss`), and the PostgreSQL 18 column names used in
  `stats-dump.sql` (`pg_stat_checkpointer`, `pg_stat_wal`, `pg_stat_io`, `wal_bytes`) exist as written.
- The statement classes in `stats-dump.sql` match the normalised text of the real statements; check
  `statements.csv` for any class that stayed empty.
- The Api's `/metrics` on the management port answers without credentials and exposes
  `dotnet_thread_pool_*` and `dotnet_gc_*` series under the names the sampler matches; otherwise those
  CSV columns stay empty and `runtime-metric-names.txt` says what exists.
- The cgroup path of the containers (`/sys/fs/cgroup/system.slice/docker-<id>.scope`), the `children`
  file under `/proc/<pid>/task`, and GC thread names (`.NET Server GC`) on this kernel.
- `npm ci` and the workspace build succeed on the host under `node26.sh` (the unpacked Node 26
  answered `v26.13.0` there; the image path is untried).
- The Jaeger-shaped trace API of the trace store, and which tag carries the statement text.
- That a refused quota-tenant batch really answers 429 `quota_exceeded` with the manifest upload and
  run creation succeeding on that tenant (the counter is only consulted for results).
- Whether `verify.sh` sees every run reach `complete`/`incomplete` and evaluation within its timeout
  at 50,000 events; the Worker drain rate is unmeasured.
- Host effects: `/proc/pressure/io` was already high when the host was inspected; the measurements
  carry whatever else runs on that machine, and the report must say so.
