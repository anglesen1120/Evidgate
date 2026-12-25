// Composition of a claimed job over real host directories: when collection and delivery run, what
// they receive, how kept outbound copies stay bounded, and how a refused or stale job ends.
import { lstat, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import {
  invalidJobSpec,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import type { Delivered, DeliverInput } from './delivery/deliver.js';
import { emptyCollection } from './delivery/types.js';
import { createJobRunner, type JobRunnerOptions } from './jobRunner.js';
import { checkJobSpec, type JobPlan } from './jobspec.js';
import type { JobContext, RefusedJob } from './runJob.js';
import { runInWorkspace, type Sandbox, type SandboxJob } from './sandbox/start.js';
import type { EngineResult } from './sandbox/types.js';
import { openWorkspaces } from './sandbox/workspace.js';
import { SecretValue } from './secrets.js';
import type { Session } from './session.js';

const uid = typeof process.getuid === 'function' ? process.getuid() : 0;
const jobId = '018f0000-0000-7000-8000-00000000b9e1';
const runId = '01234567-89ab-cdef-0123-456789abcdef';
const manifestHash = `sha256:${'a'.repeat(64)}`;

interface Watch {
  readonly sandbox: Sandbox;
  readonly root: string;
  readonly runs: SandboxJob[];
  opens: number;
  setResult(result: EngineResult): void;
  close(): Promise<void>;
}

let roots = 0;

async function watchSandbox(
  world: AgentDouble,
  result: EngineResult = { kind: 'finished', exitCode: 0 },
): Promise<Watch> {
  roots += 1;
  const root = join(world.scratch.path(), `workspaces-${String(roots)}`);
  const workspaces = await openWorkspaces({ root, uid, log: () => undefined });
  let current = result;
  const runs: SandboxJob[] = [];
  const watch: Watch = {
    root,
    runs,
    opens: 0,
    sandbox: {
      directories: async (id) => {
        watch.opens += 1;
        return workspaces.openJob(id);
      },
      run: (job, afterRun) => {
        runs.push(job);
        const engine = { run: () => Promise.resolve(current) };
        return runInWorkspace(engine, workspaces, job, () => undefined, afterRun);
      },
      close: () => workspaces.close(),
    },
    setResult: (next) => {
      current = next;
    },
    close: () => workspaces.close(),
  };
  return watch;
}

function planOf(spec: unknown = validJobSpec()): JobPlan {
  const checked = checkJobSpec(spec);
  if (!checked.ok) {
    throw new Error('the test spec is not valid');
  }
  return checked.plan;
}

function claimed(): JobContext['claim'] {
  return {
    jobId,
    leaseId: 'lease-1',
    epoch: 1,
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

function contextOf(plan: JobPlan, signal?: AbortSignal): JobContext {
  return {
    jobId,
    epoch: 1,
    claim: claimed(),
    plan,
    secrets: new Map(),
    signal: signal ?? new AbortController().signal,
  };
}

const fakeSession: Session = {
  token: () => Promise.resolve('tk-0'),
  forget: () => undefined,
  signIn: () => Promise.resolve({}),
  call: () => Promise.reject(new Error('the test session is not called')),
};

function options(
  world: AgentDouble,
  watch: Watch,
  deliver: JobRunnerOptions['deliver'],
  extra: Pick<JobRunnerOptions, 'collect'> = {},
): JobRunnerOptions {
  return {
    sandbox: watch.sandbox,
    apiUrl: 'http://evidgate.test',
    session: fakeSession,
    clock: world.clock,
    log: world.log.log,
    deliveryTimeoutMs: 60_000,
    ...(deliver === undefined ? {} : { deliver }),
    ...extra,
  };
}

function recordingDeliver(answer: (input: DeliverInput) => Delivered | Promise<Delivered>): {
  readonly deliver: NonNullable<JobRunnerOptions['deliver']>;
  readonly calls: DeliverInput[];
} {
  const calls: DeliverInput[] = [];
  return {
    calls,
    deliver: async (input) => {
      calls.push(input);
      return answer(input);
    },
  };
}

async function missing(path: string): Promise<boolean> {
  try {
    await lstat(path);
    return false;
  } catch {
    return true;
  }
}

function secretsOf(): ReadonlyMap<string, SecretValue> {
  return new Map([['token', new SecretValue('secret-value-1234567890abcdef')]]);
}

describe('createJobRunner', () => {
  const world: AgentDouble = useAgentDouble();
  const cleanup: (() => Promise<void>)[] = [];

  afterEach(async () => {
    while (cleanup.length > 0) {
      await cleanup.pop()?.();
    }
  });

  async function watched(result?: EngineResult): Promise<Watch> {
    const watch = await watchSandbox(world, result);
    cleanup.push(() => watch.close());
    return watch;
  }

  it('runner_FinishedJob_CollectsInsideTheWorkspaceAndDeliversAfterIt', async () => {
    const watch = await watched();
    let collected: Parameters<NonNullable<JobRunnerOptions['collect']>>[0] | undefined;
    let existed = false;
    const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
    const runner = createJobRunner(
      options(world, watch, deliver.deliver, {
        collect: async (input) => {
          collected = input;
          existed = (await lstat(input.workspaceDirectory)).isDirectory();
          return emptyCollection;
        },
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ reason: 'completed' });
    expect(watch.runs[0]?.producerId).toBe('shard-1');
    expect(collected?.workspaceDirectory).toBe(join(watch.root, jobId));
    expect(collected?.spoolDirectory).toBe(join(watch.root, 'spool', jobId));
    expect(collected?.runId).toBe(runId);
    expect(collected?.holdsSecrets).toBe(false);
    expect(existed).toBe(true);
    const delivered = deliver.calls[0];
    expect(delivered?.result).toEqual({ kind: 'finished', exitCode: 0 });
    expect(delivered?.collection).toEqual(emptyCollection);
    expect(delivered?.spoolDirectory).toBe(join(watch.root, 'spool', jobId));
    expect(delivered?.outboundDirectory).toBe(join(watch.root, 'outbound', jobId));
    expect(await missing(join(watch.root, jobId))).toBe(true);
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });

  const sensitivityCases = [
    {
      label: 'a job with one resolved secret',
      spec: validJobSpec(),
      secrets: true,
      holds: true,
    },
    {
      label: 'a sensitive artifact policy',
      spec: {
        ...validJobSpec(),
        artifact_policy: {
          ...(validJobSpec()['artifact_policy'] as Record<string, unknown>),
          default_sensitivity: 'sensitive',
        },
      },
      secrets: false,
      holds: true,
    },
    {
      label: 'a normal job without secrets',
      spec: validJobSpec(),
      secrets: false,
      holds: false,
    },
  ] as const;

  it.each(sensitivityCases)(
    'collect_$label_PassesItsHoldsSecretsFlag',
    async ({ spec, secrets, holds }) => {
      const watch = await watched();
      let flag: boolean | undefined;
      const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
      const runner = createJobRunner(
        options(world, watch, deliver.deliver, {
          collect: (input) => {
            flag = input.holdsSecrets;
            return Promise.resolve(emptyCollection);
          },
        }),
      );
      const job = contextOf(planOf(spec));
      await runner.runner(secrets ? { ...job, secrets: secretsOf() } : job);
      expect(flag).toBe(holds);
    },
  );

  it('runner_CollectionThrows_DeliversRunnerErrorAndStillRemovesTheWorkspace', async () => {
    const watch = await watched();
    let workspaceInside = '';
    const deliver = recordingDeliver(() => ({ end: { reason: 'runner_error' }, kept: false }));
    const runner = createJobRunner(
      options(world, watch, deliver.deliver, {
        collect: (input) => {
          workspaceInside = input.workspaceDirectory;
          return Promise.reject(new Error('collection broke'));
        },
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ reason: 'runner_error' });
    expect(deliver.calls[0]?.result).toEqual({ kind: 'runner_error' });
    expect(deliver.calls[0]?.collection).toEqual(emptyCollection);
    expect(deliver.calls[0]?.spoolDirectory).toBe(join(watch.root, 'spool', jobId));
    expect(await missing(workspaceInside)).toBe(true);
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
  });

  it('runner_SetupFailed_SkipsCollectionAndDeliversWithoutASpoolDirectory', async () => {
    const watch = await watched({ kind: 'setup_failed', phase: 'image', code: 'pull_failed' });
    let collected = false;
    const deliver = recordingDeliver(() => ({ end: { reason: 'setup_failed' }, kept: false }));
    const runner = createJobRunner(
      options(world, watch, deliver.deliver, {
        collect: () => {
          collected = true;
          return Promise.resolve(emptyCollection);
        },
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ reason: 'setup_failed' });
    expect(collected).toBe(false);
    const delivered = deliver.calls[0];
    expect(delivered?.result).toEqual({
      kind: 'setup_failed',
      phase: 'image',
      code: 'pull_failed',
    });
    expect(delivered !== undefined && 'spoolDirectory' in delivered).toBe(false);
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
  });

  it('runner_AbortedResult_SendsNothingAndRemovesTheWorkspace', async () => {
    const watch = await watched({ kind: 'aborted' });
    let collected = false;
    const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
    const runner = createJobRunner(
      options(world, watch, deliver.deliver, {
        collect: () => {
          collected = true;
          return Promise.resolve(emptyCollection);
        },
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ silent: true });
    expect(collected).toBe(false);
    expect(deliver.calls).toHaveLength(0);
    expect(await missing(join(watch.root, jobId))).toBe(true);
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });

  it('runner_KeptDelivery_MovesOnlyTheRedactedOutboundCopyToUnsent', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(async (input) => {
      await writeFile(join(input.outboundDirectory, 'events.jsonl'), 'redacted');
      return { end: { reason: 'runner_error' }, kept: true };
    });
    const runner = createJobRunner(
      options(world, watch, deliver.deliver, {
        collect: () => Promise.resolve(emptyCollection),
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ reason: 'runner_error' });
    expect(await readFile(join(watch.root, 'unsent', `${jobId}-1`, 'events.jsonl'), 'utf8')).toBe(
      'redacted',
    );
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
    expect(await missing(join(watch.root, jobId))).toBe(true);
  });

  it('runner_SandboxThrows_DeliversRunnerErrorWithoutCollecting', async () => {
    const watch = await watched();
    const broken: Sandbox = {
      ...watch.sandbox,
      run: () => Promise.reject(new Error('sandbox broke')),
    };
    const deliver = recordingDeliver(() => ({ end: { reason: 'runner_error' }, kept: false }));
    const runner = createJobRunner(
      options(world, { ...watch, sandbox: broken }, deliver.deliver, {
        collect: () => Promise.reject(new Error('must not collect')),
      }),
    );
    const end = await runner.runner(contextOf(planOf()));
    expect(end).toEqual({ reason: 'runner_error' });
    expect(deliver.calls[0]?.result).toEqual({ kind: 'runner_error' });
    expect(deliver.calls[0]?.collection).toEqual(emptyCollection);
  });

  it('runner_PreAbortedSignal_IsSilentAndOpensNoDirectories', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const stop = new AbortController();
    stop.abort();
    const end = await runner.runner(contextOf(planOf(), stop.signal));
    expect(end).toEqual({ silent: true });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });

  it('runner_PlanWithoutARunId_FailsWithRunnerError', async () => {
    const watch = await watched();
    const plan: JobPlan = { ...planOf(), runNamespace: 'not-a-run' };
    const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    await expect(runner.runner(contextOf(plan))).rejects.toMatchObject({ code: 'runner_error' });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });
});

describe('createJobRunner.refused', () => {
  const world: AgentDouble = useAgentDouble();
  const cleanup: (() => Promise<void>)[] = [];

  afterEach(async () => {
    while (cleanup.length > 0) {
      await cleanup.pop()?.();
    }
  });

  async function watched(): Promise<Watch> {
    const watch = await watchSandbox(world);
    cleanup.push(() => watch.close());
    return watch;
  }

  function refusedJob(
    spec: unknown,
    reason: RefusedJob['reason'] = 'jobspec_invalid',
    signal?: AbortSignal,
  ): RefusedJob {
    return {
      claim: { ...claimed(), spec },
      reason,
      signal: signal ?? new AbortController().signal,
    };
  }

  it('refused_ReadableRunNamespace_DeliversARefusedShardWithNoSpoolAndReleasesDirs', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(refusedJob(invalidJobSpec('not-a-list')));
    expect(end).toEqual({ reason: 'jobspec_invalid' });
    expect(watch.runs).toHaveLength(0);
    expect(deliver.calls[0]?.result).toEqual({ kind: 'refused', reason: 'jobspec_invalid' });
    expect(deliver.calls[0]?.runId).toBe(runId);
    expect(deliver.calls[0]?.collection).toEqual(emptyCollection);
    expect(deliver.calls[0] !== undefined && 'spoolDirectory' in deliver.calls[0]).toBe(false);
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });

  it('refused_UnreadableRunNamespace_ReportsOnlyTheReasonAndTouchesNoDirectory', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(refusedJob({ nonsense: true }));
    expect(end).toEqual({ reason: 'jobspec_invalid' });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });

  it('refused_AbortedSignal_IsSilentAndSendsNothing', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const stop = new AbortController();
    stop.abort();
    const end = await runner.refused(
      refusedJob(invalidJobSpec('x'), 'jobspec_invalid', stop.signal),
    );
    expect(end).toEqual({ silent: true });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });

  it('refused_KeptOutbound_MovesTheRedactedCopyToUnsent', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(async (input) => {
      await writeFile(join(input.outboundDirectory, 'events.jsonl'), 'redacted');
      return { end: { reason: 'secret_unavailable' }, kept: true };
    });
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(
      refusedJob({ run_namespace: 'run-0123456789abcdef0123456789abcdef' }, 'secret_unavailable'),
    );
    expect(end).toEqual({ reason: 'secret_unavailable' });
    expect(await readFile(join(watch.root, 'unsent', `${jobId}-1`, 'events.jsonl'), 'utf8')).toBe(
      'redacted',
    );
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });
});
