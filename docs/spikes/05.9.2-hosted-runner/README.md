# Hosted runner spike: harness

Scripts behind the numbers in the [spike report](../05.9.2-hosted-runner.md). A prototype for measurement, **not product code**: nothing imports it, it is in no workspace and no build.

## Needs

- A Linux x86_64 machine with `/dev/kvm` and `/dev/net/tun`, Docker, `jq`, `curl`; about 6 GiB free memory and 10 GiB free disk. No `sudo` and no change to the host: each job runs in its own container with `--network none`, its own network namespace and only the capabilities `run-job.sh` lists.
- Network access for `build.sh` (pinned downloads, the two base images) and `scan-image.sh` (vulnerability database). Jobs themselves reach nothing outside their container.

Everything is written under `$S807_HOME` (default `~/s807`). Every container and image carries the label `evidgate.spike=s807`. Docker's build cache is not labelled and stays.

## Run

```sh
./build.sh            # downloads, checks digests, builds the job image and the guest rootfs (~10 min)
./measure.sh 10       # acceptance 1: cold starts of the two-test Playwright file, per VMM
./check-network.sh    # acceptance 2: one line per attempt, then the positive control
./check-isolation.sh  # acceptance 3: attacks from guest root, VMM process state
./check-teardown.sh   # acceptance 4: four ways a job ends, then a second job
./check-limits.sh     # acceptance 5: six abuses alone, then one guest against two
./check-results.sh    # hostile result archives against the unpacker
./scan-image.sh       # acceptance 6: image size, digest, packages, licences, findings
./cleanup.sh          # removes containers, images and $S807_HOME's files, prints what is left
node cost.mjs         # acceptance 7: price per runner minute from dated list prices
```

Check scripts take `fc`, `ch` or both (default). `check-network.sh`, `check-results.sh`, `check-teardown.sh` and `measure.sh` exit non-zero on a failed assertion, `check-isolation.sh` when the VMM user reaches the sink, `check-limits.sh` when a job does not end inside its bounds. The rest of what `check-isolation.sh` prints, and `scan-image.sh`, are observations to be read.

## Layout

| Path | Purpose |
|---|---|
| `results/` | printed output of the run of 2026-12-25, behind the tables of section 3 of the report |
| `pins.sh` | every download and base image with its digest and licence link |
| `run-job.sh` | the worker side of one job: streams the job in, keeps it alive, gets results out |
| `image/` | job container and guest rootfs (Playwright image the repository pins, Chromium only) |
| `guest/` | the guest's init and job runner |
| `host/` | runs inside the job container: network namespace set-up, egress filter, address rules, stand-in origins and sinks, VMM start and supervision |
| `job/<name>/` | what a job runs: `playwright`, `bench`, the six abuses (`cpu`, `memory`, `forks`, `disk`, `output`, `escape`), the marker pair, `isolation`, `network` (attempts in `network/probes.json`) |

## How one job works

1. `run-job.sh` pipes the job files (tar, base64) into a new job container, then one heartbeat a second.
2. `host/supervisor.mjs` writes the job to a read-only disk, creates a 1 GiB scratch disk and an empty 64 MiB results disk, sets up the guest's link and starts the filter (and, for the fixtures, the stand-in origins).
3. The VMM starts as an unprivileged user with no capability. The guest boots the read-only rootfs, mounts the scratch overlay, runs the job and writes a tar to the results disk.
4. The supervisor stops the VMM at the end, at the wall clock, or when heartbeats stop, then reads the results tar as data. The container is removed; its namespace, tap and disks go with it.

The stand-in origins use public-looking addresses inside the job container's own namespace, so no probe leaves the machine.
