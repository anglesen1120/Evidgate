import { EventEmitter } from 'node:events';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { runAgent, runAgentProcess } from './agent.js';
import {
  eventually,
  heldRunner,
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

async function startAgent(world: AgentDouble, runner: JobRunner, stop: AbortSignal): Promise<void> {
  const configPath = await world.writeConfig();
  const options = await world.agentOptions(runner, stop, configPath);
  return runAgent(options);
}

/** Keeps a rejection from going unhandled while the test waits for it. */
function failureOf(promise: Promise<void>): Promise<unknown> {
  return promise.then(
    () => undefined,
    (error: unknown) => error,
  );
}

describe('the agent against the HTTP double', () => {
  const world: AgentDouble = useAgentDouble();

  it('signs in, polls empty, claims a job, heartbeats it running and reports it finished', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.scriptClaim({ kind: 'reply', status: 200, body: { job: null } });
    world.api.enqueue(validJobSpec());
    const agent = startAgent(world, held.runner, stop.signal);
    await eventually(() => held.started(), 'the runner start');
    await eventually(
      () =>
        world.api
          .heartbeats()
          .some((beat) => beat.status === 200 && bodyOf(beat)['status'] === 'running'),
      'one accepted running heartbeat',
    );
    expect(world.api.tokens()).toHaveLength(1);
    const claims = world.api.claims();
    expect(claims.length).toBeGreaterThanOrEqual(2);
    expect(claims.every((claim) => claim.status === 200)).toBe(true);
    expect(
      claims.every(
        (claim) => typeof claim.idempotencyKey === 'string' && claim.idempotencyKey !== '',
      ),
    ).toBe(true);
    const running = world.api.heartbeats();
    const leaseId = bodyOf(running[0])['lease_id'];
    expect(typeof leaseId).toBe('string');
    expect(running.every((beat) => bodyOf(beat)['lease_id'] === leaseId)).toBe(true);
    expect(running.every((beat) => bodyOf(beat)['epoch'] === 1)).toBe(true);
    const jobId = running[0]?.path.split('/')[3] ?? '';
    expect(world.api.lease(jobId)?.epoch).toBe(1);
    expect(world.api.lease(jobId)?.finished).toBe(false);
    expect(world.api.lease(jobId)?.leaseId).toBe(leaseId);
    held.finish();
    await eventually(
      () => world.log.events().some((event) => event['event'] === 'job_finished'),
      'the finished report to be logged',
    );
    stop.abort();
    await agent;
    const finished = world.api.heartbeats().filter((beat) => bodyOf(beat)['status'] === 'finished');
    expect(finished).toHaveLength(1);
    expect(bodyOf(finished[0])).toMatchObject({ lease_id: leaseId, epoch: 1 });
    expect(world.api.lease(jobId)?.finished).toBe(true);
    expect(world.api.tokens()).toHaveLength(1);
    const names = world.log.events().map((event) => event['event']);
    expect(names.filter((name) => name === 'job_started')).toHaveLength(1);
    expect(names.filter((name) => name === 'job_finished')).toHaveLength(1);
  });

  it('renews the token once mid-job after a 401 and retries the same heartbeat', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({ kind: 'error', status: 401, code: 'token_expired' });
    const agent = startAgent(world, held.runner, stop.signal);
    await eventually(
      () =>
        world.api.heartbeats().filter((beat) => beat.status === 200).length >= 2 &&
        world.api.tokens().length === 2,
      'the renewed heartbeat and a later accepted one',
    );
    expect(held.aborted()).toBe(false);
    const beats = world.api.heartbeats();
    expect(beats[0]?.status).toBe(401);
    expect(beats[1]?.status).toBe(200);
    expect(bodyOf(beats[1])).toEqual(bodyOf(beats[0]));
    expect(beats[1]?.authorization).not.toBe(beats[0]?.authorization);
    held.finish();
    await eventually(
      () => world.log.events().some((event) => event['event'] === 'job_finished'),
      'the finished report to be logged',
    );
    stop.abort();
    await agent;
    expect(held.aborted()).toBe(false);
    expect(world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(true);
  });

  it('stops the agent when two heartbeats are refused with 401', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({ kind: 'error', status: 401, code: 'token_expired' }, 2);
    const outcome = failureOf(startAgent(world, held.runner, stop.signal));
    const error = await outcome;
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'sign_in_refused' });
    expect(held.aborted()).toBe(true);
    expect(world.api.tokens()).toHaveLength(2);
    expect(world.api.claims()).toHaveLength(1);
    const beats = world.api.heartbeats();
    expect(beats.map((beat) => beat.status)).toEqual([401, 401]);
    expect(beats.some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(false);
  });

  it('aborts the job and stops when a heartbeat reports the identity revoked', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    world.api.scriptHeartbeat({ kind: 'error', status: 401, code: 'identity_revoked' });
    const outcome = failureOf(startAgent(world, held.runner, stop.signal));
    const error = await outcome;
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'identity_revoked' });
    expect(held.aborted()).toBe(true);
    expect(world.api.tokens()).toHaveLength(1);
    const beats = world.api.heartbeats();
    expect(beats).toHaveLength(1);
    expect(beats[0]?.status).toBe(401);
    expect(beats.some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(false);
  });

  it('stops the loop when the claim is refused with 403', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.scriptClaim({ kind: 'error', status: 403, code: 'forbidden' });
    const outcome = failureOf(startAgent(world, held.runner, stop.signal));
    const error = await outcome;
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'forbidden' });
    expect(held.calls()).toBe(0);
    expect(world.api.claims()).toHaveLength(1);
    expect(world.api.tokens()).toHaveLength(1);
  });

  it('stops the loop when the claim answers a body off the contract', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.scriptClaim({ kind: 'reply', status: 200, body: {}, offContract: true });
    const outcome = failureOf(startAgent(world, held.runner, stop.signal));
    const error = await outcome;
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'contract_violation' });
    expect(held.calls()).toBe(0);
    expect(world.api.claims()).toHaveLength(1);
    expect(world.api.tokens()).toHaveLength(1);
  });

  it('masks a configured secret a server echoes before any job has named it', async () => {
    const stop = new AbortController();
    const secret = 'echoed-secret-7f3c9a1e';
    world.api.enqueue({ ...validJobSpec(), [secret]: true }, { offContractSpec: true });
    const configPath = await world.writeConfig('evidgate-agent.yaml', {
      secrets: { deploy: 'DEPLOY_TOKEN_VALUE' },
    });
    const options = await world.agentOptions(() => Promise.resolve(), stop.signal, configPath, {
      DEPLOY_TOKEN_VALUE: secret,
    });
    const agent = runAgent(options);
    await eventually(
      () => world.log.events().some((event) => event['event'] === 'jobspec_invalid'),
      'the refused job',
    );
    stop.abort();
    await agent;

    expect(JSON.stringify(world.log.events())).not.toContain(secret);
  });

  it('stops with runner_stuck when the runner ignores its abort past the grace period', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock, { honourAbort: false });
    world.api.enqueue(validJobSpec());
    const outcome = failureOf(startAgent(world, held.runner, stop.signal));
    await eventually(() => held.started(), 'the runner start');
    stop.abort();
    const error = await outcome;
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'runner_stuck' });
    expect(held.aborted()).toBe(true);
    expect(world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(
      false,
    );
    held.finish();
  });
});

