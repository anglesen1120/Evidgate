// The composed runner and refused path over the real HTTP doubles: stale leases, retries and
// heartbeats continuing while delivery waits.
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import {
  eventually,
  invalidJobSpec,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { runAgent } from './agent.js';
import { loadConfig } from './config.js';
import {
  createDeliveryServerDouble,
  type DeliveryServerDouble,
} from './delivery/deliveryServer.testing.js';
import { runInWorkspace, type Sandbox, type SandboxJob } from './sandbox/start.js';
import type { EngineResult } from './sandbox/types.js';
import { openWorkspaces } from './sandbox/workspace.js';

const uid = typeof process.getuid === 'function' ? process.getuid() : 0;
const jobId = '018f0000-0000-7000-8000-00000000b9e1';
const runId = '01234567-89ab-cdef-0123-456789abcdef';
const manifestHash = `sha256:${'a'.repeat(64)}`;

interface Watch {
  readonly sandbox: Sandbox;
  readonly runs: SandboxJob[];
  close(): Promise<void>;
}

let roots = 0;

async function watchSandbox(world: AgentDouble): Promise<Watch> {
  roots += 1;
  const root = join(world.scratch.path(), `workspaces-${String(roots)}`);
  const workspaces = await openWorkspaces({ root, uid, log: () => undefined });
  const runs: SandboxJob[] = [];
  const result: EngineResult = { kind: 'finished', exitCode: 0 };
  return {
    runs,
    sandbox: {
      directories: (id) => workspaces.openJob(id),
      run: (job, afterRun) => {
        runs.push(job);
        const engine = { run: () => Promise.resolve(result) };
        return runInWorkspace(engine, workspaces, job, () => undefined, afterRun);
      },
      close: () => workspaces.close(),
    },
    close: () => workspaces.close(),
  };
}

function claimed(): {
  readonly jobId: string;
  readonly leaseId: string;
  readonly epoch: number;
  readonly expiresAt: string;
  readonly heartbeatMs: number;
  readonly spec: unknown;
  readonly producerId: string;
  readonly shard: number;
  readonly manifestHash: string;
  readonly disabledKinds: readonly string[];
  readonly attemptOffset: number;
} {
  return {
    jobId,
    leaseId: 'lease-1',
    epoch: 0,
    expiresAt: '2030-01-01T00:00:00.000Z',
    heartbeatMs: 2000,
    spec: validJobSpec(),
    producerId: 'shard-1',
    shard: 1,
    manifestHash,
    disabledKinds: [],
    attemptOffset: 0,
  };
}

interface Traffic {
  beatsWhileRetrying: number;
  readonly finalizeReplies: number[];
  retrying: boolean;
}

interface Integrated {
  readonly delivery: DeliveryServerDouble;
  readonly sandbox: Watch;
  readonly fetch: typeof fetch;
  readonly traffic: Traffic;
}

function bodyOf(entry: { readonly body?: unknown } | undefined): Record<string, unknown> {
  const body = entry?.body;
  return typeof body === 'object' && body !== null ? (body as Record<string, unknown>) : {};
}

describe('the job runner against the HTTP doubles', () => {
  const world: AgentDouble = useAgentDouble();
  const cleanup: (() => Promise<void>)[] = [];

  afterEach(async () => {
    while (cleanup.length > 0) {
      await cleanup.pop()?.();
    }
  });

  async function integrated(
    script?: (delivery: DeliveryServerDouble) => void,
  ): Promise<Integrated> {
    const delivery = createDeliveryServerDouble({ claim: claimed(), runId });
    script?.(delivery);
    const watch = await watchSandbox(world);
    cleanup.push(() => watch.close());
    const token = await delivery.server.bearer.token();
    const traffic: Traffic = { beatsWhileRetrying: 0, finalizeReplies: [], retrying: false };
    const fetchRouter: typeof fetch = async (input, init) => {
      const request = input instanceof Request ? input : new Request(input, init);
      const path = new URL(request.url).pathname;
      if (path === `/v1/runs/${runId}/events` || path === `/v1/runs/${runId}/finalize`) {
        const headers = new Headers(request.headers);
        headers.set('authorization', `Bearer ${token}`);
        const response = await delivery.fetch(new Request(request, { headers }));
        if (path.endsWith('/finalize')) {
          traffic.finalizeReplies.push(response.status);
          traffic.retrying = response.status === 503;
        }
        return response;
      }
      const response = await world.api.fetch(input, init);
      if (/^\/v1\/jobs\/[^/]+\/heartbeat$/.test(path) && traffic.retrying) {
        traffic.beatsWhileRetrying += 1;
      }
      return response;
    };
    return { delivery, sandbox: watch, fetch: fetchRouter, traffic };
  }

  async function startAgent(fixture: Integrated): Promise<{
    readonly stop: AbortController;
    readonly done: Promise<void>;
  }> {
    const config = await loadConfig(await world.writeConfig());
    const stop = new AbortController();
    const done = runAgent({
      config,
      sandbox: fixture.sandbox.sandbox,
      env: {},
      log: world.log.log,
      stop: stop.signal,
      clock: world.clock,
      fetch: fixture.fetch,
    });
    return { stop, done };
  }

  it('409 stale_lease during delivery sends nothing more and no finished heartbeat', async () => {
    const fixture = await integrated((delivery) => {
      delivery.script('finalize', { kind: 'status', status: 409, code: 'stale_lease' });
    });
    world.api.enqueue(validJobSpec());
    const agent = await startAgent(fixture);
    await eventually(
      () => world.log.events().some((event) => event['event'] === 'job_abandoned'),
      'the abandoned job',
    );
    agent.stop.abort();
    await agent.done;
    expect(
      fixture.delivery.requests.some(
        (request) => request.route === 'finalize' && request.reply === 409,
      ),
    ).toBe(true);
    expect(fixture.delivery.finalizes).toHaveLength(0);
    expect(world.api.heartbeats().length).toBeGreaterThanOrEqual(1);
    expect(world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(
      false,
    );
  });

  it('heartbeats continue while a long delivery is retried', async () => {
    const fixture = await integrated((delivery) => {
      delivery.script('finalize', {
        kind: 'status',
        status: 503,
        retryable: true,
        headers: { 'retry-after': '5' },
      });
    });
    world.api.enqueue(validJobSpec());
    const agent = await startAgent(fixture);
    await eventually(
      () => fixture.traffic.beatsWhileRetrying >= 2,
      'two heartbeats during the retry wait',
    );
    await eventually(
      () =>
        world.api
          .heartbeats()
          .some(
            (beat) =>
              bodyOf(beat)['status'] === 'finished' && bodyOf(beat)['reason'] === 'completed',
          ),
      'the finished heartbeat',
    );
    agent.stop.abort();
    await agent.done;
    expect(fixture.traffic.finalizeReplies).toEqual([503, 202]);
    expect(fixture.delivery.finalizes).toHaveLength(1);
    expect(fixture.delivery.violations).toEqual([]);
  });

  it('refused job closes its shard through delivery and is never run', async () => {
    const fixture = await integrated();
    world.api.enqueue(invalidJobSpec('not-a-list'), { offContractSpec: true });
    const agent = await startAgent(fixture);
    await eventually(
      () => world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished'),
      'the refused job finished heartbeat',
    );
    agent.stop.abort();
    await agent.done;
    expect(fixture.sandbox.runs).toHaveLength(0);
    const finished = world.api.heartbeats().filter((beat) => bodyOf(beat)['status'] === 'finished');
    expect(finished).toHaveLength(1);
    expect(bodyOf(finished[0])['reason']).toBe('jobspec_invalid');
    expect(fixture.delivery.finalizes).toHaveLength(1);
    expect(fixture.delivery.finalizes[0]?.body['stopped_by']).toBe('setup_error');
    expect(fixture.delivery.finalizes[0]?.body['count']).toBe(0);
    expect(fixture.delivery.violations).toEqual([]);
  });
});
