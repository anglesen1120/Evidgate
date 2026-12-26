import { describe, expect, it } from 'vitest';

import { runCommand } from './command.js';
import { burstArgs, errorAnswer, harness, ingestTokens, type Harness } from './fakes.testing.js';
import type { Runtime } from './runtime.js';

type Target = (path: string, input: Parameters<typeof fetch>[0]) => boolean;

/** The harness runtime with every request `target` picks timing out. */
function timingOut(test: Harness, target: Target): Runtime {
  return {
    ...test.runtime,
    fetch: (input, init) => {
      const url = input instanceof Request ? input.url : input.toString();
      return target(new URL(url).pathname, input)
        ? Promise.reject(new DOMException('timed out', 'TimeoutError'))
        : test.server.fetch(input, init);
    },
  };
}

const refusalsArgs = [
  'refusals',
  ...['--host', 'localhost:8080', '--synthetic-tenant', '--fixture', 'f.json'],
  ...['--output', 'refusals.json'],
];

const tokens = [...Object.values(ingestTokens), 'run-token-'];

function expectNamed(test: Harness, line: string): void {
  const stderr = test.err.join('');
  expect(stderr).toContain(`load: failed: ${line}`);
  expect(tokens.filter((token) => stderr.includes(token))).toEqual([]);
}

describe('a failure names its step and tenant', () => {
  it.each<[string, string, Target]>([
    ['token exchange', 'burst', (path) => path.endsWith('/ci/token')],
    ['manifest upload', 'burst', (path) => path.endsWith('/manifests')],
    ['run create', 'burst', (path) => path.endsWith('/runs')],
    // Only the hand-built oversize POST passes a plain URL; the SDK passes a Request.
    ['probe', 'refusals', (path, input) => typeof input === 'string' && path.endsWith('/events')],
  ])('%s', async (step, command, target) => {
    const test = harness();
    const argv = command === 'burst' ? burstArgs(400, 100) : refusalsArgs;

    await expect(runCommand(argv, timingOut(test, target))).resolves.toBe(1);

    const tenant = 'org-a';
    expectNamed(
      test,
      `${step} (tenant ${tenant}): evidgate: error transport: the request timed out`,
    );
  });

  it('finalize that gets no answer', async () => {
    const test = harness();
    const runtime = timingOut(test, (path) => path.endsWith('/finalize'));

    await expect(runCommand(burstArgs(400, 100), runtime)).resolves.toBe(1);

    expectNamed(test, 'finalize (tenant org-a): shard-1, no answer');
    expectNamed(test, 'finalize (tenant org-b): shard-1, no answer');
  });

  it('events the server refuses, without blaming the unfinalized slot', async () => {
    const events = (_: unknown, index: number) =>
      index === 0 ? errorAnswer(403, 'producer_slot_taken') : undefined;
    const test = harness({ hooks: { events } });

    await expect(runCommand(burstArgs(400, 100), test.runtime)).resolves.toBe(1);

    expectNamed(test, 'events (tenant org-a): producer_slot_taken, 100 events');
    expect(test.err.join('')).not.toContain('finalize');
  });

  it('a quota probe that is not refused', async () => {
    const test = harness();

    await expect(runCommand(refusalsArgs, test.runtime)).resolves.toBe(1);

    expectNamed(test, 'probe (quota, tenant org-q): status 200, code null');
  });
});
