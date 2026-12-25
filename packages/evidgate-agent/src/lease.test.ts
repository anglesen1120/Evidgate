import { describe, expect, it } from 'vitest';

import { runAgent } from './agent.js';
import {
  eventually,
  heldRunner,
  invalidJobSpec,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { isRecord } from './claim.js';
import type { RecordedRequest } from './fakeApi.testing.js';
import type { JobRunner } from './runJob.js';

function bodyOf(entry: RecordedRequest | undefined): Record<string, unknown> {
  return isRecord(entry?.body) ? entry.body : {};
}

const heartbeatRefusals = [
  { label: '409 stale_lease', status: 409, code: 'stale_lease', loss: 'stale_lease' },
  { label: '409 job_finished', status: 409, code: 'job_finished', loss: 'job_finished' },
  { label: '404 job_not_found', status: 404, code: 'not_found', loss: 'job_not_found' },
] as const;

describe('the lease against the HTTP double', () => {
  const world: AgentDouble = useAgentDouble();

  async function start(runner: JobRunner, stop: AbortSignal): Promise<void> {
    const configPath = await world.writeConfig();
    const options = await world.agentOptions(runner, stop, configPath);
    return runAgent(options);
  }

  it.each(heartbeatRefusals)(
    'aborts the runner and stops the epoch on a $label heartbeat refusal',
    async ({ status, code, loss }) => {
      const stop = new AbortController();
      const held = heldRunner(world.clock);
      world.api.enqueue(validJobSpec());
      world.api.scriptHeartbeat({ kind: 'error', status, code });
      const agent = start(held.runner, stop.signal);
      await eventually(() => held.aborted(), 'the runner abort');
      await eventually(() => world.api.claims().length >= 2, 'the poll after the lost lease');
      stop.abort();
      await agent;
      expect(held.calls()).toBe(1);
      const beats = world.api.heartbeats();
      expect(beats).toHaveLength(1);
      expect(beats[0]?.body).toMatchObject({ status: 'running', epoch: 1 });
      expect(bodyOf(beats[0])['status']).toBe('running');
      const losses = world.log.events().filter((event) => event['event'] === 'lease_lost');
      expect(losses).toHaveLength(1);
      expect(losses[0]?.['code']).toBe(loss);
    },
  );

  it('does not abort the runner when a 503 storm shorter than the lease ends', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({ kind: 'gateway', status: 503 }, 3);
    const agent = start(held.runner, stop.signal);
    await eventually(
      () => world.api.heartbeats().some((beat) => beat.status === 200),
      'an accepted heartbeat after the storm',
    );
    expect(held.aborted()).toBe(false);
    expect(
      world.api
        .heartbeats()
        .slice(0, 3)
        .map((beat) => beat.status),
    ).toEqual([503, 503, 503]);
    held.finish();
    await eventually(
      () => world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished'),
      'the finished heartbeat',
    );
    stop.abort();
    await agent;
    expect(held.aborted()).toBe(false);
    expect(held.calls()).toBe(1);
  });

  it('aborts a runner before the server expiry when a 503 storm outlasts the lease', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({ kind: 'gateway', status: 503 }, 1000);
    const agent = start(held.runner, stop.signal);
    await eventually(() => held.aborted(), 'the runner aborted by the lease ending');
    expect(held.aborted()).toBe(true);
    const beatsSoFar = world.api.heartbeats();
    expect(beatsSoFar.length).toBeGreaterThanOrEqual(4);
    const jobId = beatsSoFar[0]?.path.split('/')[3] ?? '';
    const lease = world.api.lease(jobId);
    expect(lease?.finished).toBe(false);
    expect(held.abortWall() ?? Number.POSITIVE_INFINITY).toBeLessThan(lease?.expiresAt ?? 0);
    await eventually(() => world.api.claims().length >= 2, 'the next poll after the lost lease');
    stop.abort();
    await agent;
    const beats = world.api.heartbeats();
    expect(beats).toHaveLength(beatsSoFar.length);
    expect(beats.every((beat) => beat.status === 503)).toBe(true);
    expect(beats.every((beat) => bodyOf(beat)['status'] === 'running')).toBe(true);
    expect(beats.some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(false);
  });

  it('aborts the runner soon after the host resumes from a suspend and sends nothing more', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    const agent = start(held.runner, stop.signal);
    await eventually(
      () => world.api.heartbeats().filter((beat) => beat.status === 200).length >= 2,
      'two accepted heartbeats',
    );
    const before = world.api.heartbeats().length;
    world.clock.suspend(60_000);
    const resumed = world.clock.wall();
    await eventually(() => held.aborted(), 'the runner aborted after the resume');
    // Within one waiting step, not after what was left of the wait that was running.
    expect((held.abortWall() ?? Number.POSITIVE_INFINITY) - resumed).toBeLessThanOrEqual(1_000);
    stop.abort();
    await agent;
    expect(held.aborted()).toBe(true);
    expect(world.api.heartbeats()).toHaveLength(before);
    expect(world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(
      false,
    );
    expect(world.log.events().some((event) => event['event'] === 'job_finished')).toBe(false);
  });

  it.each([
    { label: 'is cut off mid-body', answer: { kind: 'truncate' } as const },
    { label: 'never comes', answer: { kind: 'hang' } as const },
  ])('keeps the job and asks again when a heartbeat answer $label', async ({ answer }) => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat(answer);
    const agent = start(held.runner, stop.signal);
    await eventually(
      () => world.api.heartbeats().filter((beat) => beat.status === 200).length >= 3,
      'accepted heartbeats after the failed one',
    );
    expect(held.aborted()).toBe(false);
    held.finish();
    await eventually(
      () => world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished'),
      'the finished heartbeat',
    );
    stop.abort();
    await agent;
    expect(world.log.events().some((event) => event['event'] === 'lease_lost')).toBe(false);
  });

  it('waits as long as a heartbeat refusal asks, past the usual interval', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({
      kind: 'error',
      status: 429,
      code: 'rate_limited',
      retryAfter: '3',
    });
    const agent = start(held.runner, stop.signal);
    await eventually(() => world.api.heartbeats().length >= 2, 'the heartbeat after the refusal');
    stop.abort();
    await agent;
    const [refused, next] = world.api.heartbeats();
    expect((next?.at ?? 0) - (refused?.at ?? 0)).toBeGreaterThanOrEqual(3_000);
  });

  it('never hands a refused JobSpec to the runner and names the failing pointer and keyword', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    const marker = 'SELECTORS-VALUE-MARKER-4f2c';
    world.api.enqueue(invalidJobSpec(marker), { offContractSpec: true });
    const agent = start(held.runner, stop.signal);
    await eventually(
      () => world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished'),
      'the finished heartbeat',
    );
    stop.abort();
    await agent;
    expect(held.calls()).toBe(0);
    expect(held.started()).toBe(false);
    const beats = world.api.heartbeats();
    expect(beats).toHaveLength(1);
    expect(bodyOf(beats[0])['status']).toBe('finished');
    expect(beats.some((beat) => bodyOf(beat)['status'] === 'running')).toBe(false);
    const events = world.log.events();
    expect(events.some((event) => event['event'] === 'job_started')).toBe(false);
    const refusal = events.find((event) => event['event'] === 'jobspec_invalid');
    expect(refusal?.['pointer']).toBe('/execute/0/params/selectors');
    expect(refusal?.['keyword']).toBe('type');
    expect(Object.keys(refusal ?? {}).sort()).toEqual([
      'epoch',
      'event',
      'job_id',
      'keyword',
      'pointer',
      'time',
    ]);
    expect(world.log.lines.join('')).not.toContain(marker);
  });

  it('never starts a job whose secret reference is not configured and names only the reference', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    const secretValue = 'CONFIGURED-SECRET-VALUE-9a1d';
    const configPath = await world.writeConfig('evidgate-agent.yaml', {
      secrets: { OTHER: 'OTHER_SECRET' },
    });
    const options = await world.agentOptions(held.runner, stop.signal, configPath, {
      OTHER_SECRET: secretValue,
    });
    world.api.enqueue(validJobSpec({ secretRefs: ['secret:GITHUB_TOKEN'] }));
    const agent = runAgent(options);
    await eventually(
      () => world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished'),
      'the finished heartbeat',
    );
    stop.abort();
    await agent;
    expect(held.calls()).toBe(0);
    const beats = world.api.heartbeats();
    expect(beats).toHaveLength(1);
    expect(bodyOf(beats[0])['status']).toBe('finished');
    expect(beats.some((beat) => bodyOf(beat)['status'] === 'running')).toBe(false);
    const events = world.log.events();
    expect(events.some((event) => event['event'] === 'job_started')).toBe(false);
    const missing = events.find((event) => event['event'] === 'secret_unavailable');
    expect(missing?.['secret_ref']).toBe('secret:GITHUB_TOKEN');
    expect(missing?.['code']).toBe('not_configured');
    expect(Object.keys(missing ?? {}).sort()).toEqual([
      'code',
      'epoch',
      'event',
      'job_id',
      'secret_ref',
      'time',
    ]);
    expect(world.log.lines.join('')).not.toContain(secretValue);
  });
});
