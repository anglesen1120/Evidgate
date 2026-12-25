// Composition of a claimed job over real host directories: when collection and delivery run, what
// they receive, how kept outbound copies stay bounded, and how a refused or stale job ends.
import { lstat, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import { useAgentDouble, validJobSpec, type AgentDouble } from './agentFixture.testing.js';
import { emptyCollection } from './delivery/types.js';
import { createJobRunner, type JobRunnerOptions } from './jobRunner.js';
import {
  contextOf,
  jobId,
  missing,
  options,
  planOf,
  recordingDeliver,
  runId,
  secretsOf,
  watchSandbox,
  type Watch,
} from './jobRunnerFixture.testing.js';
import type { JobPlan } from './jobspec.js';
import type { Sandbox } from './sandbox/start.js';
import type { EngineResult } from './sandbox/types.js';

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
    'collect: $label passes its holdsSecrets flag',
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

  it('runner_ContainersLeft_ReadsNothingTheyMayWriteAndMovesTheSpoolAside', async () => {
    const watch = await watched();
    const left: Sandbox = {
      ...watch.sandbox,
      run: async (job, afterRun) => {
        await writeFile(join(job.spoolDirectory, 'written'), 'by the job');
        job.onContainersLeft?.();
        const result: EngineResult = { kind: 'finished', exitCode: 0 };
        await afterRun?.({ workspaceDirectory: watch.root, result });
        return result;
      },
    };
    const deliver = recordingDeliver(() => ({ end: { reason: 'runner_error' }, kept: false }));
    const runner = createJobRunner(
      options(world, { ...watch, sandbox: left }, deliver.deliver, {
        collect: () => Promise.reject(new Error('must not collect')),
      }),
    );
    expect(await runner.runner(contextOf(planOf()))).toEqual({ reason: 'runner_error' });
    expect(deliver.calls[0]?.result).toEqual({ kind: 'runner_error' });
    expect(deliver.calls[0] !== undefined && 'spoolDirectory' in deliver.calls[0]).toBe(false);
    const aside = join(watch.root, 'quarantine', `spool-${jobId}-1`, 'written');
    expect(await readFile(aside, 'utf8')).toBe('by the job');
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
  });

  it('runner_AbortedWithContainersLeft_MovesTheSpoolAside', async () => {
    const watch = await watched();
    const left: Sandbox = {
      ...watch.sandbox,
      run: async (job) => {
        await writeFile(join(job.spoolDirectory, 'written'), 'by the job');
        job.onContainersLeft?.();
        return { kind: 'aborted' };
      },
    };
    const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
    const runner = createJobRunner(options(world, { ...watch, sandbox: left }, deliver.deliver));
    expect(await runner.runner(contextOf(planOf()))).toEqual({ silent: true });
    expect(deliver.calls).toEqual([]);
    const aside = join(watch.root, 'quarantine', `spool-${jobId}-1`, 'written');
    expect(await readFile(aside, 'utf8')).toBe('by the job');
    expect(await missing(join(watch.root, 'spool', jobId))).toBe(true);
  });

  it.each([
    { delivery: 60_000, seconds: 100, limit: 80_000, window: 60_000, uploads: 45_000 },
    { delivery: 60_000, seconds: 1000, limit: 940_000, window: 60_000, uploads: 45_000 },
    { delivery: 600_000, seconds: 100, limit: 80_000, window: 100_000, uploads: 75_000 },
  ])(
    'runner_ExecutionTimeout$seconds with delivery $delivery, keeps time for delivery',
    async ({ delivery, seconds, limit, window, uploads }) => {
      const watch = await watched();
      let collectBy: number | undefined;
      const deliver = recordingDeliver(() => ({ end: { reason: 'completed' }, kept: false }));
      const runner = createJobRunner({
        ...options(world, watch, deliver.deliver, {
          collect: (input) => {
            collectBy = input.deadline;
            return Promise.resolve(emptyCollection);
          },
        }),
        deliveryTimeoutMs: delivery,
      });
      const start = world.clock.elapsed();
      await runner.runner(contextOf({ ...planOf(), executionTimeoutS: seconds }));
      expect(watch.runs[0]?.executionLimitMs).toBe(limit);
      expect((deliver.calls[0]?.deadline ?? 0) - start).toBe(window);
      expect((collectBy ?? 0) - start).toBe(uploads);
    },
  );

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
