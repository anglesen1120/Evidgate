# @evidgate/agent

The customer-side agent. It signs in with a service identity's enrolment key, claims one job at a time from its pool, keeps the job's lease alive and refuses a JobSpec it cannot check.

It does not run jobs yet. The library takes a `JobRunner` from its caller, and there is no `run` command; the only command is `check`. The library does hold the sandbox a job will run in (`startSandbox`, see [Sandbox](#sandbox)), which is not connected to claiming.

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

- The runner gets a frozen plan of typed operations, the resolved secrets and an `AbortSignal`. The signal aborts when the lease is lost or the process receives SIGINT or SIGTERM.
- A runner that does not end within the grace time stops the agent, so two jobs never run side by side.
- `finished` tells the server only that the agent stopped, not that the tests passed.
- The log is one JSON line per event on stderr: job id, epoch and a code. It holds no token, key, secret value or repository address.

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
