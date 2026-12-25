import { describe, expect, it } from 'vitest';

import { runAgent } from './agent.js';
import {
  eventually,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { isRecord } from './claim.js';
import type { RecordedRequest } from './fakeApi.testing.js';
import type { JobRunner } from './runJob.js';

function leaseIdOf(request: RecordedRequest | undefined): string | undefined {
  return isRecord(request?.body) && typeof request.body['lease_id'] === 'string'
    ? request.body['lease_id']
    : undefined;
}

describe('the claim loop against the HTTP double', () => {
  const world: AgentDouble = useAgentDouble();

  async function start(runner: JobRunner, stop: AbortSignal): Promise<void> {
    const configPath = await world.writeConfig();
    const options = await world.agentOptions(runner, stop, configPath);
    return runAgent(options);
  }

  it('waits 1 s doubling to 30 s with full jitter while the pool stays empty', async () => {
    const stop = new AbortController();
    world.clock.setFallbackRandom(0.5);
    const agent = start(() => Promise.resolve(), stop.signal);
    await eventually(() => world.clock.sleeps.length >= 7, 'seven idle waits');
    stop.abort();
    await agent;
    expect(world.clock.sleeps.slice(0, 7)).toEqual([500, 1000, 2000, 4000, 8000, 15000, 15000]);
    expect(world.clock.sleeps.every((ms) => ms >= 0 && ms <= 30_000)).toBe(true);
  });

  it('keeps each jittered wait inside zero and its attempt ceiling', async () => {
    const stop = new AbortController();
    world.clock.queueRandom(0, 0.25, 0.999999);
    world.clock.setFallbackRandom(0.5);
    const agent = start(() => Promise.resolve(), stop.signal);
    await eventually(() => world.clock.sleeps.length >= 4, 'four idle waits');
    stop.abort();
    await agent;
    // Attempts 2 to 5 have ceilings 1 s, 2 s, 4 s and 8 s.
    expect(world.clock.sleeps.slice(0, 4)).toEqual([0, 500, 3999, 4000]);
  });

  it('honours Retry-After and caps the wait at sixty seconds', async () => {
    const stop = new AbortController();
    world.clock.setFallbackRandom(0);
    world.api.scriptClaim({ kind: 'error', status: 429, code: 'rate_limited', retryAfter: '2' });
    world.api.scriptClaim({ kind: 'error', status: 429, code: 'rate_limited', retryAfter: '120' });
    const agent = start(() => Promise.resolve(), stop.signal);
    await eventually(() => world.clock.sleeps.length >= 2, 'both rate-limited waits');
    stop.abort();
    await agent;
    expect(world.api.claims()).toHaveLength(2);
    expect(world.clock.sleeps.slice(0, 2)).toEqual([2000, 60_000]);
    const [first, second] = world.api.claims();
    expect((second?.at ?? 0) - (first?.at ?? 0)).toBeGreaterThanOrEqual(2000);
  });

  it('replays the same Idempotency-Key after the answer was lost and yields the same lease', async () => {
    const stop = new AbortController();
    const jobs: string[] = [];
    world.api.enqueue(validJobSpec());
    world.api.scriptClaim({ kind: 'lostAfterProcessing' });
    const agent = start((job) => {
      jobs.push(job.jobId);
      return Promise.resolve();
    }, stop.signal);
    await eventually(
      () => jobs.length === 1 && world.api.claims().length >= 3,
      'the job and next poll',
    );
    stop.abort();
    await agent;
    expect(jobs).toHaveLength(1);
    const claims = world.api.claims();
    const firstKey = claims[0]?.idempotencyKey;
    expect(firstKey).toBeDefined();
    expect(claims[1]?.idempotencyKey).toBe(firstKey);
    expect(claims[2]?.idempotencyKey).not.toBe(firstKey);
    const jobId = jobs[0] ?? '';
    const lease = world.api.lease(jobId);
    expect(lease?.epoch).toBe(1);
    const beats = world.api.heartbeats();
    expect(beats.length).toBeGreaterThan(0);
    expect(beats.every((beat) => leaseIdOf(beat) === lease?.leaseId)).toBe(true);
    expect(beats.at(-1)?.body).toMatchObject({ status: 'finished', epoch: 1 });
  });

  it('does not run a job whose replayed lease has already ended', async () => {
    const stop = new AbortController();
    let runs = 0;
    world.api.enqueue(validJobSpec());
    // The answer with the lease is lost, and the server asks for longer than the lease lasts.
    world.api.scriptClaim({ kind: 'lostAfterProcessing' });
    world.api.scriptClaim({ kind: 'error', status: 503, code: 'unavailable', retryAfter: '30' });
    const agent = start(() => {
      runs += 1;
      return Promise.resolve();
    }, stop.signal);
    await eventually(
      () => world.log.events().some((event) => event['code'] === 'lease_expired'),
      'the ended lease to be noticed',
    );
    stop.abort();
    await agent;
    expect(runs).toBe(0);
    const claims = world.api.claims();
    expect(claims[2]?.idempotencyKey).toBe(claims[0]?.idempotencyKey);
    expect(world.api.heartbeats()).toHaveLength(0);
  });

  it('waits as long as a 503 asks before it claims again', async () => {
    const stop = new AbortController();
    world.clock.setFallbackRandom(0);
    world.api.scriptClaim({ kind: 'error', status: 503, code: 'unavailable', retryAfter: '45' });
    const agent = start(() => Promise.resolve(), stop.signal);
    await eventually(() => world.clock.sleeps.length >= 1, 'the wait after the refusal');
    stop.abort();
    await agent;
    expect(world.clock.sleeps[0]).toBe(45_000);
  });

  it('stops when a claim is answered with a status the contract does not describe', async () => {
    world.api.scriptClaim({ kind: 'reply', status: 405, offContract: true });

    const agent = start(() => Promise.resolve(), new AbortController().signal);

    await expect(agent).rejects.toMatchObject({ code: 'contract_violation' });
    expect(world.api.claims()).toHaveLength(1);
  });

  it.each([
    {
      label: 'a 502 gateway answer',
      answer: { kind: 'gateway', status: 502 } as const,
      status: 502,
    },
    {
      label: 'a 503 gateway answer',
      answer: { kind: 'gateway', status: 503 } as const,
      status: 503,
    },
    {
      label: 'a 504 gateway answer',
      answer: { kind: 'gateway', status: 504 } as const,
      status: 504,
    },
    { label: 'an answer cut off mid-body', answer: { kind: 'truncate' } as const, status: 200 },
  ])(
    'replays the same Idempotency-Key and yields the same lease after $label',
    async ({ answer, status }) => {
      const stop = new AbortController();
      const jobs: string[] = [];
      world.api.enqueue(validJobSpec());
      world.api.scriptClaim(answer);
      const agent = start((job) => {
        jobs.push(job.jobId);
        return Promise.resolve();
      }, stop.signal);
      await eventually(
        () => jobs.length === 1 && world.api.claims().length >= 3,
        'the job and next poll',
      );
      stop.abort();
      await agent;
      expect(jobs).toHaveLength(1);
      const claims = world.api.claims();
      expect(claims[0]?.status).toBe(status);
      const firstKey = claims[0]?.idempotencyKey;
      expect(firstKey).toBeDefined();
      expect(claims[1]?.idempotencyKey).toBe(firstKey);
      expect(claims[2]?.idempotencyKey).not.toBe(firstKey);
      const jobId = jobs[0] ?? '';
      const lease = world.api.lease(jobId);
      expect(lease?.epoch).toBe(1);
      expect(leaseIdOf(world.api.heartbeats().at(-1))).toBe(lease?.leaseId);
      expect(world.api.heartbeats().at(-1)?.body).toMatchObject({ status: 'finished', epoch: 1 });
    },
  );

  it('uses a new key for the poll after a job and resets the backoff', async () => {
    const stop = new AbortController();
    world.clock.setFallbackRandom(0.5);
    const jobs: string[] = [];
    world.api.enqueue(validJobSpec());
    world.api.scriptClaim({ kind: 'reply', status: 200, body: { job: null } });
    const agent = start((job) => {
      jobs.push(job.jobId);
      return Promise.resolve();
    }, stop.signal);
    await eventually(
      () =>
        jobs.length === 1 &&
        world.api.claims().length >= 3 &&
        world.clock.sleeps.filter((ms) => ms === 500).length >= 2,
      'a job and the idle wait after it',
    );
    stop.abort();
    await agent;
    expect(jobs).toHaveLength(1);
    // The run's lease pause asks for 0; the poll after the job starts again at the first attempt.
    // (The heartbeat's request deadline timer is a longer sleep and is not a poll wait.)
    expect(world.clock.sleeps.filter((ms) => ms <= 500).slice(0, 3)).toEqual([500, 0, 500]);
    const keys = world.api.claims().map((entry) => entry.idempotencyKey);
    expect(keys[0]).toBeDefined();
    expect(keys[1]).not.toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[1]);
  });
});
