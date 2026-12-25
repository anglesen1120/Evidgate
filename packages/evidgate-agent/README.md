# @evidgate/agent

The customer-side agent. It signs in with a service identity's enrolment key, claims one job at a time from its pool, keeps the job's lease alive and refuses a JobSpec it cannot check.

It does not execute tests. The library takes a `JobRunner` from its caller, and there is no `run` command; the only command is `check`.

## Check a host

```sh
evidgate-agent check --config /etc/evidgate/evidgate-agent.yaml
```

`check` reads the configuration, signs in once and resolves every configured secret. It never claims a job. Exit code 0 means ready; 3 means not ready, with the reason on stderr.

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

## When the agent stops

It stops, and no retry helps, when the server refuses its identity (revoked, expired, wrong key or wrong host clock), forbids it, or answers something the API contract does not describe.
