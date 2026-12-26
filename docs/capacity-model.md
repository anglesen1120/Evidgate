# Capacity model (pilot size)

Every number names its run or its formula. Runs are those of [`load-tests/10.6.1-t1.md`](load-tests/10.6.1-t1.md): **one shared machine (16 threads, 15 GB RAM, a slow disk without a DRAM cache), not staging**, the generator on the same host, no TLS or proxy. Nothing here has been confirmed on staging or on a cloud provider.

## Next bottleneck: write latency of the database disk

The first thing to give out is the latency of commits on PostgreSQL's disk, before CPU, connections or threads `[INFERENCE]`.

Evidence:

- The only batch p95 over the 1 s budget (1,671 ms, run `contended`) was a wait of up to 1,385 ms on the organisation's quota counter row, in the burst with the highest I/O pressure (up to 14.6 % full inside its window). Its repeat at 1.3 % gave p95 92 ms (`contended2`).
- Batch p95 mostly rose with I/O pressure across the two-organisation and contended bursts: 1.5 % → 108 ms (run4), 4.5 % → 153 ms (run1), 8.8 % → 308 ms (run2), 10.4 % → 272 ms (run3), 14.6 % → 1,671 ms. The one-producer burst `free` does not fit: up to 6.0 % (still falling from the burst before it) with p95 84 ms. One machine, few bursts: a correlation, not a proof; `track_io_timing` was off.
- Nothing else was near a limit: Api CPU at most 1.07 cores of 16, 16 of 100 connections, thread pool queue 0 during the bursts.

Why it matters: one organisation's batches are serialised on its quota counter row until commit, so one slow commit delays every producer of that organisation. Act by buying faster disk (a provider's SSD with power-loss protection), never by weakening durability.

## Load and volume

| Quantity | Value | Source |
|---|---|---|
| Burst target | 50,000 events in 60 s = 833 events/s | 00 §11 |
| Measured burst | 840.8, 833.8, 840.8 events/s accepted, p95 153 to 308 ms | run1, run2, run3 |
| Design volume | 100,000 results/day = 200,000 events = four such bursts | source §9: 5 projects × 10 runs × 2,000 results |
| Database bytes per result | 2,483 B ≈ 2.4 KiB, tables and indexes, one planned execution per result | projection from run1 sizes, formula below; run1 itself grew 1,919 B per result |
| Database growth per day | 100,000 × 2,483 B = 248 MB ≈ 237 MiB | formula |
| Database growth per 90 days | 22.3 GB ≈ 20.8 GiB, without backups or WAL | formula |
| WAL per day | 2.9 to 3.3 KB per result → 290 to 330 MB | run1 to run3: 71.5, 83.7, 73.6 MB per 25,000 results |
| Object bytes per day | 2 GB; 28 GB kept 14 days | **computed, not measured** (10.6.1-T2 open): 50 runs × 20 artifacts × 2 MB |

Bytes per result (run1 allocated pages, so fill factor is included). Run1 grew 47,964,160 B for 25,000 results = 1,919 B each, but its 25,000 results shared 1,280 planned executions (about 20 attempts each). A pilot suite run has about one result per execution, so the table charges a whole `planned_execution` row to every result:

| Part | Bytes per result | Formula |
|---|---|---|
| `event` rows and 4 indexes | 1,329 | 33,226,752 B / 25,000 results (2 events each) |
| `case_attempt` rows and indexes | 520 | 13,000,704 B / 25,000 |
| `planned_execution` rows and indexes | 595 | 761,856 B / 1,280 rows, one per result without retries |
| Everything else (queue, outbox, batches, ledger, run rows) | 39 | 974,848 B / 25,000 |

The source estimate of 1 KiB per result (98 MiB/day, 8.6 GiB/90 days, before indexes) is too low with indexes: **2.4 times** for one result per execution, 1.9 times for run1's mix. Error text, not measured, adds to either; retries of one execution cost about 595 B less each. No statement in the product deletes event, attempt or planned-execution rows, so the table only grows. WAL is recycled inside `max_wal_size` (1 GB) unless it is archived for point-in-time recovery, then it is stored too.

## Connections

