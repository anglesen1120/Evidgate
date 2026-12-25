# @evidgate/agent

The customer-side agent. It signs in with a service identity's enrolment key, claims one job at a time from its pool, runs the job's Playwright tests in containers and delivers the results to Evidgate.

## Run jobs

```sh
evidgate-agent run --config /etc/evidgate/evidgate-agent.yaml
```

`run` needs a `sandbox` section (see [Sandbox](#sandbox)). It checks the host, removes what an earlier crash left, signs in and then takes one job at a time until a signal stops it. Exit codes are those of `check`: 0 after a requested stop, 3 when the agent cannot go on.

- The first SIGTERM or SIGINT takes no new job and lets the running one finish within `stop_timeout_s`; a second signal, or that time, aborts it. An aborted job sends nothing, so another agent takes it after the lease ends.
- Under systemd set `KillMode=mixed`: the default signals every process of the unit, the running job's `docker` client included.
- For each job it runs the tests, uploads the files the tests attached, sends the events, closes the shard and only then tells the server the agent is finished. Collection and delivery together get `delivery_timeout_s` per job, and collection stops after three quarters of it so that events and the close keep their time. The server ends the lease `execution_timeout_s` after the claim, so the tests are stopped a fifth of that time earlier (never more than `delivery_timeout_s` earlier) and delivery ends at it.
- After a `stale_lease` answer, or when the lease is lost, nothing more is sent for that job.
- A shard that did not run to its end is closed with `stopped_by`, so the run shows what is missing: `shard_timeout` for a time limit, `setup_error` for a refused job, a missing secret, a failed setup step, a memory, process or workspace limit, a spool that cannot be trusted, or a failed exit without a failed test. No test event is invented.
- What could not be delivered is kept, redacted, under `unsent/` in the workspace root (the newest 20). It is never resent; delete it when you no longer need it.
- Exit code and test results are separate: `run` exits 0 whatever the tests did.

### Files the tests attach

The test container holds no Evidgate credential. The reporter writes a request for each attachment into the job's spool, and the agent reads the file after the containers are gone. A file is uploaded only if the job's artifact policy allows it: under an allowed path inside the checkout, no link anywhere in its path, a regular file, within the policy and kind size caps, and of a kind the policy and project allow. A refused file is skipped with one log line (code and base name) and the run's results stay.

A job that has secrets, or whose policy says `sensitive`, uploads every file as `sensitive`: only people with permission to read sensitive artifacts can download them. If the server does not confirm the sensitivity, the file is not sent. **Files are not masked**: a screenshot or trace of a page that shows a secret holds that secret. Event text is redacted; file contents are not.

## Check a host

```sh
evidgate-agent check --config /etc/evidgate/evidgate-agent.yaml
```

`check` reads the configuration, signs in once and resolves every configured secret; with a `sandbox` section it also asks whether this host can hold the sandbox. It never claims a job. Exit code 0 means ready; 3 means not ready, with the reason on stderr.

## Configuration

```yaml
api_url: https://evidgate.example.com
identity_id: 018f0000-0000-7000-8000-000000000000
key_file: enrolment-key.pem
secrets:
  staging_password:
    env: STAGING_PASSWORD
  api_key:
    file: /run/secrets/api_key
```

- `api_url` is https, or http to this host. It is the API root without the version: the agent appends `/v1`.
- `identity_id` and `key_file` come from the enrolment of the service identity. The key is an unencrypted ECDSA P-256 private key in PEM.
- `stop_timeout_s` and `delivery_timeout_s` default to 600.
- A job refers to a secret as `secret:<name>`. The value comes only from here; no other environment variable is read, apart from Node's own proxy settings.
- Unknown keys are refused. Relative paths are relative to the configuration file.

The key file and secret files must be regular files that only their owner can read (`chmod 600`). On Windows the file mode is not checked, and the agent says so once.

A secret shorter than 8 characters is refused, because the log redactor cannot mask it safely.

## Run jobs from code

```ts
import { createLog, loadConfig, runAgentProcess } from '@evidgate/agent';

process.exit(
  await runAgentProcess({
    config: await loadConfig('evidgate-agent.yaml'),
    env: process.env,
    log: createLog((line) => process.stderr.write(line)),
    runner: async ({ plan, secrets, signal }) => {
      // Run `plan.operations`. End as soon as `signal` aborts.
    },
  }),
);
```

- The runner gets a frozen plan of typed operations, the resolved secrets and an `AbortSignal`. The signal aborts when the lease is lost, or on a second SIGINT or SIGTERM (or `stop_timeout_s` after the first). It may return the reason reported with `finished`, or `{ silent: true }` to report nothing.
- A runner that does not end within the grace time stops the agent, so two jobs never run side by side.
- `finished` tells the server only that the agent stopped, not that the tests passed.
- The log is one JSON line per event on stderr: job id, epoch, a code and at most a file's base name or a count. It holds no token, key, secret value or repository address.

## Sandbox

`startSandbox` runs a checked job in three containers, one after the other, on one workspace:

1. **checkout**: fetches exactly the job's commit over https, without hooks, submodules, LFS or any other git configuration. Only this step gets the repository's token.
2. **install**: `npm ci --ignore-scripts` in each directory the job names. No lock file, no install.
3. **test**: the project's own Playwright, with the Evidgate reporter from the agent's installation. Only this step gets the job's secrets, as variables named after them (`secret:api.token` becomes `api_token`), passed on standard input.

It returns `finished` with Playwright's exit code, `setup_failed` with the step and a code, `limit` with the limit that was passed, or `aborted`. Containers, networks, proxy and workspace are removed after every end, and on the next start after a crash. While a container or network of an earlier job cannot be removed, no further job runs; a directory that cannot be removed, or that such a container may still use, is moved to `quarantine/` under the workspace root and stays there until you delete it.

### What the host needs

- Linux with cgroup v2 only, and Docker Engine 28 or newer on the same host, reached over a unix socket.
- The agent runs as an ordinary user, not root, that may use Docker.
- Podman is refused: the sandbox has not been proven with it. macOS and Windows are refused.
- The images are pulled by digest: the engine's image, and `ubuntu/squid` for the proxy (Squid is GPL-2.0; it is pulled by you and not shipped with the agent).

```yaml
sandbox:
  runtime: docker
  workspace_root: /var/lib/evidgate-agent/workspaces
  # pids: 1024  workspace_mb: 10240  cpus: 2  memory_mb: 8192  proxy_image: ubuntu/squid@sha256:…
engines:
  playwright:
    image: mcr.microsoft.com/playwright
repositories:
  - url: https://git.example.com/team/project.git
    secret: repo_token # optional; sent as the password of `x-access-token`
    # username: x-access-token  private: false  ca_file: repo-ca.pem
registry:
  url: https://registry.npmjs.org # the default
egress:
  allow:
    - host: staging.example.com
      port: 443
      # private: true
```

The job does not name a target environment: as under `evidgate run`, the Playwright project's name (or each test's annotations) must supply it, or the run ends with a failing exit code.

A job runs only for a listed repository and engine family. The engine image must hold the engine version the job names, and so must the installed `@playwright/test`.

### Network

The job's containers sit on an internal network with no route out and no address of the host. The only way out is a proxy that allows the listed host and port pairs, plus the repository during checkout and the registry during install. The agent resolves every name before the step, refuses loopback, link-local and metadata addresses always and private addresses unless the entry says `private: true`, and gives the proxy that one address; the proxy resolves nothing. A program that ignores the proxy variables reaches nothing.

### Limits

Memory without swap, processes, CPU cores, CPU time, wall-clock and execution time are enforced; a job past one ends with `limit`. The workspace size is checked while the job runs and each file is capped by `ulimit`; it is not a disk quota, so a job can pass the size briefly before it is stopped. The job's output is never kept by the agent; Playwright itself holds a test's output in memory, so a test that writes without end stops at the memory or the wall-clock limit.

### Security notes

- The user that runs the agent may use Docker, which is as powerful as root on that host. Give the agent a host of its own.
- A container is not a virtual machine: a kernel or runtime flaw can be a way out. Keep both patched.
- Tests see the job's secrets and can send them to any host you allow. Allow only hosts you would give them to.

## When the agent stops

It stops, and no retry helps, when the server refuses its identity (revoked, expired, wrong key or wrong host clock), forbids it, or answers something the API contract does not describe.
