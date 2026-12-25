// The agent the container proofs kill: it starts a job with the built package and never ends.
import process from 'node:process';
import { text } from 'node:stream/consumers';

import { systemClock } from '../../dist/clock.js';
import { createLog } from '../../dist/log.js';
import { SecretValue } from '../../dist/secrets.js';
import { hostFacts, startSandbox } from '../../dist/sandbox/start.js';

const input = JSON.parse(await text(process.stdin));
const log = createLog((line) => process.stderr.write(line));
const sandbox = await startSandbox({
  config: {
    ...input.config,
    engines: new Map(input.engines),
    repositories: new Map(input.repositories),
  },
  agentId: input.agentId,
  secrets: {
    sources: new Map([['repo', { env: 'PROOF_REPO_TOKEN' }]]),
    env: { PROOF_REPO_TOKEN: input.token },
    log,
  },
  facts: hostFacts(process.env),
  clock: systemClock(),
  log,
  lookup: async (host) =>
    host.endsWith('.evidgate.test') ? input.serverAddress : [await resolve(host)],
});
await sandbox.run({
  jobId: input.jobId,
  plan: input.plan,
  secrets: new Map([['secret:api.token', new SecretValue(input.jobToken)]]),
  spoolDirectory: input.spoolDirectory,
  signal: new AbortController().signal,
});

async function resolve(host) {
  const { lookup } = await import('node:dns/promises');
  return (await lookup(host, { family: 4 })).address;
}