describe('the agent run as a process', () => {
  const world: AgentDouble = useAgentDouble();

  it('exits with 3 and says why when the runner does not end, reporting nothing', async () => {
    const held = heldRunner(world.clock, { honourAbort: false });
    world.api.enqueue(validJobSpec());
    const signals = new EventEmitter();
    const options = await world.agentOptions(
      held.runner,
      new AbortController().signal,
      await world.writeConfig(),
    );
    const exit = runAgentProcess(options, signals);
    await eventually(() => held.started(), 'the runner start');

    signals.emit('SIGTERM');

    expect(await exit).toBe(3);
    expect(world.log.events()).toContainEqual(
      expect.objectContaining({ event: 'agent_stopped', code: 'runner_stuck' }),
    );
    expect(world.api.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(
      false,
    );
    held.finish();
  });
});

describe('the agent renewing its token by age', () => {
  const world: AgentDouble = useAgentDouble({ leaseMs: 600_000, heartbeatMs: 60_000 });

  it('signs in again after ten minutes mid-job without missing a heartbeat', async () => {
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    world.api.enqueue(validJobSpec());
    const agent = startAgent(world, held.runner, stop.signal);
    await eventually(
      () =>
        world.api.tokens().length >= 2 &&
        world.api.heartbeats().filter((beat) => beat.status === 200).length >= 11,
      'a token renewal and the heartbeats around it',
      // Every second of ten virtual minutes is one step of the clock.
      15_000,
    );
    expect(held.aborted()).toBe(false);
    const beats = world.api.heartbeats();
    expect(beats.every((beat) => beat.status === 200)).toBe(true);
    const gaps = beats.slice(1).map((beat, index) => beat.at - (beats[index]?.at ?? 0));
    expect(gaps.every((gap) => gap > 0 && gap <= 60_000)).toBe(true);
    const authors = new Set(beats.map((beat) => beat.authorization));
    expect(authors.size).toBe(2);
    expect(new Set(beats.map((beat) => bodyOf(beat)['lease_id'])).size).toBe(1);
    expect(new Set(beats.map((beat) => bodyOf(beat)['epoch']))).toEqual(new Set([1]));
    held.finish();
    await eventually(
      () => world.log.events().some((event) => event['event'] === 'job_finished'),
      'the finished report to be logged',
    );
    stop.abort();
    await agent;
    expect(held.aborted()).toBe(false);
    expect(world.api.tokens()).toHaveLength(2);
  });
});