- Each Npgsql data source keeps its driver default, **Maximum Pool Size 100** (no connection string sets one). The Api builds three (application, operator sign-in, operator data) and the Worker three (application, task worker, scheduler): 600 possible against `max_connections = 100`.
- Measured under four concurrent producers: the Api's application pool at most 5 open (every burst); PostgreSQL at most 16 connections in run4 (6 of the application role, 8 task worker, 1 scheduler, 1 autovacuum worker) and 15 in `contended2`; only these two bursts have this figure.
- Allocator (authoring code numbers): 32 concurrent allocator transactions on one project, SQL only, p95 174 ms, 0 failures (`scripts/load/reads`, item 04). A create holds two pooled connections; pool acquire waits were not measured.
- Before a second Api instance, or when connections pass 70, set `Maximum Pool Size` on each data source so the sum stays below `max_connections`.

## Memory and .NET GC

| Process | Measured (every burst) | Note |
|---|---|---|
| Api | RSS 1.48 to 1.72 GB; GC committed up to 402 MB, heap up to 255 MB | Server GC with 16 heaps |
| Worker | RSS 206 to 260 MB | Server GC; parse child not exercised |
| PostgreSQL | container 316 to 729 MB, including page cache | grows with the data |
| SeaweedFS | container 135 to 183 MB | no artifacts in these runs |

- GC: `ServerGarbageCollection=true` (`Directory.Build.props:26`), concurrent; the production Dockerfiles set no `DOTNET_gcServer` and no `DOTNET_GCHeapHardLimit`. GC pause inside a 60 s burst: 0.01 to 0.05 s (run1 to run4).
- Container limits: the load stack had none; `infra/prod` and `infra/staging` state none. The review stack sets workstation GC (`DOTNET_gcServer=0`), Api 640 MB with a 384 MB heap limit, Worker 1 GB with 192 MB, PostgreSQL 512 MB with `max_connections=50` (`infra/review/compose.review.yml:44`, `:184`, `:395`, `:441`). **That configuration was not load tested**, and the measured Api working set with Server GC is above its 640 MB limit. A first production deployment must either give the Api at least 2 GB or load test the smaller setting.

## Threads and CPU

- Thread pool: 5 to 7 threads warm, 29 in a cold process (run4); queue length 0 inside every burst window, 12 briefly during start.
- Api CPU: mean 5 to 30 % of one core, peak 1.07 cores; host load at most 4.3 of 16.

## Ceilings that follow from the code (not measured)

| Ceiling | Value | Source |
|---|---|---|
| Ingest requests per token | 120 per 60 s = 1,000 events/s at 500 events per batch | `IngestionRateLimits.cs:22` |
| Ingest requests per project | 480 per 60 s = 4,000 events/s at 500 per batch; 400 events/s at 50 per batch | `IngestionRateLimits.cs:30`, per Api process |
| Batches of one organisation | one at a time through the quota row; about 30 ms held per batch, so about 33 batches/s | `UsageQuotaGateSql.cs:134`, run1 statement times `[INFERENCE]` |

In each 50,000-event burst the larger project sent 80 batches in the minute on one token (limit 120), the other 20. Small batches reach the request limits long before the database.

## Growth triggers

| Watch | Act when | Why this value | Then |
|---|---|---|---|
| Ingest p95, `http.server.request.duration` on the events route | above 500 ms for 5 minutes | half the 1 s budget | check disk latency and quota-row waits first |
| Disk I/O pressure (`/proc/pressure/io` full, 10 s) | above 10 % during ingest | p95 was 272 ms there (run3) and 1,671 ms at 14.6 % | faster disk |
| Database size on its volume | above 50 % of the volume | 237 MiB a day at design volume | grow the volume; decide event retention |
| PostgreSQL connections | above 70 of 100 | pools are unbounded in practice | set pool sizes |
| Api working set | above 80 % of its container limit | 1.72 GB measured without a limit | raise the limit or change GC settings and re-test |
| `dotnet.thread_pool.queue.length` | above 0 for 10 s | stayed 0 in every burst | find the blocking call |
| `task_queue_oldest_age_seconds`, `outbox_undispatched` | age above 30 s | the queues were empty 3.1 to 4.2 s after every burst, 10,000 or 50,000 events | check the Worker; a second Worker |
| Ingest requests per project | above 300 per minute | the limit is 480 | larger batches, or raise the limit |
| Authoring versions per project | above 200,000 | the `source`/`actor` timeline filters take 30 ms there | add an index |

## Authoring reads handed to this model

- `GET /tree` order tag: reads the whole live sibling group (at most 1,000 rows), 0.69 ms. Not hot; left as it is.
- Unfiltered `GET /checklist-items`: 0.74 ms at 1,500 items, 2.9 ms at 10,000. No index added.
- Child counts of a 201-node tree page: 27.7 ms, 11,751 buffers. The costliest read seen here; watch it on real trees.
